using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power.Structured;

// Explicit clean spark spread per electrical MWh. Every expected figure is worked by hand
// from synthetic prices in the comment beside it, independently of the implementation.
internal static class CleanSparkSpreadChecks
{
    private const string Refusal = "clean_spark_spread_input";
    private static readonly DateOnly First = new(2041, 2, 1), Last = new(2041, 2, 28);

    internal static void Run()
    {
        Check("positive spread shows gross spark, carbon cost and net clean spark", PositiveSpread);
        Check("negative spreads are reported without a floor", NegativeSpreadsAreNotFloored);
        Check("declared currency, units, alignment, fuel location and delivery basis reach the result", Declarations);
        Check("delivery alignment is declared and checked against both price references", DeliveryAlignment);
        Check("missing inputs are refused", MissingInputs);
        Check("mismatched currencies and units are refused", MismatchedCurrenciesAndUnits);
        Check("unsupported values are refused without rounding", UnsupportedValues);
        Console.WriteLine("Clean spark spread checks passed.");
    }

    private static void Check(string name, Action action)
    {
        action();
        Console.WriteLine("PASS clean spark spread: " + name);
    }

    private static ExactDecimal D(string text) => ExactDecimal.Parse(text);

    // $80/MWh power, $5/MMBtu delivered gas, 7 MMBtu/MWh, $30/tCO2 and 0.4 tCO2/MWh for February 2041.
    private static CleanSparkSpreadInputs Synthetic() => new(
        CleanSparkDeliveryAlignment.SameDeliveryDays,
        new("SYNTH-POWER-HUB-2041-02", "USD", "MWh", First, Last, D("80")),
        new("SYNTH-GAS-PLANT-GATE-2041-02", "USD", "MMBtu", First, Last, D("5"), "SYNTH-PLANT-GATE", true),
        new(D("7"), "MMBtu", "MWh"),
        new("SYNTH-ALLOWANCE-2041", "USD", "tCO2", D("30")),
        new(D("0.4"), "tCO2", "MWh"));

    private static void PositiveSpread()
    {
        var result = CleanSparkSpread.Calculate(Synthetic());
        Equal(D("35"), result.FuelCostPerMwh, "5 × 7 fuel cost");
        Equal(D("45"), result.GrossSparkPerMwh, "80 − 35 gross spark");
        Equal(D("12"), result.CarbonCostPerMwh, "30 × 0.4 carbon cost");
        Equal(D("33"), result.NetCleanSparkPerMwh, "45 − 12 net clean spark");
    }

    private static void NegativeSpreadsAreNotFloored()
    {
        var inputs = Synthetic();
        // 30 − 35 = −5 before carbon and −5 − 12 = −17 after it.
        var loss = CleanSparkSpread.Calculate(inputs with { Power = inputs.Power! with { Price = D("30") } });
        Equal(D("-5"), loss.GrossSparkPerMwh, "negative gross spark");
        Equal(D("-17"), loss.NetCleanSparkPerMwh, "negative net clean spark");
        // 40 − 35 = 5 covers fuel, and 5 − 12 = −7 does not cover carbon.
        var carbon = CleanSparkSpread.Calculate(inputs with { Power = inputs.Power! with { Price = D("40") } });
        Equal(D("5"), carbon.GrossSparkPerMwh, "positive gross spark");
        Equal(D("-7"), carbon.NetCleanSparkPerMwh, "carbon turns the spread negative");
        // −10 − 35 − 12 = −57 at a negative power price, and 80 − (−1 × 7) − 12 = 75 at a negative gas price.
        var negativePower = CleanSparkSpread.Calculate(inputs with { Power = inputs.Power! with { Price = D("-10") } });
        Equal(D("-57"), negativePower.NetCleanSparkPerMwh, "negative power price");
        var negativeGas = CleanSparkSpread.Calculate(inputs with { Gas = inputs.Gas! with { Price = D("-1") } });
        Equal(D("-7"), negativeGas.FuelCostPerMwh, "negative gas price");
        Equal(D("75"), negativeGas.NetCleanSparkPerMwh, "negative fuel cost raises the spread");
        // A free allowance leaves the gross spread: 45 − 0 = 45.
        var free = CleanSparkSpread.Calculate(inputs with { Carbon = inputs.Carbon! with { Price = D("0") } });
        Equal(D("0"), free.CarbonCostPerMwh, "explicit zero allowance price");
        Equal(D("45"), free.NetCleanSparkPerMwh, "net equals gross at a zero allowance price");
    }

    private static void Declarations()
    {
        var inputs = Synthetic();
        var result = CleanSparkSpread.Calculate(inputs);
        Equal("clean_spark_spread_explicit_v1", result.Model, "model");
        Equal("USD", result.Currency, "currency");
        Equal("MWh", result.PowerUnit, "electrical unit");
        Equal(CleanSparkDeliveryAlignment.SameDeliveryDays, result.DeliveryAlignment, "delivery alignment");
        Equal("SYNTH-POWER-HUB-2041-02", result.PowerReference, "power reference");
        Equal("SYNTH-GAS-PLANT-GATE-2041-02", result.GasReference, "gas reference");
        Equal("SYNTH-ALLOWANCE-2041", result.CarbonReference, "carbon reference");
        Equal("SYNTH-PLANT-GATE", result.FuelLocation, "fuel location");
        Equal(true, result.GasPriceIncludesDelivery, "delivered gas");

        // The same figures at a hub before delivery keep that declaration; no delivery charge is added.
        var hub = CleanSparkSpread.Calculate(inputs with
        {
            Gas = inputs.Gas! with { Reference = "SYNTH-GAS-HUB-2041-02", FuelLocation = "SYNTH-GAS-HUB", IncludesDelivery = false }
        });
        Equal("SYNTH-GAS-HUB", hub.FuelLocation, "hub fuel location");
        Equal(false, hub.GasPriceIncludesDelivery, "undelivered gas");
        Equal(D("33"), hub.NetCleanSparkPerMwh, "no inferred delivery charge");

        var euro = CleanSparkSpread.Calculate(inputs with
        {
            Power = inputs.Power! with { Currency = "EUR" }, Gas = inputs.Gas! with { Currency = "EUR" },
            Carbon = inputs.Carbon! with { Currency = "EUR" }
        });
        Equal("EUR", euro.Currency, "one shared currency other than USD");
    }

    private static void DeliveryAlignment()
    {
        var inputs = Synthetic();
        var day = new DateOnly(2041, 2, 14);
        var dailyPower = inputs.Power! with { FirstDeliveryDay = day, LastDeliveryDay = day };
        // One power day against the monthly gas price needs the covering declaration.
        Reject(() => CleanSparkSpread.Calculate(inputs with { Power = dailyPower }));
        var covered = CleanSparkSpread.Calculate(inputs with
        {
            DeliveryAlignment = CleanSparkDeliveryAlignment.GasCoversPowerDeliveryDays, Power = dailyPower
        });
        Equal(CleanSparkDeliveryAlignment.GasCoversPowerDeliveryDays, covered.DeliveryAlignment, "covering alignment");
        Equal(D("33"), covered.NetCleanSparkPerMwh, "covered power day");
        var covering = inputs with { DeliveryAlignment = CleanSparkDeliveryAlignment.GasCoversPowerDeliveryDays };
        Equal(D("33"), CleanSparkSpread.Calculate(covering).NetCleanSparkPerMwh, "identical days are covered");
        // Gas for one day does not cover the power month, and March power is outside February gas.
        Reject(() => CleanSparkSpread.Calculate(covering with
        {
            Gas = inputs.Gas! with { FirstDeliveryDay = day, LastDeliveryDay = day }
        }));
        Reject(() => CleanSparkSpread.Calculate(covering with
        {
            Power = inputs.Power! with { FirstDeliveryDay = new(2041, 2, 15), LastDeliveryDay = new(2041, 3, 1) }
        }));
        Reject(() => CleanSparkSpread.Calculate(inputs with
        {
            Gas = inputs.Gas! with { FirstDeliveryDay = new(2041, 3, 1), LastDeliveryDay = new(2041, 3, 31) }
        }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { DeliveryAlignment = null }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { DeliveryAlignment = (CleanSparkDeliveryAlignment)99 }));
        Reject(() => CleanSparkSpread.Calculate(inputs with
        {
            Power = inputs.Power! with { FirstDeliveryDay = Last, LastDeliveryDay = First }
        }));
        Reject(() => CleanSparkSpread.Calculate(inputs with
        {
            Gas = inputs.Gas! with { FirstDeliveryDay = Last, LastDeliveryDay = First }
        }));
    }

    private static void MissingInputs()
    {
        var inputs = Synthetic();
        Reject(() => CleanSparkSpread.Calculate(null!));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Power = null }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Gas = null }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { HeatRate = null }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Carbon = null }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { EmissionsIntensity = null }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Power = inputs.Power! with { Price = null } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Gas = inputs.Gas! with { Price = null } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { HeatRate = inputs.HeatRate! with { Value = null } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Carbon = inputs.Carbon! with { Price = null } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with
        {
            EmissionsIntensity = inputs.EmissionsIntensity! with { Value = null }
        }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Power = inputs.Power! with { FirstDeliveryDay = null } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Power = inputs.Power! with { LastDeliveryDay = null } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Gas = inputs.Gas! with { FirstDeliveryDay = null } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Gas = inputs.Gas! with { LastDeliveryDay = null } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Gas = inputs.Gas! with { IncludesDelivery = null } }));
        foreach (var blank in new[] { null, "", "  " })
        {
            Reject(() => CleanSparkSpread.Calculate(inputs with { Power = inputs.Power! with { Reference = blank } }));
            Reject(() => CleanSparkSpread.Calculate(inputs with { Gas = inputs.Gas! with { Reference = blank } }));
            Reject(() => CleanSparkSpread.Calculate(inputs with { Gas = inputs.Gas! with { FuelLocation = blank } }));
            Reject(() => CleanSparkSpread.Calculate(inputs with { Carbon = inputs.Carbon! with { Reference = blank } }));
            Reject(() => CleanSparkSpread.Calculate(inputs with { Power = inputs.Power! with { Currency = blank } }));
            Reject(() => CleanSparkSpread.Calculate(inputs with { Gas = inputs.Gas! with { Unit = blank } }));
        }
    }

    private static void MismatchedCurrenciesAndUnits()
    {
        var inputs = Synthetic();
        // No price is converted: one reference in another currency refuses the whole calculation.
        Reject(() => CleanSparkSpread.Calculate(inputs with { Power = inputs.Power! with { Currency = "EUR" } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Gas = inputs.Gas! with { Currency = "CAD" } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Carbon = inputs.Carbon! with { Currency = "EUR" } }));
        foreach (var malformed in new[] { "usd", "US", "USDX", "U$D" })
            Reject(() => CleanSparkSpread.Calculate(inputs with
            {
                Power = inputs.Power! with { Currency = malformed }, Gas = inputs.Gas! with { Currency = malformed },
                Carbon = inputs.Carbon! with { Currency = malformed }
            }));

        // A gas price per GJ cannot meet a heat rate in MMBtu per MWh, and no unit is converted.
        Reject(() => CleanSparkSpread.Calculate(inputs with { Gas = inputs.Gas! with { Unit = "GJ" } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { HeatRate = inputs.HeatRate! with { FuelUnit = "GJ" } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with
        {
            Gas = inputs.Gas! with { Unit = "GJ" }, HeatRate = inputs.HeatRate! with { FuelUnit = "GJ" }
        }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Power = inputs.Power! with { Unit = "kWh" } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { HeatRate = inputs.HeatRate! with { PowerUnit = "kWh" } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Carbon = inputs.Carbon! with { Unit = "short_ton_CO2" } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with
        {
            EmissionsIntensity = inputs.EmissionsIntensity! with { EmissionsUnit = "kgCO2" }
        }));
        Reject(() => CleanSparkSpread.Calculate(inputs with
        {
            EmissionsIntensity = inputs.EmissionsIntensity! with { PowerUnit = "MMBtu" }
        }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Power = inputs.Power! with { Unit = "mwh" } }));
    }

    private static void UnsupportedValues()
    {
        var inputs = Synthetic();
        Reject(() => CleanSparkSpread.Calculate(inputs with { HeatRate = inputs.HeatRate! with { Value = D("0") } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { HeatRate = inputs.HeatRate! with { Value = D("-7") } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with { Carbon = inputs.Carbon! with { Price = D("-1") } }));
        Reject(() => CleanSparkSpread.Calculate(inputs with
        {
            EmissionsIntensity = inputs.EmissionsIntensity! with { Value = D("0") }
        }));
        Reject(() => CleanSparkSpread.Calculate(inputs with
        {
            EmissionsIntensity = inputs.EmissionsIntensity! with { Value = D("-0.4") }
        }));
        // The exact fuel cost needs 19 fractional digits; the calculation refuses rather than rounding.
        Reject(() => CleanSparkSpread.Calculate(inputs with
        {
            Gas = inputs.Gas! with { Price = D("0.0000000001") }, HeatRate = inputs.HeatRate! with { Value = D("0.000000001") }
        }));
        // 10^23 × 10 reaches the supported magnitude bound.
        Reject(() => CleanSparkSpread.Calculate(inputs with
        {
            Gas = inputs.Gas! with { Price = D("100000000000000000000000") }, HeatRate = inputs.HeatRate! with { Value = D("10") }
        }));
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{label}: expected {expected}, got {actual}.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (MarketDataException ex) when (ex.Code == Refusal) { return; }
        catch (MarketDataException ex) { throw new Exception($"Expected refusal '{Refusal}', got '{ex.Code}': {ex.Message}"); }
        throw new Exception($"Expected refusal '{Refusal}', but succeeded.");
    }
}
