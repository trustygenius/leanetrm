using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Iso.Ftr;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.Api;

internal sealed record IsoFtrPortfolioInput(
    PreviewData Data,
    InputFrame Frame,
    MarketSnapshot Snapshot,
    ValuationPortfolio Portfolio,
    ImmutableArray<PortfolioPositionEvidence> Evidence,
    ImmutableDictionary<Guid, IsoTransmissionRightInstrument> Instruments);

internal sealed record IsoFtrPositionValuationSummary(
    ExactMoney TargetAllocationPv,
    ExactMoney AcquisitionCostPv,
    ExactMoney NetPresentValue,
    int SettledHours,
    int UnsettledHours,
    int TotalHours);

internal static class IsoFtrPortfolio
{
    private static readonly SideCalendarPolicy NeutralCalendars = new(
        CalendarBinding.NotApplicable(),
        CalendarBinding.NotApplicable(),
        CalendarBinding.NotApplicable(),
        SideCalendarPolicy.Implementation);

    internal static async Task<ImmutableArray<IsoFtrPortfolioInput>> Prepare(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<IsoFtrPosition> positions,
        ImmutableArray<(PreviewData Data, InputFrame Frame)> supplied,
        bool requirePinnedSources,
        CancellationToken ct)
    {
        if (positions.IsDefault || supplied.IsDefault || frame.ContextId is not { } contextId)
            throw Invalid("Select exact ISO FTR holdings and admitted sources under a certified context.");
        if (positions.IsEmpty) return [];

        var context = PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection, contextId, ct)).Context);
        var knownAt = SchedulePreview.ParseAt(context.KnownAt);
        var topologyStore = new IsoTopologyStore(database);
        var result = ImmutableArray.CreateBuilder<IsoFtrPortfolioInput>();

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
            var instruments = new Dictionary<Guid, IsoTransmissionRightInstrument>();
            var nodeSideCache = new Dictionary<Guid, IsoNodeCongestionSide>();
            var marketCache = new Dictionary<(Guid RefCat, Guid RefRev, string Iso, DateOnly From, DateOnly To), (IsoMarketContract Contract, PowerClock Clock, DateOnly[] Holidays)>();
            var trades = ImmutableArray.CreateBuilder<Trade>();
            var evidence = ImmutableArray.CreateBuilder<PortfolioPositionEvidence>();
            var bindingStates = new Dictionary<MeasureBinding, IBindingValuationState>();

            foreach (var position in group)
            {
                if (!instruments.TryGetValue(position.InstrumentId, out var instrument))
                {
                    instrument = await HydrateInstrument(
                        connection, database, topologyStore, position, snapshot,
                        marketCache, nodeSideCache, ct);
                    foreach (var side in instrument.Sides.Select(m => m.Side))
                    {
                        var sideKey = (DefinitionIdentity.For(side), side.PricingBindingIdentity, side.RetainedSchedule?.Manifest);
                        if (sideIdentities.TryGetValue(side.Id, out var priorSide) && priorSide != sideKey)
                            throw new MarketDataException("side_identity",
                                "An exact ISO FTR Side identity cannot reinterpret its immutable economics.");
                        sideIdentities[side.Id] = sideKey;
                    }
                    instrument = identities.Retain(instrument);
                    instruments.Add(position.InstrumentId, instrument);
                }

                var quantity = new Quantity(position.MwQuantity, position.PowerQuantity);
                var book = position.Book.Id("id");
                var trade = new Trade(position.Trade, book, [new TradeInstrument(position.Binding, instrument, quantity)]);
                trades.Add(trade);

                if (BuildPaidAcquisitionState(position, trade, instrument, snapshot) is { } cashState)
                    bindingStates[new MeasureBinding(position.Trade, position.Binding)] = cashState;

                evidence.Add(new(
                    position.Trade,
                    int.Parse(position.Head.Text("revision"), CultureInfo.InvariantCulture),
                    position.Binding,
                    position.InstrumentId,
                    position.InstrumentId,
                    book,
                    IsoFtrPositions.Measure,
                    group.Key,
                    int.Parse(position.Head.Text("publication_order"), CultureInfo.InvariantCulture),
                    quantity)
                {
                    TradeReference = TradingReference.Trade(position.Head),
                    InstrumentReference = TradingReference.Instrument(position.Head),
                    InstrumentType = IsoFtrPositions.Type,
                });
            }

            var setup = new ValuationSetup(
                ValuationMeasure.PresentValue,
                ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted))
            {
                BindingStates = bindingStates.ToImmutableDictionary(),
            };
            var portfolio = ValuationPortfolio.FromTrades(trades.ToImmutable(), setup);
            result.Add(new(source.Data, source.Frame, snapshot, portfolio, evidence.ToImmutable(), instruments.ToImmutableDictionary()));
        }

        return result.ToImmutable();
    }

    internal static Task<CustomCurves.PreparedMarket> PrepareMarket(
        NpgsqlConnection connection,
        PreviewDatabase database,
        IsoFtrPortfolioInput group,
        ScheduleContext context,
        CancellationToken ct)
    {
        var dependencies = group.Portfolio.Declare(group.Snapshot).SelectMany(c => c.Dependencies).Distinct().ToImmutableArray();
        return CustomCurves.PrepareMarket(
            connection, database, group.Data, group.Frame, group.Snapshot, context,
            group.Portfolio.Instruments, dependencies, CustomCurves.MarketPreparation.ValuationDependencies, ct, activePrices: []);
    }

    internal static async Task<ImmutableDictionary<(Guid TradeId, Guid BindingId), IsoFtrPositionValuationSummary>> EvaluateDetails(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<IsoFtrPosition> positions,
        CancellationToken ct)
    {
        var groups = await Prepare(connection, database, frame, positions, [], false, ct);
        var values = ImmutableDictionary.CreateBuilder<(Guid TradeId, Guid BindingId), IsoFtrPositionValuationSummary>();
        if (groups.IsEmpty) return values.ToImmutable();

        var context = PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection, frame.ContextId!.Value, ct)).Context);
        var posByKey = positions.ToDictionary(p => (p.Trade, p.Binding));

        foreach (var group in groups)
        {
            var market = await PrepareMarket(connection, database, group, context, ct);
            var prepared = RiskEngine.PrepareConnected(market.Valuation, market.Bindings, [group.Portfolio], market.Authority, ct);
            var run = RiskEngine.CalculateExact(prepared, [], RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings);

            foreach (var posVal in run.Groups.Single().BasePositions)
            {
                var pos = posByKey[(posVal.TradeId, posVal.BindingId)];
                var ftr = group.Instruments[pos.InstrumentId];
                group.Portfolio.Setup.BindingStates.TryGetValue(new MeasureBinding(posVal.TradeId, posVal.BindingId), out var state);
                var unitBreakdown = ftr.EvaluateConnectedBreakdown(market.Valuation, market.Bindings, market.Authority, state, ct);
                var mw = pos.MwQuantity;
                var expectedNet = unitBreakdown.NetPresentValue.Scale(mw);
                if (expectedNet != posVal.Value)
                    throw Invalid("ISO FTR breakdown reconciliation failed against RiskEngine portfolio valuation.");
                values.Add((posVal.TradeId, posVal.BindingId), new IsoFtrPositionValuationSummary(
                    unitBreakdown.TargetAllocationPv.Scale(mw),
                    unitBreakdown.AcquisitionCostPv.Scale(mw),
                    posVal.Value,
                    unitBreakdown.SettledHours,
                    unitBreakdown.UnsettledHours,
                    unitBreakdown.TotalHours));
            }
        }
        return values.ToImmutable();
    }

    private static CashflowBindingValuation? BuildPaidAcquisitionState(
        IsoFtrPosition position,
        Trade trade,
        IsoTransmissionRightInstrument instrument,
        MarketSnapshot snapshot)
    {
        if (position.Payments.ValueKind != JsonValueKind.Array || position.Payments.GetArrayLength() == 0)
            return null;

        var acqSlot = instrument.Sides.Length - 1;
        var acqSchedule = (SidePaymentSchedule)instrument.AcquisitionSide.GenerateSchedule();
        var determinations = new Dictionary<int, FinalSidePayment>();
        var allocations = ImmutableArray.CreateBuilder<SideCashAllocation>();

        var fallbackKnownAt = snapshot.Knowledge?.KnownAt ?? snapshot.MarketCutoff;
        var grouped = position.Payments.EnumerateArray()
            .Select(pm => (
                Id: pm.Id("id"),
                Ordinal: pm.GetProperty("installment_ordinal").GetInt32(),
                DetAt: DateTimeOffset.Parse(pm.Text("determined_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                PaidAt: DateTimeOffset.Parse(pm.Text("paid_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                KnownAt: pm.OptionalText("known_at") is { } kt
                    ? DateTimeOffset.Parse(kt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
                    : fallbackKnownAt,
                Amount: ExactMoney.Parse($"{BigInteger.Parse(pm.Text("amount_numerator"), CultureInfo.InvariantCulture)}/{BigInteger.Parse(pm.Text("amount_denominator"), CultureInfo.InvariantCulture)}", instrument.Currency)))
            .OrderBy(p => p.Ordinal)
            .ThenBy(p => p.KnownAt)
            .ThenBy(p => p.PaidAt)
            .ToArray();

        foreach (var ordGroup in grouped.GroupBy(p => p.Ordinal))
        {
            var ord = ordGroup.Key;
            if (ord < 0 || ord >= acqSchedule.Payments.Length)
                throw Invalid("Recorded FTR acquisition payment references an out-of-range installment ordinal.");
            var minDetAt = ordGroup.Min(p => p.DetAt);
            var minPaidAt = ordGroup.Min(p => p.PaidAt);
            if (minDetAt > minPaidAt) minDetAt = minPaidAt;
            var minKnownAt = ordGroup.Min(p => p.KnownAt);
            var detId = OpenEtrm.Shared.Commands.OperationIdentity.For("iso_ftr_acq_det_v1", position.Binding, ord);
            var detCutoff = snapshot.MarketCutoff <= minDetAt ? snapshot.MarketCutoff : minDetAt;
            var detSnapBase = new MarketSnapshot(
                snapshot.Id, snapshot.Definitions, minDetAt, detCutoff,
                InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, []);
            var snapAtDet = snapshot.Knowledge is { } k
                ? detSnapBase.WithKnowledge(k.ContextId, minKnownAt <= k.KnownAt ? minKnownAt : k.KnownAt)
                : detSnapBase;
            var detCtx = new SideValuationContext(snapAtDet, new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted));
            var det = FinalSidePayment.Determine(detId, trade, position.Binding, acqSlot, ord, detCtx);
            determinations[ord] = det;
            foreach (var p in ordGroup)
                allocations.Add(new SideCashAllocation(p.Id, det.Id, p.PaidAt, p.KnownAt, p.Amount));
        }

        if (determinations.Count == 0) return null;
        var sideState = new PaymentSideState(
            trade, position.Binding, acqSlot,
            [..determinations.OrderBy(kv => kv.Key).Select(kv => kv.Value)],
            allocations.ToImmutable(),
            PaymentSideState.Policy);
        return new CashflowBindingValuation(position.Trade, position.Binding, new Quantity(position.MwQuantity, position.PowerQuantity), [sideState]);
    }

    private static async Task<IsoTransmissionRightInstrument> HydrateInstrument(
        NpgsqlConnection connection,
        PreviewDatabase database,
        IsoTopologyStore topologyStore,
        IsoFtrPosition position,
        MarketSnapshot snapshot,
        Dictionary<(Guid, Guid, string, DateOnly, DateOnly), (IsoMarketContract Contract, PowerClock Clock, DateOnly[] Holidays)> marketCache,
        Dictionary<Guid, IsoNodeCongestionSide> nodeSideCache,
        CancellationToken ct)
    {
        var inst = position.Instrument;
        var refCat = inst.Id("iso_reference_catalog_id");
        var refRev = inst.Id("iso_reference_revision_id");
        var isoCode = inst.Text("iso_market_code");
        var from = DateOnly.ParseExact(inst.Text("delivery_from"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = DateOnly.ParseExact(inst.Text("delivery_to"), "yyyy-MM-dd", CultureInfo.InvariantCulture);

        var mKey = (refCat, refRev, isoCode, from, to);
        if (!marketCache.TryGetValue(mKey, out var marketTuple))
        {
            marketTuple = await topologyStore.LoadContractAndCalendar(connection, refCat, refRev, isoCode, from, to, ct);
            marketCache[mKey] = marketTuple;
        }
        var (contract, clock, holidays) = marketTuple;
        var defRev = new DefinitionRevision(database.Manifest.CatalogId, position.Definition);
        var valPolicy = IsoFtrWire.ParseValuationPolicy(inst.Text("valuation_policy"));
        var energyUnit = new PriceUnit(contract.Currency, contract.EnergyQuantity, ExactDecimal.Parse("1"));
        var mwUnit = new PriceUnit(contract.Currency, contract.PowerQuantity, ExactDecimal.Parse("1"));
        var knownAt = snapshot.Knowledge?.KnownAt ?? snapshot.MarketCutoff;

        IsoNodeCongestionSide? sinkSide = null;
        IsoNodeCongestionSide? sourceSide = null;
        IsoPathCongestionSide? pathSide = null;
        IsoFtrAcquisitionSide? acqSide = null;

        foreach (var member in position.Members.EnumerateArray())
        {
            var sideId = member.Id("side_id");
            var role = member.Text("role");
            var terms = member.GetProperty("terms");

            if (role is "sink_congestion" or "source_congestion")
            {
                if (!nodeSideCache.TryGetValue(sideId, out var nodeSide))
                {
                    var nodeId = terms.Id("nodeId");
                    var touCode = terms.Text("touClassCode");
                    var touGrid = ParseTouGrid(terms.GetProperty("touGrid"));
                    var actualRule = ParseActualRule(terms.GetProperty("actualRule"));
                    var periods = ParsePeriods(terms.GetProperty("periods"), defRev);
                    var (actuals, mtaMarks) = await LoadNodeEvidence(
                        connection, database.Manifest.CatalogId, contract, nodeId, touCode,
                        from, to, periods, clock, touGrid, holidays, energyUnit, knownAt,
                        valPolicy == IsoFtrValuationPolicy.MarkToAuctionNodal, ct);
                    var binding = actuals.IsEmpty && mtaMarks.IsEmpty ? null : new IsoFtrNodeMarketBinding(actuals, mtaMarks);
                    nodeSide = new IsoNodeCongestionSide(
                        sideId, contract, nodeId, touCode, touGrid, clock, valPolicy, actualRule, periods, NeutralCalendars, binding);
                    nodeSideCache[sideId] = nodeSide;
                }
                if (role == "sink_congestion") sinkSide = nodeSide;
                else sourceSide = nodeSide;
            }
            else if (role == "path_congestion")
            {
                var srcId = terms.Id("sourceNodeId");
                var sinkId = terms.Id("sinkNodeId");
                var touCode = terms.Text("touClassCode");
                var touGrid = ParseTouGrid(terms.GetProperty("touGrid"));
                var actualRule = ParseActualRule(terms.GetProperty("actualRule"));
                var periods = ParsePeriods(terms.GetProperty("periods"), defRev);
                var (srcActuals, _) = await LoadNodeEvidence(connection, database.Manifest.CatalogId, contract, srcId, touCode, from, to, periods, clock, touGrid, holidays, energyUnit, knownAt, false, ct);
                var (sinkActuals, _) = await LoadNodeEvidence(connection, database.Manifest.CatalogId, contract, sinkId, touCode, from, to, periods, clock, touGrid, holidays, energyUnit, knownAt, false, ct);
                var binding = srcActuals.IsEmpty && sinkActuals.IsEmpty ? null : new IsoFtrPathMarketBinding(srcActuals, sinkActuals);
                pathSide = new IsoPathCongestionSide(
                    sideId, contract, srcId, sinkId, touCode, touGrid, clock, actualRule, periods, NeutralCalendars, binding);
            }
            else if (role == "acquisition_cost")
            {
                var billPol = IsoFtrWire.ParseBillingSchedulePolicy(terms.Text("billingSchedulePolicy"));
                var unitBasis = IsoAuctionMarkNormalizer.ParsePriceUnitBasis(terms.Text("priceUnitBasis"));
                var totalPerMw = ExactDecimal.Parse(terms.Text("totalPerMwPrice"));
                var acqFrom = terms.OptionalText("deliveryFrom") is { } af
                    ? DateOnly.ParseExact(af, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : from;
                var acqTo = terms.OptionalText("deliveryTo") is { } at
                    ? DateOnly.ParseExact(at, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : to;
                var installments = terms.GetProperty("installments").EnumerateArray().Select(el =>
                    new IsoFtrAcquisitionInstallment(
                        DateOnly.ParseExact(el.Text("deliveryFrom"), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                        DateOnly.ParseExact(el.Text("deliveryTo"), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                        DateTimeOffset.Parse(el.Text("paymentAtUtc"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                        new ExactRatio(
                            BigInteger.Parse(el.Text("allocationNumerator"), CultureInfo.InvariantCulture),
                            BigInteger.Parse(el.Text("allocationDenominator"), CultureInfo.InvariantCulture)))).ToImmutableArray();
                acqSide = new IsoFtrAcquisitionSide(
                    sideId, contract, billPol, unitBasis, new UnitPrice(totalPerMw, mwUnit), installments, NeutralCalendars, acqFrom, acqTo);
            }
        }

        if (acqSide is null) throw Invalid("ISO FTR instrument is missing its acquisition cost Side.");
        return valPolicy == IsoFtrValuationPolicy.PathSpreadCurve
            ? IsoTransmissionRightInstrument.CreatePathSpread(
                position.InstrumentId,
                pathSide ?? throw Invalid("Path-spread FTR instrument is missing its path congestion Side."),
                acqSide)
            : IsoTransmissionRightInstrument.CreateNodal(
                position.InstrumentId,
                sinkSide ?? throw Invalid("Nodal FTR instrument is missing its sink congestion Side."),
                sourceSide ?? throw Invalid("Nodal FTR instrument is missing its source congestion Side."),
                acqSide);
    }

    internal static async Task<ImmutableArray<IsoFtrIntervalActualBinding>> LoadNodeDaActuals(
        NpgsqlConnection connection,
        Guid catalogId,
        IsoMarketContract contract,
        Guid nodeId,
        DateOnly from,
        DateOnly to,
        PowerClock clock,
        PriceUnit energyUnit,
        DateTimeOffset knownAt,
        CancellationToken ct)
    {
        var (actuals, _) = await LoadNodeEvidence(
            connection, catalogId, contract, nodeId, null, from, to, [], clock, null, [], energyUnit, knownAt, false, ct);
        return actuals;
    }

    private static async Task<(ImmutableArray<IsoFtrIntervalActualBinding> Actuals, ImmutableArray<IsoFtrPeriodMtaMark> MtaMarks)> LoadNodeEvidence(
        NpgsqlConnection connection,
        Guid catalogId,
        IsoMarketContract contract,
        Guid nodeId,
        string? touClassCode,
        DateOnly from,
        DateOnly to,
        ImmutableArray<IsoFtrPeriodTerm> periods,
        PowerClock clock,
        IsoFtrTouGridTerm? touGrid,
        DateOnly[] holidays,
        PriceUnit energyUnit,
        DateTimeOffset knownAt,
        bool includeMta,
        CancellationToken ct)
    {
        var fromUtc = clock.StartOfDay(from).ToUniversalTime();
        var toUtc = clock.StartOfDay(to).ToUniversalTime();
        var measure = contract.FtrSettlementMeasure == IsoFtrSettlementMeasure.SettlementPointPrice
            ? "settlement_point_price"
            : "congestion_component";

        await using var cmd = new NpgsqlCommand(
            "SELECT security.read_iso_ftr_node_evidence($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)::text", connection);
        cmd.Parameters.AddWithValue(catalogId);
        cmd.Parameters.AddWithValue(contract.Reference.CatalogId);
        cmd.Parameters.AddWithValue(contract.Reference.RevisionId);
        cmd.Parameters.AddWithValue(contract.Code);
        cmd.Parameters.AddWithValue(nodeId);
        cmd.Parameters.AddWithValue((object?)touClassCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue(measure);
        cmd.Parameters.AddWithValue(fromUtc);
        cmd.Parameters.AddWithValue(toUtc);
        cmd.Parameters.AddWithValue(includeMta);
        using var doc = JsonDocument.Parse(await ReadNodeEvidence(connection, cmd, ct));

        var actualBuilder = ImmutableArray.CreateBuilder<IsoFtrIntervalActualBinding>();
        foreach (var r in doc.RootElement.GetProperty("actuals").EnumerateArray())
        {
            var start = DateTimeOffset.Parse(r.Text("startsAtUtc"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            var end = DateTimeOffset.Parse(r.Text("endsAtUtc"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            var obsKnown = r.OptionalText("knownFrom") is { } kf
                ? DateTimeOffset.Parse(kf, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
                : knownAt;
            if (obsKnown > knownAt) continue;
            var batchId = r.Id("batchId");
            int? rev = r.TryGetProperty("providerRevision", out var revProp) && revProp.ValueKind == JsonValueKind.Number
                ? revProp.GetInt32()
                : null;
            actualBuilder.Add(new IsoFtrIntervalActualBinding(
                start, end, new UnitPrice(ExactDecimal.Parse(r.Text("price")), energyUnit), obsKnown, batchId, rev));
        }

        var mtaBuilder = ImmutableArray.CreateBuilder<IsoFtrPeriodMtaMark>();
        if (includeMta && touGrid is not null && !periods.IsDefaultOrEmpty)
        {
            var mask = touGrid.ToTimeOfUse();
            var rows = doc.RootElement.GetProperty("mtaMarks").EnumerateArray().ToArray();
            foreach (var period in periods)
            {
                var candidates = new List<(JsonElement Row, DateOnly From, DateOnly To, DateTimeOffset ClearingAt, int Round)>();
                foreach (var r in rows)
                {
                    var dFrom = DateOnly.ParseExact(r.Text("deliveryFrom"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    var dTo = DateOnly.ParseExact(r.Text("deliveryTo"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    if (dFrom != period.DeliveryFrom || dTo != period.DeliveryTo) continue;
                    var clearingAt = DateTimeOffset.Parse(r.Text("clearingKnownAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                    if (clearingAt > knownAt) continue;
                    candidates.Add((r, dFrom, dTo, clearingAt, r.GetProperty("roundNumber").GetInt32()));
                }
                if (candidates.Count == 0) continue;
                var best = candidates[0];
                if (candidates.Count > 1 && candidates[1].ClearingAt == best.ClearingAt && candidates[1].Round == best.Round)
                    throw new MarketDataException("iso_ftr_mta_ambiguous",
                        $"Multiple cleared MTA auctions tie on clearing time and round for period {period.DeliveryFrom:yyyy-MM-dd} to {period.DeliveryTo:yyyy-MM-dd}.");

                var chosen = best.Row;
                var auction = new IsoAuctionDefinition(
                    chosen.Id("auctionId"), chosen.Text("isoMarketCode"),
                    IsoAuctionMarkNormalizer.ParseAuctionKind(chosen.Text("auctionKind")),
                    chosen.Text("auctionCode"), best.Round,
                    best.From, best.To, best.ClearingAt, chosen.Text("status"));
                var clearing = new IsoAuctionClearingPrice(
                    chosen.Id("markId"), auction.Id, chosen.Text("touClassCode"), IsoRightType.Obligation,
                    nodeId, null, null,
                    ExactDecimal.Parse(chosen.Text("clearingPrice")),
                    IsoAuctionMarkNormalizer.ParsePriceUnitBasis(chosen.Text("priceUnitBasis")),
                    new ReferenceKey(contract.Reference, chosen.Text("currencyCode")),
                    chosen.Text("provenanceKind"), chosen.Text("documentSha256"));
                var mta = IsoFtrNodalMtaMark.Create(contract, clearing, auction, clock, mask, holidays, energyUnit);
                mtaBuilder.Add(new IsoFtrPeriodMtaMark(period.DeliveryFrom, period.DeliveryTo, mta));
            }
        }

        return (actualBuilder.ToImmutable(), mtaBuilder.ToImmutable());
    }

    // A node with two day-ahead sources concerns only the positions on it (D220), but the database error that
    // reports it aborts the transaction. The savepoint keeps the connection usable for the caller's other positions.
    private static async Task<string> ReadNodeEvidence(NpgsqlConnection connection, NpgsqlCommand evidence, CancellationToken ct)
    {
        await using (var save = ScheduleStore.Command(connection, "SAVEPOINT iso_ftr_node_evidence"))
            await save.ExecuteNonQueryAsync(ct);
        string json;
        try
        {
            json = (string)(await evidence.ExecuteScalarAsync(ct))!;
        }
        catch (PostgresException p) when (p is { SqlState: "P0001", MessageText: "iso_ftr_da_source_ambiguous" })
        {
            await using var restore = ScheduleStore.Command(connection,
                "ROLLBACK TO SAVEPOINT iso_ftr_node_evidence;RELEASE SAVEPOINT iso_ftr_node_evidence");
            await restore.ExecuteNonQueryAsync(CancellationToken.None);
            throw new MarketDataException(p.MessageText, IsoFtrStore.Refusal(p.MessageText));
        }
        await using var release = ScheduleStore.Command(connection, "RELEASE SAVEPOINT iso_ftr_node_evidence");
        await release.ExecuteNonQueryAsync(ct);
        return json;
    }

    internal static IsoFtrTouGridTerm ParseTouGrid(JsonElement el) => new(
        el.Text("clockFingerprint"),
        el.GetProperty("intervalMinutes").GetInt32(),
        el.Text("nonHolidaysMask"),
        el.Text("holidaysMask"),
        [..el.GetProperty("holidays").EnumerateArray().Select(d => DateOnly.ParseExact(d.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture))]);

    internal static IsoFtrActualRuleTerm ParseActualRule(JsonElement el) => new(
        el.Text("anchor"),
        el.GetProperty("offsetMinutes").GetInt32(),
        el.Text("version"));

    private static ImmutableArray<IsoFtrPeriodTerm> ParsePeriods(JsonElement arr, DefinitionRevision defRev) =>
        [..arr.EnumerateArray().Select(p =>
        {
            CurveRequest? curve = p.TryGetProperty("curveCode", out var cc) && cc.ValueKind == JsonValueKind.String &&
                                  p.TryGetProperty("contractId", out var ci) && ci.ValueKind == JsonValueKind.String
                ? new CurveRequest(new CurveKey(defRev, cc.GetString()!), new ContractKey(defRev, Guid.Parse(ci.GetString()!)))
                : null;
            return new IsoFtrPeriodTerm(
                DateOnly.ParseExact(p.Text("deliveryFrom"), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateOnly.ParseExact(p.Text("deliveryTo"), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(p.Text("paymentAtUtc"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                curve);
        })];

    private static MarketDataException Invalid(string message) => new("iso_ftr_market_context", message);
}
