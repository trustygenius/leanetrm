using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

internal static class Phase0PerformanceChecks
{
    public static int Run()
    {
        CheckExactMoneyAndRepricing();
        CheckMarketSnapshotCoherenceCaching();
        CheckCurveModelQuoteFactorsAndShifts();
        CheckSideScheduleCachingAndMultiResetCash();
        CheckBooksDetailUnassessedParityAndAllocation();
        CheckBooksDetailMultiCurrencyNonZeroUnassessedAndReuse();
        Console.WriteLine("PASS phase0 performance invariants: exact money/repricing, snapshot coherence caching, indexed quote factors, schedule caching/resets and Books-mode parity");
        return 6;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void CheckExactMoneyAndRepricing()
    {
        var refRev = new ReferenceRevision(Guid.NewGuid(), Guid.NewGuid());
        var usd = new ReferenceKey(refRev, "USD");
        var eur = new ReferenceKey(refRev, "EUR");
        var mwh = new ReferenceKey(refRev, "MWh");
        var unit = new PriceUnit(usd, mwh, ExactDecimal.Parse("1"));
        var display = new AmountFormat(12, CashTieRule.ToEven, false, true);

        var samples = new[] { "0", "1", "-1", "42.125", "-17.333333333333333333", "999999999999.000000000001" };
        foreach (var leftText in samples)
        foreach (var rightText in samples)
        {
            var left = ExactMoney.Parse(leftText, usd);
            var right = ExactMoney.Parse(rightText, usd);
            var diff = left.Subtract(right);
            var expected = new Fraction(BigInteger.Parse(left.Numerator, CultureInfo.InvariantCulture), BigInteger.Parse(left.Denominator, CultureInfo.InvariantCulture))
                - new Fraction(BigInteger.Parse(right.Numerator, CultureInfo.InvariantCulture), BigInteger.Parse(right.Denominator, CultureInfo.InvariantCulture));
            Require(BigInteger.Parse(diff.Numerator, CultureInfo.InvariantCulture) == expected.Numerator &&
                BigInteger.Parse(diff.Denominator, CultureInfo.InvariantCulture) == expected.Denominator,
                $"ExactMoney.Subtract oracle mismatch for {leftText} - {rightText}.");
            Require(diff.Format(display) == display.FormatFraction(BigInteger.Parse(diff.Numerator, CultureInfo.InvariantCulture), BigInteger.Parse(diff.Denominator, CultureInfo.InvariantCulture)),
                $"ExactMoney.Format must match AmountFormat.FormatFraction for {leftText} - {rightText}.");
        }
        // Null and mismatched currency must fail with currency_mismatch
        foreach (var bad in new ExactMoney?[] { null, ExactMoney.Parse("1", eur) })
        {
            var threw = false;
            try { _ = ExactMoney.Parse("1", usd).Subtract(bad!); }
            catch (MarketDataException ex) when (ex.Code == "currency_mismatch") { threw = true; }
            Require(threw, "ExactMoney.Subtract must fail with currency_mismatch on null or mismatched currency.");
        }

        // ExactRepricing.Measure: unchanged fast path, zero/negative size guard, linear, and nonlinear
        var h = ExactDecimal.Parse("0.25");
        var b = ExactMoney.Parse("100.5", usd);
        var unchanged = ExactRepricing.Measure(b, b, b, h, unit);
        Require(unchanged.UpPnl.Numerator == "0" && unchanged.DownPnl.Numerator == "0" &&
            unchanged.Delta.Value.Numerator == "0" && unchanged.Gamma.Value.Numerator == "0" &&
            unchanged.Delta.Unit == new DerivativeUnit(usd, unit, 1) &&
            unchanged.Gamma.Unit == new DerivativeUnit(usd, unit, 2),
            "ExactRepricing.Measure unchanged fast path must emit exact zeros with preserved units.");

        foreach (var badSize in new[] { default, ExactDecimal.Parse("-0.25") })
        {
            var threw = false;
            try { _ = ExactRepricing.Measure(b, b, b, badSize, unit); }
            catch (MarketDataException ex) when (ex.Code == "numeric_division") { threw = true; }
            Require(threw, $"ExactRepricing.Measure must reject non-positive size {badSize} even on unchanged ReferenceEquals fast path.");
        }

        var u = ExactMoney.Parse("103", usd);
        var d = ExactMoney.Parse("99", usd);
        var curved = ExactRepricing.Measure(b, u, d, h, unit);
        // UpPnl = 2.5, DownPnl = -1.5, Delta = (103 - 99) / 0.5 = 8, Gamma = (103 + 99 - 201) / 0.0625 = 16
        Require(curved.UpPnl == ExactMoney.Parse("2.5", usd) && curved.DownPnl == ExactMoney.Parse("-1.5", usd) &&
            curved.Delta.Value == ExactMoney.Parse("8", usd) && curved.Gamma.Value == ExactMoney.Parse("16", usd),
            "ExactRepricing.Measure nonlinear values must match closed-form finite differences.");
    }

    private static void CheckMarketSnapshotCoherenceCaching()
    {
        var f = new Fixture();
        var s1 = f.Snapshot();
        var s2 = f.Snapshot() with { Id = s1.Id, Selections = s1.Selections };
        var hashBefore = s1.GetHashCode();

        Require(s1.HasCoherentSelections(), "Valid snapshot must be coherent.");
        Require(s1.HasCoherentSelections(), "Repeated coherence check must remain true.");
        Require(s1 == s2 && s1.GetHashCode() == hashBefore && s1.GetHashCode() == s2.GetHashCode(),
            "Coherence caching must not alter record equality or GetHashCode.");
        Require(s1.HasSameInputs(s2), "Snapshots sharing immutable Selections must have same inputs.");

        var withKnowledge = s1.WithKnowledge(Guid.NewGuid(), Fixture.Utc("2040-12-18T00:00:00Z"));
        Require(withKnowledge.HasCoherentSelections(), "WithKnowledge copy must preserve coherence.");
        Require(!s1.HasSameInputs(withKnowledge), "Snapshots with different Knowledge must not report HasSameInputs.");

        // Edge cases: empty selections, shared identical observation on distinct inputs, null item, null Observation
        var emptySel = s1 with { Selections = [] };
        Require(emptySel.HasCoherentSelections(), "Empty Selections must be coherent.");

        var sharedObs = s1 with { Selections = [s1.Selections[0], new(new(f.S(7), InputUse.Variable), s1.Selections[0].Observation)] };
        Require(sharedObs.HasCoherentSelections(), "Two distinct InputKeys referencing the exact same MarketObservation must be coherent.");

        var nullItem = s1 with { Selections = [null!] };
        Require(!nullItem.HasCoherentSelections(), "Null element in Selections must be rejected.");

        var nullObs = s1 with { Selections = [new(s1.Selections[0].Input, null!)] };
        Require(!nullObs.HasCoherentSelections(), "Null Observation in SelectedObservation must be rejected.");

        // Stale-cache guard on `with { Selections = ... }`
        var dupInput = s1 with { Selections = [s1.Selections[0], s1.Selections[0]] };
        Require(!dupInput.HasCoherentSelections(), "Duplicate input selection via `with` must be rejected.");

        var conflictingObs = s1.Selections[0].Observation with { Value = ExactDecimal.Parse("999") };
        var conflict = s1 with { Selections = [s1.Selections[0], new(new(f.S(7), InputUse.Variable), conflictingObs)] };
        Require(!conflict.HasCoherentSelections(), "Conflicting observation for same key via `with` must be rejected.");

        var defaultSel = s1 with { Selections = default };
        Require(!defaultSel.HasCoherentSelections(), "Default Selections via `with` must be rejected.");
    }

    private static void CheckCurveModelQuoteFactorsAndShifts()
    {
        Guid Id(int n) => new Guid(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2);
        var rev = new DefinitionRevision(Id(1), Id(2));
        var refRev = new ReferenceRevision(Id(3), Id(4));
        ReferenceKey R(string c) => new(refRev, c);
        CurveKey C(string c) => new(rev, c);
        var one = ExactDecimal.Parse("1");
        var at = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);

        var qty = new QuantitySpecification(R("MWh"), R("power"), R("energy"), R("MWh"), R("energy"));
        var outQ = new QuoteSpecification(R("outright"), QuoteKind.Outright, R("USD"), qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));
        var basQ = new QuoteSpecification(R("basis"), QuoteKind.Basis, R("USD"), qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));

        var contracts = new List<MarketContract>();
        var series = new List<MarketSeries>();
        var curves = new List<Curve>();
        var selections = new List<SelectedObservation>();
        var expectedSeries = new HashSet<Guid>();
        int next = 100;
        const int nodes = 30, months = 4;

        var hubCks = new ContractKey[months];
        for (int m = 0; m < months; m++)
        {
            var from = new DateOnly(2026, 2, 1).AddMonths(m);
            var to = from.AddMonths(1);
            var exp = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            var ck = new ContractKey(rev, Id(next++));
            hubCks[m] = ck;
            contracts.Add(new MarketContract(ck, ContractKind.Forward, from, to, exp, null));
            var sk = new SeriesKey(rev, Id(next++));
            series.Add(new MarketSeries(sk, ck, outQ.Key, null));
            var obs = new MarketObservation(new ObservationKey(rev.CatalogId, Id(next++)), sk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse((40 + m).ToString(CultureInfo.InvariantCulture)));
            selections.Add(new SelectedObservation(new InputKey(sk, InputUse.Variable), obs));
            expectedSeries.Add(sk.Id);
        }
        curves.Add(new Curve(C("hub_a"), outQ.Key, R("hub"), R("peak"), new(SettlementKind.Index, R("idx_hub"), null),
            CurveRule.Direct, [.. hubCks], [], ObservationRole.TraderMark, R("src"), null));
        // Second direct curve referencing the exact same hub contracts/source/role to verify sorted curve ordering
        curves.Add(new Curve(C("hub_0"), outQ.Key, R("hub"), R("peak"), new(SettlementKind.Index, R("idx_hub0"), null),
            CurveRule.Direct, [.. hubCks], [], ObservationRole.TraderMark, R("src"), null));

        var reqs = new List<CurveRequest>();
        for (int p = 1; p < nodes; p++)
        {
            var bCks = new ContractKey[months];
            var oCks = new ContractKey[months];
            var hMap = new ConstituentMapping[months];
            var bMap = new ConstituentMapping[months];
            for (int m = 0; m < months; m++)
            {
                var from = new DateOnly(2026, 2, 1).AddMonths(m);
                var to = from.AddMonths(1);
                var exp = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
                var bck = new ContractKey(rev, Id(next++));
                var ock = new ContractKey(rev, Id(next++));
                bCks[m] = bck; oCks[m] = ock;
                contracts.Add(new MarketContract(bck, ContractKind.Forward, from, to, exp, null));
                contracts.Add(new MarketContract(ock, ContractKind.Forward, from, to, exp, null));
                var sk = new SeriesKey(rev, Id(next++));
                series.Add(new MarketSeries(sk, bck, basQ.Key, null));
                // Make last node preliminary to verify filtering
                var state = p == nodes - 1 ? PublicationState.Preliminary : PublicationState.Final;
                var obs = new MarketObservation(new ObservationKey(rev.CatalogId, Id(next++)), sk, R("src"), ObservationRole.TraderMark, state, at, ExactDecimal.Parse((p - 15).ToString(CultureInfo.InvariantCulture)));
                selections.Add(new SelectedObservation(new InputKey(sk, InputUse.Variable), obs));
                if (state == PublicationState.Final) expectedSeries.Add(sk.Id);
                hMap[m] = new ConstituentMapping(ock, hubCks[m]);
                bMap[m] = new ConstituentMapping(ock, bck);
            }
            curves.Add(new Curve(C($"b_{p}"), basQ.Key, R($"loc_{p}"), R("peak"), new(SettlementKind.Index, R($"idx_b_{p}"), null),
                CurveRule.Direct, [.. bCks], [], ObservationRole.TraderMark, R("src"), null));
            curves.Add(new Curve(C($"n_{p}"), outQ.Key, R($"loc_{p}"), R("peak"), new(SettlementKind.Index, R($"idx_{p}"), null),
                CurveRule.Add, [.. oCks], [new(InputSlot.Base, C("hub_a"), SourceExpiryRule.RequireLive, [.. hMap]), new(InputSlot.Spread, C($"b_{p}"), SourceExpiryRule.RequireLive, [.. bMap])], null, null, null));
            if (p < nodes - 1) reqs.Add(new CurveRequest(C($"n_{p}"), oCks[0]));
        }

        var model = new CurveModel(rev, refRev, [qty], [outQ, basQ], contracts, curves, [], [], series);
        var snapshot = new MarketSnapshot(Id(99), rev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [.. selections]);
        var factors = model.QuoteFactors(snapshot);
        Require(factors.Length == expectedSeries.Count, $"Expected {expectedSeries.Count} final direct factors; got {factors.Length}.");
        var hubFactor = factors.First(f => f.Curves.Length == 2);
        Require(hubFactor.Curves[0].Code == "hub_0" && hubFactor.Curves[1].Code == "hub_a",
            "Multiple direct curves on the same quote/contract must be sorted ordinally by code.");

        // Verify WithShifts uses cached variable sources accurately across repeated bumps
        var build = model.Build(snapshot, [.. reqs]);
        var shift = new QuoteShift(hubFactor.Input, hubFactor.Quote, hubFactor.Unit, ExactDecimal.Parse("1.5"), QuoteShift.Convention);
        var sA = model.WithShifts(build, [shift]);
        var sB = model.WithShifts(build, [shift]);
        Require(sA.Values.Length == build.Values.Length &&
            sA.Values.Zip(build.Values).All(p => p.First.Price.Value == p.Second.Price.Value + ExactDecimal.Parse("1.5")) &&
            sA.Values.Zip(sB.Values).All(p => p.First.Price == p.Second.Price),
            "Repeated WithShifts must produce identical shifted curve values.");
    }

    private static void CheckSideScheduleCachingAndMultiResetCash()
    {
        Guid Id(int n) => new Guid(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3);
        var rev = new DefinitionRevision(Id(1), Id(2));
        var refRev = new ReferenceRevision(Id(3), Id(4));
        ReferenceKey R(string c) => new(refRev, c);
        CurveKey C(string c) => new(rev, c);
        var one = ExactDecimal.Parse("1");
        var at = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);

        var qty = new QuantitySpecification(R("MWh"), R("power"), R("energy"), R("MWh"), R("energy"));
        var outQ = new QuoteSpecification(R("outright"), QuoteKind.Outright, R("USD"), qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));
        var cal = new CalendarDefinition(R("cal"), new(2026, 1, 1), new(2027, 1, 1), 0, [], CalendarDefinition.Implementation);
        var calPolicy = SideCalendarPolicy.UseOne(cal, true, true, true);

        // 31 daily resets in March 2026 to exercise SidePaymentCash multi-reset aggregation
        var from = new DateOnly(2026, 3, 1);
        var to = new DateOnly(2026, 4, 1);
        var payAt = new DateTimeOffset(2026, 4, 15, 0, 0, 0, TimeSpan.Zero);
        var contracts = new List<MarketContract>();
        var series = new List<MarketSeries>();
        var selections = new List<SelectedObservation>();
        var fixings = new List<IndexFixing>();
        var projs = new List<SwapProjection>();
        int next = 500;
        var expectedSum = new Fraction(0, 1);
        for (int d = 0; d < 31; d++)
        {
            var df = from.AddDays(d);
            var dt = df.AddDays(1);
            var exp = new DateTimeOffset(dt.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            var ck = new ContractKey(rev, Id(next++));
            var mc = new MarketContract(ck, ContractKind.Forward, df, dt, exp, null);
            contracts.Add(mc);
            var sk = new SeriesKey(rev, Id(next++));
            series.Add(new MarketSeries(sk, ck, outQ.Key, null));
            var priceNum = 3000 + d * 37; // 30.00 + d * 0.37
            var priceVal = ExactDecimal.Parse((priceNum / 100m).ToString("0.00", CultureInfo.InvariantCulture));
            expectedSum += new Fraction(priceNum, 100);
            selections.Add(new SelectedObservation(new InputKey(sk, InputUse.Variable),
                new MarketObservation(new ObservationKey(rev.CatalogId, Id(next++)), sk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, priceVal)));
            fixings.Add(new IndexFixing(R("idx"), outQ.Key, df, dt, exp, sk, R("src"), IndexFixing.SupportedImplementation));
            projs.Add(new SwapProjection(new CurveRequest(C("daily_power"), ck), mc));
        }
        var curve = new Curve(C("daily_power"), outQ.Key, R("hub"), R("flat"), new(SettlementKind.Index, R("idx"), null),
            CurveRule.Direct, [.. contracts.Select(c => c.Key)], [], ObservationRole.TraderMark, R("src"), null);
        var model = new CurveModel(rev, refRev, [qty], [outQ], contracts, [curve], [], [], series);
        var snapshot = new MarketSnapshot(Id(99), rev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [.. selections]);

        var sideA = new FloatingSide(Id(900), PriceSettlementSelection.CurveTarget(R("idx")), outQ, new Quantity(one, qty.Key),
            from, to, [.. fixings], payAt, FloatingAveraging.CalendarDayArithmetic, [.. projs], FloatingSide.IndexedImplementation, calPolicy);
        var sideCopy = sideA with { };
        var hashBefore = sideA.GetHashCode();

        var sched1 = sideA.GenerateSchedule();
        var sched2 = sideA.GenerateSchedule();
        Require(ReferenceEquals(sched1, sched2), "Immutable FloatingSide.GenerateSchedule must cache its generated SideSchedule.");
        Require(sideA == sideCopy && sideA.GetHashCode() == hashBefore && sideA.GetHashCode() == sideCopy.GetHashCode(),
            "Schedule caching must not alter record equality or GetHashCode.");

        var build = model.Build(snapshot, [.. projs.Select(p => p.Market)]);
        var pv = (PaymentSideValuation)sideA.PV(new SideValuationContext(build, new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted)));
        var row = pv.Payments.Single();
        var expectedAvg = new Fraction(expectedSum.Numerator, expectedSum.Denominator * 31);
        Require(BigInteger.Parse(row.CashAmount.Numerator, CultureInfo.InvariantCulture) == expectedAvg.Numerator &&
            BigInteger.Parse(row.CashAmount.Denominator, CultureInfo.InvariantCulture) == expectedAvg.Denominator,
            "Multi-reset SidePaymentCash.CashAmount must match independent Fraction oracle.");
        Require(row.Resets.Length == 31 && row.ObservationWeightTotal == "31",
            "Multi-reset SidePaymentCash must retain all 31 resets and exact ObservationWeightTotal.");
        for (int d = 0; d < 31; d++)
        {
            var expectedReset = new Fraction(3000 + d * 37, 100 * 31);
            var actual = row.Resets[d].CashContribution;
            Require(BigInteger.Parse(actual.Numerator, CultureInfo.InvariantCulture) == expectedReset.Numerator &&
                BigInteger.Parse(actual.Denominator, CultureInfo.InvariantCulture) == expectedReset.Denominator,
                $"Reset {d} cash contribution mismatch.");
        }

        // Verify WithCustomProjection and RetainedPlan produce distinct non-stale schedules
        var customSide = sideA.WithCustomProjection(new(rev.CatalogId, Id(950), 1, "synthetic_out", null,
            CustomCurveProjectionBinding.DeliverySelection, CustomCurveProjectionBinding.SupportedImplementation));
        Require(!ReferenceEquals(sched1, customSide.GenerateSchedule()),
            "FloatingSide.WithCustomProjection must generate a distinct SideSchedule.");
        var sideDef = ScheduleDefinitionCompiler.Generate(sideA);
        var sideRetained = sideA with { RetainedSchedule = sideDef, RetainedPlan = new RetainedSideSchedule(sideA, sideDef) };
        Require(!ReferenceEquals(sched1, sideRetained.GenerateSchedule()),
            "FloatingSide with RetainedPlan must not return a stale cached SideSchedule.");

        // Multiple SchedulePriceApplication rows summing into the same PriceOrdinal (weekend carry-forward via CalendarDaysPrevious)
        var weekFrom = new DateOnly(2026, 3, 2); // Monday
        var weekTo = new DateOnly(2026, 3, 9);   // Monday exclusive (7 calendar days: Mon..Sun)
        var weekendCal = new CalendarDefinition(R("wknd_cal"), new(2026, 1, 1), new(2027, 1, 1), (1 << 5) | (1 << 6), [], CalendarDefinition.Implementation);
        var weekendPolicy = SideCalendarPolicy.UseOne(weekendCal, true, true, true);
        var weekdayFixings = fixings.Skip(1).Take(5).ToImmutableArray(); // Mar 2..Mar 6 (Mon..Fri)
        var weekdayProjs = projs.Skip(1).Take(5).ToImmutableArray();
        var carrySide = new FloatingSide(Id(902), PriceSettlementSelection.CurveTarget(R("idx")), outQ, new Quantity(one, qty.Key),
            weekFrom, weekTo, weekdayFixings, payAt, FloatingAveraging.CalendarDaysPrevious, weekdayProjs, FloatingSide.IndexedImplementation, weekendPolicy, new SwapObservationCalendar(weekendCal.Key, weekendCal.BusinessDays));
        var carryBuild = model.Build(snapshot, [.. weekdayProjs.Select(p => p.Market)]);
        var carryPv = (PaymentSideValuation)carrySide.PV(new SideValuationContext(carryBuild, new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted)));
        var carryRow = carryPv.Payments.Single();
        Require(carryRow.Applications.Length == 7 && carryRow.Resets.Length == 5 &&
            carryRow.Applications.Count(a => a.Application.PriceOrdinal == 4) == 3,
            "CalendarDaysPrevious over Mon..Sun must map Fri, Sat and Sun onto PriceOrdinal 4.");
        var fridayNum = 3000 + 5 * 37; // Mar 6 is d=5 in the March array
        var expectedFriReset = new Fraction(fridayNum * 3, 100 * 7);
        var actualFriReset = carryRow.Resets[4].CashContribution;
        Require(BigInteger.Parse(actualFriReset.Numerator, CultureInfo.InvariantCulture) == expectedFriReset.Numerator &&
            BigInteger.Parse(actualFriReset.Denominator, CultureInfo.InvariantCulture) == expectedFriReset.Denominator,
            "Multi-application reset bucket (Fri+Sat+Sun on PriceOrdinal 4) must equal 3/7 of Friday's price.");
        var expectedCarryTotal = new Fraction(0, 1);
        for (int i = 0; i < 5; i++)
        {
            var weight = i == 4 ? 3 : 1;
            expectedCarryTotal += new Fraction((3000 + (i + 1) * 37) * weight, 100 * 7);
        }
        Require(BigInteger.Parse(carryRow.CashAmount.Numerator, CultureInfo.InvariantCulture) == expectedCarryTotal.Numerator &&
            BigInteger.Parse(carryRow.CashAmount.Denominator, CultureInfo.InvariantCulture) == expectedCarryTotal.Denominator,
            "Multi-application SidePaymentCash.CashAmount must match independent Fraction oracle.");

        // FixedSide caching + RetainedPlan invalidation + record equality check
        var fixedCal = SideCalendarPolicy.UseOne(cal, true, false, true);
        var fixA = new FixedSide(Id(901), new UnitPrice(ExactDecimal.Parse("35"), PriceUnit.FromQuote(outQ)), new Quantity(one, qty.Key),
            from, to, payAt, FixedSide.Implementation, outQ, fixedCal);
        var fixCopy = fixA with { };
        var fixHash = fixA.GetHashCode();
        var fixSched = fixA.GenerateSchedule();
        Require(ReferenceEquals(fixSched, fixA.GenerateSchedule()), "Immutable FixedSide.GenerateSchedule must cache its SideSchedule.");
        Require(fixA == fixCopy && fixA.GetHashCode() == fixHash && fixA.GetHashCode() == fixCopy.GetHashCode(),
            "FixedSide schedule caching must not alter record equality or GetHashCode.");
        var fixDef = ScheduleDefinitionCompiler.Generate(fixA);
        var fixRetained = fixA with { RetainedSchedule = fixDef, RetainedPlan = new RetainedSideSchedule(fixA, fixDef) };
        Require(!ReferenceEquals(fixSched, fixRetained.GenerateSchedule()),
            "FixedSide with RetainedPlan must not return a stale cached SideSchedule.");
    }

    private static void CheckBooksDetailUnassessedParityAndAllocation()
    {
        var fixture = new BasisRiskFixture(months: 2);
        var instruments = fixture.Instruments;
        var positions = Enumerable.Range(0, 1000).Select(n =>
        {
            var inst = instruments[n % instruments.Length];
            var book = BasisRiskFixture.Id(10 + (n % 4));
            return new RiskPosition(BasisRiskFixture.Id(100000 + n), BasisRiskFixture.Id(200000 + n), book, inst.Id,
                new(ExactDecimal.Parse(n % 3 == 0 ? "-15" : "25"), inst.UnitQuantity.Specification),
                new(new Money(default, fixture.Currency), inst.UnitQuantity.Specification),
                new(default, fixture.Currency));
        }).ToImmutableArray();
        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted));
        var portfolio = new ValuationPortfolio(instruments, positions, setup);
        var declarations = portfolio.Declare(fixture.Snapshot);
        var market = fixture.Model.Build(fixture.Snapshot, [.. declarations.SelectMany(d => d.Dependencies).Distinct()]);

        var booksVal = portfolio.PV(market, declarations, detail: RiskDetail.Books);
        var holdingsVal = portfolio.PV(market, declarations, detail: RiskDetail.Holdings);

        Require(booksVal.Totals.SequenceEqual(holdingsVal.Totals), "Books and Holdings totals must match exactly.");
        Require(booksVal.UnassessedDays == holdingsVal.UnassessedDays, "Books and Holdings UnassessedDays must match.");
        Require(booksVal.PositionUnassessedDays.IsEmpty, "Books-mode PortfolioValue must not allocate per-position PositionUnassessedDays across all holdings.");
        Require(holdingsVal.PositionUnassessedDays.Length == positions.Length, "Holdings-mode PortfolioValue must retain per-position PositionUnassessedDays.");
        Require(booksVal.MissingAssessments(0).IsEmpty, "MissingAssessments must remain safe in Books mode.");

        // Also verify RiskEngine.Calculate produces identical book totals & risk in Books vs Holdings mode
        var bumps = fixture.Bumps.Take(3).ToImmutableArray();
        var booksRun = RiskEngine.Calculate(fixture.Model, fixture.Snapshot, portfolio, bumps, RiskEngine.NumericalPolicy, detail: RiskDetail.Books);
        var holdingsRun = RiskEngine.Calculate(fixture.Model, fixture.Snapshot, portfolio, bumps, RiskEngine.NumericalPolicy, detail: RiskDetail.Holdings);
        Require(booksRun.BaseValues.SequenceEqual(holdingsRun.BaseValues), "RiskEngine Books vs Holdings base totals mismatch.");
        for (int f = 0; f < bumps.Length; f++)
            Require(booksRun.Factors[f].Totals.SequenceEqual(holdingsRun.Factors[f].Totals), $"RiskEngine Books vs Holdings factor {f} totals mismatch.");
    }

    private static void CheckBooksDetailMultiCurrencyNonZeroUnassessedAndReuse()
    {
        Guid Id(int n) => new Guid(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 4);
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
        var mcUsd = new MarketContract(ckUsd, ContractKind.Forward, from, to, payAt, null);
        var mcEur = new MarketContract(ckEur, ContractKind.Forward, from, to, payAt, null);
        var skUsd = new SeriesKey(rev, Id(12));
        var skEur = new SeriesKey(rev, Id(13));
        var cUsd = new Curve(C("c_usd"), usdQ.Key, R("hub_us"), R("flat"), new(SettlementKind.Index, R("idx_us"), null), CurveRule.Direct, [ckUsd], [], ObservationRole.TraderMark, R("src"), null);
        var cEur = new Curve(C("c_eur"), eurQ.Key, R("hub_eu"), R("flat"), new(SettlementKind.Index, R("idx_eu"), null), CurveRule.Direct, [ckEur], [], ObservationRole.TraderMark, R("src"), null);
        var model = new CurveModel(rev, refRev, [qty], [usdQ, eurQ], [mcUsd, mcEur], [cUsd, cEur], [], [],
            [new(skUsd, ckUsd, usdQ.Key, null), new(skEur, ckEur, eurQ.Key, null)]);
        var snapshot = new MarketSnapshot(Id(20), rev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [
            new(new(skUsd, InputUse.Variable), new(new(rev.CatalogId, Id(21)), skUsd, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse("50"))),
            new(new(skEur, InputUse.Variable), new(new(rev.CatalogId, Id(22)), skEur, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse("60")))
        ]);

        var cal = new CalendarDefinition(R("cal"), new(2026, 1, 1), new(2027, 1, 1), 0, [], CalendarDefinition.Implementation);
        var calPolicy = SideCalendarPolicy.UseOne(cal, true, false, true);
        var reqUsd = new CurveRequest(C("c_usd"), ckUsd);
        var reqEur = new CurveRequest(C("c_eur"), ckEur);

        RetainedProgramSide MakeProgramSide(Guid sideId, QuoteSpecification quote)
        {
            var seed = new FixedSide(sideId, new UnitPrice(ExactDecimal.Parse("10"), PriceUnit.FromQuote(quote)),
                new Quantity(one, qty.Key), from, to, payAt, FixedSide.Implementation, quote, calPolicy);
            var program = BookedSideProgram.Compile(ScheduleDefinitionCompiler.Generate(seed));
            return RetainedProgramSide.Define(sideId, program, new Quantity(one, qty.Key), quote.Currency);
        }

        // 3 scopes: USD with 2 unassessed days, EUR with 3 unassessed days, USD with 0 unassessed days
        var instUsdMissing = new SyntheticUnassessedInstrument(Id(30), MakeProgramSide(Id(31), usdQ), reqUsd,
            [new(2026, 3, 1), new(2026, 3, 2)]);
        var instEurMissing = new SyntheticUnassessedInstrument(Id(32), MakeProgramSide(Id(33), eurQ), reqEur,
            [new(2026, 3, 1), new(2026, 3, 2), new(2026, 3, 3)]);
        var instUsdAssessed = new SyntheticUnassessedInstrument(Id(34), MakeProgramSide(Id(35), usdQ), reqUsd, []);

        var bookA = Id(40);
        var bookB = Id(41);
        RiskPosition Pos(int n, Guid book, Instrument inst, string amt) =>
            new(Id(500 + n), Id(600 + n), book, inst.Id, new(ExactDecimal.Parse(amt), qty.Key),
                new(new Money(default, inst.Currency), qty.Key), new(default, inst.Currency));

        // Book A: 3 positions on shared USD unassessed scope (net qty 0 across 3 holdings!), 2 on shared EUR unassessed scope
        // Book B: 2 positions on shared USD unassessed scope, 1 on assessed USD scope
        ImmutableArray<RiskPosition> positions = [
            Pos(0, bookA, instUsdMissing, "10"),
            Pos(1, bookA, instUsdMissing, "-4"),
            Pos(2, bookA, instUsdMissing, "-6"),
            Pos(3, bookA, instEurMissing, "5"),
            Pos(4, bookA, instEurMissing, "7"),
            Pos(5, bookB, instUsdMissing, "8"),
            Pos(6, bookB, instUsdMissing, "2"),
            Pos(7, bookB, instUsdAssessed, "3")
        ];
        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted));
        var portfolio = new ValuationPortfolio([instUsdMissing, instEurMissing, instUsdAssessed], positions, setup);
        var declarations = portfolio.Declare(snapshot);
        var baseMarket = model.Build(snapshot, [reqUsd, reqEur]);

        var booksVal = portfolio.PV(baseMarket, declarations, detail: RiskDetail.Books);
        var holdingsVal = portfolio.PV(baseMarket, declarations, detail: RiskDetail.Holdings);

        // Book A USD = 3*2 = 6 (even though net quantity is 0!), Book A EUR = 2*3 = 6, Book B USD = 2*2 + 1*0 = 4 => Total = 16
        Require(booksVal.UnassessedDays == 16 && booksVal.Incomplete, $"Expected 16 total UnassessedDays in Books mode; got {booksVal.UnassessedDays}.");
        Require(booksVal.UnassessedDays == holdingsVal.UnassessedDays, "Books and Holdings UnassessedDays must match for non-zero multi-currency shared scopes.");
        Require(booksVal.Totals.SequenceEqual(holdingsVal.Totals), "Books and Holdings multi-currency Totals (Value and UnassessedDays) must match exactly.");
        Require(booksVal.Totals.Single(t => t.BookId == bookA && t.Currency == usd).UnassessedDays == 6 &&
            booksVal.Totals.Single(t => t.BookId == bookA && t.Currency == eur).UnassessedDays == 6 &&
            booksVal.Totals.Single(t => t.BookId == bookB && t.Currency == usd).UnassessedDays == 4,
            "Per-(Book, Currency) UnassessedDays must equal sum(unitUnknown * positionCount).");
        Require(booksVal.PositionUnassessedDays.IsEmpty && holdingsVal.PositionUnassessedDays.SequenceEqual([2, 2, 2, 3, 3, 2, 2, 0]),
            "Books mode must omit PositionUnassessedDays while Holdings mode preserves exact per-position counts.");
        for (int i = 0; i < positions.Length; i++)
        {
            var bMissing = booksVal.MissingAssessments(i);
            var hMissing = holdingsVal.MissingAssessments(i);
            Require(bMissing.SequenceEqual(hMissing), $"Books and Holdings MissingAssessments({i}) must match.");
        }
        Require(booksVal.MissingAssessments(0).Length == 2 && booksVal.MissingAssessments(3).Length == 3 && booksVal.MissingAssessments(7).IsEmpty,
            "Books-mode MissingAssessments fallback must resolve unit-level missing days by scope.");

        // Scenario reuse: shift only USD curve so EUR scope is reused and USD scopes are reevaluated
        var usdFactor = model.QuoteFactors(snapshot).Single(f => f.Input.Series == skUsd);
        var shiftedMarket = model.WithShifts(baseMarket, [new(usdFactor.Input, usdFactor.Quote, usdFactor.Unit, ExactDecimal.Parse("5"), QuoteShift.Convention)]);
        var booksShifted = portfolio.PV(shiftedMarket, declarations, baseMarket, booksVal, detail: RiskDetail.Books);
        var holdingsShifted = portfolio.PV(shiftedMarket, declarations, detail: RiskDetail.Holdings);
        Require(booksShifted.UnitValuations == 2 && booksShifted.UnassessedDays == 16 &&
            booksShifted.Totals.SequenceEqual(holdingsShifted.Totals),
            "Books-mode scenario reuse must preserve exact Totals and UnassessedDays across affected and reused scopes.");
        for (int i = 0; i < positions.Length; i++)
            Require(booksShifted.MissingAssessments(i).SequenceEqual(holdingsShifted.MissingAssessments(i)),
                $"Books-mode scenario reuse MissingAssessments({i}) mismatch.");
    }

    private sealed record SyntheticUnassessedInstrument : SidedInstrument
    {
        private readonly RetainedProgramSide side;
        private readonly CurveRequest dependency;
        private readonly ImmutableArray<DateOnly> missingDays;
        public override ReferenceKey Currency => side.Currency;
        public override Quantity UnitQuantity => side.UnitQuantity;
        public override bool SupportsQuantityScaling => true;

        public SyntheticUnassessedInstrument(Guid id, RetainedProgramSide side, CurveRequest dependency, ImmutableArray<DateOnly> missingDays)
            : base(id, [new SideMembership(side, ExactDecimal.Parse("1"))])
        {
            this.side = side;
            this.dependency = dependency;
            this.missingDays = missingDays;
        }

        public override UnitPricingContract Declare(UnitValuationContext context) =>
            new(Id, "synthetic_unassessed_test_v1", [dependency], UnitQuantity.Specification, Currency) { Time = ValuationTimeDependency.Pinned };

        public override UnitValuation PV(UnitValuationContext context)
        {
            var sideCtx = context.SideContext();
            var price = context.Inputs.Price(dependency);
            var unitVal = ExactMoney.FromMoney(new Money(price.Value, Currency));
            var zero = ExactMoney.Zero(Currency);
            var rows = missingDays.Select((day, i) => new PhysicalLifecycleRow(
                0, i, day, day.AddDays(1), DeliveryState.Ended, SettlementState.Unassessed,
                null, zero, null, null, null, "reported")
            {
                ReportedQuantity = new ReportedDayQuantity(0, day, ReportedDayQuantity.Unassessed, null, []) { Reason = "missing_report" }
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
}
