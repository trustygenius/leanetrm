using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

public delegate Task<IResult> MarginTradingOperation(
    HttpContext context,
    FuturesReadRequest readRequest,
    Func<NpgsqlConnection, PreviewData, InputFrame, TradingView, CancellationToken, Task<object>> run,
    bool requireScenario);

public static class MarginAnalyticsRoutes
{
    public static void MapMarginAnalytics(
        this RouteGroupBuilder api,
        PreviewDatabase database,
        FuturesStore futuresStore,
        MarginTradingOperation tradingOperation)
    {
        api.MapPost("/margin/catalog", (HttpContext context, MarginCatalogRequest request) =>
        {
            if (request?.Context is null)
                throw new MarketDataException("margin_request", "Supply an explicit trading read context.");
            return tradingOperation(context, request.Context, async (connection, data, frame, view, ct) =>
            {
                var exact = PinnedContext.Exact(view.Context);
                return await new MarginAnalyticsStore(database, futuresStore).Catalog(
                    connection, data, frame, view.Working, SchedulePreview.ParseAt(exact.KnownAt), ct);
            }, requireScenario: true);
        });

        api.MapPost("/margin/evaluate", (HttpContext context, MarginEvaluateRequest request) =>
        {
            if (request?.Context is null)
                throw new MarketDataException("margin_request", "Supply an explicit trading read context.");
            return tradingOperation(context, request.Context, async (connection, data, frame, view, ct) =>
                await new MarginAnalyticsStore(database, futuresStore).Evaluate(
                    connection, data, frame, PinnedContext.Exact(view.Context), request, ct),
                requireScenario: true);
        });
    }
}
