using System.Text.Json;
using System.Text.Json.Nodes;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Options;

// D512 Increment 7 (D575) API-layer contract checks without a database:
// - VolSurfaceDefinitionStore.NormalizeSave enforces explicit strike extrapolation and arbitrage=refuse guardrails
//   while omitting null OTC coordinate keys on pre-0539 definitions for D238 byte identity,
// - SurfaceDefinitionRef omits absent optional policy keys (matching origin/master canonical stored-surface bytes)
//   while round-tripping explicit OTC policies cleanly,
// - VolSurfaceCoordinateRead.ValidateRequest validates coordinate query and optional OTC option right/dynamics without silent defaults,
// - VolSurfaceDefinitionStore.Refusal maps all Increment 7 refusal codes to plain-language messages.
internal static class VolSurfaceOtcCoordinatesApiChecks
{
    private static readonly Guid RefCatalog = Guid.Parse("00000000-0000-0000-0000-00000000d572");
    private static readonly Guid RefRevision = Guid.Parse("00000000-0000-0000-0000-00000000d573");
    private static readonly Guid SnapshotId = Guid.Parse("00000000-0000-0000-0000-00000000d574");
    private static readonly Guid DefId = Guid.Parse("00000000-0000-0000-0000-00000000d575");
    private static readonly DateTimeOffset Expiry = DateTimeOffset.Parse("2026-11-15T19:30:00Z");

    internal static void Run()
    {
        DefinitionNormalizationAndD238Continuity();
        SurfaceDefinitionRefCanonicalEncoding();
        CoordinateRequestValidationAndRefusals();
        Console.WriteLine("Vol surface OTC coordinates API checks passed.");
    }

    private static void DefinitionNormalizationAndD238Continuity()
    {
        var product = new VolSurfaceProductRef(RefCatalog, RefRevision, "nymex_on");
        var reqId = Guid.NewGuid();

        // Missing strike extrapolation when strike interpolation is active -> vol_strike_extrapolation_required.
        Refused("vol_strike_extrapolation_required", () => VolSurfaceDefinitionStore.NormalizeSave(
            new(reqId, new("otc_lin", "OTC Lin", product, VolModels.SviRaw, OptionNumericalPolicies.CoxRossRubinstein,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Refuse,
                VolStrikeInterpolationPolicies.TotalVarianceLinear, null, VolTimeInterpolationPolicies.None))));

        // Strike extrapolation set when strike interpolation is 'none' -> vol_surface_definition.
        Refused("vol_surface_definition", () => VolSurfaceDefinitionStore.NormalizeSave(
            new(reqId, new("otc_none", "OTC None", product, VolModels.SviRaw, OptionNumericalPolicies.CoxRossRubinstein,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Refuse,
                VolStrikeInterpolationPolicies.None, VolStrikeExtrapolationPolicies.Refuse, VolTimeInterpolationPolicies.None))));

        // Report-only arbitrage with off-anchor strike or time -> vol_surface_definition.
        Refused("vol_surface_definition", () => VolSurfaceDefinitionStore.NormalizeSave(
            new(reqId, new("otc_rep", "OTC Rep", product, VolModels.SviRaw, OptionNumericalPolicies.CoxRossRubinstein,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Report,
                VolStrikeInterpolationPolicies.ResidualCubicSpline, VolStrikeExtrapolationPolicies.FlatVariance, VolTimeInterpolationPolicies.None))));

        // Quadratic without arbitragePolicy + time interpolation (with explicit strike='none') -> vol_arbitrage_policy_required.
        Refused("vol_arbitrage_policy_required", () => VolSurfaceDefinitionStore.NormalizeSave(
            new(reqId, new("otc_q", "OTC Q", product, VolModels.QuadraticLogMoneyness, OptionNumericalPolicies.CoxRossRubinstein,
                null, null, VolStrikeInterpolationPolicies.None, null, VolTimeInterpolationPolicies.TotalVarianceLinear))));

        // Time interpolation without explicit strike interpolation -> vol_surface_definition (A-M4).
        Refused("vol_surface_definition", () => VolSurfaceDefinitionStore.NormalizeSave(
            new(reqId, new("otc_tns", "OTC TNS", product, VolModels.SviRaw, OptionNumericalPolicies.CoxRossRubinstein,
                null, VolArbitragePolicies.Refuse, null, null, VolTimeInterpolationPolicies.TotalVarianceLinear))));

        // Valid full OTC configuration preserves exact policies in JSON.
        var valid = VolSurfaceDefinitionStore.NormalizeSave(
            new(reqId, new("otc_svi", "OTC SVI", product, VolModels.SviRaw, OptionNumericalPolicies.CoxRossRubinstein,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Refuse,
                VolStrikeInterpolationPolicies.ResidualCubicSpline, VolStrikeExtrapolationPolicies.ModelContinuation,
                VolTimeInterpolationPolicies.TotalVarianceLinear)));
        var validJson = JsonSerializer.Serialize(valid, VolSurfaceDefinitionStore.Json);
        Require(valid.Definition.StrikeInterpolationPolicy == VolStrikeInterpolationPolicies.ResidualCubicSpline
            && valid.Definition.StrikeExtrapolationPolicy == VolStrikeExtrapolationPolicies.ModelContinuation
            && valid.Definition.TimeInterpolationPolicy == VolTimeInterpolationPolicies.TotalVarianceLinear
            && validJson.Contains("\"strikeInterpolationPolicy\":\"residual_cubic_spline_v1\"", StringComparison.Ordinal)
            && validJson.Contains("\"strikeExtrapolationPolicy\":\"model_continuation_v1\"", StringComparison.Ordinal)
            && validJson.Contains("\"timeInterpolationPolicy\":\"total_variance_linear_v1\"", StringComparison.Ordinal),
            $"Valid OTC save must serialize all three coordinate policies: {validJson}");

        // Pre-0539 save omitting OTC fields omits all 3 keys so D238 save replay remains byte-identical.
        var pre0536 = VolSurfaceDefinitionStore.NormalizeSave(
            new(reqId, new("pre_quad", "Pre Quad", product, VolModels.QuadraticLogMoneyness, OptionNumericalPolicies.CoxRossRubinstein,
                VolTransportWingRules.ModelContinuation, null)));
        var preJson = JsonSerializer.Serialize(pre0536, VolSurfaceDefinitionStore.Json);
        Require(!preJson.Contains("strikeInterpolationPolicy", StringComparison.Ordinal)
            && !preJson.Contains("strikeExtrapolationPolicy", StringComparison.Ordinal)
            && !preJson.Contains("timeInterpolationPolicy", StringComparison.Ordinal),
            $"Pre-0539 save must omit null OTC keys: {preJson}");

        Console.WriteLine("PASS VolSurfaceDefinitionStore.NormalizeSave enforces OTC coordinate policies and preserves pre-0539 D238 JSON identity");
    }

    private static void SurfaceDefinitionRefCanonicalEncoding()
    {
        // Stored surface canonical bytes omit absent optional policies (preserving pre-0539 surface JSON identity),
        // while present OTC policies serialize and decode cleanly.
        var defRef = new SurfaceDefinitionRef(DefId, 1, "nymex_on_default", "NYMEX Natural Gas Option Surface",
            VolTransportWingRules.ModelContinuation, null, null, null, null);
        var encoded = VolSurfaceStore.Encode(new VolSurfaceResult(VolModels.QuadraticLogMoneyness, [], [], []) { SurfaceDefinition = defRef });
        var json = JsonNode.Parse(encoded)!["surfaceDefinition"]!.AsObject();
        Require(json.ContainsKey("transportWingRule")
            && !json.ContainsKey("arbitragePolicy")
            && !json.ContainsKey("strikeInterpolationPolicy")
            && !json.ContainsKey("strikeExtrapolationPolicy")
            && !json.ContainsKey("timeInterpolationPolicy"),
            $"Pre-0539 SurfaceDefinitionRef must omit absent optional policy keys: {json.ToJsonString()}");

        var otcDef = new SurfaceDefinitionRef(DefId, 1, "nymex_on_otc", "NYMEX ON OTC",
            VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Refuse,
            VolStrikeInterpolationPolicies.ResidualCubicSpline, VolStrikeExtrapolationPolicies.ModelContinuation,
            VolTimeInterpolationPolicies.TotalVarianceLinear);
        var otcEncoded = VolSurfaceStore.Encode(new VolSurfaceResult(VolModels.SviRaw, [], [], []) { SurfaceDefinition = otcDef });
        var otcDecoded = VolSurfaceStore.DecodeContent(JsonNode.Parse(otcEncoded)!);
        Require(otcDecoded.SurfaceDefinition == otcDef, $"OTC SurfaceDefinitionRef must round-trip cleanly: {otcEncoded}");
        Console.WriteLine("PASS SurfaceDefinitionRef preserves pre-0539 canonical null omission and round-trips explicit OTC policies");
    }

    private static void CoordinateRequestValidationAndRefusals()
    {
        var ctx = new FuturesReadRequest(SnapshotId, FuturesOptionStore.Convention, "current");
        var sel = new VolSurfaceDefinitionSelection(DefId, 1);

        // Missing or invalid definition selection -> vol_surface_definition_required.
        Refused("vol_surface_definition_required", () => VolSurfaceCoordinateRead.ValidateRequest(
            new(ctx, "nymex_on", VolModels.SviRaw, new(Guid.Empty, 1), "nymex_ng_20261201", "3.37", Expiry)));
        Refused("vol_surface_definition_required", () => VolSurfaceCoordinateRead.ValidateRequest(
            new(ctx, "nymex_on", VolModels.SviRaw, new(DefId, 0), "nymex_ng_20261201", "3.37", Expiry)));

        // Non-positive or malformed strike -> vol_surface_coord_input.
        Refused("vol_surface_coord_input", () => VolSurfaceCoordinateRead.ValidateRequest(
            new(ctx, "nymex_on", VolModels.SviRaw, sel, "nymex_ng_20261201", "0", Expiry)));
        Refused("vol_surface_coord_input", () => VolSurfaceCoordinateRead.ValidateRequest(
            new(ctx, "nymex_on", VolModels.SviRaw, sel, "nymex_ng_20261201", "-1.25", Expiry)));
        Refused("vol_surface_coord_input", () => VolSurfaceCoordinateRead.ValidateRequest(
            new(ctx, "nymex_on", VolModels.SviRaw, sel, "nymex_ng_20261201", "NaN", Expiry)));
        Refused("vol_surface_coord_input", () => VolSurfaceCoordinateRead.ValidateRequest(
            new(ctx, "nymex_on", VolModels.SviRaw, sel, "   ", "3.37", Expiry)));

        // Optional OTC option validation: right must be call/put, dynamics must be explicitly stated (no silent default!).
        Refused("vol_surface_coord_input", () => VolSurfaceCoordinateRead.ValidateRequest(
            new(ctx, "nymex_on", VolModels.SviRaw, sel, "nymex_ng_20261201", "3.37", Expiry,
                Option: new("straddle", VolSurfaceDynamics.StickyStrike))));
        Refused("vol_dynamics", () => VolSurfaceCoordinateRead.ValidateRequest(
            new(ctx, "nymex_on", VolModels.SviRaw, sel, "nymex_ng_20261201", "3.37", Expiry,
                Option: new("call", "sticky_delta_v1"))));
        Refused("vol_dynamics", () => VolSurfaceCoordinateRead.ValidateRequest(
            new(ctx, "nymex_on", VolModels.SviRaw, sel, "nymex_ng_20261201", "3.37", Expiry,
                Option: new("call", ""))));

        // Valid request parses exact underlying, strike, right, and dynamics.
        var (und, strike, opt) = VolSurfaceCoordinateRead.ValidateRequest(
            new(ctx, "nymex_on", VolModels.SviRaw, sel, " nymex_ng_20261201 ", " 3.375 ", Expiry,
                Option: new("put", VolSurfaceDynamics.StickyMoneynessModel)));
        Require(und == "nymex_ng_20261201" && strike == ExactDecimal.Parse("3.375")
            && opt is { Right: OptionRight.Put, Dynamics: VolSurfaceDynamics.StickyMoneynessModel },
            $"Unexpected validated request: {und}, {strike}, {opt}");

        // Every Increment 7 refusal code has an explicit non-default plain-language message with zero raw wire enums.
        var fallback = VolSurfaceDefinitionStore.Refusal("__unknown__");
        foreach (var code in new[]
        {
            "vol_strike_extrapolation_required",
            "vol_surface_strike_interpolation_unconfigured",
            "vol_surface_strike_interpolation_none",
            "vol_surface_strike_extrapolation_refused",
            "vol_surface_time_interpolation_unconfigured",
            "vol_surface_time_interpolation_none",
            "vol_surface_time_extrapolation_refused",
            "vol_surface_time_bracket_missing",
            "vol_surface_calendar_arbitrage",
            "vol_surface_coord_input",
            "vol_surface_coord_expired",
            "vol_surface_coord_nonpositive",
            "vol_surface_coord_unfitted",
            "vol_surface_slice_missing",
            "vol_surface_slice_ambiguous",
        })
        {
            var msg = VolSurfaceDefinitionStore.Refusal(code);
            Require(!string.IsNullOrWhiteSpace(msg) && msg != fallback,
                $"VolSurfaceDefinitionStore.Refusal missing dedicated message for '{code}'.");
            Require(!msg.Contains("_v1", StringComparison.Ordinal),
                $"VolSurfaceDefinitionStore.Refusal('{code}') leaked a raw wire enum: {msg}");
        }
        Console.WriteLine("PASS VolSurfaceCoordinateRead.ValidateRequest and VolSurfaceDefinitionStore.Refusal enforce strict OTC coordinate contracts");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Refused(string code, Action body)
    {
        try
        {
            body();
        }
        catch (MarketDataException error) when (error.Code == code)
        {
            return;
        }
        catch (MarketDataException error)
        {
            throw new Exception($"Expected MarketDataException('{code}'), got '{error.Code}': {error.Message}");
        }
        throw new Exception($"Expected MarketDataException('{code}'), but succeeded.");
    }
}
