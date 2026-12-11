using Microsoft.AspNetCore.Builder;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api.Modules;

// Shared HTTP route registration host passed by Program.cs into each enabled product module.
internal sealed class ProductRouteHost
{
    public required RouteGroupBuilder Api { get; init; }
    public required PreviewDatabase Database { get; init; }
    public required MarketReads MarketReads { get; init; }
    public required ScheduleReads ScheduleReads { get; init; }
    public required TradeReads TradeReads { get; init; }
    public required TouProductStore TouStore { get; init; }
    public required CustomCurveOperation PriceAuthoringOperation { get; init; }
    public required Func<string, string, CustomCurveOperation> CurrentMarketOperation { get; init; }
    public required Func<HttpContext, Func<global::PreviewSession, Task<IResult>>, Task<IResult>> Locked { get; init; }
    public required Func<global::PreviewSession, string> Profile { get; init; }
    public required Func<global::PreviewSession, Guid?, PinnedContext> Pin { get; init; }
    public required Func<NpgsqlConnection, global::PreviewSession, InputFrame, CancellationToken, Task<InputFrame>> Hydrate { get; init; }
    public required Func<NpgsqlConnection, global::PreviewSession, PinnedContext, CancellationToken, Task<PinnedContext>> HydratePin { get; init; }
    public required Func<NpgsqlConnection, global::PreviewSession, Guid, CancellationToken, Task<InputFrame>> HydrateFrame { get; init; }
    public required Func<global::PreviewSession, Guid, CancellationToken, Task<InputFrame>> FrameAsync { get; init; }
    public required Func<global::PreviewSession, Guid, InputFrame> HeaderPpaFrame { get; init; }
    public required Func<global::PreviewSession, Guid, CancellationToken, Task<InputFrame>> PpaFrameAsync { get; init; }
    public required Func<HttpContext, Guid, Func<NpgsqlConnection, PinnedContext, CancellationToken, Task<object>>, Task<IResult>> IntervalCurveRead { get; init; }
    public required Func<HttpContext, FuturesReadRequest, Func<NpgsqlConnection, PreviewData, InputFrame, CancellationToken, Task<object>>, Task<IResult>> PortfolioRead { get; init; }
    public required TradingReadDelegate TradingRead { get; init; }
    public required TradingWriteDelegate TradingWrite { get; init; }
    public required MarginTradingOperation MarginTradingOperation { get; init; }

    public delegate Task<IResult> TradingReadDelegate(
        HttpContext context,
        FuturesReadRequest body,
        Func<NpgsqlConnection, TradingView, CancellationToken, Task<object>> read,
        string? expectedConvention = null,
        Func<NpgsqlConnection, TradingView, CancellationToken, Task>? publicationCheck = null,
        Func<NpgsqlConnection, CancellationToken, Task>? sourceAdmission = null,
        Func<NpgsqlConnection, TradingReadSelection, CancellationToken, Task>? initialAdmission = null);

    public delegate Task<object> TradingWriteDelegate(
        HttpContext context,
        global::PreviewSession session,
        FuturesReadRequest readContext,
        string permission,
        Func<NpgsqlConnection, PreviewData, InputFrame, CancellationToken, Task<object>> prepare,
        Func<NpgsqlConnection, InputFrame, object, CancellationToken, Task<object>> write,
        Func<NpgsqlConnection, CancellationToken, Task>? beforeBind = null);
}
