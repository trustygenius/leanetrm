using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

internal static class SwapLifecycleScheduleInspectionChecks
{
    private static DateTimeOffset Utc(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    private sealed class KeyedDiscounting(IReadOnlyDictionary<DateOnly, ExactDecimal> byPaymentDate, DiscountFactorSource source) : ISideDiscounting
    {
        public ImmutableArray<SidePaymentFactor> Resolve(ImmutableArray<SidePaymentKey> payments, MarketSnapshot snapshot) =>
            [..payments.Select(p =>
            {
                var date = PaymentDatePolicy.Date(p.PaymentAt);
                if (!byPaymentDate.TryGetValue(date, out var df))
                    throw new MarketDataException("side_payment_factors", $"No synthetic discount factor for {date:yyyy-MM-dd}.");
                return new SidePaymentFactor(p, df, snapshot, source);
            })];
    }

    private sealed class PaymentKeyDiscounting(IReadOnlyDictionary<SidePaymentKey, ExactDecimal> byKey) : ISideDiscounting
    {
        public ImmutableArray<SidePaymentFactor> Resolve(ImmutableArray<SidePaymentKey> payments, MarketSnapshot snapshot) =>
            [..payments.Select(p =>
            {
                if (!byKey.TryGetValue(p, out var df))
                    throw new MarketDataException("side_payment_factors", $"No synthetic discount factor for key {p.SideId}:{p.PaymentAt:O}.");
                return new SidePaymentFactor(p, df, snapshot, DiscountFactorSource.Explicit);
            })];
    }

    public static int Run()
    {
        var count = 0;
        void Check(string name, Action work) { work(); count++; Console.WriteLine("PASS swap lifecycle schedule inspection: " + name); }

        // 1. Multi-period discounted scheduled swap mirroring the 3-month, 2-side (6-row) lifecycle QA scenario:
        //    Month 0 (Jan 2041): Ended, fixed determined & paid (-400), floating determined with frozen actual (325) & part-paid (125) overdue (200).
        //    Month 1 (Feb 2041): InProgress, undetermined, future payment discounted at 0.95.
        //    Month 2 (Mar 2041): Scheduled, undetermined, future payment discounted at 0.90.
        Check("3-month discounted scheduled swap exposes all 6 rows with exact PV parity, totals, pivot and calculation", () =>
        {
            var f = new CommodityLookupFixture(3, monthly: true);
            var m0 = f.Swap(monthly: true, monthOrdinal: 0);
            var m1 = f.Swap(monthly: true, monthOrdinal: 1);
            var m2 = f.Swap(monthly: true, monthOrdinal: 2);
            var one = ExactDecimal.Parse("1");
            ImmutableArray<ExactRatio> thirds = [new(1, 3), new(1, 3), new(1, 3)];
            var fixedSide = WholeTermSideFixtures.Fixed([m0.Fixed, m1.Fixed, m2.Fixed], f.Quote, thirds);
            var floatingSide = WholeTermSideFixtures.Floating([m0.Floating, m1.Floating, m2.Floating], thirds);
            var swap = new ScheduledFinancialSwap(Guid.NewGuid(),
                [new(fixedSide, ExactDecimal.Parse("-1"), ExactRatio.One), new(floatingSide, one, ExactRatio.One)],
                true, ScheduledFinancialSwap.Implementation);
            var fixedPayments = fixedSide.GenerateDatedSchedule().Payments;
            var floatPayments = floatingSide.GenerateDatedSchedule().Payments;
            var asOf = new DateTimeOffset(2041, 2, 11, 22, 0, 0, TimeSpan.Zero); // After Jan payment (2041-02-03), inside Feb delivery
            // Month 1 (Feb 2041) has bidweek fixing on 2041-01-31T12:00Z -> published Actual (price 49); Month 2 (Mar 2041) remains Projected (3.252).
            var febActual = f.Actual(1 - (3 - 31));
            var snapshot = f.Snapshot with { Id = Guid.NewGuid(), ValuationAt = asOf, MarketCutoff = asOf, Selections = f.Snapshot.Selections.Add(febActual) };
            var knownSnapshot = snapshot.WithKnowledge(Guid.NewGuid(), asOf);
            var trade = Guid.NewGuid();
            var binding = Guid.NewGuid();
            var quantity = new Quantity(ExactDecimal.Parse("300"), swap.UnitQuantity.Specification);
            var zero = ExactMoney.Parse("0", swap.Currency);
            var completions = swap.Sides.SelectMany((m, slot) => ((SidePaymentSchedule)m.Side.GenerateSchedule()).Payments
                .Select(p => new SwapPeriodCompletion(slot, p.DeliveryFrom, p.DeliveryTo, Utc(p.DeliveryTo), "date_only_utc_v1"))).ToImmutableArray();
            var fixedJanDet = new SettlementContribution(Guid.NewGuid(), 0, fixedPayments[0].DeliveryFrom, fixedPayments[0].DeliveryTo,
                1, fixedPayments[0].PaymentAt, ExactMoney.Parse("-400", swap.Currency), ExactMoney.Parse("-400", swap.Currency));
            var floatJanDet = new SettlementContribution(Guid.NewGuid(), 1, floatPayments[0].DeliveryFrom, floatPayments[0].DeliveryTo,
                1, floatPayments[0].PaymentAt, ExactMoney.Parse("325", swap.Currency), ExactMoney.Parse("125", swap.Currency));
            var inputs = new SwapSettlementInputs(trade, binding, quantity, [fixedJanDet, floatJanDet],
                ExactMoney.Parse("-275", swap.Currency), zero, completions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var discounting = new KeyedDiscounting(new Dictionary<DateOnly, ExactDecimal>
            {
                [PaymentDatePolicy.Date(fixedPayments[1].PaymentAt)] = ExactDecimal.Parse("0.95"),
                [PaymentDatePolicy.Date(fixedPayments[2].PaymentAt)] = ExactDecimal.Parse("0.9")
            }, DiscountFactorSource.Explicit);
            var market = f.Model.Build(knownSnapshot, swap.DependenciesAt(knownSnapshot));
            var context = new SideValuationContext(market, discounting);
            var lifecycle = inputs.Evaluate(swap, context);
            var frozenObs = new ObservationKey(Guid.NewGuid(), Guid.NewGuid());
            var evidence = ImmutableArray.Create(
                new SwapDeterminationEvidence(0, fixedPayments[0].DeliveryFrom, fixedPayments[0].DeliveryTo,
                    ExactMoney.Parse("-400", swap.Currency), ExactMoney.Parse("-400", swap.Currency),
                    [new(ExactUnitPrice.Parse("4", PriceUnit.FromQuote(f.Quote)), SchedulePriceState.Fixed, ImmutableHashSet<ObservationKey>.Empty)]),
                new SwapDeterminationEvidence(1, floatPayments[0].DeliveryFrom, floatPayments[0].DeliveryTo,
                    ExactMoney.Parse("325", swap.Currency), ExactMoney.Parse("325", swap.Currency),
                    [new(ExactUnitPrice.Parse("3.25", PriceUnit.FromQuote(f.Quote)), SchedulePriceState.Actual, ImmutableHashSet.Create(frozenObs))]));
            var identities = swap.Sides.Select(s => new SideScheduleIdentity(s.Side.Id, ScheduleDefinitionCompiler.Generate(s.Side).Manifest)).ToImmutableArray();
            var snapshots = inputs.InspectSchedules(swap, context, identities, Utc, evidence);
            Equal(snapshots.Length, 2);

            var fixedPage = snapshots[0].Read(0, 16);
            var floatPage = snapshots[1].Read(0, 16);
            Equal(fixedPage.Total, 3);
            Equal(floatPage.Total, 3);

            // Side 0 (Fixed, Pay -1):
            // Row 0: Paid (-400 paid, 0 outstanding, 0 PV, no DF, price 4)
            var s0r0 = fixedPage.Rows[0];
            Equal(s0r0.Quantity, "-100"); Equal(s0r0.Price, "4"); Equal(s0r0.Amount, "-400");
            Equal(s0r0.Paid, "-400"); Equal(s0r0.Outstanding, "0"); Equal(s0r0.DiscountFactor, null); Equal(s0r0.PresentValue, "0");
            Equal(s0r0.Lifecycle.Delivery, "Elapsed"); Equal(s0r0.Lifecycle.Due, "Due"); Equal(s0r0.Lifecycle.Cash, "Paid");
            Equal(s0r0.Lifecycle.Coverage, "UnpaidCashPresentValue"); Equal(s0r0.Lifecycle.UnavailableReason, null);
            // Row 1: InProgress, FixedUnpaid, DF 0.95, PV = -380
            var s0r1 = fixedPage.Rows[1];
            Equal(s0r1.Quantity, "-100"); Equal(s0r1.Price, "4"); Equal(s0r1.Amount, "-400");
            Equal(s0r1.Paid, "0"); Equal(s0r1.Outstanding, "-400"); Equal(s0r1.DiscountFactor, "0.95"); Equal(s0r1.PresentValue, "-380");
            Equal(s0r1.Lifecycle.Delivery, "InProgress"); Equal(s0r1.Lifecycle.Due, "NotDue"); Equal(s0r1.Lifecycle.Cash, "FixedUnpaid");
            // Row 2: Scheduled, FixedUnpaid, DF 0.9, PV = -360
            var s0r2 = fixedPage.Rows[2];
            Equal(s0r2.Quantity, "-100"); Equal(s0r2.Price, "4"); Equal(s0r2.Amount, "-400");
            Equal(s0r2.DiscountFactor, "0.9"); Equal(s0r2.PresentValue, "-360"); Equal(s0r2.Lifecycle.Delivery, "Scheduled");

            // Side 1 (Floating, Receive +1):
            // Row 0: Determined & PartPaidOverdue (325 determined, 125 paid, 200 outstanding, nominal due PV = 200, frozen Actual price 3.25)
            var s1r0 = floatPage.Rows[0];
            Equal(s1r0.Quantity, "100"); Equal(s1r0.Price, "3.25"); Equal(string.Join(",", s1r0.PriceStates), "Actual");
            Equal(s1r0.Amount, "325"); Equal(s1r0.Paid, "125"); Equal(s1r0.Outstanding, "200");
            Equal(s1r0.DiscountFactor, null); Equal(s1r0.PresentValue, "200");
            Equal(s1r0.Lifecycle.Cash, "PartPaidOverdue"); Equal(s1r0.Lifecycle.UnavailableReason, null);
            // Row 1: InProgress, Undetermined, Actual bidweek fixing 49, Amount = 4900, DF = 0.95, PV = 4655, Cash = FixedUnpaid
            var s1r1 = floatPage.Rows[1];
            Equal(s1r1.Quantity, "100"); Equal(s1r1.Price, "49"); Equal(string.Join(",", s1r1.PriceStates), "Actual");
            Equal(s1r1.Amount, "4900"); Equal(s1r1.Paid, "0"); Equal(s1r1.Outstanding, "4900");
            Equal(s1r1.DiscountFactor, "0.95"); Equal(s1r1.PresentValue, "4655"); Equal(s1r1.Lifecycle.Cash, "FixedUnpaid");
            // Row 2: Scheduled, Undetermined, Projected at 3.252, Amount = 325.2, DF = 0.9, PV = 292.68
            var s1r2 = floatPage.Rows[2];
            Equal(s1r2.Quantity, "100"); Equal(s1r2.Price, "3.252"); Equal(string.Join(",", s1r2.PriceStates), "Projected");
            Equal(s1r2.Amount, "325.2"); Equal(s1r2.DiscountFactor, "0.9"); Equal(s1r2.PresentValue, "292.68"); Equal(s1r2.Lifecycle.Cash, "Projected");

            // Exact Side totals & aggregate PV parity with SwapLifecycleValue.RemainingValue:
            // Fixed PV = -740, Floating PV = 200 + 4655 + 292.68 = 5147.68, Total = 4407.68
            var fixedTotals = snapshots[0].Totals();
            var floatTotals = snapshots[1].Totals();
            Equal(fixedTotals.PresentValue, "-740"); Equal(fixedTotals.PresentValueReason, null);
            Equal(fixedTotals.Kinds.Single().Quantity, "-300"); Equal(fixedTotals.Kinds.Single().Amount, "-1200");
            Equal(floatTotals.PresentValue, "5147.68"); Equal(floatTotals.PresentValueReason, null);
            Equal(floatTotals.Kinds.Single().Quantity, "300"); Equal(floatTotals.Kinds.Single().Amount, "5550.2");
            Equal(lifecycle.RemainingValue.ToExactString(), "4407.68");

            // Managed pivot over all 6 rows:
            var pivot = new SchedulePivot(new SchedulePivotSpec(SchedulePivot.Convention, ["side"], ["quantity", "amount", "presentValue", "rowCount"]), SideSchedulePivot.Dimensions, SideSchedulePivot.Measures);
            SideSchedulePivot.Add(pivot, snapshots[0], "0", "Fixed · Side 1", null, null, default);
            SideSchedulePivot.Add(pivot, snapshots[1], "1", "Floating · Side 2", null, null, default);
            var pivoted = pivot.Finish();
            Equal(pivoted.Rows, 6);
            Equal(pivoted.Groups.Single(g => g.Dimensions["side"].Key == "value:0").Values["presentValue"].Value, "-740");
            Equal(pivoted.Groups.Single(g => g.Dimensions["side"].Key == "value:1").Values["presentValue"].Value, "5147.68");

            // Calculation detail (unit_side_v1) for determined paid, determined part-paid, and undetermined discounted rows:
            var detCalc = snapshots[1].Calculation(s1r0.Key, 0, 128);
            Equal(detCalc.ValueBasis, "unit_side_v1"); Equal(detCalc.TradeQuantityScale, "300");
            Equal(detCalc.MembershipNumerator, "1"); Equal(detCalc.MembershipDenominator, "1");
            var resetStep = detCalc.Rows.Single(r => r.Key == "reset:0");
            Equal(resetStep.Value, "3.25");
            Equal(resetStep.Lineage.Single(), frozenObs);
            Equal(detCalc.Rows.Single(r => r.Key == "determination:1").Parameters["determination"], floatJanDet.Id.ToString());
            Equal(detCalc.Rows.Single(r => r.Key == "amount").Value, "13/12"); // 325 / 300
            Equal(detCalc.Rows.Single(r => r.Key == "paid").Value, "5/12");    // 125 / 300
            Equal(detCalc.Rows.Single(r => r.Key == "outstanding").Value, "2/3"); // 200 / 300
            Equal(detCalc.Rows.Single(r => r.Key == "pv").Value, "2/3");

            var undCalc = snapshots[1].Calculation(s1r1.Key, 0, 128);
            Equal(undCalc.ValueBasis, "unit_side_v1");
            Equal(undCalc.Rows.Single(r => r.Key == "discount").Value, "0.95");
            Equal(undCalc.Rows.Single(r => r.Key == "paid").Value, "0");

            // Frozen determination immunity: changing live market observations for Jan does NOT alter the determined row.
            var movedMarketSnapshot = knownSnapshot with
            {
                Selections = [..knownSnapshot.Selections.Select((s, idx) => idx < 2
                    ? s with { Observation = s.Observation with { Value = ExactDecimal.Parse("99") } }
                    : s)]
            };
            var movedContext = new SideValuationContext(f.Model.Build(movedMarketSnapshot, swap.DependenciesAt(movedMarketSnapshot)), discounting);
            var movedFloatRow = inputs.InspectSchedules(swap, movedContext, identities, Utc, evidence)[1].Read(0, 1).Rows[0];
            Equal(movedFloatRow.Price, "3.25"); Equal(movedFloatRow.Amount, "325"); Equal(movedFloatRow.PresentValue, "200");

            // Omitting evidence for a floating determined row leaves Price null (never re-queries live market) while preserving cash/PV.
            var withoutEvidence = inputs.InspectSchedules(swap, movedContext, identities, Utc);
            Equal(withoutEvidence[1].Read(0, 1).Rows[0].Price, null);
            Equal(withoutEvidence[1].Read(0, 1).Rows[0].Amount, "325");
            Equal(withoutEvidence[1].Read(0, 1).Rows[0].PresentValue, "200");
            Equal(withoutEvidence[0].Read(0, 1).Rows[0].Price, "4"); // Fixed side retains immutable contractual fixed price
        });

        // 2. Rounding + multiple determinations (original + correction) with distinct future due dates & discount factors:
        Check("multiple future determinations with rounding omit blended DF on row and expose per-contribution discounts in calculation", () =>
        {
            var f = new IndexFixingChecks.FixingFixture(monthly: true);
            var swap = new FinancialSwapInstrument(f.Swap().Id, f.Swap().Sides, FinancialSwapInstrument.Implementation, true);
            var asOf = f.Payment.AddDays(-2);
            var snapshot = f.Snapshot(asOf, 1).WithKnowledge(Guid.NewGuid(), asOf);
            var quantity = new Quantity(ExactDecimal.Parse("200"), swap.UnitQuantity.Specification);
            var zero = ExactMoney.Parse("0", swap.Currency);
            var completions = Enumerable.Range(0, 2).Select(n => new SwapPeriodCompletion(n, f.From, f.To, Utc(f.To), "date_only_utc_v1")).ToImmutableArray();
            var fixedDet = new SettlementContribution(Guid.NewGuid(), 0, f.From, f.To, 1, f.Payment, ExactMoney.Parse("-3000", swap.Currency), ExactMoney.Parse("-3000", swap.Currency));
            var origDet = new SettlementContribution(Guid.NewGuid(), 1, f.From, f.To, 1, f.Payment, ExactMoney.Parse("58.33", swap.Currency), zero);
            var adjDue = f.Payment.AddDays(5).AddHours(12);
            var adjDet = new SettlementContribution(Guid.NewGuid(), 1, f.From, f.To, 2, adjDue, ExactMoney.Parse("10", swap.Currency), zero);
            var inputs = new SwapSettlementInputs(Guid.NewGuid(), Guid.NewGuid(), quantity, [fixedDet, origDet, adjDet],
                ExactMoney.Parse("-3000", swap.Currency), ExactMoney.Parse("-1/300", swap.Currency), completions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var discounting = new KeyedDiscounting(new Dictionary<DateOnly, ExactDecimal>
            {
                [PaymentDatePolicy.Date(f.Payment)] = ExactDecimal.Parse("0.95"),
                [PaymentDatePolicy.Date(adjDue)] = ExactDecimal.Parse("0.9")
            }, DiscountFactorSource.Explicit);
            var context = new SideValuationContext(f.Model.Build(snapshot, []), discounting);
            var identities = swap.Sides.Select(s => new SideScheduleIdentity(s.Side.Id, ScheduleDefinitionCompiler.Generate(s.Side).Manifest)).ToImmutableArray();
            var evidence = ImmutableArray.Create(new SwapDeterminationEvidence(1, f.From, f.To,
                ExactMoney.Parse("205/3", swap.Currency), ExactMoney.Parse("68.33", swap.Currency),
                [new(ExactUnitPrice.Parse("41/120", PriceUnit.FromQuote(swap.Floating.Quote)), SchedulePriceState.Actual, ImmutableHashSet<ObservationKey>.Empty, ExactDecimal.Parse("1"))],
                ExactQuantity.FromQuantity(new Quantity(ExactDecimal.Parse("200"), swap.UnitQuantity.Specification)), ExactDecimal.Parse("1")));
            var inspected = inputs.InspectSchedules(swap, context, identities, Utc, evidence);
            var row = inspected[1].Read(0, 4).Rows.Single();
            // 58.33 * 0.95 + 10 * 0.90 = 55.4135 + 9 = 64.4135
            Equal(row.Amount, "68.33"); Equal(row.Paid, "0"); Equal(row.Outstanding, "68.33");
            Equal(row.DiscountFactor, null); // Two distinct future DFs are never blended
            Equal(row.PresentValue, "64.4135"); Equal(row.Lifecycle.Cash, "FixedUnpaid");
            var calc = inspected[1].Calculation(row.Key, 0, 128);
            // Numeric DAG lineage verification (unit_side_v1, scale=200):
            // exact_amount = (205/3)/200 = 41/120; rounding = (-1/300)/200 = -1/60000;
            // rounded_total = 68.33/200 = 6833/20000 = exact_amount + rounding;
            // determination:1 = 58.33/200 = 5833/20000 (inputs: []);
            // determination:2 = 10/200 = 1/20 = rounded_total - determination:1 (inputs: [rounded_total, determination:1]);
            // amount = 6833/20000 = determination:1 + determination:2.
            var exactCell = calc.Rows.Single(r => r.Key == "exact_amount");
            var roundingCell = calc.Rows.Single(r => r.Key == "rounding");
            var roundedTotalCell = calc.Rows.Single(r => r.Key == "rounded_total");
            var det1Cell = calc.Rows.Single(r => r.Key == "determination:1");
            var det2Cell = calc.Rows.Single(r => r.Key == "determination:2");
            var amountCell = calc.Rows.Single(r => r.Key == "amount");
            Equal(exactCell.Value, "41/120");
            Equal(roundingCell.Value, "-1/60000");
            Equal(roundedTotalCell.Value, "0.34165");
            Equal(string.Join(",", roundedTotalCell.Inputs.Select(i => $"{i.Port}:{i.Key}")), "exact_amount:exact_amount,rounding:rounding");
            Equal(det1Cell.Value, "0.29165");
            Equal(det1Cell.Inputs.Length, 0);
            Equal(det1Cell.PaymentDate, PaymentDatePolicy.Date(f.Payment));
            Equal(det2Cell.Value, "0.05");
            Equal(string.Join(",", det2Cell.Inputs.Select(i => $"{i.Port}:{i.Key}")), "rounded_total:rounded_total,prior_determination:determination:1");
            Equal(det2Cell.PaymentDate, null); // Correction uses instant timing
            Equal(amountCell.Value, "0.34165");
            Equal(string.Join(",", amountCell.Inputs.Select(i => $"{i.Port}:{i.Key}")), "determination:determination:1,determination:determination:2");
            Equal(calc.Rows.Single(r => r.Key == "paid:1").Value, "0");
            Equal(calc.Rows.Single(r => r.Key == "paid:2").Value, "0");
            var out1 = calc.Rows.Single(r => r.Key == "outstanding:1");
            var out2 = calc.Rows.Single(r => r.Key == "outstanding:2");
            Equal(out1.Value, "0.29165");
            Equal(string.Join(",", out1.Inputs.Select(i => $"{i.Port}:{i.Key}")), "determination:determination:1,paid:paid:1");
            Equal(out2.Value, "0.05");
            Equal(string.Join(",", out2.Inputs.Select(i => $"{i.Port}:{i.Key}")), "determination:determination:2,paid:paid:2");
            Equal(calc.Rows.Single(r => r.Key == "discount:1").Value, "0.95");
            Equal(calc.Rows.Single(r => r.Key == "discount:2").Value, "0.9");
            // Per-contribution PV cells derive strictly from their own outstanding * discount, and pv sums them:
            // pv:1 = 0.29165 * 0.95 = 0.2770675; pv:2 = 0.05 * 0.9 = 0.045; pv = 0.2770675 + 0.045 = 0.3220675 = 64.4135 / 200.
            var pv1 = calc.Rows.Single(r => r.Key == "pv:1");
            var pv2 = calc.Rows.Single(r => r.Key == "pv:2");
            var pvCell = calc.Rows.Single(r => r.Key == "pv");
            Equal(pv1.Operation, "contribution_pv"); Equal(pv1.Value, "0.2770675");
            Equal(string.Join(",", pv1.Inputs.Select(i => $"{i.Port}:{i.Key}")), "outstanding:outstanding:1,discount:discount:1");
            Equal(pv2.Operation, "contribution_pv"); Equal(pv2.Value, "0.045");
            Equal(string.Join(",", pv2.Inputs.Select(i => $"{i.Port}:{i.Key}")), "outstanding:outstanding:2,discount:discount:2");
            Equal(pvCell.Value, "0.3220675");
            Equal(string.Join(",", pvCell.Inputs.Select(i => $"{i.Port}:{i.Key}")), "contribution_pv:pv:1,contribution_pv:pv:2");
            Equal(string.Join(",", calc.Rows.Single(r => r.Key == "paid").Inputs.Select(i => $"{i.Port}:{i.Key}")), "paid:paid:1,paid:paid:2");

            // Out-of-ordinal-order contributions ([adjDet (ordinal 2), origDet (ordinal 1)]) produce identical values and DAG order.
            var reversedInputs = new SwapSettlementInputs(inputs.TradeId, inputs.BindingId, quantity, [fixedDet, adjDet, origDet],
                ExactMoney.Parse("-3000", swap.Currency), ExactMoney.Parse("-1/300", swap.Currency), completions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var revSnap = reversedInputs.InspectSchedules(swap, context, identities, Utc, evidence)[1];
            var revRow = revSnap.Read(0, 4).Rows.Single();
            Equal(revRow.Amount, "68.33"); Equal(revRow.PresentValue, "64.4135");
            var revCalc = revSnap.Calculation(revRow.Key, 0, 128);
            Equal(string.Join(",", revCalc.Rows.Where(r => r.Operation == "determination").Select(r => r.Key)), "determination:1,determination:2");
            Equal(string.Join(",", revCalc.Rows.Single(r => r.Key == "determination:2").Inputs.Select(i => $"{i.Port}:{i.Key}")), "rounded_total:rounded_total,prior_determination:determination:1");
            Equal(string.Join(",", revCalc.Rows.Single(r => r.Key == "pv").Inputs.Select(i => $"{i.Port}:{i.Key}")), "contribution_pv:pv:1,contribution_pv:pv:2");

            // Same-date, distinct-instant per-contribution discount factor lookup (keyed by SidePaymentKey, not date):
            var sameDateAdjDue = f.Payment.AddHours(6);
            var sameDateAdj = adjDet with { DueAt = sameDateAdjDue };
            var sameDateInputs = new SwapSettlementInputs(inputs.TradeId, inputs.BindingId, quantity, [fixedDet, sameDateAdj, origDet],
                ExactMoney.Parse("-3000", swap.Currency), ExactMoney.Parse("-1/300", swap.Currency), completions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var byKeyDiscounting = new PaymentKeyDiscounting(new Dictionary<SidePaymentKey, ExactDecimal>
            {
                [origDet.DiscountKey] = ExactDecimal.Parse("0.96"),
                [sameDateAdj.DiscountKey] = ExactDecimal.Parse("0.92")
            });
            var sameDateCtx = new SideValuationContext(f.Model.Build(snapshot, []), byKeyDiscounting);
            var sameDateSnap = sameDateInputs.InspectSchedules(swap, sameDateCtx, identities, Utc, evidence)[1];
            var sameDateRow = sameDateSnap.Read(0, 4).Rows.Single();
            // 58.33 * 0.96 + 10 * 0.92 = 55.9968 + 9.2 = 65.1968
            Equal(sameDateRow.DiscountFactor, null);
            Equal(sameDateRow.PresentValue, "65.1968");
            var sameDateCalc = sameDateSnap.Calculation(sameDateRow.Key, 0, 128);
            Equal(sameDateCalc.Rows.Single(r => r.Key == "discount:1").Value, "0.96");
            Equal(sameDateCalc.Rows.Single(r => r.Key == "discount:2").Value, "0.92");
            Equal(sameDateCalc.Rows.Single(r => r.Key == "pv").Value, "0.325984"); // 65.1968 / 200

            // Once original is paid and only adjustment remains unpaid, the single active DF (0.9) is shown on the row.
            var partPaidInputs = new SwapSettlementInputs(inputs.TradeId, inputs.BindingId, quantity,
                [fixedDet, origDet with { Applied = origDet.Amount }, adjDet],
                ExactMoney.Parse("-2941.67", swap.Currency), inputs.RoundingEffect, completions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var partRow = partPaidInputs.InspectSchedules(swap, context, identities, Utc, evidence)[1].Read(0, 4).Rows.Single();
            Equal(partRow.Paid, "58.33"); Equal(partRow.Outstanding, "10"); Equal(partRow.DiscountFactor, "0.9");
            Equal(partRow.PresentValue, "9"); Equal(partRow.Lifecycle.Cash, "PartPaid");

            // Net-zero opposite open corrections (+100 overdue due vs -100 future DF=0.9 -> PV = +10 != 0) MUST NOT be marked Paid or NoAmountDue,
            // and its calculation DAG derives pv = pv:1 (due nominal 0.5) + pv:2 (discounted -0.5 * 0.9 = -0.45) = 0.05 = 10 / 200.
            var afterPay = f.Payment.AddDays(1);
            var afterSnap = f.Snapshot(afterPay, 1).WithKnowledge(Guid.NewGuid(), afterPay);
            var openOrig = new SettlementContribution(Guid.NewGuid(), 1, f.From, f.To, 1, f.Payment, ExactMoney.Parse("100", swap.Currency), zero);
            var openCancel = new SettlementContribution(Guid.NewGuid(), 1, f.From, f.To, 2, adjDue, ExactMoney.Parse("-100", swap.Currency), zero);
            var netZeroInputs = new SwapSettlementInputs(Guid.NewGuid(), Guid.NewGuid(), quantity, [fixedDet, openOrig, openCancel],
                ExactMoney.Parse("-3000", swap.Currency), zero, completions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var netZeroContext = new SideValuationContext(f.Model.Build(afterSnap, []), discounting);
            var netZeroSnap = netZeroInputs.InspectSchedules(swap, netZeroContext, identities, Utc)[1];
            var netZeroRow = netZeroSnap.Read(0, 4).Rows.Single();
            Equal(netZeroRow.Amount, "0"); Equal(netZeroRow.Paid, "0"); Equal(netZeroRow.Outstanding, "0");
            Equal(netZeroRow.PresentValue, "10"); // 100 nominal due + (-100 * 0.9) future = +10
            Equal(netZeroRow.Lifecycle.Cash, "Overdue");
            var netZeroCalc = netZeroSnap.Calculation(netZeroRow.Key, 0, 128);
            var nzPv1 = netZeroCalc.Rows.Single(r => r.Key == "pv:1");
            var nzPv2 = netZeroCalc.Rows.Single(r => r.Key == "pv:2");
            Equal(nzPv1.Value, "0.5"); Equal(string.Join(",", nzPv1.Inputs.Select(i => $"{i.Port}:{i.Key}")), "outstanding:outstanding:1");
            Equal(nzPv2.Value, "-0.45"); Equal(string.Join(",", nzPv2.Inputs.Select(i => $"{i.Port}:{i.Key}")), "outstanding:outstanding:2,discount:discount:2");
            Equal(netZeroCalc.Rows.Single(r => r.Key == "pv").Value, "0.05");
            Equal(string.Join(",", netZeroCalc.Rows.Single(r => r.Key == "pv").Inputs.Select(i => $"{i.Port}:{i.Key}")), "contribution_pv:pv:1,contribution_pv:pv:2");

            // Overdue correction (original paid, correction DueAt <= at) -> Overdue/PartPaidOverdue with nominal PV.
            var atAdjDueSnap = f.Snapshot(adjDue, 1).WithKnowledge(Guid.NewGuid(), adjDue);
            var atAdjDueContext = new SideValuationContext(f.Model.Build(atAdjDueSnap, []), discounting);
            var overdueCorrectionRow = partPaidInputs.InspectSchedules(swap, atAdjDueContext, identities, Utc, evidence)[1].Read(0, 4).Rows.Single();
            Equal(overdueCorrectionRow.DiscountFactor, null); Equal(overdueCorrectionRow.PresentValue, "10");
            Equal(overdueCorrectionRow.Lifecycle.Cash, "PartPaidOverdue");
            var unpaidOnlyAdjInputs = new SwapSettlementInputs(Guid.NewGuid(), Guid.NewGuid(), quantity,
                [fixedDet, origDet with { Amount = zero, Applied = zero }, adjDet],
                ExactMoney.Parse("-3000", swap.Currency), zero, completions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var overdueOnlyAdjRow = unpaidOnlyAdjInputs.InspectSchedules(swap, atAdjDueContext, identities, Utc)[1].Read(0, 4).Rows.Single();
            Equal(overdueOnlyAdjRow.PresentValue, "10"); Equal(overdueOnlyAdjRow.Lifecycle.Cash, "Overdue");

            // Zero-amount single determination with no cash applied -> NoAmountDue.
            var zeroDet = new SettlementContribution(Guid.NewGuid(), 1, f.From, f.To, 1, f.Payment, zero, zero);
            var zeroDetInputs = new SwapSettlementInputs(Guid.NewGuid(), Guid.NewGuid(), quantity, [fixedDet, zeroDet],
                ExactMoney.Parse("-3000", swap.Currency), zero, completions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var zeroDetRow = zeroDetInputs.InspectSchedules(swap, context, identities, Utc)[1].Read(0, 4).Rows.Single();
            Equal(zeroDetRow.Amount, "0"); Equal(zeroDetRow.PresentValue, "0"); Equal(zeroDetRow.Lifecycle.Cash, "NoAmountDue");

            // Actual state supplied on a Fixed term MUST refuse (symmetric to Fixed on Floating).
            var actualOnFixed = ImmutableArray.Create(new SwapDeterminationEvidence(0, f.From, f.To,
                ExactMoney.Parse("-3000", swap.Currency), ExactMoney.Parse("-3000", swap.Currency),
                [new(ExactUnitPrice.Parse("15", swap.Fixed.Price.Unit), SchedulePriceState.Actual, ImmutableHashSet<ObservationKey>.Empty)]));
            Reject("side_schedule_inspection", () => inputs.InspectSchedules(swap, context, identities, Utc, actualOnFixed));

            // No-evidence fixed fallback whose contractual amount does NOT match exact fixed price * quantity omits Price and never invents unbounded rounding.
            var driftedFixedDet = new SettlementContribution(Guid.NewGuid(), 0, f.From, f.To, 1, f.Payment,
                ExactMoney.Parse("-2999.99", swap.Currency), ExactMoney.Parse("-2999.99", swap.Currency));
            var driftedFixedInputs = new SwapSettlementInputs(Guid.NewGuid(), Guid.NewGuid(), quantity, [driftedFixedDet],
                ExactMoney.Parse("-2999.99", swap.Currency), ExactMoney.Parse("0.01", swap.Currency), completions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var driftedSnap = driftedFixedInputs.InspectSchedules(swap, context, identities, Utc)[0];
            var driftedRow = driftedSnap.Read(0, 4).Rows.Single();
            Equal(driftedRow.Price, null); Equal(driftedRow.Amount, "-2999.99"); Equal(driftedRow.PresentValue, "0");
            if (driftedSnap.Calculation(driftedRow.Key, 0, 128).Rows.Any(r => r.Operation == "rounding"))
                throw new Exception("No-evidence fixed fallback must not fabricate an unbounded rounding cell.");

            // Partially paid opposite open corrections (+50 paid on +100, -50 paid on -100 -> PV = +5) -> PartPaidOverdue, never Paid.
            var partialNetZeroInputs = new SwapSettlementInputs(Guid.NewGuid(), Guid.NewGuid(), quantity,
                [fixedDet, openOrig with { Applied = ExactMoney.Parse("50", swap.Currency) }, openCancel with { Applied = ExactMoney.Parse("-50", swap.Currency) }],
                ExactMoney.Parse("-3000", swap.Currency), zero, completions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var partialNetZeroRow = partialNetZeroInputs.InspectSchedules(swap, netZeroContext, identities, Utc)[1].Read(0, 4).Rows.Single();
            Equal(partialNetZeroRow.Amount, "0"); Equal(partialNetZeroRow.Paid, "0"); Equal(partialNetZeroRow.Outstanding, "0");
            Equal(partialNetZeroRow.PresentValue, "5");
            Equal(partialNetZeroRow.Lifecycle.Cash, "PartPaidOverdue");
        });

        // 3. Repeated-Side floating/floating membership, non-unit QuantityRatio, base-scenario fence, missing knowledge & invalid evidence refusals:
        Check("repeated-Side memberships, QuantityRatio scaling, base-scenario fence and evidence validation", () =>
        {
            var f = new CommodityLookupFixture(2, monthly: true);
            var a = f.Swap(monthly: true, monthOrdinal: 0);
            var b = f.Swap(monthly: true, monthOrdinal: 1);
            var one = ExactDecimal.Parse("1");
            var floating = WholeTermSideFixtures.Floating([a.Floating, b.Floating], [new(1, 2), new(1, 2)]);
            var repeated = new ScheduledFinancialSwap(Guid.NewGuid(),
                [new(floating, ExactDecimal.Parse("-1"), ExactRatio.One), new(floating, one, new(5, 6))],
                false, ScheduledFinancialSwap.Implementation);
            var payments = floating.GenerateDatedSchedule().Payments;
            var snapshot = f.Snapshot.WithKnowledge(Guid.NewGuid(), f.Snapshot.ValuationAt);
            var qty = new Quantity(ExactDecimal.Parse("120"), repeated.UnitQuantity.Specification); // Side 0: -60 each, Side 1: +50 each
            var zero = ExactMoney.Parse("0", repeated.Currency);
            var completions = repeated.Sides.SelectMany((_, slot) => payments.Select(p =>
                new SwapPeriodCompletion(slot, p.DeliveryFrom, p.DeliveryTo, Utc(p.DeliveryTo), "date_only_utc_v1"))).ToImmutableArray();
            var s0Det = new SettlementContribution(Guid.NewGuid(), 0, payments[0].DeliveryFrom, payments[0].DeliveryTo,
                1, payments[0].PaymentAt, ExactMoney.Parse("-195", repeated.Currency), zero);
            var s1Det = new SettlementContribution(Guid.NewGuid(), 1, payments[0].DeliveryFrom, payments[0].DeliveryTo,
                1, payments[0].PaymentAt, ExactMoney.Parse("162.5", repeated.Currency), ExactMoney.Parse("162.5", repeated.Currency));
            var inputs = new SwapSettlementInputs(Guid.NewGuid(), Guid.NewGuid(), qty, [s0Det, s1Det],
                ExactMoney.Parse("162.5", repeated.Currency), zero, completions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var discounting = new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted);
            var baseMarket = f.Model.Build(snapshot, repeated.DependenciesAt(snapshot));
            var baseContext = new SideValuationContext(baseMarket, discounting);
            var same = new SideScheduleIdentity(floating.Id, ScheduleDefinitionCompiler.Generate(floating).Manifest);
            var inspected = inputs.InspectSchedules(repeated, baseContext, [same, same], Utc);
            Equal(inspected[0].Read(0, 4).Rows[0].Quantity, "-60");
            Equal(inspected[0].Read(0, 4).Rows[0].PresentValue, "-195");
            Equal(inspected[1].Read(0, 4).Rows[0].Quantity, "50");
            Equal(inspected[1].Read(0, 4).Rows[0].PresentValue, "0"); // Paid
            Equal(inspected[1].Read(0, 4).Rows[1].Quantity, "50");

            // Base-scenario fence: shocked valuation MUST refuse inspection.
            var factor = f.Model.QuoteFactors(snapshot).First();
            var bump = new QuoteBump(factor.Input, factor.Quote, factor.Unit, ExactDecimal.Parse("0.01"), QuoteBump.Convention);
            var shocked = f.Model.Scenarios(baseMarket, [bump]).Single().Up;
            Reject("side_schedule_inspection", () => inputs.InspectSchedules(repeated, new SideValuationContext(shocked, discounting), [same, same], Utc));

            // Missing knowledge context MUST refuse inspection.
            var noKnowledge = new SideValuationContext(f.Model.Build(f.Snapshot, repeated.DependenciesAt(f.Snapshot)), discounting);
            Reject("side_schedule_inspection", () => inputs.InspectSchedules(repeated, noKnowledge, [same, same], Utc));

            // Mismatched determination evidence MUST refuse inspection rather than silently showing wrong price, state, weight, quantity or coefficient.
            var priceUnit = PriceUnit.FromQuote(f.Quote);
            var badEvidence = ImmutableArray.Create(new SwapDeterminationEvidence(0, payments[0].DeliveryFrom, payments[0].DeliveryTo,
                ExactMoney.Parse("-195", repeated.Currency), ExactMoney.Parse("-195", repeated.Currency),
                [new(ExactUnitPrice.Parse("99", priceUnit), SchedulePriceState.Actual, ImmutableHashSet<ObservationKey>.Empty)]));
            Reject("side_schedule_inspection", () => inputs.InspectSchedules(repeated, baseContext, [same, same], Utc, badEvidence));

            // Fixed state supplied on a Floating term MUST refuse.
            var wrongStateEvidence = ImmutableArray.Create(new SwapDeterminationEvidence(0, payments[0].DeliveryFrom, payments[0].DeliveryTo,
                ExactMoney.Parse("-195", repeated.Currency), ExactMoney.Parse("-195", repeated.Currency),
                [new(ExactUnitPrice.Parse("3.25", priceUnit), SchedulePriceState.Fixed, ImmutableHashSet<ObservationKey>.Empty)]));
            Reject("side_schedule_inspection", () => inputs.InspectSchedules(repeated, baseContext, [same, same], Utc, wrongStateEvidence));

            // Wrong weight MUST refuse positional pairing.
            var wrongWeightEvidence = ImmutableArray.Create(new SwapDeterminationEvidence(0, payments[0].DeliveryFrom, payments[0].DeliveryTo,
                ExactMoney.Parse("-195", repeated.Currency), ExactMoney.Parse("-195", repeated.Currency),
                [new(ExactUnitPrice.Parse("3.25", priceUnit), SchedulePriceState.Actual, ImmutableHashSet<ObservationKey>.Empty, ExactDecimal.Parse("2"))]));
            Reject("side_schedule_inspection", () => inputs.InspectSchedules(repeated, baseContext, [same, same], Utc, wrongWeightEvidence));

            // Frozen quantity or coefficient drift MUST refuse.
            var wrongQtyEvidence = ImmutableArray.Create(new SwapDeterminationEvidence(0, payments[0].DeliveryFrom, payments[0].DeliveryTo,
                ExactMoney.Parse("-195", repeated.Currency), ExactMoney.Parse("-195", repeated.Currency),
                [new(ExactUnitPrice.Parse("3.25", priceUnit), SchedulePriceState.Actual, ImmutableHashSet<ObservationKey>.Empty, one)],
                ExactQuantity.FromQuantity(new Quantity(ExactDecimal.Parse("61"), repeated.UnitQuantity.Specification)), ExactDecimal.Parse("-1")));
            Reject("side_schedule_inspection", () => inputs.InspectSchedules(repeated, baseContext, [same, same], Utc, wrongQtyEvidence));
            var wrongCoeffEvidence = ImmutableArray.Create(new SwapDeterminationEvidence(0, payments[0].DeliveryFrom, payments[0].DeliveryTo,
                ExactMoney.Parse("-195", repeated.Currency), ExactMoney.Parse("-195", repeated.Currency),
                [new(ExactUnitPrice.Parse("3.25", priceUnit), SchedulePriceState.Actual, ImmutableHashSet<ObservationKey>.Empty, one)],
                ExactQuantity.FromQuantity(new Quantity(ExactDecimal.Parse("60"), repeated.UnitQuantity.Specification)), one));
            Reject("side_schedule_inspection", () => inputs.InspectSchedules(repeated, baseContext, [same, same], Utc, wrongCoeffEvidence));
        });

        // 4. Dated non-flat SteppedPrice fixed side + FixedPriceDate guard + CrossCommodityScheduledSwap (heat-rate) settled inspection:
        Check("dated stepped fixed price guard and settled heat-rate CrossCommodityScheduledSwap inspection", () =>
        {
            // Dated fixed price: SteppedPrice resolves per-period price via FixedPriceDate, and refuses missing date with schedule_price.
            var f = new CommodityLookupFixture(2, monthly: true);
            var m0 = f.Swap(monthly: true, monthOrdinal: 0);
            var m1 = f.Swap(monthly: true, monthOrdinal: 1);
            var one = ExactDecimal.Parse("1");
            var p0 = m0.Fixed.GenerateDatedSchedule().Payments[0];
            var p1 = m1.Fixed.GenerateDatedSchedule().Payments[0];
            var stepped = new SteppedPrice([
                new PriceStep(p0.DeliveryFrom, new UnitPrice(ExactDecimal.Parse("4"), f.Quote)),
                new PriceStep(p1.DeliveryFrom, new UnitPrice(ExactDecimal.Parse("5"), f.Quote))
            ]);
            Reject("schedule_price", () => SideScheduleSnapshot.ResolveFixedPriceDate(stepped, null));
            Equal(SideScheduleSnapshot.ResolveFixedPriceDate(stepped, p1.DeliveryFrom), p1.DeliveryFrom);
            ImmutableArray<FixedSidePeriod> fixedPeriods = [
                new(p0.DeliveryFrom, p0.DeliveryTo, p0.PaymentAt, new ExactRatio(1, 2), null),
                new(p1.DeliveryFrom, p1.DeliveryTo, p1.PaymentAt, new ExactRatio(1, 2), null)
            ];
            var steppedFixed = new FixedSide(Guid.NewGuid(), stepped, f.Quote, new Quantity(one, f.Quote.Quantity),
                fixedPeriods, SyntheticSideCalendars.Dated(false));
            var floating = WholeTermSideFixtures.Floating([m0.Floating, m1.Floating], [new(1, 2), new(1, 2)]);
            var steppedSwap = new ScheduledFinancialSwap(Guid.NewGuid(),
                [new(steppedFixed, ExactDecimal.Parse("-1"), ExactRatio.One), new(floating, one, ExactRatio.One)],
                false, ScheduledFinancialSwap.Implementation);
            var steppedSnap = f.Snapshot.WithKnowledge(Guid.NewGuid(), f.Snapshot.ValuationAt);
            var steppedQty = new Quantity(ExactDecimal.Parse("200"), steppedSwap.UnitQuantity.Specification); // 100 per month
            var zero = ExactMoney.Parse("0", steppedSwap.Currency);
            var steppedCompletions = steppedSwap.Sides.SelectMany((m, slot) => ((SidePaymentSchedule)m.Side.GenerateSchedule()).Payments
                .Select(p => new SwapPeriodCompletion(slot, p.DeliveryFrom, p.DeliveryTo, Utc(p.DeliveryTo), "date_only_utc_v1"))).ToImmutableArray();
            var steppedDet0 = new SettlementContribution(Guid.NewGuid(), 0, p0.DeliveryFrom, p0.DeliveryTo, 1, p0.PaymentAt,
                ExactMoney.Parse("-400", steppedSwap.Currency), zero);
            var steppedDet1 = new SettlementContribution(Guid.NewGuid(), 0, p1.DeliveryFrom, p1.DeliveryTo, 1, p1.PaymentAt,
                ExactMoney.Parse("-500", steppedSwap.Currency), zero);
            var steppedInputs = new SwapSettlementInputs(Guid.NewGuid(), Guid.NewGuid(), steppedQty, [steppedDet0, steppedDet1],
                zero, zero, steppedCompletions, "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var steppedCtx = new SideValuationContext(f.Model.Build(steppedSnap, steppedSwap.DependenciesAt(steppedSnap)),
                new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted));
            var steppedIds = steppedSwap.Sides.Select(s => new SideScheduleIdentity(s.Side.Id, ScheduleDefinitionCompiler.Generate(s.Side).Manifest)).ToImmutableArray();
            var steppedRows = steppedInputs.InspectSchedules(steppedSwap, steppedCtx, steppedIds, Utc)[0].Read(0, 4).Rows;
            Equal(steppedRows[0].Price, "4"); Equal(steppedRows[0].Amount, "-400");
            Equal(steppedRows[1].Price, "5"); Equal(steppedRows[1].Amount, "-500");

            // Heat-rate (CrossCommodityScheduledSwap): distinct commodities (power MWh vs gas MMBtu), QuantityFactor = 7, QuantityRatio = 7/1.
            var hf = new Fixture();
            var powerQuote = hf.Quotes[2]; var gasQuote = hf.Quotes[0];
            var powerCurve = hf.Direct("independent_power", hf.K(5), powerQuote.Key, SettlementKind.Index) with { Settlement = new(SettlementKind.Index, hf.R("power_index"), null) };
            var hModel = hf.Model(curves: hf.Curves.Add(powerCurve));
            var hFrom = new DateOnly(2041, 1, 1); var hTo = hFrom.AddMonths(1); var hPay = Fixture.Utc("2041-02-18T00:00:00Z");
            var hFix = Fixture.Utc("2040-12-31T00:00:00Z");
            FloatingSide HFloating(QuoteSpecification q, CurveKey curve, ContractKey key, ReferenceKey idx) => new(Guid.NewGuid(),
                PriceSettlementSelection.CurveTarget(idx), q, new(one, q.Quantity), hFrom, hTo,
                [new(idx, q.Key, hFrom, hTo, hFix, q.Key == gasQuote.Key ? hf.S(8) : hf.S(7), hf.R("actual_source"), IndexFixing.SupportedImplementation)],
                hPay, FloatingAveraging.MonthlyIndexPrice, [new(new(curve, key), hf.Contracts.Single(c => c.Key == key))],
                FloatingSide.IndexedImplementation, SyntheticSideCalendars.Dated(true, null, null));
            var powerSide = WholeTermSideFixtures.Floating([HFloating(powerQuote, powerCurve.Key, hf.K(5), hf.R("power_index"))], [ExactRatio.One]);
            var gasSide = WholeTermSideFixtures.Floating([HFloating(gasQuote, hf.C("base_forward"), hf.K(2), hf.R("index"))], [ExactRatio.One]);
            var converter = new UnitConverter(hf.Quantities.Select(q => new UnitDefinition(q.Unit, q.Dimension, q.Unit.Code)).ToImmutableArray(), [], hf.Quantities);
            var hrFactor = new QuantityFactor(ExactDecimal.Parse("7"), gasSide.UnitQuantity.Specification, powerSide.UnitQuantity.Specification, QuantityFactor.Implementation);
            var cross = new CrossCommodityScheduledSwap(Guid.NewGuid(),
                [new(powerSide, one, ExactRatio.One), new(gasSide, ExactDecimal.Parse("-1"), new(7, 1))],
                hrFactor, converter, false, CrossCommodityScheduledSwap.Implementation);
            var hAsOf = Fixture.Utc("2041-01-31T20:00:00Z");
            var hSnap = (hf.Snapshot() with
            {
                ValuationAt = hAsOf, MarketCutoff = hAsOf,
                Selections = hf.Snapshot().Selections
                    .Add(hf.Select(5, QuoteKind.Outright, "power_out", "50"))
                    .Add(new SelectedObservation(new(hf.S(7), InputUse.FrozenFact), new(new(hf.Revision.CatalogId, Guid.NewGuid()), hf.S(7), hf.R("actual_source"), ObservationRole.IndexFixing, PublicationState.Final, hFix, ExactDecimal.Parse("47"))))
                    .Add(new SelectedObservation(new(hf.S(8), InputUse.FrozenFact), new(new(hf.Revision.CatalogId, Guid.NewGuid()), hf.S(8), hf.R("actual_source"), ObservationRole.IndexFixing, PublicationState.Final, hFix, ExactDecimal.Parse("4"))))
            }).WithKnowledge(Guid.NewGuid(), hAsOf);
            var hBooked = new Quantity(ExactDecimal.Parse("1000"), powerSide.UnitQuantity.Specification);
            var hZero = ExactMoney.Parse("0", cross.Currency);
            var hCompletions = ImmutableArray.Create(
                new SwapPeriodCompletion(0, hFrom, hTo, Utc(hTo), "date_only_utc_v1"),
                new SwapPeriodCompletion(1, hFrom, hTo, Utc(hTo), "date_only_utc_v1"));
            var powerDet = new SettlementContribution(Guid.NewGuid(), 0, hFrom, hTo, 1, hPay, ExactMoney.Parse("47000", cross.Currency), hZero);
            var gasDet = new SettlementContribution(Guid.NewGuid(), 1, hFrom, hTo, 1, hPay, ExactMoney.Parse("-28000", cross.Currency), ExactMoney.Parse("-10000", cross.Currency));
            var hInputs = new SwapSettlementInputs(Guid.NewGuid(), Guid.NewGuid(), hBooked, [powerDet, gasDet],
                ExactMoney.Parse("-10000", cross.Currency), hZero, hCompletions, "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var hCtx = new SideValuationContext(hModel.Build(hSnap, []), new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted));
            var hIds = cross.Sides.Select(s => new SideScheduleIdentity(s.Side.Id, ScheduleDefinitionCompiler.Generate(s.Side).Manifest)).ToImmutableArray();
            var hEvidence = ImmutableArray.Create(
                new SwapDeterminationEvidence(0, hFrom, hTo, ExactMoney.Parse("47000", cross.Currency), ExactMoney.Parse("47000", cross.Currency),
                    [new(ExactUnitPrice.Parse("47", PriceUnit.FromQuote(powerQuote)), SchedulePriceState.Actual, ImmutableHashSet<ObservationKey>.Empty, one)],
                    ExactQuantity.FromQuantity(new Quantity(ExactDecimal.Parse("1000"), powerSide.UnitQuantity.Specification)), one),
                new SwapDeterminationEvidence(1, hFrom, hTo, ExactMoney.Parse("-28000", cross.Currency), ExactMoney.Parse("-28000", cross.Currency),
                    [new(ExactUnitPrice.Parse("4", PriceUnit.FromQuote(gasQuote)), SchedulePriceState.Actual, ImmutableHashSet<ObservationKey>.Empty, one)],
                    ExactQuantity.FromQuantity(new Quantity(ExactDecimal.Parse("7000"), gasSide.UnitQuantity.Specification)), ExactDecimal.Parse("-1")));
            var hSnaps = hInputs.InspectSchedules(cross, hCtx, hIds, Utc, hEvidence);
            var hPowerRow = hSnaps[0].Read(0, 4).Rows.Single();
            var hGasRow = hSnaps[1].Read(0, 4).Rows.Single();
            Equal(hPowerRow.Quantity, "1000"); Equal(hPowerRow.Price, "47"); Equal(hPowerRow.Amount, "47000"); Equal(hPowerRow.PresentValue, "47000"); Equal(hPowerRow.Lifecycle.Cash, "FixedUnpaid");
            Equal(hGasRow.Quantity, "-7000"); Equal(hGasRow.Price, "4"); Equal(hGasRow.Amount, "-28000"); Equal(hGasRow.Paid, "-10000"); Equal(hGasRow.Outstanding, "-18000"); Equal(hGasRow.PresentValue, "-18000"); Equal(hGasRow.Lifecycle.Cash, "PartPaid");
            Equal(hInputs.Evaluate(cross, hCtx).RemainingValue.ToExactString(), "29000");

            // Equal-weight swapped prices (31 daily resets, all weight=1, prices 3 on day 0, 5 on day 1, 4 on days 2..30 -> exact avg 4, amount 400):
            // TermIdentity rejects swapped entries (day 0 <-> day 1) even though weights and exact total reconcile identically.
            var df = new CommodityLookupFixture(31, monthly: false);
            var dSwap = df.Swap(monthly: false);
            var dPlan = dSwap.Floating.GenerateDatedSchedule().Payments.Single();
            Equal(dPlan.Prices.Length, 31);
            var dUnit = PriceUnit.FromQuote(df.Quote);
            var dSnap = df.Snapshot.WithKnowledge(Guid.NewGuid(), df.Snapshot.ValuationAt);
            var dQty = new Quantity(ExactDecimal.Parse("100"), dSwap.UnitQuantity.Specification);
            var dZero = ExactMoney.Parse("0", dSwap.Currency);
            var dCompletions = dSwap.Sides.SelectMany((m, slot) => ((SidePaymentSchedule)m.Side.GenerateSchedule()).Payments
                .Select(p => new SwapPeriodCompletion(slot, p.DeliveryFrom, p.DeliveryTo, Utc(p.DeliveryTo), "date_only_utc_v1"))).ToImmutableArray();
            var dDet = new SettlementContribution(Guid.NewGuid(), 1, dPlan.DeliveryFrom, dPlan.DeliveryTo, 1, dPlan.PaymentAt,
                ExactMoney.Parse("400", dSwap.Currency), dZero);
            var dInputs = new SwapSettlementInputs(Guid.NewGuid(), Guid.NewGuid(), dQty, [dDet], dZero, dZero, dCompletions,
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            var dCtx = new SideValuationContext(df.Model.Build(dSnap, dSwap.DependenciesAt(dSnap)), new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted));
            var dIds = dSwap.Sides.Select(s => new SideScheduleIdentity(s.Side.Id, ScheduleDefinitionCompiler.Generate(s.Side).Manifest)).ToImmutableArray();
            var obs0 = new ObservationKey(Guid.NewGuid(), Guid.NewGuid());
            var obs1 = new ObservationKey(Guid.NewGuid(), Guid.NewGuid());
            var dailyPrices = dPlan.Prices.Select((term, idx) => new SwapDeterminationPriceEvidence(
                ExactUnitPrice.Parse(idx == 0 ? "3" : idx == 1 ? "5" : "4", dUnit), SchedulePriceState.Actual,
                idx == 0 ? ImmutableHashSet.Create(obs0) : idx == 1 ? ImmutableHashSet.Create(obs1) : ImmutableHashSet<ObservationKey>.Empty,
                one, SwapDeterminationPriceTermIdentity.FromTerm(term))).ToImmutableArray();
            var orderedEv = ImmutableArray.Create(new SwapDeterminationEvidence(1, dPlan.DeliveryFrom, dPlan.DeliveryTo,
                ExactMoney.Parse("400", dSwap.Currency), ExactMoney.Parse("400", dSwap.Currency), dailyPrices,
                ExactQuantity.FromQuantity(dQty), one));
            var dChecked = dInputs.InspectSchedules(dSwap, dCtx, dIds, Utc, orderedEv)[1];
            var dCalc = dChecked.Calculation(dChecked.Read(0, 4).Rows.Single().Key, 0, 128);
            Equal(dCalc.Rows.Single(r => r.Key == "reset:0").Lineage.Single(), obs0);
            Equal(dCalc.Rows.Single(r => r.Key == "reset:1").Lineage.Single(), obs1);
            var swappedDaily = dailyPrices.SetItem(0, dailyPrices[1]).SetItem(1, dailyPrices[0]);
            var swappedEv = ImmutableArray.Create(new SwapDeterminationEvidence(1, dPlan.DeliveryFrom, dPlan.DeliveryTo,
                ExactMoney.Parse("400", dSwap.Currency), ExactMoney.Parse("400", dSwap.Currency), swappedDaily,
                ExactQuantity.FromQuantity(dQty), one));
            Reject("side_schedule_inspection", () => dInputs.InspectSchedules(dSwap, dCtx, dIds, Utc, swappedEv));

            // Wrong price unit with ResolvedQuantity surfaces price-unit error before quantity comparison.
            var wrongUnit = new PriceUnit(dUnit.Currency, new ReferenceKey(dUnit.Quantity.Revision, "wrong_qty"), dUnit.Multiplier);
            var wrongUnitEv = ImmutableArray.Create(new SwapDeterminationEvidence(1, dPlan.DeliveryFrom, dPlan.DeliveryTo,
                ExactMoney.Parse("400", dSwap.Currency), ExactMoney.Parse("400", dSwap.Currency),
                [..dailyPrices.Select(p => p with { Price = ExactUnitPrice.Parse("4", wrongUnit), TermIdentity = null })],
                ExactQuantity.FromQuantity(new Quantity(ExactDecimal.Parse("100"), wrongUnit.Quantity)), one));
            try
            {
                dInputs.InspectSchedules(dSwap, dCtx, dIds, Utc, wrongUnitEv);
                throw new Exception("Wrong price unit must refuse.");
            }
            catch (MarketDataException e) when (e.Code == "side_schedule_inspection" && e.Message.Contains("unit and currency")) { }
        });

        return count;
    }

    private static void Equal<T>(T actual, T expected)
    { if (!Equals(actual, expected)) throw new Exception($"Expected {expected}, got {actual}"); }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MarketDataException e) when (e.Code == code) { return; }
        throw new Exception("Expected " + code);
    }
}
