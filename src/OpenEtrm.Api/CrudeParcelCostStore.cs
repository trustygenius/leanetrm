using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeParcelCostReadRequest(
    [property: JsonRequired] FacilityQuantityContext Context,
    Guid ParcelId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeParcelCostGovernanceReadRequest(
    [property: JsonRequired] FacilityQuantityContext Context);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeParcelCostWriteRequest(
    [property: JsonRequired] FacilityQuantityContext Context,
    [property: JsonRequired] string OwnerId,
    Guid OperationId,
    [property: JsonRequired] string EffectiveAt,
    [property: JsonRequired] JsonElement Command);

internal sealed record CrudeParcelCostAdmission(Guid Catalog, string Permission, bool Writing, DateTimeOffset Until) : ICommitAdmission
{
    public async Task RequireCommit(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(
            connection, "SELECT security.require_crude_parcel_cost_commit($1,$2,$3,$4)",
            Catalog, Permission, Writing, Until);
        await q.ExecuteNonQueryAsync(ct);
    }
}

// Managed store for F2 shared accounting-book coverage, four-eyes cost-policy publication,
// parcel cost-scope enrollment and finance dispatch/void participation reads.
public sealed class CrudeParcelCostStore(PreviewDatabase database)
{
    public const string EngineVersion = CrudeParcelCostLedger.EngineVersion;
    private Guid Catalog => database.Manifest.CatalogId;
    private readonly OperationalBusinessContext contexts = new(database);

    private Task<JsonElement> Native(NpgsqlConnection c, string sql, CancellationToken ct, params object[] args) =>
        LifecycleNative.Read(c, sql, ct, args);

    private async Task<DateTimeOffset> Capture(NpgsqlConnection c, string permission, bool writing, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(
            c, "SELECT security.crude_parcel_cost_authority($1,$2,$3)", Catalog, permission, writing);
        var until = new DateTimeOffset((DateTime)(await q.ExecuteScalarAsync(ct))!);
        database.RegisterCommitAdmission(c, new CrudeParcelCostAdmission(Catalog, permission, writing, until));
        return until;
    }

    private async Task<string> Owner(NpgsqlConnection c, string permission, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(c, "SELECT security.crude_parcel_cost_owner($1,$2)", Catalog, permission);
        return (string)(await q.ExecuteScalarAsync(ct))!;
    }

    private async Task RequireOwner(NpgsqlConnection c, string permission, string expected, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expected) || expected != await Owner(c, permission, ct))
            throw new MarketDataException("crude_parcel_cost_owner_changed",
                "Return to the original account before submitting or reconciling this parcel cost operation.");
    }

    private static void RequireSource(JsonElement facts, ScheduleContext context, DateTimeOffset at, Guid? parcelId = null)
    {
        if (facts.Id("contextId") != context.ContextId ||
            TradingInstant.Parse(facts.Text("asOf"), "crude_parcel_cost_source") != at ||
            TradingInstant.Parse(facts.Text("knownAt"), "crude_parcel_cost_source") !=
                TradingInstant.Parse(context.KnownAt, "crude_parcel_cost_source"))
            throw new MarketDataException("crude_parcel_cost_source",
                "The parcel cost read did not match its certified temporal context.");
        if (parcelId is { } expectedParcel && facts.Id("parcelId") != expectedParcel)
            throw new MarketDataException("crude_parcel_cost_source",
                "The parcel cost read did not match the requested parcel identity.");
    }

    public async Task<object> Read(
        NpgsqlConnection c, CrudeParcelCostReadRequest request, ScheduleContext? selected, CancellationToken ct)
    {
        if (request is null || request.ParcelId == Guid.Empty)
            throw CrudeParcelCostCommands.Invalid("Select an exact physical crude parcel.");
        await Capture(c, "ReadParcelCosts", false, ct);
        var scope = await contexts.Resolve(c, request.Context, selected, "crude_parcel_cost_context", ct);
        await contexts.BindResolved(c, scope, ct);
        var facts = await Native(c, "SELECT security.read_crude_parcel_cost_scope($1,$2)::text", ct, Catalog, request.ParcelId);
        RequireSource(facts, scope.Context, scope.At, request.ParcelId);
        return new
        {
            engineVersion = EngineVersion,
            ownerId = await Owner(c, "ReadParcelCosts", ct),
            context = scope.Context,
            at = scope.At,
            historical = !scope.Working,
            scope = facts
        };
    }

    public async Task<object> ReadGovernance(
        NpgsqlConnection c, CrudeParcelCostGovernanceReadRequest request, ScheduleContext? selected, CancellationToken ct)
    {
        if (request is null || request.Context is null)
            throw CrudeParcelCostCommands.Invalid("Bind the explicit operating business date and certified knowledge context.");
        var permission = await PreviewDatabase.HasPermission(c, "ManageAccountingPolicies", ct)
            ? "ManageAccountingPolicies"
            : "ReadParcelCosts";
        await Capture(c, permission, false, ct);
        var scope = await contexts.Resolve(c, request.Context, selected, "crude_parcel_cost_context", ct);
        await contexts.BindResolved(c, scope, ct);
        var governance = await Native(
            c, "SELECT security.read_crude_parcel_cost_governance($1,$2)::text", ct, Catalog, permission);
        RequireSource(governance, scope.Context, scope.At);
        return new
        {
            engineVersion = EngineVersion,
            ownerId = await Owner(c, permission, ct),
            context = scope.Context,
            at = scope.At,
            historical = !scope.Working,
            governance
        };
    }

    public async Task<object> Status(
        NpgsqlConnection c, FacilityStatusRequest request, string permission, CancellationToken ct)
    {
        if (request is null || request.OperationId == Guid.Empty)
            throw CrudeParcelCostCommands.Invalid("Supply a valid operation identity.");
        await Capture(c, permission, false, ct);
        await RequireOwner(c, permission, request.OwnerId, ct);
        var result = await Native(
            c, "SELECT security.crude_parcel_cost_status($1,$2,$3)::text", ct, Catalog, request.OperationId, permission);
        return new
        {
            engineVersion = EngineVersion,
            ownerId = await Owner(c, permission, ct),
            operationId = request.OperationId,
            found = result.GetProperty("found").GetBoolean(),
            kind = result.TryGetProperty("kind", out var k) ? k.GetString() : null,
            targetId = result.TryGetProperty("targetId", out var tid) ? tid : (JsonElement?)null,
            command = result.TryGetProperty("command", out var cmd) ? cmd : (JsonElement?)null,
            effectiveAt = result.TryGetProperty("effectiveAt", out var eff) ? eff.GetString() : null,
            outcome = result.TryGetProperty("outcome", out var outc) ? outc : (JsonElement?)null
        };
    }

    public async Task<object> Record(
        NpgsqlConnection c, CrudeParcelCostWriteRequest request, string expectedKind, string permission,
        ScheduleContext? selected, CancellationToken ct)
    {
        if (request is null || request.OperationId == Guid.Empty || request.Context is null)
            throw CrudeParcelCostCommands.Invalid();
        if (selected is not null || request.Context.KnowledgeMode != "current" || request.Context.Retained is not null)
            throw new MarketDataException("historical_read_only",
                "Return to working data before recording accounting-book, policy or parcel cost operations.");

        await Capture(c, permission, true, ct);
        await RequireOwner(c, permission, request.OwnerId, ct);
        var normalized = CrudeParcelCostCommands.Normalize(request.Command);
        if (normalized.Kind != expectedKind)
            throw CrudeParcelCostCommands.Invalid($"Expected command kind '{expectedKind}'.");
        var effectiveAt = TradingInstant.Parse(request.EffectiveAt, "crude_parcel_cost_input");
        if (!request.EffectiveAt.EndsWith('Z'))
            throw CrudeParcelCostCommands.Invalid("Use an explicit UTC effective instant ending in Z.");
        if (DateOnly.FromDateTime(effectiveAt.UtcDateTime) != DateWorkspace.Date(request.Context.EffectiveOn))
            throw CrudeParcelCostCommands.Invalid("Effective instant must fall on the selected UTC operating date.");

        var scope = await contexts.Resolve(c, request.Context, selected, "crude_parcel_cost_context", ct);
        var contextId = scope.Context.ContextId ?? throw new MarketDataException("crude_parcel_cost_context",
            "Retain the certified operating context identity.");

        var outcome = await Native(
            c, "SELECT security.record_crude_parcel_cost_command($1,$2,$3,$4::jsonb,$5,$6)::text", ct,
            Catalog, request.OperationId, normalized.Kind, normalized.Command.GetRawText(), effectiveAt, contextId);

        return new
        {
            engineVersion = EngineVersion,
            ownerId = request.OwnerId,
            operationId = request.OperationId,
            kind = normalized.Kind,
            context = scope.Context,
            at = scope.At,
            effectiveAt,
            command = normalized.Command,
            outcome,
            acknowledgement = !outcome.GetProperty("changed").GetBoolean()
        };
    }

    public static string Refusal(string code) => code switch
    {
        "crude_parcel_cost_denied" => "Current parcel-cost or accounting-policy authority is required for this operation.",
        "crude_parcel_cost_self_approval" => "Policy publication requires approval by a different accountable human principal from the preparer.",
        "crude_parcel_cost_owner_changed" => "Return to the original account before submitting or reconciling this parcel cost operation.",
        "crude_parcel_cost_stale" => "The parcel, accounting-book coverage, policy approval or source head changed. Refresh and review current state.",
        "crude_parcel_cost_conflict" => "This accounting book, policy version, parcel enrollment or operation identity already exists with different terms.",
        "crude_parcel_cost_backdated" => "This operation cannot take effect earlier than the latest affected parcel, coverage or policy head.",
        "crude_parcel_cost_coverage_locked" => "Cannot remove a trading book from accounting coverage while an enrolled parcel still pins it.",
        "crude_parcel_cost_book" => "Purchase, reservations and dispatches for an enrolled parcel must belong to its admitted trading book.",
        "crude_parcel_cost_scope" => "This mutation violates the enrolled parcel's structural quantity, split, release or fulfillment constraints.",
        "crude_parcel_cost_ineligible" => "First-profile enrollment requires one unsplit whole fixed-price owned receipt with zero dispatches and no handling fee.",
        "crude_parcel_cost_unlinked_reservation" => "Adopt all existing native reservations into the parcel's D533 sale fulfillments before cost enrollment.",
        "crude_parcel_cost_policy" => "Select an active published parcel cost policy matching the accounting book's single trading book, currency and volume basis.",
        "crude_parcel_cost_source" => "The requested parcel, accounting book, policy or reference version is not visible in the selected context.",
        "crude_parcel_cost_context" => "Bind the explicit operating business date and certified knowledge context.",
        _ => "Supply complete explicit accounting-book, cost-policy or parcel cost enrollment fields and evidence."
    };
}
