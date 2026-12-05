using System.Globalization;
using System.Numerics;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Crude;

public enum PetroleumCommodityGroup
{
    CrudeOil = 1,
    RefinedProducts = 2,
    LubricatingOils = 3
}

public enum PetroleumTemperatureScale
{
    Fahrenheit = 1,
    Celsius = 2
}

public enum PetroleumDensityBasis
{
    Api60F = 1,
    Density60FKgM3 = 2,
    RelativeDensity60F = 3,
    ObservedApi = 4,
    ObservedDensityKgM3 = 5
}

public sealed record DirectCertifiedMeasurementInput(
    ExactDecimal NetStandardVolume,
    ExactDecimal? GrossStandardVolume = null,
    ExactDecimal? BswPercent = null,
    ExactDecimal? ObqRobVolume = null);

public sealed record ApiMpms111MeasurementInput(
    PetroleumCommodityGroup CommodityGroup,
    ExactDecimal GrossObservedVolume,
    ExactDecimal ObservedTemperature,
    PetroleumTemperatureScale TemperatureScale,
    ExactDecimal GaugePressurePsi,
    PetroleumDensityBasis DensityBasis,
    ExactDecimal DensityInput,
    bool GlassHydrometerCorrection,
    ExactDecimal BswPercent,
    ExactDecimal MeterFactor,
    int VcfDecimalPlaces,
    int VolumeDecimalPlaces,
    ExactDecimal? ObqRobVolume = null);

public sealed record PetroleumMeasurementResult(
    string Method,
    ExactDecimal? Density60KgM3,
    ExactDecimal? Api60,
    ExactDecimal? Ctl,
    ExactDecimal? Cpl,
    ExactDecimal? Vcf,
    ExactDecimal? GrossStandardVolume,
    ExactDecimal NetStandardVolume,
    ExactDecimal? BswPercent,
    ExactDecimal? ObqRobVolume);

// Explicit petroleum standard-volume measurement at 60°F.
// Supports externally certified NSV (direct_certified_nsv_v1) and API MPMS
// Chapter 11.1-2004 (Addendum 1 2007, Addendum 2 2019) / ASTM D1250 VCF
// calculations (api_mpms_11_1_2004_ad2_v1). Never invents defaults.
public static class PetroleumMeasurement
{
    public const string DirectMethod = "direct_certified_nsv_v1";
    public const string ApiMpms111Method = "api_mpms_11_1_2004_ad2_v1";

    private const double WaterDensity60KgM3 = 999.016;
    private const double Delta60 = 0.01374979547;
    private const double BaseTemp60Star = 60.0068749;
    private static readonly double[] Its90ShiftCoefficients =
        [-0.148759, -0.267408, 1.080760, 1.269056, -4.089591, -1.871251, 7.438081, -3.536296];

    private static MarketDataException Invalid(string message) => new("petroleum_measurement_input", message);

    public static PetroleumCommodityGroup ParseCommodityGroup(string value) => value switch
    {
        "crude_oil" => PetroleumCommodityGroup.CrudeOil,
        "refined_products" => PetroleumCommodityGroup.RefinedProducts,
        "lubricating_oils" => PetroleumCommodityGroup.LubricatingOils,
        _ => throw Invalid("Choose an explicit API MPMS 11.1 commodity group: crude_oil, refined_products, or lubricating_oils.")
    };

    public static string FormatCommodityGroup(PetroleumCommodityGroup value) => value switch
    {
        PetroleumCommodityGroup.CrudeOil => "crude_oil",
        PetroleumCommodityGroup.RefinedProducts => "refined_products",
        PetroleumCommodityGroup.LubricatingOils => "lubricating_oils",
        _ => throw Invalid("Unsupported commodity group.")
    };

    public static PetroleumTemperatureScale ParseTemperatureScale(string value) => value switch
    {
        "fahrenheit" => PetroleumTemperatureScale.Fahrenheit,
        "celsius" => PetroleumTemperatureScale.Celsius,
        _ => throw Invalid("Choose an explicit observed temperature scale: fahrenheit or celsius.")
    };

    public static string FormatTemperatureScale(PetroleumTemperatureScale value) => value switch
    {
        PetroleumTemperatureScale.Fahrenheit => "fahrenheit",
        PetroleumTemperatureScale.Celsius => "celsius",
        _ => throw Invalid("Unsupported temperature scale.")
    };

    public static PetroleumDensityBasis ParseDensityBasis(string value) => value switch
    {
        "api_60f" => PetroleumDensityBasis.Api60F,
        "density_60f_kg_m3" => PetroleumDensityBasis.Density60FKgM3,
        "relative_density_60f" => PetroleumDensityBasis.RelativeDensity60F,
        "observed_api" => PetroleumDensityBasis.ObservedApi,
        "observed_density_kg_m3" => PetroleumDensityBasis.ObservedDensityKgM3,
        _ => throw Invalid("Choose an explicit density basis: api_60f, density_60f_kg_m3, relative_density_60f, observed_api, or observed_density_kg_m3.")
    };

    public static string FormatDensityBasis(PetroleumDensityBasis value) => value switch
    {
        PetroleumDensityBasis.Api60F => "api_60f",
        PetroleumDensityBasis.Density60FKgM3 => "density_60f_kg_m3",
        PetroleumDensityBasis.RelativeDensity60F => "relative_density_60f",
        PetroleumDensityBasis.ObservedApi => "observed_api",
        PetroleumDensityBasis.ObservedDensityKgM3 => "observed_density_kg_m3",
        _ => throw Invalid("Unsupported density basis.")
    };

    public static PetroleumMeasurementResult EvaluateDirect(DirectCertifiedMeasurementInput input)
    {
        if (input is null) throw Invalid("Supply explicit certified measurement inputs.");
        if (input.NetStandardVolume.CompareTo(default) <= 0)
            throw Invalid("Certified net standard volume must be strictly positive.");
        if (input.ObqRobVolume is { } obq && obq.CompareTo(default) < 0)
            throw Invalid("Documented OBQ/ROB volume cannot be negative.");
        if (input.BswPercent is { } bsw && (bsw.CompareTo(default) < 0 || bsw.CompareTo(ExactDecimal.Parse("100")) >= 0))
            throw Invalid("BS&W percentage must be at least 0 and strictly below 100.");
        ExactDecimal? gsv = null;
        if (input.GrossStandardVolume is { } explicitGsv)
        {
            if (explicitGsv.CompareTo(input.NetStandardVolume) < 0)
                throw Invalid("Certified gross standard volume cannot be less than net standard volume.");
            if (input.BswPercent is { } bswCheck)
            {
                // Cross multiplication avoids intermediate rounding and ExactDecimal range/precision loss.
                var hundred = 100 * ExactDecimal.WorkingScale;
                if (input.NetStandardVolume.ScaledValue * hundred !=
                    explicitGsv.ScaledValue * (hundred - bswCheck.ScaledValue))
                    throw Invalid("Certified NSV must equal GSV multiplied by (1 - BS&W / 100) exactly; no rounding tolerance is inferred.");
            }
            gsv = explicitGsv;
        }
        else if (input.BswPercent is not null)
        {
            throw Invalid("Supply explicit certified gross standard volume when specifying BS&W on a direct ticket.");
        }
        return new(DirectMethod, null, null, null, null, null, gsv, input.NetStandardVolume, input.BswPercent, input.ObqRobVolume);
    }

    public static PetroleumMeasurementResult EvaluateApiMpms111(ApiMpms111MeasurementInput input)
    {
        if (input is null || !Enum.IsDefined(input.CommodityGroup) || !Enum.IsDefined(input.TemperatureScale) || !Enum.IsDefined(input.DensityBasis))
            throw Invalid("Supply complete explicit API MPMS 11.1 measurement parameters.");
        if (input.GrossObservedVolume.CompareTo(default) <= 0)
            throw Invalid("Gross observed volume (GOV) must be strictly positive.");
        if (input.GaugePressurePsi.CompareTo(default) < 0 || input.GaugePressurePsi.CompareTo(ExactDecimal.Parse("1500")) > 0)
            throw Invalid("Gauge pressure must be explicitly within [0, 1500] psig for API MPMS 11.1.");
        if (input.BswPercent.CompareTo(default) < 0 || input.BswPercent.CompareTo(ExactDecimal.Parse("100")) >= 0)
            throw Invalid("BS&W percentage must be at least 0 and strictly below 100.");
        if (input.MeterFactor.CompareTo(ExactDecimal.Parse("0.5")) < 0 || input.MeterFactor.CompareTo(ExactDecimal.Parse("1.5")) > 0)
            throw Invalid("Meter factor must be explicitly within [0.5, 1.5].");
        if (input.VcfDecimalPlaces is < 4 or > 8)
            throw Invalid("VCF rounding precision must be explicitly between 4 and 8 decimal places (5 is standard).");
        if (input.VolumeDecimalPlaces is < 0 or > 6)
            throw Invalid("Standard volume rounding precision must be explicitly between 0 and 6 decimal places.");
        if (input.ObqRobVolume is { } obq && obq.CompareTo(default) < 0)
            throw Invalid("Documented OBQ/ROB volume cannot be negative.");

        double tempF;
        if (input.TemperatureScale == PetroleumTemperatureScale.Fahrenheit)
        {
            if (input.ObservedTemperature.CompareTo(ExactDecimal.Parse("-58")) < 0 ||
                input.ObservedTemperature.CompareTo(ExactDecimal.Parse("302")) > 0)
                throw Invalid("Observed temperature must lie within [-58, 302] °F for API MPMS 11.1.");
            tempF = ToDouble(input.ObservedTemperature);
        }
        else
        {
            if (input.ObservedTemperature.CompareTo(ExactDecimal.Parse("-50")) < 0 ||
                input.ObservedTemperature.CompareTo(ExactDecimal.Parse("150")) > 0)
                throw Invalid("Observed temperature must lie within [-50, 150] °C ([-58, 302] °F) for API MPMS 11.1.");
            tempF = Math.Clamp(ToDouble(input.ObservedTemperature) * 1.8 + 32.0, -58.0, 302.0);
        }
        if (!double.IsFinite(tempF))
            throw Invalid("Observed temperature must be a finite number.");
        var pPsi = ToDouble(input.GaugePressurePsi);
        var densityValue = ToDouble(input.DensityInput);
        if (!double.IsFinite(densityValue))
            throw Invalid("Density or API gravity input must be a finite number.");

        var isObservedDensity = input.DensityBasis is PetroleumDensityBasis.ObservedApi or PetroleumDensityBasis.ObservedDensityKgM3;
        if (!isObservedDensity && input.GlassHydrometerCorrection)
            throw Invalid("Glass hydrometer correction applies only to observed density or observed API gravity inputs.");
        if (input.GlassHydrometerCorrection && input.GaugePressurePsi.CompareTo(default) > 0)
            throw Invalid("Glass hydrometer correction requires atmospheric pressure (0 psig); pressurized readings require separate density-pressure inputs.");

        var (minRho, maxRho, minRhoExact, maxRhoExact) = DensityRange(input.CommodityGroup);
        double rho60;
        if (!isObservedDensity)
        {
            if (input.DensityBasis == PetroleumDensityBasis.Density60FKgM3)
            {
                if (input.DensityInput.CompareTo(minRhoExact) < 0 || input.DensityInput.CompareTo(maxRhoExact) > 0)
                    throw Invalid($"Base 60°F density ({input.DensityInput} kg/m³) is outside the valid API MPMS 11.1 band [{minRhoExact}, {maxRhoExact}] kg/m³ for {FormatCommodityGroup(input.CommodityGroup)}.");
                rho60 = densityValue;
            }
            else
            {
                rho60 = input.DensityBasis switch
                {
                    PetroleumDensityBasis.Api60F => ApiToDensityKgM3(densityValue),
                    PetroleumDensityBasis.RelativeDensity60F => RelativeDensityToKgM3(densityValue),
                    _ => throw Invalid("Unsupported density basis.")
                };
                RequireDensityInBand(rho60, minRho, maxRho, input.CommodityGroup);
                rho60 = Math.Clamp(rho60, minRho, maxRho);
            }
        }
        else
        {
            var rhoObserved = input.DensityBasis == PetroleumDensityBasis.ObservedApi
                ? ApiToDensityKgM3(densityValue)
                : densityValue;
            if (!double.IsFinite(rhoObserved) || rhoObserved <= 0)
                throw Invalid("Observed density must be strictly positive.");
            var rhoAdjusted = rhoObserved;
            if (input.GlassHydrometerCorrection)
            {
                var dtHyd = tempF - 60.0;
                var hyc = 1.0 - 0.00001278 * dtHyd - 0.0000000062 * dtHyd * dtHyd;
                if (hyc <= 0) throw Invalid("Glass hydrometer correction factor is out of range.");
                rhoAdjusted *= hyc;
            }
            rho60 = InvertObservedDensity(input.CommodityGroup, rhoAdjusted, tempF, pPsi);
        }

        var (ctl, cpl, ctpl) = ComputeFactors(input.CommodityGroup, rho60, tempF, pPsi);
        var api60 = 141.5 / (rho60 / WaterDensity60KgM3) - 131.5;

        var rho60Exact = RoundDoubleToPlaces(rho60, 6);
        var api60Exact = RoundDoubleToPlaces(api60, 6);
        var ctlExact = RoundDoubleToPlaces(ctl, 8);
        var cplExact = RoundDoubleToPlaces(cpl, 8);
        var vcfRounded = RoundDoubleToPlaces(ctpl, input.VcfDecimalPlaces);

        // Exact rational product GOV * MeterFactor * RoundedVcf -> round once to VolumeDecimalPlaces (ties to even)
        var gsvExact = RoundScaledProduct(
            input.GrossObservedVolume.ScaledValue * input.MeterFactor.ScaledValue * vcfRounded.ScaledValue,
            3, input.VolumeDecimalPlaces);
        var hundredScaled = BigInteger.Parse("100", CultureInfo.InvariantCulture) * ExactDecimal.WorkingScale;
        var cswNumerator = hundredScaled - input.BswPercent.ScaledValue;
        // NSV = GSV * (100 - BSW) / 100 -> divide by 100 * Scale^2, round to VolumeDecimalPlaces (ties to even)
        var nsvExact = RoundScaledQuotient(
            gsvExact.ScaledValue * cswNumerator,
            hundredScaled * ExactDecimal.WorkingScale,
            input.VolumeDecimalPlaces);

        if (gsvExact.CompareTo(default) <= 0 || nsvExact.CompareTo(default) <= 0)
            throw Invalid("Computed standard volumes must remain strictly positive.");

        return new(ApiMpms111Method, rho60Exact, api60Exact, ctlExact, cplExact, vcfRounded,
            gsvExact, nsvExact, input.BswPercent, input.ObqRobVolume);
    }

    private readonly record struct DensityBand(double Min, double Max, bool UpperClosed, double K0, double K1, double K2);

    private static (double Min, double Max, ExactDecimal MinExact, ExactDecimal MaxExact) DensityRange(PetroleumCommodityGroup group) => group switch
    {
        PetroleumCommodityGroup.CrudeOil => (610.6, 1163.5, ExactDecimal.Parse("610.6"), ExactDecimal.Parse("1163.5")),
        PetroleumCommodityGroup.RefinedProducts => (610.6, 1163.5, ExactDecimal.Parse("610.6"), ExactDecimal.Parse("1163.5")),
        PetroleumCommodityGroup.LubricatingOils => (800.9, 1163.5, ExactDecimal.Parse("800.9"), ExactDecimal.Parse("1163.5")),
        _ => throw Invalid("Unsupported commodity group.")
    };

    // Ordered highest-to-lowest so closed lower band breakpoints (e.g. 770.3520) win over open upper overlaps.
    private static DensityBand[] DensityBands(PetroleumCommodityGroup group) => group switch
    {
        PetroleumCommodityGroup.CrudeOil => [new(610.6, 1163.5, true, 341.0957, 0.0, 0.0)],
        PetroleumCommodityGroup.LubricatingOils => [new(800.9, 1163.5, true, 0.0, 0.34878, 0.0)],
        PetroleumCommodityGroup.RefinedProducts => [
            new(838.3127, 1163.5, true, 103.8720, 0.2701, 0.0),
            new(787.5195, 838.3127, false, 330.3010, 0.0, 0.0),
            new(770.3520, 787.5195, false, 1489.0670, 0.0, -0.00186840),
            new(610.6, 770.3520, false, 192.4571, 0.2438, 0.0)
        ],
        _ => throw Invalid("Unsupported commodity group.")
    };

    private static void RequireDensityInBand(double rho60, double minRho, double maxRho, PetroleumCommodityGroup group)
    {
        if (!double.IsFinite(rho60) || rho60 < minRho - 1e-6 || rho60 > maxRho + 1e-6)
            throw Invalid($"Base 60°F density ({rho60:F3} kg/m³) is outside the valid API MPMS 11.1 band [{minRho}, {maxRho}] kg/m³ for {FormatCommodityGroup(group)}.");
    }

    private static double ApiToDensityKgM3(double api)
    {
        if (!double.IsFinite(api) || 131.5 + api <= 0)
            throw Invalid("API gravity must satisfy 131.5 + API > 0.");
        return WaterDensity60KgM3 * (141.5 / (131.5 + api));
    }

    private static double RelativeDensityToKgM3(double rd)
    {
        if (!double.IsFinite(rd) || rd <= 0)
            throw Invalid("Relative density at 60°F must be strictly positive.");
        return WaterDensity60KgM3 * rd;
    }

    private static double ToIpts68TemperatureF(double temp90F)
    {
        var t90C = (temp90F - 32.0) * (5.0 / 9.0);
        var tau = t90C / 630.0;
        double deltaC = 0.0;
        double tauPower = tau;
        for (var i = 0; i < Its90ShiftCoefficients.Length; i++)
        {
            deltaC += Its90ShiftCoefficients[i] * tauPower;
            tauPower *= tau;
        }
        return temp90F - 1.8 * deltaC;
    }

    private static (double K0, double K1, double K2) ThermalCoefficients(PetroleumCommodityGroup group, double rho60) => group switch
    {
        PetroleumCommodityGroup.CrudeOil => (341.0957, 0.0, 0.0),
        PetroleumCommodityGroup.LubricatingOils => (0.0, 0.34878, 0.0),
        PetroleumCommodityGroup.RefinedProducts => rho60 switch
        {
            < 770.3520 => (192.4571, 0.2438, 0.0),
            < 787.5195 => (1489.0670, 0.0, -0.00186840),
            < 838.3127 => (330.3010, 0.0, 0.0),
            _ => (103.8720, 0.2701, 0.0)
        },
        _ => throw Invalid("Unsupported commodity group.")
    };

    private static (double Ctl, double Cpl, double Ctpl) ComputeFactors(
        PetroleumCommodityGroup group, double rho60, double temp90F, double pressurePsi)
    {
        var (k0, k1, k2) = ThermalCoefficients(group, rho60);
        return ComputeFactorsForCoefficients(k0, k1, k2, rho60, temp90F, pressurePsi);
    }

    private static (double Ctl, double Cpl, double Ctpl) ComputeFactorsForCoefficients(
        double k0, double k1, double k2, double rho60, double temp90F, double pressurePsi)
    {
        var tStar = ToIpts68TemperatureF(temp90F);
        var a = (Delta60 / 2.0) * ((k0 / rho60 + k1) / rho60 + k2);
        var denomB = k0 + (k1 + k2 * rho60) * rho60;
        if (Math.Abs(denomB) < 1e-18)
            throw Invalid("API MPMS 11.1 thermal expansion denominator vanished.");
        var b = (2.0 * k0 + k1 * rho60) / denomB;
        var rhoStar = rho60 * (1.0 + (Math.Exp(a * (1.0 + 0.8 * a)) - 1.0) / (1.0 + a * (1.0 + 1.6 * a) * b));
        var alpha60 = (k0 / rhoStar + k1) / rhoStar + k2;
        var dt = tStar - BaseTemp60Star;
        var ctl = Math.Exp(-alpha60 * dt * (1.0 + 0.8 * alpha60 * (dt + Delta60)));
        var fp = Math.Exp(-1.99470 + 0.00013427 * tStar + (793920.0 + 2326.0 * tStar) / (rhoStar * rhoStar));
        var cplDenominator = 1.0 - 1e-5 * fp * pressurePsi;
        if (!double.IsFinite(cplDenominator) || cplDenominator <= 0.0)
            throw Invalid("Pressure compressibility factor exceeded API MPMS 11.1 domain.");
        var cpl = 1.0 / cplDenominator;
        var ctpl = ctl * cpl;
        if (!double.IsFinite(ctl) || !double.IsFinite(cpl) || !double.IsFinite(ctpl) || ctpl <= 0)
            throw Invalid("API MPMS 11.1 volume correction factor is not finite.");
        return (ctl, cpl, ctpl);
    }

    // API MPMS Ch. 11.1-2004 §11.1.6.2 observed-density inversion solved via
    // bracketed Newton-Raphson with bisection safeguard over each smooth band so
    // transition-zone steep slopes (T > 235°F) and published 4-decimal breakpoints
    // never diverge or oscillate.
    private static double InvertObservedDensity(
        PetroleumCommodityGroup group, double rhoObservedAdjusted, double temp90F, double pressurePsi)
    {
        var bands = DensityBands(group);
        double EvalBandResidual(DensityBand band, double rho) =>
            rho * ComputeFactorsForCoefficients(band.K0, band.K1, band.K2, rho, temp90F, pressurePsi).Ctpl - rhoObservedAdjusted;

        foreach (var band in bands)
        {
            var fLo = EvalBandResidual(band, band.Min);
            var fHi = EvalBandResidual(band, band.Max);
            if (Math.Abs(fLo) <= 1e-12) return band.Min;
            if (band.UpperClosed && Math.Abs(fHi) <= 1e-12) return band.Max;
            var bracketed = fLo <= 0.0 && (band.UpperClosed ? fHi >= 0.0 : fHi > 0.0);
            if (!bracketed) continue;

            var lo = band.Min;
            var hi = band.Max;
            var x = lo - fLo * (hi - lo) / (fHi - fLo);
            if (!(x > lo && x < hi)) x = 0.5 * (lo + hi);

            for (var iter = 0; iter < 60; iter++)
            {
                var fx = EvalBandResidual(band, x);
                if (Math.Abs(fx) <= 1e-12 * Math.Max(1.0, rhoObservedAdjusted) || hi - lo <= 1e-13)
                    break;
                if (fx < 0.0) lo = x;
                else hi = x;

                var h = Math.Min(1e-5, 0.25 * (hi - lo));
                var xNext = 0.5 * (lo + hi);
                if (h > 0.0 && x - h >= band.Min && x + h <= band.Max)
                {
                    var df = (EvalBandResidual(band, x + h) - EvalBandResidual(band, x - h)) / (2.0 * h);
                    if (double.IsFinite(df) && df > 0.0)
                    {
                        var newton = x - fx / df;
                        if (newton > lo && newton < hi) xNext = newton;
                    }
                }
                x = xNext;
            }

            if (x >= band.Min && (band.UpperClosed ? x <= band.Max : x < band.Max))
            {
                var (_, _, verifyCtpl) = ComputeFactors(group, x, temp90F, pressurePsi);
                if (Math.Abs(x * verifyCtpl - rhoObservedAdjusted) <= 1e-8)
                    return x;
            }
        }

        // Refined products have ~1e-5 kg/m³ published-table step gaps at band breakpoints
        // (770.3520, 787.5195, 838.3127). Accept an observed density strictly inside
        // an interior breakpoint gap only if the breakpoint residual is within 1e-4 kg/m³.
        if (group == PetroleumCommodityGroup.RefinedProducts)
        {
            for (var i = 0; i < bands.Length - 1; i++)
            {
                var upper = bands[i];
                var lower = bands[i + 1];
                var bp = upper.Min;
                var leftObs = bp * ComputeFactorsForCoefficients(lower.K0, lower.K1, lower.K2, bp, temp90F, pressurePsi).Ctpl;
                var rightObs = bp * ComputeFactorsForCoefficients(upper.K0, upper.K1, upper.K2, bp, temp90F, pressurePsi).Ctpl;
                if (rhoObservedAdjusted > Math.Min(leftObs, rightObs) &&
                    rhoObservedAdjusted < Math.Max(leftObs, rightObs) &&
                    Math.Abs(bp * ComputeFactors(group, bp, temp90F, pressurePsi).Ctpl - rhoObservedAdjusted) <= 1e-4)
                    return bp;
            }
        }

        throw Invalid($"Observed density ({rhoObservedAdjusted:F3} kg/m³ at {temp90F:F2}°F, {pressurePsi:F2} psig) is outside the valid API MPMS 11.1 base density range for {FormatCommodityGroup(group)}.");
    }

    private static double ToDouble(ExactDecimal value) =>
        double.Parse(value.ToString(), CultureInfo.InvariantCulture);

    private static ExactDecimal RoundDoubleToPlaces(double value, int decimalPlaces)
    {
        if (!double.IsFinite(value))
            throw Invalid("Calculated petroleum measurement value is not finite.");
        // Format at 15 decimal places (within IEEE-754 double precision) and round deterministically via BigInteger ties-to-even.
        var exact15 = ExactDecimal.Parse(value.ToString("F15", CultureInfo.InvariantCulture));
        return RoundExactDecimalToPlaces(exact15, decimalPlaces);
    }

    internal static ExactDecimal RoundExactDecimalToPlaces(ExactDecimal value, int decimalPlaces)
    {
        if (decimalPlaces is < 0 or > 18)
            throw Invalid("Decimal places must be between 0 and 18.");
        var step = BigInteger.Pow(10, 18 - decimalPlaces);
        var roundedUnits = IntegerRounding.RoundQuotient(value.ScaledValue, step, MidpointRounding.ToEven);
        return ExactDecimal.FromScaled(roundedUnits * step);
    }

    private static ExactDecimal RoundScaledProduct(BigInteger productOfScaled, int factorCount, int decimalPlaces)
    {
        var denominator = BigInteger.Pow(ExactDecimal.WorkingScale, factorCount);
        return RoundScaledQuotient(productOfScaled, denominator, decimalPlaces);
    }

    internal static ExactDecimal RoundScaledQuotient(BigInteger numerator, BigInteger denominator, int decimalPlaces)
    {
        if (denominator.Sign <= 0 || decimalPlaces is < 0 or > 18)
            throw Invalid("Invalid exact rounding denominator or precision.");
        var scalePlaces = BigInteger.Pow(10, decimalPlaces);
        var roundedUnits = IntegerRounding.RoundQuotient(numerator * scalePlaces, denominator, MidpointRounding.ToEven);
        var targetStep = BigInteger.Pow(10, 18 - decimalPlaces);
        return ExactDecimal.FromScaled(roundedUnits * targetStep);
    }
}
