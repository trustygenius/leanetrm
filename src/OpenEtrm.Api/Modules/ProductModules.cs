using System.Collections.Immutable;
using Npgsql;

namespace OpenEtrm.Api.Modules;

// D570 Core Product-Module Registry.
// All collections are keyed by explicit identifier and stored in canonical
// Ordinal order so module/family registration order never affects behavior.

internal interface IProductFamily
{
    string Code { get; }
    string DisplayName { get; }
    string ModuleId { get; }
    string? MeasureCode => null;
    string? MeasureLabel => null;
    ImmutableArray<(string Code, string Label)> AdditionalMeasures => [];
    string? TradingConvention => null;
    bool SupportsCurveMarks => false;
    IProductBlotterContribution? Blotter => null;
    IProductPositionContribution? Positions => null;
    IProductValuationContribution? Valuation => null;
    IProductScheduleSourceContribution? ScheduleSource => null;
    IProductTradeReadContribution? TradeRead => null;
}

internal interface IProductModule
{
    string Id { get; }
    string DisplayName { get; }
    ImmutableArray<IProductFamily> Families { get; }
    void MapRoutes(ProductRouteHost host);
    ImmutableArray<IProductCliContribution> CliCommands => [];
    ImmutableArray<IProductReferenceTableContribution> ReferenceTables => [];
    ImmutableArray<IProductCollectionJobContribution> CollectionJobs => [];
    ImmutableArray<IIntervalActualPriceSource> ActualPriceSources => [];
    ImmutableArray<ICustomCurveOperatorContribution> CustomCurveOperators => [];
    ImmutableArray<IProductSchedulePreviewContribution> SchedulePreviews => [];
    ImmutableArray<IProductPageReportContribution> PageReports => [];
    ImmutableArray<IProductAssistantOperationContribution> AssistantOperations => [];
    ImmutableArray<IProductRetainedScheduleContribution> RetainedSchedules => [];
    ImmutableArray<IProductDashboardWidgetContribution> DashboardWidgets => [];
    ImmutableArray<IProductMarginMethodologyContribution> MarginMethodologies => [];
    ImmutableArray<(string Path, long MaxBytes)> RequestBodySizeLimits => [];
    (int Status, string Code, string Message)? TryMapError(Exception error, PathString apiPath, HttpContext context) => null;
    (int Status, string Code, string Message)? TryMapFallbackError(Exception error, HttpContext context) => null;
}

internal sealed class ProductModuleRegistry
{
    public ImmutableArray<IProductModule> Modules { get; }
    public ImmutableArray<IProductFamily> Families { get; }
    public ImmutableDictionary<string, IProductFamily> FamiliesByCode { get; }
    public ImmutableDictionary<string, string> MeasureLabels { get; }
    public ImmutableHashSet<string> TradingConventions { get; }
    public ImmutableHashSet<string> CurveMarkConventions { get; }
    public ImmutableArray<IProductBlotterContribution> BlotterContributions { get; }
    public ImmutableDictionary<string, IProductBlotterContribution> BlotterByInstrumentType { get; }
    public ImmutableArray<IProductPositionContribution> PositionContributions { get; }
    public ImmutableHashSet<string> HeadCheckInstrumentTypes { get; }
    public ImmutableArray<IProductValuationContribution> ValuationContributions { get; }
    public ImmutableArray<IProductScheduleSourceContribution> ScheduleSources { get; }
    public ImmutableArray<IProductTradeReadContribution> TradeReads { get; }
    public ImmutableDictionary<string, IProductTradeReadContribution> TradeReadsByInstrumentType { get; }
    public ImmutableDictionary<string, IProductTradeReadContribution> BookReadsByViewName { get; }
    public ImmutableDictionary<string, IProductTradeReadContribution> BookReadsByOperationId { get; }
    public ImmutableDictionary<string, IProductCliContribution> CliCommands { get; }
    public ImmutableArray<ProductReferenceTableSpec> ReferenceTables { get; }
    public ImmutableArray<IProductCollectionJobContribution> CollectionJobs { get; }
    public ImmutableArray<IIntervalActualPriceSource> ActualPriceSources { get; }
    public ImmutableArray<ICustomCurveOperatorContribution> CustomCurveOperators { get; }
    public ImmutableDictionary<string, ICustomCurveOperatorContribution> CustomCurveOperatorsByKind { get; }
    public ImmutableArray<IProductSchedulePreviewContribution> SchedulePreviews { get; }
    public ImmutableArray<PageReportRegistration> PageReports { get; }
    public ImmutableArray<IProductAssistantOperationContribution> AssistantOperations { get; }
    public ImmutableArray<IProductRetainedScheduleContribution> RetainedSchedules { get; }
    public ImmutableArray<IProductDashboardWidgetContribution> DashboardWidgets { get; }
    public ImmutableDictionary<string, IProductDashboardWidgetContribution> DashboardWidgetsByKind { get; }
    public ImmutableDictionary<string, IProductMarginMethodologyContribution> MarginMethodologiesByCode { get; }
    public ImmutableDictionary<string, long> RequestBodySizeLimits { get; }

    public ProductModuleRegistry(IEnumerable<IProductModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var moduleList = modules.ToArray();
        var seenModules = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in moduleList)
        {
            if (module is null || string.IsNullOrWhiteSpace(module.Id))
                throw new InvalidOperationException("Every product module requires a non-empty identifier.");
            if (!seenModules.Add(module.Id))
                throw new InvalidOperationException($"Duplicate product module '{module.Id}'.");
        }
        Modules = [.. moduleList.OrderBy(m => m.Id, StringComparer.Ordinal)];

        var families = ImmutableDictionary.CreateBuilder<string, IProductFamily>(StringComparer.Ordinal);
        var measures = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        var tradingConventions = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        var curveMarkConventions = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        var blotterByType = ImmutableDictionary.CreateBuilder<string, IProductBlotterContribution>(StringComparer.Ordinal);
        var headCheckTypes = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        var tradeByType = ImmutableDictionary.CreateBuilder<string, IProductTradeReadContribution>(StringComparer.Ordinal);
        var bookByView = ImmutableDictionary.CreateBuilder<string, IProductTradeReadContribution>(StringComparer.Ordinal);
        var bookByOp = ImmutableDictionary.CreateBuilder<string, IProductTradeReadContribution>(StringComparer.Ordinal);
        var seenBlotters = new HashSet<string>(StringComparer.Ordinal);
        var seenPositions = new HashSet<string>(StringComparer.Ordinal);
        var seenValuations = new HashSet<string>(StringComparer.Ordinal);
        var seenSchedules = new HashSet<string>(StringComparer.Ordinal);
        var blotters = new List<IProductBlotterContribution>();
        var positions = new List<IProductPositionContribution>();
        var valuations = new List<IProductValuationContribution>();
        var schedules = new List<IProductScheduleSourceContribution>();

        foreach (var module in Modules)
        {
            if (module.Families.IsDefault)
                throw new InvalidOperationException($"Product module '{module.Id}' must supply its declared families.");
            foreach (var family in module.Families.OrderBy(f => f.Code, StringComparer.Ordinal))
            {
                if (family is null || string.IsNullOrWhiteSpace(family.Code))
                    throw new InvalidOperationException($"Product module '{module.Id}' contains a family without a code.");
                if (!string.Equals(family.ModuleId, module.Id, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Family '{family.Code}' declares module '{family.ModuleId}' rather than '{module.Id}'.");
                if (families.ContainsKey(family.Code))
                    throw new InvalidOperationException($"Duplicate product family '{family.Code}'.");
                families.Add(family.Code, family);

                void RegisterMeasure(string code, string? label)
                {
                    if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(label))
                        throw new InvalidOperationException($"Family '{family.Code}' measure '{code}' requires a display label.");
                    if (measures.ContainsKey(code))
                        throw new InvalidOperationException($"Duplicate measure code '{code}'.");
                    measures.Add(code, label);
                }
                if (!string.IsNullOrWhiteSpace(family.MeasureCode))
                    RegisterMeasure(family.MeasureCode, family.MeasureLabel);
                foreach (var (code, label) in family.AdditionalMeasures)
                    RegisterMeasure(code, label);
                if (!string.IsNullOrWhiteSpace(family.TradingConvention))
                {
                    if (!tradingConventions.Add(family.TradingConvention))
                        throw new InvalidOperationException($"Duplicate trading convention '{family.TradingConvention}'.");
                    if (family.SupportsCurveMarks)
                        curveMarkConventions.Add(family.TradingConvention);
                }
                if (family.Blotter is { } blotter)
                {
                    if (string.IsNullOrWhiteSpace(blotter.Key) || !seenBlotters.Add(blotter.Key))
                        throw new InvalidOperationException($"Duplicate or empty blotter contribution key '{blotter.Key}'.");
                    blotters.Add(blotter);
                    foreach (var type in blotter.InstrumentTypes)
                    {
                        if (blotterByType.ContainsKey(type))
                            throw new InvalidOperationException($"Duplicate blotter instrument type '{type}'.");
                        blotterByType.Add(type, blotter);
                    }
                }
                if (family.Positions is { } position)
                {
                    if (string.IsNullOrWhiteSpace(position.Key) || !seenPositions.Add(position.Key))
                        throw new InvalidOperationException($"Duplicate or empty position contribution key '{position.Key}'.");
                    positions.Add(position);
                    foreach (var type in position.HeadCheckInstrumentTypes)
                        headCheckTypes.Add(type);
                }
                if (family.Valuation is { } valuation)
                {
                    if (string.IsNullOrWhiteSpace(valuation.Key) || !seenValuations.Add(valuation.Key))
                        throw new InvalidOperationException($"Duplicate or empty valuation contribution key '{valuation.Key}'.");
                    valuations.Add(valuation);
                }
                if (family.ScheduleSource is { } scheduleSource)
                {
                    if (string.IsNullOrWhiteSpace(scheduleSource.Key) || !seenSchedules.Add(scheduleSource.Key))
                        throw new InvalidOperationException($"Duplicate or empty schedule source contribution key '{scheduleSource.Key}'.");
                    schedules.Add(scheduleSource);
                }
                if (family.TradeRead is { } tradeRead)
                {
                    if (tradeByType.ContainsKey(tradeRead.InstrumentType))
                        throw new InvalidOperationException($"Duplicate trade read instrument type '{tradeRead.InstrumentType}'.");
                    tradeByType.Add(tradeRead.InstrumentType, tradeRead);
                    if (!string.IsNullOrWhiteSpace(tradeRead.BookViewName))
                    {
                        if (bookByView.ContainsKey(tradeRead.BookViewName))
                            throw new InvalidOperationException($"Duplicate book view '{tradeRead.BookViewName}'.");
                        bookByView.Add(tradeRead.BookViewName, tradeRead);
                    }
                    if (!string.IsNullOrWhiteSpace(tradeRead.BookOperationId))
                    {
                        if (bookByOp.ContainsKey(tradeRead.BookOperationId))
                            throw new InvalidOperationException($"Duplicate book operation '{tradeRead.BookOperationId}'.");
                        bookByOp.Add(tradeRead.BookOperationId, tradeRead);
                    }
                }
            }
        }

        FamiliesByCode = families.ToImmutable();
        Families = [.. FamiliesByCode.Values.OrderBy(f => f.Code, StringComparer.Ordinal)];
        MeasureLabels = measures.ToImmutable();
        TradingConventions = tradingConventions.ToImmutable();
        CurveMarkConventions = curveMarkConventions.ToImmutable();
        BlotterContributions = [.. blotters.OrderBy(b => b.Order).ThenBy(b => b.Key, StringComparer.Ordinal)];
        BlotterByInstrumentType = blotterByType.ToImmutable();
        PositionContributions = [.. positions.OrderBy(p => p.Key, StringComparer.Ordinal)];
        HeadCheckInstrumentTypes = headCheckTypes.ToImmutable();
        ValuationContributions = [.. valuations.OrderBy(v => v.AfterSwaps).ThenBy(v => v.EvidenceOrder).ThenBy(v => v.Key, StringComparer.Ordinal)];
        ScheduleSources = [.. schedules.OrderBy(s => s.Key, StringComparer.Ordinal)];
        TradeReadsByInstrumentType = tradeByType.ToImmutable();
        TradeReads = [.. TradeReadsByInstrumentType.Values.OrderBy(t => t.InstrumentType, StringComparer.Ordinal)];
        BookReadsByViewName = bookByView.ToImmutable();
        BookReadsByOperationId = bookByOp.ToImmutable();

        var cli = ImmutableDictionary.CreateBuilder<string, IProductCliContribution>(StringComparer.Ordinal);
        var refTables = new List<ProductReferenceTableSpec>();
        var seenRefTables = new HashSet<string>(StringComparer.Ordinal);
        var seenCollectionJobs = new HashSet<string>(StringComparer.Ordinal);
        var seenActualSources = new HashSet<string>(StringComparer.Ordinal);
        var seenSchedulePreviews = new HashSet<string>(StringComparer.Ordinal);
        var seenAssistantOps = new HashSet<string>(StringComparer.Ordinal);
        var seenRetainedSchedules = new HashSet<string>(StringComparer.Ordinal);
        var collectionJobs = new List<IProductCollectionJobContribution>();
        var actualSources = new List<IIntervalActualPriceSource>();
        var curveOps = ImmutableDictionary.CreateBuilder<string, ICustomCurveOperatorContribution>(StringComparer.Ordinal);
        var schedulePreviews = new List<IProductSchedulePreviewContribution>();
        var pageReports = new List<PageReportRegistration>();
        var seenPages = new HashSet<string>(StringComparer.Ordinal);
        var assistantOps = new List<IProductAssistantOperationContribution>();
        var retainedSchedules = new List<IProductRetainedScheduleContribution>();
        var dashboardWidgets = ImmutableDictionary.CreateBuilder<string, IProductDashboardWidgetContribution>(StringComparer.Ordinal);
        var marginMethodologies = ImmutableDictionary.CreateBuilder<string, IProductMarginMethodologyContribution>(StringComparer.Ordinal);
        var bodyLimits = ImmutableDictionary.CreateBuilder<string, long>(StringComparer.Ordinal);

        foreach (var module in Modules)
        {
            foreach (var cmd in module.CliCommands)
            {
                if (cli.ContainsKey(cmd.Command))
                    throw new InvalidOperationException($"Duplicate CLI command '{cmd.Command}'.");
                cli.Add(cmd.Command, cmd);
            }
            foreach (var group in module.ReferenceTables)
            {
                foreach (var spec in group.Tables)
                {
                    if (!seenRefTables.Add(spec.Table))
                        throw new InvalidOperationException($"Duplicate reference table '{spec.Table}'.");
                    refTables.Add(spec);
                }
            }
            foreach (var job in module.CollectionJobs)
            {
                if (string.IsNullOrWhiteSpace(job.Key) || !seenCollectionJobs.Add(job.Key))
                    throw new InvalidOperationException($"Duplicate or empty collection job contribution key '{job.Key}'.");
                collectionJobs.Add(job);
            }
            foreach (var src in module.ActualPriceSources)
            {
                if (string.IsNullOrWhiteSpace(src.Key) || !seenActualSources.Add(src.Key))
                    throw new InvalidOperationException($"Duplicate or empty actual price source contribution key '{src.Key}'.");
                actualSources.Add(src);
            }
            foreach (var op in module.CustomCurveOperators)
            {
                if (curveOps.ContainsKey(op.Kind))
                    throw new InvalidOperationException($"Duplicate custom curve operator '{op.Kind}'.");
                curveOps.Add(op.Kind, op);
            }
            foreach (var preview in module.SchedulePreviews)
            {
                if (string.IsNullOrWhiteSpace(preview.Key) || !seenSchedulePreviews.Add(preview.Key))
                    throw new InvalidOperationException($"Duplicate or empty schedule preview contribution key '{preview.Key}'.");
                schedulePreviews.Add(preview);
            }
            foreach (var group in module.PageReports)
            {
                foreach (var page in group.Pages)
                {
                    if (!seenPages.Add(page.PageId))
                        throw new InvalidOperationException($"Duplicate page report '{page.PageId}'.");
                    pageReports.Add(page);
                }
            }
            foreach (var opGroup in module.AssistantOperations)
            {
                if (string.IsNullOrWhiteSpace(opGroup.Key) || !seenAssistantOps.Add(opGroup.Key))
                    throw new InvalidOperationException($"Duplicate or empty assistant operations contribution key '{opGroup.Key}'.");
                assistantOps.Add(opGroup);
            }
            foreach (var retained in module.RetainedSchedules)
            {
                if (string.IsNullOrWhiteSpace(retained.Key) || !seenRetainedSchedules.Add(retained.Key))
                    throw new InvalidOperationException($"Duplicate or empty retained schedule contribution key '{retained.Key}'.");
                retainedSchedules.Add(retained);
            }
            foreach (var widget in module.DashboardWidgets)
            {
                if (string.IsNullOrWhiteSpace(widget.Kind) || dashboardWidgets.ContainsKey(widget.Kind))
                    throw new InvalidOperationException($"Duplicate or empty dashboard widget kind '{widget.Kind}'.");
                dashboardWidgets.Add(widget.Kind, widget);
            }
            foreach (var margin in module.MarginMethodologies)
            {
                foreach (var code in margin.Methodologies)
                {
                    if (string.IsNullOrWhiteSpace(code) || marginMethodologies.ContainsKey(code))
                        throw new InvalidOperationException($"Duplicate or empty margin methodology '{code}'.");
                    marginMethodologies.Add(code, margin);
                }
            }
            foreach (var (limitPath, maxBytes) in module.RequestBodySizeLimits)
            {
                if (bodyLimits.ContainsKey(limitPath))
                    throw new InvalidOperationException($"Duplicate request body size limit '{limitPath}'.");
                bodyLimits.Add(limitPath, maxBytes);
            }
        }

        CliCommands = cli.ToImmutable();
        ReferenceTables = [.. refTables.OrderBy(t => t.Table, StringComparer.Ordinal)];
        CollectionJobs = [.. collectionJobs.OrderBy(j => j.Key, StringComparer.Ordinal)];
        ActualPriceSources = [.. actualSources.OrderBy(s => s.Key, StringComparer.Ordinal)];
        CustomCurveOperatorsByKind = curveOps.ToImmutable();
        CustomCurveOperators = [.. CustomCurveOperatorsByKind.Values.OrderBy(o => o.Kind, StringComparer.Ordinal)];
        SchedulePreviews = [.. schedulePreviews.OrderBy(p => p.Key, StringComparer.Ordinal)];
        PageReports = [.. pageReports.OrderBy(p => p.PageId, StringComparer.Ordinal)];
        AssistantOperations = [.. assistantOps.OrderBy(a => a.Key, StringComparer.Ordinal)];
        RetainedSchedules = [.. retainedSchedules.OrderBy(r => r.Key, StringComparer.Ordinal)];
        DashboardWidgetsByKind = dashboardWidgets.ToImmutable();
        DashboardWidgets = [.. DashboardWidgetsByKind.Values.OrderBy(w => w.CatalogOrder).ThenBy(w => w.Kind, StringComparer.Ordinal)];
        MarginMethodologiesByCode = marginMethodologies.ToImmutable();
        RequestBodySizeLimits = bodyLimits.ToImmutable();
    }

    public IProductCollectionJobContribution? SingleCollectionJob() =>
        CollectionJobs.Length switch
        {
            0 => null,
            1 => CollectionJobs[0],
            _ => throw new InvalidOperationException("Multiple collection job modules are registered; dispatch requires an explicit module key.")
        };

    public IIntervalActualPriceSource? SingleActualPriceSource() =>
        ActualPriceSources.Length switch
        {
            0 => null,
            1 => ActualPriceSources[0],
            _ => throw new InvalidOperationException("Multiple interval actual-price modules are registered; dispatch requires an explicit module key.")
        };

    public IProductSchedulePreviewContribution? SingleSchedulePreview() =>
        SchedulePreviews.Length switch
        {
            0 => null,
            1 => SchedulePreviews[0],
            _ => throw new InvalidOperationException("Multiple schedule preview modules are registered; dispatch requires an explicit module key.")
        };

    public bool TryGetMeasureLabel(string measure, out string label) =>
        MeasureLabels.TryGetValue(measure, out label!);

    public bool TryGetBlotter(string instrumentType, out IProductBlotterContribution contribution) =>
        BlotterByInstrumentType.TryGetValue(instrumentType, out contribution!);

    public bool TryGetTradeRead(string instrumentType, out IProductTradeReadContribution contribution) =>
        TradeReadsByInstrumentType.TryGetValue(instrumentType, out contribution!);

    public bool TryGetBookReadByView(string viewName, out IProductTradeReadContribution contribution) =>
        BookReadsByViewName.TryGetValue(viewName, out contribution!);

    public bool TryGetBookReadByOperation(string operationId, out IProductTradeReadContribution contribution) =>
        BookReadsByOperationId.TryGetValue(operationId, out contribution!);

    public bool TryGetCustomCurveOperator(string kind, out ICustomCurveOperatorContribution contribution) =>
        CustomCurveOperatorsByKind.TryGetValue(kind, out contribution!);

    public bool TryGetDashboardWidget(string kind, out IProductDashboardWidgetContribution contribution) =>
        DashboardWidgetsByKind.TryGetValue(kind, out contribution!);

    public bool TryGetMarginMethodology(string methodology, out IProductMarginMethodologyContribution contribution) =>
        MarginMethodologiesByCode.TryGetValue(methodology, out contribution!);

    public void MapRoutes(ProductRouteHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        foreach (var module in Modules)
            module.MapRoutes(host);
    }

    public async Task<int?> TryRunCliAsync(string[] args)
    {
        if (args.Length == 0 || !CliCommands.TryGetValue(args[0], out var command))
            return null;
        return await command.RunAsync(args[1..]);
    }

    public (int Status, string Code, string Message)? TryMapError(Exception error, PathString apiPath, HttpContext context)
    {
        foreach (var module in Modules)
            if (module.TryMapError(error, apiPath, context) is { } mapped)
                return mapped;
        return null;
    }

    public (int Status, string Code, string Message)? TryMapFallbackError(Exception error, HttpContext context)
    {
        foreach (var module in Modules)
            if (module.TryMapFallbackError(error, context) is { } mapped)
                return mapped;
        return null;
    }
}
