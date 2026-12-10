using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Iso.Virtuals;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.Api;

internal sealed record IsoVirtualPortfolioInput(
    PreviewData Data,
    InputFrame Frame,
    MarketSnapshot Snapshot,
    ValuationPortfolio Portfolio,
    ImmutableArray<PortfolioPositionEvidence> Evidence,
    ImmutableDictionary<Guid, IsoVirtualInstrument> Instruments);

internal sealed record IsoVirtualValuationSummary(
    ExactMoney DaClearedCash,
    ExactMoney RtFloatingValue,
    ExactMoney RealizedDartPnl,
    ExactMoney UnrealizedDartPnl,
    ExactMoney NetDartPnl,
    int SettledHours,
    int UnsettledHours,
    int TotalHours,
    ExactDecimal TotalClearedMwh,
    ImmutableArray<IsoVirtualHourLine> Hours,
    IsoVirtualInstrument Instrument,
    IsoVirtualValuationBreakdown UnitBreakdown);

internal static class IsoVirtualPortfolio
{
    internal static async Task<ImmutableArray<IsoVirtualPortfolioInput>> Prepare(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<IsoVirtualPosition> positions,
        ImmutableArray<(PreviewData Data, InputFrame Frame)> supplied,
        bool requirePinnedSources,
        CancellationToken ct)
    {
        if (positions.IsDefault || supplied.IsDefault || frame.ContextId is not { } contextId)
            throw Invalid("Select exact ISO virtual holdings and admitted sources under a certified context.");
        if (positions.IsEmpty) return [];

        var context = PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection, contextId, ct)).Context);
        var knownAt = SchedulePreview.ParseAt(context.KnownAt);
        var topologyStore = new IsoTopologyStore(database);
        var result = ImmutableArray.CreateBuilder<IsoVirtualPortfolioInput>();

        foreach (var group in positions.GroupBy(p => p.Definition).OrderBy(g => g.Key))
        {
            var exact = await MarketInputSelection.ExactSource(database, connection, group.Key, ct);
            var source = await MarketInputSelection.Resolve(
                database, connection, frame, exact,
                supplied, requirePinnedSources, ct);
            MarketInputSelection.Require(source, frame, exact);
            var snapshot = MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame), contextId, knownAt);

            var identities = new InstrumentIdentityMap(database.Manifest.CatalogId);
            var sideIdentities = new Dictionary<Guid, (DefinitionIdentity Economics, DefinitionIdentity? Binding, string? Schedule)>();
            var instruments = new Dictionary<Guid, IsoVirtualInstrument>();
            var marketCache = new Dictionary<(Guid RefCat, Guid RefRev, string Iso, DateOnly OpDate), (IsoMarketContract Contract, PowerClock Clock)>();
            var evidenceCache = new Dictionary<(Guid RefCat, Guid RefRev, string Iso, DateOnly OpDate), ImmutableArray<RtEvidenceRow>>();
            var trades = ImmutableArray.CreateBuilder<Trade>();
            var evidence = ImmutableArray.CreateBuilder<PortfolioPositionEvidence>();

            // Pre-batch RT evidence reads per (refCat, refRev, isoCode, operatingDate) so multi-day books query PG once per market/day
            foreach (var mGroup in group.GroupBy(p => (
                RefCat: p.Instrument.Id("iso_reference_catalog_id"),
                RefRev: p.Instrument.Id("iso_reference_revision_id"),
                Iso: p.IsoMarketCode,
                OpDate: DateOnly.ParseExact(p.OperatingDate, "yyyy-MM-dd", CultureInfo.InvariantCulture))))
            {
                var nodeIds = new HashSet<Guid>();
                DateTimeOffset minStart = DateTimeOffset.MaxValue;
                DateTimeOffset maxEnd = DateTimeOffset.MinValue;
                foreach (var pos in mGroup)
                {
                    nodeIds.Add(pos.Instrument.Id("source_node_id"));
                    if (pos.Instrument.OptionalText("sink_node_id") is { } sk && Guid.TryParse(sk, out var skId))
                        nodeIds.Add(skId);
                    foreach (var sl in pos.Slots.EnumerateArray())
                    {
                        var st = ParseUtc(sl.Text("hour_start_utc"));
                        var en = ParseUtc(sl.Text("hour_end_utc"));
                        if (st < minStart) minStart = st;
                        if (en > maxEnd) maxEnd = en;
                    }
                }
                if (nodeIds.Count > 0 && minStart < maxEnd)
                {
                    evidenceCache[mGroup.Key] = await LoadRtEvidence(
                        connection, database.Manifest.CatalogId,
                        mGroup.Key.RefCat, mGroup.Key.RefRev, mGroup.Key.Iso,
                        [..nodeIds.Order()], minStart, maxEnd, ct);
                }
            }

            foreach (var position in group)
            {
                if (!instruments.TryGetValue(position.InstrumentId, out var instrument))
                {
                    instrument = await HydrateInstrument(
                        connection, database, topologyStore, position, snapshot,
                        marketCache, evidenceCache, ct);
                    foreach (var side in instrument.Sides.Select(m => m.Side))
                    {
                        var sideKey = (DefinitionIdentity.For(side), side.PricingBindingIdentity, side.RetainedSchedule?.Manifest);
                        if (sideIdentities.TryGetValue(side.Id, out var priorSide) && priorSide != sideKey)
                            throw new MarketDataException("side_identity",
                                "An exact ISO virtual Side identity cannot reinterpret its immutable economics.");
                        sideIdentities[side.Id] = sideKey;
                    }
                    instrument = identities.Retain(instrument);
                    instruments.Add(position.InstrumentId, instrument);
                }

                var quantity = new Quantity(position.QuantityScale, position.EnergyQuantity);
                var book = position.Book.Id("id");
                trades.Add(new Trade(position.Trade, book, [new TradeInstrument(position.Binding, instrument, quantity)]));
                evidence.Add(new(
                    position.Trade,
                    int.Parse(position.Head.Text("revision"), CultureInfo.InvariantCulture),
                    position.Binding,
                    position.InstrumentId,
                    position.InstrumentId,
                    book,
                    IsoVirtualPositions.Measure,
                    group.Key,
                    int.Parse(position.Head.Text("publication_order"), CultureInfo.InvariantCulture),
                    quantity)
                {
                    TradeReference = TradingReference.Trade(position.Head),
                    InstrumentReference = TradingReference.Instrument(position.Head),
                    InstrumentType = IsoVirtualPositions.Type,
                });
            }

            var setup = new ValuationSetup(
                ValuationMeasure.PresentValue,
                ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted));
            var portfolio = ValuationPortfolio.FromTrades(trades.ToImmutable(), setup);
            result.Add(new(source.Data, source.Frame, snapshot, portfolio, evidence.ToImmutable(), instruments.ToImmutableDictionary()));
        }

        return result.ToImmutable();
    }

    internal static async Task<ImmutableDictionary<(Guid TradeId, Guid BindingId), IsoVirtualValuationSummary>> EvaluateDetails(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<IsoVirtualPosition> positions,
        CancellationToken ct)
    {
        var groups = await Prepare(connection, database, frame, positions, [], false, ct);
        var values = ImmutableDictionary.CreateBuilder<(Guid TradeId, Guid BindingId), IsoVirtualValuationSummary>();
        if (groups.IsEmpty) return values.ToImmutable();

        var context = PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection, frame.ContextId!.Value, ct)).Context);
        var posByKey = positions.ToDictionary(p => (p.Trade, p.Binding));

        foreach (var group in groups)
        {
            var dependencies = group.Portfolio.Declare(group.Snapshot).SelectMany(c => c.Dependencies).Distinct().ToImmutableArray();
            var market = await CustomCurves.PrepareMarket(
                connection, database, group.Data, group.Frame, group.Snapshot, context,
                group.Portfolio.Instruments, dependencies, CustomCurves.MarketPreparation.ValuationDependencies, ct, activePrices: []);
            var prepared = RiskEngine.PrepareConnected(market.Valuation, market.Bindings, [group.Portfolio], market.Authority, ct);
            var run = RiskEngine.CalculateExact(prepared, [], RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings);

            foreach (var posVal in run.Groups.Single().BasePositions)
            {
                var pos = posByKey[(posVal.TradeId, posVal.BindingId)];
                var inst = group.Instruments[pos.InstrumentId];
                var unitBreakdown = inst.EvaluateConnectedBreakdown(market.Valuation, market.Bindings, market.Authority, ct);
                var scale = pos.QuantityScale;
                if (unitBreakdown.NetDartPnl.Scale(scale) != posVal.Value)
                    throw Invalid("ISO virtual breakdown reconciliation failed against RiskEngine portfolio valuation.");

                var scaledHours = unitBreakdown.Hours.Select(h => new IsoVirtualHourLine(
                    h.HourStartUtc, h.HourEndUtc, h.OperatingDate, h.HourBeginning, h.Occurrence,
                    h.ClearedMw * scale, h.ClearedDaPrice, h.RtPrice, h.RtPriceSource,
                    h.DaCash.Scale(scale), h.RtCash.Scale(scale), h.DartPnl.Scale(scale), h.IsSettled)).ToImmutableArray();

                values.Add((posVal.TradeId, posVal.BindingId), new IsoVirtualValuationSummary(
                    unitBreakdown.DaClearedCash.Scale(scale),
                    unitBreakdown.RtFloatingValue.Scale(scale),
                    unitBreakdown.RealizedDartPnl.Scale(scale),
                    unitBreakdown.UnrealizedDartPnl.Scale(scale),
                    posVal.Value,
                    unitBreakdown.SettledHours,
                    unitBreakdown.UnsettledHours,
                    unitBreakdown.TotalHours,
                    unitBreakdown.TotalClearedMwh * scale,
                    scaledHours,
                    inst,
                    unitBreakdown));
            }
        }

        return values.ToImmutable();
    }

    private static async Task<IsoVirtualInstrument> HydrateInstrument(
        NpgsqlConnection connection,
        PreviewDatabase database,
        IsoTopologyStore topologyStore,
        IsoVirtualPosition position,
        MarketSnapshot snapshot,
        Dictionary<(Guid, Guid, string, DateOnly), (IsoMarketContract Contract, PowerClock Clock)> marketCache,
        Dictionary<(Guid, Guid, string, DateOnly), ImmutableArray<RtEvidenceRow>> evidenceCache,
        CancellationToken ct)
    {
        var inst = position.Instrument;
        var refCat = inst.Id("iso_reference_catalog_id");
        var refRev = inst.Id("iso_reference_revision_id");
        var isoCode = inst.Text("iso_market_code");
        var opDate = DateOnly.ParseExact(inst.Text("operating_date"), "yyyy-MM-dd", CultureInfo.InvariantCulture);

        var mKey = (refCat, refRev, isoCode, opDate);
        if (!marketCache.TryGetValue(mKey, out var marketTuple))
        {
            var (loadedContract, loadedClock, _) = await topologyStore.LoadContractAndCalendar(
                connection, refCat, refRev, isoCode, opDate, opDate.AddDays(1), ct);
            marketTuple = (loadedContract, loadedClock);
            marketCache[mKey] = marketTuple;
        }
        var (contract, clock) = marketTuple;
        var defRev = new DefinitionRevision(database.Manifest.CatalogId, position.Definition);
        var kind = IsoVirtualPolicies.ParseKind(inst.Text("virtual_kind"));
        var settlePol = IsoVirtualPolicies.ParseSettlementPolicy(inst.Text("settlement_policy"));
        var rtPol = IsoVirtualPolicies.ParseRtSourcePolicy(inst.Text("rt_source_policy"));
        var valPol = IsoVirtualPolicies.ParseValuationPolicy(inst.Text("valuation_policy"));
        var payAt = ParseUtc(inst.Text("payment_at"));
        var srcNodeId = inst.Id("source_node_id");
        Guid? sinkNodeId = inst.OptionalText("sink_node_id") is { } sk && Guid.TryParse(sk, out var skId) ? skId : null;
        var energyUnit = new PriceUnit(contract.Currency, contract.EnergyQuantity, ExactDecimal.Parse("1"));

        var slotsBuilder = ImmutableArray.CreateBuilder<IsoVirtualHourlySlot>();
        foreach (var sl in position.Slots.EnumerateArray())
        {
            var st = ParseUtc(sl.Text("hour_start_utc"));
            var en = ParseUtc(sl.Text("hour_end_utc"));
            var hb = sl.GetProperty("hour_beginning").GetInt32();
            var occ = sl.GetProperty("dst_occurrence").GetInt32();
            var mw = ExactDecimal.Parse(sl.Text("cleared_mw"));
            var da = new UnitPrice(ExactDecimal.Parse(sl.Text("cleared_da_price")), energyUnit);
            UnitPrice? daSrc = sl.OptionalText("cleared_da_source_price") is { } sTxt
                ? new UnitPrice(ExactDecimal.Parse(sTxt), energyUnit) : null;
            UnitPrice? daSink = sl.OptionalText("cleared_da_sink_price") is { } kTxt
                ? new UnitPrice(ExactDecimal.Parse(kTxt), energyUnit) : null;
            slotsBuilder.Add(new IsoVirtualHourlySlot(st, en, opDate, hb, occ, mw, da, daSrc, daSink));
        }
        var slots = slotsBuilder.ToImmutable();

        var curves = ParseCurves(inst.GetProperty("terms"), defRev);

        // Resolve RT actuals from cached or targeted D375-filtered evidence
        var minStart = slots[0].HourStartUtc;
        var maxEnd = slots[^1].HourEndUtc;
        var relevantNodes = sinkNodeId is { } snk ? new[] { srcNodeId, snk } : new[] { srcNodeId };
        if (!evidenceCache.TryGetValue(mKey, out var evidenceRows) || evidenceRows.IsDefault)
        {
            evidenceRows = await LoadRtEvidence(
                connection, database.Manifest.CatalogId,
                refCat, refRev, isoCode, relevantNodes, minStart, maxEnd, ct);
        }

        var actuals = BuildActualHours(contract, clock, energyUnit, kind, settlePol, rtPol, srcNodeId, sinkNodeId, slots, evidenceRows, snapshot.ValuationAt);

        Guid? daSideId = null;
        Guid? rtSideId = null;
        if (position.Members.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in position.Members.EnumerateArray())
            {
                var slot = m.GetProperty("slot").GetInt32();
                var sid = m.Id("side_id");
                if (slot == 0) daSideId = sid;
                else if (slot == 1) rtSideId = sid;
            }
        }

        return IsoVirtualPolicies.IsPathKind(kind)
            ? IsoVirtualInstrument.CreatePath(
                position.InstrumentId, contract, clock, opDate, kind,
                srcNodeId, sinkNodeId!.Value, settlePol, rtPol, valPol, payAt, slots, curves, actuals, daSideId, rtSideId)
            : IsoVirtualInstrument.CreateEnergy(
                position.InstrumentId, contract, clock, opDate, kind,
                srcNodeId, settlePol, rtPol, valPol, payAt, slots, curves, actuals, daSideId, rtSideId);
    }

    private static IsoVirtualCurveSet ParseCurves(JsonElement terms, DefinitionRevision defRev)
    {
        if (!terms.TryGetProperty("curves", out var c) || c.ValueKind != JsonValueKind.Object)
            return IsoVirtualCurveSet.None;

        CurveRequest? ReadCurve(string name)
        {
            if (!c.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Object) return null;
            var code = el.OptionalText("curveCode");
            var cid = el.OptionalText("contractId");
            if (string.IsNullOrWhiteSpace(code) || !Guid.TryParse(cid, out var contractId) || contractId == Guid.Empty)
                return null;
            return new CurveRequest(new CurveKey(defRev, code), new ContractKey(defRev, contractId));
        }

        return new IsoVirtualCurveSet(
            ReadCurve("rtNodeCurve"),
            ReadCurve("rtSinkCurve"),
            ReadCurve("rtSourceCurve"),
            ReadCurve("rtSinkLossCurve"),
            ReadCurve("rtSourceLossCurve"),
            ReadCurve("dartSpreadCurve"));
    }

    private static ImmutableArray<IsoVirtualActualHour> BuildActualHours(
        IsoMarketContract contract,
        PowerClock clock,
        PriceUnit energyUnit,
        IsoVirtualKind kind,
        IsoVirtualSettlementPolicy settlePol,
        IsoVirtualRtSourcePolicy rtPol,
        Guid srcNodeId,
        Guid? sinkNodeId,
        ImmutableArray<IsoVirtualHourlySlot> slots,
        ImmutableArray<RtEvidenceRow> evidenceRows,
        DateTimeOffset valuationAt)
    {
        var byNode = evidenceRows
            .GroupBy(r => r.NodeId)
            .ToDictionary(g => g.Key, g => g.ToArray());

        var builder = ImmutableArray.CreateBuilder<IsoVirtualActualHour>();
        foreach (var slot in slots)
        {
            if (slot.HourEndUtc > valuationAt) continue;

            if (!IsoVirtualPolicies.IsPathKind(kind))
            {
                var measure = contract.LmpStructure == IsoLmpStructure.SingleSpp
                    ? IsoPriceMeasure.SettlementPointPrice
                    : IsoPriceMeasure.TotalLmp;
                var rtPrice = ResolveNodeHourMeasure(contract, clock, energyUnit, rtPol, srcNodeId, slot.HourStartUtc, slot.HourEndUtc, measure, byNode);
                if (rtPrice is null) continue;
                builder.Add(IsoVirtualActualHour.ForEnergy(slot.HourStartUtc, slot.HourEndUtc, rtPrice));
            }
            else
            {
                var mainMeasure = settlePol == IsoVirtualSettlementPolicy.ErcotDamPtpSpp
                    ? IsoPriceMeasure.SettlementPointPrice
                    : IsoPriceMeasure.CongestionComponent;
                var srcMain = ResolveNodeHourMeasure(contract, clock, energyUnit, rtPol, srcNodeId, slot.HourStartUtc, slot.HourEndUtc, mainMeasure, byNode);
                var sinkMain = ResolveNodeHourMeasure(contract, clock, energyUnit, rtPol, sinkNodeId!.Value, slot.HourStartUtc, slot.HourEndUtc, mainMeasure, byNode);
                if (srcMain is null || sinkMain is null) continue;

                if (settlePol == IsoVirtualSettlementPolicy.PjmUtcCongestionPlusLoss)
                {
                    var srcLoss = ResolveNodeHourMeasure(contract, clock, energyUnit, rtPol, srcNodeId, slot.HourStartUtc, slot.HourEndUtc, IsoPriceMeasure.MarginalLossComponent, byNode);
                    var sinkLoss = ResolveNodeHourMeasure(contract, clock, energyUnit, rtPol, sinkNodeId.Value, slot.HourStartUtc, slot.HourEndUtc, IsoPriceMeasure.MarginalLossComponent, byNode);
                    if (srcLoss is null || sinkLoss is null) continue;
                    builder.Add(IsoVirtualActualHour.ForPath(slot.HourStartUtc, slot.HourEndUtc, srcMain, sinkMain, srcLoss, sinkLoss));
                }
                else
                {
                    builder.Add(IsoVirtualActualHour.ForPath(slot.HourStartUtc, slot.HourEndUtc, srcMain, sinkMain));
                }
            }
        }
        return builder.ToImmutable();
    }

    private static ExactUnitPrice? ResolveNodeHourMeasure(
        IsoMarketContract contract,
        PowerClock clock,
        PriceUnit unit,
        IsoVirtualRtSourcePolicy rtPol,
        Guid nodeId,
        DateTimeOffset hourStart,
        DateTimeOffset hourEnd,
        IsoPriceMeasure measure,
        Dictionary<Guid, RtEvidenceRow[]> byNode)
    {
        if (!byNode.TryGetValue(nodeId, out var nodeRows) || nodeRows.Length == 0)
            return null;

        var inHour = nodeRows.Where(r => r.StartsAtUtc >= hourStart && r.EndsAtUtc <= hourEnd).ToArray();
        if (inHour.Length == 0) return null;

        if (rtPol == IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp)
        {
            var hourlyRows = inHour.Where(r => r.SeriesRole == "rt_virtual_hourly_lmp" && r.IntervalMinutes == 60).ToArray();
            var subRows = inHour.Where(r => r.SeriesRole == "rt_physical_interval_lmp" && r.IntervalMinutes == contract.RtPhysicalSettlementMinutes).ToArray();

            ExactUnitPrice? fromHourly = hourlyRows.Length > 0
                ? ExtractValidatedHourlyMeasure(contract, unit, hourStart, hourEnd, measure, hourlyRows)
                : null;
            ExactUnitPrice? fromSub = subRows.Length > 0
                ? AggregateSubhourlyMeasure(contract, clock, unit, measure, subRows, expectedMinutesOverride: null)
                : null;

            if (fromHourly is not null && fromSub is not null)
            {
                if (fromHourly != fromSub)
                    throw new MarketDataException("iso_virtual_rt_source_conflict",
                        $"Hourly integrated RT LMP disagrees with 12x5m aggregated RT LMP for node {nodeId} at {hourStart:O}.");
                return fromHourly;
            }
            return fromHourly ?? fromSub;
        }

        if (rtPol == IsoVirtualRtSourcePolicy.HourlyMean15mSpp)
        {
            var sppRows = inHour.Where(r => r.SeriesRole == "rt_physical_interval_lmp" && r.IntervalMinutes == 15).ToArray();
            return sppRows.Length > 0
                ? AggregateSubhourlyMeasure(contract, clock, unit, measure, sppRows, expectedMinutesOverride: null)
                : null;
        }

        var fmmRows = inHour.Where(r => r.SeriesRole == "rt_fmm_lmp" && r.IntervalMinutes == 15).ToArray();
        return fmmRows.Length > 0
            ? AggregateSubhourlyMeasure(contract, clock, unit, measure, fmmRows, expectedMinutesOverride: 15)
            : null;
    }

    private static ExactUnitPrice ExtractValidatedHourlyMeasure(
        IsoMarketContract contract,
        PriceUnit unit,
        DateTimeOffset start,
        DateTimeOffset end,
        IsoPriceMeasure measure,
        RtEvidenceRow[] rows)
    {
        var comp = BuildIntervalComponents(contract, unit, start, end, rows);
        IsoLmpValidator.ValidateInterval(contract, comp, expectedIntervalMinutes: 60);
        var price = measure switch
        {
            IsoPriceMeasure.TotalLmp => comp.TotalLmp,
            IsoPriceMeasure.EnergyComponent => comp.EnergyComponent,
            IsoPriceMeasure.CongestionComponent => comp.CongestionComponent,
            IsoPriceMeasure.MarginalLossComponent => comp.MarginalLossComponent,
            IsoPriceMeasure.SettlementPointPrice => comp.SettlementPointPrice,
            _ => null,
        } ?? throw new MarketDataException("iso_lmp_structure_mismatch", $"Missing required measure '{IsoLmpValidator.Wire(measure)}'.");
        return ExactUnitPrice.FromPrice(price);
    }

    private static ExactUnitPrice AggregateSubhourlyMeasure(
        IsoMarketContract contract,
        PowerClock clock,
        PriceUnit unit,
        IsoPriceMeasure measure,
        RtEvidenceRow[] rows,
        int? expectedMinutesOverride)
    {
        var wireMeasure = IsoLmpValidator.Wire(measure);
        var expectedMinutes = expectedMinutesOverride ?? contract.RtPhysicalSettlementMinutes;
        var intervalList = new List<IsoIntervalComponentPrice>();
        foreach (var grp in rows.GroupBy(r => (r.StartsAtUtc, r.EndsAtUtc)).OrderBy(g => g.Key.StartsAtUtc))
        {
            var comp = BuildIntervalComponents(contract, unit, grp.Key.StartsAtUtc, grp.Key.EndsAtUtc, [..grp]);
            IsoLmpValidator.ValidateInterval(contract, comp, expectedIntervalMinutes: expectedMinutes);
            var hit = grp.FirstOrDefault(r => r.PriceMeasure == wireMeasure)
                ?? throw new MarketDataException("iso_lmp_structure_mismatch", $"Missing required measure '{wireMeasure}' at {grp.Key.StartsAtUtc:O}.");
            intervalList.Add(new IsoIntervalComponentPrice(
                grp.Key.StartsAtUtc, grp.Key.EndsAtUtc, measure,
                new UnitPrice(ExactDecimal.Parse(hit.Price), unit), hit.ProviderRevision));
        }

        var aggregated = IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(contract, intervalList, clock, expectedMinutesOverride);
        if (aggregated.Length != 1)
            throw new MarketDataException("iso_lmp_incomplete_hour", "Subhourly RT intervals did not resolve to one exact operating hour.");
        return aggregated[0].MeanPrice;
    }

    private static IsoLmpIntervalComponents BuildIntervalComponents(
        IsoMarketContract contract,
        PriceUnit unit,
        DateTimeOffset start,
        DateTimeOffset end,
        RtEvidenceRow[] rows)
    {
        UnitPrice? Find(string measureName)
        {
            var hit = rows.FirstOrDefault(r => r.PriceMeasure == measureName);
            return hit is null ? null : new UnitPrice(ExactDecimal.Parse(hit.Price), unit);
        }

        int? rev = rows.Length > 0 ? rows[0].ProviderRevision : null;
        return contract.LmpStructure == IsoLmpStructure.SingleSpp
            ? new IsoLmpIntervalComponents(start, end, null, null, null, null, Find("settlement_point_price"), rev)
            : new IsoLmpIntervalComponents(start, end, Find("total_lmp"), Find("energy_component"), Find("congestion_component"), Find("loss_component"), null, rev);
    }

    private static async Task<ImmutableArray<RtEvidenceRow>> LoadRtEvidence(
        NpgsqlConnection connection,
        Guid catalogId,
        Guid refCatalog,
        Guid refRevision,
        string isoCode,
        Guid[] nodeIds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct)
    {
        var builder = ImmutableArray.CreateBuilder<RtEvidenceRow>();
        foreach (var chunk in nodeIds.Chunk(64))
        {
            string raw;
            try
            {
                await using var cmd = new NpgsqlCommand(
                    "SELECT security.read_iso_virtual_evidence($1,$2,$3,$4,$5::uuid[],$6,$7)::text", connection);
                cmd.Parameters.AddWithValue(catalogId);
                cmd.Parameters.AddWithValue(refCatalog);
                cmd.Parameters.AddWithValue(refRevision);
                cmd.Parameters.AddWithValue(isoCode);
                cmd.Parameters.AddWithValue(chunk);
                cmd.Parameters.AddWithValue(fromUtc);
                cmd.Parameters.AddWithValue(toUtc);
                raw = (string)(await cmd.ExecuteScalarAsync(ct) ?? "{}");
            }
            catch (PostgresException p) when (p.MessageText == "iso_virtual_rt_source_ambiguous")
            {
                throw new MarketDataException("iso_virtual_rt_source_ambiguous", IsoVirtualStore.Refusal("iso_virtual_rt_source_ambiguous"));
            }

            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("observations", out var obs) && obs.ValueKind == JsonValueKind.Array)
            {
                foreach (var o in obs.EnumerateArray())
                {
                    builder.Add(new RtEvidenceRow(
                        o.Id("nodeId"),
                        o.Text("seriesRole"),
                        o.GetProperty("intervalMinutes").GetInt32(),
                        ParseUtc(o.Text("startsAtUtc")),
                        ParseUtc(o.Text("endsAtUtc")),
                        o.Text("priceMeasure"),
                        o.Text("price"),
                        o.GetProperty("providerRevision").GetInt32()));
                }
            }
        }
        return builder.ToImmutable();
    }

    private sealed record RtEvidenceRow(
        Guid NodeId,
        string SeriesRole,
        int IntervalMinutes,
        DateTimeOffset StartsAtUtc,
        DateTimeOffset EndsAtUtc,
        string PriceMeasure,
        string Price,
        int ProviderRevision);

    private static DateTimeOffset ParseUtc(string text) =>
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static MarketDataException Invalid(string message) => new("iso_virtual_valuation", message);
}
