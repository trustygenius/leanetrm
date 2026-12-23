using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Analytics;
using OpenEtrm.Shared.Temporal;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiContextResolveRequest(
    [property: JsonRequired] string Mode,
    [property: JsonRequired] string EffectiveOn,
    string? KnownAt = null,
    string? TimeZone = null,
    int? KnownThrough = null,
    string? RestoreKey = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiClosesRequest(
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] int Limit);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiCloseHistoryRequest(
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] string Session,
    [property: JsonRequired] DateOnly BusinessDate);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiMarketNavigationRequest(
    [property: JsonRequired] ApiContextInput Context,
    Guid? CloseId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiCurveEvaluateRequest(
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] Guid CloseId,
    [property: JsonRequired] string Curve,
    bool IncludeSources = false,
    CurveDisplaySelection? ContractDisplay = null,
    string? SourceScope = null,
    string? DefinitionScope = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiCurveShapesRequest(
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] Guid CloseId,
    [property: JsonRequired] ImmutableArray<string> Curves,
    CurveDisplaySelection? ContractDisplay = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiCurveHistoryRequest(
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] Guid CloseId,
    [property: JsonRequired] string Curve,
    [property: JsonRequired] string RevisionPolicy,
    Guid? ContractId = null,
    Guid? SeriesId = null,
    ImmutableArray<OverlayRequest>? Overlays = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiTradingDirectoryRequest(
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] Guid CloseId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiTradingPositionsRequest(
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] Guid CloseId,
    [property: JsonRequired] ImmutableArray<Guid> BookIds,
    [property: JsonRequired] ImmutableArray<Guid> PortfolioIds,
    [property: JsonRequired] int Offset,
    [property: JsonRequired] int Limit);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiTradingBlotterRequest(
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] Guid CloseId,
    [property: JsonRequired] FuturesBlotterView View);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiTradeReadRequest(
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] Guid CloseId,
    [property: JsonRequired] Guid TradeId,
    int? Revision = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiRiskCatalogRequest(
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] Guid CloseId,
    [property: JsonRequired] ImmutableArray<Guid> BookIds,
    [property: JsonRequired] ImmutableArray<Guid> PortfolioIds,
    ImmutableArray<Guid>? TradeIds = null,
    PortfolioValuationPolicy? PricingPolicy = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiRiskCalculateRequest(
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] Guid CloseId,
    [property: JsonRequired] ImmutableArray<Guid> BookIds,
    [property: JsonRequired] ImmutableArray<Guid> PortfolioIds,
    [property: JsonRequired] ImmutableArray<CurveBumpRequest> Bumps,
    [property: JsonRequired] string Convention,
    [property: JsonRequired] string NumericalPolicy,
    [property: JsonRequired] PortfolioValuationPolicy PricingPolicy,
    string? Detail = null,
    ImmutableArray<CurveShiftRequest> Stress = default,
    ImmutableArray<Guid>? TradeIds = null,
    PortfolioJointRiskRequest? Joint = null,
    PortfolioParametricRequest? Parametric = null,
    PortfolioHistoricalRequest? Historical = null,
    PortfolioMonteCarloRequest? MonteCarlo = null,
    PortfolioEconomicRiskRequest? Economic = null,
    ImmutableArray<VolSurfaceBumpRequest>? VolatilityBumps = null,
    ImmutableArray<VolSurfaceShiftRequest>? VolatilityStress = null,
    string? VolatilityDynamics = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiRiskJobSubmitRequest(
    [property: JsonRequired] Guid RequestId,
    [property: JsonRequired] ApiContextInput Context,
    [property: JsonRequired] Guid CloseId,
    [property: JsonRequired] ImmutableArray<Guid> BookIds,
    [property: JsonRequired] ImmutableArray<Guid> PortfolioIds,
    [property: JsonRequired] ImmutableArray<CurveBumpRequest> Bumps,
    [property: JsonRequired] string Convention,
    [property: JsonRequired] string NumericalPolicy,
    [property: JsonRequired] PortfolioValuationPolicy PricingPolicy,
    string? Detail = null,
    ImmutableArray<CurveShiftRequest> Stress = default,
    ImmutableArray<Guid>? TradeIds = null,
    PortfolioJointRiskRequest? Joint = null,
    PortfolioParametricRequest? Parametric = null,
    PortfolioHistoricalRequest? Historical = null,
    PortfolioMonteCarloRequest? MonteCarlo = null,
    PortfolioEconomicRiskRequest? Economic = null,
    ImmutableArray<VolSurfaceBumpRequest>? VolatilityBumps = null,
    ImmutableArray<VolSurfaceShiftRequest>? VolatilityStress = null,
    string? VolatilityDynamics = null,
    RiskJobRun? Run = null)
{
    internal SubmitPortfolioRiskJob ToSubmitJob(Guid contextId) => new(
        RequestId,
        new PortfolioRiskRequest(
            new FuturesReadRequest(CloseId, TradingBlotter.Convention, "retained", contextId),
            BookIds,
            PortfolioIds,
            Bumps,
            Convention,
            NumericalPolicy,
            PricingPolicy,
            Detail,
            Stress.IsDefault ? [] : Stress,
            TradeIds,
            Joint,
            Parametric,
            Historical,
            MonteCarlo,
            Economic,
            VolatilityBumps,
            VolatilityStress,
            VolatilityDynamics),
        Run);
}

// Stateless v1 programmatic API and admin token management routes. Every programmatic
// request authenticates with a scoped bearer token, resolves explicit temporal coordinates
// per request, and reuses the exact managed market, trading and risk operations.
public static class ProgrammaticApi
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new ExactDecimalJsonConverter() }
    };

    private static readonly ImmutableArray<string> MarketPermissions = ["ReadMarketData"];
    private static readonly ImmutableArray<string> TradingPermissions = ["ReadMarketData", "ReadTrades"];
    private static readonly ImmutableArray<string> RiskPermissions = ["ReadMarketData", "ReadTrades", "RunScenario"];

    public static void MapAdmin(
        RouteGroupBuilder api,
        PreviewDatabase database,
        Func<HttpContext, Func<PreviewSession, Task<IResult>>, Task<IResult>> locked,
        Func<PreviewSession, string> profile)
    {
        api.MapGet("/admin/tokens", (Func<HttpContext, Task<IResult>>)(c => locked(c, session =>
            database.WithIdentity(profile(session), "ManageAccess", async (connection, ct) =>
            {
                await using var command = ScheduleStore.Command(connection, "SELECT security.list_api_tokens()::text");
                return Results.Ok(JsonSerializer.Deserialize<JsonElement>((string)(await command.ExecuteScalarAsync(ct))!));
            }, c.RequestAborted))));

        api.MapGet("/admin/tokens/schema", (Func<HttpContext, Task<IResult>>)(c => locked(c, session =>
            database.WithIdentity(profile(session), "ManageAccess", async (connection, ct) =>
            {
                await using var command = ScheduleStore.Command(
                    connection,
                    "SELECT security.has_permission('ManageIdentities') AND security.has_permission('ManageAccess')");
                if (!Equals(await command.ExecuteScalarAsync(ct), true))
                    throw new PreviewDeniedException();
                return Results.Ok(ProgrammaticSchema.Build());
            }, c.RequestAborted))));

        api.MapPost("/admin/tokens", (HttpContext c, ApiTokenIssueRequest body) => locked(c, async session =>
        {
            if (body.OperationId == Guid.Empty || body.PrincipalId == Guid.Empty
                || !ProgrammaticAccess.IsPlainText(body.Name, 80))
                throw new MarketDataException("api_token_input", ProgrammaticAccess.Refusal("api_token_input"));
            var canonicalScopes = ProgrammaticAccess.ValidateScopes(body.Scopes);
            var expiresAt = TradingInstant.Parse(body.ExpiresAt, "api_token_expiry");
            var rawToken = ProgrammaticAccess.NewToken();
            var prefix = ProgrammaticAccess.TokenPrefix(rawToken);
            var digest = ProgrammaticAccess.TokenDigest(rawToken);
            c.Items["api_token_attempted"] = true;
            var outcome = await database.WithIdentity(profile(session), "ManageAccess", async (connection, ct) =>
            {
                await using var command = new NpgsqlCommand("SELECT security.issue_api_token($1,$2,$3,$4,$5,$6,$7)::text", connection);
                command.Parameters.AddWithValue(body.OperationId);
                command.Parameters.AddWithValue(body.PrincipalId);
                command.Parameters.AddWithValue(body.Name.Trim());
                command.Parameters.AddWithValue(prefix);
                command.Parameters.AddWithValue(digest);
                command.Parameters.AddWithValue(canonicalScopes.ToArray());
                command.Parameters.Add(new NpgsqlParameter { Value = expiresAt, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz });
                var json = (string)(await command.ExecuteScalarAsync(ct))!;
                return JsonNode.Parse(json)!.AsObject();
            }, c.RequestAborted, admission: Admission.Administration);
            var replayed = outcome["replayed"]!.GetValue<bool>();
            return Results.Ok(new
            {
                token = replayed ? null : rawToken,
                replayed,
                record = outcome["record"]
            });
        }));

        api.MapPost("/admin/tokens/{id:guid}/revoke", (HttpContext c, Guid id, ApiTokenRevokeRequest body) => locked(c, async session =>
        {
            if (id == Guid.Empty || body.OperationId == Guid.Empty
                || !ProgrammaticAccess.IsPlainText(body.Reason, 200))
                throw new MarketDataException("api_token_input", ProgrammaticAccess.Refusal("api_token_input"));
            c.Items["api_token_attempted"] = true;
            var outcome = await database.WithIdentity(profile(session), "ManageAccess", async (connection, ct) =>
            {
                await using var command = ScheduleStore.Command(connection,
                    "SELECT security.revoke_api_token($1,$2,$3)::text", body.OperationId, id, body.Reason.Trim());
                return JsonSerializer.Deserialize<JsonElement>((string)(await command.ExecuteScalarAsync(ct))!);
            }, c.RequestAborted, admission: Admission.Administration);
            return Results.Ok(outcome);
        }));
    }

    public static void MapV1(
        RouteGroupBuilder api,
        PreviewDatabase database,
        MarketReads marketReads,
        TradeReads tradeReads,
        PortfolioRiskPreview portfolioRisk)
    {
        var v1 = api.MapGroup("/v1");
        var catalog = database.Manifest.CatalogId;

        v1.MapGet("/whoami", async (HttpContext c) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            var permissions = await database.WithApiToken(identity.TokenDigest, (string?)null, async (connection, ct) =>
            {
                await using var command = ScheduleStore.Command(connection, "SELECT security.current_permissions()");
                return (string[])(await command.ExecuteScalarAsync(ct))!;
            }, c.RequestAborted);
            return Results.Ok(new
            {
                mode = database.Manifest.Mode,
                tenantId = identity.TenantId,
                workspaceId = identity.WorkspaceId,
                catalogId = catalog,
                token = new
                {
                    id = identity.TokenId,
                    name = identity.TokenName,
                    prefix = identity.TokenPrefix,
                    scopes = identity.Scopes,
                    expiresAt = identity.ExpiresAt
                },
                principal = new
                {
                    id = identity.PrincipalId,
                    kind = identity.PrincipalKind,
                    loginKind = identity.LoginKind,
                    login = identity.Login,
                    name = identity.Name
                },
                effectivePermissions = permissions
            });
        });

        v1.MapGet("/schema", async (HttpContext c) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            await database.WithApiToken(identity.TokenDigest, (string?)null, static (_, _) => Task.FromResult(true), c.RequestAborted);
            return Results.Ok(ProgrammaticSchema.Build());
        });

        v1.MapPost("/contexts/resolve", async (HttpContext c, ApiContextResolveRequest body) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            var capture = ValidateResolveRequest(body);
            return await database.WithApiToken(identity.TokenDigest, MarketPermissions, async (connection, ct) =>
            {
                var snapshot = await WorkspaceReadContext.Resolve(connection, catalog, capture, ct, body.RestoreKey, expose: false);
                if (body.KnownThrough is int prefix && prefix != snapshot.Context.KnownThrough)
                    throw new TemporalException("temporal_context", "The requested knowledge timestamp and publication prefix disagree.");
                return Results.Ok(new
                {
                    context = snapshot.Context,
                    coverageFrom = snapshot.CoverageFrom,
                    certifiedThrough = snapshot.CertifiedThrough,
                    restoreKey = snapshot.RestoreKey
                });
            }, c.RequestAborted);
        });

        v1.MapPost("/closes", async (HttpContext c, ApiClosesRequest body) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            RequireContext(body.Context);
            if (body.Limit is < 1 or > 128)
                throw new MarketDataException("preview_limit", "Choose an explicit close limit from 1 to 128.");
            return await database.WithApiToken(identity.TokenDigest, MarketPermissions, async (connection, ct) =>
            {
                KnowledgeSnapshot? snapshot = null;
                if (!body.Context.IsCurrent)
                {
                    snapshot = await ResolveExplicitContext(connection, catalog, body.Context, ct);
                    await PinnedContext.BindExact(connection, catalog, snapshot.Context, ct);
                }
                var frames = await MarketCloses.Frames(connection, catalog, snapshot?.Context.ContextId, ct, 128);
                var inForce = frames.Frames
                    .Where(static f => f.PpaBundle is null && f.Close?.ReplacedBy is null)
                    .ToArray();
                var selected = inForce.Length > body.Limit ? inForce[^body.Limit..] : inForce;
                var hasMore = frames.HasMore || inForce.Length > body.Limit;
                return Results.Ok(new
                {
                    context = snapshot?.Context,
                    restoreKey = snapshot?.RestoreKey,
                    limit = body.Limit,
                    hasMore,
                    closes = selected.Select(static f => new
                    {
                        closeId = f.OriginCloseId ?? f.Id,
                        name = f.Name,
                        at = f.At,
                        businessDate = f.BusinessDate,
                        session = f.Close?.Session,
                        sessionVersion = f.Close?.SessionVersion,
                        replacedBy = f.Close?.ReplacedBy,
                        definitionRevisionId = f.Source?.DefinitionRevisionId,
                        referenceCatalogId = f.Source?.ReferenceCatalogId,
                        referenceRevisionId = f.Source?.ReferenceRevisionId,
                        curves = f.CurveContracts.Keys.OrderBy(static k => k, StringComparer.Ordinal).ToArray()
                    }).ToArray()
                });
            }, c.RequestAborted);
        });

        v1.MapPost("/closes/history", async (HttpContext c, ApiCloseHistoryRequest body) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            RequireContext(body.Context);
            if (string.IsNullOrWhiteSpace(body.Session) || body.Session.Length > 64)
                throw new MarketDataException("pilot_close_input", "Specify an explicit close session code.");
            return await database.WithApiToken(identity.TokenDigest, MarketPermissions, async (connection, ct) =>
            {
                KnowledgeSnapshot? snapshot = null;
                if (!body.Context.IsCurrent)
                {
                    snapshot = await ResolveExplicitContext(connection, catalog, body.Context, ct);
                }
                var pin = snapshot is null ? PinnedContext.Current() : PinnedContext.Retained(snapshot.Context);
                var history = await MarketCloses.History(connection, catalog, pin, new(body.Session, body.BusinessDate), ct);
                return Results.Ok(new
                {
                    context = snapshot?.Context,
                    restoreKey = snapshot?.RestoreKey,
                    history
                });
            }, c.RequestAborted);
        });

        v1.MapPost("/market/navigation", async (HttpContext c, ApiMarketNavigationRequest body) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            RequireContext(body.Context);
            if (body.CloseId == Guid.Empty)
                throw new MarketDataException("snapshot_missing", "Supply a valid close identifier or omit closeId.");
            return await database.WithApiToken(identity.TokenDigest, MarketPermissions, async (connection, ct) =>
            {
                var (pin, snapshot) = await ResolveMarketPin(connection, catalog, body.Context, body.CloseId, ct);
                var navigation = await marketReads.Navigation(connection, pin, ct);
                return Results.Ok(new
                {
                    context = snapshot?.Context,
                    restoreKey = snapshot?.RestoreKey,
                    navigation
                });
            }, c.RequestAborted);
        });

        v1.MapPost("/curves/evaluate", async (HttpContext c, ApiCurveEvaluateRequest body) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            RequireContext(body.Context);
            RequireCloseId(body.CloseId);
            if (string.IsNullOrWhiteSpace(body.Curve))
                throw new MarketDataException("missing_curve", "Select an exact curve code.");
            if (body.SourceScope is not (null or AsyncReadProjections.CurveLineage))
                throw new MarketDataException("curve_scope", $"Unsupported sourceScope. Omit it or supply '{AsyncReadProjections.CurveLineage}'.");
            if (body.DefinitionScope is not (null or AsyncReadContract.CurveDependencies))
                throw new MarketDataException("curve_scope", $"Unsupported definitionScope. Omit it or supply '{AsyncReadContract.CurveDependencies}'.");
            return await database.WithApiToken(identity.TokenDigest, MarketPermissions, async (connection, ct) =>
            {
                var (pin, _) = await ResolveMarketPin(connection, catalog, body.Context, body.CloseId, ct);
                var read = await marketReads.Evaluate(
                    connection,
                    pin,
                    body.Curve,
                    ct,
                    includeWorkspace: false,
                    display: body.ContractDisplay,
                    curveLineage: body.SourceScope == AsyncReadProjections.CurveLineage,
                    scoped: body.DefinitionScope == AsyncReadContract.CurveDependencies);
                var request = new BuildRequest(pin.RequireFrame().Id, body.Curve, body.IncludeSources, false, body.ContractDisplay)
                {
                    SourceScope = body.SourceScope,
                    DefinitionScope = body.DefinitionScope
                };
                return Results.Ok(AsyncReadProjections.Curve(read, pin, request));
            }, c.RequestAborted);
        });

        v1.MapPost("/curves/shapes", async (HttpContext c, ApiCurveShapesRequest body) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            RequireContext(body.Context);
            RequireCloseId(body.CloseId);
            if (body.Curves.IsDefault)
                throw new MarketDataException("curve_shapes", $"Name from 1 to {MarketReads.MaximumShapedCurves} distinct curves.");
            return await database.WithApiToken(identity.TokenDigest, MarketPermissions, async (connection, ct) =>
            {
                var (pin, snapshot) = await ResolveMarketPin(connection, catalog, body.Context, body.CloseId, ct);
                var curves = await marketReads.CurveShapes(connection, pin, body.Curves, ct, body.ContractDisplay);
                return Results.Ok(new
                {
                    context = pin.Context,
                    restoreKey = snapshot?.RestoreKey,
                    closeId = body.CloseId,
                    curves
                });
            }, c.RequestAborted);
        });

        v1.MapPost("/curves/history", async (HttpContext c, ApiCurveHistoryRequest body) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            RequireContext(body.Context);
            RequireCloseId(body.CloseId);
            if (string.IsNullOrWhiteSpace(body.Curve))
                throw new MarketDataException("missing_curve", "Select an exact curve code.");
            if (body.Overlays is { IsDefault: false } overlays && overlays.Any(static o => o is null))
                throw new MarketDataException("history_overlays", "Overlay entries cannot be null.");
            var policy = HistoryRevisionPolicy.Require(body.RevisionPolicy);
            return await database.WithApiToken(identity.TokenDigest, MarketPermissions, async (connection, ct) =>
            {
                var (pin, _) = await ResolveMarketPin(connection, catalog, body.Context, body.CloseId, ct);
                var frame = pin.RequireFrame();
                var discovered = await MarketCloses.Frames(connection, catalog, pin.Context?.ContextId, ct, 128);
                ImmutableArray<InputFrame> frames =
                [
                    .. discovered.Frames.Where(f =>
                        f.PpaBundle is null
                        && f.Close?.ReplacedBy is null
                        && (frame.Close is not { } pinned || f.Close is null || f.Close.Session == pinned.Session))
                ];
                var points = await marketReads.History(connection, pin, frames, body.Curve, body.ContractId, body.SeriesId, policy, ct);
                return Results.Ok(AsyncReadProjections.History(
                    points,
                    pin,
                    new HistoryRequest(frame.Id, body.Curve, body.ContractId, body.SeriesId, policy, body.Overlays),
                    policy));
            }, c.RequestAborted);
        });

        v1.MapPost("/trading/directory", (HttpContext c, ApiTradingDirectoryRequest body) =>
            ExecuteTrading(c, database, body.Context, body.CloseId, scenario: false,
                (connection, view, ct) => tradeReads.Directory(connection, view, ct)));

        v1.MapPost("/trading/positions", (HttpContext c, ApiTradingPositionsRequest body) =>
        {
            RequireGuidArray(body.BookIds, "bookIds");
            RequireGuidArray(body.PortfolioIds, "portfolioIds");
            return ExecuteTrading(c, database, body.Context, body.CloseId, scenario: false,
                (connection, view, ct) => tradeReads.Positions(connection, view, body.BookIds, body.PortfolioIds, body.Offset, body.Limit, ct));
        });

        v1.MapPost("/trading/blotter", (HttpContext c, ApiTradingBlotterRequest body) =>
        {
            RequireTradingView(body.View);
            return ExecuteTrading(c, database, body.Context, body.CloseId, scenario: false,
                (connection, view, ct) => tradeReads.Blotter(connection, view, body.View, ct));
        });

        v1.MapPost("/trading/swaps/read", (HttpContext c, ApiTradeReadRequest body) =>
        {
            RequireTradeRead(body);
            return ExecuteTrading(c, database, body.Context, body.CloseId, scenario: false,
                (connection, view, ct) => tradeReads.SwapTrade(connection, view, body.TradeId, body.Revision, ct));
        });

        v1.MapPost("/trading/futures/read", (HttpContext c, ApiTradeReadRequest body) =>
        {
            RequireTradeRead(body);
            return ExecuteTrading(c, database, body.Context, body.CloseId, scenario: false,
                (connection, view, ct) => tradeReads.FuturesTrade(connection, view, body.TradeId, body.Revision, ct));
        });

        v1.MapPost("/risk/catalog", (HttpContext c, ApiRiskCatalogRequest body) =>
        {
            RequireGuidArray(body.BookIds, "bookIds");
            RequireGuidArray(body.PortfolioIds, "portfolioIds");
            return ExecuteTrading(c, database, body.Context, body.CloseId, scenario: true,
                (connection, view, ct) => tradeReads.Read(
                    connection,
                    view,
                    data => portfolioRisk.Catalog(
                        connection,
                        data,
                        view.CalculationFrame,
                        new PortfolioRiskCatalogRequest(
                            new FuturesReadRequest(body.CloseId, TradingBlotter.Convention, body.Context.IsCurrent ? "current" : "retained", body.Context.IsCurrent ? null : view.Context.ContextId),
                            body.BookIds,
                            body.PortfolioIds,
                            body.TradeIds,
                            body.PricingPolicy),
                        ct),
                    ct,
                    referenceScope: ReferenceReadScope.TradeValuation,
                    observationScope: ObservationReadScope.ExactPins));
        });

        v1.MapPost("/risk/calculate", (HttpContext c, ApiRiskCalculateRequest body) =>
        {
            RequireRiskInputs(body.BookIds, body.PortfolioIds, body.Bumps, body.Convention, body.NumericalPolicy, body.PricingPolicy);
            return ExecuteTrading(c, database, body.Context, body.CloseId, scenario: true,
                (connection, view, ct) => tradeReads.Read(
                    connection,
                    view,
                    data => portfolioRisk.Calculate(
                        connection,
                        data,
                        view.CalculationFrame,
                        new PortfolioRiskRequest(
                            new FuturesReadRequest(body.CloseId, TradingBlotter.Convention, body.Context.IsCurrent ? "current" : "retained", body.Context.IsCurrent ? null : view.Context.ContextId),
                            body.BookIds,
                            body.PortfolioIds,
                            body.Bumps,
                            body.Convention,
                            body.NumericalPolicy,
                            body.PricingPolicy,
                            body.Detail,
                            body.Stress.IsDefault ? [] : body.Stress,
                            body.TradeIds,
                            body.Joint,
                            body.Parametric,
                            body.Historical,
                            body.MonteCarlo,
                            body.Economic,
                            body.VolatilityBumps,
                            body.VolatilityStress,
                            body.VolatilityDynamics),
                        ct),
                    ct,
                    referenceScope: ReferenceReadScope.TradeValuation,
                    observationScope: ObservationReadScope.ExactPins));
        });

        v1.MapPost("/risk/jobs", async (HttpContext c, ApiRiskJobSubmitRequest body) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            if (body.RequestId == Guid.Empty)
                throw new MarketDataException("risk_job_context", "Supply a non-empty stable requestId.");
            RequireContext(body.Context);
            if (body.Context.Mode != "at")
                throw new MarketDataException("risk_job_context", "Durable risk jobs require an explicit pinned historical 'at' context with exact effectiveOn and UTC knownAt. Resolve coordinates via POST /api/v1/contexts/resolve first.");
            RequireCloseId(body.CloseId);
            RequireRiskInputs(body.BookIds, body.PortfolioIds, body.Bumps, body.Convention, body.NumericalPolicy, body.PricingPolicy);
            return await database.WithApiToken(identity.TokenDigest, RiskPermissions, async (connection, ct) =>
            {
                await RequireTradingAccess(connection, catalog, scenario: true, ct);
                var snapshot = await ResolveExplicitContext(connection, catalog, body.Context, ct);
                var submitJob = body.ToSubmitJob(snapshot.Context.ContextId!.Value);
                var prior = await RiskJobs.Replay(connection, catalog, submitJob, ct);
                if (prior is not null)
                {
                    await RequireTradingAccess(connection, catalog, scenario: true, ct);
                    return Results.Ok(prior);
                }
                await PinnedContext.BindExact(connection, catalog, snapshot.Context, ct);
                var frame = await LoadCloseFrame(connection, catalog, body.CloseId, snapshot.Context.ContextId, ct);
                await PinnedContext.Retained(snapshot.Context, frame).BindClose(connection, catalog, ct);
                var view = TradingView.Retained(frame, snapshot.Context);
                var submitted = await tradeReads.Read(
                    connection,
                    view,
                    data =>
                    {
                        c.Items["risk_job_attempted"] = true;
                        return RiskJobs.Submit(connection, database.Manifest, portfolioRisk, data, view.CalculationFrame, submitJob, ct);
                    },
                    ct,
                    referenceScope: ReferenceReadScope.TradeValuation,
                    observationScope: ObservationReadScope.ExactPins);
                await RequireTradingAccess(connection, catalog, scenario: true, ct);
                return Results.Ok(submitted);
            }, c.RequestAborted);
        });

        v1.MapGet("/risk/jobs", async (HttpContext c) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            return await database.WithApiToken(identity.TokenDigest, RiskPermissions, async (connection, ct) =>
                Results.Ok(await RiskJobs.List(connection, catalog, PortfolioRiskPreview.Convention, ct)), c.RequestAborted);
        });

        v1.MapGet("/risk/jobs/{id:guid}", async (HttpContext c, Guid id) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            if (id == Guid.Empty) throw new MarketDataException("risk_job_input", "Supply a valid risk job identifier.");
            return await database.WithApiToken(identity.TokenDigest, RiskPermissions, async (connection, ct) =>
                Results.Ok(await RiskJobs.Read(connection, catalog, id, ct, expectedConvention: PortfolioRiskPreview.Convention, expose: false)), c.RequestAborted);
        });

        v1.MapGet("/risk/jobs/{id:guid}/result/{digest}/{index:int}", async (HttpContext c, Guid id, string digest, int index) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            if (id == Guid.Empty || !ProgrammaticAccess.IsHexDigest(digest) || index < 0)
                throw new MarketDataException("risk_job_input", "Supply a valid risk job identifier, 64-character lowercase hex digest and nonnegative chunk index.");
            return await database.WithApiToken(identity.TokenDigest, RiskPermissions, async (connection, ct) =>
                Results.Ok(await RiskJobs.ReadChunk(connection, catalog, new AsyncReadReportChunk(id, digest, index), ct)), c.RequestAborted);
        });

        v1.MapPost("/risk/jobs/{id:guid}/cancel", async (HttpContext c, Guid id) =>
        {
            var identity = ProgrammaticAccess.Current(c);
            if (id == Guid.Empty) throw new MarketDataException("risk_job_input", "Supply a valid risk job identifier.");
            return await database.WithApiToken(identity.TokenDigest, RiskPermissions, async (connection, ct) =>
                Results.Ok(await RiskJobs.Read(connection, catalog, id, ct, cancel: true, expectedConvention: PortfolioRiskPreview.Convention, expose: false)), c.RequestAborted);
        });
    }

    private static ContextCaptureRequest ValidateResolveRequest(ApiContextResolveRequest body)
    {
        if (body.KnownThrough is < 0)
            throw new TemporalException("temporal_context", "KnownThrough must be nonnegative when supplied.");
        if (body.RestoreKey is not null && !ProgrammaticAccess.IsHexDigest(body.RestoreKey))
            throw new TemporalException("temporal_context", "RestoreKey must be a 64-character lowercase hex digest when supplied.");
        var day = DateWorkspace.Date(body.EffectiveOn);
        switch (body.Mode)
        {
            case "current":
                if (body.KnownAt is not null || body.TimeZone is not null || body.KnownThrough is not null || body.RestoreKey is not null)
                    throw new TemporalException("temporal_context", "Current mode cannot carry knownAt, timeZone, knownThrough or restoreKey.");
                return new(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null, "current");
            case "at":
                if (body.KnownAt is null || body.TimeZone is not null)
                    throw new TemporalException("temporal_context", "Historical 'at' mode requires explicit effectiveOn and UTC knownAt without timeZone.");
                _ = TradingInstant.Parse(body.KnownAt, "temporal_context");
                return new(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), body.KnownAt, "at");
            case "end_of_day":
                if (string.IsNullOrWhiteSpace(body.TimeZone) || body.KnownAt is not null)
                    throw new TemporalException("temporal_context", "Historical 'end_of_day' mode requires explicit effectiveOn and IANA timeZone without knownAt.");
                _ = UserTime.EndOfDay(day, body.TimeZone);
                return new(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null, "end_of_day", body.TimeZone);
            default:
                throw new TemporalException("temporal_context", "Choose an explicit context mode: 'current', 'at' or 'end_of_day'.");
        }
    }

    private static void RequireContext(ApiContextInput? context)
    {
        if (context is null)
            throw new TemporalException("temporal_context", "Supply an explicit temporal context ('current', 'at' or 'end_of_day').");
        context.Validate();
    }

    private static void RequireGuidArray(ImmutableArray<Guid> values, string field)
    {
        if (values.IsDefault)
            throw new MarketDataException("api_input", $"Supply an explicit array for '{field}' (use [] when empty).");
    }

    private static void RequireTradingView(FuturesBlotterView? view)
    {
        if (view is null || view.BookIds.IsDefault || view.PortfolioIds.IsDefault || view.GroupBy.IsDefault || view.Measures.IsDefault)
            throw new MarketDataException("blotter_view", "Supply a complete blotter view with explicit bookIds, portfolioIds, groupBy and measures arrays.");
    }

    private static void RequireRiskInputs(
        ImmutableArray<Guid> bookIds,
        ImmutableArray<Guid> portfolioIds,
        ImmutableArray<CurveBumpRequest> bumps,
        string? convention,
        string? numericalPolicy,
        PortfolioValuationPolicy? pricingPolicy)
    {
        RequireGuidArray(bookIds, "bookIds");
        RequireGuidArray(portfolioIds, "portfolioIds");
        if (bumps.IsDefault || bumps.Any(static b => b is null))
            throw new MarketDataException("risk_input", "Supply an explicit bumps array without null entries.");
        if (string.IsNullOrWhiteSpace(convention) || string.IsNullOrWhiteSpace(numericalPolicy) || pricingPolicy is null)
            throw new MarketDataException("risk_input", "Supply explicit convention, numericalPolicy and pricingPolicy.");
    }

    private static async Task<KnowledgeSnapshot> ResolveExplicitContext(
        NpgsqlConnection connection, Guid catalog, ApiContextInput input, CancellationToken ct)
    {
        var capture = input.ToCaptureRequest();
        var snapshot = await WorkspaceReadContext.Resolve(connection, catalog, capture, ct, input.RestoreKey, expose: false);
        if (input.KnownThrough is int prefix && prefix != snapshot.Context.KnownThrough)
            throw new TemporalException("temporal_context", "The requested knowledge timestamp and publication prefix disagree.");
        return snapshot;
    }

    private static async Task<(PinnedContext Pin, KnowledgeSnapshot? Snapshot)> ResolveMarketPin(
        NpgsqlConnection connection, Guid catalog, ApiContextInput input, Guid? closeId, CancellationToken ct)
    {
        if (input.IsCurrent)
        {
            var frame = closeId is { } id ? await LoadCloseFrame(connection, catalog, id, null, ct) : null;
            return (PinnedContext.Current(frame), null);
        }
        var snapshot = await ResolveExplicitContext(connection, catalog, input, ct);
        await PinnedContext.BindExact(connection, catalog, snapshot.Context, ct);
        var historicalFrame = closeId is { } close ? await LoadCloseFrame(connection, catalog, close, snapshot.Context.ContextId, ct) : null;
        return (PinnedContext.Retained(snapshot.Context, historicalFrame), snapshot);
    }

    private static async Task<InputFrame> LoadCloseFrame(
        NpgsqlConnection connection, Guid catalog, Guid closeId, Guid? contextId, CancellationToken ct)
    {
        var frame = await MarketCloses.Frame(connection, catalog, closeId, contextId, ct);
        if (frame.PpaBundle is not null)
            throw new MarketDataException("snapshot_inputs", "This exact bundle frame belongs to the bounded PPA consumer.");
        return frame;
    }

    private static void RequireCloseId(Guid closeId)
    {
        if (closeId == Guid.Empty)
            throw new MarketDataException("snapshot_missing", "Supply an explicit closeId from POST /api/v1/closes.");
    }

    private static void RequireTradeRead(ApiTradeReadRequest body)
    {
        if (body.TradeId == Guid.Empty)
            throw new MarketDataException("trade_input", "Supply a valid tradeId.");
        if (body.Revision is < 1)
            throw new MarketDataException("trade_input", "Revision must be a positive integer when supplied.");
    }

    private static async Task RequireTradingAccess(NpgsqlConnection connection, Guid catalog, bool scenario, CancellationToken ct)
    {
        await using var check = ScheduleStore.Command(connection,
            "SELECT security.trading_access($1,'ReadTrades') AND security.market_access($1,'ReadMarketData') AND (NOT $2 OR security.has_permission('RunScenario'))",
            catalog, scenario);
        if (!Equals(await check.ExecuteScalarAsync(ct), true)) throw new PreviewDeniedException();
    }

    // Stateless trading/risk execution: current mode captures knowledge in a short first
    // transaction (releasing the D420 publication gate before heavy valuation), while explicit
    // historical ('at'/'end_of_day') reads bind and evaluate in a single transaction.
    private static async Task<IResult> ExecuteTrading(
        HttpContext c,
        PreviewDatabase database,
        ApiContextInput? contextInput,
        Guid closeId,
        bool scenario,
        Func<NpgsqlConnection, TradingView, CancellationToken, Task<object>> operation)
    {
        var identity = ProgrammaticAccess.Current(c);
        RequireContext(contextInput);
        var validContext = contextInput!;
        RequireCloseId(closeId);
        var catalog = database.Manifest.CatalogId;
        var permissions = scenario ? RiskPermissions : TradingPermissions;

        if (validContext.IsCurrent)
        {
            var captured = await database.WithApiToken(identity.TokenDigest, permissions, async (connection, ct) =>
            {
                await RequireTradingAccess(connection, catalog, scenario, ct);
                var frame = await LoadCloseFrame(connection, catalog, closeId, null, ct);
                await PinnedContext.Current(frame).Bind(connection, catalog, ct);
                var day = TradingView.WorkingDate(frame).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var snapshot = await WorkspaceReadContext.Resolve(connection, catalog, new(day, null, "current"), ct, expose: false);
                await RequireTradingAccess(connection, catalog, scenario, ct);
                return (Frame: frame, Snapshot: snapshot);
            }, c.RequestAborted);

            return await database.WithApiToken(identity.TokenDigest, permissions, async (connection, ct) =>
            {
                await RequireTradingAccess(connection, catalog, scenario, ct);
                await PinnedContext.Current(captured.Frame).BindClose(connection, catalog, ct);
                var cut = captured.Snapshot.Context.ReadCut
                    ?? throw new TemporalException("temporal_context", "Captured read cut is unavailable.");
                await cut.Verify(connection, catalog, captured.Snapshot.Context, ct);
                await cut.Register(connection, captured.Snapshot.Context, ct);
                var view = new TradingView(captured.Frame, captured.Snapshot.Context, working: true);
                var value = await operation(connection, view, ct);
                await RequireTradingAccess(connection, catalog, scenario, ct);
                return Results.Ok(AttachTradingContext(value, view, captured.Snapshot.RestoreKey));
            }, c.RequestAborted);
        }

        return await database.WithApiToken(identity.TokenDigest, permissions, async (connection, ct) =>
        {
            await RequireTradingAccess(connection, catalog, scenario, ct);
            var snapshot = await ResolveExplicitContext(connection, catalog, validContext, ct);
            await PinnedContext.BindExact(connection, catalog, snapshot.Context, ct);
            var frame = await LoadCloseFrame(connection, catalog, closeId, snapshot.Context.ContextId, ct);
            await PinnedContext.Retained(snapshot.Context, frame).BindClose(connection, catalog, ct);
            var view = TradingView.Retained(frame, snapshot.Context);
            var value = await operation(connection, view, ct);
            await RequireTradingAccess(connection, catalog, scenario, ct);
            return Results.Ok(AttachTradingContext(value, view, snapshot.RestoreKey));
        }, c.RequestAborted);
    }

    private static JsonObject AttachTradingContext(object value, TradingView view, string? restoreKey)
    {
        var response = JsonNode.Parse(JsonSerializer.Serialize(value, Json))!.AsObject();
        response["context"] = JsonSerializer.SerializeToNode(view.Context, Json);
        response["asOf"] = JsonSerializer.SerializeToNode(view.Frame.At, Json);
        if (restoreKey is not null) response["restoreKey"] = restoreKey;
        return response;
    }
}

public static class ProgrammaticSchema
{
    public static JsonObject Build()
    {
        var contextRef = Ref("#/components/schemas/ApiContextInput");
        var pinnedContextRef = Ref("#/components/schemas/ApiPinnedContextInput");
        var uuidSchema = StringSchema("uuid");
        var dateSchema = StringSchema("date");
        var exactNumberRef = Ref("#/components/schemas/ExactNumberText");
        var instantRef = Ref("#/components/schemas/UtcInstantMicros");

        return new JsonObject
        {
            ["openapi"] = "3.1.0",
            ["info"] = new JsonObject
            {
                ["title"] = "OpenETRM Programmatic API",
                ["version"] = "1.0.0",
                ["description"] = "Stateless, scoped bearer-token programmatic API for market data reads, trading reads, portfolio risk calculations and durable risk jobs."
            },
            ["security"] = new JsonArray { new JsonObject { ["bearerAuth"] = new JsonArray() } },
            ["x-contracts"] = new JsonObject
            {
                ["authentication"] = "HTTP Authorization: Bearer oet_<64 lowercase hex>. Tokens are admin-issued, SHA-256 hashed in PostgreSQL, expiring, revocable, and bounded by the live intersection of explicit token scopes and current role grants. Browser cookies are never accepted on /api/v1/*.",
                ["numbers"] = "Financial prices, quantities, sensitivities and PV values are serialized as exact decimal strings (ExactDecimal / ExactNumberText); never round through binary floating-point.",
                ["timestamps"] = "All API timestamps are explicit UTC ISO-8601 instants with microsecond precision (ending in Z or +00:00). Local dates are ISO YYYY-MM-DD with explicit IANA time zones where required.",
                ["knowledgeCutoffs"] = "Every read declares an explicit context ('current', 'at', or 'end_of_day'); durable risk jobs require an explicit pinned historical 'at' context (effectiveOn + UTC knownAt). Recorded closes follow D375 close-in-force resolution under the requested cutoff.",
                ["idempotency"] = "Durable risk job submissions carry an explicit client UUID requestId (D238) and pinned 'at' context: identical retries return the original job; changed inputs under an existing requestId return HTTP 409.",
                ["allowedScopes"] = StringArray(ProgrammaticAccess.AllowedScopes)
            },
            ["components"] = new JsonObject
            {
                ["securitySchemes"] = new JsonObject
                {
                    ["bearerAuth"] = new JsonObject
                    {
                        ["type"] = "http",
                        ["scheme"] = "bearer",
                        ["bearerFormat"] = "oet_<64-hex>",
                        ["description"] = "Admin-issued scoped workspace API token."
                    }
                },
                ["schemas"] = new JsonObject
                {
                    ["ExactNumberText"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["pattern"] = "^-?[0-9]+(\\.[0-9]+)?$",
                        ["description"] = "Exact base-10 decimal string representing a financial quantity, price, rate or PV."
                    },
                    ["UtcInstantMicros"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["format"] = "date-time",
                        ["description"] = "Explicit UTC ISO-8601 timestamp with at most microsecond precision (ending in Z or +00:00)."
                    },
                    ["ErrorResponse"] = StrictObject(
                        new JsonObject
                        {
                            ["code"] = StringSchema(),
                            ["message"] = StringSchema()
                        },
                        ["code", "message"]),
                    ["ApiContextInput"] = StrictObject(
                        new JsonObject
                        {
                            ["mode"] = EnumSchema("current", "at", "end_of_day"),
                            ["effectiveOn"] = Nullable(dateSchema.DeepClone()),
                            ["knownAt"] = Nullable(instantRef.DeepClone()),
                            ["timeZone"] = Nullable(StringSchema()),
                            ["knownThrough"] = Nullable(IntSchema(0)),
                            ["restoreKey"] = Nullable(Hex64Schema())
                        },
                        ["mode"]),
                    ["ApiPinnedContextInput"] = StrictObject(
                        new JsonObject
                        {
                            ["mode"] = EnumSchema("at"),
                            ["effectiveOn"] = dateSchema.DeepClone(),
                            ["knownAt"] = instantRef.DeepClone(),
                            ["knownThrough"] = Nullable(IntSchema(0)),
                            ["restoreKey"] = Nullable(Hex64Schema())
                        },
                        ["mode", "effectiveOn", "knownAt"]),
                    ["CurveDisplaySelection"] = StrictObject(
                        new JsonObject
                        {
                            ["version"] = EnumSchema(CurveDisplay.Version),
                            ["contracts"] = EnumSchema(CurveDisplay.Live, CurveDisplay.All)
                        },
                        ["version", "contracts"]),
                    ["FuturesBlotterView"] = StrictObject(
                        new JsonObject
                        {
                            ["mode"] = Nullable(StringSchema()),
                            ["bookIds"] = ArrayOf(uuidSchema.DeepClone()),
                            ["portfolioIds"] = ArrayOf(uuidSchema.DeepClone()),
                            ["groupBy"] = ArrayOf(StringSchema()),
                            ["measures"] = ArrayOf(StringSchema()),
                            ["pivotConvention"] = Nullable(StringSchema()),
                            ["priceNumericalPolicy"] = Nullable(StringSchema()),
                            ["tradeFilters"] = StrictObject(new JsonObject
                            {
                                ["indexes"] = ArrayOf(StringSchema()),
                                ["instrumentTypes"] = ArrayOf(StringSchema()),
                                ["commodities"] = ArrayOf(StringSchema()),
                                ["stages"] = ArrayOf(EnumSchema("active", "expired", "closed", "undated")),
                                ["revisions"] = ArrayOf(EnumSchema("original", "amended"))
                            }, ["indexes", "instrumentTypes", "commodities"])
                        },
                        ["bookIds", "portfolioIds", "groupBy", "measures"]),
                    ["RiskJobRun"] = StrictObject(
                        new JsonObject
                        {
                            ["id"] = uuidSchema.DeepClone(),
                            ["part"] = IntSchema(1),
                            ["parts"] = IntSchema(1, RiskJobRun.MaxParts)
                        },
                        ["id", "part", "parts"])
                }
            },
            ["paths"] = new JsonObject
            {
                ["/api/v1/whoami"] = new JsonObject
                {
                    ["get"] = Op("whoami", "Inspect authenticated API token, principal and live effective permissions.", [])
                },
                ["/api/v1/schema"] = new JsonObject
                {
                    ["get"] = Op("getSchema", "Retrieve the machine-readable OpenAPI 3.1 contract for /api/v1/*.", [])
                },
                ["/api/v1/contexts/resolve"] = new JsonObject
                {
                    ["post"] = Op("resolveContext", "Resolve deterministic temporal/knowledge read coordinates without server session state.", ["ReadMarketData"],
                        StrictObject(
                            new JsonObject
                            {
                                ["mode"] = EnumSchema("current", "at", "end_of_day"),
                                ["effectiveOn"] = dateSchema.DeepClone(),
                                ["knownAt"] = Nullable(instantRef.DeepClone()),
                                ["timeZone"] = Nullable(StringSchema()),
                                ["knownThrough"] = Nullable(IntSchema(0)),
                                ["restoreKey"] = Nullable(Hex64Schema())
                            },
                            ["mode", "effectiveOn"]))
                },
                ["/api/v1/closes"] = new JsonObject
                {
                    ["post"] = Op("listCloses", "List in-force durable recorded market closes under an explicit knowledge context.", ["ReadMarketData"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["limit"] = IntSchema(1, 128)
                            },
                            ["context", "limit"]))
                },
                ["/api/v1/closes/history"] = new JsonObject
                {
                    ["post"] = Op("getCloseHistory", "Read recorded close replacement history for a session and business date under an explicit context.", ["ReadMarketData"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["session"] = StringSchema(minLength: 1, maxLength: 64),
                                ["businessDate"] = dateSchema.DeepClone()
                            },
                            ["context", "session", "businessDate"]))
                },
                ["/api/v1/market/navigation"] = new JsonObject
                {
                    ["post"] = Op("getMarketNavigation", "Read visible curves, definitions and display metadata under an explicit context and optional close.", ["ReadMarketData"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["closeId"] = Nullable(uuidSchema.DeepClone())
                            },
                            ["context"]))
                },
                ["/api/v1/curves/evaluate"] = new JsonObject
                {
                    ["post"] = Op("evaluateCurve", "Evaluate a commodity or rate curve at an explicit close and knowledge context.", ["ReadMarketData"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["closeId"] = uuidSchema.DeepClone(),
                                ["curve"] = StringSchema(minLength: 1),
                                ["includeSources"] = BoolSchema(),
                                ["contractDisplay"] = Nullable(Ref("#/components/schemas/CurveDisplaySelection")),
                                ["sourceScope"] = Nullable(EnumSchema(AsyncReadProjections.CurveLineage)),
                                ["definitionScope"] = Nullable(EnumSchema(AsyncReadContract.CurveDependencies))
                            },
                            ["context", "closeId", "curve"]))
                },
                ["/api/v1/curves/shapes"] = new JsonObject
                {
                    ["post"] = Op("getCurveShapes", "Read contract price shapes for up to 64 distinct curves at an explicit close and knowledge context.", ["ReadMarketData"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["closeId"] = uuidSchema.DeepClone(),
                                ["curves"] = ArrayOf(StringSchema(minLength: 1), minItems: 1, maxItems: MarketReads.MaximumShapedCurves),
                                ["contractDisplay"] = Nullable(Ref("#/components/schemas/CurveDisplaySelection"))
                            },
                            ["context", "closeId", "curves"]))
                },
                ["/api/v1/curves/history"] = new JsonObject
                {
                    ["post"] = Op("getCurveHistory", "Read historical price series for a contract or rate tenor across visible in-force closes under an explicit revision policy.", ["ReadMarketData"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["closeId"] = uuidSchema.DeepClone(),
                                ["curve"] = StringSchema(minLength: 1),
                                ["revisionPolicy"] = EnumSchema(HistoryRevisionPolicy.ExactSnapshotPins, HistoryRevisionPolicy.AsKnownAtCutoff),
                                ["contractId"] = Nullable(uuidSchema.DeepClone()),
                                ["seriesId"] = Nullable(uuidSchema.DeepClone()),
                                ["overlays"] = Nullable(ArrayOf(new JsonObject { ["type"] = "object" }))
                            },
                            ["context", "closeId", "curve", "revisionPolicy"]))
                },
                ["/api/v1/trading/directory"] = new JsonObject
                {
                    ["post"] = Op("getTradingDirectory", "Read visible books, portfolios and trade parties at an explicit close and knowledge context.", ["ReadMarketData", "ReadTrades"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["closeId"] = uuidSchema.DeepClone()
                            },
                            ["context", "closeId"]))
                },
                ["/api/v1/trading/positions"] = new JsonObject
                {
                    ["post"] = Op("listTradingPositions", "Read paged retained booking facts for explicit books/portfolios under an explicit close and knowledge context.", ["ReadMarketData", "ReadTrades"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["closeId"] = uuidSchema.DeepClone(),
                                ["bookIds"] = ArrayOf(uuidSchema.DeepClone()),
                                ["portfolioIds"] = ArrayOf(uuidSchema.DeepClone()),
                                ["offset"] = IntSchema(0),
                                ["limit"] = IntSchema(1, 64)
                            },
                            ["context", "closeId", "bookIds", "portfolioIds", "offset", "limit"]))
                },
                ["/api/v1/trading/blotter"] = new JsonObject
                {
                    ["post"] = Op("getTradingBlotter", "Evaluate the trading blotter with exact pricing and measures at an explicit close and knowledge context.", ["ReadMarketData", "ReadTrades"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["closeId"] = uuidSchema.DeepClone(),
                                ["view"] = Ref("#/components/schemas/FuturesBlotterView")
                            },
                            ["context", "closeId", "view"]))
                },
                ["/api/v1/trading/swaps/read"] = new JsonObject
                {
                    ["post"] = Op("readSwapTrade", "Read a swap trade state, valuation and visible revision history at an explicit close and knowledge context.", ["ReadMarketData", "ReadTrades"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["closeId"] = uuidSchema.DeepClone(),
                                ["tradeId"] = uuidSchema.DeepClone(),
                                ["revision"] = Nullable(IntSchema(1))
                            },
                            ["context", "closeId", "tradeId"]))
                },
                ["/api/v1/trading/futures/read"] = new JsonObject
                {
                    ["post"] = Op("readFuturesTrade", "Read a futures trade state, valuation and visible revision history at an explicit close and knowledge context.", ["ReadMarketData", "ReadTrades"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["closeId"] = uuidSchema.DeepClone(),
                                ["tradeId"] = uuidSchema.DeepClone(),
                                ["revision"] = Nullable(IntSchema(1))
                            },
                            ["context", "closeId", "tradeId"]))
                },
                ["/api/v1/risk/catalog"] = new JsonObject
                {
                    ["post"] = Op("getRiskCatalog", "Inspect available risk factors, scenario targets, pricing policies and limits for a portfolio scope.", ["ReadMarketData", "ReadTrades", "RunScenario"],
                        StrictObject(
                            new JsonObject
                            {
                                ["context"] = contextRef.DeepClone(),
                                ["closeId"] = uuidSchema.DeepClone(),
                                ["bookIds"] = ArrayOf(uuidSchema.DeepClone()),
                                ["portfolioIds"] = ArrayOf(uuidSchema.DeepClone()),
                                ["tradeIds"] = Nullable(ArrayOf(uuidSchema.DeepClone())),
                                ["pricingPolicy"] = Nullable(new JsonObject { ["type"] = "object" })
                            },
                            ["context", "closeId", "bookIds", "portfolioIds"]))
                },
                ["/api/v1/risk/calculate"] = new JsonObject
                {
                    ["post"] = Op("calculatePortfolioRisk", "Run synchronous deterministic portfolio risk calculation under explicit shocks and pricing policy.", ["ReadMarketData", "ReadTrades", "RunScenario"],
                        RiskBodySchema(contextRef, uuidSchema, exactNumberRef, includeJobFields: false))
                },
                ["/api/v1/risk/jobs"] = new JsonObject
                {
                    ["post"] = Op("submitRiskJob", "Submit an idempotent durable portfolio risk job pinned to an explicit historical 'at' context.", ["ReadMarketData", "ReadTrades", "RunScenario"],
                        RiskBodySchema(pinnedContextRef, uuidSchema, exactNumberRef, includeJobFields: true),
                        includeServiceUnavailable: true),
                    ["get"] = Op("listRiskJobs", "List retained portfolio risk jobs owned by the authenticated principal.", ["ReadMarketData", "ReadTrades", "RunScenario"],
                        successSchema: ArrayOf(new JsonObject { ["type"] = "object" }))
                },
                ["/api/v1/risk/jobs/{id}"] = new JsonObject
                {
                    ["get"] = Op("getRiskJob", "Read status, metadata and result or artifact manifest for a portfolio risk job.", ["ReadMarketData", "ReadTrades", "RunScenario"],
                        parameters: [PathParam("id", uuidSchema.DeepClone(), "Risk job UUID.")])
                },
                ["/api/v1/risk/jobs/{id}/result/{digest}/{index}"] = new JsonObject
                {
                    ["get"] = Op("getRiskJobResultChunk", "Read an indexed chunk of a retained risk job result artifact.", ["ReadMarketData", "ReadTrades", "RunScenario"],
                        parameters:
                        [
                            PathParam("id", uuidSchema.DeepClone(), "Risk job UUID."),
                            PathParam("digest", Hex64Schema(), "Lowercase 64-hex SHA-256 artifact digest."),
                            PathParam("index", IntSchema(0), "Zero-based chunk index.")
                        ])
                },
                ["/api/v1/risk/jobs/{id}/cancel"] = new JsonObject
                {
                    ["post"] = Op("cancelRiskJob", "Request cancellation of an owned portfolio risk job.", ["ReadMarketData", "ReadTrades", "RunScenario"],
                        parameters: [PathParam("id", uuidSchema.DeepClone(), "Risk job UUID.")])
                }
            }
        };
    }

    private static JsonObject RiskBodySchema(JsonObject contextRef, JsonObject uuidSchema, JsonObject exactNumberRef, bool includeJobFields)
    {
        var props = new JsonObject();
        var required = new List<string>();
        if (includeJobFields)
        {
            props["requestId"] = uuidSchema.DeepClone();
            required.Add("requestId");
        }
        props["context"] = contextRef.DeepClone();
        props["closeId"] = uuidSchema.DeepClone();
        props["bookIds"] = ArrayOf(uuidSchema.DeepClone());
        props["portfolioIds"] = ArrayOf(uuidSchema.DeepClone());
        props["bumps"] = ArrayOf(new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["properties"] = new JsonObject
            {
                ["factor"] = new JsonObject { ["type"] = "object" },
                ["size"] = exactNumberRef.DeepClone(),
                ["convention"] = StringSchema(minLength: 1)
            },
            ["required"] = StringArray(["factor", "size", "convention"])
        });
        props["convention"] = StringSchema(minLength: 1);
        props["numericalPolicy"] = StringSchema(minLength: 1);
        props["pricingPolicy"] = new JsonObject { ["type"] = "object" };
        props["detail"] = Nullable(EnumSchema("books", "holdings"));
        props["stress"] = Nullable(ArrayOf(new JsonObject { ["type"] = "object" }));
        props["tradeIds"] = Nullable(ArrayOf(uuidSchema.DeepClone()));
        props["joint"] = Nullable(new JsonObject { ["type"] = "object" });
        props["parametric"] = Nullable(new JsonObject { ["type"] = "object" });
        props["historical"] = Nullable(new JsonObject { ["type"] = "object" });
        props["monteCarlo"] = Nullable(new JsonObject { ["type"] = "object" });
        props["economic"] = Nullable(new JsonObject { ["type"] = "object" });
        props["volatilityBumps"] = Nullable(ArrayOf(new JsonObject { ["type"] = "object" }));
        props["volatilityStress"] = Nullable(ArrayOf(new JsonObject { ["type"] = "object" }));
        props["volatilityDynamics"] = Nullable(StringSchema());
        if (includeJobFields)
            props["run"] = Nullable(Ref("#/components/schemas/RiskJobRun"));
        required.AddRange(["context", "closeId", "bookIds", "portfolioIds", "bumps", "convention", "numericalPolicy", "pricingPolicy"]);
        return StrictObject(props, required);
    }

    private static JsonObject Op(
        string operationId,
        string summary,
        string[] permissions,
        JsonObject? requestSchema = null,
        JsonObject[]? parameters = null,
        JsonObject? successSchema = null,
        bool includeServiceUnavailable = false)
    {
        var responses = new JsonObject
        {
            ["200"] = new JsonObject
            {
                ["description"] = "Operation succeeded.",
                ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = successSchema ?? new JsonObject { ["type"] = "object" } } }
            },
            ["400"] = ErrorRef("Malformed JSON, unsupported request format or unmapped field."),
            ["401"] = ErrorRef("Missing, malformed, expired or revoked API bearer token."),
            ["403"] = ErrorRef("Authenticated token or principal lacks required permission or resource visibility, or request origin was refused."),
            ["409"] = ErrorRef("Idempotent request conflict or version/state conflict."),
            ["422"] = ErrorRef("Explicit domain, temporal, policy or input contract refusal."),
            ["429"] = ErrorRef("Rate limit exceeded after repeated failed API bearer authentication attempts (hosted mode).")
        };
        if (includeServiceUnavailable)
            responses["503"] = ErrorRef("Job admission outcome is unknown due to connection drop or timeout; retry the identical requestId to reconcile.");

        var op = new JsonObject
        {
            ["operationId"] = operationId,
            ["summary"] = summary,
            ["x-required-permissions"] = StringArray(permissions),
            ["responses"] = responses
        };
        if (parameters is { Length: > 0 })
        {
            var list = new JsonArray();
            foreach (var p in parameters) list.Add(p);
            op["parameters"] = list;
        }
        if (requestSchema is not null)
        {
            op["requestBody"] = new JsonObject
            {
                ["required"] = true,
                ["content"] = new JsonObject
                {
                    ["application/json"] = new JsonObject { ["schema"] = requestSchema }
                }
            };
        }
        return op;
    }

    private static JsonObject ErrorRef(string description) => new()
    {
        ["description"] = description,
        ["content"] = new JsonObject
        {
            ["application/json"] = new JsonObject { ["schema"] = Ref("#/components/schemas/ErrorResponse") }
        }
    };

    private static JsonObject PathParam(string name, JsonNode schema, string description) => new()
    {
        ["name"] = name,
        ["in"] = "path",
        ["required"] = true,
        ["description"] = description,
        ["schema"] = schema
    };

    private static JsonObject Ref(string target) => new() { ["$ref"] = target };

    private static JsonObject StrictObject(JsonObject properties, IEnumerable<string> required) => new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["properties"] = properties,
        ["required"] = StringArray(required)
    };

    private static JsonObject Nullable(JsonNode schema) => new()
    {
        ["anyOf"] = new JsonArray { schema, new JsonObject { ["type"] = "null" } }
    };

    private static JsonObject StringSchema(string? format = null, int? minLength = null, int? maxLength = null)
    {
        var obj = new JsonObject { ["type"] = "string" };
        if (format is not null) obj["format"] = format;
        if (minLength is { } min) obj["minLength"] = min;
        if (maxLength is { } max) obj["maxLength"] = max;
        return obj;
    }

    private static JsonObject Hex64Schema() => new()
    {
        ["type"] = "string",
        ["pattern"] = "^[0-9a-f]{64}$"
    };

    private static JsonObject EnumSchema(params string[] values) => new()
    {
        ["type"] = "string",
        ["enum"] = StringArray(values)
    };

    private static JsonObject IntSchema(int? minimum = null, int? maximum = null)
    {
        var obj = new JsonObject { ["type"] = "integer" };
        if (minimum is { } min) obj["minimum"] = min;
        if (maximum is { } max) obj["maximum"] = max;
        return obj;
    }

    private static JsonObject BoolSchema() => new() { ["type"] = "boolean" };

    private static JsonObject ArrayOf(JsonNode items, int? minItems = null, int? maxItems = null)
    {
        var obj = new JsonObject { ["type"] = "array", ["items"] = items };
        if (minItems is { } min) obj["minItems"] = min;
        if (maxItems is { } max) obj["maxItems"] = max;
        return obj;
    }

    private static JsonArray StringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values) array.Add(value);
        return array;
    }
}
