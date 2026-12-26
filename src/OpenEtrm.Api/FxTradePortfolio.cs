using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;

namespace OpenEtrm.Api;

internal sealed record FxPortfolioInput(
    PreviewData Data,
    InputFrame Frame,
    MarketSnapshot Snapshot,
    ValuationPortfolio Portfolio,
    string Measure,
    ImmutableArray<PortfolioPositionEvidence> Evidence,
    FxWorkspaceStore.RetainedFxTablePin? FxTablePin,
    ImmutableArray<PortfolioDiscountEvidence> DiscountInputs);

internal sealed record FxPortfolioPreparation(
    ImmutableArray<FxPortfolioInput> Groups,
    ImmutableArray<ExcludedPosition> Excluded,
    FxWorkspaceStore.RetainedFxTablePin? FxTablePin);

internal static class FxTradePortfolio
{
    internal static bool Excludable(string? code) => code is
        "fx_table_not_selected" or "fx_delivery_due" or "fx_table_coverage" or "fx_path" or "fx_bundle" or
        "discount_curve" or "discount_coverage" or "other_definition_versions";

    internal static SidedInstrument MaterializeInstrument(FxTradePosition pos)
    {
        var nearDate = DateOnly.ParseExact(pos.NearValueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (pos.Kind == FxTradePositions.ForwardType)
            return new FxForwardInstrument(
                pos.InstrumentId, pos.BaseCurrency, pos.QuoteCurrency, pos.ValuationCurrency,
                pos.ValuationPolicy, nearDate, pos.NearRate, pos.Discounting);
        if (pos.Kind == FxTradePositions.SwapType && pos.FarValueDate is { } farText && pos.FarRate is { } farRate && pos.FarBaseRatio is { } ratio)
            return new FxSwapInstrument(
                pos.InstrumentId, pos.BaseCurrency, pos.QuoteCurrency, pos.ValuationCurrency,
                pos.ValuationPolicy, nearDate, pos.NearRate,
                DateOnly.ParseExact(farText, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                farRate, ratio, pos.Discounting);
        throw new MarketDataException("fx_trade_metadata", "Stored FX instrument terms are incomplete.");
    }

    internal static async Task<(FxValuationBinding Binding, FxWorkspaceStore.RetainedFxTablePin Pin)> ResolveFxBinding(
        NpgsqlConnection connection,
        Guid catalogId,
        Guid contextId,
        FxValuationSelection selection,
        FxWorkspaceStore.WorkerPinnedFxTable? workerInstrumentTable,
        CancellationToken ct)
    {
        if (selection is null || selection.TableId == Guid.Empty || selection.Revision < 1 || selection.Paths.IsDefault || selection.Paths.Length > 64)
            throw new MarketDataException("fx_reporting_selection", "Supply an explicit FX table revision and conversion paths.");
        FxObservedTable table;
        Guid tableRevisionId;
        if (workerInstrumentTable is not null)
        {
            if (workerInstrumentTable.Table.TableId != selection.TableId || workerInstrumentTable.Table.Revision != selection.Revision)
                throw new MarketDataException("fx_bundle_missing", "The selected FX valuation table revision does not match the job's pinned FX table.");
            table = workerInstrumentTable.Table;
            tableRevisionId = workerInstrumentTable.TableRevisionId;
        }
        else
        {
            var rawTables = await FxWorkspaceStore.ReadRawTables(connection, catalogId, contextId, ct);
            var raw = rawTables.FirstOrDefault(r => r.Id("tableId") == selection.TableId && r.GetProperty("revision").GetInt32() == selection.Revision);
            if (raw.ValueKind == JsonValueKind.Undefined)
                throw new MarketDataException("fx_bundle_missing", "The selected FX valuation table revision is unavailable at this knowledge cutoff.");
            table = FxWorkspaceStore.ParseObservedTable(catalogId, raw);
            tableRevisionId = raw.Id("id");
        }
        var refRev = table.ReferenceRevision;
        var pathBuilder = ImmutableDictionary.CreateBuilder<(ReferenceKey From, ReferenceKey To), ImmutableArray<FxTableLeg>>();
        foreach (var path in selection.Paths)
        {
            if (path is null || string.IsNullOrWhiteSpace(path.FromCurrency) || string.IsNullOrWhiteSpace(path.ToCurrency) ||
                string.Equals(path.FromCurrency.Trim(), path.ToCurrency.Trim(), StringComparison.OrdinalIgnoreCase) ||
                path.Legs.IsDefaultOrEmpty || path.Legs.Length > 2 ||
                path.Legs.Any(l => l is null || string.IsNullOrWhiteSpace(l.BaseCurrency) || string.IsNullOrWhiteSpace(l.QuoteCurrency) ||
                    string.Equals(l.BaseCurrency.Trim(), l.QuoteCurrency.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new MarketDataException("fx_path", "Supply explicit ordered legs with distinct currencies for each FX valuation path.");
            var from = new ReferenceKey(refRev, path.FromCurrency.Trim());
            var to = new ReferenceKey(refRev, path.ToCurrency.Trim());
            var legs = path.Legs.Select(l => new FxTableLeg(new(refRev, l.BaseCurrency.Trim()), new(refRev, l.QuoteCurrency.Trim()), l.Inverse)).ToImmutableArray();
            if (!pathBuilder.TryAdd((from, to), legs))
                throw new MarketDataException("fx_path", $"Duplicate FX valuation path declared for '{from.Code}' -> '{to.Code}'.");
        }
        var binding = new FxValuationBinding(table, pathBuilder.ToImmutable());
        var pin = new FxWorkspaceStore.RetainedFxTablePin(
            FxWorkspaceStore.InstrumentFxPinPurpose, table.TableId, tableRevisionId, table.Revision, table.Code,
            refRev.CatalogId, refRev.RevisionId);
        return (binding, pin);
    }

    internal static async Task<FxPortfolioPreparation> Prepare(
        NpgsqlConnection connection,
        PreviewDatabase database,
        PreviewData rootData,
        InputFrame rootFrame,
        ImmutableArray<FxTradePosition> positions,
        ImmutableArray<(PreviewData Data, InputFrame Frame)> supplied,
        FxValuationSelection? fxValuation,
        FxWorkspaceStore.WorkerPinnedFxTable? workerInstrumentTable,
        CancellationToken ct)
    {
        if (positions.IsDefault || supplied.IsDefault || rootFrame.ContextId is not { } contextId)
            throw new MarketDataException("fx_trade_context", "FX valuation requires a certified context.");
        FxValuationBinding? fxBinding = null;
        FxWorkspaceStore.RetainedFxTablePin? fxPin = null;
        if (fxValuation is not null)
            (fxBinding, fxPin) = await ResolveFxBinding(connection, database.Manifest.CatalogId, contextId, fxValuation, workerInstrumentTable, ct);
        if (positions.IsEmpty)
            return new([], [], fxPin);

        var context = PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection, contextId, ct)).Context);
        var knownAt = SchedulePreview.ParseAt(context.KnownAt);
        var valuationDate = DateOnly.FromDateTime(rootFrame.At.UtcDateTime);

        var excluded = ImmutableArray.CreateBuilder<ExcludedPosition>();
        ExcludedPosition Exclude(FxTradePosition p, string reason) => new(
            p.Trade, p.Binding, p.Book.Id("id"), TradingReference.Trade(p.Head), p.Kind, reason);

        if (fxBinding is null)
        {
            foreach (var p in positions) excluded.Add(Exclude(p, "fx_table_not_selected"));
            return new([], excluded.ToImmutable(), fxPin);
        }

        // Group admitted markets by ReferenceRevision (prefer root market when matching).
        var marketByRef = new Dictionary<ReferenceRevision, (PreviewData Data, InputFrame Frame)>();
        marketByRef[rootData.ReferenceRevision] = (rootData, rootFrame);
        foreach (var item in supplied)
            marketByRef.TryAdd(item.Data.ReferenceRevision, item);

        var groups = ImmutableArray.CreateBuilder<FxPortfolioInput>();
        foreach (var refGroup in positions.GroupBy(p => p.Reference).OrderBy(g => g.Key.RevisionId))
        {
            if (!marketByRef.TryGetValue(refGroup.Key, out var market) || fxBinding.Table.ReferenceRevision != refGroup.Key)
            {
                foreach (var p in refGroup) excluded.Add(Exclude(p, "other_definition_versions"));
                continue;
            }
            var snapshot = MarketSnapshotBinding.Bind(market.Data.Snapshot(market.Frame), contextId, knownAt);
            var discountDefaults = new Dictionary<ReferenceKey, CurrencyDiscountCurve?>();
            async Task<CurrencyDiscountCurve?> GetDefault(ReferenceKey currency)
            {
                if (discountDefaults.TryGetValue(currency, out var existing)) return existing;
                var loaded = await SwapStore.CurrencyDefault(connection, database.Manifest.CatalogId, market.Data, market.Frame, currency, ct);
                discountDefaults[currency] = loaded;
                return loaded;
            }

            foreach (var kindGroup in refGroup.GroupBy(p => p.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var identities = new InstrumentIdentityMap(database.Manifest.CatalogId);
                var instruments = new Dictionary<Guid, SidedInstrument>();
                var trades = ImmutableArray.CreateBuilder<Trade>();
                var evidence = ImmutableArray.CreateBuilder<PortfolioPositionEvidence>();
                var discountInputs = ImmutableArray.CreateBuilder<PortfolioDiscountEvidence>();
                var instrumentDiscounting = ImmutableDictionary.CreateBuilder<Guid, ISideDiscounting>();
                var undiscountedProvider = new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted);

                foreach (var pos in kindGroup)
                {
                    var nearDate = DateOnly.ParseExact(pos.NearValueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    if (nearDate < valuationDate)
                    {
                        excluded.Add(Exclude(pos, "fx_delivery_due"));
                        continue;
                    }

                    // Validate explicit FX path & table coverage before admitting into valuation portfolio.
                    var otherCurrency = pos.ValuationCurrency == pos.BaseCurrency ? pos.QuoteCurrency : pos.BaseCurrency;
                    try
                    {
                        var legs = fxBinding.RequirePath(otherCurrency, pos.ValuationCurrency);
                        if (pos.ValuationPolicy == FxValuationPolicy.TwoCurveSpotPv)
                        {
                            _ = fxBinding.Table.SpotRate(otherCurrency, pos.ValuationCurrency, legs);
                        }
                        else
                        {
                            _ = fxBinding.Table.Rate(otherCurrency, pos.ValuationCurrency, legs, nearDate);
                            if (pos.FarValueDate is { } farStr)
                                _ = fxBinding.Table.Rate(otherCurrency, pos.ValuationCurrency, legs,
                                    DateOnly.ParseExact(farStr, "yyyy-MM-dd", CultureInfo.InvariantCulture));
                        }
                    }
                    catch (MarketDataException err) when (err.Code is "fx_path" or "fx_rate_missing" or "fx_table_coverage" or "fx_bundle")
                    {
                        excluded.Add(Exclude(pos, err.Code == "fx_rate_missing" ? "fx_table_coverage" : err.Code));
                        continue;
                    }

                    var candidate = MaterializeInstrument(pos);
                    ISideDiscounting provider;
                    MultiCurrencyDefaultDiscounting? multiDisc = null;
                    if (!pos.Discounting)
                    {
                        provider = undiscountedProvider;
                    }
                    else
                    {
                        var paymentKeys = candidate.Sides
                            .Select(m => (CurrencyCashSide)m.Side)
                            .Where(s => s.NativeDiscounted)
                            .Select(s => s.Payment)
                            .Distinct()
                            .ToImmutableArray();
                        var curves = new Dictionary<ReferenceKey, CurrencyDiscountCurve?>();
                        foreach (var ccy in paymentKeys.Select(k => k.Currency).Distinct())
                            curves[ccy] = await GetDefault(ccy);
                        try
                        {
                            multiDisc = new MultiCurrencyDefaultDiscounting(paymentKeys, snapshot, true, curves);
                            provider = multiDisc;
                        }
                        catch (MarketDataException err) when (err.Code is "discount_curve_missing" or "discount_curve" or "discount_coverage")
                        {
                            excluded.Add(Exclude(pos, err.Code == "discount_curve_missing" ? "discount_curve" : err.Code));
                            continue;
                        }
                    }

                    if (!instruments.TryGetValue(pos.InstrumentId, out var retained))
                    {
                        retained = identities.Retain(candidate);
                        instruments.Add(pos.InstrumentId, retained);
                        instrumentDiscounting[retained.Id] = provider;
                        if (multiDisc is not null)
                        {
                            foreach (var kv in multiDisc.Inputs)
                                discountInputs.Add(new(retained.Id, kv.Key, kv.Value));
                        }
                    }

                    var qty = new Quantity(pos.SignedBaseNotional, pos.BaseCurrency);
                    var book = pos.Book.Id("id");
                    trades.Add(new(pos.Trade, book, [new(pos.Binding, retained, qty)]));
                    evidence.Add(new(
                        pos.Trade, int.Parse(pos.Head.Text("revision"), CultureInfo.InvariantCulture),
                        pos.Binding, pos.InstrumentId, pos.InstrumentId, book,
                        pos.Measure, market.Data.DefinitionRevision.RevisionId,
                        int.Parse(pos.Head.Text("publication_order"), CultureInfo.InvariantCulture), qty)
                    {
                        TradeReference = TradingReference.Trade(pos.Head),
                        InstrumentReference = TradingReference.Instrument(pos.Head),
                        InstrumentType = pos.Kind
                    });
                }

                if (trades.Count == 0) continue;
                var setup = new ValuationSetup(
                    ValuationMeasure.PresentValue,
                    ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                    null)
                {
                    InstrumentDiscounting = instrumentDiscounting.ToImmutable(),
                    FxBinding = fxBinding
                };
                var portfolio = ValuationPortfolio.FromTrades(trades.ToImmutable(), setup);
                var measure = kindGroup.Key == FxTradePositions.SwapType ? FxTradePositions.SwapMeasure : FxTradePositions.ForwardMeasure;
                groups.Add(new(market.Data, market.Frame, snapshot, portfolio, measure, evidence.ToImmutable(), fxPin, discountInputs.ToImmutable()));
            }
        }

        return new(groups.ToImmutable(), excluded.ToImmutable(), fxPin);
    }

    // Each valued position, with the discount timing its valuation states where it declares a current present value.
    internal static async Task<(ImmutableDictionary<(Guid TradeId, Guid BindingId), ExactMoney> Values, ImmutableDictionary<(Guid TradeId, Guid BindingId), ValuationDiscountTiming> Timings, ImmutableDictionary<(Guid TradeId, Guid BindingId), string> Unavailable)> EvaluateForBlotter(
        NpgsqlConnection connection,
        PreviewDatabase database,
        PreviewData data,
        InputFrame frame,
        ImmutableArray<FxTradePosition> positions,
        FxValuationSelection? fxValuation,
        CancellationToken ct)
    {
        var values = ImmutableDictionary.CreateBuilder<(Guid TradeId, Guid BindingId), ExactMoney>();
        var timings = ImmutableDictionary.CreateBuilder<(Guid TradeId, Guid BindingId), ValuationDiscountTiming>();
        var unavailable = ImmutableDictionary.CreateBuilder<(Guid TradeId, Guid BindingId), string>();
        if (positions.IsEmpty) return (values.ToImmutable(), timings.ToImmutable(), unavailable.ToImmutable());

        var prep = await Prepare(connection, database, data, frame, positions, [(data, frame)], fxValuation, null, ct);
        foreach (var ex in prep.Excluded)
            unavailable[(ex.TradeId, ex.BindingId)] = ex.Reason;
        if (prep.Groups.IsEmpty)
            return (values.ToImmutable(), timings.ToImmutable(), unavailable.ToImmutable());

        var context = PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection, frame.ContextId!.Value, ct)).Context);
        foreach (var group in prep.Groups)
        {
            var market = await CustomCurves.PrepareMarket(
                connection, database, group.Data, group.Frame, group.Snapshot, context,
                group.Portfolio.Instruments, [], CustomCurves.MarketPreparation.ValuationDependencies, ct, activePrices: []);
            var val = group.Portfolio.Setup.FxBinding is { } b
                ? market.Valuation.WithFxTables([b.Table])
                : market.Valuation;
            var prepared = RiskEngine.PrepareConnected(val, market.Bindings, [group.Portfolio], market.Authority, ct);
            var run = RiskEngine.CalculateExact(prepared, [], RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings);
            foreach (var v in run.Groups.Single().BasePositions)
                values[(v.TradeId, v.BindingId)] = v.Value;
            foreach (var (held, timing) in RiskEngine.DiscountTimings(prepared, ct))
                timings[(held.TradeId, held.BindingId)] = timing;
        }
        return (values.ToImmutable(), timings.ToImmutable(), unavailable.ToImmutable());
    }
}
