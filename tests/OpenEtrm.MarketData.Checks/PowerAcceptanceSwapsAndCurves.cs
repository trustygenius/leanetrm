using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;
using static PpaAcceptanceFixture;

internal sealed partial class PowerAcceptanceChecks
{
    private void SwapsAndCurves()
    {
        var january = new PpaAcceptanceFixture(month: new(2027, 1, 1));
        var physical = january.Physical(strike: "50",
            hours: new(BlockMembership.Peak, new(7, 23, false), [new(2027, 1, 1)]));
        var known = At("2027-06-01T00:00:00Z");
        var market = january.Market(january.From.AddDays(-1), known, energy: "60", flatReplacement: true);
        var energy = (FlatIntervalCurve)market.Curves[january.C("synthetic_energy")].Curve;
        var curve = energy with
        {
            ActualRule = new("interval_end", 0, IntervalActualRule.PjmDayAheadReplay) { ReleaseClock = january.Clock }
        };

        // Replay the same captured history at each valuation. Only 4 January moves away from 60.
        var firstPeakDay = new DateOnly(2027, 1, 4);
        var actuals = january.Hours.Where(h => h.OperatingDate <= firstPeakDay.AddDays(1))
            .Select(h => new IntervalActual(h.Start, h.End,
                new(D(h.OperatingDate == firstPeakDay ? "80" : "60"), january.EnergyPrice), known, Guid.NewGuid(), 1))
            .ToArray();

        ValueMeasureSet AtValuation(DateTimeOffset at)
        {
            var snapshot = market.Snapshot with { Id = Guid.NewGuid(), ValuationAt = at, MarketCutoff = at };
            var prepared = PreparedCurve.Prepare(curve, [(january.From, january.To)], [], actuals, at, known);
            var replay = market with
            {
                Snapshot = snapshot,
                Build = market.Model.Build(snapshot, prepared.Dependencies(january.Month)),
                Curves = new Dictionary<CurveKey, PreparedCurve> { [curve.Key] = prepared }
            };
            return ValuePpa(january, replay, physical, january.To, capacityMw: "50");
        }

        var opening = AtValuation(At("2026-12-31T18:00:00Z"));
        Check("SW-21: physical path values January peak hours before release", () =>
        {
            var delivery = opening.Rows.Where(row => row.Kind == ComponentKind.Delivery).ToArray();
            Equal(320, delivery.Length, "delivery hours");
            var energyMwh = delivery.Select(row => row.Quantity).Aggregate((sum, next) => sum.Add(next));
            Equal(ExactQuantity.Parse("16000", january.Energy.Key), energyMwh, "January MWh");
            Equal("160000", opening.ValueExcludingOverdue.ToExactString(), "opening value");
        });

        Check("SW-22: physical path fixes 4 January once and realises it on delivery", () =>
        {
            // 13:30 Eastern on 3 January is the day-ahead release for 4 January.
            var release = At("2027-01-03T18:30:00Z");
            var before = AtValuation(release.AddSeconds(-1));
            Equal("160000", before.ValueExcludingOverdue.ToExactString(), "value just before release");
            var released = AtValuation(release);
            Equal("176000", released.ValueExcludingOverdue.ToExactString(), "released value");
            var change = PpaContractualChange.Calculate(opening, released);
            Equal("16000", change.Change.ToExactString(), "value change");
            Equal("16000", change.Fixing.ToExactString(), "fixing contribution");
            Equal("0", change.ForwardMarks.ToExactString(), "forward marks");
            Equal("0", change.CaptureCorrections.ToExactString(), "capture corrections");
            Equal(16, change.FixingIntervals, "newly fixed hours");
            Equal(304, change.RemainingForwardIntervals, "forward hours");

            var day = released.Rows.Where(row => row.Interval.OperatingDate == firstPeakDay).ToArray();
            var delivery = day.Where(row => row.Kind == ComponentKind.Delivery).ToArray();
            Equal(16, delivery.Count(row => row.PriceComponents.Single().State == RowPriceState.Actual),
                "4 January actual hours");
            var mwh = delivery.Select(row => row.Quantity).Aggregate((sum, next) => sum.Add(next));
            Equal(ExactQuantity.Parse("800", january.Energy.Key), mwh, "4 January MWh");
            ExactMoney Amount(ComponentKind kind) => day.Where(row => row.Kind == kind)
                .Select(row => row.Amount).Aggregate((sum, next) => sum.Add(next));
            Equal("64000", Amount(ComponentKind.Delivery).ToExactString(), "4 January delivery");
            Equal("-40000", Amount(ComponentKind.Payment).ToExactString(), "4 January strike");

            var delivered = AtValuation(At("2027-01-05T05:30:00Z"));
            Equal("24000", delivered.Classes[EconomicClass.Realised].ToExactString(), "realised value");
            Equal("152000", delivered.Classes[EconomicClass.Unrealised].ToExactString(), "unrealised value");
        });
    }
}
