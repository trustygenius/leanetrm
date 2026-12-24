using System.Globalization;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;
using static OpenEtrm.MarketData.Power.Structured.ThermalTollExtrinsicSolvers;
using static PpaAcceptanceFixture;

internal sealed partial class PowerAcceptanceChecks
{
    private void Valuation()
    {
        Check("VAL-13: a two-hour notice has a separate cutoff for each start before hour 2", () =>
        {
            var cutoff = TimeSpan.FromHours(1);
            foreach (var policy in TollPolicies())
            {
                foreach (var (gap, first) in new[]
                {
                    (TimeSpan.FromMinutes(90), 1), (TimeSpan.FromMinutes(30), 2),
                    (cutoff, 1), (cutoff - TimeSpan.FromMicroseconds(1), 2)
                })
                {
                    var result = EvaluateBeforeOpen(policy, gap, lead: 2, minDown: 2, hours: 3);
                    for (int t = 0; t < 3; t++)
                        Equal(D(t == first ? "1" : "0"), result.ExpectedIntervals[t].ExpectedStartProbability,
                            $"{policy.Model} gap {gap} start at hour {t}");
                    Equal(first == 1 ? "19000" : "9500", result.OperatingPresentValue.ToExactString(),
                        "margin from the first feasible hour");
                }
            }
        });

        Check("VAL-13: the full notice applies through an outage even when the lead exceeds the horizon", () =>
        {
            foreach (var policy in TollPolicies())
            {
                // Only hour 1 is available. Its three-hour notice is due two hours before opening.
                foreach (var (minutes, starts) in new[] { (120, "1"), (119, "0") })
                {
                    var result = EvaluateBeforeOpen(policy, TimeSpan.FromMinutes(minutes), lead: 3, minDown: 1,
                        hours: 2, availability: t => t == 1 ? "500" : "0");
                    Equal(D(starts), result.ExpectedIntervals[1].ExpectedStartProbability, $"{policy.Model} gap {minutes}m");
                }
            }
        });

        Check("TM-17, VAL-08, VAL-12: hour 1 commitment precedes opening prices across all booked models", () =>
        {
            var at = thermal.BuildHorizon(1).Initial.At - TimeSpan.FromMinutes(90);
            var env = ThermalTollExtrinsicChecks.ThermalEnv.Create("50", "4", at);
            var plant = env.BuildTerms(minOut: "500", maxOut: "500", startupMax: "500", shutdownMax: "500",
                minUpHours: 1, minDownHours: 2, leadHours: 2, heatRate: "7", noLoad: "0", startupFuel: "0");
            foreach (var policy in TollPolicies())
            {
                // Fixed output and a single eligible hour. The forward margin is +0.10 or -0.10 per MWh.
                foreach (var (cost, starts) in new[] { ("21.9", "1"), ("22.1", "0") })
                {
                    var right = BookedToll(policy, plant, 2, "0.8", variableCost: cost, market: env, elapsedMinutes: 240);
                    var result = env.Evaluate(right);
                    Equal(D("0"), result.ExpectedIntervals[0].ExpectedStartProbability, "hour 0 cutoff passed");
                    Equal(D(starts), result.ExpectedIntervals[1].ExpectedStartProbability, $"{policy.Model} at cost {cost}");
                    var benchmark = Benchmark(right, env);
                    Equal(result.OperatingPresentValue, benchmark.PolicyOperatingPv, "same commitment without detail");
                    Equal(true, benchmark.PerfectForesightOperatingPv.CompareTo(benchmark.PolicyOperatingPv) > 0,
                        $"{policy.Model} only the benchmark can select profitable paths");
                }
            }
        });

        Check("TM-17: valuation-time notice binds before the first price observation on every booked model", () =>
        {
            // Fixed 500 MW makes the expected payoff of a binding start linear. The two
            // strikes straddle the forward, and both have profitable and loss-making paths.
            var plant = Plant(lead: 1) with { MinimumOutput = thermal.Mw("500") };
            foreach (var policy in TollPolicies())
            {
                foreach (var (cost, starts) in new[] { ("19", "1"), ("25", "0") })
                {
                    var right = BookedToll(policy, plant, 1, "0.8", variableCost: cost);
                    var detail = thermal.Evaluate(right);
                    Equal(D(starts), detail.ExpectedTotalStarts, $"{policy.Model} at cost {cost}");
                    // Committing before downtime begins must give the same decision on every path.
                    var fourHoursOffline = thermal.Evaluate(BookedToll(policy, plant, 1, "0.8",
                        variableCost: cost, elapsedMinutes: 240));
                    Equal(detail.ExpectedTotalStarts, fourHoursOffline.ExpectedTotalStarts, "same binding start");
                    Equal(detail.OperatingPresentValue, fourHoursOffline.OperatingPresentValue, "same opening value");
                    var benchmark = Benchmark(right);
                    Equal(detail.OperatingPresentValue, benchmark.PolicyOperatingPv, "same decision without detail");
                    Equal(true, benchmark.PerfectForesightOperatingPv.CompareTo(benchmark.PolicyOperatingPv) > 0,
                        $"{policy.Model} observing the opening price before notice would increase PV");
                }
            }
        });

        Check("TM-17: the opening LSMC instruction is frozen before held-out prices are drawn", () =>
        {
            var (grid, _, initial) = thermal.BuildHorizon(1, availableMw: _ => "500");
            var plant = Plant(lead: 1);
            var graph = BuildStateGraph(plant, initial, grid, plant.ConsumptionFuel, 3, default)
                .AtValuation(1d / (365 * 24));
            static TwoFactorPaths Prices(double high, double low) =>
                new([[1, -1]], [[0, 0]], [[high, low]], [[4, 4]]);
            // A binding start earns 500 × 69 on the high path and loses 200 × 21 on the low one.
            var evaluation = Prices(100, 10);
            var commit = TrainLsmc(graph, Prices(60, 20), [3], 1, default);
            var result = EvaluateLsmc(graph, evaluation, [3], commit, true, default);
            Equal(2d, result.Starts![0], "both opening starts");
            Equal(34500d, result.PathPvs[0], "full output");
            Equal(-4200d, result.PathPvs[1], "binding minimum output");
            var wait = TrainLsmc(graph, Prices(32, 20), [3], 1, default);
            Equal(0d, EvaluateLsmc(graph, evaluation, [3], wait, true, default).Starts![0],
                "profitable evaluation prices cannot reverse the decision to wait");
        });

        Check("TM-17: booked LSMC makes the same binding start on both sides of the price fork", () =>
        {
            // At cutoff the two paths have identical information. The first training mean is 50.
            // Delivery then reveals a persistent high or low price. Startup fuel costs 6,250 × 4.
            static TwoFactorPaths Fork(double high, double low) => new(
                [[0, 0], [1, -1], [1, -1], [1, -1], [1, -1]],
                [[0, 0], [0, 0], [0, 0], [0, 0], [0, 0]],
                [[50, 50], [high, low], [high, low], [high, low], [high, low]],
                [[4, 4], [4, 4], [4, 4], [4, 4], [4, 4]]);
            var (grid, _, initial) = thermal.BuildHorizon(5, availableMw: t => t == 0 ? "0" : "500");
            double[] costs = [3, 3, 3, 3, 3];
            var evaluation = Fork(100, 10);
            LsmcRollout Rollout(int lead, double trainingHigh)
            {
                var plant = Plant(lead: lead) with { ConsumptionFuel = thermal.FuelTerms("7", "0", "6250") };
                var graph = BuildStateGraph(plant, initial, grid, plant.ConsumptionFuel, 3, default);
                var training = Fork(trainingHigh, 5);
                Equal(false, training.SpotP[1].Intersect(evaluation.SpotP[1]).Any(), "disjoint delivery scenarios");
                var policy = TrainLsmc(graph, training, costs, 1, default);
                Equal(D("56500"), SimulationPerfectForesight(graph, evaluation, costs, default),
                    "with the path known at cutoff only the high branch starts");
                return EvaluateLsmc(graph, evaluation, costs, policy, true, default);
            }

            var binding = Rollout(1, 95);
            Equal(2d, binding.Starts![1], "both paths start");
            Equal(113000d, binding.PathPvs[0], "high path");
            Equal(-29200d, binding.PathPvs[1], "low path runs at minimum for one hour");
            Equal(41900d, binding.PathPvs.Average(), "binding policy PV");
            // A lower forecast changes the instruction. The same realized high price
            // can now prompt a new notice only for the following hour.
            var wait = Rollout(1, 65);
            Equal(0d, wait.Starts![1], "neither path starts");
            Equal(1d, wait.Starts[2], "later start on the high path");
            Equal(78500d, wait.PathPvs[0], "three high hours less startup");
            Equal(0d, wait.PathPvs[1], "low path stays offline");
            var immediate = Rollout(0, 95);
            Equal(1d, immediate.Starts![1], "only the high path starts");
            Equal(56500d, immediate.PathPvs.Average(), "immediate policy PV");
        });

        Check("VAL-08: booked LSMC reports held-out path value, distinct from training value", () =>
        {
            var model = TollPolicies().Single(p => p.TwoFactorLsmc is not null);
            var parameters = model.TwoFactorLsmc!;
            var plant = Plant(lead: 1);
            var instrument = BookedToll(model, plant, 2, "0.8", variableCost: "22");
            var grid = instrument.ExtrinsicSide.Intervals;
            var initial = instrument.ExtrinsicSide.InitialState;
            double[] costs = [22, 22];
            double[] years = [.. grid.Select(h => (h.Interval.Start - thermal.Snapshot.ValuationAt).TotalDays / 365)];
            var graph = BuildStateGraph(plant, initial, grid, plant.ConsumptionFuel, 3, default).AtValuation(years[0]);
            TwoFactorPaths Draw(long seed) => SimulateTwoFactorPaths(2, parameters.PathCount, seed, 2, 1,
                [50, 50], [4, 4], [0.8, 0.8], [0, 0], [0, 0], years, default);
            var training = Draw(parameters.Seed);
            var holdout = Draw(parameters.Seed ^ 0x517CC1B727220A95L);
            Equal(false, training.Up[0].Intersect(holdout.Up[0]).Any(), "disjoint initial power draws");
            var policy = TrainLsmc(graph, training, costs, parameters.BasisOrder, default);
            double Pv(TwoFactorPaths paths) =>
                EvaluateLsmc(graph, paths, costs, policy, false, default).PathPvs.Average();
            var reported = double.Parse(thermal.Evaluate(instrument).OperatingPresentValue.ToExactString(),
                CultureInfo.InvariantCulture);
            Equal(true, Math.Abs(Pv(holdout) - reported) < 1e-7, "independent evaluation PV");
            Equal(true, Math.Abs(Pv(training) - reported) > 1, "in-sample PV differs");
        });

        Check("VAL-12: perfect foresight is a separate upper benchmark on the same booked paths (short-horizon lattices and LSMC)", () =>
        {
            foreach (var policy in TollPolicies())
            {
                // Only the second hour is available. At a $53 break-even price both lattices
                // have children straddling the exercise threshold. Knowing the path at notice
                // is then worth exactly the same as being free to start at delivery.
                string Capacity(int t) => t == 0 ? "0" : "500";
                var instrument = BookedToll(policy, Plant(lead: 1), 2, "0.8", Capacity, "25");
                var result = Benchmark(instrument);
                Equal(thermal.Evaluate(instrument).OperatingPresentValue, result.PolicyOperatingPv, policy.Model);
                var immediate = thermal.Evaluate(BookedToll(policy, Plant(), 2, "0.8", Capacity, "25"));
                var difference = result.PerfectForesightOperatingPv.Subtract(immediate.OperatingPresentValue);
                Equal(true, Math.Abs(decimal.Parse(difference.ToExactString(), CultureInfo.InvariantCulture)) < 0.000001m,
                    $"{policy.Model} perfect foresight matches immediate exercise");
                Equal(true, result.PerfectForesightOperatingPv.CompareTo(result.PolicyOperatingPv) > 0,
                    $"{policy.Model} benchmark {result.PerfectForesightOperatingPv.ToExactString()} versus policy {result.PolicyOperatingPv.ToExactString()}");
                // Commit forty days ahead. Four hours offline at delivery leave time for the one-hour notice.
                var early = Benchmark(BookedToll(policy, Plant(lead: 1), 2, "0", elapsedMinutes: 240));
                Equal(ExactMoney.Parse("19000", thermal.Currency), early.PolicyOperatingPv,
                    "advance commitment earns both profitable hours");
                Equal(early.PolicyOperatingPv, early.PerfectForesightOperatingPv, "zero volatility with advance commitment");
                var flat = Benchmark(BookedToll(policy, Plant(lead: 1), 2, "0"));
                Equal(ExactMoney.Parse("19000", thermal.Currency), flat.PerfectForesightOperatingPv,
                    "valuation-time notice allows both profitable hours");
                Equal(flat.PolicyOperatingPv, flat.PerfectForesightOperatingPv, "zero volatility");
            }
        });

        Check("VAL-12: exact lattice benchmark respects the work limit independently of pricing", () =>
        {
            var model = TollPolicies().Single(p => p.TwoFactorLattice is not null);
            var instrument = BookedToll(model, Plant(lead: 1), 9, "0.5");
            Equal(9, thermal.Evaluate(instrument).ExpectedIntervals.Length, "ordinary lattice horizon");
            try { Benchmark(instrument); }
            catch (MarketDataException error) when (error.Code == "thermal_toll_extrinsic_work") { return; }
            throw new InvalidOperationException("Expected a bounded-work refusal for full path enumeration.");
        });
    }

    private ThermalTollBenchmark Benchmark(ThermalTollExtrinsicInstrument instrument,
        ThermalTollExtrinsicChecks.ThermalEnv? market = null)
    {
        var env = market ?? thermal;
        var build = env.Model.Build(env.Snapshot, instrument.Dependencies);
        return ThermalTollBenchmark.Evaluate(instrument, build, new ExplicitDiscounting(D("1"),
            DiscountFactorSource.Undiscounted));
    }
}
