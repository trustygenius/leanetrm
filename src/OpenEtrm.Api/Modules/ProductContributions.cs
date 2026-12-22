using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.CustomCurves;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api.Modules;

// D570 Core Product-Module Contribution Contracts.
// Each interface models an actual current Core -> Product integration point;
// unused speculative extensions stay out until a named consumer needs them.

[AttributeUsage(AttributeTargets.Property)]
internal sealed class InheritedSideCalendarAttribute : Attribute;

internal interface IProductCliContribution
{
    string Command { get; }
    Task<int?> RunAsync(string[] args);
}

internal sealed record BlotterRunContext(
    PreviewDatabase Database,
    NpgsqlConnection Connection,
    PreviewData Data,
    InputFrame Frame,
    ImmutableArray<Guid> BookIds,
    ImmutableArray<Guid> PortfolioIds,
    ImmutableHashSet<Guid>? Trades=null);

internal interface IProductBlotterContribution
{
    string Key { get; }
    int Order { get; }
    ImmutableArray<string> InstrumentTypes { get; }
    Task<bool> HasVisibleRevisionsAsync(NpgsqlConnection connection, Guid catalogId, CancellationToken ct);
    Task<IBlotterProductRun?> BeginRunAsync(BlotterRunContext context, CancellationToken ct);
    Task<ImmutableArray<JsonObject>> ReadPositionAsync(BlotterRunContext context, TradePositionSelection selected, CancellationToken ct);
}

internal sealed record PositionFactsContext(
    PreviewDatabase Database,
    PreviewManifest Manifest,
    NpgsqlConnection Connection,
    TradingView View,
    ImmutableArray<Guid> BookIds,
    ImmutableArray<Guid> PortfolioIds,
    ImmutableDictionary<Guid, string> SelectedBooks,
    Guid[] ScopeBooks,
    Action<JsonElement, string, string?, string, string, string?, string?, TradeTerms> AddFact);

internal interface IProductPositionContribution
{
    string Key { get; }
    ImmutableArray<string> HeadCheckInstrumentTypes { get; }
    Task ReadFactsAsync(PositionFactsContext context, List<(int Reference, TradePositionFact Position)> facts, HashSet<Guid> references, CancellationToken ct);
    Task<ImmutableArray<Guid>> ReadAccountedTradeIdsAsync(NpgsqlConnection connection, Guid catalogId, Guid[] books, CancellationToken ct) =>
        Task.FromResult(ImmutableArray<Guid>.Empty);
    Task<(ImmutableArray<JsonElement> Rows, bool AllAvailable)> ReadRiskTradeChoicesAsync(
        NpgsqlConnection connection,
        Guid catalogId,
        ImmutableArray<Guid> books,
        ImmutableArray<Guid>? tradeIds,
        CancellationToken ct);
}

public sealed record CloseReportIntervalReceipt(
    DefinitionRevision Definitions,
    ReferenceRevision Reference,
    Guid Snapshot,
    DateTimeOffset ValuationAt,
    DateTimeOffset KnownAt,
    Guid KnowledgeContext,
    string PendingActuals,
    string Coverage,
    ImmutableArray<string> Implementations,
    ImmutableArray<(Guid Series, int Revision, DateTimeOffset KnownAt, Guid Context)> QuantityRevisions,
    ImmutableArray<(string CurveCode, Guid Series, int Revision)> Shapes,
    ImmutableArray<(Guid Batch, int? Revision, DateTimeOffset KnownAt)> Actuals,
    ImmutableArray<(string AssetCode, DateTimeOffset EffectiveFrom)> AssetVersions);

public sealed record IntervalValuationReceiptSummary(
    object ApiProjection,
    CloseReportIntervalReceipt? CloseReport,
    bool HasLocationEvidence = false);

internal sealed record PortfolioPrepareContext(
    PreviewDatabase Database,
    NpgsqlConnection Connection,
    PreviewData Data,
    InputFrame Frame,
    ScheduleContext Context,
    ScheduleContext ExactContext,
    DateTimeOffset KnownAt,
    ImmutableArray<Guid> BookIds,
    PortfolioValuationPolicy Policy,
    CloseBookRiskDefinition? ClosePolicy,
    RiskTradeSelection? Selection,
    ImmutableArray<(PreviewData Data, InputFrame Frame)> Supplemental,
    bool RequireRetainedGraphs,
    ImmutableDictionary<(Guid DefinitionRevisionId, VolSurfaceProductRef Product), WorkerBoundVolSurface>? WorkerVolSurfaces,
    ImmutableDictionary<(Guid DefinitionRevisionId, string CurveCode), WorkerCurveVolBinding>? WorkerCurveVolBindings);

internal sealed record ProductPortfolioPreparation(
    ImmutableArray<PortfolioProductSource> Sources,
    ImmutableArray<PortfolioPositionEvidence> Evidence)
{
    public ImmutableArray<Func<ImmutableArray<PortfolioDiscountEvidence>>> DiscountReaders { get; init; } = [];
    public ImmutableArray<IntervalValuationReceiptSummary> IntervalReceipts { get; init; } = [];
    public long IntervalWorkRows { get; init; }
    public ImmutableHashSet<Guid> IntervalValuationIds { get; init; } = ImmutableHashSet<Guid>.Empty;
    public ImmutableArray<Guid> IntervalReadContexts { get; init; } = [];
    public ImmutableArray<RetainedVolSurfaceBinding> VolSurfaceBindings { get; init; } = [];
    public ImmutableDictionary<Guid, BoundVolSurface> BoundVolSurfaces { get; init; } = ImmutableDictionary<Guid, BoundVolSurface>.Empty;
    public ImmutableArray<RetainedCurveVolSurfaceBinding> CurveVolBindings { get; init; } = [];
    public bool AfterSwaps { get; init; }
}

internal interface IProductValuationContribution
{
    string Key { get; }
    int EvidenceOrder => 0;
    bool AfterSwaps => false;
    void ValidatePolicy(PortfolioValuationPolicy policy);
    void ValidateCloseDefinition(CloseBookRiskDefinition definition) { }
    Task<ProductPortfolioPreparation?> PrepareAsync(PortfolioPrepareContext context, CancellationToken ct);
}

internal interface IProductScheduleSourceContribution
{
    string Key { get; }
    IBookedScheduleSource Create(PreviewDatabase database);
}

internal sealed record TradeReadContext(
    PreviewDatabase Database,
    NpgsqlConnection Connection,
    TradingView View,
    PreviewData Data);

internal interface IProductTradeReadContribution
{
    string InstrumentType { get; }
    string? BookViewName => null;
    string? BookOperationId => null;
    ImmutableArray<string> TradeErrorCodes => [];
    ImmutableArray<string> BookErrorCodes => [];
    Task<object> ReadTradeAsync(TradeReadContext context, Guid tradeId, int? revision, CancellationToken ct);
    Task<object>? ReadBookAsync(TradeReadContext context, Guid bookId, CancellationToken ct) => null;
    ToolResult? FormatTradeResult(JsonObject read, string instrumentType) => null;
    ToolResult? FormatBookResult(object read) => null;
}

internal sealed record PageReportRegistration(
    string PageId,
    string? Tool,
    ImmutableHashSet<string> Operations,
    string? Name,
    bool Navigable = true,
    bool IsBlotterPage = false,
    Func<ToolCall, bool>? ShowsFilter = null);

internal interface IProductPageReportContribution
{
    string Key { get; }
    ImmutableArray<PageReportRegistration> Pages { get; }
}

internal sealed record AssistantOperationSpec(
    string Page,
    string Permissions,
    bool CurrentOnly,
    string Reads,
    string Writes = "");

internal interface IProductAssistantOperationContribution
{
    string Key { get; }
    ImmutableArray<AssistantOperationSpec> Operations { get; }
    bool? NeedsFinancialContext(AssistantOperation operation) => null;
}

internal sealed record ProductReferenceTableSpec(
    string Table,
    string KeyColumn,
    bool OptionalInLegacyCatalogs = false);

internal interface IProductReferenceTableContribution
{
    string Key { get; }
    ImmutableArray<ProductReferenceTableSpec> Tables { get; }
}

internal interface IProductCollectionJobContribution
{
    string Key { get; }
    Task<JsonNode?> ReadDirectoryAsync(NpgsqlConnection connection, int collectionPage, CancellationToken ct);
    Task<JsonElement> UpdateAsync(NpgsqlConnection connection, CollectionJobUpdate request, CancellationToken ct);
}

internal interface IProductRetainedScheduleContribution
{
    string Key { get; }
    void RequireGeometry(SidedInstrument instrument, CancellationToken ct);
    bool TryCollectPorts(
        SidedInstrument instrument,
        IReadOnlyList<ScheduleDefinition> definitions,
        List<RetainedScheduleOutput> outputs,
        List<RetainedScheduleInput> inputs);
}

internal interface IProductSchedulePreviewContribution
{
    string Key { get; }
    Task<object> ReadPublishedProductsAsync(NpgsqlConnection connection, TouProductStore products, PinnedContext pin, CancellationToken ct);
    Task<object> ReadCatalogAsync(NpgsqlConnection connection, PreviewDatabase database, TouProductStore products, PinnedContext pin, CancellationToken ct);
    ImmutableArray<string> EligibleCurveCodes(PreviewData data);
}

internal sealed record IntervalActualSourceInfo(
    Guid Id,
    string Name,
    string Market,
    string ClockCode,
    int Minutes,
    JsonElement Display);

internal interface IIntervalActualPriceSource
{
    string Key { get; }
    Task<IntervalActualSourceInfo> ReadSourceAsync(NpgsqlConnection connection, Guid sourceId, CancellationToken ct);
    Task<(ImmutableArray<IntervalActual> Rows, Guid ContextId)> ReadPricesAsync(
        NpgsqlConnection connection,
        Guid sourceId,
        DateTimeOffset from,
        DateTimeOffset to,
        DateTimeOffset knownAt,
        CancellationToken ct);
}

internal interface ICustomCurveOperatorContribution
{
    string Kind { get; }
    ImmutableArray<string> NonScalarParameters { get; }
    ImmutableArray<string> NodeChildTables => [];
    ImmutableArray<string> AllowedParameters(RecipeNode node);
    object OperatorDescriptor();
    bool IsDedicatedProductSplice(RecipeDefinition definition, RecipeNode splice);
    Task AppendCatalogExtrasAsync(NpgsqlConnection connection, PreviewData data, PinnedContext pin, Dictionary<string, object?> catalog, CancellationToken ct);
    Task<CustomCurves.CurveRead> PreviewOutputAsync(NpgsqlConnection connection, PreviewDatabase database, PinnedContext pin, CustomCurvePreviewRequest body, PreviewData data, CancellationToken ct);
    Task PersistNodeAsync(NpgsqlConnection connection, Guid catalogId, Guid curveId, int version, PreviewData data, RecipeNode node, CancellationToken ct);
    Task ValidateBeforeSaveAsync(NpgsqlConnection connection, Guid catalogId, PreviewData data, RecipeDefinition definition, Func<Task<ImmutableArray<CustomCurveVersion>>> readVersions, CancellationToken ct);
    Task<ImmutableDictionary<(Guid CurveId, int Version, string NodeId), ImmutableDictionary<string, string>>> ReadNodeParametersAsync(
        NpgsqlConnection connection, Guid catalogId, CancellationToken ct) =>
        Task.FromResult(ImmutableDictionary<(Guid CurveId, int Version, string NodeId), ImmutableDictionary<string, string>>.Empty);
    MarketDataException? TranslatePublishError(PostgresException error) => null;
}

internal interface IProductDashboardWidgetContribution
{
    string Kind { get; }
    string Name { get; }
    string Description { get; }
    int CatalogOrder => 40;
    ImmutableArray<string> AllowedItems { get; }
}

internal interface IProductMarginMethodologyContribution
{
    ImmutableArray<string> Methodologies { get; }
    Task<MarginEvaluateResponse> EvaluateAsync(
        PreviewDatabase database,
        NpgsqlConnection connection,
        InputFrame frame,
        ScheduleContext exactContext,
        MarginEvaluateRequest request,
        CancellationToken ct);
}
