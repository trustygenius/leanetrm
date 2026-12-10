using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Iso.Virtuals;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

internal static class IsoVirtualChecks
{
    private static readonly ReferenceRevision RefRev = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        Guid.Parse("22222222-2222-2222-2222-222222222222"));
    private static readonly DefinitionRevision DefRev = new(
        Guid.Parse("33333333-3333-3333-3333-333333333333"),
        Guid.Parse("44444444-4444-4444-4444-444444444444"));
    private static readonly ReferenceKey Usd = new(RefRev, "usd");
    private static readonly ReferenceKey Mwh = new(RefRev, "mwh");
    private static readonly ReferenceKey Mw = new(RefRev, "mw");
    private static readonly ReferenceKey Nerc = new(RefRev, "nerc_holidays");
    private static readonly PriceUnit UsdPerMwh = new(Usd, Mwh, ExactDecimal.Parse("1"));
    private static readonly ExactDecimal One = ExactDecimal.Parse("1");

    private static readonly PowerClock PjmClock = PowerClock.Capture(TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));
    private static readonly PowerClock ErcotClock = PowerClock.Capture(TimeZoneInfo.FindSystemTimeZoneById("America/Chicago"));
    private static readonly PowerClock MisoClock = PowerClock.Capture(TimeZoneInfo.CreateCustomTimeZone("miso_est", TimeSpan.FromHours(-5), "MISO EST", "MISO EST"));
    private static readonly PowerClock CaisoClock = PowerClock.Capture(TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles"));

    private static IsoMarketContract PjmMarket() => new(
        RefRev, "pjm", "PJM Interconnection",
        new(RefRev, "pjm_ept"), Usd, Mwh, Mw, Nerc,
        60, 5, null, IsoVirtualRtBasis.HourlyIntegratedRtLmp,
        IsoLmpStructure.EnergyCongestionLoss, 1,
        IsoFtrSettlementMeasure.CongestionComponent, true,
        IsoFtrBillingStyle.ProRataDaily, IsoCapacityMarketKind.Rpm,
        ExactDecimal.Parse("0.01"));

    private static IsoMarketContract ErcotMarket() => new(
        RefRev, "ercot", "ERCOT",
        new(RefRev, "ercot_cpt"), Usd, Mwh, Mw, Nerc,
        60, 15, null, IsoVirtualRtBasis.HourlyMean15mSpp,
        IsoLmpStructure.SingleSpp, 1,
        IsoFtrSettlementMeasure.SettlementPointPrice, true,
        IsoFtrBillingStyle.UpfrontInvoice, IsoCapacityMarketKind.NotApplicable,
        ExactDecimal.Parse("0.01"));

    private static IsoMarketContract MisoMarket() => new(
        RefRev, "miso", "MISO",
        new(RefRev, "miso_est"), Usd, Mwh, Mw, Nerc,
        60, 5, null, IsoVirtualRtBasis.HourlyIntegratedRtLmp,
        IsoLmpStructure.EnergyCongestionLoss, 1,
        IsoFtrSettlementMeasure.CongestionComponent, true,
        IsoFtrBillingStyle.ProRataMonthly, IsoCapacityMarketKind.Pra,
        ExactDecimal.Parse("0.01"));

    private static IsoMarketContract CaisoMarket() => new(
        RefRev, "caiso", "CAISO",
        new(RefRev, "caiso_ppt"), Usd, Mwh, Mw, Nerc,
        60, 5, 15, IsoVirtualRtBasis.HourlyMean15mFmmLmp,
        IsoLmpStructure.EnergyCongestionLoss, 1,
        IsoFtrSettlementMeasure.CongestionComponent, true,
        IsoFtrBillingStyle.BpmInvoice, IsoCapacityMarketKind.ResourceAdequacy,
        ExactDecimal.Parse("0.01"));

    private static ExactDecimal D(string s) => ExactDecimal.Parse(s);
    private static UnitPrice P(string s) => new(D(s), UsdPerMwh);

    private static void AssertEqual<T>(T actual, T expected, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
            throw new Exception($"{label}: expected {expected}, got {actual}.");
    }

    private static void ExpectError(string code, Action action)
    {
        try { action(); }
        catch (MarketDataException ex) when (ex.Code == code) { return; }
        catch (MarketDataException ex) { throw new Exception($"Expected error '{code}', got '{ex.Code}': {ex.Message}"); }
        throw new Exception($"Expected MarketDataException '{code}', but succeeded.");
    }

    private static MarketSnapshot EmptySnapshot(DateTimeOffset valuationAt) =>
        new MarketSnapshot(Guid.NewGuid(), DefRev, valuationAt, valuationAt,
            InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [])
            .WithKnowledge(Guid.NewGuid(), valuationAt);

    private static (CurveBuild Build, CurveModel Model, MarketSnapshot Snapshot) BuildCurveMarket(
        DateTimeOffset valuationAt,
        DateOnly from,
        DateOnly to,
        params (string CurveCode, Guid ContractId, string Price)[] quotes)
    {
        var powerCommodity = new ReferenceKey(RefRev, "power");
        var energyBasis = new ReferenceKey(RefRev, "energy_basis");
        var powerBasis = new ReferenceKey(RefRev, "power_basis");
        var mwhUnit = new ReferenceKey(RefRev, "mwh_unit");
        var mwUnit = new ReferenceKey(RefRev, "mw_unit");
        var energyDim = new ReferenceKey(RefRev, "energy");
        var powerDim = new ReferenceKey(RefRev, "power");
        var hubLoc = new ReferenceKey(RefRev, "iso_hub");
        var uniformProfile = new ReferenceKey(RefRev, "uniform");
        var sourceKey = new ReferenceKey(RefRev, "iso_mark");
        var isoIndex = new ReferenceKey(RefRev, "iso_index");

        QuantitySpecification[] quantities =
        [
            new(Mwh, powerCommodity, energyBasis, mwhUnit, energyDim),
            new(Mw, powerCommodity, powerBasis, mwUnit, powerDim),
        ];
        var quoteSpec = new QuoteSpecification(new ReferenceKey(RefRev, "iso_mwh"), QuoteKind.Outright, Usd, Mwh,
            One, D("0.0001"), D("0.0001"), D("-10000"), D("10000"));

        var contracts = ImmutableArray.CreateBuilder<MarketContract>(quotes.Length);
        var curves = ImmutableArray.CreateBuilder<Curve>(quotes.Length);
        var series = ImmutableArray.CreateBuilder<MarketSeries>(quotes.Length);
        var observations = ImmutableArray.CreateBuilder<SelectedObservation>(quotes.Length);
        var requests = ImmutableArray.CreateBuilder<CurveRequest>(quotes.Length);

        for (var i = 0; i < quotes.Length; i++)
        {
            var (curveCode, contractId, priceText) = quotes[i];
            var req = new CurveRequest(new CurveKey(DefRev, curveCode), new ContractKey(DefRev, contractId));
            requests.Add(req);
            var seriesKey = new SeriesKey(DefRev, Guid.Parse($"86000000-0000-0000-0000-{i + 1:D12}"));
            contracts.Add(new MarketContract(req.Contract, ContractKind.Forward, from, to,
                new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)), null));
            curves.Add(new Curve(req.Curve, quoteSpec.Key, hubLoc, uniformProfile,
                new SettlementTarget(SettlementKind.Index, isoIndex, null), CurveRule.Direct,
                [req.Contract], [], ObservationRole.TraderMark, sourceKey, null));
            series.Add(new MarketSeries(seriesKey, req.Contract, quoteSpec.Key, null));
            var obsKey = new ObservationKey(DefRev.CatalogId, Guid.NewGuid());
            observations.Add(new SelectedObservation(
                new InputKey(seriesKey, InputUse.Variable),
                new MarketObservation(obsKey, seriesKey, sourceKey, ObservationRole.TraderMark, PublicationState.Final, valuationAt, D(priceText))));
        }

        var model = new CurveModel(DefRev, RefRev, quantities, [quoteSpec], contracts.ToImmutable(),
            curves.ToImmutable(), [], [], series.ToImmutable());
        var snapshot = new MarketSnapshot(Guid.NewGuid(), DefRev, valuationAt, valuationAt,
            InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, observations.ToImmutable())
            .WithKnowledge(Guid.NewGuid(), valuationAt);
        var build = model.Build(snapshot, requests.ToImmutable());
        return (build, model, snapshot);
    }

    public static void InspectSchedules(Action<SidedInstrument, SideValuationContext> inspect)
    {
        var pjm = PjmMarket();
        var opDate = new DateOnly(2026, 7, 15);
        var hours = pjm.CompileDayAheadIntervals(opDate, opDate.AddDays(1), PjmClock, TimeOfUse.All(60), []);
        var nodeA = Guid.Parse("aaaaaaaa-0001-0001-0001-000000000001");
        var nodeB = Guid.Parse("aaaaaaaa-0002-0002-0002-000000000002");
        var rtNodeContract = Guid.Parse("bbbbbbbb-0001-0001-0001-000000000001");
        var rtSinkContract = Guid.Parse("bbbbbbbb-0002-0002-0002-000000000002");
        var rtSrcContract = Guid.Parse("bbbbbbbb-0003-0003-0003-000000000003");
        var payAt = new DateTimeOffset(2026, 7, 22, 0, 0, 0, TimeSpan.Zero);

        var incSlots = hours.Take(4).Select(h => new IsoVirtualHourlySlot(
            h.Start, h.End, h.OperatingDate, h.HourBeginning, h.Occurrence, D("10"), P("45.00"))).ToImmutableArray();
        var incCurves = IsoVirtualCurveSet.ForNode(new CurveRequest(new CurveKey(DefRev, "pjm_rt_node_a"), new ContractKey(DefRev, rtNodeContract)));
        var inc = IsoVirtualInstrument.CreateEnergy(
            Guid.NewGuid(), pjm, PjmClock, opDate, IsoVirtualKind.VirtualSupply,
            nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payAt, incSlots, incCurves,
            ImmutableArray<IsoVirtualActualHour>.Empty);

        var utcSlots = hours.Take(4).Select(h => new IsoVirtualHourlySlot(
            h.Start, h.End, h.OperatingDate, h.HourBeginning, h.Occurrence, D("15"), P("3.00"), P("1.00"), P("4.00"))).ToImmutableArray();
        var utcCurves = IsoVirtualCurveSet.ForPath(
            new CurveRequest(new CurveKey(DefRev, "pjm_rt_sink_mcc"), new ContractKey(DefRev, rtSinkContract)),
            new CurveRequest(new CurveKey(DefRev, "pjm_rt_src_mcc"), new ContractKey(DefRev, rtSrcContract)));
        var utc = IsoVirtualInstrument.CreatePath(
            Guid.NewGuid(), pjm, PjmClock, opDate, IsoVirtualKind.UpToCongestion,
            nodeA, nodeB, IsoVirtualSettlementPolicy.PjmUtcCongestionOnly, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payAt, utcSlots, utcCurves,
            ImmutableArray<IsoVirtualActualHour>.Empty);

        var (build, _, _) = BuildCurveMarket(hours[0].Start.AddHours(-2), opDate, opDate.AddDays(1),
            ("pjm_rt_node_a", rtNodeContract, "40.00"),
            ("pjm_rt_sink_mcc", rtSinkContract, "6.50"),
            ("pjm_rt_src_mcc", rtSrcContract, "1.50"));
        var ctx = new SideValuationContext(build, new ExplicitDiscounting(One, DiscountFactorSource.Undiscounted));
        inspect(inc, ctx);
        inspect(utc, ctx);
    }

    public static int Run()
    {
        var pjm = PjmMarket();
        var ercot = ErcotMarket();
        var miso = MisoMarket();
        var caiso = CaisoMarket();
        var nodeA = Guid.Parse("aaaaaaaa-1001-1001-1001-000000000001");
        var nodeB = Guid.Parse("aaaaaaaa-1002-1002-1002-000000000002");
        var undiscounted = new ExplicitDiscounting(One, DiscountFactorSource.Undiscounted);

        // 1. PJM INC (VirtualSupply) on 23-hour spring-forward DST day (2026-03-08) AND 25-hour fall-back DST day (2026-11-01):
        //    Prove exact equivalence between equal-weighted 12x5-min RT LMP aggregation and hourly-integrated RT LMP!
        var springDay = new DateOnly(2026, 3, 8);
        var springHours = pjm.CompileDayAheadIntervals(springDay, springDay.AddDays(1), PjmClock, TimeOfUse.All(60), []);
        AssertEqual(springHours.Length, 23, "PJM spring-forward DST hours");

        var fallDay = new DateOnly(2026, 11, 1);
        var fallHours = pjm.CompileDayAheadIntervals(fallDay, fallDay.AddDays(1), PjmClock, TimeOfUse.All(60), []);
        AssertEqual(fallHours.Length, 25, "PJM fall-back DST hours");
        AssertEqual(fallHours.Count(h => h.HourBeginning == 1 && h.Occurrence == 1), 1, "Fall-back DST HB 01 occ 1");
        AssertEqual(fallHours.Count(h => h.HourBeginning == 1 && h.Occurrence == 2), 1, "Fall-back DST HB 01 occ 2");

        var sub5m = new List<IsoIntervalComponentPrice>();
        var directHourly = ImmutableArray.CreateBuilder<IsoVirtualActualHour>(25);
        var fallSlots = ImmutableArray.CreateBuilder<IsoVirtualHourlySlot>(25);
        var expectedFallIncPnl = 0m;
        for (var i = 0; i < fallHours.Length; i++)
        {
            var h = fallHours[i];
            var mw = h.HourBeginning == 1 && h.Occurrence == 2 ? 20m : 10m;
            var da = 50m + i;
            var rtMean = (42m + i) + (h.Occurrence == 2 ? 6m : 0m);
            for (var k = 0; k < 12; k++)
            {
                var offset = k < 6 ? -3m : 3m;
                var s = h.Start.AddMinutes(k * 5);
                sub5m.Add(new IsoIntervalComponentPrice(s, s.AddMinutes(5), IsoPriceMeasure.TotalLmp, P((rtMean + offset).ToString(CultureInfo.InvariantCulture)), 1));
            }
            fallSlots.Add(new IsoVirtualHourlySlot(h.Start, h.End, h.OperatingDate, h.HourBeginning, h.Occurrence,
                D(mw.ToString(CultureInfo.InvariantCulture)), P(da.ToString(CultureInfo.InvariantCulture))));
            directHourly.Add(IsoVirtualActualHour.ForEnergy(h.Start, h.End, ExactUnitPrice.FromPrice(P(rtMean.ToString(CultureInfo.InvariantCulture)))));
            expectedFallIncPnl += mw * (da - rtMean);
        }

        var aggregated5m = IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(pjm, sub5m, PjmClock);
        AssertEqual(aggregated5m.Length, 25, "Aggregated 12x5m fall-back hours");
        var aggActuals = aggregated5m.Select(a => IsoVirtualActualHour.ForEnergy(a.HourStart, a.HourEnd, a.MeanPrice)).ToImmutableArray();

        var payFall = new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero);
        var fallSnap = EmptySnapshot(fallHours[^1].End.AddHours(1));
        var fallCtx = new SideValuationContext(fallSnap, undiscounted);

        var incDirect = IsoVirtualInstrument.CreateEnergy(
            Guid.NewGuid(), pjm, PjmClock, fallDay, IsoVirtualKind.VirtualSupply,
            nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payFall, fallSlots.ToImmutable(), IsoVirtualCurveSet.None, directHourly.ToImmutable());
        var incAgg = IsoVirtualInstrument.CreateEnergy(
            Guid.NewGuid(), pjm, PjmClock, fallDay, IsoVirtualKind.VirtualSupply,
            nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payFall, fallSlots.ToImmutable(), IsoVirtualCurveSet.None, aggActuals);

        var bdDirect = incDirect.EvaluateBreakdown(fallCtx);
        var bdAgg = incAgg.EvaluateBreakdown(fallCtx);
        AssertEqual(bdDirect.NetDartPnl.ToExactString(), expectedFallIncPnl.ToString(CultureInfo.InvariantCulture), "25h fall-back DST PJM INC oracle");
        AssertEqual(bdAgg.NetDartPnl, bdDirect.NetDartPnl, "12x5m aggregation exact equivalence with hourly-integrated RT LMP");
        AssertEqual(bdAgg.SettledHours, 25, "All 25 hours settled");
        AssertEqual(bdAgg.UnsettledHours, 0, "Zero unsettled hours");
        AssertEqual(bdAgg.RealizedDartPnl, bdAgg.NetDartPnl, "Realized == Net when fully settled");
        AssertEqual(bdAgg.UnrealizedDartPnl, ExactMoney.Parse("0", Usd), "Unrealized == 0 when fully settled");

        // 2. PJM DEC (VirtualDemand) intraday mixed window (4 settled hours + 4 unsettled hours) + generic RiskEngine RT Delta!
        var opDay = new DateOnly(2026, 7, 15);
        var opHours = pjm.CompileDayAheadIntervals(opDay, opDay.AddDays(1), PjmClock, TimeOfUse.All(60), []);
        AssertEqual(opHours.Length, 24, "Normal PJM operating day");
        var cRtNode = Guid.Parse("cccccccc-0001-0001-0001-000000000001");
        var decSlots = opHours.Take(8).Select((h, idx) => new IsoVirtualHourlySlot(
            h.Start, h.End, h.OperatingDate, h.HourBeginning, h.Occurrence,
            D(idx < 4 ? "10" : "25"), P("40.00"))).ToImmutableArray();
        var decActuals = opHours.Take(4).Select(h => IsoVirtualActualHour.ForEnergy(h.Start, h.End, ExactUnitPrice.FromPrice(P("46.00")))).ToImmutableArray();
        var decCurves = IsoVirtualCurveSet.ForNode(new CurveRequest(new CurveKey(DefRev, "pjm_rt_hub"), new ContractKey(DefRev, cRtNode)));
        var payOp = new DateTimeOffset(2026, 7, 22, 0, 0, 0, TimeSpan.Zero);

        var decInst = IsoVirtualInstrument.CreateEnergy(
            Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.VirtualDemand,
            nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payOp, decSlots, decCurves, decActuals);

        var intradayAt = opHours[3].End;
        var (intradayBuild, intradayModel, intradaySnap) = BuildCurveMarket(intradayAt, opDay, opDay.AddDays(1), ("pjm_rt_hub", cRtNode, "38.00"));
        var intradayCtx = new SideValuationContext(intradayBuild, undiscounted);
        var decBd = decInst.EvaluateBreakdown(intradayCtx);
        AssertEqual(decBd.SettledHours, 4, "DEC settled hours");
        AssertEqual(decBd.UnsettledHours, 4, "DEC unsettled hours");
        AssertEqual(decBd.RealizedDartPnl.ToExactString(), "240", "DEC realized DART P&L");
        AssertEqual(decBd.UnrealizedDartPnl.ToExactString(), "-200", "DEC unrealized DART P&L");
        AssertEqual(decBd.NetDartPnl.ToExactString(), "40", "DEC net DART P&L");
        AssertEqual(decBd.DaClearedCash.ToExactString(), "-5600", "DEC locked DA cash (-140 MWh * 40)");
        AssertEqual(decBd.RtFloatingValue.ToExactString(), "5640", "DEC RT value (40*46 + 100*38 = 5640)");

        // Generic RiskEngine shock on pjm_rt_hub: DEC has +100 MWh unsettled RT exposure -> Delta == +100, INC -> -100, Gamma == 0!
        var incIntraday = IsoVirtualInstrument.CreateEnergy(
            Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.VirtualSupply,
            nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payOp, decSlots, decCurves, decActuals);
        var book1 = Guid.NewGuid();
        var book2 = Guid.NewGuid();
        var tradeDec = new Trade(Guid.NewGuid(), book1, [new(Guid.NewGuid(), decInst, new Quantity(One, decInst.UnitQuantity.Specification))]);
        var tradeInc = new Trade(Guid.NewGuid(), book2, [new(Guid.NewGuid(), incIntraday, new Quantity(One, incIntraday.UnitQuantity.Specification))]);
        var port = ValuationPortfolio.FromTrades([tradeDec, tradeInc],
            new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, undiscounted));
        var factor = intradayModel.QuoteFactors(intradaySnap).Single();
        var bumpRt = new QuoteBump(factor.Input, factor.Quote, factor.Unit, D("1.0"), QuoteBump.Convention);
        var riskRun = RiskEngine.CalculateExact(RiskEngine.Prepare(intradayModel, intradaySnap, [port]), [bumpRt], RiskEngine.ExactNumericalPolicy);
        var byBook = riskRun.Groups.Single().Factors.Single().Totals.ToDictionary(t => t.BookId);
        AssertEqual(byBook[book1].Values.Delta.Value.ToMoney().Amount, D("100"), "DEC unsettled RT Delta == +100");
        AssertEqual(byBook[book2].Values.Delta.Value.ToMoney().Amount, D("-100"), "INC unsettled RT Delta == -100");
        AssertEqual(byBook[book1].Values.Gamma.Value.Numerator, "0", "DEC Gamma == 0");

        // 3. PJM Up-To-Congestion (UTC): congestion-only vs congestion-plus-loss explicit policy toggle & zero loss dependency when off!
        var cSinkMcc = Guid.Parse("dddddddd-0001-0001-0001-000000000001");
        var cSrcMcc = Guid.Parse("dddddddd-0002-0002-0002-000000000002");
        var cSinkMlc = Guid.Parse("dddddddd-0003-0003-0003-000000000003");
        var cSrcMlc = Guid.Parse("dddddddd-0004-0004-0004-000000000004");

        var utcSlots = opHours.Take(6).Select(h => new IsoVirtualHourlySlot(
            h.Start, h.End, h.OperatingDate, h.HourBeginning, h.Occurrence,
            D("20"), P("3.00"), P("1.00"), P("4.00"))).ToImmutableArray();
        var utcActuals = opHours.Take(2).Select(h => IsoVirtualActualHour.ForPath(
            h.Start, h.End,
            ExactUnitPrice.FromPrice(P("2.00")), ExactUnitPrice.FromPrice(P("7.00")),
            ExactUnitPrice.FromPrice(P("0.50")), ExactUnitPrice.FromPrice(P("1.50")))).ToImmutableArray();

        var utcCongCurves = IsoVirtualCurveSet.ForPath(
            new CurveRequest(new CurveKey(DefRev, "pjm_rt_sink_mcc"), new ContractKey(DefRev, cSinkMcc)),
            new CurveRequest(new CurveKey(DefRev, "pjm_rt_src_mcc"), new ContractKey(DefRev, cSrcMcc)));
        var utcLossCurves = IsoVirtualCurveSet.ForPathWithLoss(
            new CurveRequest(new CurveKey(DefRev, "pjm_rt_sink_mcc"), new ContractKey(DefRev, cSinkMcc)),
            new CurveRequest(new CurveKey(DefRev, "pjm_rt_src_mcc"), new ContractKey(DefRev, cSrcMcc)),
            new CurveRequest(new CurveKey(DefRev, "pjm_rt_sink_mlc"), new ContractKey(DefRev, cSinkMlc)),
            new CurveRequest(new CurveKey(DefRev, "pjm_rt_src_mlc"), new ContractKey(DefRev, cSrcMlc)));

        var utcCongOnly = IsoVirtualInstrument.CreatePath(
            Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.UpToCongestion,
            nodeA, nodeB, IsoVirtualSettlementPolicy.PjmUtcCongestionOnly, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payOp, utcSlots, utcCongCurves, utcActuals);
        var utcWithLoss = IsoVirtualInstrument.CreatePath(
            Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.UpToCongestion,
            nodeA, nodeB, IsoVirtualSettlementPolicy.PjmUtcCongestionPlusLoss, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payOp, utcSlots, utcLossCurves, utcActuals);

        var (utcBuild, _, utcSnap) = BuildCurveMarket(opHours[1].End, opDay, opDay.AddDays(1),
            ("pjm_rt_sink_mcc", cSinkMcc, "6.00"),
            ("pjm_rt_src_mcc", cSrcMcc, "2.00"),
            ("pjm_rt_sink_mlc", cSinkMlc, "1.25"),
            ("pjm_rt_src_mlc", cSrcMlc, "0.75"));
        var utcCtx = new SideValuationContext(utcBuild, undiscounted);

        var bdCong = utcCongOnly.EvaluateBreakdown(utcCtx);
        var bdLoss = utcWithLoss.EvaluateBreakdown(utcCtx);
        AssertEqual(bdCong.RealizedDartPnl.ToExactString(), "80", "PJM UTC congestion-only realized");
        AssertEqual(bdCong.UnrealizedDartPnl.ToExactString(), "80", "PJM UTC congestion-only unrealized");
        AssertEqual(bdCong.NetDartPnl.ToExactString(), "160", "PJM UTC congestion-only net");
        AssertEqual(bdLoss.RealizedDartPnl.ToExactString(), "120", "PJM UTC congestion+loss realized");
        AssertEqual(bdLoss.UnrealizedDartPnl.ToExactString(), "120", "PJM UTC congestion+loss unrealized");
        AssertEqual(bdLoss.NetDartPnl.ToExactString(), "240", "PJM UTC congestion+loss net");

        var congDeps = utcCongOnly.DependenciesAt(utcSnap).Select(c => c.Curve.Code).ToHashSet();
        var lossDeps = utcWithLoss.DependenciesAt(utcSnap).Select(c => c.Curve.Code).ToHashSet();
        if (congDeps.Contains("pjm_rt_sink_mlc") || congDeps.Contains("pjm_rt_src_mlc"))
            throw new Exception("PJM UTC congestion-only must not declare marginal-loss curve dependencies.");
        if (!lossDeps.Contains("pjm_rt_sink_mlc") || !lossDeps.Contains("pjm_rt_src_mlc"))
            throw new Exception("PJM UTC congestion-plus-loss must declare both marginal-loss curve dependencies.");

        // 4. ERCOT Virtual Offer & ERCOT DAM PTP Obligation (exact 4x15-min RT SPP aggregation & refusal on incomplete 15m hour!)
        var ercotDay = new DateOnly(2026, 8, 10);
        var ercotHours = ercot.CompileDayAheadIntervals(ercotDay, ercotDay.AddDays(1), ErcotClock, TimeOfUse.All(60), []);
        var h0 = ercotHours[10];
        var src15m = new[] { "20", "24", "28", "32" }.Select((px, k) =>
            new IsoIntervalComponentPrice(h0.Start.AddMinutes(k * 15), h0.Start.AddMinutes((k + 1) * 15), IsoPriceMeasure.SettlementPointPrice, P(px), 1)).ToArray();
        var sink15m = new[] { "30", "40", "50", "60" }.Select((px, k) =>
            new IsoIntervalComponentPrice(h0.Start.AddMinutes(k * 15), h0.Start.AddMinutes((k + 1) * 15), IsoPriceMeasure.SettlementPointPrice, P(px), 1)).ToArray();

        ExpectError("iso_lmp_incomplete_hour", () => IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(ercot, src15m.Take(3).ToArray(), ErcotClock));

        var srcMean = IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(ercot, src15m, ErcotClock).Single();
        var sinkMean = IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(ercot, sink15m, ErcotClock).Single();
        AssertEqual(srcMean.MeanPrice.ToExactString(), "26", "ERCOT 4x15m source mean");
        AssertEqual(sinkMean.MeanPrice.ToExactString(), "45", "ERCOT 4x15m sink mean");

        var ercotPay = new DateTimeOffset(2026, 8, 17, 0, 0, 0, TimeSpan.Zero);
        var ptpSlot = new IsoVirtualHourlySlot(h0.Start, h0.End, h0.OperatingDate, h0.HourBeginning, h0.Occurrence, D("50"), P("12.00"), P("22.00"), P("34.00"));
        var ptpActual = IsoVirtualActualHour.ForPath(h0.Start, h0.End, srcMean.MeanPrice, sinkMean.MeanPrice);
        var ercotPtp = IsoVirtualInstrument.CreatePath(
            Guid.NewGuid(), ercot, ErcotClock, ercotDay, IsoVirtualKind.DamPtpObligation,
            nodeA, nodeB, IsoVirtualSettlementPolicy.ErcotDamPtpSpp, IsoVirtualRtSourcePolicy.HourlyMean15mSpp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, ercotPay, [ptpSlot], IsoVirtualCurveSet.None, [ptpActual]);
        var ptpBd = ercotPtp.EvaluateBreakdown(new SideValuationContext(EmptySnapshot(h0.End.AddMinutes(15)), undiscounted));
        AssertEqual(ptpBd.NetDartPnl.ToExactString(), "350", "ERCOT DAM PTP 4x15m oracle");

        // 5. MISO zero-DST fixed-EST (24h on spring-forward 2026-03-08) & CAISO 15m FMM aggregation
        var misoSpring = miso.CompileDayAheadIntervals(springDay, springDay.AddDays(1), MisoClock, TimeOfUse.All(60), []);
        AssertEqual(misoSpring.Length, 24, "MISO fixed-EST has 24 hours on US spring-forward date");

        var caisoDay = new DateOnly(2026, 6, 10);
        var caisoH0 = caiso.CompileDayAheadIntervals(caisoDay, caisoDay.AddDays(1), CaisoClock, TimeOfUse.All(60), [])[8];
        var caisoFmm = new[] { "31", "33", "35", "37" }.Select((px, k) =>
            new IsoIntervalComponentPrice(caisoH0.Start.AddMinutes(k * 15), caisoH0.Start.AddMinutes((k + 1) * 15), IsoPriceMeasure.TotalLmp, P(px), 1)).ToArray();
        var caisoMean = IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(caiso, caisoFmm, CaisoClock, expectedMinutesOverride: 15).Single();
        AssertEqual(caisoMean.MeanPrice.ToExactString(), "34", "CAISO 4x15m FMM mean");

        // 6. Explicit DART Spread Mark policy: uniform DART = DA - RT sign convention & INC+DEC flat cancellation (P0-2)
        var cDart = Guid.Parse("eeeeeeee-0001-0001-0001-000000000001");
        var dartCurves = IsoVirtualCurveSet.ForDartSpread(new CurveRequest(new CurveKey(DefRev, "pjm_dart_spread"), new ContractKey(DefRev, cDart)));
        var dartInc = IsoVirtualInstrument.CreateEnergy(
            Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.VirtualSupply,
            nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.ExplicitDartSpreadMark, payOp, [decSlots[4]], dartCurves, ImmutableArray<IsoVirtualActualHour>.Empty);
        var dartDec = IsoVirtualInstrument.CreateEnergy(
            Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.VirtualDemand,
            nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.ExplicitDartSpreadMark, payOp, [decSlots[4]], dartCurves, ImmutableArray<IsoVirtualActualHour>.Empty);
        var (dartBuild, dartModel, dartSnap) = BuildCurveMarket(opHours[0].Start, opDay, opDay.AddDays(1), ("pjm_dart_spread", cDart, "4.50"));
        var dartCtx = new SideValuationContext(dartBuild, undiscounted);
        var dartIncBd = dartInc.EvaluateBreakdown(dartCtx);
        var dartDecBd = dartDec.EvaluateBreakdown(dartCtx);
        AssertEqual(dartIncBd.NetDartPnl.ToExactString(), "112.5", "INC Explicit DART spread mark PV (+MW * DART)");
        AssertEqual(dartDecBd.NetDartPnl.ToExactString(), "-112.5", "DEC Explicit DART spread mark PV (-MW * DART)");
        AssertEqual(dartIncBd.NetDartPnl.Add(dartDecBd.NetDartPnl).ToExactString(), "0", "Flat INC+DEC cancels identically to 0 PV (P0-2)");
        AssertEqual(dartInc.DependenciesAt(dartSnap).Single().Curve.Code, "pjm_dart_spread", "Only DART curve declared");
        // Verify INC + DEC flat pair has 0 net RiskEngine Delta under shared DART curve shock
        var dartPort = ValuationPortfolio.FromTrades(
            [
                new Trade(Guid.NewGuid(), book1, [new(Guid.NewGuid(), dartInc, new Quantity(One, dartInc.UnitQuantity.Specification))]),
                new Trade(Guid.NewGuid(), book1, [new(Guid.NewGuid(), dartDec, new Quantity(One, dartDec.UnitQuantity.Specification))]),
            ],
            new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, undiscounted));
        var dartFactor = dartModel.QuoteFactors(dartSnap).Single();
        var dartBump = new QuoteBump(dartFactor.Input, dartFactor.Quote, dartFactor.Unit, D("1.0"), QuoteBump.Convention);
        var dartRisk = RiskEngine.CalculateExact(RiskEngine.Prepare(dartModel, dartSnap, [dartPort]), [dartBump], RiskEngine.ExactNumericalPolicy);
        AssertEqual(dartRisk.Groups.Single().Factors.Single().Totals.Single().Values.Delta.Value.Numerator, "0", "Flat INC+DEC cancels identically to 0 Delta (P0-2)");

        // Verify signed hourly cashflow reconciliation (P2-1): sum(DaCash)==DaClearedCash, sum(RtCash)==RtFloatingValue, DaCash+RtCash==DartPnl
        var sumDa = ExactMoney.Zero(Usd);
        var sumRt = ExactMoney.Zero(Usd);
        foreach (var hr in decBd.Hours)
        {
            AssertEqual(hr.DaCash.Add(hr.RtCash), hr.DartPnl, "Hourly DaCash + RtCash == DartPnl (P2-1)");
            sumDa = sumDa.Add(hr.DaCash);
            sumRt = sumRt.Add(hr.RtCash);
        }
        AssertEqual(sumDa, decBd.DaClearedCash, "Vertical sum(hourly DaCash) == DaClearedCash (P2-1)");
        AssertEqual(sumRt, decBd.RtFloatingValue, "Vertical sum(hourly RtCash) == RtFloatingValue (P2-1)");

        // 7. Strict capability & market-rule refusals (zero silent defaults!)
        foreach (var nonPjmMarket in new[] { miso, caiso })
        {
            foreach (var pjmPolicy in new[] { IsoVirtualSettlementPolicy.PjmUtcCongestionOnly, IsoVirtualSettlementPolicy.PjmUtcCongestionPlusLoss })
                ExpectError("iso_virtual_policy_mismatch", () => IsoVirtualPolicies.ValidateContractAlignment(
                    nonPjmMarket, IsoVirtualKind.UpToCongestion, pjmPolicy,
                    IsoVirtualPolicies.ExpectedRtSourcePolicy(nonPjmMarket), IsoVirtualValuationPolicy.IntradayRtForwardMark));
        }
        ExpectError("iso_virtual_policy_mismatch", () => IsoVirtualInstrument.CreatePath(
            Guid.NewGuid(), ercot, ErcotClock, ercotDay, IsoVirtualKind.UpToCongestion,
            nodeA, nodeB, IsoVirtualSettlementPolicy.PjmUtcCongestionOnly, IsoVirtualRtSourcePolicy.HourlyMean15mSpp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, ercotPay, [ptpSlot], IsoVirtualCurveSet.None, [ptpActual]));
        ExpectError("iso_virtual_policy_mismatch", () => IsoVirtualInstrument.CreatePath(
            Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.DamPtpObligation,
            nodeA, nodeB, IsoVirtualSettlementPolicy.ErcotDamPtpSpp, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payOp, utcSlots, utcCongCurves, utcActuals));
        ExpectError("iso_virtual_rt_basis_mismatch", () => IsoVirtualInstrument.CreateEnergy(
            Guid.NewGuid(), ercot, ErcotClock, ercotDay, IsoVirtualKind.VirtualSupply,
            nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, ercotPay, [new IsoVirtualHourlySlot(h0.Start, h0.End, h0.OperatingDate, h0.HourBeginning, h0.Occurrence, D("10"), P("30"))],
            IsoVirtualCurveSet.None, ImmutableArray<IsoVirtualActualHour>.Empty));
        ExpectError("iso_virtual_path", () => IsoVirtualInstrument.CreatePath(
            Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.UpToCongestion,
            nodeA, nodeA, IsoVirtualSettlementPolicy.PjmUtcCongestionOnly, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payOp, utcSlots, utcCongCurves, utcActuals));
        ExpectError("iso_virtual_slot", () => IsoVirtualInstrument.CreatePath(
            Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.UpToCongestion,
            nodeA, nodeB, IsoVirtualSettlementPolicy.PjmUtcCongestionOnly, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payOp,
            [new IsoVirtualHourlySlot(opHours[0].Start, opHours[0].End, opHours[0].OperatingDate, opHours[0].HourBeginning, opHours[0].Occurrence, D("10"), P("99.00"), P("1.00"), P("4.00"))],
            utcCongCurves, utcActuals));
        ExpectError("iso_virtual_actual_missing", () =>
            IsoVirtualInstrument.CreateEnergy(
                Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.VirtualSupply,
                nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
                IsoVirtualValuationPolicy.IntradayRtForwardMark, payOp, [decSlots[0]], decCurves, ImmutableArray<IsoVirtualActualHour>.Empty)
                .EvaluateBreakdown(intradayCtx));

        // 8. D516 cross-book unit reuse & ActualHours excluded from EconomicIdentity (P1-5)
        var decNoActuals = IsoVirtualInstrument.CreateEnergy(
            Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.VirtualDemand,
            nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payOp, decSlots, decCurves, ImmutableArray<IsoVirtualActualHour>.Empty);
        AssertEqual(decNoActuals.EconomicIdentity, decInst.EconomicIdentity, "ActualHours stay outside EconomicIdentity (P1-5)");
        if (decInst.RtFloatingSide.PricingBindingIdentity is null || decNoActuals.RtFloatingSide.PricingBindingIdentity is not null)
            throw new Exception("ActualHours must bind through PricingBindingIdentity on RT side (P1-5).");

        var dupDec = IsoVirtualInstrument.CreateEnergy(
            Guid.NewGuid(), pjm, PjmClock, opDay, IsoVirtualKind.VirtualDemand,
            nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payOp, decSlots, decCurves, decActuals);
        var idMap = new InstrumentIdentityMap(DefRev.CatalogId);
        var retainedA = idMap.Intern(decInst);
        var retainedB = idMap.Intern(dupDec);
        if (!ReferenceEquals(retainedA, retainedB))
            throw new Exception("D516 violation: identical virtual strips must deduplicate to one canonical instrument via Intern.");
        var hydratedCopy = IsoVirtualInstrument.CreateEnergy(
            retainedA.Id, pjm, PjmClock, opDay, IsoVirtualKind.VirtualDemand,
            nodeA, IsoVirtualSettlementPolicy.EnergyDaRtSpread, IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualValuationPolicy.IntradayRtForwardMark, payOp, decSlots, decCurves, decActuals,
            daSideId: retainedA.DaAwardSide.Id, rtSideId: retainedA.RtFloatingSide.Id);
        var retainMap = new InstrumentIdentityMap(DefRev.CatalogId);
        _ = retainMap.Retain(retainedA);
        if (!ReferenceEquals(retainMap.Retain(hydratedCopy), retainedA))
            throw new Exception("D516 violation: Retain must reuse hydrated instance with identical canonical instrument ID.");
        var reusePort = ValuationPortfolio.FromTrades(
            [
                new Trade(Guid.NewGuid(), book1, [new(Guid.NewGuid(), retainedA, new Quantity(One, retainedA.UnitQuantity.Specification))]),
                new Trade(Guid.NewGuid(), book2, [new(Guid.NewGuid(), retainedB, new Quantity(D("2"), retainedB.UnitQuantity.Specification))]),
            ],
            new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, undiscounted));
        var reuseRun = RiskEngine.CalculateExact(RiskEngine.Prepare(intradayModel, intradaySnap, [reusePort]), [bumpRt], RiskEngine.ExactNumericalPolicy);
        AssertEqual(reuseRun.Work.UnitPricerCalls, 3, "D516: 1 canonical unit x 3 scenarios (base/up/down) across 2 books");
        var reuseBase = reuseRun.Groups.Single().BaseValues.ToDictionary(b => b.BookId, b => b.Value.ToExactString());
        AssertEqual(reuseBase[book1], "40", "D516 Book 1 PV == 40");
        AssertEqual(reuseBase[book2], "80", "D516 Book 2 PV == 80 (exact 2x scaling)");

        // 9. Bulk CSV & JSON Daily Award Intake + 25h DST grouping + 1 MB cap + P1-6/P2-3 refusal checks
        var csvSb = new StringBuilder();
        csvSb.AppendLine("external_award_id,external_account_id,operating_date,virtual_kind,source_node_code,sink_node_code,hour_start_utc,hour_end_utc,hour_beginning,dst_occurrence,cleared_mw,cleared_da_price,cleared_da_source_price,cleared_da_sink_price,settlement_policy,rt_source_policy,valuation_policy,currency_code");
        foreach (var h in fallHours)
        {
            csvSb.AppendLine($"INC-{h.HourBeginning:D2}-{h.Occurrence},PJM-V-01,2026-11-01,virtual_supply,NODE_A,,{h.Start:O},{h.End:O},{h.HourBeginning},{h.Occurrence},10,48.50,,,energy_da_rt_spread_v1,hourly_integrated_rt_lmp_v1,intraday_rt_forward_mark_v1,usd");
        }
        csvSb.AppendLine($"UTC-01,PJM-V-01,2026-11-01,up_to_congestion,NODE_A,NODE_B,{fallHours[0].Start:O},{fallHours[0].End:O},{fallHours[0].HourBeginning},{fallHours[0].Occurrence},15,2.50,1.00,3.50,pjm_utc_congestion_only_v1,hourly_integrated_rt_lmp_v1,intraday_rt_forward_mark_v1,usd");
        // Distinct valuation policy on same account/date/node must yield distinct StripKey (P1-6)
        csvSb.AppendLine($"INC-DART-01,PJM-V-01,2026-11-01,virtual_supply,NODE_A,,{fallHours[0].Start:O},{fallHours[0].End:O},{fallHours[0].HourBeginning},{fallHours[0].Occurrence},5,48.50,,,energy_da_rt_spread_v1,hourly_integrated_rt_lmp_v1,explicit_dart_spread_mark_v1,usd");

        var parsed = IsoVirtualAwardIntake.ParseAndGroup("csv", csvSb.ToString(), pjm, PjmClock);
        AssertEqual(parsed.TotalRows, 27, "Parsed 25 INC + 1 UTC + 1 DART-marked INC rows");
        AssertEqual(parsed.Strips.Length, 3, "Grouped into 3 distinct operating-day strips (P1-6)");
        if (parsed.Strips.Select(s => s.StripKey).Distinct(StringComparer.Ordinal).Count() != 3 ||
            parsed.Strips.Any(s => s.StripKey.Length > 256))
            throw new Exception("StripKey must be unique across valuation policies and <= 256 chars (P1-6).");
        AssertEqual(parsed.Strips.Single(s => s.VirtualKind == IsoVirtualKind.VirtualSupply && s.ValuationPolicy == IsoVirtualValuationPolicy.IntradayRtForwardMark).Slots.Length, 25, "INC strip retains all 25 DST hours");
        AssertEqual(parsed.Strips.Single(s => s.VirtualKind == IsoVirtualKind.UpToCongestion).Slots.Length, 1, "UTC strip retains 1 slot");

        var dupCsv = csvSb.ToString() + $"INC-DUP,PJM-V-01,2026-11-01,virtual_supply,NODE_A,,{fallHours[0].Start:O},{fallHours[0].End:O},{fallHours[0].HourBeginning},{fallHours[0].Occurrence},5,48.50,,,energy_da_rt_spread_v1,hourly_integrated_rt_lmp_v1,intraday_rt_forward_mark_v1,usd\n";
        ExpectError("iso_virtual_slot", () => IsoVirtualAwardIntake.ParseAndGroup("csv", dupCsv, pjm, PjmClock));
        ExpectError("iso_virtual_intake_size", () => IsoVirtualAwardIntake.ParseAndGroup("csv", new string('a', (1024 * 1024) + 1), pjm, PjmClock));
        // Naive timestamp (no Z/offset) and duplicate/colliding JSON keys must be refused (P2-3)
        var naiveJson = """[{"external_award_id":"N1","external_account_id":"PJM-V-01","operating_date":"2026-11-01","virtual_kind":"virtual_supply","source_node_code":"NODE_A","hour_start_utc":"2026-11-01T04:00:00","hour_end_utc":"2026-11-01T05:00:00","hour_beginning":0,"dst_occurrence":1,"cleared_mw":"10","cleared_da_price":"48.50","settlement_policy":"energy_da_rt_spread_v1","rt_source_policy":"hourly_integrated_rt_lmp_v1","valuation_policy":"intraday_rt_forward_mark_v1","currency_code":"usd"}]""";
        ExpectError("iso_virtual_slot", () => IsoVirtualAwardIntake.ParseAndGroup("json", naiveJson, pjm, PjmClock));
        var collideJson = """[{"external_award_id":"C1","externalAwardId":"C2","external_account_id":"PJM-V-01","operating_date":"2026-11-01","virtual_kind":"virtual_supply","source_node_code":"NODE_A","hour_start_utc":"2026-11-01T04:00:00Z","hour_end_utc":"2026-11-01T05:00:00Z","hour_beginning":0,"dst_occurrence":1,"cleared_mw":"10","cleared_da_price":"48.50","settlement_policy":"energy_da_rt_spread_v1","rt_source_policy":"hourly_integrated_rt_lmp_v1","valuation_policy":"intraday_rt_forward_mark_v1","currency_code":"usd"}]""";
        ExpectError("iso_virtual_intake", () => IsoVirtualAwardIntake.ParseAndGroup("json", collideJson, pjm, PjmClock));

        var validJson = naiveJson.Replace("T04:00:00\"", "T04:00:00Z\"", StringComparison.Ordinal)
            .Replace("T05:00:00\"", "T05:00:00Z\"", StringComparison.Ordinal);
        var secondValidJson = validJson.Replace("\"N1\"", "\"N2\"", StringComparison.Ordinal);
        AssertEqual(IsoVirtualAwardIntake.ParseAndGroup("json", "{\"rows\":" + validJson + "}", pjm, PjmClock).TotalRows,
            1, "A single top-level rows array is accepted");
        ExpectError("iso_virtual_intake", () => IsoVirtualAwardIntake.ParseAndGroup("json",
            "{\"rows\":" + validJson + ",\"rows\":" + secondValidJson + "}", pjm, PjmClock));

        // Settlement determination receipt SHA-256 determinism
        var det1 = IsoVirtualSettlementCalculator.BuildDetermination(incDirect, bdDirect, new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero));
        var det2 = IsoVirtualSettlementCalculator.BuildDetermination(incDirect, bdDirect, new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero));
        AssertEqual(det1.InputSha256, det2.InputSha256, "Deterministic virtual determination SHA-256");
        AssertEqual(det1.RealizedDartPnl, bdDirect.RealizedDartPnl, "Determination realized DART matches breakdown");
        AssertEqual(det1.RtSettledCash, bdDirect.RtFloatingValue, "Determination RT settled cash matches signed RT value");

        Console.WriteLine("PASS ISO Virtuals & UTC (Slice 4): PJM INC/DEC/UTC 23h/25h DST, 12x5m==hourly-integrated equivalence, congestion vs +loss toggle, ERCOT 4x15m DAM PTP & incomplete refusal, MISO fixed-EST, CAISO 15m FMM, DART INC+DEC cancellation, D516 reuse, signed hourly reconciliation, and CSV/JSON intake hardening verified");
        return 1;
    }
}
