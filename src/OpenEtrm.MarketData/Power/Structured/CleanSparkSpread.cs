namespace OpenEtrm.MarketData.Power.Structured;

/// <summary>How the gas price's delivery days relate to the power price's delivery days.</summary>
public enum CleanSparkDeliveryAlignment { SameDeliveryDays = 1, GasCoversPowerDeliveryDays }

/// <summary>A power price per electrical unit for its first to last delivery day, inclusive.</summary>
public sealed record CleanSparkPowerPrice(string? Reference, string? Currency, string? Unit,
    DateOnly? FirstDeliveryDay, DateOnly? LastDeliveryDay, ExactDecimal? Price);

/// <summary>A gas price per fuel unit at its location, stating whether it already includes delivery.</summary>
public sealed record CleanSparkGasPrice(string? Reference, string? Currency, string? Unit,
    DateOnly? FirstDeliveryDay, DateOnly? LastDeliveryDay, ExactDecimal? Price, string? FuelLocation, bool? IncludesDelivery);

/// <summary>Fuel units burned per electrical unit generated.</summary>
public sealed record CleanSparkHeatRate(ExactDecimal? Value, string? FuelUnit, string? PowerUnit);

/// <summary>A carbon allowance price per emissions unit.</summary>
public sealed record CleanSparkCarbonPrice(string? Reference, string? Currency, string? Unit, ExactDecimal? Price);

/// <summary>Emissions units released per electrical unit generated.</summary>
public sealed record CleanSparkEmissionsIntensity(ExactDecimal? Value, string? EmissionsUnit, string? PowerUnit);

public sealed record CleanSparkSpreadInputs(CleanSparkDeliveryAlignment? DeliveryAlignment,
    CleanSparkPowerPrice? Power, CleanSparkGasPrice? Gas, CleanSparkHeatRate? HeatRate,
    CleanSparkCarbonPrice? Carbon, CleanSparkEmissionsIntensity? EmissionsIntensity);

/// <summary>Amounts in the one currency per electrical unit, with the declarations they rest on.</summary>
public sealed record CleanSparkSpreadResult(string Model, string Currency, string PowerUnit,
    CleanSparkDeliveryAlignment DeliveryAlignment, string PowerReference, string GasReference, string CarbonReference,
    string FuelLocation, bool GasPriceIncludesDelivery, ExactDecimal FuelCostPerMwh, ExactDecimal GrossSparkPerMwh,
    ExactDecimal CarbonCostPerMwh, ExactDecimal NetCleanSparkPerMwh);

/// <summary>
/// The gas-to-power margin per electrical MWh at explicitly supplied prices: power less fuel, then less
/// carbon. It is a signed spread, not an option payoff, a dispatch decision or a valuation of any trade.
/// </summary>
public static class CleanSparkSpread
{
    public const string Model = "clean_spark_spread_explicit_v1";
    public const string PowerUnit = "MWh", FuelUnit = "MMBtu", EmissionsUnit = "tCO2";

    private static MarketDataException Invalid(string message, Exception? inner = null) =>
        new("clean_spark_spread_input", message, inner);

    public static CleanSparkSpreadResult Calculate(CleanSparkSpreadInputs inputs)
    {
        if (inputs is not
            {
                DeliveryAlignment: { } alignment,
                Power: { Price: { } powerPrice, FirstDeliveryDay: { } powerFirst, LastDeliveryDay: { } powerLast } power,
                Gas: { Price: { } gasPrice, FirstDeliveryDay: { } gasFirst, LastDeliveryDay: { } gasLast, IncludesDelivery: { } delivered } gas,
                HeatRate: { Value: { } heatRate },
                Carbon: { Price: { } carbonPrice } carbon,
                EmissionsIntensity: { Value: { } intensity }
            })
            throw Invalid("Supply the delivery alignment, the power, gas and carbon allowance prices with their delivery days, " +
                "the heat rate, the emissions intensity and whether the gas price includes delivery.");
        if (Blank(power.Reference) || Blank(gas.Reference) || Blank(carbon.Reference) || Blank(gas.FuelLocation))
            throw Invalid("Name the power, gas and carbon allowance price references and the fuel location.");
        if (power.Currency is not { Length: 3 } currency || currency.Any(c => c is < 'A' or > 'Z') ||
            gas.Currency != currency || carbon.Currency != currency)
            throw Invalid("Quote the power, gas and carbon allowance prices in one three-letter currency. No price is converted.");
        if (power.Unit != PowerUnit || inputs.HeatRate.PowerUnit != PowerUnit || inputs.EmissionsIntensity.PowerUnit != PowerUnit ||
            gas.Unit != FuelUnit || inputs.HeatRate.FuelUnit != FuelUnit ||
            carbon.Unit != EmissionsUnit || inputs.EmissionsIntensity.EmissionsUnit != EmissionsUnit)
            throw Invalid($"Quote power per {PowerUnit}, gas per {FuelUnit}, the heat rate in {FuelUnit} per {PowerUnit}, carbon " +
                $"allowances per {EmissionsUnit} and the emissions intensity in {EmissionsUnit} per {PowerUnit}. No unit is converted.");
        if (powerLast < powerFirst || gasLast < gasFirst || alignment switch
            {
                CleanSparkDeliveryAlignment.SameDeliveryDays => gasFirst != powerFirst || gasLast != powerLast,
                CleanSparkDeliveryAlignment.GasCoversPowerDeliveryDays => gasFirst > powerFirst || gasLast < powerLast,
                _ => true
            })
            throw Invalid("Give each price its delivery days in order. The gas days must equal the power days, or cover " +
                "them, as the delivery alignment declares.");
        if (heatRate.Sign <= 0 || intensity.Sign <= 0 || carbonPrice.Sign < 0)
            throw Invalid("Supply a positive heat rate, a positive emissions intensity and a nonnegative carbon allowance price.");

        try
        {
            var fuelCost = gasPrice * heatRate;
            var grossSpark = powerPrice - fuelCost;
            var carbonCost = carbonPrice * intensity;
            return new(Model, currency, PowerUnit, alignment, power.Reference!, gas.Reference!, carbon.Reference!,
                gas.FuelLocation!, delivered, fuelCost, grossSpark, carbonCost, grossSpark - carbonCost);
        }
        catch (MarketDataException ex) when (ex.Code is "precision_loss" or "numeric_range")
        {
            throw Invalid("The prices and factors exceed the exact decimal range. No amount is rounded.", ex);
        }
    }

    private static bool Blank(string? text) => string.IsNullOrWhiteSpace(text);
}
