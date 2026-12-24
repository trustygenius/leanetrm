using OpenEtrm.MarketData;

internal sealed partial class PowerAcceptanceChecks
{
    private void Toll()
    {
        Check("TL-08: available capacity limits generation to 400 MW", () =>
        {
            var result = Dispatch(Plant(), [50], availableMw: "400");
            Equal(400m, result.ExpectedMwh, "available MWh");
            Equal(7600m, result.OperatingPv, "operating margin");
        });

        Check("TL-11: derating leaves the full 500 MW available when the limit lifts", () =>
        {
            var plant = Plant();
            var derated = Dispatch(plant, [50], availableMw: "400");
            Equal(400m, derated.ExpectedMwh, "derated MWh");
            Equal(7600m, derated.OperatingPv, "derated margin");
            Equal(500m, Dispatch(plant, [50], availableMw: "500").ExpectedMwh, "full output MWh");
        });

        Check("TL-13: three profitable hours cover the 25,000 startup cost", () =>
        {
            decimal[] margins = [0, 0, 3500, 13000];
            for (var hours = 1; hours <= margins.Length; hours++)
            {
                decimal[] prices = [.. Enumerable.Repeat(50m, hours), 0, 0];
                var result = Dispatch(Plant(), prices, startup: 25000);
                Equal(margins[hours - 1], result.OperatingPv, $"margin for {hours} profitable hours");
            }
        });

        Check("TL-15: maximum generation holds at a power price of 1,000", () =>
            Equal(500m, Dispatch(Plant(), [1000]).ExpectedMwh, "generation MWh"));

        Check("TL-16: a 100 MW hourly ramp gives 200, 300, 400 and 500 MW", () =>
        {
            var ramped = Plant() with
            {
                StartupMaximumOutput = thermal.Mw("200"),
                RampUpMwPerHour = ExactDecimal.Parse("100"),
                RampDownMwPerHour = ExactDecimal.Parse("100")
            };
            // The solver returns totals. Check each prefix of the flat profitable horizon.
            Equal(200m, Dispatch(ramped, [50], levels: 4).ExpectedMwh, "first hour MWh");
            Equal(500m, Dispatch(ramped, [50, 50], levels: 4).ExpectedMwh, "two hours MWh");
            Equal(900m, Dispatch(ramped, [50, 50, 50], levels: 4).ExpectedMwh, "three hours MWh");
            var result = Dispatch(ramped, [50, 50, 50, 50], levels: 4);
            Equal(1400m, result.ExpectedMwh, "four hours MWh");
            Equal(26600m, result.OperatingPv, "four hours margin");
        });

        Check("TL-17: four-hour minimum run requires a loss-making final hour", () =>
        {
            decimal[] prices = [50, 50, 50, 0];
            var result = Dispatch(Plant(minUp: 4), prices);
            Equal(1700m, result.ExpectedMwh, "generation MWh");
            Equal(22300m, result.OperatingPv, "constrained margin");
            Equal(28500m, Dispatch(Plant(minUp: 1), prices).OperatingPv, "unconstrained margin");
        });

        Check("TL-18: three-hour minimum downtime prevents a restart after two hours", () =>
        {
            decimal[] prices = [50, 0, 0, 50];
            var constrained = Dispatch(Plant(minDown: 3), prices);
            Equal(1m, constrained.ExpectedStarts, "constrained starts");
            Equal(9500m, constrained.OperatingPv, "constrained margin");
            var restart = Dispatch(Plant(minDown: 2), prices);
            Equal(2m, restart.ExpectedStarts, "permitted starts");
            Equal(19000m, restart.OperatingPv, "margin with restart");
        });
    }
}
