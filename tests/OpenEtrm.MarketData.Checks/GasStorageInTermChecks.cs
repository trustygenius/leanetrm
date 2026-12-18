using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Temporal;

// Independent domain verification for D602 started-term commercial gas storage slicing,
// actuals admission, fail-closed breach checks, and bit-for-bit parity with fresh remaining-term
// deterministic and stochastic contracts (1F DP, 2F LSMC, Rolling Intrinsic CSO).
internal static class GasStorageInTermChecks
{
    internal static int Run()
    {
        var passed = 0;
        void Check(string name, Action action) { action(); passed++; Console.WriteLine("PASS gas storage in-term: " + name); }
        void Reject(string code, Action action)
        {
            try { action(); }
            catch (MarketDataException ex) when (ex.Code == code) { return; }
            catch (MarketDataException ex) { throw new Exception($"Expected '{code}', got '{ex.Code}': {ex.Message}"); }
            throw new Exception("Expected MarketDataException " + code);
        }
        void Equal(string actual, string expected, string context)
        {
            if (actual != expected) throw new Exception($"{context}: expected {expected}, got {actual}");
        }

        var f = new Fixture();
        var unit = f.R("gas_quantity");
        var quote = f.Quotes[0];
        var curve = new CurveKey(f.Revision, "storage_gas");
        var payment = new PaymentRule(
            PaymentFrequency.Monthly, PaymentDateRule.DaysAfterPeriodEnd, 20, null,
            PaymentDayBasis.CalendarDays, null, DateRoll.Unadjusted, null, PaymentRule.Implementation);
        Quantity Q(string v) => new(ExactDecimal.Parse(v), unit);
        ExactDecimal D(string v) => ExactDecimal.Parse(v);

        var febMonth = new DateOnly(2041, 2, 1);
        var marMonth = new DateOnly(2041, 3, 1);
        var feb20Close = Fixture.Utc("2041-02-20T16:00:00Z");
        var mar1Close = Fixture.Utc("2041-03-01T16:00:00Z");
        var source = f.R("synthetic_source");

        var febCid = new ContractKey(f.Revision, Guid.NewGuid());
        var marCid = new ContractKey(f.Revision, Guid.NewGuid());
        var febSid = new SeriesKey(f.Revision, Guid.NewGuid());
        var marSid = new SeriesKey(f.Revision, Guid.NewGuid());
        // Feb trades as BalMo through Feb 28; Mar trades as prompt through Feb 24 (live on Feb 20) and BalMo through Mar 31.
        var contracts = ImmutableArray.Create(
            new MarketContract(febCid, ContractKind.Forward, febMonth, marMonth, Fixture.Utc("2041-02-28T18:00:00Z"), null),
            new MarketContract(marCid, ContractKind.Forward, marMonth, new DateOnly(2041, 4, 1), Fixture.Utc("2041-03-31T18:00:00Z"), null));
        var series = ImmutableArray.Create(
            new MarketSeries(febSid, febCid, quote.Key, null),
            new MarketSeries(marSid, marCid, quote.Key, null));
        var observations = ImmutableArray.Create(
            new SelectedObservation(new(febSid, InputUse.Variable), new MarketObservation(new(f.Revision.CatalogId, Guid.NewGuid()), febSid, source, ObservationRole.TraderMark, PublicationState.Final, feb20Close, D("3.10"))),
            new SelectedObservation(new(marSid, InputUse.Variable), new MarketObservation(new(f.Revision.CatalogId, Guid.NewGuid()), marSid, source, ObservationRole.TraderMark, PublicationState.Final, feb20Close, D("3.65"))));
        var curveDef = new Curve(curve, quote.Key, f.R("synthetic_node"), f.R("synthetic_all_hours"),
            new(SettlementKind.Index, f.R("storage_gas_index"), null), CurveRule.Direct, [febCid, marCid], [], ObservationRole.TraderMark, source, null);
        var model = new CurveModel(f.Revision, f.Reference, f.Quantities, f.Quotes, contracts, [curveDef], [], [], series);
        var feb20Snapshot = new MarketSnapshot(Guid.NewGuid(), f.Revision, feb20Close, feb20Close, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, observations)
            .WithKnowledge(Guid.NewGuid(), feb20Close);
        var mar1Observations = ImmutableArray.Create(
            new SelectedObservation(new(marSid, InputUse.Variable), new MarketObservation(new(f.Revision.CatalogId, Guid.NewGuid()), marSid, source, ObservationRole.TraderMark, PublicationState.Final, mar1Close, D("3.65"))));
        var mar1Snapshot = new MarketSnapshot(Guid.NewGuid(), f.Revision, mar1Close, mar1Close, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, mar1Observations)
            .WithKnowledge(Guid.NewGuid(), mar1Close);
        var febReq = new CurveRequest(curve, febCid);
        var marReq = new CurveRequest(curve, marCid);

        // Two-band ratchet contract: capacity 100,000; Band 1 [0,50000) inj 5000 / wdr 3000; Band 2 [50000,100000] inj 2500 / wdr 6000.
        // Asymmetric in-kind fuel: 2% injection, 0.8% withdrawal.
        var entitlement = new GasStorageEntitlement(
            f.Revision, "synthetic_in_term_cavern", unit, Q("0"), Q("100000"),
            [new(Q("0"), Q("50000"), Q("5000"), Q("3000")), new(Q("50000"), Q("100000"), Q("2500"), Q("6000"))],
            D("0.02"), D("0.008"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var charges = new GasStorageCharges(new(D("0.015"), quote), new(D("0.020"), quote), new(D("0.015"), quote));
        var terminal = new GasStorageTerminal(Q("25000"), Q("25000"));

        // 59 gas days: Feb 1..28 (28 days) + Mar 1..31 (31 days), 2041 UTC gas days.
        var startAt = Fixture.Utc("2041-02-01T00:00:00Z");
        var days = Enumerable.Range(0, 59).Select(i =>
        {
            var d = febMonth.AddDays(i);
            var month = new DateOnly(d.Year, d.Month, 1);
            var req = d.Month == 2 ? febReq : marReq;
            return new GasStorageContractDay(new(startAt.AddDays(i), startAt.AddDays(i + 1), d, 0, 0, 1), month, month.AddMonths(1), req, req);
        }).ToImmutableArray();
        var opening = new GasStorageState(startAt, ExactQuantity.FromQuantity(Q("25000")));

        // Valid pre-term plan: inject 5000 on Feb 1 (+4900 -> 29900), idle Feb 2..Mar 1, withdraw 2430.4 on Mar 2..3 (-2450 each -> 25000).
        var activePlan = days.Select((d, i) => i switch
        {
            0 => new GasStorageDay(d.GasDay, Q("5000"), Q("0")),
            29 => new GasStorageDay(d.GasDay, Q("0"), Q("2430.4")),
            30 => new GasStorageDay(d.GasDay, Q("0"), Q("2430.4")),
            _ => new GasStorageDay(d.GasDay, Q("0"), Q("0")),
        }).ToImmutableArray();
        _ = GasStoragePlans.Evaluate(entitlement, opening, terminal, activePlan, GasStoragePlans.Implementation);

        // Actuals for completed Feb 1..28 (28 days): trader injected 5000 on Feb 1, 2, 3 (+14700 -> 39700), idle Feb 4..28.
        var actualDaysBuilder = ImmutableArray.CreateBuilder<GasStorageActualDay>(28);
        var inv = opening.Inventory;
        for (var i = 0; i < 28; i++)
        {
            var inj = i < 3 ? Q("5000") : Q("0");
            var wdr = Q("0");
            var closing = GasStorageInTerm.ComputeFlowClosing(entitlement, inv, new(days[i].GasDay, inj, wdr));
            actualDaysBuilder.Add(new(days[i].GasDay, inj, wdr, closing));
            inv = closing;
        }
        var actualClosingFeb = inv; // 39700
        Equal(actualClosingFeb.ToExactString(), "39700", "Feb closing inventory");
        var actualsId = Guid.Parse("a0000000-0000-0000-0000-000000000001");
        var actuals = new GasStorageActualsRecord(actualsId, 1, opening.Inventory, actualDaysBuilder.ToImmutable());

        // Plan adjusted for remaining days (Mar 2..Mar 31) starting from 39700 -> 25000 (6 days * 2430.4 withdrawal).
        var inTermPlan = days.Select((d, i) => i switch
        {
            0 or 1 or 2 => new GasStorageDay(d.GasDay, Q("5000"), Q("0")),
            >= 29 and <= 34 => new GasStorageDay(d.GasDay, Q("0"), Q("2430.4")),
            _ => new GasStorageDay(d.GasDay, Q("0"), Q("0")),
        }).ToImmutableArray();

        Check("pre-term valuation returns original contract unchanged", () =>
        {
            var preAt = Fixture.Utc("2041-01-15T16:00:00Z");
            var sliced = GasStorageInTerm.Slice(entitlement, opening, terminal, days, preAt, actuals: null, activePlan);
            if (sliced.Started || sliced.Matured || sliced.CompletedDayCount != 0 || sliced.InProgressDayCount != 0 ||
                sliced.RemainingDays.Length != days.Length || sliced.RemainingOpening != opening)
                throw new Exception("Pre-term slice mutated the contract.");
        });

        Check("started-term without complete actuals refuses fail-closed", () =>
        {
            Reject("gas_storage_actuals_missing", () =>
                GasStorageInTerm.Slice(entitlement, opening, terminal, days, mar1Close, actuals: null, inTermPlan));
            var shortActuals = actuals with { Days = actuals.Days.RemoveAt(27) };
            Reject("gas_storage_actuals_missing", () =>
                GasStorageInTerm.Slice(entitlement, opening, terminal, days, mar1Close, shortActuals, inTermPlan));
        });

        Check("started-term with breached actuals refuses fail-closed", () =>
        {
            var wrongOpening = actuals with { Opening = ExactQuantity.FromQuantity(Q("24000")) };
            Reject("gas_storage_actuals_breach", () =>
                GasStorageInTerm.Slice(entitlement, opening, terminal, days, mar1Close, wrongOpening, inTermPlan));
            var wrongClose = actuals with
            {
                Days = actuals.Days.SetItem(0, actuals.Days[0] with { Closing = ExactQuantity.FromQuantity(Q("30000")) })
            };
            Reject("gas_storage_actuals_breach", () =>
                GasStorageInTerm.Slice(entitlement, opening, terminal, days, mar1Close, wrongClose, inTermPlan));
        });

        Check("mid-day valuation refuses when actual inventory makes in-progress day plan flow inadmissible", () =>
        {
            // On Mar 1 (index 28), inventory is 39700 (Band 1: max withdrawal 3000). A plan withdrawing 4000 on Mar 1 must refuse.
            var badMar1Plan = inTermPlan.SetItem(28, new GasStorageDay(days[28].GasDay, Q("0"), Q("4000")));
            Reject("gas_storage_in_term_plan_breach", () =>
                GasStorageInTerm.Slice(entitlement, opening, terminal, days, mar1Close, actuals, badMar1Plan));
            // Mid-day without any active plan must refuse fail-closed (no silent zero-flow guess).
            Reject("gas_storage_plan", () =>
                GasStorageInTerm.Slice(entitlement, opening, terminal, days, mar1Close, actuals, activePlan: null));
        });

        Check("first gas day locks Day 0 without actuals, exact gas-day start treats new day as in-progress, and rational withdrawal locks exact inventory", () =>
        {
            // During Gas Day 0 (Feb 1, 12:00 UTC): 0 completed days -> no actuals required; Day 0 (+5000 inj, 2% fuel) locks +4900 -> 29900.
            var day0At = Fixture.Utc("2041-02-01T12:00:00Z");
            var day0Slice = GasStorageInTerm.Slice(entitlement, opening, terminal, days, day0At, actuals: null, activePlan);
            if (!day0Slice.Started || day0Slice.Matured || day0Slice.CompletedDayCount != 0 ||
                day0Slice.InProgressDayCount != 1 || day0Slice.RemainingDays.Length != 58 ||
                day0Slice.RemainingOpening.Inventory.ToExactString() != "29900" ||
                day0Slice.RemainingOpening.At != Fixture.Utc("2041-02-02T00:00:00Z"))
                throw new Exception("Day 0 slice did not lock Day 0 flow cleanly without requiring actuals.");

            // Exact start of Mar 1 (2041-03-01T00:00:00Z): Feb 1..28 completed (28), Mar 1 in progress (1).
            var mar1Boundary = Fixture.Utc("2041-03-01T00:00:00Z");
            Reject("gas_storage_plan", () =>
                GasStorageInTerm.Slice(entitlement, opening, terminal, days, mar1Boundary, actuals, activePlan: null));

            var mar1WithdrawPlan = inTermPlan.SetItem(28, new GasStorageDay(days[28].GasDay, Q("0"), Q("2430.4")));
            var midWithdrawSlice = GasStorageInTerm.Slice(entitlement, opening, terminal, days, mar1Boundary, actuals, mar1WithdrawPlan);
            // 39700 - 2430.4 / (1 - 0.008) = 39700 - 2450 = 37250 exactly.
            if (midWithdrawSlice.CompletedDayCount != 28 || midWithdrawSlice.InProgressDayCount != 1 ||
                midWithdrawSlice.RemainingDays.Length != 30 ||
                midWithdrawSlice.RemainingOpening.At != Fixture.Utc("2041-03-02T00:00:00Z"))
                throw new Exception("Mar 1 boundary slice did not advance opening to Mar 2.");
            Equal(midWithdrawSlice.RemainingOpening.Inventory.ToExactString(), "37250", "Mid-day rational withdrawal closing");
        });

        var discounting = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
        var id = Guid.Parse("b0000000-0000-0000-0000-000000000001");
        var tradeId = Guid.Parse("c0000000-0000-0000-0000-000000000001");
        var bookId = Guid.Parse("d0000000-0000-0000-0000-000000000001");
        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, discounting);
        ExactMoney PriceDet(Instrument inst, MarketSnapshot snap)
        {
            var portfolio = ValuationPortfolio.FromTrades([new Trade(tradeId, bookId, [new TradeInstrument(id, inst, inst.UnitQuantity)])], setup);
            var deps = portfolio.Declare(snap).SelectMany(c => c.Dependencies).Distinct().ToImmutableArray();
            var build = model.Build(snap, deps);
            var prep = RiskEngine.PrepareConnected(build.Connected, build.PricingBindings, [portfolio], build);
            return RiskEngine.CalculateExact(prep, [], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings).Groups.Single().BasePositions.Single().Value;
        }

        Check("mid-term BalMo-to-prompt slice matches an independent fresh remaining-term contract bit-for-bit across intrinsic, 1F DP, 2F LSMC and CSO", () =>
        {
            // Mid-February (Feb 20, 16:00 UTC): 19 completed Feb actual days, Feb 20 in progress, 39 forward days across Feb BalMo + Mar Prompt.
            var feb19Actuals = actuals with { Days = actuals.Days.AsSpan(0, 19).ToImmutableArray() };
            var sliced = GasStorageInTerm.Slice(entitlement, opening, terminal, days, feb20Close, feb19Actuals, inTermPlan);
            if (!sliced.Started || sliced.Matured || sliced.CompletedDayCount != 19 || sliced.InProgressDayCount != 1 ||
                sliced.RemainingDays.Length != 39 || sliced.RemainingOpening.Inventory.ToExactString() != "39700" ||
                sliced.RemainingOpening.At != Fixture.Utc("2041-02-21T00:00:00Z"))
                throw new Exception($"Unexpected slice geometry: completed={sliced.CompletedDayCount}, inProg={sliced.InProgressDayCount}, rem={sliced.RemainingDays.Length}, open={sliced.RemainingOpening.Inventory.ToExactString()}");

            var targetId = CurveVolatilityTermStructures.TargetId(curve);
            var febVol = new VolatilityInput(Guid.NewGuid(), "0.52", VolatilityInput.Annualized)
            {
                SurfaceId = targetId,
                BucketMonth = febMonth,
                SourceKind = VolatilityInput.CurveTermStructureSource,
            };
            var marVol = new VolatilityInput(Guid.NewGuid(), "0.45", VolatilityInput.Annualized)
            {
                SurfaceId = targetId,
                BucketMonth = marMonth,
                SourceKind = VolatilityInput.CurveTermStructureSource,
            };
            var marks = new GasStorageExtrinsicMarks(
                [new(curve, febMonth, febVol), new(curve, marMonth, marVol)],
                [], ExerciseMarks.HeldLogReturn);

            var freshOpening = new GasStorageState(Fixture.Utc("2041-02-21T00:00:00Z"), actualClosingFeb);
            var freshDays = days.Skip(20).ToImmutableArray();
            var freshPlan = inTermPlan.Skip(20).ToImmutableArray();

            // 1. Deterministic plan PV parity through RiskEngine
            var slicedDet = GasStorageInstrument.Compose(id, entitlement, sliced.RemainingOpening, terminal, quote, payment, charges, sliced.RemainingDays, sliced.RemainingPlan!.Value);
            var freshDet = GasStorageInstrument.Compose(id, entitlement, freshOpening, terminal, quote, payment, charges, freshDays, freshPlan);
            Equal(PriceDet(slicedDet, feb20Snapshot).ToExactString(), PriceDet(freshDet, feb20Snapshot).ToExactString(), "Deterministic remaining PV");

            // 2. Intrinsic range-search proposal parity (BalMo Feb + Prompt Mar)
            var remPrices = sliced.RemainingDays.Select(d => d.GasDay.OperatingDate.Month == 2
                ? new GasStorageDayPrice(d.GasDay, D("3.115"), D("3.080"))
                : new GasStorageDayPrice(d.GasDay, D("3.665"), D("3.630"))).ToImmutableArray();
            var slicedProp = GasStoragePlanProposals.Propose(entitlement, sliced.RemainingOpening, terminal, remPrices, Q("2450"), GasStoragePlanProposals.RangeImplementation);
            var freshProp = GasStoragePlanProposals.Propose(entitlement, freshOpening, terminal, remPrices, Q("2450"), GasStoragePlanProposals.RangeImplementation);
            Equal(slicedProp.ObjectiveText, freshProp.ObjectiveText, "Range search objective");

            // 3. Extrinsic parity across 1F DP, 2F LSMC, and Rolling Intrinsic CSO (with real BalMo-vs-Prompt spread!)
            var step = D("2450");
            var policies = new GasStorageExtrinsicPolicy[]
            {
                GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(step, D("2.5"))),
                GasStorageExtrinsicPolicy.ForTwoFactorLsmc(new GasStorageTwoFactorLsmcParameters(step, D("2.5"), D("0.7"), D("0.3"), D("0.2"), 64, 42L, 2)),
                GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
                    step, GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExponentialDecay, D("1.5"), null, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity)),
            };
            foreach (var pol in policies)
            {
                var slicedExt = GasStorageExtrinsicInstrument.Compose(id, entitlement, sliced.RemainingOpening, terminal, quote, payment, charges, sliced.RemainingDays, pol, marks);
                var freshExt = GasStorageExtrinsicInstrument.Compose(id, entitlement, freshOpening, terminal, quote, payment, charges, freshDays, pol, marks);
                var buildA = model.Build(feb20Snapshot, slicedExt.DependenciesAt(feb20Snapshot));
                var buildB = model.Build(feb20Snapshot, freshExt.DependenciesAt(feb20Snapshot));
                var a = slicedExt.EvaluateDetail(buildA, discounting);
                var b = freshExt.EvaluateDetail(buildB, discounting);
                Equal(a.TotalPresentValue.ToExactString(), b.TotalPresentValue.ToExactString(), pol.Model + " TotalPresentValue");
                Equal(a.IntrinsicPresentValue.ToExactString(), b.IntrinsicPresentValue.ToExactString(), pol.Model + " IntrinsicPresentValue");
                Equal(a.ExtrinsicValue.ToExactString(), b.ExtrinsicValue.ToExactString(), pol.Model + " ExtrinsicValue");
                Equal(a.CapacityChargePresentValue.ToExactString(), b.CapacityChargePresentValue.ToExactString(), pol.Model + " CapacityChargePresentValue");
            }

            // 4. D603 month-boundary capacity handoff:
            //    - On Feb 28 12:00 UTC (final day of Feb still in progress): Feb is NOT yet settleable in D600,
            //      so UncompletedDays retains Feb and CapacityChargePresentValue stays -3000 (2 months)!
            var feb28Mid = Fixture.Utc("2041-02-28T12:00:00Z");
            var feb27Actuals = actuals with { Days = actuals.Days.AsSpan(0, 27).ToImmutableArray() };
            var feb28Slice = GasStorageInTerm.Slice(entitlement, opening, terminal, days, feb28Mid, feb27Actuals, inTermPlan);
            if (feb28Slice.CompletedDayCount != 27 || feb28Slice.InProgressDayCount != 1 || feb28Slice.RemainingDays.Length != 31)
                throw new Exception("Unexpected Feb 28 mid-day slice geometry.");
            var feb28Marks = new GasStorageExtrinsicMarks([new(curve, marMonth, marVol)], [], ExerciseMarks.HeldLogReturn);
            var feb28Snap = new MarketSnapshot(Guid.NewGuid(), f.Revision, feb28Mid, feb28Mid, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, observations)
                .WithKnowledge(Guid.NewGuid(), feb28Mid);
            var feb28Ext = GasStorageExtrinsicInstrument.Compose(id, entitlement, feb28Slice.RemainingOpening, terminal, quote, payment, charges, feb28Slice.RemainingDays, policies[0], feb28Marks, feb28Slice.UncompletedDays);
            var feb28Build = model.Build(feb28Snap, feb28Ext.DependenciesAt(feb28Snap));
            var feb28Detail = feb28Ext.EvaluateDetail(feb28Build, discounting);
            Equal(feb28Detail.CapacityChargePresentValue.ToExactString(), "-3000", "Feb 28 mid-day retains Feb capacity charge until month completes");

            //    - On Mar 1 (after Feb completes): only March remains in UncompletedDays — Feb capacity leaves forward PV!
            var marSlice = GasStorageInTerm.Slice(entitlement, opening, terminal, days, mar1Close, actuals, inTermPlan);
            if (marSlice.CompletedDayCount != 28 || marSlice.InProgressDayCount != 1 || marSlice.RemainingDays.Length != 30)
                throw new Exception("Unexpected Mar 1 slice geometry.");
            var marMarks = new GasStorageExtrinsicMarks([new(curve, marMonth, marVol)], [], ExerciseMarks.HeldLogReturn);
            var marExt = GasStorageExtrinsicInstrument.Compose(id, entitlement, marSlice.RemainingOpening, terminal, quote, payment, charges, marSlice.RemainingDays, policies[0], marMarks, marSlice.UncompletedDays);
            var marBuild = model.Build(mar1Snapshot, marExt.DependenciesAt(mar1Snapshot));
            var marDetail = marExt.EvaluateDetail(marBuild, discounting);
            // 1 remaining month (March) * 100,000 * 0.015 = -1,500 (whereas Feb 28 still carried 2 months = -3,000).
            Equal(marDetail.CapacityChargePresentValue.ToExactString(), "-1500", "Mar 1 capacity handoff drops completed Feb");
            var marDet = GasStorageInstrument.Compose(id, entitlement, marSlice.RemainingOpening, terminal, quote, payment, charges, marSlice.RemainingDays, marSlice.RemainingPlan!.Value, marSlice.UncompletedDays);
            _ = PriceDet(marDet, mar1Snapshot); // Must succeed without any Feb observation!
        });

        Check("final gas day distinguishes HasForwardDays=false from Matured=true, rejects trailing future actuals and bad grids, and projects CSO explicit correlation matrices", () =>
        {
            // trailing uncompleted actuals (28 days passed at Feb 20 when only 19 completed) must refuse!
            Reject("gas_storage_actuals_breach", () =>
                GasStorageInTerm.Slice(entitlement, opening, terminal, days, feb20Close, actuals, inTermPlan));
            // Non-contiguous grid must refuse with gas_storage_grid!
            var badGrid = ImmutableArray.Create(days[0], days[2]);
            Reject("gas_storage_grid", () =>
                GasStorageInTerm.Slice(entitlement, opening, terminal, badGrid, Fixture.Utc("2041-01-15T00:00:00Z"), null, null));

            // final gas day in progress (Mar 31 12:00 UTC) has Matured=false and HasForwardDays=false!
            var mar31Mid = Fixture.Utc("2041-03-31T12:00:00Z");
            var fiftyEightActualsBuilder = ImmutableArray.CreateBuilder<GasStorageActualDay>(58);
            var cur = opening.Inventory;
            for (var i = 0; i < 58; i++)
            {
                var flow = inTermPlan[i];
                var closing = GasStorageInTerm.ComputeFlowClosing(entitlement, cur, flow);
                fiftyEightActualsBuilder.Add(new(days[i].GasDay, flow.Injection, flow.Withdrawal, closing));
                cur = closing;
            }
            var act58 = new GasStorageActualsRecord(actualsId, 2, opening.Inventory, fiftyEightActualsBuilder.ToImmutable());
            var finalDaySlice = GasStorageInTerm.Slice(entitlement, opening, terminal, days, mar31Mid, act58, inTermPlan);
            if (!finalDaySlice.Started || finalDaySlice.Matured || finalDaySlice.HasForwardDays ||
                finalDaySlice.CompletedDayCount != 58 || finalDaySlice.InProgressDayCount != 1 || finalDaySlice.UncompletedDays.Length != 1)
                throw new Exception("Final gas day must have Matured=false, HasForwardDays=false, and retain the uncompleted day for capacity.");

            var finalSnapshot = new MarketSnapshot(Guid.NewGuid(), f.Revision, mar31Mid, mar31Mid,
                InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, []).WithKnowledge(Guid.NewGuid(), mar31Mid);
            var capacityOnly = GasStorageInstrument.Compose(id, entitlement, finalDaySlice.RemainingOpening, terminal,
                quote, payment, charges, finalDaySlice.RemainingDays, finalDaySlice.RemainingPlan!.Value, finalDaySlice.UncompletedDays);
            Equal(PriceDet(capacityOnly, finalSnapshot).ToExactString(), "-1500", "The final locked day retains capacity without forward marks");

            // CSO explicit_matrix_v1 projects 3-month (Feb-Apr) policy onto remaining (Mar-Apr) principal submatrix cleanly.
            var aprMonth = new DateOnly(2041, 4, 1);
            var aprDays = days.Add(new GasStorageContractDay(
                new(Fixture.Utc("2041-04-01T00:00:00Z"), Fixture.Utc("2041-04-02T00:00:00Z"), aprMonth, 0, 0, 1),
                aprMonth, new DateOnly(2041, 5, 1), marReq, marReq));
            var remMarApr = aprDays.Skip(28).ToImmutableArray();
            var cso3Month = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
                D("2450"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExplicitMatrix, null,
                [new(febMonth, marMonth, D("0.85")), new(febMonth, aprMonth, D("0.70")), new(marMonth, aprMonth, D("0.90"))],
                GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity));
            var projected = GasStorageInTerm.ProjectPolicyForRemainingTerm(aprDays, remMarApr, cso3Month);
            var pairs = projected.RollingIntrinsicCso!.PairCorrelations!.Value;
            if (pairs.Length != 1 || pairs[0].FirstMonth != marMonth || pairs[0].SecondMonth != aprMonth || pairs[0].Correlation != D("0.90"))
                throw new Exception("Expected projected CSO explicit matrix to retain only (Mar, Apr) = 0.90.");
            // Removing February would conceal missing entries or a negative determinant.
            var fullMatrix = cso3Month.RollingIntrinsicCso!;
            var incomplete = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(fullMatrix with { PairCorrelations = pairs });
            Reject("gas_storage_extrinsic_correlation", () =>
                GasStorageInTerm.ProjectPolicyForRemainingTerm(aprDays, remMarApr, incomplete));
            var indefinite = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(fullMatrix with
            {
                PairCorrelations = [new(febMonth, marMonth, D("0.9")), new(febMonth, aprMonth, D("-0.9")), new(marMonth, aprMonth, D("0.9"))]
            });
            Reject("gas_storage_extrinsic_correlation", () =>
                GasStorageInTerm.ProjectPolicyForRemainingTerm(aprDays, remMarApr, indefinite));

            var badMonthCso = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
                D("2450"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExplicitMatrix, null,
                [new(febMonth, new DateOnly(2041, 6, 1), D("0.50"))],
                GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity));
            Reject("gas_storage_extrinsic_correlation", () =>
                GasStorageInTerm.ProjectPolicyForRemainingTerm(aprDays, remMarApr, badMonthCso));
        });

        Check("matured contract with complete actuals returns Matured=true and refuses missing final days", () =>
        {
            var postTerm = Fixture.Utc("2041-04-01T16:00:00Z");
            Reject("gas_storage_actuals_missing", () =>
                GasStorageInTerm.Slice(entitlement, opening, terminal, days, postTerm, actuals, inTermPlan));

            var allActuals = ImmutableArray.CreateBuilder<GasStorageActualDay>(59);
            var cur = opening.Inventory;
            for (var i = 0; i < 59; i++)
            {
                var flow = inTermPlan[i];
                var closing = GasStorageInTerm.ComputeFlowClosing(entitlement, cur, flow);
                allActuals.Add(new(days[i].GasDay, flow.Injection, flow.Withdrawal, closing));
                cur = closing;
            }
            var fullActuals = new GasStorageActualsRecord(actualsId, 2, opening.Inventory, allActuals.ToImmutable());
            var matured = GasStorageInTerm.Slice(entitlement, opening, terminal, days, postTerm, fullActuals, activePlan: null);
            if (!matured.Started || !matured.Matured || !matured.RemainingDays.IsEmpty || matured.CompletedDayCount != 59 || matured.InProgressDayCount != 0)
                throw new Exception("Expected Matured=true with 0 remaining forward days.");
        });

        return passed;
    }
}
