using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

public static class CrudeParcelCostCommands
{
    public static JsonElement Normalize(JsonElement command)
    {
        if (command.ValueKind != JsonValueKind.Object || !command.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String)
            throw Invalid();
        if (CrudeParcelCostSources.IsCommand(kind.GetString())) return CrudeParcelCostSources.Normalize(command);
        string[] fields = kind.GetString() switch
        {
            "propose_book" => ["kind", "bookId", "legalEntityId", "legalEntityRevision", "tradingBookId", "currencyCatalogId", "currencyRevisionId", "currencyCode", "quantityCatalogId", "quantityRevisionId", "quantityCode", "profile", "evidence"],
            "enroll" => ["kind", "coverageId", "parcelId", "receiptId", "planId", "supplyOrdinal", "expectedStateVersion", "evidence"],
            "accept_book" or "withdraw_book" => ["kind", "coverageId", "evidence"],
            _ => throw Invalid()
        };
        var properties = command.EnumerateObject().ToArray();
        if (properties.Length != fields.Length || properties.Select(x => x.Name).Distinct().Count() != fields.Length || properties.Any(x => !fields.Contains(x.Name))) throw Invalid();
        var canonical = new Dictionary<string, object>();
        foreach (var name in fields)
        {
            var value = command.GetProperty(name);
            if (name.EndsWith("Id", StringComparison.Ordinal))
            {
                if (value.ValueKind != JsonValueKind.String || !Guid.TryParse(value.GetString(), out var id) || id == Guid.Empty) throw Invalid();
                canonical[name] = id;
            }
            else if (name is "legalEntityRevision" or "supplyOrdinal" or "expectedStateVersion")
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < 1) throw Invalid();
                canonical[name] = number;
            }
            else
            {
                if (value.ValueKind != JsonValueKind.String || value.GetString() is not {} text || text.Contains('\0')) throw Invalid();
                text = text.Trim();
                if (text.Length == 0 || text.Length > (name == "evidence" ? 500 : 128)) throw Invalid();
                canonical[name] = text;
            }
        }
        return JsonSerializer.SerializeToElement(canonical);
    }
    public static MarketDataException Invalid() => new("crude_cost_input", "Supply the exact source identities, coverage and evidence for this operation.");
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeParcelCostStatusRequest([property: JsonRequired] FacilityQuantityContext Context,
    [property: JsonRequired] string OwnerId, Guid OperationId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeParcelCostCoverageRequest([property: JsonRequired] FacilityQuantityContext Context, Guid CoverageId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeParcelCostStatementRequest([property: JsonRequired] FacilityQuantityContext Context, Guid ParcelId, Guid StatementId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeParcelCostWorkspaceRequest([property: JsonRequired] FacilityQuantityContext Context, Guid? ParcelId = null);

internal sealed record CrudeParcelCostAdmission(Guid Catalog, string Permission, DateTimeOffset Until) : ICommitAdmission
{
    public async Task RequireCommit(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(connection,
            "SELECT security.require_crude_cost_commit($1,$2,$3)", Catalog, Permission, Until);
        await q.ExecuteNonQueryAsync(ct);
    }
}

internal sealed record CrudeParcelCostSourceAdmission(Guid Catalog, bool Writing, DateTimeOffset Until) : ICommitAdmission
{
    public async Task RequireCommit(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(connection,
            "SELECT security.require_crude_cost_source_commit($1,$2,$3)", Catalog, Writing, Until);
        await q.ExecuteNonQueryAsync(ct);
    }
}

// SQL resolves and admits complete source scope; the managed oracle calculates
// immutable projections. Native admission independently checks every result cell.
public sealed class CrudeParcelCostStore(PreviewDatabase database)
{
    private Guid Catalog => database.Manifest.CatalogId;
    private readonly OperationalBusinessContext contexts = new(database);
    private async Task Capture(NpgsqlConnection c, string permission, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(c, "SELECT security.crude_cost_authority($1,$2)", Catalog, permission);
        var until = new DateTimeOffset((DateTime)(await q.ExecuteScalarAsync(ct))!);
        database.RegisterCommitAdmission(c, new CrudeParcelCostAdmission(Catalog, permission, until));
    }
    private async Task<string> Owner(NpgsqlConnection c, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(c, "SELECT security.crude_parcel_owner($1)", Catalog);
        return (string)(await q.ExecuteScalarAsync(ct))!;
    }
    private async Task RequireOwner(NpgsqlConnection c, string owner, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(owner) || owner != await Owner(c, ct))
            throw new MarketDataException("crude_cost_owner_changed", "Return to the original account before reconciling this operation.");
    }
    private async Task CaptureSources(NpgsqlConnection c, bool writing, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(c, "SELECT security.crude_cost_source_authority($1,$2)", Catalog, writing);
        var until = new DateTimeOffset((DateTime)(await q.ExecuteScalarAsync(ct))!);
        database.RegisterCommitAdmission(c, new CrudeParcelCostSourceAdmission(Catalog, writing, until));
    }
    public async Task<object> Workspace(NpgsqlConnection c, CrudeParcelCostWorkspaceRequest request, ScheduleContext? selected, CancellationToken ct)
    {
        if (request is null || request.ParcelId == Guid.Empty) throw CrudeParcelCostCommands.Invalid();
        await Capture(c, "ReadParcelCosts", ct);
        var scope = await contexts.Resolve(c, request.Context, selected, "crude_cost_context", ct);
        await contexts.BindResolved(c, scope, ct);
        var data = await LifecycleNative.Read(c, "SELECT security.read_crude_cost_workspace($1,$2)::text", ct,
            Catalog, (object?)request.ParcelId ?? DBNull.Value);
        var ownerId = await Owner(c, ct);
        var caps = data.GetProperty("capabilities");
        var proposeBook = scope.Working && caps.GetProperty("proposeBook").GetBoolean();
        var approveBook = scope.Working && caps.GetProperty("approveBook").GetBoolean();
        var enroll = scope.Working && caps.GetProperty("enroll").GetBoolean();
        var recordCosts = scope.Working && caps.GetProperty("recordCosts").GetBoolean();
        return CrudeParcelCostSources.Bounded(new
        {
            ownerId,
            context = scope.Context,
            historical = !scope.Working,
            capabilities = new { proposeBook, approveBook, enroll, recordCosts },
            coverages = data.GetProperty("coverages"),
            choices = data.GetProperty("choices"),
            parcel = data.GetProperty("parcel")
        });
    }
    public async Task<object> Assessment(NpgsqlConnection c, CrudeParcelReadRequest request, ScheduleContext? selected, CancellationToken ct)
    {
        if (request is null || request.ParcelId == Guid.Empty) throw CrudeParcelCostCommands.Invalid();
        await CaptureSources(c, false, ct);
        var scope = await contexts.Resolve(c, request.Context, selected, "crude_cost_context", ct);
        await contexts.BindResolved(c, scope, ct);
        var source = await LifecycleNative.Read(c, "SELECT security.read_crude_cost_assessment($1,$2)::text", ct, Catalog, request.ParcelId);
        return CrudeParcelCostSources.Bounded(new { context = scope.Context, input = source.GetProperty("input"), sourceVersion = source.GetProperty("sourceVersion"),
            headId = source.GetProperty("headId"), current = source.GetProperty("current"), accepted = source.GetProperty("accepted"),
            freightClaims = source.GetProperty("freightClaims"),
            assessment = CrudeParcelCostSources.Assess(source.GetProperty("input")) });
    }
    public async Task<object> Statement(NpgsqlConnection c, CrudeParcelCostStatementRequest request, ScheduleContext? selected, CancellationToken ct)
    {
        if (request is null || request.ParcelId == Guid.Empty || request.StatementId == Guid.Empty) throw CrudeParcelCostCommands.Invalid();
        await CaptureSources(c, false, ct);
        var scope = await contexts.Resolve(c, request.Context, selected, "crude_cost_context", ct);
        await contexts.BindResolved(c, scope, ct);
        return CrudeParcelCostSources.Bounded(await LifecycleNative.Read(c, "SELECT security.read_crude_cost_statement($1,$2,$3)::text", ct, Catalog, request.ParcelId, request.StatementId));
    }
    public async Task<object> Read(NpgsqlConnection c, CrudeParcelReadRequest request, ScheduleContext? selected, CancellationToken ct)
    {
        if (request is null || request.ParcelId == Guid.Empty) throw CrudeParcelCostCommands.Invalid();
        await Capture(c, "ReadParcelCosts", ct);
        var scope = await contexts.Resolve(c, request.Context, selected, "crude_cost_context", ct);
        await contexts.BindResolved(c, scope, ct);
        return await LifecycleNative.Read(c, "SELECT security.read_crude_cost_scope($1,$2)::text", ct, Catalog, request.ParcelId);
    }
    public async Task<object> Coverage(NpgsqlConnection c, CrudeParcelCostCoverageRequest request, ScheduleContext? selected, CancellationToken ct)
    {
        if (request is null || request.CoverageId == Guid.Empty) throw CrudeParcelCostCommands.Invalid();
        await Capture(c, "ReadParcelCosts", ct);
        var scope = await contexts.Resolve(c, request.Context, selected, "crude_cost_context", ct);
        await contexts.BindResolved(c, scope, ct);
        return await LifecycleNative.Read(c, "SELECT security.read_accounting_coverage($1,$2)::text", ct, Catalog, request.CoverageId);
    }
    public async Task<object> Status(NpgsqlConnection c, CrudeParcelCostStatusRequest request, ScheduleContext? selected, CancellationToken ct)
    {
        if (request is null || request.OperationId == Guid.Empty) throw CrudeParcelCostCommands.Invalid();
        await Capture(c, "ReadParcelCosts", ct);
        await RequireOwner(c, request.OwnerId, ct);
        var scope = await contexts.Resolve(c, request.Context, selected, "crude_cost_context", ct);
        await contexts.BindResolved(c, scope, ct);
        var original = await LifecycleNative.Read(c, "SELECT security.crude_cost_scope_status($1,$2)::text", ct, Catalog, request.OperationId);
        return CrudeParcelCostSources.Bounded(original.GetProperty("found").GetBoolean() ? original :
            await LifecycleNative.Read(c, "SELECT security.crude_cost_source_status($1,$2)::text", ct, Catalog, request.OperationId));
    }
    public async Task<object> Write(NpgsqlConnection c, CrudeParcelWriteRequest request, ScheduleContext? selected, bool preview, CancellationToken ct)
    {
        if (request is null || request.OperationId == Guid.Empty || request.Context is null) throw CrudeParcelCostCommands.Invalid();
        if (selected is not null || request.Context.KnowledgeMode != "current" || request.Context.Retained is not null)
            throw new MarketDataException("historical_read_only", "Return to working data before recording financial scope.");
        var command = CrudeParcelCostCommands.Normalize(request.Command);
        if (CrudeParcelCostSources.IsCommand(command.Text("kind"))) return CrudeParcelCostSources.Bounded(await WriteSources(c, request, command, preview, ct));
        var permission = command.Text("kind") switch { "propose_book" => "ProposeAccountingPolicy", "enroll" => "EnrollParcelCosts", _ => "ApproveAccountingPolicy" };
        await Capture(c, permission, ct);
        await RequireOwner(c, request.OwnerId, ct);
        var at = TradingInstant.Parse(request.EffectiveAt, "crude_cost_input");
        if (!request.EffectiveAt.EndsWith('Z') || DateOnly.FromDateTime(at.UtcDateTime) != DateWorkspace.Date(request.Context.EffectiveOn)) throw CrudeParcelCostCommands.Invalid();
        var scope = await contexts.Resolve(c, request.Context, selected, "crude_cost_context", ct);
        if (preview) { await using var save = ScheduleStore.Command(c, "SAVEPOINT crude_cost_preview"); await save.ExecuteNonQueryAsync(ct); }
        try
        {
            return await LifecycleNative.Read(c, "SELECT security.record_crude_cost_scope($1,$2,$3::jsonb,$4,$5)::text", ct,
                Catalog, request.OperationId, command.GetRawText(), at, scope.Context.ContextId!);
        }
        finally
        {
            if (preview)
            {
                await using var restore = ScheduleStore.Command(c, "ROLLBACK TO SAVEPOINT crude_cost_preview;RELEASE SAVEPOINT crude_cost_preview");
                await restore.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }
    }

    private async Task<object> WriteSources(NpgsqlConnection c, CrudeParcelWriteRequest request, JsonElement command, bool preview, CancellationToken ct)
    {
        await CaptureSources(c, true, ct);
        await RequireOwner(c, request.OwnerId, ct);
        var at = TradingInstant.Parse(request.EffectiveAt, "crude_cost_input");
        if (!request.EffectiveAt.EndsWith('Z') || DateOnly.FromDateTime(at.UtcDateTime) != DateWorkspace.Date(request.Context.EffectiveOn))
            throw CrudeParcelCostCommands.Invalid();
        var scope = await contexts.Resolve(c, request.Context, null, "crude_cost_context", ct);
        var recovery = await SourcePreview(c, "SELECT security.recover_crude_cost($1,$2,$3::jsonb,$4,$5)::text", ct,
            Catalog, request.OperationId, command.GetRawText(), at, scope.Context.ContextId!);
        if (recovery.GetProperty("found").GetBoolean())
        {
            if (preview) return recovery.GetProperty("outcome");
            return await LifecycleNative.Read(c, "SELECT security.record_crude_cost($1,$2,$3::jsonb,NULL,$4,$5)::text", ct,
                Catalog, request.OperationId, command.GetRawText(), at, scope.Context.ContextId!);
        }
        var input = await SourcePreview(c, "SELECT security.preview_crude_cost($1,$2,$3::jsonb,$4,$5)::text", ct,
            Catalog, request.OperationId, command.GetRawText(), at, scope.Context.ContextId!);
        var result = CrudeParcelCostSources.Assess(input);
        if (command.Text("kind") == "revise_freight")
        {
            var adjustment = CrudeParcelCostSources.CorrectFreight(input);
            if (preview) return new { input, assessment = result, freightAdjustment = adjustment };
            var payload = JsonSerializer.SerializeToElement(new { assessment = result, freightAdjustment = adjustment });
            return await LifecycleNative.Read(c, "SELECT security.record_crude_cost($1,$2,$3::jsonb,$4::jsonb,$5,$6)::text", ct,
                Catalog, request.OperationId, command.GetRawText(), payload.GetRawText(), at, scope.Context.ContextId!);
        }
        if (preview) return new { input, assessment = result };
        return await LifecycleNative.Read(c, "SELECT security.record_crude_cost($1,$2,$3::jsonb,$4::jsonb,$5,$6)::text", ct,
            Catalog, request.OperationId, command.GetRawText(), result.GetRawText(), at, scope.Context.ContextId!);
    }

    private static async Task<JsonElement> SourcePreview(NpgsqlConnection c, string sql, CancellationToken ct, params object[] values)
    {
        // Native preparation binds its certified read context. Restore the working
        // binding before the next separately admitted operation in this request.
        await using (var save = ScheduleStore.Command(c, "SAVEPOINT crude_cost_source_preview")) await save.ExecuteNonQueryAsync(ct);
        try { return await LifecycleNative.Read(c, sql, ct, values); }
        finally
        {
            await using var restore = ScheduleStore.Command(c,
                "ROLLBACK TO SAVEPOINT crude_cost_source_preview;RELEASE SAVEPOINT crude_cost_source_preview");
            await restore.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
