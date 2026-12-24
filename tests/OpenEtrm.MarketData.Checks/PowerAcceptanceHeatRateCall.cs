using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Temporal;

internal sealed partial class PowerAcceptanceChecks
{
    private void HeatRateCalls()
    {
        static LatticeDecimal Price(string value) => LatticeDecimal.Parse(value);
        void Payoff(string name, string power, string perMwh, string total)
        {
            Check($"{name} (zero-volatility valuation only)", () =>
            {
                // One year, no discounting, zero volatility on both legs. Converted gas costs 7 x 4.
                var unit = KirkSpreadCall.UnitPrice(new(Price(power), Price("28"), Price("3"),
                    Price("0"), Price("0"), Price("0"), Price("1"), Price("1")));
                Equal(Price(perMwh), unit, "payoff per MWh");
                Equal(Price(total), unit * Price("8000"), "payoff for 8,000 MWh");
            });
        }

        Payoff("HR-01: heat-rate call at power 50", "50", "19", "152000");
        Payoff("HR-02: heat-rate call at the conversion cost of 31", "31", "0", "0");
        Payoff("HR-03: heat-rate call below conversion cost at 20", "20", "0", "0");
        Payoff("HR-05: heat-rate call at power 100", "100", "69", "552000");

        Check("HR-14: the exercise contract selects the gas reference independently of the power day (engine)", () =>
        {
            var f = thermal.Fixture;
            var day = new DateOnly(2041, 1, 4);
            var calendar = new PaymentCalendar(f.R("business_days"),
                DateSet.Create(day.AddDays(-1), day.AddDays(1), [day.AddDays(-1), day]));
            var rule = new HeatRateCallExerciseRule(1, new(11, 0), calendar, HeatRateCallExerciseRule.BusinessDayLead)
            {
                FuelGasDay = new(CentralClock())
            };
            var payment = new PaymentRule(PaymentFrequency.Monthly, PaymentDateRule.DaysAfterPeriodEnd, 1, null,
                PaymentDayBasis.CalendarDays, null, DateRoll.Unadjusted, null, PaymentRule.Implementation);
            var power = new HeatRateCallCurve(thermal.PowerCurve, [DayContract(10, day)]);
            var gas = new HeatRateCallCurve(thermal.FuelCurve, [DayContract(2, day), DayContract(1, day.AddDays(-1))]);
            HeatRateCallExercise Exercise(int start, int end, int? lag = null, HeatRateCallCurve? fuel = null) => HeatRateCallSchedule.Expand(
                new(day, day.AddDays(1), EasternClock(), 60, new(BlockMembership.Peak, new(start, end, false), []),
                    thermal.PowerSpec, thermal.EnergySpec),
                rule with { GasIndexLagDays = lag }, payment, power, fuel ?? gas).Single();

            var early = Exercise(7, 10);
            var late = Exercise(10, 23);
            Equal(f.K(1), early.Fuel.Contract, "before the gas boundary");
            Equal(f.K(2), late.Fuel.Contract, "at the gas boundary");
            Equal(f.K(2), Exercise(7, 10, 0).Fuel.Contract, "explicit same-day index");
            var lagged = Exercise(7, 23, 1);
            Equal(new CurveRequest(thermal.FuelCurve, f.K(1)), lagged.Fuel, "prior calendar day's gas");
            Equal(new CurveRequest(thermal.PowerCurve, f.K(10)), lagged.Power, "delivery day's power");
            Equal(ExactDecimal.Parse("16"), lagged.EnergyPerUnit, "daily MWh per MW");
            Equal(early.ExerciseAt, lagged.ExerciseAt, "unchanged exercise cutoff");
            var package = DayContract(3, day.AddDays(-1)) with { DeliveryTo = day.AddDays(1) };
            Equal(package.Key, Exercise(7, 23, fuel: gas with { Contracts = [package] }).Fuel.Contract,
                "one dated contract covering both gas days");
            RefuseFuel("heat_rate_call_schedule", () => Exercise(7, 23));
            RefuseFuel("heat_rate_call_schedule", () => Exercise(7, 23, 2));
            RefuseFuel("heat_rate_call_schedule", () => Exercise(7, 23, -1));
            var wrongRevision = package with { Key = new(new(f.Revision.CatalogId, Guid.NewGuid()), package.Key.Id) };
            RefuseFuel("heat_rate_call_schedule", () => Exercise(7, 23, 1, gas with { Contracts = [wrongRevision] }));
        });
    }
}
