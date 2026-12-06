using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

// D512 Increment 8 — Slice 8A (D537): curve volatility term structures, monthly bucket vegas,
// explicit ATM (k = 0) listed-option surface bindings, HRCO unified curve marks, per-source
// sticky-moneyness scoping, joint finite-difference Vanna/Volga, and Scenario.Id continuity.
internal static class VolSurfaceCurveTermStructureChecks
{
    private static readonly OptionNumericalPolicy Black76 = OptionNumericalPolicies.Require(OptionNumericalPolicies.Black76);
    private static readonly IVolModel Model = VolModels.Require(VolModels.QuadraticLogMoneyness);
    private static readonly DateOnly JanMonth = new(2041, 1, 1);
    private static readonly DateOnly FebMonth = new(2041, 2, 1);
    private static readonly DateOnly MarMonth = new(2041, 3, 1);
    private static readonly DateTimeOffset BaseAt = Fixture.Utc("2040-12-18T00:00:00Z");
    private static readonly DateTimeOffset JanExpiry = Fixture.Utc("2040-12-26T18:30:00Z");
    private static readonly DateTimeOffset FebExpiry = Fixture.Utc("2041-01-25T18:30:00Z");
    private static readonly DateTimeOffset GapExpiry = Fixture.Utc("2041-02-25T18:30:00Z");
    private static readonly SurfaceSliceKey JanSlice = new(JanExpiry, "future_jan");
    private static readonly SurfaceSliceKey FebSlice = new(FebExpiry, "future_feb");
    private static readonly SurfaceSliceKey GapSlice = new(GapExpiry, "future_mar");

    internal static void Run()
    {
        Check("curve-vol monthly bucket vegas isolate repricing by month, sum identically to whole-curve vega, and match Kirk oracle", CurveVolMonthlyBucketVegasAndReuse);
        Check("ATM (k = 0) listed-surface binding produces exact net portfolio vega with listed options and zero b/c sensitivity", AtmSurfaceBoundSharedScenarioNetVega);
        Check("mixed book under sticky_moneyness_model_v1 scopes smile transport per volatility source while still refusing unbound listed options", MixedBookStickyMoneynessScoping);
        Check("a book valued without a stated volatility dynamics has exactly the values and Greeks it has under sticky strike", OmittedDynamicsValuesAsStickyStrike);
        Check("gas exercise rights consume curve-vol term structures and ATM surface bindings through PricingInputs.Volatility", GasExerciseCurveVolAndAtmBinding);
        Check("joint finite differences compute convergent Vanna and Volga on both curve-vol buckets and listed surfaces", JointFiniteDifferenceVannaAndVolga);
        Check("Scenario.Id preserves pre-0489 hashes when BucketMonth is null and validation refuses invalid combinations", ScenarioIdContinuityAndRefusals);
        Console.WriteLine("Curve volatility term structure checks passed.");
    }

    private static void CurveVolMonthlyBucketVegasAndReuse()
    {
        var env = TwoMonthHrcoFixture.Create();
        var powerSurface = CurveVolatilityTermStructures.TargetId(env.PowerCurve);
        var fuelSurface = CurveVolatilityTermStructures.TargetId(env.FuelCurve);

        var powerAllAbs = new ConnectedVolatilityBump(powerSurface, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention);
        var powerJanAbs = powerAllAbs with { BucketMonth = JanMonth };
        var powerFebAbs = powerAllAbs with { BucketMonth = FebMonth };
        var powerAllRel = new ConnectedVolatilityBump(powerSurface, VolSurfaceShockDefault.Relative, D("0.05"), ConnectedVolatilityBump.RelativeConvention);
        var powerJanRel = powerAllRel with { BucketMonth = JanMonth };
        var powerFebRel = powerAllRel with { BucketMonth = FebMonth };
        var fuelAllAbs = new ConnectedVolatilityBump(fuelSurface, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention);

        var run = RiskEngine.CalculateExact(env.Prepared, [],
            [powerAllAbs, powerJanAbs, powerFebAbs, powerAllRel, powerJanRel, powerFebRel, fuelAllAbs],
            RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var vf = run.Groups[0].VolatilityFactors;
        Equal(7, vf.Length, "7 curve-vol factors");

        // Exact unit reuse: Feb bucket bump must reprice ONLY the 2-month HRCO (1 unit), skipping the Jan-only HRCO!
        Equal(2, vf[0].UpWork.UnitPricerCalls, "whole power curve up reprices both strips");
        Equal(2, vf[1].UpWork.UnitPricerCalls, "Jan bucket up reprices both strips");
        Equal(1, vf[2].UpWork.UnitPricerCalls, "Feb bucket up reprices ONLY the 2-month strip");
        Equal(1, vf[2].DownWork.UnitPricerCalls, "Feb bucket down reprices ONLY the 2-month strip");
        Equal(1, vf[5].UpWork.UnitPricerCalls, "Feb relative bucket up reprices ONLY the 2-month strip");

        // Exact rational additivity: Jan bucket vega + Feb bucket vega == Whole-curve vega!
        var totalAbs = vf[0].Totals.Single().Values.Sensitivity.Value;
        var sumAbs = vf[1].Totals.Single().Values.Sensitivity.Value.Add(vf[2].Totals.Single().Values.Sensitivity.Value);
        Equal(totalAbs, sumAbs, "monthly absolute curve-vol vegas sum identically to parallel curve-vol vega");

        var totalRel = vf[3].Totals.Single().Values.Sensitivity.Value;
        var sumRel = vf[4].Totals.Single().Values.Sensitivity.Value.Add(vf[5].Totals.Single().Values.Sensitivity.Value);
        Equal(totalRel, sumRel, "monthly relative curve-vol vegas sum identically to parallel relative curve-vol vega");

        // Positive power vega; under rho=0.8 with w*sigma_F < rho*sigma_P, fuel curve vega is strictly negative.
        var zero = ExactMoney.Parse("0", env.Currency);
        if (totalAbs.CompareTo(zero) <= 0)
            throw new Exception($"Expected strictly positive power curve vega, got {totalAbs.ToExactString()}.");
        if (vf[6].Totals.Single().Values.Sensitivity.Value.CompareTo(zero) >= 0)
            throw new Exception($"Expected strictly negative correlated fuel curve vega, got {vf[6].Totals.Single().Values.Sensitivity.Value.ToExactString()}.");
        var fuelPos = vf[6].Positions.Single(p => p.ValuationId == env.TwoMonthStrip.Id).Values;
        Equal(env.ExpectedTwoMonthPv(janFuelVol: "0.46", febFuelVol: "0.41"), fuelPos.Up, "fuel up PV matches independent Kirk oracle");
        Equal(env.ExpectedTwoMonthPv(janFuelVol: "0.44", febFuelVol: "0.39"), fuelPos.Down, "fuel down PV matches independent Kirk oracle");

        // Independent numerical oracle parity for Feb bucket Up/Down PV on the 2-month strip.
        var febPos = vf[2].Positions.Single(p => p.ValuationId == env.TwoMonthStrip.Id).Values;
        var expectedUp = env.ExpectedTwoMonthPv(janPowerVol: "0.6", febPowerVol: "0.56");
        var expectedDown = env.ExpectedTwoMonthPv(janPowerVol: "0.6", febPowerVol: "0.54");
        Equal(expectedUp, febPos.Up, "Feb bucket up PV matches independent Kirk oracle");
        Equal(expectedDown, febPos.Down, "Feb bucket down PV matches independent Kirk oracle");

        // Unheld bucket month must refuse with risk_dependency (never silently zero).
        Refused("risk_dependency", () => RiskEngine.CalculateExact(env.Prepared, [],
            [powerAllAbs with { BucketMonth = MarMonth }], RiskEngine.ExactNumericalPolicy));
    }

    private static void AtmSurfaceBoundSharedScenarioNetVega()
    {
        var env = TwoMonthHrcoFixture.CreateWithListedOptionSurface(VolTransportWingRules.ModelContinuation);
        var surface = env.BoundSurface;
        var surfaceId = surface.Source.SurfaceRevisionId;

        // Verify ATM (k = 0) resolution matches quadratic model level 'a' exactly and refuses gap/missing slices.
        var (atmJan, transportJan) = CurveVolatilityTermStructures.ResolveAtmVolatility(surface, JanSlice);
        var fittedA = surface.Result.Expiries.Single(e => e.ExpiryAt == JanExpiry && e.UnderlyingCode == "future_jan").Parameters!.A;
        Equal(fittedA.ToString(), atmJan, "ATM k=0 volatility equals fitted parameter a");
        var diffA = fittedA - L("0.45");
        if (diffA.CompareTo(L("-0.0000000000000000000000001")) < 0 || diffA.CompareTo(L("0.0000000000000000000000001")) > 0)
            throw new Exception($"Fitted parameter a drifted from 0.45: {fittedA}");
        Equal(SurfaceCoordinateKind.AtmForward, transportJan.CoordinateKind, "transport coordinate kind is AtmForward");
        Equal(JanSlice, transportJan.Slice!, "transport preserves exact slice");
        Refused("vol_surface_atm_unfitted", () => CurveVolatilityTermStructures.ResolveAtmVolatility(surface, GapSlice));
        Refused("vol_surface_slice_missing", () => CurveVolatilityTermStructures.ResolveAtmVolatility(surface, new(Fixture.Utc("2041-04-25T18:30:00Z"), "ng_j41")));

        // Run shared-scenario shocks across the portfolio holding BOTH a short listed European option AND a long ATM-bound HRCO!
        var wholeAbs = new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention);
        var janAbs = wholeAbs with { Slice = JanSlice };
        var janRel = new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Relative, D("0.05"), ConnectedVolatilityBump.RelativeConvention) { Slice = JanSlice };
        var janA = new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.01"), ConnectedVolatilityBump.ModelParameterConvention)
        { Slice = JanSlice, ModelId = Model.Id, ModelParameter = "a" };
        var janB = new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.05"), ConnectedVolatilityBump.ModelParameterConvention)
        { Slice = JanSlice, ModelId = Model.Id, ModelParameter = "b" };
        var janC = new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.05"), ConnectedVolatilityBump.ModelParameterConvention)
        { Slice = JanSlice, ModelId = Model.Id, ModelParameter = "c" };

        // Run wholeAbs + janRel + janA + janB + janC (note: janAbs and janA are collinear on JanSlice, so run janAbs separately).
        var run1 = RiskEngine.CalculateExact(env.Prepared, [], [wholeAbs, janRel, janA, janB, janC], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var run2 = RiskEngine.CalculateExact(env.Prepared, [], [janAbs], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);

        var vfWhole = run1.Groups[0].VolatilityFactors[0];
        var vfJanA = run1.Groups[0].VolatilityFactors[2];
        var vfJanB = run1.Groups[0].VolatilityFactors[3];
        var vfJanC = run1.Groups[0].VolatilityFactors[4];
        var vfJanAbs = run2.Groups[0].VolatilityFactors[0];

        // Exact net portfolio vega in ONE shared scenario: long call vega (> 0) + long HRCO correlated fuel vega (< 0) == book net vega!
        var optPos = vfJanAbs.Positions.Single(p => p.ValuationId == env.OptionInstrument.Id).Values.Sensitivity.Value;
        var hrcoPos = vfJanAbs.Positions.Single(p => p.ValuationId == env.AtmHrcoInstrument.Id).Values.Sensitivity.Value;
        var netTotal = vfJanAbs.Totals.Single().Values.Sensitivity.Value;
        var zero = ExactMoney.Parse("0", env.Currency);
        if (optPos.CompareTo(zero) <= 0) throw new Exception("Long listed call must have positive vega.");
        if (hrcoPos.CompareTo(zero) >= 0) throw new Exception("Long HRCO bound to correlated fuel surface must have negative fuel vega.");
        Equal(optPos.Add(hrcoPos), netTotal, "net portfolio vega equals sum of listed option and ATM-bound HRCO in one shared scenario");
        Equal(vfWhole.Totals.Single().Values.Sensitivity.Value, netTotal, "whole surface matches single active Jan slice");

        // Quadratic level 'a' sensitivity matches parallel absolute vega bit-for-bit on BOTH listed option and ATM-bound HRCO!
        Equal(vfJanAbs.Positions.Single(p => p.ValuationId == env.AtmHrcoInstrument.Id).Values.Sensitivity.Value,
            vfJanA.Positions.Single(p => p.ValuationId == env.AtmHrcoInstrument.Id).Values.Sensitivity.Value,
            "ATM-bound HRCO level 'a' sensitivity equals parallel absolute vega bit-for-bit");

        // Quadratic slope 'b' and curvature 'c' have EXACTLY ZERO impact on ATM (k = 0) HRCO,
        // and BookValuation.PV skips repricing the ATM-bound HRCO completely!
        Equal(zero, vfJanB.Positions.Single(p => p.ValuationId == env.AtmHrcoInstrument.Id).Values.Sensitivity.Value, "ATM HRCO has exact zero slope 'b' vega");
        Equal(zero, vfJanC.Positions.Single(p => p.ValuationId == env.AtmHrcoInstrument.Id).Values.Sensitivity.Value, "ATM HRCO has exact zero curvature 'c' vega");
        Equal(1, vfJanB.UpWork.UnitPricerCalls, "slope 'b' shift reprices ONLY the listed OTM option, skipping ATM HRCO");
        Equal(1, vfJanC.UpWork.UnitPricerCalls, "curvature 'c' shift reprices ONLY the listed OTM option, skipping ATM HRCO");
        if (vfJanB.Positions.Single(p => p.ValuationId == env.OptionInstrument.Id).Values.Sensitivity.Value == zero)
            throw new Exception("OTM listed option must have nonzero slope 'b' vega.");
    }

    private static void MixedBookStickyMoneynessScoping()
    {
        // Mixed book under sticky_moneyness_model_v1:
        // 1. Surface-bound listed OTM option (gets sticky-moneyness smile slide),
        // 2. Direct curve-vol HRCO (bypasses smile transport cleanly),
        // 3. ATM (k = 0) surface-bound HRCO (validates wing rule & fitted slice, exact zero smile slide).
        var smEnv = TwoMonthHrcoFixture.CreateWithListedOptionSurface(VolTransportWingRules.ModelContinuation,
            dynamics: VolSurfaceDynamics.StickyMoneynessModel, includeDirectHrco: true);
        var ssEnv = TwoMonthHrcoFixture.CreateWithListedOptionSurface(VolTransportWingRules.ModelContinuation,
            dynamics: VolSurfaceDynamics.StickyStrike, includeDirectHrco: true);

        var fuelBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new PointCurveTarget(smEnv.FutureCurve, [smEnv.FuturePoint]),
            smEnv.FuelUnit, D("0.1"), ConnectedRiskBump.Convention);
        var ssFuelBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new PointCurveTarget(ssEnv.FutureCurve, [ssEnv.FuturePoint]),
            ssEnv.FuelUnit, D("0.1"), ConnectedRiskBump.Convention);
        var smRun = RiskEngine.CalculateExact(smEnv.Prepared, [fuelBump], [], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var ssRun = RiskEngine.CalculateExact(ssEnv.Prepared, [ssFuelBump], [], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);

        // Listed OTM option delta MUST differ between sticky strike and sticky moneyness (because b = -0.15 != 0).
        var smOptDelta = smRun.Groups[0].Factors[0].Positions.Single(p => p.ValuationId == smEnv.OptionInstrument.Id).Values.Delta.Value.ToExactString();
        var ssOptDelta = ssRun.Groups[0].Factors[0].Positions.Single(p => p.ValuationId == ssEnv.OptionInstrument.Id).Values.Delta.Value.ToExactString();
        if (smOptDelta == ssOptDelta)
            throw new Exception("Listed OTM option delta must reflect sticky-moneyness smile slide.");

        // Direct curve-vol HRCO and ATM surface-bound HRCO must keep exact identical delta (zero smile slide!).
        var smDirectDelta = smRun.Groups[0].Factors[0].Positions.Single(p => p.ValuationId == smEnv.DirectHrcoInstrument!.Id).Values.Delta.Value.ToExactString();
        var ssDirectDelta = ssRun.Groups[0].Factors[0].Positions.Single(p => p.ValuationId == ssEnv.DirectHrcoInstrument!.Id).Values.Delta.Value.ToExactString();
        Equal(ssDirectDelta, smDirectDelta, "direct curve-vol HRCO delta unchanged under sticky_moneyness_model_v1");

        var smAtmDelta = smRun.Groups[0].Factors[0].Positions.Single(p => p.ValuationId == smEnv.AtmHrcoInstrument.Id).Values.Delta.Value.ToExactString();
        var ssAtmDelta = ssRun.Groups[0].Factors[0].Positions.Single(p => p.ValuationId == ssEnv.AtmHrcoInstrument.Id).Values.Delta.Value.ToExactString();
        Equal(ssAtmDelta, smAtmDelta, "ATM surface-bound HRCO delta unchanged (k = 0 => zero smile slide)");

        // Unbound listed option (SourceKind == null, Transport == null) MUST STILL refuse with vol_dynamics_policy!
        Refused("vol_dynamics_policy", () =>
            TwoMonthHrcoFixture.CreateWithListedOptionSurface(VolTransportWingRules.ModelContinuation,
                dynamics: VolSurfaceDynamics.StickyMoneynessModel, unboundListedOption: true));

        // ATM surface-bound HRCO on a surface with null wing rule MUST STILL refuse with vol_dynamics_wing_rule_missing!
        Refused("vol_dynamics_wing_rule_missing", () =>
            TwoMonthHrcoFixture.CreateWithListedOptionSurface(wingRule: null,
                dynamics: VolSurfaceDynamics.StickyMoneynessModel));
    }

    // Saved risk definitions ran without stating a dynamics until migration 0503 recorded sticky strike for each. A surface-bound
    // listed option and ATM- and curve-bound heat-rate calls keep every base and shocked value and Greek under that record.
    private static void OmittedDynamicsValuesAsStickyStrike()
    {
        string[] Values(string? dynamics)
        {
            var env = TwoMonthHrcoFixture.CreateWithListedOptionSurface(VolTransportWingRules.ModelContinuation, dynamics, includeDirectHrco: true);
            var bump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new PointCurveTarget(env.FutureCurve, [env.FuturePoint]),
                env.FuelUnit, D("0.1"), ConnectedRiskBump.Convention);
            var positions = RiskEngine.CalculateExact(env.Prepared, [bump], [], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings)
                .Groups[0].Factors[0].Positions;
            return [.. new[] { env.OptionInstrument.Id, env.AtmHrcoInstrument.Id, env.DirectHrcoInstrument!.Id }
                .Select(id => positions.Single(p => p.ValuationId == id).Values)
                .Select(v => string.Join(" ", new[] { v.Base, v.Up, v.Down, v.Delta.Value, v.Gamma.Value }.Select(m => m.ToExactString())))];
        }
        var stickyStrike = Values(VolSurfaceDynamics.StickyStrike);
        var omitted = Values(null);
        string[] names = ["surface-bound listed option", "ATM-bound heat-rate call", "curve-bound heat-rate call"];
        for (var i = 0; i < names.Length; i++)
            Equal(stickyStrike[i], omitted[i], $"{names[i]} base, shocked values, delta and gamma without a stated dynamics");
    }

    private static void GasExerciseCurveVolAndAtmBinding()
    {
        var f = new GasPricingScheduleFixture();
        var from = f.From.AddDays(2);
        var to = from.AddDays(1);
        var point = f.Instrument.PriceLookups[6];
        var native = f.Instrument.Assignments[0];
        var assignment = new GasValuationAssignment(native.Key, native.Location, native.Product, point.Contract.DeliveryFrom,
            point.Contract.DeliveryTo, point.Settlement, f.Quote, new(point.Market, point.Contract), point.Fixing, native.Adjustment);
        var gas = new PhysicalGasSide(Guid.NewGuid(), native.Location, native.Product, new(f.Clock, from, to,
            GasQuantityBasis.PerOperatingDay, new(D("1"), f.Quote.Quantity), GasFuelConvention.None, default), [assignment], SyntheticSideCalendars.Physical());
        var payAt = f.Clock.Boundary(to).AddDays(2);
        var period = new FixedSidePeriod(from, to, payAt, new(1, 1), null) { DeliveryCompletionAt = f.Clock.Boundary(to) };
        var payment = new FixedSide(Guid.NewGuid(), new FlatPrice(new UnitPrice(D("3"), f.Quote)), f.Quote,
            gas.UnitQuantity, [period], SyntheticSideCalendars.Dated(false), gasDeliveryClock: f.Clock);
        var exerciseAt = f.Clock.Boundary(from).AddHours(-1);
        var right = new ExerciseRight(0, [0, 1], ExercisePeriod.DeliveryDay, ExerciseHolder.Us, ExerciseSettlement.Physical,
            KirkSpreadCall.Implementation, OptionNumericalPolicies.ActualOver365FixedInstant, [new(from, to, exerciseAt)]);
        var month = new DateOnly(from.Year, from.Month, 1);
        var curve = assignment.Projection.Market.Curve;
        var curveTargetId = CurveVolatilityTermStructures.TargetId(curve);
        var volInput = new VolatilityInput(Guid.NewGuid(), "0.5", VolatilityInput.Annualized)
        {
            SurfaceId = curveTargetId,
            BucketMonth = month,
            SourceKind = VolatilityInput.CurveTermStructureSource
        };
        var marks = new ExerciseMarks([new(curve, month, volInput)], [], ExerciseMarks.HeldLogReturn);
        RetainedGasMember Member(Side side, bool receive) => new(side.Id, D(receive ? "1" : "-1"), ExactRatio.One,
            BookedSideProgram.Compile(ScheduleDefinitionCompiler.Generate(side, lifecycle: ScheduleLifecycleSelection.StartedPhysicalDelivery)), 0);
        var instrument = new RetainedGasInstrument(f.Instrument.Id, [Member(gas, true), Member(payment, false)],
            [assignment], [0, 0], [assignment.Lookup], [right], marks);
        var q = ExactQuantity.FromRatio(new(10000, 1), f.Quote.Quantity);
        var rawState = f.State([new(0, from, q, q, PhysicalLifecycle.ContractQuantity, [])]);
        var state = new PhysicalCashState(rawState.TradeId, rawState.BindingId, new(D("10000"), f.Quote.Quantity),
            rawState.BookId, [], PhysicalCashState.Policy, ownerDays: rawState.OwnerDays);

        var (prepared, _) = f.Prepare(instrument, state, exerciseAt.AddDays(-30), "3.20");
        var bumpWhole = new ConnectedVolatilityBump(curveTargetId, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention);
        var bumpMonth = bumpWhole with { BucketMonth = month };
        var run = RiskEngine.CalculateExact(prepared, [], [bumpWhole, bumpMonth], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var vegaWhole = run.Groups[0].VolatilityFactors[0].Totals.Single().Values.Sensitivity.Value;
        var vegaMonth = run.Groups[0].VolatilityFactors[1].Totals.Single().Values.Sensitivity.Value;
        Equal(vegaWhole, vegaMonth, "gas exercise monthly bucket vega matches whole-curve vega");
        if (vegaWhole.CompareTo(ExactMoney.Parse("0", vegaWhole.Currency)) <= 0)
            throw new Exception("Long gas exercise right must have strictly positive curve-vol vega.");
    }

    private static void JointFiniteDifferenceVannaAndVolga()
    {
        var env = TwoMonthHrcoFixture.Create();
        var powerSurface = CurveVolatilityTermStructures.TargetId(env.PowerCurve);
        var priceAxis = new ConnectedSensitivityAxis("power_price",
            new PriceSensitivityInput(new(CurveShockCoordinate.MarketQuote, new PointCurveTarget(env.PowerCurve, [env.PowerJanPoint]),
                env.PowerUnit, D("0.50"), ConnectedRiskBump.Convention)),
            new(D("0.5"), D("0.05")), new(D("0.5"), D("0.05")));
        var volAxis = new ConnectedSensitivityAxis("power_vol_jan",
            new ParallelVolatilitySensitivityInput(powerSurface, D("0.01"), VolSurfaceShockDefault.Absolute, ParallelVolatilitySensitivityInput.Convention)
            { BucketMonth = JanMonth },
            new(D("1"), D("0.05")), new(D("10"), D("0.05")));
        var vanna = new ConnectedMixedSensitivity("power_vanna_jan", "power_price", "power_vol_jan", new(D("1"), D("0.05")));

        var fd = RiskEngine.CalculateFiniteDifferences(env.Prepared,
            new(ConnectedFiniteDifferenceRequest.HalfNominalDouble, [priceAxis, volAxis], [vanna]),
            RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);

        var volDelta = fd.Derivatives.Single(d => d.Id == "power_vol_jan" && d.Formula == RiskEngine.CentralDelta);
        var volga = fd.Derivatives.Single(d => d.Id == "power_vol_jan" && d.Formula == RiskEngine.CentralGamma);
        var mixedVanna = fd.Derivatives.Single(d => d.Id == "power_vanna_jan" && d.Formula == RiskEngine.CentralMixedGamma);

        Equal(ScenarioFactorUnit.AnnualizedVolatility, volDelta.FactorUnits.Single(), "vol first-derivative unit");
        Equal(2, volga.FactorUnits.Length, "volga has 2 vol units");
        Equal(ScenarioFactorUnit.AnnualizedVolatility, volga.FactorUnits[0], "volga unit 0");
        Equal(ScenarioFactorUnit.AnnualizedVolatility, volga.FactorUnits[1], "volga unit 1");
        Equal(ScenarioFactorUnit.ForPrice(env.PowerUnit), mixedVanna.FactorUnits[0], "vanna price unit");
        Equal(ScenarioFactorUnit.AnnualizedVolatility, mixedVanna.FactorUnits[1], "vanna vol unit");

        var zero = ExactMoney.Parse("0", env.Currency);
        var volgaEst = volga.Groups[0].Totals.Single().Estimate;
        var vannaEst = mixedVanna.Groups[0].Totals.Single().Estimate;
        if (!volgaEst.Stable || volgaEst.Nominal == zero)
            throw new Exception($"Expected stable nonzero Volga, got {volgaEst}.");
        if (!vannaEst.Stable || vannaEst.Nominal == zero)
            throw new Exception($"Expected stable nonzero Vanna, got {vannaEst}.");

        // Independent central-difference cross-check on 2-month strip nominal Vanna:
        // (V(P+hP, s+hV) - V(P+hP, s-hV) - V(P-hP, s+hV) + V(P-hP, s-hV)) / (4 * hP * hV).
        var pp = env.ExpectedTwoMonthPv(janPower: "50.5", janPowerVol: "0.61");
        var pm = env.ExpectedTwoMonthPv(janPower: "50.5", janPowerVol: "0.59");
        var mp = env.ExpectedTwoMonthPv(janPower: "49.5", janPowerVol: "0.61");
        var mm = env.ExpectedTwoMonthPv(janPower: "49.5", janPowerVol: "0.59");
        var expectedVanna = pp.Subtract(pm).Subtract(mp).Add(mm).DivideBy(D("4")).DivideBy(D("0.50")).DivideBy(D("0.01"));
        var actualTwoMonthVanna = mixedVanna.Groups[0].Positions.Single(p => p.ValuationId == env.TwoMonthStrip.Id).Estimate.Nominal;
        Equal(expectedVanna, actualTwoMonthVanna, "nominal Vanna matches independent 4-corner Kirk central difference bit-for-bit");
    }

    private static void ScenarioIdContinuityAndRefusals()
    {
        var env = TwoMonthHrcoFixture.Create();
        var powerSurface = CurveVolatilityTermStructures.TargetId(env.PowerCurve);
        var baseScenario = env.Prepared.Scenario;

        // BucketMonth == null must serialize identically to pre-0489 ParallelSurface shifts (and produce distinct ID from BucketMonth != null).
        var whole = baseScenario.WithLayer([], null, [new VolatilityShift(powerSurface, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true }]);
        var jan = baseScenario.WithLayer([], null, [new VolatilityShift(powerSurface, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true, BucketMonth = JanMonth }]);
        if (whole.Id == jan.Id)
            throw new Exception("Bucket-scoped shift must produce a distinct Scenario.Id from whole-curve shift.");

        // Non-first-of-month BucketMonth, BucketMonth without ParallelSurface, BucketMonth+Slice, BucketMonth+ModelParameter all refuse.
        Refused("volatility_input", () => _ = new VolatilityInput(Guid.NewGuid(), "0.5", VolatilityInput.Annualized) { BucketMonth = new DateOnly(2041, 1, 15) });
        Refused("volatility_input", () => _ = new VolatilityInput(Guid.NewGuid(), "0.5", VolatilityInput.Annualized) { SourceKind = "unknown_source_v1" });
        Refused("scenario_volatility", () => baseScenario.WithLayer([], null, [new VolatilityShift(powerSurface, D("0.01"), VolatilityShift.ParentAdditive) { BucketMonth = JanMonth }]));
        Refused("scenario_volatility", () => baseScenario.WithLayer([], null, [new VolatilityShift(powerSurface, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true, BucketMonth = new DateOnly(2041, 1, 15) }]));
        Refused("scenario_volatility", () => baseScenario.WithLayer([], null, [new VolatilityShift(powerSurface, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true, BucketMonth = JanMonth, Slice = JanSlice }]));
        Refused("scenario_volatility", () => baseScenario.WithLayer([], null, [new VolatilityShift(powerSurface, D("0.01"), VolatilityShift.ModelParameterAdditive) { ParallelSurface = true, BucketMonth = JanMonth, ModelParameter = "a" }]));
        Refused("risk_bump", () => RiskEngine.CalculateExact(env.Prepared, [],
            [new ConnectedVolatilityBump(powerSurface, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention) { BucketMonth = new DateOnly(2041, 1, 15) }],
            RiskEngine.ExactNumericalPolicy));
        Refused("risk_bump", () => RiskEngine.CalculateExact(env.Prepared, [],
            [new ConnectedVolatilityBump(powerSurface, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention) { BucketMonth = JanMonth, Slice = JanSlice }],
            RiskEngine.ExactNumericalPolicy));
        Refused("risk_bump", () => RiskEngine.CalculateExact(env.Prepared, [],
            [new ConnectedVolatilityBump(powerSurface, ConnectedVolatilityBump.ModelParameterBasis, D("0.01"), ConnectedVolatilityBump.ModelParameterConvention) { BucketMonth = JanMonth, ModelId = Model.Id, ModelParameter = "a" }],
            RiskEngine.ExactNumericalPolicy));
        // Low #13 regression: ModelParameterVolatilitySensitivityInput enforces 2 * Size < MaxBumpSize for direct finite-difference callers.
        var badParamA = new ModelParameterVolatilitySensitivityInput(powerSurface, Model.Id, "a", D("0.5"), ModelParameterVolatilitySensitivityInput.Convention);
        var badParamB = new ModelParameterVolatilitySensitivityInput(powerSurface, Model.Id, "b", D("5"), ModelParameterVolatilitySensitivityInput.Convention);
        var tol = new FiniteDifferenceTolerance(D("1"), D("0.1"));
        Refused("risk_sensitivity", () => RiskEngine.CalculateFiniteDifferences(env.Prepared,
            new(ConnectedFiniteDifferenceRequest.HalfNominalDouble, [new("a_wide", badParamA, tol, tol)], []), RiskEngine.ExactNumericalPolicy));
        Refused("risk_sensitivity", () => RiskEngine.CalculateFiniteDifferences(env.Prepared,
            new(ConnectedFiniteDifferenceRequest.HalfNominalDouble, [new("b_wide", badParamB, tol, tol)], []), RiskEngine.ExactNumericalPolicy));
    }

    private sealed class TwoMonthHrcoFixture
    {
        public Fixture F { get; } = new();
        public CurveKey PowerCurve { get; }
        public CurveKey FuelCurve { get; }
        public CurveKey FutureCurve { get; }
        public Guid PowerJanPoint { get; }
        public Guid FuturePoint { get; }
        public PriceUnit PowerUnit { get; }
        public PriceUnit FuelUnit { get; }
        public ReferenceKey Currency { get; }
        public HeatRateCallInstrument TwoMonthStrip { get; }
        public HeatRateCallInstrument OneMonthStrip { get; }
        public PreparedConnectedPortfolioRisk Prepared { get; }

        private TwoMonthHrcoFixture(
            CurveKey powerCurve, CurveKey fuelCurve, CurveKey futureCurve,
            Guid powerJanPoint, Guid futurePoint, PriceUnit powerUnit, PriceUnit fuelUnit, ReferenceKey currency,
            HeatRateCallInstrument twoMonthStrip, HeatRateCallInstrument oneMonthStrip,
            PreparedConnectedPortfolioRisk prepared)
        {
            PowerCurve = powerCurve; FuelCurve = fuelCurve; FutureCurve = futureCurve;
            PowerJanPoint = powerJanPoint; FuturePoint = futurePoint;
            PowerUnit = powerUnit; FuelUnit = fuelUnit; Currency = currency;
            TwoMonthStrip = twoMonthStrip; OneMonthStrip = oneMonthStrip;
            Prepared = prepared;
        }

        public static TwoMonthHrcoFixture Create()
        {
            var f = new Fixture();
            var kJanP = f.K(5);
            var kFebP = f.K(6);
            var kJanG = f.K(2);
            var kFebG = f.K(7);
            var contracts = f.Contracts
                .Add(new(kFebP, ContractKind.Forward, new(2041, 2, 1), new(2041, 3, 1), Fixture.Utc("2041-03-01T00:00:00Z"), null))
                .Add(new(kFebG, ContractKind.Forward, new(2041, 2, 1), new(2041, 3, 1), Fixture.Utc("2041-03-01T00:00:00Z"), null));
            var powerCurve = new Curve(f.C("power_term"), f.Quotes[2].Key, f.R("location"), f.R("uniform"),
                new(SettlementKind.Index, f.R("power_index"), null), CurveRule.Direct, [kJanP, kFebP], [],
                ObservationRole.TraderMark, f.R("source"), null);
            var fuelCurve = new Curve(f.C("gas_term"), f.Quotes[0].Key, f.R("location"), f.R("uniform"),
                new(SettlementKind.Index, f.R("gas_index"), null), CurveRule.Direct, [kJanG, kFebG], [],
                ObservationRole.TraderMark, f.R("source"), null);
            var curves = f.Curves.Add(powerCurve).Add(fuelCurve);
            var model = new CurveModel(f.Revision, f.Reference, f.Quantities, f.Quotes, contracts, curves,
                [new(f.R("future_jan"), f.R("gas_quantity"), f.R("currency"), D("1"), D("0.025"),
                    f.R("location"), f.R("uniform"), new(2041, 1, 1), new(2041, 2, 1), Fixture.Utc("2040-12-28T00:00:00Z"),
                    f.R("gas_quantity"), D("40"), LotBasis.FixedTotal, Fixture.Utc("2040-01-01T00:00:00Z"), "cash")],
                [new(f.R("conversion_ratio"), NumericKind.QuantityRatio, f.R("gas_quantity"), f.R("power_quantity"), D("0"), D("100"))],
                [new(f.S(1), f.K(1), f.R("gas_out"), null), new(f.S(2), f.K(2), f.R("gas_basis"), null),
                 new(f.S(3), f.K(3), f.R("gas_basis"), null), new(f.S(4), f.K(4), f.R("power_basis"), null),
                 new(f.S(5), f.K(5), f.R("power_basis"), null), new(f.S(6), null, null, f.R("conversion_ratio")),
                 new(f.S(7), kJanP, f.R("power_out"), null), new(f.S(8), kJanG, f.R("gas_out"), null),
                 new(f.S(9), kFebP, f.R("power_out"), null), new(f.S(10), kFebG, f.R("gas_out"), null)]);

            SelectedObservation Obs(int s, string val) => new(new(f.S(s), InputUse.Variable),
                new(new(f.Revision.CatalogId, Guid.NewGuid()), f.S(s), f.R("source"), ObservationRole.TraderMark,
                    PublicationState.Final, BaseAt, D(val)));
            var snapshot = f.Snapshot() with
            {
                Selections = [.. f.Snapshot().Selections, Obs(7, "50"), Obs(8, "3.1"), Obs(9, "52"), Obs(10, "3.2")]
            };

            var pSurfaceId = CurveVolatilityTermStructures.TargetId(powerCurve.Key);
            var gSurfaceId = CurveVolatilityTermStructures.TargetId(fuelCurve.Key);
            var pJanVol = new VolatilityInput(Guid.NewGuid(), "0.6", VolatilityInput.Annualized) { SurfaceId = pSurfaceId, BucketMonth = JanMonth, SourceKind = VolatilityInput.CurveTermStructureSource };
            var pFebVol = new VolatilityInput(Guid.NewGuid(), "0.55", VolatilityInput.Annualized) { SurfaceId = pSurfaceId, BucketMonth = FebMonth, SourceKind = VolatilityInput.CurveTermStructureSource };
            var gJanVol = new VolatilityInput(Guid.NewGuid(), "0.45", VolatilityInput.Annualized) { SurfaceId = gSurfaceId, BucketMonth = JanMonth, SourceKind = VolatilityInput.CurveTermStructureSource };
            var gFebVol = new VolatilityInput(Guid.NewGuid(), "0.4", VolatilityInput.Annualized) { SurfaceId = gSurfaceId, BucketMonth = FebMonth, SourceKind = VolatilityInput.CurveTermStructureSource };

            var janBucket = HeatRateCallSchedule.MonthBucket(JanMonth);
            var febBucket = HeatRateCallSchedule.MonthBucket(FebMonth);
            var janEx = new HeatRateCallExercise(new(2041, 1, 2), Fixture.Utc("2041-01-01T15:00:00Z"), Fixture.Utc("2041-02-20T00:00:00Z"),
                D("16"), new(powerCurve.Key, kJanP), new(fuelCurve.Key, kJanG), janBucket);
            var febEx = new HeatRateCallExercise(new(2041, 2, 2), Fixture.Utc("2041-02-01T15:00:00Z"), Fixture.Utc("2041-03-20T00:00:00Z"),
                D("16"), new(powerCurve.Key, kFebP), new(fuelCurve.Key, kFebG), febBucket);

            var heatRate = new QuantityFactor(D("7"), f.Quotes[0].Quantity, f.Quotes[2].Quantity, QuantityFactor.Implementation);
            var strike = new UnitPrice(D("25"), PriceUnit.FromQuote(f.Quotes[2]));
            var twoMonthTerms = new HeatRateCallTerms(f.R("power_capacity"), f.Quotes[2], f.Quotes[0], heatRate, strike,
                HeatRateCallTerms.DailyAutomaticCash, KirkSpreadCall.Implementation, HeatRateCallTerms.ActualOver365, [janEx, febEx]);
            var oneMonthTerms = twoMonthTerms with { Exercises = [janEx] };

            var twoMonthMarks = new HeatRateCallMarks(
                [new(janBucket, pJanVol, gJanVol, "0.8"), new(febBucket, pFebVol, gFebVol, "0.75")],
                HeatRateCallMarks.CurveMarksLogReturn);
            var oneMonthMarks = new HeatRateCallMarks([new(janBucket, pJanVol, gJanVol, "0.8")], HeatRateCallMarks.CurveMarksLogReturn);

            var twoMonthStrip = new HeatRateCallInstrument(Guid.NewGuid(), twoMonthTerms, twoMonthMarks);
            var oneMonthStrip = new HeatRateCallInstrument(Guid.NewGuid(), oneMonthTerms, oneMonthMarks);

            var book = Guid.NewGuid();
            var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted));
            var portfolio = ValuationPortfolio.FromTrades([
                new(Guid.NewGuid(), book, [new(Guid.NewGuid(), twoMonthStrip, new(D("25"), twoMonthStrip.UnitQuantity.Specification))]),
                new(Guid.NewGuid(), book, [new(Guid.NewGuid(), oneMonthStrip, new(D("10"), oneMonthStrip.UnitQuantity.Specification))]),
            ], setup);

            var deps = portfolio.Declare(snapshot).SelectMany(c => c.Dependencies).Distinct().ToImmutableArray();
            var build = model.Build(snapshot, deps);
            var scenario = ConnectedScenario.Base(build.Connected.Scenario.Plan);
            var prepared = RiskEngine.PrepareConnected(build.Connected.WithScenario(scenario), build.PricingBindings, [portfolio], build);
            return new(powerCurve.Key, fuelCurve.Key, f.C("future"), build.PricingBindings[new(powerCurve.Key, kJanP)].PointId,
                build.PricingBindings[new(fuelCurve.Key, kJanG)].PointId, PriceUnit.FromQuote(f.Quotes[2]), PriceUnit.FromQuote(f.Quotes[0]),
                f.R("currency"), twoMonthStrip, oneMonthStrip, prepared);
        }

        public ExactMoney ExpectedTwoMonthPv(string janPower = "50", string janFuel = "3.1", string janPowerVol = "0.6", string janFuelVol = "0.45",
            string febPower = "52", string febFuel = "3.2", string febPowerVol = "0.55", string febFuelVol = "0.40")
        {
            static ExactDecimal DayValue(string p, string g, string vp, string vg, string rho, string exUtc)
            {
                var seconds = (long)(Fixture.Utc(exUtc) - BaseAt).TotalSeconds;
                var years = L(seconds.ToString()) / L("31536000");
                var unit = KirkSpreadCall.UnitPrice(new(L(p), L(g) * L("7"), L("25"), L(vp), L(vg), L(rho), years, L("1"))).ToExact();
                return unit * D("16");
            }
            var total = DayValue(janPower, janFuel, janPowerVol, janFuelVol, "0.8", "2041-01-01T15:00:00Z")
                      + DayValue(febPower, febFuel, febPowerVol, febFuelVol, "0.75", "2041-02-01T15:00:00Z");
            return ExactMoney.FromMoney(new(total, Currency)).Scale(D("25"));
        }

        public sealed record SurfacePortfolioFixture(
            BoundVolSurface BoundSurface,
            FuturesOptionInstrument OptionInstrument,
            HeatRateCallInstrument AtmHrcoInstrument,
            HeatRateCallInstrument? DirectHrcoInstrument,
            CurveKey FutureCurve,
            Guid FuturePoint,
            PriceUnit FuelUnit,
            ReferenceKey Currency,
            PreparedConnectedPortfolioRisk Prepared);

        public static SurfacePortfolioFixture CreateWithListedOptionSurface(
            string? wingRule,
            string? dynamics = null,
            bool includeDirectHrco = false,
            bool unboundListedOption = false)
        {
            var f = new Fixture();
            var kJanP = f.K(5);
            var kJanFut = f.K(1);
            var kOpt = f.K(8);
            var contracts = f.Contracts.Add(new(kOpt, ContractKind.FutureOption, new(2041, 1, 1), new(2041, 2, 1), JanExpiry, f.R("opt_jan_c350")));
            var powerCurve = new Curve(f.C("power_term"), f.Quotes[2].Key, f.R("location"), f.R("uniform"),
                new(SettlementKind.Index, f.R("power_index"), null), CurveRule.Direct, [kJanP], [],
                ObservationRole.TraderMark, f.R("source"), null);
            var optQuote = new QuoteSpecification(f.R("opt_quote"), QuoteKind.Outright, f.R("currency"), f.R("gas_quantity"), D("1"), D("0.0001"), D("0.0001"), D("0"), D("1000"));
            var optCurve = new Curve(f.C("opt_settle"), optQuote.Key, f.R("location"), f.R("uniform"),
                new(SettlementKind.FutureSeries, null, null), CurveRule.Direct, [kOpt], [],
                ObservationRole.DailySettlement, f.R("source"), null);
            var curves = f.Curves.Add(powerCurve).Add(optCurve);
            var optTerms = new FuturesOptionTerms(OptionRight.Call, D("3.5"), JanExpiry, FuturesOptionTerms.European, "exercise_into_future");
            var optSeries = new FuturesOptionSeriesSpecification(
                f.R("opt_jan_c350"), f.R("ng_opt"), f.R("future_jan"), optTerms, D("10000"), f.R("currency"), f.R("option_lot"),
                D("0.0001"), "synthetic_auto_exercise_v1", false, null, FuturesOptionInstrument.PremiumPaidUpFront);
            var model = new CurveModel(f.Revision, f.Reference,
                f.Quantities.Add(new(f.R("option_lot"), f.R("gas"), f.R("contract_basis"), f.R("contract_unit"), f.R("count"))),
                f.Quotes.Add(optQuote), contracts, curves,
                [new(f.R("future_jan"), f.R("gas_quantity"), f.R("currency"), D("1"), D("0.025"),
                    f.R("location"), f.R("uniform"), new(2041, 1, 1), new(2041, 2, 1), Fixture.Utc("2040-12-28T00:00:00Z"),
                    f.R("gas_quantity"), D("40"), LotBasis.FixedTotal, Fixture.Utc("2040-01-01T00:00:00Z"), "cash")],
                [new(f.R("conversion_ratio"), NumericKind.QuantityRatio, f.R("gas_quantity"), f.R("power_quantity"), D("0"), D("100"))],
                [new(f.S(1), kJanFut, f.R("gas_out"), null), new(f.S(2), f.K(2), f.R("gas_basis"), null),
                 new(f.S(3), f.K(3), f.R("gas_basis"), null), new(f.S(4), f.K(4), f.R("power_basis"), null),
                 new(f.S(5), f.K(5), f.R("power_basis"), null), new(f.S(6), null, null, f.R("conversion_ratio")),
                 new(f.S(7), kJanP, f.R("power_out"), null), new(f.S(8), kOpt, optQuote.Key, null)]);

            // Price OTM call (K=3.5, F=3.0) with smile a=0.45, b=-0.15, c=0.50 to obtain consistent market settlement.
            var smile = new SmileParameters(L("0.45"), L("-0.15"), L("0.50"));
            var futPrice = L("3.0");
            var kStrike = (L("3.5") / futPrice).Ln();
            var sigmaCall = Model.Evaluate(smile, kStrike);
            var rawPremium = FuturesOptionModels.UnitPrice(optTerms, futPrice, sigmaCall, L("1"), BaseAt, Black76, CancellationToken.None).ToExact();
            var premium = ExactDecimal.FromScaled((rawPremium.ScaledValue / 100_000_000_000_000L) * 100_000_000_000_000L);
            if (premium.CompareTo(D("0.0001")) < 0) premium = D("0.0001");

            SelectedObservation Obs(int s, string val, ObservationRole role) => new(new(f.S(s), InputUse.Variable),
                new(new(f.Revision.CatalogId, Guid.NewGuid()), f.S(s), f.R("source"), role, PublicationState.Final, BaseAt, D(val)));
            var snapshot = f.Snapshot() with
            {
                Selections = [.. f.Snapshot().Selections, Obs(7, "50", ObservationRole.TraderMark), Obs(8, premium.ToString(), ObservationRole.DailySettlement)]
            };

            // Build fitted BoundVolSurface with 5 strikes on JanSlice (a=0.45, b=-0.15, c=0.50) and GapSlice unfitted.
            var optInstrument = new FuturesOptionInstrument(optSeries);
            var discounting = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
            var futRequest = new CurveRequest(f.C("future"), kJanFut);
            var optBuild = model.Build(snapshot, [futRequest, new(optCurve.Key, kOpt)]);
            var calibratedOpt = FuturesOptionPricing.Prepare(optInstrument, optBuild, snapshot, discounting, FuturesOptionPricing.DailySettlement, Black76, false, CancellationToken.None);

            var strikes = new[] { D("2.5"), D("2.75"), D("3.0"), D("3.25"), D("3.5") };
            var seriesList = strikes.Select(k =>
            {
                var km = (LatticeDecimal.From(k) / futPrice).Ln();
                var v = Model.Evaluate(smile, km);
                var right = k.CompareTo(D("3.0")) < 0 ? OptionRight.Put : OptionRight.Call;
                var code = k == D("3.5") ? "opt_jan_c350" : $"opt_jan_{k}";
                var settle = k == D("3.5") ? premium : D("0.1");
                return new SurfaceSeries(code, right, k, JanExpiry, "future_jan", settle, FuturesOptionPricing.SolvedMode, v);
            }).Append(new SurfaceSeries("opt_gap_c350", OptionRight.Call, D("3.5"), GapExpiry, "future_mar", D("0.1"), FuturesOptionPricing.SolvedMode, L("0.4"))).ToImmutableArray();
            var surfaceResult = VolSurfaces.Build(Model,
                [
                    new SurfaceExpiryInput(JanExpiry, "future_jan", futPrice) { DiscountToExpiry = L("1") },
                    new SurfaceExpiryInput(GapExpiry, "future_mar", futPrice) { DiscountToExpiry = L("1") }
                ],
                seriesList, D("0.25"));
            var surfaceRevisionId = Guid.NewGuid();
            var anchor = new VolSurfaceAnchorRef(Guid.NewGuid(), Guid.NewGuid(), 1, surfaceRevisionId);
            var obsIds = snapshot.Selections.Select(s => s.Observation.Key.Id).ToImmutableHashSet();
            var boundSurface = new BoundVolSurface(anchor, "ng_opt", Model.Id, Black76.Id, BaseAt, surfaceResult, obsIds, false)
            { TransportWingRule = wingRule };

            var optBinding = unboundListedOption
                ? calibratedOpt
                : FuturesOptionPricing.PrepareFromSurface(optInstrument, optBuild, snapshot, discounting, FuturesOptionPricing.DailySettlement, Black76, false, boundSurface, CancellationToken.None);

            // Build ATM-bound HRCO: power is direct curve vol, fuel is ATM (k = 0) bound to boundSurface JanSlice!
            var pSurfaceId = CurveVolatilityTermStructures.TargetId(powerCurve.Key);
            var pJanVol = new VolatilityInput(Guid.NewGuid(), "0.6", VolatilityInput.Annualized)
            { SurfaceId = pSurfaceId, BucketMonth = JanMonth, SourceKind = VolatilityInput.CurveTermStructureSource };
            var (atmVal, atmTransport) = CurveVolatilityTermStructures.ResolveAtmVolatility(boundSurface, JanSlice);
            var atmFuelVol = new VolatilityInput(
                CurveVolatilityTermStructures.AtmVolatilityInputId(Guid.NewGuid(), surfaceRevisionId, JanSlice, f.C("future"), JanMonth),
                atmVal, VolatilityInput.Annualized)
            {
                SurfaceId = surfaceRevisionId,
                BucketMonth = JanMonth,
                SourceKind = VolatilityInput.SurfaceAtmForwardSource,
                Transport = atmTransport
            };

            var janBucket = HeatRateCallSchedule.MonthBucket(JanMonth);
            var janEx = new HeatRateCallExercise(new(2041, 1, 2), Fixture.Utc("2041-01-01T15:00:00Z"), Fixture.Utc("2041-02-20T00:00:00Z"),
                D("16"), new(powerCurve.Key, kJanP), futRequest, janBucket);
            var heatRate = new QuantityFactor(D("7"), f.Quotes[0].Quantity, f.Quotes[2].Quantity, QuantityFactor.Implementation);
            var strike = new UnitPrice(D("25"), PriceUnit.FromQuote(f.Quotes[2]));
            var terms = new HeatRateCallTerms(f.R("power_capacity"), f.Quotes[2], f.Quotes[0], heatRate, strike,
                HeatRateCallTerms.DailyAutomaticCash, KirkSpreadCall.Implementation, HeatRateCallTerms.ActualOver365, [janEx]);
            var atmHrco = new HeatRateCallInstrument(Guid.NewGuid(), terms,
                new HeatRateCallMarks([new(janBucket, pJanVol, atmFuelVol, "0.8")], HeatRateCallMarks.CurveMarksLogReturn));

            HeatRateCallInstrument? directHrco = null;
            var book = Guid.NewGuid();
            var trades = ImmutableArray.CreateBuilder<Trade>();
            trades.Add(new(Guid.NewGuid(), book, [new(Guid.NewGuid(), optInstrument, new(D("10"), optInstrument.UnitQuantity.Specification))]));
            trades.Add(new(Guid.NewGuid(), book, [new(Guid.NewGuid(), atmHrco, new(D("25"), atmHrco.UnitQuantity.Specification))]));
            if (includeDirectHrco)
            {
                var gDirectSurfaceId = CurveVolatilityTermStructures.TargetId(f.C("future"));
                var directFuelVol = new VolatilityInput(Guid.NewGuid(), "0.45", VolatilityInput.Annualized)
                { SurfaceId = gDirectSurfaceId, BucketMonth = JanMonth, SourceKind = VolatilityInput.CurveTermStructureSource };
                directHrco = new HeatRateCallInstrument(Guid.NewGuid(), terms,
                    new HeatRateCallMarks([new(janBucket, pJanVol, directFuelVol, "0.8")], HeatRateCallMarks.CurveMarksLogReturn));
                trades.Add(new(Guid.NewGuid(), book, [new(Guid.NewGuid(), directHrco, new(D("15"), directHrco.UnitQuantity.Specification))]));
            }

            var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, discounting)
            { OptionBindings = ImmutableDictionary<Guid, FuturesOptionMarketBinding>.Empty.Add(optInstrument.Id, optBinding) };
            var portfolio = ValuationPortfolio.FromTrades(trades.ToImmutable(), setup);
            var deps = portfolio.Declare(snapshot).SelectMany(c => c.Dependencies).Distinct().ToImmutableArray();
            var fullBuild = model.Build(snapshot, deps);
            var scenario = ConnectedScenario.Base(fullBuild.Connected.Scenario.Plan, volatilityDynamics: dynamics);
            var prepared = RiskEngine.PrepareConnected(fullBuild.Connected.WithScenario(scenario), fullBuild.PricingBindings, [portfolio], fullBuild);
            return new(boundSurface, optInstrument, atmHrco, directHrco, f.C("future"), fullBuild.PricingBindings[futRequest].PointId,
                PriceUnit.FromQuote(f.Quotes[0]), f.R("currency"), prepared);
        }
    }

    private static ExactDecimal D(string text) => ExactDecimal.Parse(text);
    private static LatticeDecimal L(string text) => LatticeDecimal.Parse(text);

    private static void Check(string name, Action body)
    {
        body();
        Console.WriteLine("PASS curve vol term structures: " + name);
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{label}: expected {expected}, actual {actual}");
    }

    private static void Refused(string code, Action action)
    {
        try { action(); }
        catch (MarketDataException error) when (error.Code == code) { return; }
        catch (MarketDataException error) { throw new Exception($"Expected refusal '{code}', got '{error.Code}': {error.Message}"); }
        throw new Exception($"Expected refusal '{code}', but operation succeeded.");
    }
}
