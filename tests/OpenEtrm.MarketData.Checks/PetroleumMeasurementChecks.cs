using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;

internal static class PetroleumMeasurementChecks
{
    private static ExactDecimal D(string value) => ExactDecimal.Parse(value);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void RequireThrowsCode(Action action, string expectedCode, string message)
    {
        try
        {
            action();
        }
        catch (MarketDataException ex) when (ex.Code == expectedCode)
        {
            return;
        }
        catch (MarketDataException ex)
        {
            throw new InvalidOperationException($"{message}: expected {expectedCode}, got {ex.Code} ({ex.Message})");
        }
        throw new InvalidOperationException($"{message}: expected {expectedCode} exception");
    }

    private static void RequireNear(ExactDecimal actual, string expected, string tolerance, string label)
    {
        var diff = actual - D(expected);
        if (diff.CompareTo(default) < 0) diff = -diff;
        Require(diff.CompareTo(D(tolerance)) <= 0, $"{label}: actual {actual}, expected {expected} +/- {tolerance}");
    }

    public static void Run()
    {
        // PM01: Crude oil 35 API at 85 F, 0 psig, GOV 10,000 bbl, MF 1, BS&W 0%
        var pm01 = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Api60F, D("35"), false, D("0"), D("1"), 5, 2));
        Require(pm01.Method == PetroleumMeasurement.ApiMpms111Method, "PM01 method");
        RequireNear(pm01.Density60KgM3!.Value, "849.013598", "0.00001", "PM01 rho60");
        RequireNear(pm01.Api60!.Value, "35", "0.00001", "PM01 api60");
        RequireNear(pm01.Ctl!.Value, "0.98812593", "0.0000005", "PM01 CTL");
        Require(pm01.Cpl!.Value == D("1"), "PM01 CPL at 0 psig");
        Require(pm01.Vcf!.Value == D("0.98813"), $"PM01 VCF expected 0.98813 got {pm01.Vcf}");
        Require(pm01.GrossStandardVolume == D("9881.3"), $"PM01 GSV expected 9881.3 got {pm01.GrossStandardVolume}");
        Require(pm01.NetStandardVolume == D("9881.3"), $"PM01 NSV expected 9881.3 got {pm01.NetStandardVolume}");

        // PM02: Crude oil 35 API at 85 F, 100 psig, GOV 10,000 bbl, MF 1.0012, BS&W 0.25%
        var pm02 = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("100"), PetroleumDensityBasis.Api60F, D("35"), false, D("0.25"), D("1.0012"), 5, 2, D("12.5")));
        RequireNear(pm02.Cpl!.Value, "1.00054497", "0.0000005", "PM02 CPL");
        Require(pm02.Vcf!.Value == D("0.98866"), $"PM02 VCF expected 0.98866 got {pm02.Vcf}");
        Require(pm02.GrossStandardVolume == D("9898.46"), $"PM02 GSV expected 9898.46 got {pm02.GrossStandardVolume}");
        Require(pm02.NetStandardVolume == D("9873.71"), $"PM02 NSV expected 9873.71 got {pm02.NetStandardVolume}");
        Require(pm02.ObqRobVolume == D("12.5"), "PM02 OBQ/ROB preserved as separate evidence without double subtraction");

        // PM03: 60 F identity and Celsius equivalence
        var pm03F = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("50000"), D("60"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Api60F, D("35"), false, D("0"), D("1"), 5, 2));
        Require(pm03F.Vcf!.Value == D("1"), $"PM03F VCF expected 1 got {pm03F.Vcf}");
        Require(pm03F.NetStandardVolume == D("50000"), "PM03F NSV identity");

        var pm03C = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("50000"), D("15.55555556"), PetroleumTemperatureScale.Celsius,
            D("0"), PetroleumDensityBasis.RelativeDensity60F, D("0.84984985"), false, D("0"), D("1"), 5, 2));
        Require(pm03C.Vcf!.Value == D("1"), $"PM03C VCF expected 1 got {pm03C.Vcf}");
        Require(pm03C.NetStandardVolume == D("50000"), "PM03C Celsius NSV identity");

        // PM04: Refined products across all 4 density bands + lubricating oil
        var gasoline = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.RefinedProducts, D("50000"), D("90"), PetroleumTemperatureScale.Fahrenheit,
            D("50"), PetroleumDensityBasis.Density60FKgM3, D("740"), false, D("0"), D("1"), 5, 2));
        RequireNear(gasoline.Ctl!.Value, "0.97944737", "0.0000005", "PM04 gasoline CTL");
        RequireNear(gasoline.Cpl!.Value, "1.00043034", "0.0000005", "PM04 gasoline CPL");
        Require(gasoline.Vcf!.Value == D("0.97987"), $"PM04 gasoline VCF got {gasoline.Vcf}");
        Require(gasoline.NetStandardVolume == D("48993.5"), $"PM04 gasoline NSV got {gasoline.NetStandardVolume}");

        var transition = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.RefinedProducts, D("25000"), D("75"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Density60FKgM3, D("780"), false, D("0"), D("1"), 5, 2));
        RequireNear(transition.Ctl!.Value, "0.99128907", "0.0000005", "PM04 transition CTL");
        Require(transition.Vcf!.Value == D("0.99129"), $"PM04 transition VCF got {transition.Vcf}");
        Require(transition.NetStandardVolume == D("24782.25"), $"PM04 transition NSV got {transition.NetStandardVolume}");

        var jet = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.RefinedProducts, D("30000"), D("40"), PetroleumTemperatureScale.Fahrenheit,
            D("20"), PetroleumDensityBasis.Density60FKgM3, D("810"), false, D("0"), D("1"), 5, 2));
        RequireNear(jet.Ctl!.Value, "1.01004003", "0.0000005", "PM04 jet CTL");
        RequireNear(jet.Cpl!.Value, "1.00010574", "0.0000005", "PM04 jet CPL");
        Require(jet.Vcf!.Value == D("1.01015"), $"PM04 jet VCF got {jet.Vcf}");
        Require(jet.NetStandardVolume == D("30304.5"), $"PM04 jet NSV got {jet.NetStandardVolume}");

        var diesel = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.RefinedProducts, D("40000"), D("100"), PetroleumTemperatureScale.Fahrenheit,
            D("80"), PetroleumDensityBasis.Density60FKgM3, D("850"), false, D("0.1"), D("1"), 5, 2));
        RequireNear(diesel.Ctl!.Value, "0.98143555", "0.0000005", "PM04 diesel CTL");
        RequireNear(diesel.Cpl!.Value, "1.00045698", "0.0000005", "PM04 diesel CPL");
        Require(diesel.Vcf!.Value == D("0.98188"), $"PM04 diesel VCF got {diesel.Vcf}");
        Require(diesel.GrossStandardVolume == D("39275.2"), $"PM04 diesel GSV got {diesel.GrossStandardVolume}");
        Require(diesel.NetStandardVolume == D("39235.92"), $"PM04 diesel NSV got {diesel.NetStandardVolume}");

        var lube = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.LubricatingOils, D("10000"), D("120"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Density60FKgM3, D("890"), false, D("0"), D("1"), 5, 2));
        RequireNear(lube.Ctl!.Value, "0.97632278", "0.0000005", "PM04 lube CTL");
        Require(lube.Vcf!.Value == D("0.97632"), $"PM04 lube VCF got {lube.Vcf}");
        Require(lube.NetStandardVolume == D("9763.2"), $"PM04 lube NSV got {lube.NetStandardVolume}");

        // PM05: Observed density/API inversion with and without glass hydrometer correction
        var obsNoHyc = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.ObservedDensityKgM3, D("838.93235075"), false, D("0"), D("1"), 5, 2));
        RequireNear(obsNoHyc.Density60KgM3!.Value, "849.013598", "0.00001", "PM05 obs rho60 without HYC");
        RequireNear(obsNoHyc.Api60!.Value, "35", "0.00005", "PM05 obs api60 without HYC");
        Require(obsNoHyc.Vcf!.Value == D("0.98813"), $"PM05 obs VCF without HYC got {obsNoHyc.Vcf}");

        var obsWithHyc = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.ObservedApi, D("36.946301"), true, D("0"), D("1"), 5, 2));
        RequireNear(obsWithHyc.Density60KgM3!.Value, "849.013598", "0.0001", "PM05 obs rho60 with HYC");
        RequireNear(obsWithHyc.Api60!.Value, "35", "0.0001", "PM05 obs api60 with HYC");
        Require(obsWithHyc.Vcf!.Value == D("0.98813"), $"PM05 obs VCF with HYC got {obsWithHyc.Vcf}");

        // PM06: Explicit boundary and invalid policy refusals (zero silent defaults)
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("-59"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Api60F, D("35"), false, D("0"), D("1"), 5, 2)),
            "petroleum_measurement_input", "PM06 below -58 F");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("303"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Api60F, D("35"), false, D("0"), D("1"), 5, 2)),
            "petroleum_measurement_input", "PM06 above 302 F");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("-1"), PetroleumDensityBasis.Api60F, D("35"), false, D("0"), D("1"), 5, 2)),
            "petroleum_measurement_input", "PM06 negative pressure");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("1501"), PetroleumDensityBasis.Api60F, D("35"), false, D("0"), D("1"), 5, 2)),
            "petroleum_measurement_input", "PM06 above 1500 psig");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.LubricatingOils, D("10000"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Density60FKgM3, D("750"), false, D("0"), D("1"), 5, 2)),
            "petroleum_measurement_input", "PM06 lube density below 800.9");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Api60F, D("35"), true, D("0"), D("1"), 5, 2)),
            "petroleum_measurement_input", "PM06 HYC on base 60F density refused");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Api60F, D("35"), false, D("100"), D("1"), 5, 2)),
            "petroleum_measurement_input", "PM06 BS&W 100% refused");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("0"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Api60F, D("35"), false, D("0"), D("1"), 5, 2)),
            "petroleum_measurement_input", "PM06 zero GOV refused");

        // PM07: Direct certified NSV (explicit GSV/BSW consistency; no fabricated GSV when omitted)
        var direct = PetroleumMeasurement.EvaluateDirect(new(D("99720"), D("100000"), D("0.28"), D("5")));
        Require(direct.Method == PetroleumMeasurement.DirectMethod, "PM07 method");
        Require(direct.GrossStandardVolume == D("100000"), "PM07 GSV");
        Require(direct.NetStandardVolume == D("99720"), "PM07 NSV");
        Require(direct.Vcf is null && direct.Ctl is null && direct.Cpl is null, "PM07 no fabricated VCF");
        var directNsvOnly = PetroleumMeasurement.EvaluateDirect(new(D("99720")));
        Require(directNsvOnly.GrossStandardVolume is null, "PM07 omitted GSV stays null rather than fabricated");
        Require(directNsvOnly.NetStandardVolume == D("99720"), "PM07 NSV-only ticket");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateDirect(new(D("100001"), D("100000"))),
            "petroleum_measurement_input", "PM07 GSV < NSV refused");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateDirect(new(D("99000"), D("100000"), D("0"))),
            "petroleum_measurement_input", "PM07 zero BS&W with GSV > NSV refused");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateDirect(new(D("100000"), D("100000"), D("10"))),
            "petroleum_measurement_input", "PM07 nonzero BS&W with GSV == NSV refused");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateDirect(new(D("99720"), null, D("0"))),
            "petroleum_measurement_input", "PM07 BS&W without explicit GSV refused");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateDirect(new(D("0"))),
            "petroleum_measurement_input", "PM07 zero NSV refused");

        // Direct certification uses exact equality; no rounding/tolerance is inferred.
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateDirect(new(D("90000"), D("100000"), D("0.1"))),
            "petroleum_measurement_input", "Certified nonzero BS&W must reconcile GSV and NSV");
        Require(PetroleumMeasurement.EvaluateDirect(new(D("99900"), D("100000"), D("0.1"))).NetStandardVolume == D("99900"),
            "Consistent nonzero BS&W is retained");
        Require(PetroleumMeasurement.EvaluateDirect(new(D("0.000000000000000099"), D("0.0000000000000001"), D("1"))).NetStandardVolume == D("0.000000000000000099"),
            "Exact BS&W validation preserves small certified quantities");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateDirect(new(D("99.99"), D("100"), D("0.001"))),
            "petroleum_measurement_input", "Direct tickets do not silently assume a rounding tolerance");

        // H1: Observed density inversion in Refined Products transition zone at high T, band breakpoints, and hot light crude
        var refTrans302 = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.RefinedProducts, D("10000"), D("302"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.ObservedDensityKgM3, D("663.2104305169"), false, D("0"), D("1"), 5, 2));
        RequireNear(refTrans302.Density60KgM3!.Value, "778", "0.000005", "H1 transition 778 @ 302 F, 0 psig");

        var refTrans250P = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.RefinedProducts, D("10000"), D("250"), PetroleumTemperatureScale.Fahrenheit,
            D("500"), PetroleumDensityBasis.ObservedDensityKgM3, D("692.9863761977"), false, D("0"), D("1"), 5, 2));
        RequireNear(refTrans250P.Density60KgM3!.Value, "778", "0.000005", "H1 transition 778 @ 250 F, 500 psig");

        var refBreakUpper = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.RefinedProducts, D("10000"), D("150"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.ObservedDensityKgM3, D("749.2734713927"), false, D("0"), D("1"), 5, 2));
        RequireNear(refBreakUpper.Density60KgM3!.Value, "787.51949", "0.000005", "H1 breakpoint 787.51949 @ 150 F");

        var refBreakLower = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.RefinedProducts, D("10000"), D("150"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.ObservedDensityKgM3, D("725.2377192879"), false, D("0"), D("1"), 5, 2));
        RequireNear(refBreakLower.Density60KgM3!.Value, "770.352", "0.000005", "H1 breakpoint 770.352 @ 150 F");

        var refBreakFuel = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.RefinedProducts, D("10000"), D("302"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.ObservedDensityKgM3, D("740.4593805011"), false, D("0"), D("1"), 5, 2));
        RequireNear(refBreakFuel.Density60KgM3!.Value, "838.3127", "0.000005", "H1 breakpoint 838.3127 @ 302 F");

        var hotLightCrude = PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("302"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.ObservedDensityKgM3, D("475.8998964336"), false, D("0"), D("1"), 5, 2));
        RequireNear(hotLightCrude.Density60KgM3!.Value, "615", "0.000005", "H1 light crude 615 @ 302 F");

        // H5 & L1: Pressurized glass hydrometer refused; exact Fahrenheit & Density60FKgM3 bounds (zero epsilon slack)
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("50"), PetroleumDensityBasis.ObservedApi, D("36.9"), true, D("0"), D("1"), 5, 2)),
            "petroleum_measurement_input", "H5 pressurized glass hydrometer refused");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("302.0000000005"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Api60F, D("35"), false, D("0"), D("1"), 5, 2)),
            "petroleum_measurement_input", "L1 exact Fahrenheit upper bound refused without epsilon slack");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("-58.0000000005"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Api60F, D("35"), false, D("0"), D("1"), 5, 2)),
            "petroleum_measurement_input", "L1 exact Fahrenheit lower bound refused without epsilon slack");
        RequireThrowsCode(() => PetroleumMeasurement.EvaluateApiMpms111(new(
            PetroleumCommodityGroup.CrudeOil, D("10000"), D("85"), PetroleumTemperatureScale.Fahrenheit,
            D("0"), PetroleumDensityBasis.Density60FKgM3, D("610.5999995"), false, D("0"), D("1"), 5, 2)),
            "petroleum_measurement_input", "L1 exact Density60FKgM3 lower bound refused without epsilon slack");

        Console.WriteLine("PASS petroleum measurement checks (PM01-PM07)");
    }
}
