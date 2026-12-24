internal sealed partial class PowerAcceptanceChecks
{
    private void SparkSpread()
    {
        Check("SP-01: gross spark spread earns 22 per MWh", () =>
            Equal(11000m, Dispatch(Plant(), [50], variableCost: "0").OperatingPv, "gross margin"));

        Check("SP-03: full output earns 19 per MWh after variable cost (margin, generation and fuel only)", () =>
        {
            var result = Dispatch(Plant(), [50]);
            Equal(9500m, result.OperatingPv, "operating margin");
            Equal(500m, result.ExpectedMwh, "generation MWh");
            Equal(3500m, result.ExpectedPurchasedFuel, "fuel MMBtu");
        });

        Check("SP-04: gas at 5 reduces the hourly margin by 3,500", () =>
            Equal(6000m, Dispatch(Plant(), [50], gas: 5).OperatingPv, "operating margin"));

        Check("SP-05: power at 51 increases the hourly margin by 500", () =>
            Equal(10000m, Dispatch(Plant(), [51]).OperatingPv, "operating margin"));

        Check("SP-06: heat rate of 8 increases fuel consumption", () =>
        {
            var result = Dispatch(Plant(heatRate: "8"), [50]);
            Equal(7500m, result.OperatingPv, "operating margin");
            Equal(4000m, result.ExpectedPurchasedFuel, "fuel MMBtu");
        });

        Check("SP-08: the plant stays offline at negative power prices (optimal dispatch only)", () =>
        {
            var result = Dispatch(Plant(), [-10]);
            Equal(0m, result.ExpectedStarts, "starts");
            Equal(0m, result.ExpectedMwh, "generation MWh");
            Equal(0m, result.OperatingPv, "operating margin");
        });
    }
}
