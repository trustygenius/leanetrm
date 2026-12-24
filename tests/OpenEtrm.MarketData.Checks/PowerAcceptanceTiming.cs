using System.Collections.Immutable;
using OpenEtrm.MarketData.Power.Structured;

internal sealed partial class PowerAcceptanceChecks
{
    private void Timing()
    {
        Check("TM-17: scenario tree only, binding notice precedes the price split", () =>
        {
            // One cutoff observation, then four hours at either 100 or 10 with equal probability.
            ImmutableArray<ThermalPriceNode> continuation = [new(0, 1, 100, 4), new(1, 1, 10, 4)];
            ImmutableArray<ThermalPriceNode>[] tree =
            [
                [new(-1, 1, 10, 4)],
                [new(0, 0.5m, 100, 4), new(0, 0.5m, 10, 4)],
                continuation, continuation, continuation
            ];
            ThermalScenarioResult WithNotice(int hours) => PriceTree(Plant(lead: hours), tree,
                startup: 25000, variableCost: "3", availableMw: "500", levels: 3);

            var binding = WithNotice(1);
            Equal(1m, binding.ExpectedStarts, "starts with notice");
            Equal(41900m, binding.OperatingPv, "value with notice");
            var immediate = WithNotice(0);
            Equal(0.5m, immediate.ExpectedStarts, "starts without notice");
            Equal(56500m, immediate.OperatingPv, "value without notice");
        });
    }
}
