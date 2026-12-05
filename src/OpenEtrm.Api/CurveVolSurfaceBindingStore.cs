using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Options;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolSurfaceBindingSetupRequest(Guid SnapshotId, ImmutableArray<CurveVolShockOwner> Owners = default);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolSurfaceBindingReadRequest([property: JsonRequired] ScheduleContext Context, DateTimeOffset AsOf, ImmutableArray<CurveVolShockOwner> Owners);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolSurfaceBindingHistoryRequest([property: JsonRequired] ScheduleContext Context, DateTimeOffset AsOf, CurveVolShockOwner Owner, int Offset, int Limit);

/// <summary>A dated revision of a curve's certified volatility source binding (direct curve marks or ATM listed option surface).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolSurfaceBindingCommand(
    Guid RequestId,
    CurveVolShockOwner Owner,
    int ExpectedRevision,
    string SourceMode,
    VolSurfaceProductRef? Product,
    string? CoordinateRule,
    string? SliceMatchingRule,
    DateTimeOffset? EffectiveAt,
    string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolSurfaceBindingRecordRequest([property: JsonRequired] ScheduleContext Context, DateTimeOffset AsOf, CurveVolSurfaceBindingCommand Command);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolSurfaceBindingStatusRequest(Guid RequestId);

public sealed record CurveVolSurfaceBindingRevision(
    Guid Id,
    CurveVolShockOwner Owner,
    int Revision,
    Guid? PreviousId,
    string SourceMode,
    VolSurfaceProductRef? Product,
    string? CoordinateRule,
    string? SliceMatchingRule,
    DateTimeOffset? EffectiveAt,
    DateTimeOffset KnownAt,
    string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProductName = null);

public sealed record CurveVolSurfaceBindingState(
    CurveVolShockOwner Stated,
    CurveVolShockOwner Owner,
    string Status,
    string SourceMode,
    CurveVolSurfaceBindingRevision? Selected,
    int HeadRevision);

/// <summary>Exact curve volatility binding pinned on a retained portfolio risk job.</summary>
public sealed record RetainedCurveVolSurfaceBinding(
    Guid DefinitionRevisionId,
    string CurveCode,
    Guid BindingId,
    int BindingRevision,
    string SourceMode,
    VolSurfaceProductRef? Product,
    string? CoordinateRule,
    string? SliceMatchingRule);

/// <summary>Worker-fenced curve binding payload returned by risk.read_job_curve_vol_bindings(job_id, token).</summary>
public sealed record WorkerCurveVolBinding(
    Guid DefinitionRevisionId,
    string CurveCode,
    Guid BindingId,
    int BindingRevision,
    string SourceMode,
    VolSurfaceProductRef? Product,
    string? CoordinateRule,
    string? SliceMatchingRule)
{
    internal RetainedCurveVolSurfaceBinding Retained => new(DefinitionRevisionId, CurveCode, BindingId, BindingRevision,
        SourceMode, Product, CoordinateRule, SliceMatchingRule);
}

public sealed record EligibleSurfaceOptionProduct(
    Guid ReferenceCatalogId,
    Guid ReferenceRevisionId,
    string Code,
    string Name,
    string CurrencyCode,
    string CommodityCode,
    string ExerciseStyle);

internal sealed record CurveVolSurfaceBindingAdmission(Guid Catalog, Guid Context, DateTimeOffset AsOf,
    ImmutableArray<CurveVolShockOwner> Owners, bool Writing, DateTimeOffset Until) : ICommitAdmission
{
    public async Task RequireCommit(NpgsqlConnection c, CancellationToken ct)
    {
        foreach (var owner in Owners)
        {
            await using var q = ScheduleStore.Command(c, "SELECT security.require_curve_vol_surface_binding_commit($1,$2,$3,$4::jsonb,$5,$6)",
                Catalog, Context, AsOf, JsonSerializer.Serialize(owner, CurveVolSurfaceBindingStore.Json), Writing, Until);
            await q.ExecuteNonQueryAsync(ct);
        }
    }
}

/// <summary>D512 Increment 8A (D537): reads and records certified curve-to-surface ATM (k = 0) bindings without ReadTrades,
/// and replays worker-fenced retained curve bindings.</summary>
internal sealed class CurveVolSurfaceBindingStore(PreviewDatabase database)
{
    internal static readonly JsonSerializerOptions Json = CurveMarkEditorEndpoints.Json;
    private Guid Catalog => database.Manifest.CatalogId;
    private static string Body<T>(T value) => JsonSerializer.Serialize(value, Json);
    private static Task<JsonElement> Result(NpgsqlConnection c, string sql, CancellationToken ct, params object[] values) =>
        LifecycleNative.Read(c, sql, ct, values);

    internal static void Map(RouteGroupBuilder api, PreviewDatabase database,
        Func<HttpContext, Func<PreviewSession, Task<IResult>>, Task<IResult>> locked, Func<PreviewSession, string> profile,
        Func<PreviewSession, Guid, InputFrame> frame)
    {
        var routes = api.MapGroup("/curve-vol-surface-bindings");
        var store = new CurveVolSurfaceBindingStore(database);
        void Post<TRequest, TResponse>(string route, Func<NpgsqlConnection, PreviewSession, TRequest, CancellationToken, Task<TResponse>> action)
            where TRequest : class
        {
            Task<IResult> Handle(HttpContext http) => locked(http, async session =>
            {
                var body = await http.Request.ReadFromJsonAsync<TRequest>(Json, http.RequestAborted)
                    ?? throw new JsonException("Supply the curve volatility surface binding request.");
                var result = await database.WithIdentity(profile(session), null, (c, ct) => action(c, session, body, ct), http.RequestAborted);
                return Results.Ok(result);
            });
            routes.MapPost(route, (Func<HttpContext, Task<IResult>>)Handle);
        }
        Post<CurveVolSurfaceBindingSetupRequest, object>("/setup", (c, s, r, ct) => store.Setup(c, s, frame(s, r.SnapshotId), r, ct));
        Post<CurveVolSurfaceBindingReadRequest, ImmutableArray<CurveVolSurfaceBindingState>>("/read", store.Read);
        Post<CurveVolSurfaceBindingHistoryRequest, JsonElement>("/history", store.History);
        Post<CurveVolSurfaceBindingRecordRequest, JsonElement>("/record", store.Record);
        Post<CurveVolSurfaceBindingStatusRequest, JsonElement>("/status", store.Status);
    }

    internal static CurveVolSurfaceBindingCommand NormalizeCommand(CurveVolSurfaceBindingCommand? command)
    {
        if (command is null || command.RequestId == Guid.Empty || command.ExpectedRevision < 0 || command.Owner is null ||
            string.IsNullOrWhiteSpace(command.Reason) || command.Reason.Trim().Length > 500)
            throw new MarketDataException("curve_vol_surface_binding_input", "State the request identity, curve owner, expected revision, volatility source mode and reason.");
        command.Owner.RequireValid();
        if (command.SourceMode == CurveVolatilityTermStructures.DirectCurveMarksMode)
        {
            if (command.Product is not null || command.CoordinateRule is not null || command.SliceMatchingRule is not null)
                throw new MarketDataException("curve_vol_surface_binding_input", "Direct curve marks mode must omit option product, coordinate rule and slice matching rule.");
            return command with { Reason = command.Reason.Trim() };
        }
        if (command.SourceMode == CurveVolatilityTermStructures.ListedSurfaceAtmMode)
        {
            var product = VolSurfaceBindingStore.NormalizeProduct(command.Product);
            if (command.CoordinateRule != CurveVolatilityTermStructures.AtmForwardCoordinateRule ||
                command.SliceMatchingRule != CurveVolatilityTermStructures.ExactDeliveryMonthSliceRule)
                throw new MarketDataException("curve_vol_surface_binding_input", "Listed surface ATM bindings require coordinate rule 'atm_forward_k0_v1' and slice matching rule 'exact_delivery_month_v1'.");
            return command with { Product = product, Reason = command.Reason.Trim() };
        }
        throw new MarketDataException("curve_vol_surface_binding_input", "Select a supported curve volatility source mode ('direct_curve_marks_v1' or 'listed_surface_atm_v1').");
    }

    internal static async Task<ImmutableArray<CurveVolSurfaceBindingState>> ReadActive(NpgsqlConnection c, Guid catalog, Guid contextId,
        DateTimeOffset asOf, ImmutableArray<CurveVolShockOwner> owners, CancellationToken ct)
    {
        if (owners.IsDefaultOrEmpty) return [];
        foreach (var owner in owners) owner.RequireValid();
        var rows = await Result(c, "SELECT security.read_curve_vol_surface_bindings($1,$2,$3,$4::jsonb)::text", ct,
            catalog, contextId, asOf, Body(owners));
        return rows.Deserialize<ImmutableArray<CurveVolSurfaceBindingState>>(Json);
    }

    internal static async Task<ImmutableDictionary<(Guid DefinitionRevisionId, string CurveCode), WorkerCurveVolBinding>>
        ReadWorkerBindings(NpgsqlConnection c, Guid jobId, Guid lease, JsonNode? expectedPinned, CancellationToken ct)
    {
        var expected = expectedPinned is null
            ? ImmutableArray<RetainedCurveVolSurfaceBinding>.Empty
            : expectedPinned.Deserialize<ImmutableArray<RetainedCurveVolSurfaceBinding>>(RiskJobs.Json);
        string raw;
        try
        {
            await using var cmd = ScheduleStore.Command(c, "SELECT risk.read_job_curve_vol_bindings($1,$2)::text", jobId, lease);
            raw = (string)(await cmd.ExecuteScalarAsync(ct))!;
        }
        catch (PostgresException p) when (p.SqlState == "P0001" && RefusalCode(p.MessageText))
        {
            throw new MarketDataException(p.MessageText, Refusal(p.MessageText), p);
        }
        var bindings = JsonSerializer.Deserialize<ImmutableArray<WorkerCurveVolBinding>>(raw, Json);
        if (bindings.Length != expected.Length ||
            !bindings.Select(b => b.Retained).SequenceEqual(expected))
            throw new MarketDataException("risk_job_input", "The worker-fenced curve volatility bindings differ from the job's admitted pins.");
        return bindings.ToImmutableDictionary(b => (b.DefinitionRevisionId, b.CurveCode));
    }

    internal static async Task RequireUnboundWorkerCurves(NpgsqlConnection c, Guid catalog, Guid definitionRevision,
        string[] curves, CancellationToken ct)
    {
        if(curves.Length==0)return;
        try
        {
            await using var command=ScheduleStore.Command(c,
                "SELECT risk.require_unbound_curve_volatility($1,$2,$3::text[])",catalog,definitionRevision,curves);
            await command.ExecuteNonQueryAsync(ct);
        }
        catch(PostgresException error) when(error.SqlState=="P0001"&&error.MessageText=="risk_job_input")
        {
            throw new MarketDataException("risk_job_input","The retained job omitted an in-force curve volatility binding.",error);
        }
    }

    private static async Task<ImmutableArray<EligibleSurfaceOptionProduct>> ReadEligibleProducts(NpgsqlConnection c, Guid refCatalog, Guid refRevision, CancellationToken ct)
    {
        var rows = await PreviewDatabase.Rows(c,
            """
            SELECT row_to_json(t)::text FROM (
              SELECT p.catalog_id AS reference_catalog_id, p.revision_id AS reference_revision_id,
                     p.code, p.name, fp.quote_currency_code AS currency_code,
                     coalesce(fp.commodity_code, '') AS commodity_code, p.exercise_style
              FROM ref_data.futures_option_products p
              JOIN ref_data.futures_products fp
                ON (fp.catalog_id, fp.revision_id, fp.code) = (p.catalog_id, p.revision_id, p.underlying_product_code)
              WHERE p.catalog_id = $1 AND p.revision_id = $2
              ORDER BY p.code
            ) t
            """,
            [refCatalog, refRevision], ct);
        return [.. rows.Select(r => new EligibleSurfaceOptionProduct(
            r.Id("reference_catalog_id"),
            r.Id("reference_revision_id"),
            r.Text("code"),
            r.Text("name"),
            r.Text("currency_code"),
            r.Text("commodity_code"),
            r.Text("exercise_style")))];
    }

    private async Task<DateTimeOffset> Deadline(NpgsqlConnection c, bool writing, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(c, "SELECT security.curve_vol_surface_binding_authority($1,$2)", Catalog, writing);
        return new((DateTime)(await q.ExecuteScalarAsync(ct))!);
    }

    internal async Task<object> Setup(NpgsqlConnection c, PreviewSession session, InputFrame frame, CurveVolSurfaceBindingSetupRequest request, CancellationToken ct)
    {
        var pin = session.MarketContext is { } historical ? PinnedContext.Retained(historical, frame) : PinnedContext.Current(frame);
        await pin.Bind(c, Catalog, ct);
        var known = pin.Context ?? await SelectedClose.Capture(c, database, frame, ct);
        var defRev = frame.Source?.DefinitionRevisionId ?? database.Manifest.RevisionId;
        var refCat = frame.Source?.ReferenceCatalogId ?? database.Manifest.ReferenceCatalogId;
        var refRev = frame.Source?.ReferenceRevisionId ?? database.Manifest.ReferenceRevisionId;
        var curves = await CurveVolShockDefaultStore.ReadEligibleCurves(c, Catalog, defRev, ct);
        var products = await ReadEligibleProducts(c, refCat, refRev, ct);
        var owners = !request.Owners.IsDefaultOrEmpty
            ? request.Owners
            : [.. curves.Select(cv => new CurveVolShockOwner(Catalog, cv.DefinitionRevisionId, cv.CurveCode))];
        ImmutableArray<CurveVolSurfaceBindingState> states;
        if (owners.IsDefaultOrEmpty)
        {
            _ = await Deadline(c, false, ct);
            states = [];
        }
        else
        {
            states = await Read(c, session, new(known, frame.At, owners), ct);
        }
        return new
        {
            context = known,
            asOf = frame.At,
            curves,
            products,
            states,
            sourceModes = new[]
            {
                new { id = CurveVolatilityTermStructures.DirectCurveMarksMode, label = "Direct curve marks" },
                new { id = CurveVolatilityTermStructures.ListedSurfaceAtmMode, label = "Listed option surface (ATM forward)" }
            },
            coordinateRule = CurveVolatilityTermStructures.AtmForwardCoordinateRule,
            sliceMatchingRule = CurveVolatilityTermStructures.ExactDeliveryMonthSliceRule,
            canEdit = session.MarketContext is null && await PreviewDatabase.HasPermission(c, "SealMarketDefinitions", ct)
        };
    }

    private async Task<ScheduleContext> Context(NpgsqlConnection c, PreviewSession? session, ScheduleContext selected,
        DateTimeOffset at, ImmutableArray<CurveVolShockOwner> owners, bool writing, DateTimeOffset until, CancellationToken ct)
    {
        if (selected is null)
            throw new MarketDataException("curve_vol_surface_binding_context", "Select the certified business instant and knowledge cutoff for this curve-to-surface binding.");
        if (owners.IsDefaultOrEmpty || owners.Length > 4096 || owners.Any(o => o is null))
            throw new MarketDataException("curve_vol_binding_owner", "Select the exact outright curves whose volatility surface bindings to read.");
        foreach (var owner in owners) owner.RequireValid();
        if (writing && session?.MarketContext is not null)
            throw new MarketDataException("historical_read_only", "Record a curve-to-surface binding from a working view.");
        var known = await new KnowledgeResolver(Catalog).Resolve(c, selected, ct);
        if (session?.MarketContext is { } historical && historical.ContextId != known.ContextId)
            throw new MarketDataException("curve_vol_surface_binding_context", "Use the selected historical context.");
        if (session?.MarketContext is not null) await known.ReadCut!.Bind(c, Catalog, known, ct);
        else if (writing) await known.ReadCut!.RegisterWriteSource(c, known, ct);
        var admission = new CurveVolSurfaceBindingAdmission(Catalog, known.ContextId!.Value, at, owners, writing, until);
        await admission.RequireCommit(c, ct);
        database.RegisterCommitAdmission(c, admission);
        return known;
    }

    private static async Task<ImmutableArray<CurveVolSurfaceBindingState>> AttachProductNames(
        NpgsqlConnection c, ImmutableArray<CurveVolSurfaceBindingState> states, CancellationToken ct)
    {
        var products = states
            .Select(s => s.Selected?.Product)
            .Where(p => p is not null)
            .Select(p => p!)
            .Distinct()
            .ToArray();
        if (products.Length == 0) return states;

        var names = new Dictionary<VolSurfaceProductRef, string>();
        foreach (var group in products.GroupBy(p => (p.ReferenceCatalogId, p.ReferenceRevisionId)))
        {
            var codes = group.Select(p => p.Code).Distinct(StringComparer.Ordinal).ToArray();
            var rows = await PreviewDatabase.Rows(c,
                """
                SELECT row_to_json(t)::text FROM (
                  SELECT code, name
                  FROM ref_data.futures_option_products
                  WHERE catalog_id = $1 AND revision_id = $2 AND code = ANY($3::text[])
                ) t
                """,
                [group.Key.ReferenceCatalogId, group.Key.ReferenceRevisionId, codes], ct);
            foreach (var row in rows)
                names[new VolSurfaceProductRef(group.Key.ReferenceCatalogId, group.Key.ReferenceRevisionId, row.Text("code"))] = row.Text("name");
        }
        if (names.Count == 0) return states;
        return [.. states.Select(s => s.Selected?.Product is { } prod && names.TryGetValue(prod, out var name)
            ? s with { Selected = s.Selected with { ProductName = name } }
            : s)];
    }

    internal async Task<ImmutableArray<CurveVolSurfaceBindingState>> Read(NpgsqlConnection c, PreviewSession? session,
        CurveVolSurfaceBindingReadRequest request, CancellationToken ct)
    {
        var until = await Deadline(c, false, ct);
        var known = await Context(c, session, request.Context, request.AsOf, request.Owners, false, until, ct);
        var states = await ReadActive(c, Catalog, known.ContextId!.Value, request.AsOf, request.Owners, ct);
        return await AttachProductNames(c, states, ct);
    }

    internal async Task<JsonElement> History(NpgsqlConnection c, PreviewSession session,
        CurveVolSurfaceBindingHistoryRequest request, CancellationToken ct)
    {
        var until = await Deadline(c, false, ct);
        var known = await Context(c, session, request.Context, request.AsOf, [request.Owner], false, until, ct);
        return await Result(c, "SELECT security.curve_vol_surface_binding_history($1,$2,$3,$4::jsonb,$5,$6)::text", ct,
            Catalog, known.ContextId!.Value, request.AsOf, Body(request.Owner), request.Offset, request.Limit);
    }

    internal async Task<JsonElement> Record(NpgsqlConnection c, PreviewSession session,
        CurveVolSurfaceBindingRecordRequest request, CancellationToken ct)
    {
        var command = NormalizeCommand(request.Command);
        var until = await Deadline(c, true, ct);
        var status = await Result(c, "SELECT security.curve_vol_surface_binding_status($1,$2)::text", ct, Catalog, command.RequestId);
        var selected = request.Context;
        var at = request.AsOf;
        if (status.Text("state") == "recorded")
        {
            selected = await status.GetProperty("sourceInputs").Deserialize<ReadInputCoordinates>(Json)!.Resolve(c, Catalog, ct);
            at = status.Instant("asOf");
        }
        var known = await Context(c, session, selected, at, [command.Owner], true, until, ct);
        return await Result(c, "SELECT security.record_curve_vol_surface_binding($1,$2,$3,$4::jsonb)::text", ct,
            Catalog, known.ContextId!.Value, at, Body(command));
    }

    internal async Task<JsonElement> Status(NpgsqlConnection c, PreviewSession session,
        CurveVolSurfaceBindingStatusRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty)
            throw new MarketDataException("curve_vol_surface_binding_input", "State the original request identity.");
        _ = await Deadline(c, true, ct);
        return await Result(c, "SELECT security.curve_vol_surface_binding_status($1,$2)::text", ct, Catalog, request.RequestId);
    }

    internal static bool RefusalCode(string code) => code.StartsWith("curve_vol_surface_binding", StringComparison.Ordinal)
        || code is "curve_vol_binding_owner" or "curve_vol_surface_bound_target"
            or "vol_surface_slice_missing" or "vol_surface_slice_ambiguous"
            or "vol_surface_atm_unfitted" or "vol_surface_atm_nonpositive";

    internal static string Refusal(string code) => code switch
    {
        "curve_vol_surface_binding_denied" => "Current market authority does not permit this curve-to-surface binding operation.",
        "curve_vol_surface_binding_source" => "Select a visible outright unit-multiplier curve and an option product from the same reference revision.",
        "curve_vol_surface_binding_incompatible" => "The selected listed option product's underlying futures quote currency does not match this curve's quote currency.",
        "curve_vol_surface_binding_context" => "Select the certified business instant and knowledge cutoff for this curve-to-surface binding.",
        "curve_vol_binding_owner" => "Select the exact market definition revision and curve code.",
        "curve_vol_surface_binding_missing" => "The pinned curve volatility surface binding is unavailable at this context.",
        "curve_vol_surface_binding_stale" => "Reload the curve's current volatility surface binding revision before proceeding.",
        "curve_vol_surface_binding_request_conflict" => "This request identity already recorded another curve-to-surface binding command.",
        "curve_vol_surface_binding_time" => "A curve-to-surface binding revision cannot take effect before the revision it follows.",
        "curve_vol_surface_bound_target" => "This curve is bound to a listed option volatility surface; shock the bound option surface instead of a separate curve volatility target.",
        "vol_surface_slice_missing" => "The bound listed option surface has no expiry slice matching the required delivery month.",
        "vol_surface_slice_ambiguous" => "The bound listed option surface has multiple expiry slices matching the same delivery month.",
        "vol_surface_atm_unfitted" => "The bound listed option surface expiry slice for this delivery month is not fitted; ATM curve bindings refuse gap expiries without fallback.",
        "vol_surface_atm_nonpositive" => "The fitted ATM (k = 0) volatility on the bound listed option surface is non-positive.",
        _ => "State the exact curve owner, expected revision, volatility source mode, compatible option product (for ATM surface mode), effective instant and reason."
    };
}
