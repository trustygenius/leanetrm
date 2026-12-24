using OpenEtrm.MarketData.Options;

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
    }
}
