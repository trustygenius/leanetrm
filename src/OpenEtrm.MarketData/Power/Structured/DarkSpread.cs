using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace OpenEtrm.MarketData.Power.Structured;

[JsonConverter(typeof(JsonStringEnumConverter<DarkSpreadKind>))]
public enum DarkSpreadKind { Dark = 1, CleanDark }

[JsonConverter(typeof(JsonStringEnumConverter<SpreadPayoff>))]
public enum SpreadPayoff { Swap = 1, Call, Put }

/// <summary>Joint settlement prices in one currency. Delivered coal is quoted per metric tonne.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DarkSpreadCase(
    [property: JsonRequired] decimal Probability,
    [property: JsonRequired] decimal PowerPerMwh,
    [property: JsonRequired] decimal CoalPerTonne,
    decimal? CarbonPerTonneCo2);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DarkSpreadTrade(
    [property: JsonRequired] DarkSpreadKind Kind,
    [property: JsonRequired] SpreadPayoff Payoff,
    [property: JsonRequired] string Currency,
    [property: JsonRequired] decimal SignedMwh,
    [property: JsonRequired] decimal StrikePerMwh,
    [property: JsonRequired] decimal ThermalMwhPerTonne,
    [property: JsonRequired] decimal Efficiency,
    decimal? TonnesCo2PerMwh,
    [property: JsonRequired] decimal DiscountFactor,
    [property: JsonRequired] ImmutableArray<DarkSpreadCase> Cases);

public sealed record DarkSpreadResult(string Model, string Currency, decimal ForwardSpread,
    decimal ExpectedCoalCostPerMwh, decimal ExpectedCarbonCostPerMwh, decimal ExpectedPayoffPerMwh,
    decimal PresentValue, decimal IntrinsicPv, decimal ExtrinsicPv);

/// <summary>Single-fixing, cash-settled spread products under supplied joint pricing weights.</summary>
public static class DarkSpread
{
    public const string Model = "dark_spread_joint_cases_v1";

    private static MarketDataException Invalid(string message) => new("dark_spread_input", message);

    public static DarkSpreadResult Price(DarkSpreadTrade trade)
    {
        if (trade is null || !Enum.IsDefined(trade.Kind) || !Enum.IsDefined(trade.Payoff)
            || trade.Currency is not { Length: 3 } || trade.Currency.Any(c => c is < 'A' or > 'Z')
            || trade.Efficiency is <= 0 or > 1 || trade.ThermalMwhPerTonne <= 0
            || trade.SignedMwh == 0 || trade.DiscountFactor <= 0
            || trade.Cases.IsDefaultOrEmpty || trade.Cases.Length > 16384)
            throw Invalid("Specify a spread product, one currency, signed MWh, positive conversion, discount and joint prices.");
        var clean = trade.Kind == DarkSpreadKind.CleanDark;
        if (clean ? trade.TonnesCo2PerMwh is not > 0 : trade.TonnesCo2PerMwh.HasValue)
            throw Invalid("Specify positive CO2 tonnes per electric MWh only for a clean dark spread.");

        decimal Payoff(decimal margin) => trade.Payoff switch
        {
            SpreadPayoff.Swap => margin - trade.StrikePerMwh,
            SpreadPayoff.Call => Math.Max(margin - trade.StrikePerMwh, 0),
            SpreadPayoff.Put => Math.Max(trade.StrikePerMwh - margin, 0),
            _ => throw Invalid("Select a swap, call or put.")
        };

        try
        {
            decimal total = 0, spread = 0, payoff = 0, expectedCoal = 0, expectedCarbon = 0;
            foreach (var row in trade.Cases)
            {
                if (row is null || row.Probability is <= 0 or > 1 || row.CoalPerTonne < 0 ||
                    clean != row.CarbonPerTonneCo2.HasValue || row.CarbonPerTonneCo2 < 0)
                    throw Invalid("Each case needs a positive weight and delivered coal. Only clean cases require a carbon price.");
                var coal = row.CoalPerTonne / (trade.ThermalMwhPerTonne * trade.Efficiency);
                var carbon = clean ? row.CarbonPerTonneCo2!.Value * trade.TonnesCo2PerMwh!.Value : 0;
                var margin = row.PowerPerMwh - coal - carbon;
                total += row.Probability;
                expectedCoal += row.Probability * coal;
                expectedCarbon += row.Probability * carbon;
                spread += row.Probability * margin;
                payoff += row.Probability * Payoff(margin);
            }
            if (total != 1) throw Invalid("Joint case probabilities must sum to one.");
            var scale = trade.SignedMwh * trade.DiscountFactor;
            var intrinsic = scale * Payoff(spread);
            var pv = trade.Payoff == SpreadPayoff.Swap ? intrinsic : scale * payoff;
            return new(Model, trade.Currency, spread, expectedCoal, expectedCarbon, payoff, pv, intrinsic, pv - intrinsic);
        }
        catch (ArithmeticException ex)
        {
            throw new MarketDataException("dark_spread_input", "Prices or conversion exceed the supported decimal range.", ex);
        }
    }
}
