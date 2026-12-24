using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power.Structured;
using static PpaAcceptanceFixture;

internal sealed partial class PowerAcceptanceChecks
{
    internal static void RunRedispatch()
    {
        var suite = new PowerAcceptanceChecks();
        suite.Redispatch();
        Console.WriteLine($"{suite.passed} redispatch checks passed.");
    }

    private void Redispatch()
    {
        Check("RT-07: settling the shortfall saves 8,000 when fuel is avoidable", () =>
        {
            var result = ThermalRedispatch.Optimize(Offer("15"));
            Equal("9500", result.Supplied.Net.ToExactString(), "generate");
            Equal("17500", result.Recommended.Net.ToExactString(), "settle");
            Equal("8000", result.Benefit.ToExactString(), "benefit");
            Equal("0", result.Recommended.Dispatch.Energy.ToExactString(), "MWh");
            var row = result.Recommended.Lines.Single();
            Equal("25000", row.DayAhead.ToExactString(), "award");
            Equal("-7500", row.Deviation.ToExactString(), "shortfall");
        });

        Check("RT-07: non-refundable gas leaves only O&M avoidable", () =>
        {
            var input = Prepaid("0");
            // Start the comparison from a proposed shutdown. The 14,000 purchase is sunk either way.
            var stop = input.Plan[0] with { Commitment = ThermalCommitment.Offline, Output = thermal.Mw("0") };
            var result = ThermalRedispatch.Optimize(input with { Plan = [stop] });
            Equal("3500", result.Supplied.Net.ToExactString(), "idle");
            Equal("9500", result.Recommended.Net.ToExactString(), "generate");
            Equal("6000", result.Benefit.ToExactString(), "benefit of generating");
        });

        Check("RT-07: reselling unused gas at 3 saves 4,500", () =>
        {
            var result = ThermalRedispatch.Optimize(Prepaid("3"));
            Equal("9500", result.Supplied.Net.ToExactString(), "generate");
            Equal("14000", result.Recommended.Net.ToExactString(), "settle and resell");
            Equal("4500", result.Benefit.ToExactString(), "benefit of stopping");
        });

        Check("RT-07: a must-run unit can reduce to 200 MW", () =>
        {
            var input = Offer("15");
            var result = ThermalRedispatch.Optimize(input with
            {
                Steps = [input.Steps[0] with { Authority = RedispatchAuthority.MustRun }]
            });
            Equal("200", result.Recommended.Dispatch.Energy.ToExactString(), "MWh");
            Equal("14300", result.Recommended.Net.ToExactString(), "constrained margin");
            Equal("4800", result.Benefit.ToExactString(), "limited saving");
        });

        Check("RT-07: no authority to reduce means no alternative", () =>
        {
            var input = Offer("-20");
            var result = ThermalRedispatch.Optimize(input with
            {
                Steps = [input.Steps[0] with { Authority = RedispatchAuthority.FollowPlan }]
            });
            Equal("500", result.Recommended.Dispatch.Energy.ToExactString(), "instructed MWh");
            Equal("0", result.Benefit.ToExactString(), "no discretion");
        });

        Check("RT-07: gas imbalance charges apply on both sides of the nomination", () =>
        {
            var input = Offer("15");
            var (date, gas) = input.Gas.Single();
            var result = ThermalRedispatch.Optimize(input with
            {
                Gas = input.Gas.SetItem(date, gas with { ImbalancePenalty = GasPrice("3") }),
                Steps = [input.Steps[0] with { NominatedFuel = thermal.FuelQ("2100") }]
            });
            Equal("5300", result.Supplied.Net.ToExactString(), "excess burn");
            Equal("300", result.Recommended.Dispatch.Energy.ToExactString(), "balanced MWh");
            Equal("12700", result.Recommended.Net.ToExactString(), "balanced margin");
        });

        Check("RT-07: the contractual penalty ends at the award", () =>
        {
            var input = Offer("15");
            var step = input.Steps[0] with { Award = thermal.Mw("300"), ShortfallPenalty = PowerPrice("17") };
            var result = ThermalRedispatch.Optimize(input with { Steps = [step] });
            Equal("300", result.Recommended.Dispatch.Energy.ToExactString(), "avoid penalty");
            Equal("5700", result.Recommended.Net.ToExactString(), "meet award");
            Equal("2500", result.Supplied.Net.ToExactString(), "no credit above award");
        });

        Check("RT-07: stopping and restarting must pay for both transitions", () =>
        {
            var input = Offer("15", "80") with
            {
                Terms = Plant() with { MinimumOutput = thermal.Mw("500") },
                ShutdownCost = Cash("3500"), StartupCost = Cash("5000")
            };
            var stay = ThermalRedispatch.Optimize(input);
            Equal("0", stay.Benefit.ToExactString(), "8,500 exceeds one hour's saving");
            var cycle = ThermalRedispatch.Optimize(input with { StartupCost = Cash("4000") });
            Equal("500", cycle.Benefit.ToExactString(), "8,000 less 7,500");
            Equal(true, cycle.Recommended.Dispatch.Rows[0].Stopped, "stop");
            Equal(true, cycle.Recommended.Dispatch.Rows[1].Started, "restart");
        });

        Check("RT-13: a 300 MW award leaves 200 MW for real-time sales", () =>
        {
            var input = Offer("80");
            var step = input.Steps[0] with { Award = thermal.Mw("300") };
            var plan = input.Plan[0] with { Output = thermal.Mw("300") };
            var result = ThermalRedispatch.Optimize(input with { Plan = [plan], Steps = [step] });
            Equal("500", result.Recommended.Dispatch.Energy.ToExactString(), "MWh");
            Equal("16000", result.Recommended.Lines.Single().Deviation.ToExactString(), "real-time revenue");
            Equal("15500", result.Recommended.Net.ToExactString(), "31,000 less 15,500");
            Equal("9800", result.Benefit.ToExactString(), "incremental margin");
        });

        Check("E2E-04 step 8: reoptimize remaining hours at the updated gas-day prices", () =>
        {
            // Midnight UTC in January. The first 15 hours use the preceding Central gas day.
            var input = Offer([.. Enumerable.Repeat("31", 16)]);
            var first = input.Gas.Keys.Min();
            var second = first.AddDays(1);
            var result = ThermalRedispatch.Optimize(input with
            {
                Gas = input.Gas.SetItem(first, input.Gas[first] with { Purchase = GasPrice("3") })
                    .SetItem(second, input.Gas[second] with { Purchase = GasPrice("5") })
            });
            Equal("7500", result.Recommended.Dispatch.Energy.ToExactString(), "15 profitable hours");
            Equal("3500", result.Benefit.ToExactString(), "stop at the boundary");
            Equal(second, result.Recommended.Lines[^1].GasDay, "new price applies at 09:00 Central");
        });

        Check("E2E-04 step 8: updated prices cannot cancel a binding start or backdate notice", () =>
        {
            var input = Offer("80", "80", "80");
            var (_, plan, initial) = thermal.BuildHorizon(3, availableMw: _ => "500");
            var free = input with { Terms = Plant(lead: 2), Initial = initial, Plan = plan };
            var result = ThermalRedispatch.Optimize(free);
            Equal("500", result.Recommended.Dispatch.Energy.ToExactString(), "first legal start at hour two");
            Equal(initial.At, result.Recommended.Dispatch.Rows[2].StartupInstructionAt, "issue now");

            var committed = plan[1] with
            {
                Commitment = ThermalCommitment.Online, Output = thermal.Mw("500"),
                StartupInstructionAt = initial.At.AddHours(-1)
            };
            var binding = ThermalRedispatch.Optimize(free with
            {
                Plan = [plan[0], committed, plan[2]],
                Steps = [.. free.Steps.Select(s => s with { RealTime = PowerPrice("-20") })]
            });
            var row = binding.Recommended.Dispatch.Rows[1];
            Equal(true, row.Started, "binding start");
            Equal(thermal.Mw("200"), row.Output, "remaining flexibility");
            Equal(committed.StartupInstructionAt, row.StartupInstructionAt, "preserve notice");
        });

        Check("RT-07: a quarter-hour start pays for start fuel once and no-load fuel by duration", () =>
        {
            var input = Offer("80");
            var start = input.Initial.At;
            var interval = input.Plan[0].Interval with { End = start.AddMinutes(15) };
            var idle = input.Plan[0] with
            {
                Interval = interval, Commitment = ThermalCommitment.Offline, Output = thermal.Mw("0")
            };
            var step = input.Steps[0];
            var result = ThermalRedispatch.Optimize(input with
            {
                Terms = Plant(minUp: 0) with
                {
                    IntervalMinutes = 15, ConsumptionFuel = thermal.FuelTerms("7", "40", "120")
                },
                Initial = input.Initial with { Commitment = ThermalCommitment.Offline, PreviousOutput = idle.Output },
                Plan = [idle], Steps = [step with { Grid = step.Grid with { Interval = interval } }],
                StartupCost = Cash("100")
            });
            Equal("-3750", result.Supplied.Net.ToExactString(), "idle margin");
            Equal("125", result.Recommended.Dispatch.Energy.ToExactString(), "MWh");
            Equal("1005", result.Recommended.Dispatch.ConsumptionFuel.ToExactString(), "875 + 10 + 120");
            Equal("1755", result.Recommended.Net.ToExactString(), "6,250 less fuel, O&M and start");
        });

        Check("E2E-04 step 8: a later instruction rules out an immediate stop", () =>
        {
            var input = Offer("-20", "-20");
            var result = ThermalRedispatch.Optimize(input with
            {
                Terms = Plant() with
                {
                    RampDownMwPerHour = D("200"), RampUpMwPerHour = D("100"), StartupMaximumOutput = thermal.Mw("200")
                },
                Plan = [input.Plan[0], input.Plan[1] with { Output = thermal.Mw("325") }],
                Steps = [input.Steps[0], input.Steps[1] with { Authority = RedispatchAuthority.FollowPlan }]
            });
            var rows = result.Recommended.Dispatch.Rows;
            Equal(thermal.Mw("300"), rows[0].Output, "ramp down without stopping");
            Equal(thermal.Mw("325"), rows[1].Output, "retain instruction between dispatch levels");
            Equal("10200", result.Benefit.ToExactString(), "200 MWh saved at 51");
        });

        Check("RT-07: refuse missing or inconsistent redispatch inputs", () =>
        {
            var input = Offer("15");
            var step = input.Steps[0];
            void Refuse(ThermalRedispatchInputs bad)
            {
                try { ThermalRedispatch.Optimize(bad); }
                catch (MarketDataException e) when (e.Code == "thermal_redispatch_input") { return; }
                throw new InvalidOperationException("Expected a redispatch input refusal.");
            }
            Refuse(input with { Gas = input.Gas.Clear() });
            Refuse(input with { Steps = [step with { Authority = default }] });
            Refuse(input with { Steps = [step with { Award = thermal.Mw("-1") }] });
            Refuse(input with { Steps = [step with { Award = thermal.FuelQ("500") }] });
            Refuse(input with { Steps = [step with { ShortfallPenalty = PowerPrice("-1") }] });
            Refuse(input with { Steps = [step with { RealTime = GasPrice("15") }] });
            Refuse(input with { Steps = [step with { NominatedFuel = thermal.FuelQ("-1") }] });
            Refuse(input with { Terms = input.Terms with { MinimumOutput = thermal.Mw("200.0000001") } });
            Refuse(input with { Steps = [step with { Grid = step.Grid with { Available = thermal.Mw("400") } }] });
            Refuse(input with { StartupCost = Cash("-1") });
        });
    }

    private ThermalRedispatchInputs Prepaid(string resale)
    {
        var input = Offer("15");
        var (date, gas) = input.Gas.Single();
        return input with
        {
            Steps = [input.Steps[0] with { PrepaidFuel = thermal.FuelQ("3500") }],
            Gas = input.Gas.SetItem(date, gas with { Resale = GasPrice(resale) })
        };
    }

    private UnitPrice PowerPrice(string price) => new(D(price), PriceUnit.FromQuote(thermal.PowerQuote));
    private UnitPrice GasPrice(string price) => new(D(price), PriceUnit.FromQuote(thermal.FuelQuote));
    private Money Cash(string amount) => new(D(amount), thermal.Currency);

    private ThermalRedispatchInputs Offer(params string[] prices)
    {
        var (grid, plan, initial) = thermal.BuildHorizon(prices.Length, ThermalCommitment.Online,
            previousOutput: "500", availableMw: _ => "500");
        var clock = new ThermalGasDay(CentralClock());
        var gas = new ThermalRedispatchGas(GasPrice("4"), GasPrice("4"), GasPrice("0"), GasPrice("0"));
        var days = grid.Select(g => clock.FlowDate(g.Interval)).Distinct().ToImmutableDictionary(d => d, _ => gas);
        return new(Plant(), initial, plan, 4, PowerPrice("3"), Cash("0"), Cash("0"), clock, days,
            [.. grid.Select((g, i) => new ThermalRedispatchStep(g, thermal.Mw("500"), PowerPrice("50"),
                PowerPrice(prices[i]), RedispatchAuthority.Flexible, PowerPrice("0"), thermal.FuelQ("0"), thermal.FuelQ("0")))]);
    }
}
