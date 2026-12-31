using OpenEtrm.MarketData.Power;

namespace OpenEtrm.MarketData.Trading;

// What a stored delivery schedule looks up at its location: the attribute delivered and, where the contract names it, the market.
internal static class PhysicalPriceCoordinate
{
    internal static string For(ValuedAttribute attribute, PowerMarket? market = null) => (attribute, market) switch
    {
        (ValuedAttribute.Energy, null) => "energy",
        (ValuedAttribute.Energy, { } named) => "energy_" + PowerMarkets.Code(named),
        (ValuedAttribute.Certificate, null) => "certificate",
        (ValuedAttribute.Capacity, null) => "capacity",
        _ => throw Unsupported()
    };

    internal static (ValuedAttribute Attribute, PowerMarket? Market) Read(string? coordinate) => coordinate switch
    {
        "energy" => (ValuedAttribute.Energy, null),
        "energy_DA" => (ValuedAttribute.Energy, PowerMarket.DayAhead),
        "energy_RT" => (ValuedAttribute.Energy, PowerMarket.RealTime),
        "certificate" => (ValuedAttribute.Certificate, null),
        "capacity" => (ValuedAttribute.Capacity, null),
        _ => throw Unsupported()
    };

    private static MarketDataException Unsupported() =>
        new("side_market_sources", "The physical price attribute is unsupported.");
}
