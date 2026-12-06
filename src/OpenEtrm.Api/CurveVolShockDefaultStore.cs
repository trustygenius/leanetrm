using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Options;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolShockDefaultSetupRequest(Guid SnapshotId, ImmutableArray<CurveVolShockOwner> Owners = default);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolShockDefaultReadRequest([property: JsonRequired] ScheduleContext Context, DateTimeOffset AsOf, ImmutableArray<CurveVolShockOwner> Owners);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolShockDefaultHistoryRequest([property: JsonRequired] ScheduleContext Context, DateTimeOffset AsOf, CurveVolShockOwner Owner, int Offset, int Limit);

/// <summary>A dated revision of an outright curve's default volatility shock (D512 Increment 8A / D537).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolShockDefaultCommand(Guid RequestId, CurveVolShockOwner Owner, int ExpectedRevision, VolSurfaceShockDefault Default,
    DateTimeOffset? EffectiveAt, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolShockDefaultRecordRequest([property: JsonRequired] ScheduleContext Context, DateTimeOffset AsOf, CurveVolShockDefaultCommand Command);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveVolShockDefaultStatusRequest(Guid RequestId);

public sealed record CurveVolShockDefaultRevision(Guid Id, CurveVolShockOwner Owner, int Revision, Guid? PreviousId, VolSurfaceShockDefault Default,
    DateTimeOffset? EffectiveAt, DateTimeOffset KnownAt, string Reason);

public sealed record CurveVolShockDefaultState(CurveVolShockOwner Stated, CurveVolShockOwner Owner, string Status,
    CurveVolShockDefaultRevision? Selected, int HeadRevision);

public sealed record EligibleVolatilityCurve(
    Guid DefinitionRevisionId,
    string CurveCode,
    string CurveName,
    string CommodityCode,
    string CurrencyCode,
    Guid ReferenceCatalogId,
    Guid ReferenceRevisionId);

internal sealed record CurveVolShockDefaultAdmission(Guid Catalog, Guid Context, DateTimeOffset AsOf, ImmutableArray<CurveVolShockOwner> Owners,
    bool Writing, DateTimeOffset Until) : ICommitAdmission
{
    public async Task RequireCommit(NpgsqlConnection c, CancellationToken ct)
    {
        foreach (var owner in Owners)
        {
            await using var q = ScheduleStore.Command(c, "SELECT security.require_curve_vol_shock_default_commit($1,$2,$3,$4::jsonb,$5,$6)",
                Catalog, Context, AsOf, JsonSerializer.Serialize(owner, CurveVolShockDefaultStore.Json), Writing, Until);
            await q.ExecuteNonQueryAsync(ct);
        }
    }
}

/// <summary>D512 Increment 8A (D537): reads and records dated default volatility shocks owned by outright curves without ReadTrades.</summary>
internal sealed class CurveVolShockDefaultStore(PreviewDatabase database)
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
        var routes = api.MapGroup("/curve-vol-shock-defaults");
        var store = new CurveVolShockDefaultStore(database);
        void Post<TRequest, TResponse>(string route, Func<NpgsqlConnection, PreviewSession, TRequest, CancellationToken, Task<TResponse>> action)
            where TRequest : class
        {
            Task<IResult> Handle(HttpContext http) => locked(http, async session =>
            {
                var body = await http.Request.ReadFromJsonAsync<TRequest>(Json, http.RequestAborted)
                    ?? throw new JsonException("Supply the curve volatility shock default request.");
                var result = await database.WithIdentity(profile(session), null, (c, ct) => action(c, session, body, ct), http.RequestAborted);
                return Results.Ok(result);
            });
            routes.MapPost(route, (Func<HttpContext, Task<IResult>>)Handle);
        }
        Post<CurveVolShockDefaultSetupRequest, object>("/setup", (c, s, r, ct) => store.Setup(c, s, frame(s, r.SnapshotId), r, ct));
        Post<CurveVolShockDefaultReadRequest, ImmutableArray<CurveVolShockDefaultState>>("/read", store.Read);
        Post<CurveVolShockDefaultHistoryRequest, JsonElement>("/history", store.History);
        Post<CurveVolShockDefaultRecordRequest, JsonElement>("/record", store.Record);
        Post<CurveVolShockDefaultStatusRequest, JsonElement>("/status", store.Status);
    }

    internal static CurveVolShockDefaultCommand NormalizeCommand(CurveVolShockDefaultCommand? command)
    {
        if (command is null || command.RequestId == Guid.Empty || command.ExpectedRevision < 0 || command.Owner is null || command.Default is null ||
            string.IsNullOrWhiteSpace(command.Reason) || command.Reason.Trim().Length > 500)
            throw new MarketDataException("curve_vol_shock_default_input", "State the request identity, the expected revision, the default shock and a reason.");
        command.Owner.RequireValid();
        var stated = command.Default.Normalize();
        return command with { Default = stated, Reason = command.Reason.Trim() };
    }

    internal static async Task<ImmutableArray<CurveVolShockDefaultState>> ReadActive(NpgsqlConnection c, Guid catalog, Guid contextId,
        DateTimeOffset asOf, ImmutableArray<CurveVolShockOwner> owners, CancellationToken ct)
    {
        if (owners.IsDefaultOrEmpty) return [];
        foreach (var owner in owners) owner.RequireValid();
        var rows = await Result(c, "SELECT security.read_curve_vol_shock_defaults($1,$2,$3,$4::jsonb)::text", ct,
            catalog, contextId, asOf, Body(owners));
        return rows.Deserialize<ImmutableArray<CurveVolShockDefaultState>>(Json);
    }

    internal static async Task<ImmutableArray<EligibleVolatilityCurve>> ReadEligibleCurves(NpgsqlConnection c, Guid catalog, Guid definitionRevisionId, CancellationToken ct)
    {
        var rows = await PreviewDatabase.Rows(c,
            """
            SELECT row_to_json(t)::text FROM (
              SELECT c.revision_id AS definition_revision_id, c.code AS curve_code,
                     coalesce(nullif(btrim(c.name),''), c.code) AS curve_name,
                     c.commodity_code, q.currency_code,
                     c.reference_catalog_id, c.reference_revision_id
              FROM market_data.curves c
              JOIN ref_data.quote_specifications q
                ON (q.catalog_id, q.revision_id, q.code) = (c.reference_catalog_id, c.reference_revision_id, c.quote_code)
              WHERE c.catalog_id = $1 AND c.revision_id = $2
                AND q.kind = 'outright' AND q.multiplier = 1
              ORDER BY c.code
            ) t
            """,
            [catalog, definitionRevisionId], ct);
        return [.. rows.Select(r => new EligibleVolatilityCurve(
            r.Id("definition_revision_id"),
            r.Text("curve_code"),
            r.Text("curve_name"),
            r.Text("commodity_code"),
            r.Text("currency_code"),
            r.Id("reference_catalog_id"),
            r.Id("reference_revision_id")))];
    }

    private async Task<DateTimeOffset> Deadline(NpgsqlConnection c, bool writing, CancellationToken ct)
    {
        await using var q = ScheduleStore.Command(c, "SELECT security.curve_vol_shock_default_authority($1,$2)", Catalog, writing);
        return new((DateTime)(await q.ExecuteScalarAsync(ct))!);
    }

    internal async Task<object> Setup(NpgsqlConnection c, PreviewSession session, InputFrame frame, CurveVolShockDefaultSetupRequest request, CancellationToken ct)
    {
        var pin = session.MarketContext is { } historical ? PinnedContext.Retained(historical, frame) : PinnedContext.Current(frame);
        await pin.Bind(c, Catalog, ct);
        var known = pin.Context ?? await SelectedClose.Capture(c, database, frame, ct);
        var defRev = frame.Source?.DefinitionRevisionId ?? database.Manifest.RevisionId;
        var curves = await ReadEligibleCurves(c, Catalog, defRev, ct);
        var owners = !request.Owners.IsDefaultOrEmpty
            ? request.Owners
            : [.. curves.Select(cv => new CurveVolShockOwner(Catalog, cv.DefinitionRevisionId, cv.CurveCode))];
        ImmutableArray<CurveVolShockDefaultState> states;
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
            states,
            canEdit = session.MarketContext is null && await PreviewDatabase.HasPermission(c, "WriteMarketDefinitions", ct),
            bases = VolSurfaceShockDefault.AuthoringBases
        };
    }

    private async Task<ScheduleContext> Context(NpgsqlConnection c, PreviewSession? session, ScheduleContext selected,
        DateTimeOffset at, ImmutableArray<CurveVolShockOwner> owners, bool writing, DateTimeOffset until, CancellationToken ct)
    {
        if (selected is null)
            throw new MarketDataException("curve_vol_shock_default_context", "Select the certified business instant and knowledge cutoff for this curve volatility shock default.");
        if (owners.IsDefaultOrEmpty || owners.Length > 4096 || owners.Any(o => o is null))
            throw new MarketDataException("curve_vol_shock_owner", "Select the exact outright curves whose volatility defaults to read.");
        foreach (var owner in owners) owner.RequireValid();
        if (writing && session?.MarketContext is not null)
            throw new MarketDataException("historical_read_only", "Record a curve volatility shock default from a working view.");
        var known = await new KnowledgeResolver(Catalog).Resolve(c, selected, ct);
        if (session?.MarketContext is { } historical && historical.ContextId != known.ContextId)
            throw new MarketDataException("curve_vol_shock_default_context", "Use the selected historical context.");
        if (session?.MarketContext is not null) await known.ReadCut!.Bind(c, Catalog, known, ct);
        else if (writing) await known.ReadCut!.RegisterWriteSource(c, known, ct);
        var admission = new CurveVolShockDefaultAdmission(Catalog, known.ContextId!.Value, at, owners, writing, until);
        await admission.RequireCommit(c, ct);
        database.RegisterCommitAdmission(c, admission);
        return known;
    }

    internal async Task<ImmutableArray<CurveVolShockDefaultState>> Read(NpgsqlConnection c, PreviewSession? session,
        CurveVolShockDefaultReadRequest request, CancellationToken ct)
    {
        var until = await Deadline(c, false, ct);
        var known = await Context(c, session, request.Context, request.AsOf, request.Owners, false, until, ct);
        return await ReadActive(c, Catalog, known.ContextId!.Value, request.AsOf, request.Owners, ct);
    }

    internal async Task<JsonElement> History(NpgsqlConnection c, PreviewSession session,
        CurveVolShockDefaultHistoryRequest request, CancellationToken ct)
    {
        var until = await Deadline(c, false, ct);
        var known = await Context(c, session, request.Context, request.AsOf, [request.Owner], false, until, ct);
        return await Result(c, "SELECT security.curve_vol_shock_default_history($1,$2,$3,$4::jsonb,$5,$6)::text", ct,
            Catalog, known.ContextId!.Value, request.AsOf, Body(request.Owner), request.Offset, request.Limit);
    }

    internal async Task<JsonElement> Record(NpgsqlConnection c, PreviewSession session,
        CurveVolShockDefaultRecordRequest request, CancellationToken ct)
    {
        var command = NormalizeCommand(request.Command);
        var until = await Deadline(c, true, ct);
        var status = await Result(c, "SELECT security.curve_vol_shock_default_status($1,$2)::text", ct, Catalog, command.RequestId);
        var selected = request.Context;
        var at = request.AsOf;
        if (status.Text("state") == "recorded")
        {
            selected = await status.GetProperty("sourceInputs").Deserialize<ReadInputCoordinates>(Json)!.Resolve(c, Catalog, ct);
            at = status.Instant("asOf");
        }
        var known = await Context(c, session, selected, at, [command.Owner], true, until, ct);
        return await Result(c, "SELECT security.record_curve_vol_shock_default($1,$2,$3,$4::jsonb)::text", ct,
            Catalog, known.ContextId!.Value, at, Body(command));
    }

    internal async Task<JsonElement> Status(NpgsqlConnection c, PreviewSession session,
        CurveVolShockDefaultStatusRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty)
            throw new MarketDataException("curve_vol_shock_default_input", "State the original request identity.");
        _ = await Deadline(c, true, ct);
        return await Result(c, "SELECT security.curve_vol_shock_default_status($1,$2)::text", ct, Catalog, request.RequestId);
    }

    internal static string Refusal(string code) => code switch
    {
        "curve_vol_shock_default_denied" => "Current market authority does not permit this curve volatility shock default operation.",
        "curve_vol_shock_default_source" => "Select a visible outright unit-multiplier curve known at the selected cutoff.",
        "curve_vol_shock_default_context" => "Select the certified business instant and knowledge cutoff for this curve volatility shock default.",
        "curve_vol_shock_owner" => "Select the exact market definition revision and curve code.",
        "curve_vol_shock_default_stale" => "Reload the curve's current volatility shock default revision before proceeding.",
        "curve_vol_shock_default_request_conflict" => "This request identity already recorded another curve volatility shock default command.",
        "curve_vol_shock_default_time" => "A curve volatility shock default revision cannot take effect before the revision it follows.",
        _ => "State an absolute (0 < amount < 1) or relative (0 < amount < 0.5) volatility shock with an exact half step, an effective instant and a reason."
    };
}
