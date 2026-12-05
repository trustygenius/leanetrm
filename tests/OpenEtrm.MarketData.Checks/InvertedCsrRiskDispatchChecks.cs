using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

internal static class InvertedCsrRiskDispatchChecks
{
    public static int Run()
    {
        CheckSparseFtrSpreadLadderReusedReadsAndOracleParity();
        CheckNestedStressLayersAndIrrelevantShiftParity();
        CheckJointScenariosClockAndUnchangedParity();
        CheckNativeCurveModelMaterializeSparseParity();
        CheckMultiCurrencyScenarioVaryingUnassessedDaysParity();
        CheckAdversarialHardeningAndEdgeCases();
        Console.WriteLine("PASS p48c inverted CSR risk dispatch: sparse graph reads, FTR spread oracle parity, nested stress, joint scenarios, sparse materialization, multi-currency unassessed and hardening checks");
        return 6;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class SimpleBindingResolver(HashSet<CurveKey> visible) : ICurveBindingResolver
    {
        public CurveKey Resolve(LogicalCurveKey key, ResolvedCalculationContext context) =>
            throw new MarketDataException("curve_binding", "Logical curves are not used in this synthetic test.");
        public void RequireVisible(CurveKey key, ResolvedCalculationContext context)
        {
            if (!visible.Contains(key)) throw new MarketDataException("definition_pin", "Unexpected curve key.");
        }
    }

    private static void CheckSparseFtrSpreadLadderReusedReadsAndOracleParity()
    {
        Guid Id(int n) => new Guid(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 7);
        var rev = new DefinitionRevision(Id(1), Id(2));
        var refRev = new ReferenceRevision(Id(3), Id(4));
        ReferenceKey R(string c) => new(refRev, c);
        CurveKey C(string c) => new(rev, c);
        var one = ExactDecimal.Parse("1");
        var negOne = ExactDecimal.Parse("-1");
        var at = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);

        var usd = R("USD");
        var qty = new QuantitySpecification(R("MWh"), R("power"), R("energy"), R("MWh"), R("energy"));
        var outQ = new QuoteSpecification(R("outright"), QuoteKind.Outright, usd, qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));
        var basQ = new QuoteSpecification(R("basis"), QuoteKind.Basis, usd, qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));

        const int nodeCount = 100;
        const int months = 6;
        const int tradeCount = 500;
        var contracts = new List<MarketContract>();
        var series = new List<MarketSeries>();
        var curves = new List<Curve>();
        var selections = new List<SelectedObservation>();

        int nextId = 1000;
        var hubCks = new ContractKey[months];
        var hubMcs = new MarketContract[months];
        var hubSeries = new SeriesKey[months];
        for (int m = 0; m < months; m++)
        {
            var from = new DateOnly(2026, 2, 1).AddMonths(m);
            var to = from.AddMonths(1);
            var exp = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            var ck = new ContractKey(rev, Id(nextId++));
            var mc = new MarketContract(ck, ContractKind.Forward, from, to, exp, null);
            hubCks[m] = ck; hubMcs[m] = mc;
            contracts.Add(mc);
            var sk = new SeriesKey(rev, Id(nextId++));
            hubSeries[m] = sk;
            series.Add(new MarketSeries(sk, ck, outQ.Key, null));
            selections.Add(new SelectedObservation(new InputKey(sk, InputUse.Variable),
                new MarketObservation(new ObservationKey(rev.CatalogId, Id(nextId++)), sk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse((40 + m).ToString(CultureInfo.InvariantCulture)))));
        }
        var hubCurve = new Curve(C("hub_0"), outQ.Key, R("hub_0"), R("peak"), new(SettlementKind.Index, R("idx_hub_0"), null),
            CurveRule.Direct, [.. hubCks], [], ObservationRole.TraderMark, R("src"), null);
        curves.Add(hubCurve);

        var nodeCurves = new CurveKey[nodeCount];
        var basisCurves = new CurveKey[nodeCount];
        var nodeOutCks = new ContractKey[nodeCount][];
        var nodeBasCks = new ContractKey[nodeCount][];
        var nodeOutMcs = new MarketContract[nodeCount][];
        var nodeFixSeries = new SeriesKey[nodeCount][];
        nodeCurves[0] = hubCurve.Key;
        nodeOutCks[0] = hubCks;
        nodeOutMcs[0] = hubMcs;
        nodeFixSeries[0] = hubSeries;

        var rng = new Random(12345);
        for (int p = 1; p < nodeCount; p++)
        {
            var bCks = new ContractKey[months];
            var oCks = new ContractKey[months];
            var oMcs = new MarketContract[months];
            var fSks = new SeriesKey[months];
            var hMaps = new ConstituentMapping[months];
            var bMaps = new ConstituentMapping[months];
            for (int m = 0; m < months; m++)
            {
                var from = new DateOnly(2026, 2, 1).AddMonths(m);
                var to = from.AddMonths(1);
                var exp = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
                var bck = new ContractKey(rev, Id(nextId++));
                var ock = new ContractKey(rev, Id(nextId++));
                var omc = new MarketContract(ock, ContractKind.Forward, from, to, exp, null);
                bCks[m] = bck; oCks[m] = ock; oMcs[m] = omc;
                contracts.Add(new MarketContract(bck, ContractKind.Forward, from, to, exp, null));
                contracts.Add(omc);
                var bsk = new SeriesKey(rev, Id(nextId++));
                var osk = new SeriesKey(rev, Id(nextId++));
                fSks[m] = osk;
                series.Add(new MarketSeries(bsk, bck, basQ.Key, null));
                series.Add(new MarketSeries(osk, ock, outQ.Key, null));
                var bVal = Math.Round((rng.NextDouble() - 0.5) * 16.0, 2);
                selections.Add(new SelectedObservation(new InputKey(bsk, InputUse.Variable),
                    new MarketObservation(new ObservationKey(rev.CatalogId, Id(nextId++)), bsk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse(bVal.ToString("0.00", CultureInfo.InvariantCulture)))));
                hMaps[m] = new ConstituentMapping(ock, hubCks[m]);
                bMaps[m] = new ConstituentMapping(ock, bck);
            }
            var bk = C($"b_{p}");
            var nk = C($"n_{p}");
            basisCurves[p] = bk; nodeCurves[p] = nk;
            nodeBasCks[p] = bCks; nodeOutCks[p] = oCks; nodeOutMcs[p] = oMcs; nodeFixSeries[p] = fSks;
            curves.Add(new Curve(bk, basQ.Key, R($"loc_{p}"), R("peak"), new(SettlementKind.Index, R($"idx_b_{p}"), null),
                CurveRule.Direct, [.. bCks], [], ObservationRole.TraderMark, R("src"), null));
            curves.Add(new Curve(nk, outQ.Key, R($"loc_{p}"), R("peak"), new(SettlementKind.Index, R($"idx_{p}"), null),
                CurveRule.Add, [.. oCks], [new(InputSlot.Base, hubCurve.Key, SourceExpiryRule.RequireLive, [.. hMaps]), new(InputSlot.Spread, bk, SourceExpiryRule.RequireLive, [.. bMaps])], null, null, null));
        }

        var model = new CurveModel(rev, refRev, [qty], [outQ, basQ], contracts, curves, [], [], series);
        var snapshot = new MarketSnapshot(Id(99), rev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [.. selections]);
        var cal = new CalendarDefinition(R("cal"), new(2026, 1, 1), new(2028, 1, 1), 0, [], CalendarDefinition.Implementation);
        var calPolicy = SideCalendarPolicy.UseOne(cal, true, true, true);

        var sides = new FloatingSide[nodeCount, months];
        for (int p = 0; p < nodeCount; p++)
        for (int m = 0; m < months; m++)
        {
            var mc = nodeOutMcs[p][m];
            var idx = p == 0 ? R("idx_hub_0") : R($"idx_{p}");
            var fix = new IndexFixing(idx, outQ.Key, mc.DeliveryFrom, mc.DeliveryTo, mc.Expiry, nodeFixSeries[p][m], R("src"), IndexFixing.SupportedImplementation);
            var proj = new SwapProjection(new CurveRequest(nodeCurves[p], mc.Key), mc);
            sides[p, m] = new FloatingSide(Id(nextId++), PriceSettlementSelection.CurveTarget(idx), outQ, new Quantity(one, qty.Key),
                mc.DeliveryFrom, mc.DeliveryTo, [fix], mc.Expiry.AddDays(15), FloatingAveraging.MonthlyIndexPrice, [proj], FloatingSide.IndexedImplementation, calPolicy);
        }

        // Guarantee node 7 month 0 has multiple FTR spreads across books (including an offsetting zero-net pair in book 0!)
        var instruments = new List<Instrument>();
        var positions = new List<RiskPosition>();
        var reqSet = new HashSet<CurveRequest>();
        var seen = new Dictionary<(int Sink, int Src, int M), Instrument>();
        var netExposureByBookAndNodeMonth = new Dictionary<(Guid Book, int Node, int M), ExactDecimal>();

        void AddSpreadTrade(Guid bookId, int sink, int src, int m, int qtyVal)
        {
            if (!seen.TryGetValue((sink, src, m), out var inst))
            {
                inst = new FinancialSwapInstrument(Id(nextId++), [
                    new SideMembership(sides[sink, m], one),
                    new SideMembership(sides[src, m], negOne)
                ], FinancialSwapInstrument.Implementation, discounting: false);
                seen[(sink, src, m)] = inst;
                instruments.Add(inst);
                reqSet.Add(new CurveRequest(nodeCurves[sink], nodeOutCks[sink][m]));
                reqSet.Add(new CurveRequest(nodeCurves[src], nodeOutCks[src][m]));
            }
            var q = ExactDecimal.Parse(qtyVal.ToString(CultureInfo.InvariantCulture));
            positions.Add(new RiskPosition(Id(nextId++), Id(nextId++), bookId, inst.Id,
                new Quantity(q, qty.Key), new UnitMoney(new Money(default, usd), qty.Key), new Money(default, usd)));
            netExposureByBookAndNodeMonth[(bookId, sink, m)] = netExposureByBookAndNodeMonth.GetValueOrDefault((bookId, sink, m)) + q;
            netExposureByBookAndNodeMonth[(bookId, src, m)] = netExposureByBookAndNodeMonth.GetValueOrDefault((bookId, src, m)) - q;
        }

        var book0 = Id(500);
        var book1 = Id(501);
        var book2 = Id(502);
        // Zero-net pair in book0 on (7 -> 3, m=0)
        AddSpreadTrade(book0, 7, 3, 0, 25);
        AddSpreadTrade(book0, 7, 3, 0, -25);
        // Directional trades in book1 and book2 touching node 7 month 0
        AddSpreadTrade(book1, 7, 12, 0, 40);
        AddSpreadTrade(book2, 15, 7, 0, 15);
        for (int t = 4; t < tradeCount; t++)
        {
            int m = t % months;
            int sink = 1 + rng.Next(nodeCount - 1);
            int src = 1 + rng.Next(nodeCount - 1);
            if (src == sink) src = sink == 1 ? 2 : 1;
            var book = Id(500 + (t % 6));
            AddSpreadTrade(book, sink, src, m, 10 + (t % 30));
        }

        var requests = reqSet.ToImmutableArray();
        var ctx = new ResolvedCalculationContext(Id(100), "ftr-csr-test", at, at, at, at);
        var exported = model.Compile(snapshot, requests, false, ctx);
        var roots = requests.Select(r => exported.Points[(r, InputUse.Variable)]).ToImmutableArray();
        var plan = ConnectedCurves.Compile(exported.Definitions, roots, ctx, new SimpleBindingResolver(exported.Definitions.Select(d => d.Key).ToHashSet()));
        var baseScenario = ConnectedScenario.Base(plan);
        var connVal = ConnectedValuation.Prepare(baseScenario, snapshot);
        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted));
        var portfolio = new ValuationPortfolio([.. instruments], [.. positions], setup);
        var bindings = requests.ToImmutableDictionary(r => r, r => exported.Points[(r, InputUse.Variable)]);
        var authority = model.Build(snapshot, []);
        var prepared = RiskEngine.PrepareConnected(connVal, bindings, [portfolio], authority);

        // Bump 1: single nodal basis b_7 month 0 (sparse!), Bump 2: hub_0 month 0 (cancels on all nodal-to-nodal spreads!)
        var basisBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote,
            new ContractCurveTarget(basisCurves[7], nodeBasCks[7][0]), PriceUnit.FromQuote(basQ), ExactDecimal.Parse("0.50"), ConnectedRiskBump.Convention);
        var hubBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote,
            new ContractCurveTarget(hubCurve.Key, hubCks[0]), PriceUnit.FromQuote(outQ), ExactDecimal.Parse("1.00"), ConnectedRiskBump.Convention);

        var booksRun = RiskEngine.CalculateExact(prepared, [basisBump, hubBump], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var holdingsRun = RiskEngine.CalculateExact(prepared, [basisBump, hubBump], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);

        var bGroup = booksRun.Groups.Single();
        var hGroup = holdingsRun.Groups.Single();

        // 1. Exact Books vs Holdings parity on every base value, factor total, and UnitPricerCalls
        Require(bGroup.BaseValues.SequenceEqual(hGroup.BaseValues), "Books and Holdings BaseValues must match exactly.");
        for (int f = 0; f < 2; f++)
        {
            Require(bGroup.Factors[f].Totals.SequenceEqual(hGroup.Factors[f].Totals), $"Books vs Holdings factor {f} totals mismatch.");
            Require(bGroup.Factors[f].UpWork.UnitPricerCalls == hGroup.Factors[f].UpWork.UnitPricerCalls &&
                bGroup.Factors[f].DownWork.UnitPricerCalls == hGroup.Factors[f].DownWork.UnitPricerCalls,
                $"Books vs Holdings factor {f} UnitPricerCalls mismatch.");
        }

        // 2. Closed-form oracle check for nodal basis b_7 month 0: Delta == net exposure on node 7 month 0, Gamma == 0
        var basisTotals = bGroup.Factors[0].Totals;
        foreach (var total in basisTotals)
        {
            var expectedDelta = netExposureByBookAndNodeMonth.GetValueOrDefault((total.BookId, 7, 0));
            Require(total.Values.Delta.Value == ExactMoney.FromMoney(new Money(expectedDelta, usd)),
                $"Book {total.BookId} b_7 delta mismatch: expected {expectedDelta}, got {total.Values.Delta.Value.ToExactString()}.");
            Require(total.Values.Gamma.Value == ExactMoney.Zero(usd),
                $"Book {total.BookId} linear FTR spread gamma must be exactly zero.");
        }

        // 3. Closed-form oracle check for hub_0 month 0: every spread is (hub + b_sink) - (hub + b_src), so hub delta == 0!
        foreach (var total in bGroup.Factors[1].Totals)
            Require(total.Values.Delta.Value == ExactMoney.Zero(usd) && total.Values.Gamma.Value == ExactMoney.Zero(usd),
                $"Hub-neutral nodal spreads must have zero delta/gamma to hub_0; got {total.Values.Delta.Value.ToExactString()}.");

        // 4. KEY P48C SPARSE DISPATCH INVARIANT:
        //    Bumping single nodal basis b_7 month 0 must NOT scan all ~495 unaffected scopes in GraphSession!
        //    Without inverted CSR dispatch, upWork.Graph.ReusedReads exceeds ~900 (polling every unaffected swap's 2 deps).
        //    With inverted CSR dispatch, ReusedReads scales strictly with O(affected swaps), never total portfolio size.
        var sparseUp = bGroup.Factors[0].UpWork;
        var maxExpectedReads = 4L * sparseUp.UnitPricerCalls + 8;
        Require(sparseUp.UnitPricerCalls > 0 && sparseUp.UnitPricerCalls < 50,
            $"Expected sparse nodal bump to affect < 50 of {instruments.Count} spreads; got {sparseUp.UnitPricerCalls}.");
        Require(sparseUp.Graph.ReusedReads <= maxExpectedReads,
            $"Inverted CSR dispatch failed: sparse nodal bump caused {sparseUp.Graph.ReusedReads} GraphSession ReusedReads for only {sparseUp.UnitPricerCalls} affected scopes (limit {maxExpectedReads}, portfolio has {instruments.Count} unique scopes).");
    }

    private static void CheckNestedStressLayersAndIrrelevantShiftParity()
    {
        var f = new BasisRiskFixture(months: 2);
        var positions = Enumerable.Range(0, 60).Select(n =>
        {
            var inst = f.Instruments[n % f.Instruments.Length];
            var book = BasisRiskFixture.Id(10 + (n % 4));
            return new RiskPosition(BasisRiskFixture.Id(30000 + n), BasisRiskFixture.Id(40000 + n), book, inst.Id,
                new(ExactDecimal.Parse(n % 2 == 0 ? "12" : "-7"), inst.UnitQuantity.Specification),
                new(new Money(default, f.Currency), inst.UnitQuantity.Specification), new(default, f.Currency));
        }).ToImmutableArray();
        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted));
        var portfolio = new ValuationPortfolio(f.Instruments, positions, setup);
        var decls = portfolio.Declare(f.Snapshot);
        var reqs = decls.SelectMany(d => d.Dependencies).Distinct().ToImmutableArray();
        var baseBuild = f.Model.Build(f.Snapshot, reqs);
        var prepared = RiskEngine.PrepareConnected(baseBuild.Connected, baseBuild.PricingBindings, [portfolio], baseBuild);

        // Apply depth-1 stress layer, then compute depth-2 curve bumps
        var firstFactor = prepared.Factors[0];
        var stressShift = new CurveShift(CurveShockCoordinate.MarketQuote,
            new ContractCurveTarget(firstFactor.Curves[0], firstFactor.Contract), firstFactor.Unit, ExactDecimal.Parse("1.25"), CurveShift.ParentAdditive);
        var stressed = RiskEngine.WithShifts(prepared, [stressShift]);

        var bumps = prepared.Factors.Take(4).Select(q =>
            new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(q.Curves[0], q.Contract),
                q.Unit, ExactDecimal.Parse("0.25"), ConnectedRiskBump.Convention)).ToImmutableArray();

        var booksStressed = RiskEngine.CalculateExact(stressed, bumps, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var holdingsStressed = RiskEngine.CalculateExact(stressed, bumps, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);

        // Compare against independent direct evaluation without parent stress reuse
        var stressedBuild = f.Model.WithShifts(baseBuild, [new(firstFactor.Input, firstFactor.Quote, firstFactor.Unit, ExactDecimal.Parse("1.25"), QuoteShift.Convention)]);
        var directBooks = RiskEngine.CalculateExact(
            RiskEngine.Prepare(stressedBuild, [portfolio]),
            prepared.Factors.Take(4).Select(q => new QuoteBump(q.Input, q.Quote, q.Unit, ExactDecimal.Parse("0.25"), QuoteBump.Convention)).ToImmutableArray(),
            RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);

        Require(booksStressed.Groups.Single().BaseValues.SequenceEqual(holdingsStressed.Groups.Single().BaseValues),
            "Nested stress Books vs Holdings base totals mismatch.");
        Require(booksStressed.Groups.Single().BaseValues.SequenceEqual(directBooks.Groups.Single().BaseValues),
            "Nested stress Books base totals must match independent direct repricing.");
        for (int i = 0; i < bumps.Length; i++)
        {
            Require(booksStressed.Groups.Single().Factors[i].Totals.SequenceEqual(holdingsStressed.Groups.Single().Factors[i].Totals),
                $"Nested stress Books vs Holdings factor {i} totals mismatch.");
            Require(booksStressed.Groups.Single().Factors[i].Totals.SequenceEqual(directBooks.Groups.Single().Factors[i].Totals),
                $"Nested stress factor {i} must match independent direct repricing.");
        }
    }

    private static void CheckJointScenariosClockAndUnchangedParity()
    {
        var f = new BasisRiskFixture(months: 2);
        var positions = Enumerable.Range(0, 40).Select(n =>
        {
            var inst = f.Instruments[n % f.Instruments.Length];
            var book = BasisRiskFixture.Id(10 + (n % 4));
            return new RiskPosition(BasisRiskFixture.Id(50000 + n), BasisRiskFixture.Id(60000 + n), book, inst.Id,
                new(ExactDecimal.Parse(n % 3 == 0 ? "-10" : "20"), inst.UnitQuantity.Specification),
                new(new Money(default, f.Currency), inst.UnitQuantity.Specification), new(default, f.Currency));
        }).ToImmutableArray();
        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted));
        var portfolio = new ValuationPortfolio(f.Instruments, positions, setup);
        var decls = portfolio.Declare(f.Snapshot);
        var reqs = decls.SelectMany(d => d.Dependencies).Distinct().ToImmutableArray();
        var baseBuild = f.Model.Build(f.Snapshot, reqs);
        var prepared = RiskEngine.PrepareConnected(baseBuild.Connected, baseBuild.PricingBindings, [portfolio], baseBuild);

        var q0 = prepared.Factors[0];
        var q1 = prepared.Factors[1];
        var clock = new ClockChange(f.Snapshot.ValuationAt.AddDays(1), ClockChange.FrozenInputs);
        var s0 = new CurveShift(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(q0.Curves[0], q0.Contract), q0.Unit, ExactDecimal.Parse("0.50"), CurveShift.ParentAdditive);
        var s1 = new CurveShift(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(q1.Curves[0], q1.Contract), q1.Unit, ExactDecimal.Parse("-0.75"), CurveShift.ParentAdditive);
        var set = new ConnectedRiskScenarioSet("csr_joint_parity", "v1", ConnectedRiskScenarioSet.Independent, [
            new("unchanged", "Unchanged", []) { Unchanged = true },
            new("single_curve", "Single Curve", [s0]),
            new("multi_curve", "Multi Curve", [s0, s1])
        ]);

        var books = RiskEngine.CalculateScenarios(prepared, set, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var holdings = RiskEngine.CalculateScenarios(prepared, set, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);

        Require(books.Scenarios.Length == 3 && holdings.Scenarios.Length == 3, "Expected 3 joint scenario results.");
        Require(books.Scenarios[0].Groups.Single().UnitPricerCalls == 0, "Unchanged joint scenario must execute 0 unit pricer calls.");
        for (int i = 0; i < 3; i++)
        {
            var bg = books.Scenarios[i].Groups.Single();
            var hg = holdings.Scenarios[i].Groups.Single();
            Require(bg.Totals.SequenceEqual(hg.Totals), $"Joint scenario {i} Books vs Holdings totals mismatch.");
            Require(bg.UnitPricerCalls == hg.UnitPricerCalls, $"Joint scenario {i} Books vs Holdings UnitPricerCalls mismatch.");
        }

        // Verify RequireChildInputs still refuses clock roll on TimeUse.Pinned contracts
        var clockSet = new ConnectedRiskScenarioSet("csr_pinned_clock", "v1", ConnectedRiskScenarioSet.Independent, [
            new("clock_only", "Clock Only", []) { Clock = clock }
        ]);
        var clockRefused = false;
        try { _ = RiskEngine.CalculateScenarios(prepared, clockSet, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books); }
        catch (MarketDataException ex) when (ex.Code == "valuation_time_unsupported") { clockRefused = true; }
        Require(clockRefused, "RequireChildInputs must still refuse clock roll on TimeUse.Pinned contracts.");
    }

    private static void CheckNativeCurveModelMaterializeSparseParity()
    {
        var f = new BasisRiskFixture(months: 3);
        var reqs = f.Instruments.OfType<SidedInstrument>().SelectMany(i => i.DependenciesAt(f.Snapshot)).Distinct().ToImmutableArray();
        var baseBuild = f.Model.Build(f.Snapshot, reqs);
        var allFactors = f.Model.QuoteFactors(f.Snapshot);
        var bump0 = allFactors[0];
        var bump1 = allFactors[allFactors.Length / 2];

        // Single shift + nested shift
        var shift0 = new QuoteShift(bump0.Input, bump0.Quote, bump0.Unit, ExactDecimal.Parse("0.40"), QuoteShift.Convention);
        var shift1 = new QuoteShift(bump1.Input, bump1.Quote, bump1.Unit, ExactDecimal.Parse("-0.35"), QuoteShift.Convention);
        var child1 = f.Model.WithShifts(baseBuild, [shift0]);
        var child2 = f.Model.WithShifts(child1, [shift1]);

        // Independent cold oracle snapshot with bumped values
        var shiftedSelections = f.Snapshot.Selections.Select(s =>
        {
            var delta = s.Input == bump0.Input ? shift0.Size : s.Input == bump1.Input ? shift1.Size : default;
            return delta == default ? s : s with { Observation = s.Observation with { Value = s.Observation.Value + delta } };
        }).ToImmutableArray();
        var coldSnapshot = f.Snapshot with { Selections = shiftedSelections };
        var cold = f.Model.Build(coldSnapshot, reqs);

        Require(child2.Values.Length == cold.Values.Length && child2.Evaluations.Length == cold.Evaluations.Length,
            "Sparse Materialize output lengths must match cold Build.");
        for (int i = 0; i < cold.Values.Length; i++)
            Require(child2.Values[i].Request == cold.Values[i].Request &&
                child2.Values[i].Price == cold.Values[i].Price &&
                child2.Values[i].Lineage.SetEquals(cold.Values[i].Lineage),
                $"Sparse Materialize Values[{i}] mismatch against cold Build.");
        for (int i = 0; i < cold.Evaluations.Length; i++)
            Require(child2.Evaluations[i].Result.Request == cold.Evaluations[i].Result.Request &&
                child2.Evaluations[i].Use == cold.Evaluations[i].Use &&
                child2.Evaluations[i].Result.Price == cold.Evaluations[i].Result.Price &&
                child2.Evaluations[i].Result.Lineage.SetEquals(cold.Evaluations[i].Result.Lineage) &&
                child2.Evaluations[i].Inputs.SequenceEqual(cold.Evaluations[i].Inputs),
                $"Sparse Materialize Evaluations[{i}] mismatch against cold Build.");
        Require(child1.ReusedConstituents > 0 && child1.EvaluatedConstituents + child1.ReusedConstituents == child1.Evaluations.Length,
            "Single-shift sparse Materialize must retain exact EvaluatedConstituents + ReusedConstituents conservation.");

        // Irrelevant quote shift (subset requests that omit bump1)
        var subsetReqs = reqs.Take(1).ToImmutableArray();
        var subsetBuild = f.Model.Build(f.Snapshot, subsetReqs);
        var unusedFactor = allFactors.First(q => !subsetBuild.Compiled.VariableSources().ContainsKey(q.Input));
        var unchangedChild = f.Model.WithShifts(subsetBuild, [new(unusedFactor.Input, unusedFactor.Quote, unusedFactor.Unit, ExactDecimal.Parse("0.10"), QuoteShift.Convention)]);
        Require(unchangedChild.EvaluatedConstituents == 0 && unchangedChild.ReusedConstituents == subsetBuild.Evaluations.Length &&
            unchangedChild.Values.SequenceEqual(subsetBuild.Values),
            "Irrelevant quote shift must reuse all evaluations with zero rebuilt constituents.");
    }

    private static void CheckMultiCurrencyScenarioVaryingUnassessedDaysParity()
    {
        Guid Id(int n) => new Guid(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 8);
        var rev = new DefinitionRevision(Id(1), Id(2));
        var refRev = new ReferenceRevision(Id(3), Id(4));
        ReferenceKey R(string c) => new(refRev, c);
        CurveKey C(string c) => new(rev, c);
        var one = ExactDecimal.Parse("1");
        var at = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var from = new DateOnly(2026, 3, 1);
        var to = new DateOnly(2026, 4, 1);
        var payAt = new DateTimeOffset(2026, 4, 15, 0, 0, 0, TimeSpan.Zero);

        var usd = R("USD");
        var eur = R("EUR");
        var qty = new QuantitySpecification(R("MWh"), R("power"), R("energy"), R("MWh"), R("energy"));
        var usdQ = new QuoteSpecification(R("usd_out"), QuoteKind.Outright, usd, qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));
        var eurQ = new QuoteSpecification(R("eur_out"), QuoteKind.Outright, eur, qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));
        var ckUsd = new ContractKey(rev, Id(10));
        var ckEur = new ContractKey(rev, Id(11));
        var skUsd = new SeriesKey(rev, Id(12));
        var skEur = new SeriesKey(rev, Id(13));
        var cUsd = new Curve(C("c_usd"), usdQ.Key, R("hub_us"), R("flat"), new(SettlementKind.Index, R("idx_us"), null), CurveRule.Direct, [ckUsd], [], ObservationRole.TraderMark, R("src"), null);
        var cEur = new Curve(C("c_eur"), eurQ.Key, R("hub_eu"), R("flat"), new(SettlementKind.Index, R("idx_eu"), null), CurveRule.Direct, [ckEur], [], ObservationRole.TraderMark, R("src"), null);
        var model = new CurveModel(rev, refRev, [qty], [usdQ, eurQ],
            [new(ckUsd, ContractKind.Forward, from, to, payAt, null), new(ckEur, ContractKind.Forward, from, to, payAt, null)],
            [cUsd, cEur], [], [], [new(skUsd, ckUsd, usdQ.Key, null), new(skEur, ckEur, eurQ.Key, null)]);
        var snapshot = new MarketSnapshot(Id(20), rev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [
            new(new(skUsd, InputUse.Variable), new(new(rev.CatalogId, Id(21)), skUsd, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse("50"))),
            new(new(skEur, InputUse.Variable), new(new(rev.CatalogId, Id(22)), skEur, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse("60")))
        ]);

        var cal = new CalendarDefinition(R("cal"), new(2026, 1, 1), new(2027, 1, 1), 0, [], CalendarDefinition.Implementation);
        var calPolicy = SideCalendarPolicy.UseOne(cal, true, false, true);
        var reqUsd = new CurveRequest(C("c_usd"), ckUsd);
        var reqEur = new CurveRequest(C("c_eur"), ckEur);

        RetainedProgramSide MakeSide(Guid sideId, QuoteSpecification quote)
        {
            var seed = new FixedSide(sideId, new UnitPrice(ExactDecimal.Parse("10"), PriceUnit.FromQuote(quote)),
                new Quantity(one, qty.Key), from, to, payAt, FixedSide.Implementation, quote, calPolicy);
            return RetainedProgramSide.Define(sideId, BookedSideProgram.Compile(ScheduleDefinitionCompiler.Generate(seed)), new Quantity(one, qty.Key), quote.Currency);
        }

        // Price-threshold unassessed days: USD instrument has 2 unassessed days when price <= 52 and 1 when price > 52!
        var instUsd = new ThresholdUnassessedInstrument(Id(30), MakeSide(Id(31), usdQ), reqUsd, ExactDecimal.Parse("52"));
        var instEur = new ThresholdUnassessedInstrument(Id(32), MakeSide(Id(33), eurQ), reqEur, ExactDecimal.Parse("100"));

        var bookA = Id(40);
        var bookB = Id(41);
        RiskPosition Pos(int n, Guid book, Instrument inst, string amt) =>
            new(Id(500 + n), Id(600 + n), book, inst.Id, new(ExactDecimal.Parse(amt), qty.Key),
                new(new Money(default, inst.Currency), qty.Key), new(default, inst.Currency));

        var portfolio = new ValuationPortfolio([instUsd, instEur], [
            Pos(0, bookA, instUsd, "10"),
            Pos(1, bookA, instUsd, "-4"),
            Pos(2, bookA, instUsd, "-6"), // zero-net USD in bookA with PositionCount=3!
            Pos(3, bookA, instEur, "5"),
            Pos(4, bookB, instUsd, "8"),
            Pos(5, bookB, instUsd, "2")
        ], new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted)));

        var baseBuild = model.Build(snapshot, [reqUsd, reqEur]);
        var prepared = RiskEngine.PrepareConnected(baseBuild.Connected, baseBuild.PricingBindings, [portfolio], baseBuild);

        // Scenario raises USD from 50 to 55 (> 52 threshold), reducing USD unassessed days from 2 -> 1 per position!
        var shiftUp = new CurveShift(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(C("c_usd"), ckUsd),
            PriceUnit.FromQuote(usdQ), ExactDecimal.Parse("5"), CurveShift.ParentAdditive);
        var set = new ConnectedRiskScenarioSet("unassessed_shift", "v1", ConnectedRiskScenarioSet.Independent, [new("usd_up", "USD +5", [shiftUp])]);

        var books = RiskEngine.CalculateScenarios(prepared, set, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var holdings = RiskEngine.CalculateScenarios(prepared, set, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var bg = books.Scenarios.Single().Groups.Single();
        var hg = holdings.Scenarios.Single().Groups.Single();

        Require(bg.Totals.SequenceEqual(hg.Totals), "Scenario-varying multi-currency UnassessedDays Books vs Holdings mismatch.");
        // BookA USD: base 3*2=6 -> shocked 3*1=3; BookA EUR: base 1*2=2 -> shocked 1*2=2 (untouched!); BookB USD: base 2*2=4 -> shocked 2*1=2
        Require(bg.Totals.Single(t => t.BookId == bookA && t.Values.Base.Currency == usd).BaseUnassessedDays == 6 &&
            bg.Totals.Single(t => t.BookId == bookA && t.Values.Base.Currency == usd).UnassessedDays == 3 &&
            bg.Totals.Single(t => t.BookId == bookA && t.Values.Base.Currency == eur).UnassessedDays == 2 &&
            bg.Totals.Single(t => t.BookId == bookB && t.Values.Base.Currency == usd).UnassessedDays == 2,
            "Sparse Books unassessed delta updates must reflect exact PositionCount * deltaUnknown per (Book, Currency).");
    }

    private sealed record ThresholdUnassessedInstrument : SidedInstrument
    {
        private readonly RetainedProgramSide side;
        private readonly CurveRequest dependency;
        private readonly ExactDecimal threshold;
        public override ReferenceKey Currency => side.Currency;
        public override Quantity UnitQuantity => side.UnitQuantity;
        public override bool SupportsQuantityScaling => true;

        public ThresholdUnassessedInstrument(Guid id, RetainedProgramSide side, CurveRequest dependency, ExactDecimal threshold)
            : base(id, [new SideMembership(side, ExactDecimal.Parse("1"))])
        {
            this.side = side;
            this.dependency = dependency;
            this.threshold = threshold;
        }

        public override UnitPricingContract Declare(UnitValuationContext context) =>
            new(Id, "synthetic_threshold_unassessed_v1", [dependency], UnitQuantity.Specification, Currency) { Time = ValuationTimeDependency.Pinned };

        public override UnitValuation PV(UnitValuationContext context)
        {
            var sideCtx = context.SideContext();
            var price = context.Inputs.Price(dependency);
            var unitVal = ExactMoney.FromMoney(new Money(price.Value, Currency));
            var zero = ExactMoney.Zero(Currency);
            int count = price.Value.CompareTo(threshold) > 0 ? 1 : 2;
            var rows = Enumerable.Range(0, count).Select(i =>
            {
                var day = new DateOnly(2026, 3, 1 + i);
                return new PhysicalLifecycleRow(0, i, day, day.AddDays(1), DeliveryState.Ended, SettlementState.Unassessed,
                    null, zero, null, null, null, "reported")
                {
                    ReportedQuantity = new ReportedDayQuantity(0, day, ReportedDayQuantity.Unassessed, null, []) { Reason = "missing_report" }
                };
            }).ToImmutableArray();
            var lifecycle = new PhysicalLifecycleValue(unitVal, zero, unitVal, rows);
            var schedule = side.GenerateSchedule();
            var evalCtx = new ResolvedCalculationContext(Id, "synthetic", context.Snapshot.ValuationAt,
                context.Snapshot.ValuationAt, context.Snapshot.ValuationAt, context.Snapshot.ValuationAt);
            var eval = new BookedSideEvaluation(evalCtx, "base", "base", schedule.Program.Document.ScheduleManifest, [], [], []);
            var sideVal = new RetainedProgramValuation(schedule, sideCtx, eval, lifecycle);
            var instVal = new InstrumentValuation(this, sideCtx, [sideVal]);
            context.RecordEntries(instVal);
            return new UnitValuation(context, instVal.PresentValue, UnitQuantity.Specification);
        }
    }

    private static void CheckAdversarialHardeningAndEdgeCases()
    {
        var f = new BasisRiskFixture(months: 2);
        var reqs = f.Instruments.OfType<SidedInstrument>().SelectMany(i => i.DependenciesAt(f.Snapshot)).Distinct().ToImmutableArray();
        var baseBuild = f.Model.Build(f.Snapshot, reqs);
        var root = baseBuild.Graph;
        var q0 = f.Model.QuoteFactors(f.Snapshot)[0];
        var curveShift = new CurveShift(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(q0.Curves[0], q0.Contract), q0.Unit, ExactDecimal.Parse("0.25"), CurveShift.ParentAdditive);
        var clock = new ClockChange(f.Snapshot.ValuationAt.AddDays(1), ClockChange.FrozenInputs);
        var volShift = new VolatilityShift(Guid.NewGuid(), ExactDecimal.Parse("0.01"), VolatilityShift.ParentAdditive);

        // H1 regression: clock-only / vol-only layers share root's GraphSession, so TryCollectAffectedNodesSince must verify ConnectedScenario.Parent!
        var clockChild = root.WithClock(clock);
        var volSibling = root.WithLayer([], null, [volShift]);
        var curveSibling = root.WithShifts([curveShift]);
        var nodes = new List<int>();
        Require(!root.TryCollectAffectedNodesSince(clockChild, nodes), "H1: Reversed ancestry across clock-only layer must return false.");
        Require(!root.TryCollectAffectedNodesSince(volSibling, nodes), "H1: Reversed ancestry across vol-only layer must return false.");
        Require(!curveSibling.TryCollectAffectedNodesSince(volSibling, nodes), "H1: Sibling across vol-only layer must return false.");
        Require(!volSibling.TryCollectAffectedNodesSince(curveSibling, nodes), "H1: Vol-only sibling relative to curve sibling must return false.");
        Require(clockChild.TryCollectAffectedNodesSince(root, nodes) && nodes.Count == 0, "Clock-only child of root must return true with 0 affected graph nodes.");
        Require(curveSibling.TryCollectAffectedNodesSince(root, nodes) && nodes.Count > 0, "Curve child of root must return true with >0 affected graph nodes.");

        // M1 regression: ConnectedMarket.Compatible must reject mismatched SourceSnapshots
        var foreignSnap = f.Snapshot with { Id = Guid.NewGuid(), ValuationAt = f.Snapshot.ValuationAt.AddDays(-1), MarketCutoff = f.Snapshot.MarketCutoff.AddDays(-1) };
        var connNoSources = ConnectedValuation.Prepare(root, f.Snapshot, []);
        var connWithSources = ConnectedValuation.Prepare(root, f.Snapshot, [foreignSnap]);
        var marketNoSources = connNoSources.Market(baseBuild.PricingBindings, baseBuild, default);
        var marketWithSources = connWithSources.Market(baseBuild.PricingBindings, baseBuild, default);
        Require(!marketNoSources.Compatible(marketWithSources), "M1: ConnectedMarket.Compatible must reject mismatched SourceSnapshots.");

        // Shared synthetic sides for ExecutionPnl + ComputedOutput + ClockChange hardening checks
        Guid Cid(int n) => new Guid(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 9);
        var one = ExactDecimal.Parse("1");
        var firstReq = reqs[0];
        var derivedReq = reqs.First(r => r.Curve.Code == BasisRiskFixture.Names[1]);
        var indepReq = reqs.First(r => r.Curve.Code == BasisRiskFixture.Names[8]);
        var qtyKey = f.Instruments[0].UnitQuantity.Specification;
        var cal = new CalendarDefinition(new(f.Currency.Revision, "clk_cal"), new(2020, 1, 1), new(2045, 1, 1), 0, [], CalendarDefinition.Implementation);
        var calPolicy = SideCalendarPolicy.UseOne(cal, true, false, true);
        var quoteSpec = f.Model.QuoteFor(firstReq);
        var seedFixed = new FixedSide(Cid(10), new UnitPrice(ExactDecimal.Parse("10"), PriceUnit.FromQuote(quoteSpec)),
            new Quantity(one, qtyKey), new(2026, 3, 1), new(2026, 4, 1), f.Snapshot.ValuationAt.AddDays(30), FixedSide.Implementation, quoteSpec, calPolicy);
        var progSide1 = RetainedProgramSide.Define(Cid(10), BookedSideProgram.Compile(ScheduleDefinitionCompiler.Generate(seedFixed)), new Quantity(one, qtyKey), f.Currency);
        var seedFixed2 = new FixedSide(Cid(11), new UnitPrice(ExactDecimal.Parse("10"), PriceUnit.FromQuote(quoteSpec)),
            new Quantity(one, qtyKey), new(2026, 3, 1), new(2026, 4, 1), f.Snapshot.ValuationAt.AddDays(30), FixedSide.Implementation, quoteSpec, calPolicy);
        var progSide2 = RetainedProgramSide.Define(Cid(11), BookedSideProgram.Compile(ScheduleDefinitionCompiler.Generate(seedFixed2)), new Quantity(one, qtyKey), f.Currency);

        // ExecutionPnl (non-zero UnitBasis & FixedBasis) + ComputedOutput bump + undeclared vol/surface shift refusals via RequireChildInputs
        var execDerived = new SyntheticClockInstrument(Cid(18), progSide1, derivedReq, ValuationTimeDependency.Independent);
        var execIndep = new SyntheticClockInstrument(Cid(19), progSide2, indepReq, ValuationTimeDependency.Independent);
        ImmutableArray<Instrument> execInstruments = [execDerived, execIndep];
        var execPositions = Enumerable.Range(0, 6).Select(n =>
        {
            var inst = execInstruments[n % execInstruments.Length];
            var book = BasisRiskFixture.Id(10 + (n % 3));
            return new RiskPosition(BasisRiskFixture.Id(70000 + n), BasisRiskFixture.Id(80000 + n), book, inst.Id,
                new(ExactDecimal.Parse(n % 2 == 0 ? "15" : "-5"), inst.UnitQuantity.Specification),
                new(new Money(ExactDecimal.Parse("2.50"), f.Currency), inst.UnitQuantity.Specification),
                new(ExactDecimal.Parse("100.00"), f.Currency));
        }).ToImmutableArray();
        var execPortfolio = new ValuationPortfolio(execInstruments, execPositions,
            new ValuationSetup(ValuationMeasure.ExecutionPnl, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted)));
        var execPrepared = RiskEngine.PrepareConnected(baseBuild.Connected, baseBuild.PricingBindings, [execPortfolio], baseBuild);

        // ComputedOutput bump on a derived basis-chain curve
        var outputBump = new ConnectedRiskBump(CurveShockCoordinate.ComputedOutput,
            new ContractCurveTarget(derivedReq.Curve, derivedReq.Contract), q0.Unit, ExactDecimal.Parse("0.50"), ConnectedRiskBump.Convention);
        var execBooks = RiskEngine.CalculateExact(execPrepared, [outputBump], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var execHoldings = RiskEngine.CalculateExact(execPrepared, [outputBump], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        Require(execBooks.Groups.Single().BaseValues.SequenceEqual(execHoldings.Groups.Single().BaseValues) &&
            execBooks.Groups.Single().Factors[0].Totals.SequenceEqual(execHoldings.Groups.Single().Factors[0].Totals),
            "ExecutionPnl + ComputedOutput bump Books vs Holdings mismatch.");
        Require(execBooks.Work.UnitPricerCalls == 4, $"Expected 2 base + 2 affected derived-curve calls under ComputedOutput bump, got {execBooks.Work.UnitPricerCalls}.");

        // Undeclared direct, parallel-surface, slice & bucket-month vol shifts must all refuse with risk_dependency on vol-free portfolio
        var badVols = new[]
        {
            volShift,
            volShift with { ParallelSurface = true },
            volShift with { ParallelSurface = true, Slice = new OpenEtrm.MarketData.Options.SurfaceSliceKey(f.Snapshot.ValuationAt.AddDays(30), "SYN_F26") },
            volShift with { ParallelSurface = true, BucketMonth = new DateOnly(2041, 1, 1) }
        };
        foreach (var badVol in badVols)
        {
            var threw = false;
            try
            {
                _ = RiskEngine.CalculateScenarios(execPrepared,
                    new ConnectedRiskScenarioSet("bad_vol", "v1", ConnectedRiskScenarioSet.Independent,
                        [new("v", "Bad Vol", []) { Volatility = [badVol] }]),
                    RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
            }
            catch (MarketDataException ex) when (ex.Code == "risk_dependency") { threw = true; }
            Require(threw, $"RequireChildInputs must reject undeclared volatility shift (ParallelSurface={badVol.ParallelSurface}, Slice={badVol.Slice}, BucketMonth={badVol.BucketMonth}) on vol-free portfolio.");
        }

        // Valid ClockChange on mixed TimeUse.Interval + TimeUse.Independent portfolio in PVSparseBooks vs Holdings
        var intervalDep = ValuationTimeDependency.Between(f.Snapshot.ValuationAt, f.Snapshot.ValuationAt.AddDays(10));
        var instInterval = new SyntheticClockInstrument(Cid(20), progSide1, firstReq, intervalDep);
        var instIndep = new SyntheticClockInstrument(Cid(21), progSide2, firstReq, ValuationTimeDependency.Independent);
        var clkBook = Cid(30);
        var clkPortfolio = new ValuationPortfolio([instInterval, instIndep], [
            new(Cid(40), Cid(50), clkBook, instInterval.Id, new(ExactDecimal.Parse("10"), qtyKey), new(new Money(default, f.Currency), qtyKey), new(default, f.Currency)),
            new(Cid(41), Cid(51), clkBook, instIndep.Id, new(ExactDecimal.Parse("5"), qtyKey), new(new Money(default, f.Currency), qtyKey), new(default, f.Currency))
        ], new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted)));
        var clkPrepared = RiskEngine.PrepareConnected(baseBuild.Connected, baseBuild.PricingBindings, [clkPortfolio], baseBuild);
        var clkSet = new ConnectedRiskScenarioSet("valid_clock", "v1", ConnectedRiskScenarioSet.Independent,
            [new("day1", "Plus 1d", []) { Clock = clock }]);
        var clkBooks = RiskEngine.CalculateScenarios(clkPrepared, clkSet, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var clkHoldings = RiskEngine.CalculateScenarios(clkPrepared, clkSet, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var cbg = clkBooks.Scenarios.Single().Groups.Single();
        var chg = clkHoldings.Scenarios.Single().Groups.Single();
        Require(cbg.UnitPricerCalls == 1 && chg.UnitPricerCalls == 1 && cbg.Totals.SequenceEqual(chg.Totals),
            "Valid ClockChange must reprice only TimeUse.Interval scope (1 call) and match Books vs Holdings exactly.");

        // Multi-curve shared-node aliasing (aliases[node].Length == 2) in sparse CurveModel.Materialize
        var rev = new DefinitionRevision(Cid(100), Cid(101));
        var refRev = new ReferenceRevision(Cid(102), Cid(103));
        ReferenceKey R(string c) => new(refRev, c);
        CurveKey C(string c) => new(rev, c);
        var at = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);
        var qSpec = new QuantitySpecification(R("MWh"), R("power"), R("energy"), R("MWh"), R("energy"));
        var outQ = new QuoteSpecification(R("out"), QuoteKind.Outright, R("USD"), qSpec.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-1000"), ExactDecimal.Parse("1000"));
        var ck = new ContractKey(rev, Cid(104));
        var mc = new MarketContract(ck, ContractKind.Forward, new(2026, 3, 1), new(2026, 4, 1), new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero), null);
        var sk = new SeriesKey(rev, Cid(105));
        var aliasModel = new CurveModel(rev, refRev, [qSpec], [outQ], [mc], [
            new(C("alias_a"), outQ.Key, R("hub"), R("peak"), new(SettlementKind.Index, R("i_a"), null), CurveRule.Direct, [ck], [], ObservationRole.TraderMark, R("src"), null),
            new(C("alias_b"), outQ.Key, R("hub"), R("peak"), new(SettlementKind.Index, R("i_b"), null), CurveRule.Direct, [ck], [], ObservationRole.TraderMark, R("src"), null)
        ], [], [], [new(sk, ck, outQ.Key, null)]);
        var aliasSnap = new MarketSnapshot(Cid(106), rev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [
            new(new(sk, InputUse.Variable), new(new(rev.CatalogId, Cid(107)), sk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse("42")))
        ]);
        var aliasBase = aliasModel.Build(aliasSnap, [new(C("alias_a"), ck), new(C("alias_b"), ck)]);
        var aliasFactor = aliasModel.QuoteFactors(aliasSnap).Single();
        var aliasUp = aliasModel.WithShifts(aliasBase, [new(aliasFactor.Input, aliasFactor.Quote, aliasFactor.Unit, ExactDecimal.Parse("3"), QuoteShift.Convention)]);
        Require(aliasUp.Values.Length == 2 && aliasUp.Values.All(v => v.Price.Value == ExactDecimal.Parse("45")) &&
            aliasUp.Evaluations.Length == 2 && aliasUp.ReusedConstituents == 0,
            "Sparse Materialize must update all aliased direct curves sharing one graph node.");

        // L4 regression: ScopeFilterScratch.NextEpoch() wrap-around at int.MaxValue
        var scratch = new ValuationPortfolio.ScopeFilterScratch(4);
        scratch.ScopeEpoch[0] = int.MaxValue;
        scratch.Epoch = int.MaxValue;
        var wrapped = scratch.NextEpoch();
        Require(wrapped == 1 && scratch.ScopeEpoch.All(e => e == 0), "ScopeFilterScratch.NextEpoch must reset cleanly at int.MaxValue.");
    }

    private sealed record SyntheticClockInstrument : SidedInstrument
    {
        private readonly RetainedProgramSide side;
        private readonly CurveRequest dependency;
        private readonly ValuationTimeDependency timeDependency;
        public override ReferenceKey Currency => side.Currency;
        public override Quantity UnitQuantity => side.UnitQuantity;
        public override bool SupportsQuantityScaling => true;

        public SyntheticClockInstrument(Guid id, RetainedProgramSide side, CurveRequest dependency, ValuationTimeDependency timeDependency)
            : base(id, [new SideMembership(side, ExactDecimal.Parse("1"))])
        {
            this.side = side;
            this.dependency = dependency;
            this.timeDependency = timeDependency;
        }

        public override UnitPricingContract Declare(UnitValuationContext context) =>
            new(Id, "synthetic_clock_test_v1", [dependency], UnitQuantity.Specification, Currency) { Time = timeDependency };

        public override UnitValuation PV(UnitValuationContext context)
        {
            var price = context.Inputs.Price(dependency).Value;
            var bump = timeDependency.Use == ValuationTimeDependency.TimeUse.Independent
                ? default
                : ExactDecimal.Parse((context.CalculationAt - context.Snapshot.ValuationAt).Days.ToString(CultureInfo.InvariantCulture));
            return new UnitValuation(context, ExactMoney.FromMoney(new Money(price + bump, Currency)), UnitQuantity.Specification);
        }
    }
}
