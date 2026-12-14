using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Connectors;
using OpenEtrm.MarketData.Margin;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MarginCatalogRequest(
    [property: JsonRequired] FuturesReadRequest Context);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MarginEvaluateRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] string Methodology,
    ImmutableArray<Guid>? BookIds = null,
    ImmutableArray<Guid>? PortfolioIds = null,
    bool GrossPositionMargined = false,
    string? ShockFraction = null,
    string? MaintenanceRatio = null,
    string? PriceScanFraction = null,
    string? IntraCommoditySpreadRate = null,
    string? ExtremeMoveMultiplier = null,
    string? ExtremeMoveCoverFraction = null,
    string? InitialToMaintenanceRatio = null,
    string? Direction = null,
    string? CommodityAddOnRate = null,
    string? NetToGrossRatio = null,
    string? IsoMarketCode = null,
    Guid? IsoAccountId = null,
    string? ParameterSetVersion = null,
    string? MinimumPerMwhFloor = null,
    string? UndiversifiedAdderPerMwh = null,
    string? ForwardAuctionExposureMultiplier = null,
    string? NegativeObligationBufferMultiplier = null,
    string? PostedCreditLimit = null);

public sealed record MarginBookChoice(Guid Id, string Name, Guid PortfolioId, string PortfolioName, int FuturesCount);

public sealed record MarginPortfolioChoice(Guid Id, string Name, int BookCount, int FuturesCount);

public sealed record MarginMethodologyDescriptorView(
    string Id,
    string Label,
    string MethodFamily,
    string MethodVersion,
    string ResultKind,
    bool RequiresExternalEntitlement,
    string Summary);

public sealed record MarginCatalogResponse(
    string Convention,
    string ValuationAtUtc,
    string KnowledgeCutoffUtc,
    bool Working,
    int TotalFuturesPositions,
    int ValuedFuturesPositions,
    int UnvaluedFuturesPositions,
    ImmutableArray<MarginBookChoice> Books,
    ImmutableArray<MarginPortfolioChoice> Portfolios,
    ImmutableArray<MarginMethodologyDescriptorView> Methodologies);

public sealed record MarginCurrencySummaryView(
    string CurrencyCode,
    string CurrencyDisplayCode,
    string PortfolioInitialMargin,
    string? MaintenanceMargin,
    string StandaloneImSum,
    string NettingBenefit,
    string? PortfolioBasePv,
    string? PortfolioDownPv,
    string? PortfolioUpPv,
    string TotalExecutionPnl,
    string WorstScenario,
    int ContractCount,
    int TradePositionCount,
    string InputSha256,
    string OutputSha256);

public sealed record MarginContractAttributionView(
    string ContractKey,
    string ExchangeCode,
    string ProductCode,
    string FuturesSeriesCode,
    string CommodityCode,
    string CurveCode,
    string MaturityPeriod,
    string CurrencyCode,
    string CurrencyDisplayCode,
    string BookNames,
    string LongLots,
    string ShortLots,
    string NetLots,
    string MarkPrice,
    string? ShockSize,
    string? BasePv,
    string? DownShockPv,
    string? UpShockPv,
    string StandaloneIm,
    string? PortfolioContribution,
    string ExecutionPnl,
    string GrossNotional,
    int PositionCount);

public sealed record MarginComponentLineView(
    string CurrencyCode,
    string CurrencyDisplayCode,
    string Component,
    string? GroupCode,
    string Amount,
    string Explanation);

public sealed record MarginExcludedPositionView(
    Guid TradeId,
    Guid BindingId,
    string TradeReference,
    string BookName,
    string ExchangeCode,
    string ProductCode,
    string FuturesSeriesCode,
    string CurveCode,
    string SignedLots,
    string Reason);

public sealed record MarginEvaluateResponse(
    string Methodology,
    string AdapterId,
    string MethodFamily,
    string MethodVersion,
    string SoftwareVersion,
    string ParameterSetVersion,
    string ResultKind,
    bool IsOfficialClearingStatement,
    bool GrossPositionMargined,
    string ValuationAtUtc,
    string KnowledgeCutoffUtc,
    string ProvenanceNotice,
    ImmutableArray<MarginCurrencySummaryView> CurrencySummaries,
    ImmutableArray<MarginContractAttributionView> Contracts,
    ImmutableArray<MarginComponentLineView> Components,
    ImmutableArray<MarginExcludedPositionView> ExcludedPositions);

internal sealed class MarginAnalyticsStore(PreviewDatabase database, FuturesStore futuresStore)
{
    private const string ProvenanceNoticeText =
        "Internal analytical estimate computed from your booked futures positions. Not an official exchange or clearing-house margin call.";

    internal static readonly ImmutableArray<MarginMethodologyDescriptorView> SupportedMethodologies =
    [
        new(
            "NativeScenarioScan",
            "Futures Scenario Scan (PV)",
            MarginMethodFamily.InternalScenarioScan.ToString(),
            NativeScenarioScanMarginAdapter.MethodVersion,
            MarginResultKind.InternalEstimate.ToString(),
            false,
            "Reprices booked futures positions under explicit up and down parallel price shocks. Netted portfolio initial margin reflects a single parallel move across contracts in the same currency rather than cross-commodity diversification."),
        new(
            "LocalSpanRiskArray",
            "16-Scenario SPAN Risk Array (Clean-Room)",
            MarginMethodFamily.CmeSpanLegacy.ToString(),
            SpanRiskArrayEvaluator.MethodVersion,
            MarginResultKind.InternalEstimate.ToString(),
            false,
            "Evaluates booked futures through a clean-room 16-scenario SPAN risk array using explicit price-scan, intra-commodity spread, extreme-move, and initial-to-maintenance parameters."),
        new(
            "BcbsIoscoSchedule",
            "BCBS-IOSCO Standardized Schedule (NGR)",
            MarginMethodFamily.BilateralStandardizedSchedule.ToString(),
            StandardizedScheduleMarginAdapter.MethodVersion,
            MarginResultKind.InternalEstimate.ToString(),
            false,
            "Computes directional Gross Initial Margin and Net-to-Gross adjusted Net Initial Margin (40% Gross + 60% × NGR × Gross) from exact booked contract notionals."),
        new(
            "IsoPjmFtrCredit",
            "ISO PJM FTR Credit (Clean-Room)",
            MarginMethodFamily.IsoPjmFtrCredit.ToString(),
            OpenEtrm.MarketData.Iso.Ftr.PjmFtrCreditMethodology.Id,
            MarginResultKind.InternalEstimate.ToString(),
            false,
            "Internal analytical PJM FTR credit estimate combining per-path mark-to-auction/historical exposure, explicit minimum per-MWh floor, and undiversified per-MWh adder across booked PJM FTR obligations and options."),
        new(
            "IsoErcotCrrCredit",
            "ISO ERCOT CRR Credit (Clean-Room)",
            MarginMethodFamily.IsoErcotCrrCredit.ToString(),
            OpenEtrm.MarketData.Iso.Ftr.ErcotCrrCreditMethodology.Id,
            MarginResultKind.InternalEstimate.ToString(),
            false,
            "Internal analytical ERCOT CRR credit estimate combining forward auction exposure, negative-value obligation credit buffer (zero negative buffer on long options), and explicit per-MWh floor across booked ERCOT CRRs.")
    ];

    internal async Task<MarginCatalogResponse> Catalog(
        NpgsqlConnection connection,
        PreviewData data,
        InputFrame frame,
        bool working,
        DateTimeOffset knowledgeCutoffUtc,
        CancellationToken ct)
    {
        var snap = await futuresStore.ReadValuedPositions(connection, data, frame, [], [], ct);
        var byBook = snap.Positions.GroupBy(p => p.BookId).ToDictionary(g => g.Key, g => g.Count());
        var books = snap.Books
            .Select(b =>
            {
                var id = b.Id("id");
                return new MarginBookChoice(id, b.Text("name"), b.Id("portfolio_id"), b.Text("portfolio"), byBook.GetValueOrDefault(id));
            })
            .OrderBy(b => b.PortfolioName, StringComparer.Ordinal)
            .ThenBy(b => b.Name, StringComparer.Ordinal)
            .ToImmutableArray();

        var portfolios = books
            .GroupBy(b => (b.PortfolioId, b.PortfolioName))
            .Select(g => new MarginPortfolioChoice(g.Key.PortfolioId, g.Key.PortfolioName, g.Count(), g.Sum(x => x.FuturesCount)))
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToImmutableArray();

        var valuedCount = snap.Positions.Count(p => p.Holding is not null);
        var unvaluedCount = snap.Positions.Length - valuedCount;

        return new(
            database.Manifest.FuturesConvention,
            ConnectorValidation.FormatUtc(ConnectorValidation.TruncateToMicroseconds(frame.At)),
            ConnectorValidation.FormatUtc(ConnectorValidation.TruncateToMicroseconds(knowledgeCutoffUtc)),
            working,
            snap.Positions.Length,
            valuedCount,
            unvaluedCount,
            books,
            portfolios,
            SupportedMethodologies);
    }

    // A code is a display/grouping label, never an authority to translate between exact currencies.
    internal static void RequireExactCurrencyReferences(IEnumerable<(string Code, ReferenceKey Currency)> currencies)
    {
        if (currencies.GroupBy(x => x.Code, StringComparer.Ordinal)
            .Any(g => g.Select(x => x.Currency).Distinct().Skip(1).Any()))
            throw new MarketDataException("margin_currency_reference",
                "The selected positions use different currency reference versions under one label. Select a scope with one exact currency reference per label.");
    }

    internal async Task<MarginEvaluateResponse> Evaluate(
        NpgsqlConnection connection,
        PreviewData data,
        InputFrame frame,
        ScheduleContext knowledgeContext,
        MarginEvaluateRequest request,
        CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Methodology))
            throw new MarketDataException("margin_request", "Select an explicit margin methodology.");

        var exactContext = PinnedContext.Exact(knowledgeContext);
        if (OpenEtrm.Api.Modules.HostProductModules.Default.TryGetMarginMethodology(request.Methodology, out var moduleMethodology))
            return await moduleMethodology.EvaluateAsync(database, connection, frame, exactContext, request, ct);

        var snap = await futuresStore.ReadValuedPositions(
            connection, data, frame,
            request.BookIds ?? [],
            request.PortfolioIds ?? [],
            ct);

        RequireExactCurrencyReferences(snap.Positions.Select(p => (p.CurrencyCode, p.Binding.Quote.Currency)));
        return request.Methodology switch
        {
            "NativeScenarioScan" => await EvaluateNativeScenarioScan(connection, snap, frame, exactContext, request, ct),
            "LocalSpanRiskArray" => await EvaluateLocalSpan(connection, snap, frame, exactContext, request, ct),
            "BcbsIoscoSchedule" => await EvaluateBcbsIoscoSchedule(snap, frame, exactContext, request, ct),
            _ => throw new MarketDataException("margin_policy_unsupported", $"Unsupported margin methodology '{request.Methodology}'.")
        };
    }

    internal async Task<(ImmutableArray<MarginCurrencySummaryView> Summaries, ImmutableArray<MarginContractAttributionView> Contracts, ImmutableArray<MarginExcludedPositionView> Excluded)>
        EvaluateNativeScanCore(
            NpgsqlConnection connection,
            FuturesStore.ValuedFuturesSnapshot snap,
            InputFrame frame,
            ScheduleContext exactContext,
            ExactDecimal shockFraction,
            ExactDecimal? maintenanceRatio,
            bool grossPositionMargined,
            CancellationToken ct)
    {
        RequireExactCurrencyReferences(snap.Positions.Select(p => (p.CurrencyCode, p.Binding.Quote.Currency)));
        var valuationAt = ConnectorValidation.TruncateToMicroseconds(frame.At);
        var contextId = exactContext.ContextId!.Value;
        var exactKnownAt = SchedulePreview.ParseAt(exactContext.KnownAt);
        var effectiveCutoff = ConnectorValidation.TruncateToMicroseconds(exactKnownAt);
        var effectiveDate = DateOnly.FromDateTime(valuationAt.UtcDateTime);
        var paramVersion = BoundParamVersion("native_scan", $"shock_{shockFraction}");

        var excluded = ImmutableArray.CreateBuilder<MarginExcludedPositionView>();
        var valued = new List<FuturesStore.ValuedFuturesPosition>(snap.Positions.Length);
        foreach (var p in snap.Positions)
        {
            if (p.Holding is null)
            {
                excluded.Add(ToExcluded(p, p.UnavailableReason ?? "market_inputs_missing"));
                continue;
            }
            valued.Add(p);
        }

        var knownByRevision = await ReadObservationKnownAtByRevisionAsync(connection, snap, valued, contextId, exactKnownAt, ct);

        var contracts = ImmutableArray.CreateBuilder<MarginContractAttributionView>();
        var byCurrencyState = new Dictionary<string, CurrencyScanAccumulator>(StringComparer.Ordinal);

        var contractGroups = valued
            .GroupBy(p => (p.DefinitionRevisionId, p.CurveCode, p.ContractId, p.CurrencyCode))
            .OrderBy(g => g.Key.CurrencyCode, StringComparer.Ordinal)
            .ThenBy(g => g.First().DeliveryFrom)
            .ThenBy(g => g.First().FuturesSeriesCode, StringComparer.Ordinal)
            .ThenBy(g => g.Key.CurveCode, StringComparer.Ordinal)
            .ToArray();

        var keyCollisions = CountBaseKeyCollisions(contractGroups.Select(g => g.First()));

        foreach (var group in contractGroups)
        {
            var items = group.ToArray();
            var first = items[0];
            var binding = first.Binding;
            if (!snap.Inputs.TryGetValue(first.DefinitionRevisionId, out var sourceInput))
            {
                foreach (var p in items) excluded.Add(ToExcluded(p, "market_inputs_missing"));
                continue;
            }

            var knownMap = knownByRevision.GetValueOrDefault(first.DefinitionRevisionId);
            if (!TryResolveDirectScenarioContext(
                    sourceInput.Data, sourceInput.Frame, binding, contextId, effectiveDate, valuationAt, effectiveCutoff,
                    knownMap, paramVersion, shockFraction, out var scanContext, out var reason))
            {
                foreach (var p in items) excluded.Add(ToExcluded(p, reason!));
                continue;
            }

            var refRev = binding.Quote.Currency.Revision;
            var legalEntity = new ReferenceKey(refRev, "portfolio_scope");
            var scope = new MarginAccountScope(
                legalEntity,
                "INTERNAL",
                "INTERNAL",
                null,
                "PORTFOLIO",
                ClearingAccountClass.HouseProprietary,
                "NATIVE_SCAN",
                "native_pv_scan_v1",
                MarginDirection.ClearedAccountRequirement,
                grossPositionMargined);

            var maturity = first.DeliveryFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var marginPositions = items.Select(p =>
            {
                var longLots = p.SignedLots.CompareTo(default) > 0 ? p.SignedLots : ExactDecimal.Parse("0");
                var shortLots = p.SignedLots.CompareTo(default) < 0 ? -p.SignedLots : ExactDecimal.Parse("0");
                return new MarginPositionItem(
                    p.BindingId,
                    p.TradeId,
                    p.BindingId,
                    scanContext!.ExchangeCode,
                    scanContext.ProductCode,
                    scanContext.ContractCode,
                    maturity,
                    ExecutionInstrumentKind.Future,
                    null,
                    null,
                    "PORTFOLIO",
                    p.SignedLots,
                    longLots,
                    shortLots,
                    underlyingPrice: p.Holding!.Mark.Value);
            }).ToImmutableArray();

            var calcReqId = DeterministicGuid("native-margin-scan",
                $"{first.DefinitionRevisionId}|{first.CurveCode}|{first.ContractId}|{grossPositionMargined}|{shockFraction}|{ConnectorValidation.FormatUtc(valuationAt)}|{ConnectorValidation.FormatUtc(effectiveCutoff)}",
                items.Length);
            var rounding = new CashRoundingConvention(binding.Quote.Currency, ExactDecimal.Parse("0.01"), CashTieRule.ToEven, CashRoundingStage.PaymentTotal);
            var calcReq = new MarginCalculationRequest(
                calcReqId,
                scope,
                MarginMethodFamily.InternalScenarioScan,
                NativeScenarioScanMarginAdapter.MethodVersion,
                paramVersion,
                MarginPurpose.ActualPortfolio,
                effectiveDate,
                valuationAt,
                effectiveCutoff,
                binding.Quote.Currency,
                rounding,
                allowSyntheticProxy: false,
                marginPositions,
                ImmutableArray<MarginSensitivityItem>.Empty);

            var adapter = new NativeScenarioScanMarginAdapter(scanContext!, MarginResultKind.InternalEstimate);
            var detailed = await adapter.CalculateDetailedAsync(calcReq, ct);

            var longSum = items.Where(p => p.SignedLots.CompareTo(default) > 0).Aggregate(ExactDecimal.Parse("0"), (acc, p) => acc + p.SignedLots);
            var shortSum = items.Where(p => p.SignedLots.CompareTo(default) < 0).Aggregate(ExactDecimal.Parse("0"), (acc, p) => acc + (-p.SignedLots));
            var netSum = longSum - shortSum;
            var zero = ExactMoney.Parse("0", binding.Quote.Currency);
            var execPnlSum = items.Aggregate(zero, (acc, p) => acc.Add(ExactMoney.Parse(p.Holding!.ExecutionPnl.Amount.ToString(), binding.Quote.Currency)));
            var markVal = first.Holding!.Mark.Value;
            var absNet = netSum.CompareTo(default) < 0 ? -netSum : netSum;
            var grossNotional = ComputeExactNotional(absNet, binding.Quote.Multiplier, binding.LotSize.Amount, markVal, binding.Quote.Currency)
                .RoundExact(rounding, CashRoundingStage.PaymentTotal);

            var bookNames = string.Join(", ", items.Select(p => p.BookName).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal));
            var contractKey = FormatUniqueContractKey(first, maturity, keyCollisions);
            contracts.Add(new(
                contractKey,
                first.ExchangeCode,
                first.ProductCode,
                first.FuturesSeriesCode,
                first.CommodityCode,
                first.CurveCode,
                maturity,
                first.CurrencyCode,
                first.CurrencyDisplayCode,
                bookNames,
                longSum.ToString(),
                shortSum.ToString(),
                netSum.ToString(),
                markVal.ToString(),
                detailed.ShockSize.ToString(),
                detailed.BasePv.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                detailed.DownPv.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                detailed.UpPv.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                detailed.Receipt.InitialMargin.ToExactString(),
                null,
                execPnlSum.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                grossNotional.ToExactString(),
                items.Length));

            if (!byCurrencyState.TryGetValue(first.CurrencyCode, out var accState))
            {
                accState = new CurrencyScanAccumulator(first.CurrencyCode, first.CurrencyDisplayCode, binding.Quote.Currency, rounding);
                byCurrencyState[first.CurrencyCode] = accState;
            }
            accState.Add(detailed.BasePv, detailed.DownPv, detailed.UpPv, detailed.Receipt.InitialMargin, execPnlSum, items.Length, detailed.Receipt.InputSha256, detailed.Receipt.OutputSha256);
        }

        var summaries = byCurrencyState.Values
            .OrderBy(a => a.CurrencyCode, StringComparer.Ordinal)
            .Select(a => a.Build(grossPositionMargined, maintenanceRatio))
            .ToImmutableArray();

        return (summaries, contracts.ToImmutable(), excluded.ToImmutable());
    }

    private async Task<MarginEvaluateResponse> EvaluateNativeScenarioScan(
        NpgsqlConnection connection,
        FuturesStore.ValuedFuturesSnapshot snap,
        InputFrame frame,
        ScheduleContext exactContext,
        MarginEvaluateRequest request,
        CancellationToken ct)
    {
        var shockFraction = ParseBoundedFraction(request.ShockFraction, "ShockFraction", allowZero: false, maxInclusive: "1");
        ExactDecimal? maintRatio = string.IsNullOrWhiteSpace(request.MaintenanceRatio)
            ? null
            : ParseBoundedFraction(request.MaintenanceRatio, "MaintenanceRatio", allowZero: false, maxInclusive: "1");

        var (summaries, contracts, excluded) = await EvaluateNativeScanCore(
            connection, snap, frame, exactContext, shockFraction, maintRatio, request.GrossPositionMargined, ct);

        var components = ImmutableArray.CreateBuilder<MarginComponentLineView>();
        foreach (var s in summaries)
        {
            var scenarioText = s.WorstScenario switch
            {
                "DownShock" => "Down price shock",
                "UpShock" => "Up price shock",
                "Flat" => "Flat (no loss)",
                _ => s.WorstScenario
            };
            components.Add(new(s.CurrencyCode, s.CurrencyDisplayCode, ClearingMarginComponent.InitialMargin.ToString(), null, s.PortfolioInitialMargin,
                $"Portfolio parallel ±{shockFraction} futures PV scan ({scenarioText}; Base {s.PortfolioBasePv}, Down {s.PortfolioDownPv}, Up {s.PortfolioUpPv})."));
            if (s.MaintenanceMargin is { } mm)
                components.Add(new(s.CurrencyCode, s.CurrencyDisplayCode, ClearingMarginComponent.MaintenanceMargin.ToString(), null, mm,
                    $"Explicit maintenance ratio ({maintRatio}) applied to portfolio Initial Margin."));
        }

        var valuationAt = ConnectorValidation.TruncateToMicroseconds(frame.At);
        var effectiveCutoff = ConnectorValidation.TruncateToMicroseconds(SchedulePreview.ParseAt(exactContext.KnownAt));
        var paramVersion = BoundParamVersion("native_scan", $"shock_{shockFraction}");
        return new(
            "NativeScenarioScan",
            "native_futures_pv_scenario_scan",
            MarginMethodFamily.InternalScenarioScan.ToString(),
            NativeScenarioScanMarginAdapter.MethodVersion,
            NativeScenarioScanMarginAdapter.SoftwareVersion,
            paramVersion,
            MarginResultKind.InternalEstimate.ToString(),
            false,
            request.GrossPositionMargined,
            ConnectorValidation.FormatUtc(valuationAt),
            ConnectorValidation.FormatUtc(effectiveCutoff),
            ProvenanceNoticeText,
            summaries,
            contracts,
            components.ToImmutable(),
            excluded);
    }

    private async Task<MarginEvaluateResponse> EvaluateLocalSpan(
        NpgsqlConnection connection,
        FuturesStore.ValuedFuturesSnapshot snap,
        InputFrame frame,
        ScheduleContext exactContext,
        MarginEvaluateRequest request,
        CancellationToken ct)
    {
        var scanFraction = ParseBoundedFraction(request.PriceScanFraction, "PriceScanFraction", allowZero: false, maxInclusive: "1");
        var intraSpread = ParseNonNegativeDecimal(request.IntraCommoditySpreadRate, "IntraCommoditySpreadRate");
        var extremeMult = ParseDecimalRange(request.ExtremeMoveMultiplier, "ExtremeMoveMultiplier", minExclusive: "1", maxInclusive: "10");
        var extremeCover = ParseBoundedFraction(request.ExtremeMoveCoverFraction, "ExtremeMoveCoverFraction", allowZero: false, maxInclusive: "1");
        var initToMaint = ParseDecimalRange(request.InitialToMaintenanceRatio, "InitialToMaintenanceRatio", minInclusive: "1", maxInclusive: "5");

        RequireExactCurrencyReferences(snap.Positions.Select(p => (p.CurrencyCode, p.Binding.Quote.Currency)));
        var valuationAt = ConnectorValidation.TruncateToMicroseconds(frame.At);
        var contextId = exactContext.ContextId!.Value;
        var exactKnownAt = SchedulePreview.ParseAt(exactContext.KnownAt);
        var effectiveCutoff = ConnectorValidation.TruncateToMicroseconds(exactKnownAt);
        var effectiveDate = DateOnly.FromDateTime(valuationAt.UtcDateTime);
        var pubDate = DateOnly.FromDateTime(effectiveCutoff.UtcDateTime);
        var paramVersion = BoundParamVersion("local_span", $"{scanFraction}", $"x{extremeMult}", $"c{extremeCover}", $"im{initToMaint}");

        var excluded = ImmutableArray.CreateBuilder<MarginExcludedPositionView>();
        var valued = new List<FuturesStore.ValuedFuturesPosition>(snap.Positions.Length);
        foreach (var p in snap.Positions)
        {
            if (p.Holding is null) excluded.Add(ToExcluded(p, p.UnavailableReason ?? "market_inputs_missing"));
            else valued.Add(p);
        }

        var knownByRevision = await ReadObservationKnownAtByRevisionAsync(connection, snap, valued, contextId, exactKnownAt, ct);

        var summaries = ImmutableArray.CreateBuilder<MarginCurrencySummaryView>();
        var contracts = ImmutableArray.CreateBuilder<MarginContractAttributionView>();
        var components = ImmutableArray.CreateBuilder<MarginComponentLineView>();

        var one = ExactDecimal.Parse("1");
        var effectiveExtremeFactor = (extremeMult * extremeCover).CompareTo(one) > 0 ? extremeMult * extremeCover : one;

        foreach (var ccyGroup in valued.GroupBy(p => p.CurrencyCode, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var items = ccyGroup.ToArray();
            var ccyKey = items[0].Binding.Quote.Currency;
            var ccyDisplay = items[0].CurrencyDisplayCode;
            var isoCode = ConnectorValidation.IsIsoCurrency(ccyDisplay) ? ccyDisplay : ccyKey.Code.ToUpperInvariant();
            if (!ConnectorValidation.IsIsoCurrency(isoCode))
            {
                foreach (var p in items) excluded.Add(ToExcluded(p, "span_non_iso_currency"));
                continue;
            }
            var rounding = new CashRoundingConvention(ccyKey, ExactDecimal.Parse("0.01"), CashTieRule.ToEven, CashRoundingStage.PaymentTotal);
            var fineRounding = new CashRoundingConvention(ccyKey, ExactDecimal.Parse("0.0001"), CashTieRule.ToEven, CashRoundingStage.PaymentTotal);
            var zero = ExactMoney.Parse("0", ccyKey);

            // Derive per-lot price scan range via native RiskEngine (+1 lot under ±scanFraction) for each distinct contract.
            var contractGroups = items
                .GroupBy(p => (p.DefinitionRevisionId, p.CurveCode, p.ContractId))
                .OrderBy(g => g.First().CommodityCode, StringComparer.Ordinal)
                .ThenBy(g => g.First().DeliveryFrom)
                .ThenBy(g => g.First().FuturesSeriesCode, StringComparer.Ordinal)
                .ThenBy(g => g.Key.CurveCode, StringComparer.Ordinal)
                .ToArray();

            var keyCollisions = CountBaseKeyCollisions(contractGroups.Select(g => g.First()));
            var usedSpanTriples = new HashSet<(string Exch, string Prod, string Contract)>();

            var ccParams = new Dictionary<string, SpanCombinedCommodityParameters>(StringComparer.Ordinal);
            var riskArrays = ImmutableArray.CreateBuilder<SpanContractRiskArray>();
            var intraTiers = ImmutableArray.CreateBuilder<SpanIntraCommoditySpreadTier>();
            var marginPositions = ImmutableArray.CreateBuilder<MarginPositionItem>();
            var tierByCommodity = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            var contractMeta = new List<(FuturesStore.ValuedFuturesPosition First, FuturesStore.ValuedFuturesPosition[] Items, ExactDecimal PerLotScan, ExactDecimal LongSum, ExactDecimal ShortSum, ExactMoney ExecPnl, ExactMoney GrossNotional, string Maturity, string ContractKey)>();

            foreach (var cg in contractGroups)
            {
                var cgItems = cg.ToArray();
                var first = cgItems[0];
                string? reason = null;
                var knownMap = knownByRevision.GetValueOrDefault(first.DefinitionRevisionId);
                if (!snap.Inputs.TryGetValue(first.DefinitionRevisionId, out var sourceInput) ||
                    !TryResolveDirectScenarioContext(
                        sourceInput.Data, sourceInput.Frame, first.Binding, contextId, effectiveDate, valuationAt, effectiveCutoff,
                        knownMap, paramVersion, scanFraction, out var scanCtx, out reason))
                {
                    foreach (var p in cgItems) excluded.Add(ToExcluded(p, reason ?? "market_inputs_missing"));
                    continue;
                }

                // Exact per-lot scan range using native RiskEngine (+1 lot), retaining 4-decimal precision before lot/scenario scaling.
                var unitScope = new MarginAccountScope(new ReferenceKey(ccyKey.Revision, "span_unit"),
                    "INTERNAL", "INTERNAL", null, "UNIT", ClearingAccountClass.HouseProprietary,
                    "SPAN", "span_v1", MarginDirection.ClearedAccountRequirement, false);
                var mat = first.DeliveryFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                var unitPos = new MarginPositionItem(
                    DeterministicGuid("span-unit", $"{first.DefinitionRevisionId}|{first.CurveCode}|{first.ContractId}", 1),
                    DeterministicGuid("span-unit-t", $"{first.DefinitionRevisionId}|{first.CurveCode}|{first.ContractId}", 1),
                    DeterministicGuid("span-unit-b", $"{first.DefinitionRevisionId}|{first.CurveCode}|{first.ContractId}", 1),
                    scanCtx!.ExchangeCode, scanCtx.ProductCode, scanCtx.ContractCode, mat,
                    ExecutionInstrumentKind.Future, null, null, "UNIT",
                    one, one, ExactDecimal.Parse("0"),
                    underlyingPrice: first.Holding!.Mark.Value);
                var unitReq = new MarginCalculationRequest(
                    DeterministicGuid("span-unit-req", $"{first.DefinitionRevisionId}|{first.CurveCode}|{first.ContractId}|{scanFraction}|{ConnectorValidation.FormatUtc(valuationAt)}|{ConnectorValidation.FormatUtc(effectiveCutoff)}", 1),
                    unitScope, MarginMethodFamily.InternalScenarioScan, NativeScenarioScanMarginAdapter.MethodVersion,
                    paramVersion, MarginPurpose.ActualPortfolio, effectiveDate, valuationAt, effectiveCutoff,
                    ccyKey, rounding, false, [unitPos], ImmutableArray<MarginSensitivityItem>.Empty);
                var unitScan = await new NativeScenarioScanMarginAdapter(scanCtx, MarginResultKind.InternalEstimate).CalculateDetailedAsync(unitReq, ct);
                var unitDownLoss = unitScan.BasePv.Subtract(unitScan.DownPv);
                var unitUpLoss = unitScan.BasePv.Subtract(unitScan.UpPv);
                var unitWorst = unitDownLoss.CompareTo(unitUpLoss) >= 0 ? unitDownLoss : unitUpLoss;
                if (unitWorst.CompareTo(zero) < 0) unitWorst = zero;
                var perLotScan = unitWorst.Round(fineRounding, CashRoundingStage.PaymentTotal).Amount;

                var ccCode = SanitizeCode(first.CommodityCode);
                if (!ccParams.ContainsKey(ccCode))
                    ccParams[ccCode] = new SpanCombinedCommodityParameters(ccCode, ExactDecimal.Parse("0"), ExactDecimal.Parse("0"));
                if (!tierByCommodity.TryGetValue(ccCode, out var tiers))
                {
                    tiers = [];
                    tierByCommodity[ccCode] = tiers;
                }
                var tierNum = tiers.Count + 1;
                tiers.Add(tierNum);

                var spanContractCode = scanCtx.ContractCode;
                if (!usedSpanTriples.Add((scanCtx.ExchangeCode, scanCtx.ProductCode, spanContractCode)))
                {
                    var suffix = ConnectorValidation.CanonicalJsonSha256(new { first.DefinitionRevisionId, first.CurveCode, first.ContractId })[..8];
                    var prefix = spanContractCode.Length > 55 ? spanContractCode[..55] : spanContractCode;
                    spanContractCode = $"{prefix}_{suffix}";
                    usedSpanTriples.Add((scanCtx.ExchangeCode, scanCtx.ProductCode, spanContractCode));
                }

                var scenarios = BuildFuture16Scenarios(perLotScan, extremeMult, ccyKey);
                riskArrays.Add(new SpanContractRiskArray(
                    ccCode, scanCtx.ExchangeCode, scanCtx.ProductCode, spanContractCode, mat,
                    ExecutionInstrumentKind.Future, null, null, tierNum, isSpotMonth: false,
                    one, scenarios));

                foreach (var p in cgItems)
                {
                    var longLots = p.SignedLots.CompareTo(default) > 0 ? p.SignedLots : ExactDecimal.Parse("0");
                    var shortLots = p.SignedLots.CompareTo(default) < 0 ? -p.SignedLots : ExactDecimal.Parse("0");
                    marginPositions.Add(new MarginPositionItem(
                        p.BindingId, p.TradeId, p.BindingId,
                        scanCtx.ExchangeCode, scanCtx.ProductCode, spanContractCode, mat,
                        ExecutionInstrumentKind.Future, null, null, ccCode,
                        p.SignedLots, longLots, shortLots, underlyingPrice: p.Holding!.Mark.Value));
                }

                var longSum = cgItems.Where(p => p.SignedLots.CompareTo(default) > 0).Aggregate(ExactDecimal.Parse("0"), (a, p) => a + p.SignedLots);
                var shortSum = cgItems.Where(p => p.SignedLots.CompareTo(default) < 0).Aggregate(ExactDecimal.Parse("0"), (a, p) => a + (-p.SignedLots));
                var netSum = longSum - shortSum;
                var execPnl = cgItems.Aggregate(zero, (a, p) => a.Add(ExactMoney.Parse(p.Holding!.ExecutionPnl.Amount.ToString(), ccyKey)));
                var absNet = netSum.CompareTo(default) < 0 ? -netSum : netSum;
                var grossNotional = ComputeExactNotional(absNet, first.Binding.Quote.Multiplier, first.Binding.LotSize.Amount, first.Holding!.Mark.Value, ccyKey)
                    .RoundExact(rounding, CashRoundingStage.PaymentTotal);
                contractMeta.Add((first, cgItems, perLotScan, longSum, shortSum, execPnl, grossNotional, mat, FormatUniqueContractKey(first, mat, keyCollisions)));
            }

            if (riskArrays.Count == 0) continue;

            if (intraSpread.CompareTo(default) > 0)
            {
                foreach (var (ccCode, tiers) in tierByCommodity)
                {
                    for (var i = 0; i < tiers.Count; i++)
                        for (var j = i + 1; j < tiers.Count; j++)
                            intraTiers.Add(new SpanIntraCommoditySpreadTier(ccCode, tiers[i], tiers[j], intraSpread));
                }
            }

            var pkgSha = ConnectorValidation.CanonicalJsonSha256(new { paramVersion, isoCode, scanFraction = scanFraction.ToString(), intraSpread = intraSpread.ToString(), extremeMult = extremeMult.ToString(), extremeCover = extremeCover.ToString(), initToMaint = initToMaint.ToString() });
            var pkgDoc = new ConnectorEvidenceDocument($"internal-span://{paramVersion}", effectiveCutoff, pkgSha, "application/json", "operator_supplied_parameters", 1);
            var package = new SpanRiskArrayPackage(
                SpanRiskArrayParser.FormatVersion,
                "INTERNAL",
                effectiveDate,
                pubDate,
                paramVersion,
                isoCode,
                extremeCover,
                initToMaint,
                SpanNovPolicy.ExcludeNov,
                [.. ccParams.Values.OrderBy(c => c.CombinedCommodityCode, StringComparer.Ordinal)],
                riskArrays.ToImmutable(),
                intraTiers.ToImmutable(),
                ImmutableArray<SpanInterCommoditySpreadCredit>.Empty,
                pkgDoc);

            var scope = new MarginAccountScope(new ReferenceKey(ccyKey.Revision, "portfolio_scope"),
                "INTERNAL", "INTERNAL", null, "PORTFOLIO", ClearingAccountClass.HouseProprietary,
                "LOCAL_SPAN", "span_v1", MarginDirection.ClearedAccountRequirement, request.GrossPositionMargined);
            var calcReq = new MarginCalculationRequest(
                DeterministicGuid("local-span", $"{isoCode}|{paramVersion}|{request.GrossPositionMargined}|{ConnectorValidation.FormatUtc(valuationAt)}|{ConnectorValidation.FormatUtc(effectiveCutoff)}", marginPositions.Count),
                scope, MarginMethodFamily.CmeSpanLegacy, SpanRiskArrayEvaluator.MethodVersion, paramVersion,
                MarginPurpose.ActualPortfolio, effectiveDate, valuationAt, effectiveCutoff, ccyKey, rounding,
                allowSyntheticProxy: false, marginPositions.ToImmutable(), ImmutableArray<MarginSensitivityItem>.Empty);

            var receipt = await MarginAssessment.CalculateAsync(new SpanRiskArrayEvaluator(package, MarginResultKind.InternalEstimate), calcReq, ct);

            // Compute standalone IM consistently on initial-margin basis (including extreme-move scaling and initToMaint),
            // matching SpanRiskArrayEvaluator's per-position standalone scan basis without double-rounding.
            var totalStandaloneMaint = zero;
            var totalExecPnl = zero;
            foreach (var m in contractMeta)
            {
                var net = m.LongSum - m.ShortSum;
                var standaloneLots = m.LongSum + m.ShortSum;
                var contractStandaloneMaint = ExactMoney.Parse(m.PerLotScan.ToString(), ccyKey).Scale(effectiveExtremeFactor).Scale(standaloneLots);
                totalStandaloneMaint = totalStandaloneMaint.Add(contractStandaloneMaint);
                totalExecPnl = totalExecPnl.Add(m.ExecPnl);

                var standaloneContractIm = contractStandaloneMaint.Scale(initToMaint).RoundExact(rounding, CashRoundingStage.PaymentTotal);
                var signedScan = ExactMoney.Parse(m.PerLotScan.ToString(), ccyKey).Scale(net).RoundExact(rounding, CashRoundingStage.PaymentTotal);
                var downPv = signedScan.Scale(ExactDecimal.Parse("-1"));
                var bookNames = string.Join(", ", m.Items.Select(p => p.BookName).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal));
                contracts.Add(new(
                    m.ContractKey,
                    m.First.ExchangeCode, m.First.ProductCode, m.First.FuturesSeriesCode, m.First.CommodityCode, m.First.CurveCode, m.Maturity,
                    ccyGroup.Key, ccyDisplay, bookNames,
                    m.LongSum.ToString(), m.ShortSum.ToString(), net.ToString(), m.First.Holding!.Mark.Value.ToString(),
                    m.PerLotScan.ToString(), "0", downPv.ToExactString(), signedScan.ToExactString(),
                    standaloneContractIm.ToExactString(), null,
                    m.ExecPnl.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                    m.GrossNotional.ToExactString(), m.Items.Length));
            }

            var standaloneImSum = totalStandaloneMaint.Scale(initToMaint).RoundExact(rounding, CashRoundingStage.PaymentTotal);
            var portfolioIm = receipt.InitialMargin;
            var nettingBenefit = standaloneImSum.Subtract(portfolioIm);
            if (nettingBenefit.CompareTo(zero) < 0) nettingBenefit = zero;

            summaries.Add(new(
                ccyGroup.Key,
                ccyDisplay,
                portfolioIm.ToExactString(),
                receipt.MaintenanceMargin?.ToExactString(),
                standaloneImSum.ToExactString(),
                nettingBenefit.ToExactString(),
                "0",
                "-" + portfolioIm.ToExactString(),
                portfolioIm.ToExactString(),
                totalExecPnl.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                "Span16PointWorst",
                contractMeta.Count,
                marginPositions.Count,
                receipt.InputSha256,
                receipt.OutputSha256));

            // SpanRiskArrayEvaluator.receipt.Components already includes every combined-commodity component plus InitialMargin.
            foreach (var c in receipt.Components)
                components.Add(new(ccyGroup.Key, ccyDisplay, c.Component.ToString(), c.GroupCode, c.Amount.ToExactString(), c.Explanation));
        }

        return new(
            "LocalSpanRiskArray",
            "span_clean_room_local",
            MarginMethodFamily.CmeSpanLegacy.ToString(),
            SpanRiskArrayEvaluator.MethodVersion,
            SpanRiskArrayEvaluator.SoftwareVersion,
            paramVersion,
            MarginResultKind.InternalEstimate.ToString(),
            false,
            request.GrossPositionMargined,
            ConnectorValidation.FormatUtc(valuationAt),
            ConnectorValidation.FormatUtc(effectiveCutoff),
            ProvenanceNoticeText,
            summaries.ToImmutable(),
            contracts.ToImmutable(),
            components.ToImmutable(),
            excluded.ToImmutable());
    }

    private async Task<MarginEvaluateResponse> EvaluateBcbsIoscoSchedule(
        FuturesStore.ValuedFuturesSnapshot snap,
        InputFrame frame,
        ScheduleContext exactContext,
        MarginEvaluateRequest request,
        CancellationToken ct)
    {
        if (request.GrossPositionMargined)
            throw new MarketDataException("margin_scope_mismatch", "BCBS-IOSCO standardized schedule requires netted agreement scope (grossPositionMargined = false).");
        var direction = request.Direction switch
        {
            "Posted" => MarginDirection.Posted,
            "Received" => MarginDirection.Received,
            _ => throw new MarketDataException("margin_parameter_missing", "Supply explicit direction ('Posted' or 'Received') for BCBS-IOSCO schedule margin.")
        };
        var addOnRate = ParseBoundedFraction(request.CommodityAddOnRate, "CommodityAddOnRate", allowZero: false, maxInclusive: "1");
        var ngr = ParseBoundedFraction(request.NetToGrossRatio, "NetToGrossRatio", allowZero: true, maxInclusive: "1");

        var valuationAt = ConnectorValidation.TruncateToMicroseconds(frame.At);
        var effectiveCutoff = ConnectorValidation.TruncateToMicroseconds(SchedulePreview.ParseAt(exactContext.KnownAt));
        var effectiveDate = DateOnly.FromDateTime(valuationAt.UtcDateTime);
        var pubDate = DateOnly.FromDateTime(effectiveCutoff.UtcDateTime);
        var pubAt = effectiveCutoff;
        var paramVersion = BoundParamVersion("bcbs_schedule", direction.ToString().ToLowerInvariant(), $"{addOnRate}", $"ngr_{ngr}");

        var excluded = ImmutableArray.CreateBuilder<MarginExcludedPositionView>();
        var valued = new List<FuturesStore.ValuedFuturesPosition>(snap.Positions.Length);
        foreach (var p in snap.Positions)
        {
            if (p.Holding is null) excluded.Add(ToExcluded(p, p.UnavailableReason ?? "market_inputs_missing"));
            else valued.Add(p);
        }

        var summaries = ImmutableArray.CreateBuilder<MarginCurrencySummaryView>();
        var contracts = ImmutableArray.CreateBuilder<MarginContractAttributionView>();
        var components = ImmutableArray.CreateBuilder<MarginComponentLineView>();

        foreach (var ccyGroup in valued.GroupBy(p => p.CurrencyCode, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var items = ccyGroup.ToArray();
            var ccyKey = items[0].Binding.Quote.Currency;
            var ccyDisplay = items[0].CurrencyDisplayCode;
            var rounding = new CashRoundingConvention(ccyKey, ExactDecimal.Parse("0.01"), CashTieRule.ToEven, CashRoundingStage.PaymentTotal);
            var zero = ExactMoney.Parse("0", ccyKey);

            var policy = new StandardizedSchedulePolicy(
                paramVersion, pubDate, pubAt, direction,
                ExactDecimal.Parse("0.4"), ExactDecimal.Parse("0.6"), ngr,
                [new StandardizedScheduleAddOnRate("COMMODITY", "ALL", addOnRate)]);

            var contractGroups = items
                .GroupBy(p => (p.DefinitionRevisionId, p.CurveCode, p.ContractId))
                .OrderBy(g => g.First().DeliveryFrom)
                .ThenBy(g => g.First().FuturesSeriesCode, StringComparer.Ordinal)
                .ThenBy(g => g.Key.CurveCode, StringComparer.Ordinal)
                .ToArray();

            var keyCollisions = CountBaseKeyCollisions(contractGroups.Select(g => g.First()));
            var marginPositions = ImmutableArray.CreateBuilder<MarginPositionItem>();
            var totalExecPnl = zero;

            foreach (var cg in contractGroups)
            {
                var cgItems = cg.ToArray();
                var first = cgItems[0];
                var mat = first.DeliveryFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                var longSum = cgItems.Where(p => p.SignedLots.CompareTo(default) > 0).Aggregate(ExactDecimal.Parse("0"), (a, p) => a + p.SignedLots);
                var shortSum = cgItems.Where(p => p.SignedLots.CompareTo(default) < 0).Aggregate(ExactDecimal.Parse("0"), (a, p) => a + (-p.SignedLots));
                var netSum = longSum - shortSum;
                var absNet = netSum.CompareTo(default) < 0 ? -netSum : netSum;
                // Unrounded exact notional passed to StandardizedScheduleMarginAdapter so GrossIM/NetIM round once at PaymentTotal.
                var exactNotional = ComputeExactNotional(absNet, first.Binding.Quote.Multiplier, first.Binding.LotSize.Amount, first.Holding!.Mark.Value, ccyKey);
                var roundedNotional = exactNotional.RoundExact(rounding, CashRoundingStage.PaymentTotal);
                var contractGrossIm = exactNotional.Scale(addOnRate).RoundExact(rounding, CashRoundingStage.PaymentTotal);
                var contractNetIm = exactNotional.Scale(addOnRate).Scale(ExactDecimal.Parse("0.4"))
                    .Add(exactNotional.Scale(addOnRate).Scale(ExactDecimal.Parse("0.6")).Scale(ngr))
                    .RoundExact(rounding, CashRoundingStage.PaymentTotal);
                var execPnl = cgItems.Aggregate(zero, (a, p) => a.Add(ExactMoney.Parse(p.Holding!.ExecutionPnl.Amount.ToString(), ccyKey)));
                totalExecPnl = totalExecPnl.Add(execPnl);

                marginPositions.Add(new MarginPositionItem(
                    DeterministicGuid("sched-pos", $"{first.DefinitionRevisionId}|{first.CurveCode}|{first.ContractId}|{ccyGroup.Key}", 1),
                    first.TradeId, first.BindingId,
                    SanitizeCode(first.ExchangeCode), SanitizeCode(first.ProductCode), SanitizeCode(first.FuturesSeriesCode), mat,
                    ExecutionInstrumentKind.Future, null, null, "COMMODITY",
                    netSum, longSum, shortSum,
                    notionalAmount: exactNotional,
                    assetClassCode: "COMMODITY",
                    maturityBucketCode: "ALL"));

                var bookNames = string.Join(", ", cgItems.Select(p => p.BookName).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal));
                contracts.Add(new(
                    FormatUniqueContractKey(first, mat, keyCollisions),
                    first.ExchangeCode, first.ProductCode, first.FuturesSeriesCode, first.CommodityCode, first.CurveCode, mat,
                    ccyGroup.Key, ccyDisplay, bookNames,
                    longSum.ToString(), shortSum.ToString(), netSum.ToString(), first.Holding!.Mark.Value.ToString(),
                    addOnRate.ToString(), null, null, null,
                    contractGrossIm.ToExactString(), contractNetIm.ToExactString(),
                    execPnl.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                    roundedNotional.ToExactString(), cgItems.Length));
            }

            if (marginPositions.Count == 0) continue;

            var scope = new MarginAccountScope(new ReferenceKey(ccyKey.Revision, "portfolio_scope"),
                null, null, new ReferenceKey(ccyKey.Revision, "bilateral_portfolio"), "PORTFOLIO", null,
                "SCHEDULE", "bcbs_iosco_v1", direction, false);
            var calcReq = new MarginCalculationRequest(
                DeterministicGuid("bcbs-sched", $"{ccyGroup.Key}|{paramVersion}|{ConnectorValidation.FormatUtc(valuationAt)}|{ConnectorValidation.FormatUtc(effectiveCutoff)}", marginPositions.Count),
                scope, MarginMethodFamily.BilateralStandardizedSchedule, StandardizedScheduleMarginAdapter.MethodVersion, paramVersion,
                MarginPurpose.ActualPortfolio, effectiveDate, valuationAt, effectiveCutoff, ccyKey, rounding,
                allowSyntheticProxy: false, marginPositions.ToImmutable(), ImmutableArray<MarginSensitivityItem>.Empty);

            var receipt = await MarginAssessment.CalculateAsync(new StandardizedScheduleMarginAdapter(policy, MarginResultKind.InternalEstimate), calcReq, ct);
            var netIm = receipt.InitialMargin;
            var exactGrossIm = receipt.GroupBreakdowns.Aggregate(zero, (a, g) => a.Add(g.StandaloneRequirement))
                .RoundExact(rounding, CashRoundingStage.PaymentTotal);
            var ngrRelief = exactGrossIm.Subtract(netIm);
            if (ngrRelief.CompareTo(zero) < 0) ngrRelief = zero;

            summaries.Add(new(
                ccyGroup.Key, ccyDisplay, netIm.ToExactString(), null,
                exactGrossIm.ToExactString(),
                ngrRelief.ToExactString(),
                null, null, null,
                totalExecPnl.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                $"Schedule_{direction}", contractGroups.Length, items.Length, receipt.InputSha256, receipt.OutputSha256));

            foreach (var c in receipt.Components)
                components.Add(new(ccyGroup.Key, ccyDisplay, c.Component.ToString(), c.GroupCode, c.Amount.ToExactString(), c.Explanation));
        }

        return new(
            "BcbsIoscoSchedule",
            "bilateral_standardized_schedule",
            MarginMethodFamily.BilateralStandardizedSchedule.ToString(),
            StandardizedScheduleMarginAdapter.MethodVersion,
            StandardizedScheduleMarginAdapter.SoftwareVersion,
            paramVersion,
            MarginResultKind.InternalEstimate.ToString(),
            false,
            false,
            ConnectorValidation.FormatUtc(valuationAt),
            ConnectorValidation.FormatUtc(effectiveCutoff),
            ProvenanceNoticeText,
            summaries.ToImmutable(),
            contracts.ToImmutable(),
            components.ToImmutable(),
            excluded.ToImmutable());
    }

    private static async Task<Dictionary<Guid, Dictionary<Guid, DateTimeOffset>>> ReadObservationKnownAtByRevisionAsync(
        NpgsqlConnection connection,
        FuturesStore.ValuedFuturesSnapshot snap,
        List<FuturesStore.ValuedFuturesPosition> valued,
        Guid contextId,
        DateTimeOffset exactKnownAt,
        CancellationToken ct)
    {
        var result = new Dictionary<Guid, Dictionary<Guid, DateTimeOffset>>();
        foreach (var revId in valued.Select(p => p.DefinitionRevisionId).Distinct())
        {
            if (!snap.Inputs.TryGetValue(revId, out var sourceInput)) continue;
            var rawSnap = sourceInput.Data.Snapshot(sourceInput.Frame);
            var obsIds = rawSnap.Selections.Select(s => s.Observation.Key.Id).Distinct().ToArray();
            if (obsIds.Length == 0)
            {
                result[revId] = [];
                continue;
            }
            var rows = await PreviewDatabase.Rows(connection, """
                SELECT row_to_json(q)::text FROM(
                  SELECT e.observation_id AS id, k.known_from FROM market_data.knowledge_events e
                  JOIN market_data.market_knowledge_receipts k
                    ON (k.catalog_id, k.event_order, k.publication_xid) = (e.catalog_id, e.event_order, e.publication_xid)
                  CROSS JOIN (
                    SELECT m.known_through, t.known_at
                    FROM security.operation_markets m
                    JOIN security.operation_knowledge t ON (t.catalog_id, t.id) = (m.catalog_id, m.context_id)
                    WHERE m.catalog_id = $1 AND m.context_id = $3
                  ) m
                  WHERE e.catalog_id = $1 AND e.observation_id = ANY($2::uuid[]) AND e.revision_id = $4
                    AND e.event_order <= m.known_through AND k.known_from <= m.known_at AND m.known_at = $5
                ) q
                """, [sourceInput.Data.DefinitionRevision.CatalogId, obsIds, contextId, revId, exactKnownAt], ct);
            var map = new Dictionary<Guid, DateTimeOffset>(rows.Length);
            foreach (var row in rows)
                map[row.Id("id")] = row.Instant("known_from");
            result[revId] = map;
        }
        return result;
    }

    private static bool TryResolveDirectScenarioContext(
        PreviewData data,
        InputFrame frame,
        FuturesMarketBinding binding,
        Guid contextId,
        DateOnly effectiveDate,
        DateTimeOffset valuationAt,
        DateTimeOffset knowledgeCutoffUtc,
        Dictionary<Guid, DateTimeOffset>? knownAtByObservation,
        string paramVersion,
        ExactDecimal shockFraction,
        out NativeScenarioScanContext? context,
        out string? reason)
    {
        context = null;
        reason = null;
        try
        {
            var source = binding.Instrument.SettlementSource(binding, binding.Market.Curve, data.Model);
            var rawSnap = data.Snapshot(frame);
            var matching = rawSnap.Selections.Where(s => s.Input.Series == source.ObservationSeries).ToArray();
            if (matching.Length != 1)
            {
                reason = "missing_direct_observation";
                return false;
            }
            var sel = matching[0];
            if (knownAtByObservation is null || !knownAtByObservation.TryGetValue(sel.Observation.Key.Id, out var certifiedKnownFrom))
            {
                reason = "margin_knowledge_cutoff";
                return false;
            }
            var evidenceKnownAt = ConnectorValidation.TruncateToMicroseconds(certifiedKnownFrom);
            var pubDate = DateOnly.FromDateTime(evidenceKnownAt.UtcDateTime);
            if (evidenceKnownAt > knowledgeCutoffUtc || pubDate > DateOnly.FromDateTime(knowledgeCutoffUtc.UtcDateTime))
            {
                reason = "margin_knowledge_cutoff";
                return false;
            }
            var isFinal = sel.Observation.Role == ObservationRole.FinalContractSettlement;
            var expectedUse = isFinal ? InputUse.FrozenFact : InputUse.Variable;
            var adjustedSelections = sel.Input.Use == expectedUse
                ? rawSnap.Selections
                : [.. rawSnap.Selections.Select(s => s == sel ? new SelectedObservation(new InputKey(s.Input.Series, expectedUse), s.Observation) : s)];
            var boundSnap = MarketSnapshotBinding.Bind(rawSnap with { Selections = adjustedSelections }, contextId, knowledgeCutoffUtc);
            var adjustedInput = new InputKey(sel.Input.Series, expectedUse);
            var fact = binding.Instrument.ResolveSettlementFact(
                binding, binding.Market.Curve, data.Model, boundSnap, sel.Observation.Key,
                evidenceKnownAt, sel.Observation.ObservedAt, isFinal);
            var seriesRef = data.ReferenceRows("futures_series", "code", binding.Series.Key.Code).Single();
            var productRef = data.ReferenceRows("futures_products", "code", seriesRef.Text("product_code")).Single();
            var maturity = binding.Contract.DeliveryFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture);

            context = new NativeScenarioScanContext(
                effectiveDate,
                pubDate,
                paramVersion,
                boundSnap.MarketCutoff,
                SanitizeCode(productRef.Text("exchange_code")),
                SanitizeCode(productRef.Text("code")),
                SanitizeCode(binding.Series.Key.Code),
                maturity,
                data.Model,
                boundSnap,
                binding,
                adjustedInput,
                fact,
                shockFraction);
            return true;
        }
        catch (MarketDataException ex)
        {
            reason = ex.Code;
            return false;
        }
    }

    private static Dictionary<string, int> CountBaseKeyCollisions(IEnumerable<FuturesStore.ValuedFuturesPosition> firsts)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in firsts)
        {
            var mat = p.DeliveryFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var baseKey = $"{p.ExchangeCode}/{p.ProductCode}/{p.FuturesSeriesCode}/{mat}/{p.CurveCode}";
            counts[baseKey] = counts.GetValueOrDefault(baseKey) + 1;
        }
        return counts;
    }

    private static string FormatUniqueContractKey(FuturesStore.ValuedFuturesPosition first, string maturity, Dictionary<string, int> baseCounts)
    {
        var baseKey = $"{first.ExchangeCode}/{first.ProductCode}/{first.FuturesSeriesCode}/{maturity}/{first.CurveCode}";
        if (baseCounts.GetValueOrDefault(baseKey) <= 1) return baseKey;
        return $"{baseKey}#{first.DefinitionRevisionId:N}"[..(baseKey.Length + 7)];
    }

    private static ImmutableArray<ExactDecimal> BuildFuture16Scenarios(ExactDecimal perLotScan, ExactDecimal extremeMultiplier, ReferenceKey currency)
    {
        var zero = ExactDecimal.Parse("0");
        var fineRounding = new CashRoundingConvention(currency, ExactDecimal.Parse("0.0001"), CashTieRule.ToEven, CashRoundingStage.PaymentTotal);
        var baseMoney = ExactMoney.Parse(perLotScan.ToString(), currency);
        var oneThird = baseMoney.Scale(new ExactRatio(1, 3)).Round(fineRounding, CashRoundingStage.PaymentTotal).Amount;
        var twoThirds = baseMoney.Scale(new ExactRatio(2, 3)).Round(fineRounding, CashRoundingStage.PaymentTotal).Amount;
        var full = perLotScan;
        var extreme = baseMoney.Scale(extremeMultiplier).Round(fineRounding, CashRoundingStage.PaymentTotal).Amount;
        // Positive values represent losses for +1 long lot (SPAN convention: price down => loss > 0).
        return
        [
            zero, zero,
            -oneThird, -oneThird,
            oneThird, oneThird,
            -twoThirds, -twoThirds,
            twoThirds, twoThirds,
            -full, -full,
            full, full,
            -extreme, extreme
        ];
    }

    private static ExactMoney ComputeExactNotional(
        ExactDecimal absLots,
        ExactDecimal quoteMultiplier,
        ExactDecimal lotSize,
        ExactDecimal markPrice,
        ReferenceKey currency)
    {
        var absMark = markPrice.CompareTo(default) < 0 ? -markPrice : markPrice;
        return ExactMoney.Parse(absMark.ToString(), currency).Scale(quoteMultiplier).Scale(lotSize).Scale(absLots);
    }

    private static string BoundParamVersion(string prefix, params string[] parts)
    {
        var raw = $"{prefix}_{string.Join("_", parts)}";
        var cleaned = new string(raw.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-').ToArray());
        if (cleaned.Length is >= 1 and <= 64 && ConnectorValidation.IsVersion(cleaned)) return cleaned;
        var digest = ConnectorValidation.CanonicalJsonSha256(new { prefix, parts })[..12];
        var safePrefix = new string(prefix.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-').ToArray());
        if (safePrefix.Length > 50) safePrefix = safePrefix[..50];
        return $"{safePrefix}_{digest}";
    }

    private static MarginExcludedPositionView ToExcluded(FuturesStore.ValuedFuturesPosition p, string reason) =>
        new(p.TradeId, p.BindingId, p.TradeReference, p.BookName, p.ExchangeCode, p.ProductCode, p.FuturesSeriesCode, p.CurveCode, p.SignedLots.ToString(), reason);

    private static string SanitizeCode(string raw)
    {
        var cleaned = new string(raw.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-' or ':').ToArray());
        return cleaned.Length is >= 1 and <= 64 ? cleaned : "INTERNAL";
    }

    internal static ExactDecimal ParseBoundedFraction(string? text, string name, bool allowZero, string maxInclusive)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new MarketDataException("margin_parameter_missing", $"Supply an explicit value for {name}.");
        ExactDecimal value;
        try { value = ExactDecimal.Parse(text.Trim()); }
        catch (Exception) { throw new MarketDataException("margin_parameter_format", $"Invalid decimal value for {name}."); }
        var minOk = allowZero ? value.CompareTo(default) >= 0 : value.CompareTo(default) > 0;
        var max = ExactDecimal.Parse(maxInclusive);
        if (!minOk || value.CompareTo(max) > 0)
            throw new MarketDataException("margin_parameter_format", $"{name} must be {(allowZero ? ">= 0" : "> 0")} and <= {maxInclusive}.");
        return value;
    }

    private static ExactDecimal ParseNonNegativeDecimal(string? text, string name)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new MarketDataException("margin_parameter_missing", $"Supply an explicit value for {name}.");
        ExactDecimal value;
        try { value = ExactDecimal.Parse(text.Trim()); }
        catch (Exception) { throw new MarketDataException("margin_parameter_format", $"Invalid decimal value for {name}."); }
        if (value.CompareTo(default) < 0)
            throw new MarketDataException("margin_parameter_format", $"{name} must be non-negative.");
        return value;
    }

    private static ExactDecimal ParseDecimalRange(string? text, string name, string? minExclusive = null, string? minInclusive = null, string? maxInclusive = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new MarketDataException("margin_parameter_missing", $"Supply an explicit value for {name}.");
        ExactDecimal value;
        try { value = ExactDecimal.Parse(text.Trim()); }
        catch (Exception) { throw new MarketDataException("margin_parameter_format", $"Invalid decimal value for {name}."); }
        if (minExclusive is not null && value.CompareTo(ExactDecimal.Parse(minExclusive)) <= 0)
            throw new MarketDataException("margin_parameter_format", $"{name} must be > {minExclusive}.");
        if (minInclusive is not null && value.CompareTo(ExactDecimal.Parse(minInclusive)) < 0)
            throw new MarketDataException("margin_parameter_format", $"{name} must be >= {minInclusive}.");
        if (maxInclusive is not null && value.CompareTo(ExactDecimal.Parse(maxInclusive)) > 0)
            throw new MarketDataException("margin_parameter_format", $"{name} must be <= {maxInclusive}.");
        return value;
    }

    private static Guid DeterministicGuid(string scope, string key, int ordinal)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{scope}|{key}|{ordinal}"));
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    internal sealed class CurrencyScanAccumulator(string currencyCode, string displayCode, ReferenceKey currency, CashRoundingConvention rounding)
    {
        private readonly ExactMoney zero = ExactMoney.Parse("0", currency);
        private ExactMoney basePv = ExactMoney.Parse("0", currency);
        private ExactMoney downPv = ExactMoney.Parse("0", currency);
        private ExactMoney upPv = ExactMoney.Parse("0", currency);
        private ExactMoney standaloneSum = ExactMoney.Parse("0", currency);
        private ExactMoney execPnl = ExactMoney.Parse("0", currency);
        private int contractCount;
        private int positionCount;
        private readonly List<string> inputHashes = [];
        private readonly List<string> outputHashes = [];

        public string CurrencyCode => currencyCode;

        public void Add(ExactMoney b, ExactMoney d, ExactMoney u, ExactMoney standalone, ExactMoney pnl, int posCount, string inHash, string outHash)
        {
            basePv = basePv.Add(b);
            downPv = downPv.Add(d);
            upPv = upPv.Add(u);
            standaloneSum = standaloneSum.Add(standalone);
            execPnl = execPnl.Add(pnl);
            contractCount++;
            positionCount += posCount;
            inputHashes.Add(inHash);
            outputHashes.Add(outHash);
        }

        public MarginCurrencySummaryView Build(bool gross, ExactDecimal? maintenanceRatio)
        {
            var downLoss = basePv.Subtract(downPv);
            var upLoss = basePv.Subtract(upPv);
            var parallelWorst = downLoss.CompareTo(upLoss) >= 0 ? downLoss : upLoss;
            if (parallelWorst.CompareTo(zero) < 0) parallelWorst = zero;

            var portfolioIm = (gross ? standaloneSum : parallelWorst).RoundExact(rounding, CashRoundingStage.PaymentTotal);
            var roundedStandalone = standaloneSum.RoundExact(rounding, CashRoundingStage.PaymentTotal);
            var benefit = roundedStandalone.Subtract(portfolioIm);
            if (benefit.CompareTo(zero) < 0) benefit = zero;
            var maint = maintenanceRatio is { } mr
                ? portfolioIm.Scale(mr).RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString()
                : null;
            var worstLabel = gross ? "GrossPerPosition"
                : downLoss.CompareTo(zero) <= 0 && upLoss.CompareTo(zero) <= 0 ? "Flat"
                : downLoss.CompareTo(upLoss) >= 0 ? "DownShock" : "UpShock";

            var summary = new MarginCurrencySummaryView(
                currencyCode,
                displayCode,
                portfolioIm.ToExactString(),
                maint,
                roundedStandalone.ToExactString(),
                benefit.ToExactString(),
                basePv.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                downPv.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                upPv.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                execPnl.RoundExact(rounding, CashRoundingStage.PaymentTotal).ToExactString(),
                worstLabel,
                contractCount,
                positionCount,
                ConnectorValidation.CanonicalJsonSha256(new { contractReceipts = inputHashes, gross, maintenanceRatio = maintenanceRatio?.ToString() }),
                string.Empty);
            return summary with { OutputSha256 = ConnectorValidation.CanonicalJsonSha256(new { summary, contractReceipts = outputHashes }) };
        }
    }
}
