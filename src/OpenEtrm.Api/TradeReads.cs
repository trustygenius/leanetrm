using System.Collections.Immutable;
using Npgsql;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

// Trade reads callable without an HTTP request or workspace session, on the same terms as
// PartyReads. Each binds its view's cutoff and the trading context at the view's frame, and
// returns only while the reader still has trade access. Results are the pages' reads without
// the context, As of and rights the pages add.
public sealed partial class TradeReads
{
    readonly PreviewDatabase database;
    readonly FuturesStore futures;
    readonly SwapStore swaps;
    readonly TradingBlotter blotter;
    readonly BookedScheduleReader scheduleReader;

    public TradeReads(PreviewDatabase database)
    {
        this.database=database;futures=new(database);swaps=new(database);scheduleReader=new(BookedScheduleSources.Create(database));blotter=new(database,futures,swaps,scheduleReader.Covers);
    }

    // The Blotter with the booking catalog, or with only the catalog's directory of books and parties, and the groupings
    // the caller asks for of the Blotter's own valuation.
    public Task<object> Workspace(NpgsqlConnection connection,TradingView view,FuturesBlotterView report,ImmutableArray<FuturesBlotterView> summaries,bool directory,CancellationToken ct,FxReportingSelection? reportingFx=null,FxValuationSelection? fxValuation=null)
        =>WorkspaceRun(connection,view,report,summaries,directory,null,ct,reportingFx,fxValuation);
    // The Workspace with its Blotter's one valuation run, which stream consumes inside the bound read, so the read's
    // transaction stays open while it streams. Without stream, the run is collected.
    internal async Task<object> WorkspaceRun(NpgsqlConnection connection,TradingView view,FuturesBlotterView report,ImmutableArray<FuturesBlotterView> summaries,
        bool directory,Func<BlotterRun,Task<TradingBlotter.BlotterRead>>? stream,CancellationToken ct,FxReportingSelection? reportingFx=null,FxValuationSelection? fxValuation=null)
    {
        if(reportingFx is not null&&string.Equals(report.Mode,"pivot",StringComparison.OrdinalIgnoreCase))
            throw new MarketDataException("blotter_reporting_fx_pivot","Reporting-currency translation on the blotter is supported in Trades view; switch out of Pivot view or clear the reporting currency.");
        async Task<object> Complete(object catalog,BlotterRun run,PreviewData? data)=>
            new CollectedWorkspace(catalog,stream is null?await run.Collect(ct):await stream(run),data);
        // Without any visible trade revision, the directory's empty Blotter needs no valuation (D160).
        async Task<object?> EmptyDirectory()
        {
            if(await blotter.ReadEmptyDirectory(connection,view.CalculationFrame,report,summaries,ct) is not {} empty)return null;
            var catalog=await futures.Directory(connection,ct);
            await MarketBundle.RequireReferenceVisibility(connection,database.Manifest,ct);
            return await Complete(catalog,empty,null);
        }
        Task<object> ReadWorkspace()=>Read(connection,view,async data=>
        {
            // The catalog and every product of the Blotter list the same book directory of this bound read.
            using var books=BookScope.Share(connection);
            var catalog=directory?await futures.Directory(connection,ct):await futures.Catalog(connection,data,view.CalculationFrame,ReferenceReadScope.TradeValuation,ct);
            return await Complete(catalog,await blotter.Begin(connection,data,view.CalculationFrame,report,summaries,ct,fxValuation,view),data);
        },ct,directory?EmptyDirectory:null,
            referenceScope:ReferenceReadScope.TradeValuation,
            observationScope:ObservationReadScope.ExactPins);
        var collected=(CollectedWorkspace)await ReadRows(connection,reportingFx,ReadWorkspace,ct);
        return new{catalog=collected.Catalog,
            blotter=await AttachReportingFx(connection,collected.Data,view,collected.Read.Blotter,reportingFx,ct),summaries=collected.Read.Summaries};
    }
    private sealed record CollectedWorkspace(object Catalog,TradingBlotter.BlotterRead Read,PreviewData? Data);
    private sealed record CollectedBlotter(object Blotter,PreviewData Data);
    // A scheduled FX bundle binds a trading context of its own, which a request holds once, so the Blotter's rows are
    // read in a view of their own before a reporting currency converts them.
    private Task<object> ReadRows(NpgsqlConnection connection,FxReportingSelection? reportingFx,Func<Task<object>> read,CancellationToken ct)=>
        reportingFx is null?read():database.TemporaryView(connection,"blotter_rows",read,ct);
    public async Task<object> Blotter(NpgsqlConnection connection,TradingView view,FuturesBlotterView report,CancellationToken ct,FxReportingSelection? reportingFx=null,FxValuationSelection? fxValuation=null)
    {
        if(reportingFx is not null&&string.Equals(report.Mode,"pivot",StringComparison.OrdinalIgnoreCase))
            throw new MarketDataException("blotter_reporting_fx_pivot","Reporting-currency translation on the blotter is supported in Trades view; switch out of Pivot view or clear the reporting currency.");
        var collected=(CollectedBlotter)await ReadRows(connection,reportingFx,()=>Read(connection,view,async data=>
            new CollectedBlotter((await blotter.Read(connection,data,view.CalculationFrame,report,[],ct,fxValuation,view)).Blotter,data),ct),ct);
        return await AttachReportingFx(connection,collected.Data,view,collected.Blotter,reportingFx,ct);
    }
    private async Task<object> AttachReportingFx(NpgsqlConnection connection,PreviewData? data,TradingView view,object blotterObj,FxReportingSelection? reportingFx,CancellationToken ct)
    {
        if(reportingFx is null||data is null)return blotterObj;
        var node=JsonSerializer.SerializeToNode(blotterObj,TradingBlotter.Json)!.AsObject();
        if(string.Equals(node["mode"]?.GetValue<string>(),"pivot",StringComparison.OrdinalIgnoreCase))
            throw new MarketDataException("blotter_reporting_fx_pivot","Reporting-currency translation on the blotter is supported in Trades view; switch out of Pivot view or clear the reporting currency.");
        var holdings=node["holdings"]?.AsArray()?.Select(h=>h!.AsObject()).ToList()??[];
        var totals=await new FxWorkspaceStore(database).ConvertBlotterRows(connection,data,view.CalculationFrame,view.Context,holdings,reportingFx,ct);
        node["reportingTotals"]=JsonSerializer.SerializeToNode(totals,TradingBlotter.Json);
        return node;
    }
    // Booking and scope choices do not depend on observations or held-position valuation.
    public Task<object> Directory(NpgsqlConnection connection,TradingView view,CancellationToken ct)=>
        ReadBound(connection,view,async()=>
        {
            var directory=await futures.Directory(connection,ct);
            await MarketBundle.RequireReferenceVisibility(connection,database.Manifest,ct);
            return directory;
        },ct);
    public Task<object> PhysicalPositions(NpgsqlConnection connection,TradingView view,ImmutableArray<Guid> books,ImmutableArray<Guid> portfolios,string? desk,int offset,int limit,CancellationToken ct)=>ReadBound(connection,view,
        async()=>await new TradePositionFacts(database).Physical(connection,books,portfolios,desk,offset,limit,ct),ct);
    public Task<object> Positions(NpgsqlConnection connection,TradingView view,ImmutableArray<Guid> bookIds,ImmutableArray<Guid> portfolioIds,
        int offset,int limit,CancellationToken ct,TradeFilters? filters=null)=>ReadBound(connection,view,
            async()=>await new TradePositionFacts(database).Read(connection,view,bookIds,portfolioIds,offset,limit,ct,filters),ct);
    internal Task<object> Choices(NpgsqlConnection connection,TradingView view,TradeChoiceScope scope,CancellationToken ct)=>
        ReadBound(connection,view,async()=>
        {
            using var books=BookScope.Share(connection);
            await MarketBundle.RequireReferenceVisibility(connection,database.Manifest,ct);
            var facts=await new TradePositionFacts(database).All(connection,view,scope.BookIds,scope.PortfolioIds,ct);
            return new{tradeChoices=await TradeTerms.Choices(connection,facts,ct)};
        },ct);
    // A saved risk run definition's latest completed run under the view.
    public Task<object> LatestRiskRun(NpgsqlConnection connection,TradingView view,Guid definitionId,Guid? runId,CancellationToken ct)=>
        ReadBound(connection,view,()=>RiskRunDefinitions.Latest(connection,database.Manifest.CatalogId,definitionId,view,runId,ct),ct);
    // A trade's selected revision, or its latest under the view, with every revision the view knows.
    public Task<object> FuturesTrade(NpgsqlConnection connection,TradingView view,Guid tradeId,int? revision,CancellationToken ct)=>
        Read(connection,view,data=>futures.Editor(connection,data,view.CalculationFrame,tradeId,revision,ct),ct);
    public Task<object> SwapTrade(NpgsqlConnection connection,TradingView view,Guid tradeId,int? revision,CancellationToken ct)=>
        Read(connection,view,data=>swaps.Editor(connection,data,view.CalculationFrame,tradeId,revision,ct),ct);

    public Task<object> ModuleTrade(NpgsqlConnection connection,TradingView view,string instrumentType,Guid tradeId,int? revision,CancellationToken ct)=>
        Read(connection,view,data=>
            (OpenEtrm.Api.Modules.HostProductModules.Default.TryGetTradeRead(instrumentType,out var reader)
                ?reader:throw new MarketDataException("instrument_type","The selected instrument type has no enabled trade reader."))
            .ReadTradeAsync(new(database,connection,view,data),tradeId,revision,ct),ct);

    public Task<object> ModuleBook(NpgsqlConnection connection,TradingView view,string operationId,Guid book,CancellationToken ct)=>
        Read(connection,view,data=>
            (OpenEtrm.Api.Modules.HostProductModules.Default.TryGetBookReadByOperation(operationId,out var reader)
                ?reader:throw new MarketDataException("trade_book","The selected book view has no enabled reader."))
            .ReadBookAsync(new(database,connection,view,data),book,ct)
            ??throw new MarketDataException("trade_book","The selected book view has no enabled reader."),ct);

    // The most trades one directory read lists.
    internal const int PpaBookLimit=64;

    // The one trading read path: a read of the view's frame under its cutoff and trading context. A
    // read that can answer without the frame's market data goes first, and falls back with null.
    internal Task<object> Read(NpgsqlConnection connection,TradingView view,Func<PreviewData,Task<object>> read,CancellationToken ct,Func<Task<object?>>? readWithoutMarket=null,
        ReferenceReadScope referenceScope=ReferenceReadScope.DefinitionClosure,
        ObservationReadScope observationScope=ObservationReadScope.ExactPins)
        =>ReadBound(connection,view,async()=>
            (readWithoutMarket is null?null:await readWithoutMarket())??await read(await MarketInputSelection.Root(database,connection,view.CalculationFrame,ct,
                referenceScope:referenceScope,observationScope:observationScope)),ct);
    internal async Task<object> ReadBound(NpgsqlConnection connection,TradingView view,Func<Task<object>> read,CancellationToken ct)
    {
        var catalog=database.Manifest.CatalogId;
        await view.Bind(connection,catalog,ct);
        await TradingContext.Bind(connection,catalog,view.CalculationFrame,view.Context,ct);
        var value=await read();
        await using var check=ScheduleStore.Command(connection,"SELECT security.trading_access($1,'ReadTrades')",catalog);
        return Equals(await check.ExecuteScalarAsync(ct),true)?value:throw new PreviewDeniedException();
    }
}
