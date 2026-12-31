namespace OpenEtrm.MarketData.Power;

/// <summary>The market whose hourly prices settle power delivered at a location.</summary>
public enum PowerMarket { DayAhead = 1, RealTime }

public static class PowerMarkets
{
    public static string Code(PowerMarket market) => market switch
    {
        PowerMarket.DayAhead => "DA",
        PowerMarket.RealTime => "RT",
        _ => throw Unknown()
    };

    public static PowerMarket Parse(string? code) => code switch
    {
        "DA" => PowerMarket.DayAhead,
        "RT" => PowerMarket.RealTime,
        _ => throw Unknown()
    };

    private static MarketDataException Unknown() => new("power_market", "Choose the day-ahead or the real-time market.");
}
