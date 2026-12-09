using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power.Structured;

// Increment 8D (D512 / D579) API-layer contract checks without a database:
// - BatteryExtrinsicStore.Refusal and OperatingPortfolio.Unpriced coverage for battery extrinsic + ATM surface codes,
// - BatteryExtrinsicStore.ParseExtrinsicPolicy strict closed parsing and degradation refusals across all 3 stochastic models,
// - Distinct battery extrinsic measure constants (battery_extrinsic_present_value) and 4 model descriptors,
// - Strict closed JSON deserialization ([JsonUnmappedMemberHandling(Disallow)]) on all battery extrinsic endpoints.
internal static class BatteryExtrinsicApiChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static void Run()
    {
        RefusalMappingsAndUnpriced();
        ParseExtrinsicPolicyRoundTripAndRefusals();
        MeasureAndModelDescriptors();
        StrictRequestDeserialization();
        Console.WriteLine("Battery extrinsic API checks passed.");
    }

    private static void Reject(string expectedCode, Action action)
    {
        try { action(); }
        catch (MarketDataException ex) when (ex.Code == expectedCode) { return; }
        catch (MarketDataException ex)
        {
            throw new Exception($"Expected MarketDataException('{expectedCode}'), got '{ex.Code}': {ex.Message}");
        }
        throw new Exception($"Expected MarketDataException('{expectedCode}'), but action succeeded.");
    }

    private static JsonElement Parse(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private static void RefusalMappingsAndUnpriced()
    {
        var codes = new[]
        {
            "battery_extrinsic_policy",
            "battery_extrinsic_correlation",
            "battery_extrinsic_marks",
            "battery_extrinsic_price",
            "battery_extrinsic_numeric",
            "battery_extrinsic_terms",
            "battery_extrinsic_kind",
            "battery_extrinsic_work",
            "battery_extrinsic_infeasible",
            "battery_quantity",
            "battery_policy_stale",
            "battery_policy_time",
            "battery_request_conflict",
            "battery_extrinsic_input",
            "operating_delivery_lifecycle",
            "operating_position_unavailable",
            "operating_booking_denied",
        };
        var fallback = BatteryExtrinsicStore.Refusal("unlisted_unknown_code");
        foreach (var code in codes)
        {
            var text = BatteryExtrinsicStore.Refusal(code);
            if (string.IsNullOrWhiteSpace(text) || text == fallback)
                throw new Exception($"Missing specific BatteryExtrinsicStore.Refusal message for '{code}'.");
        }

        var unpricedCodes = new[]
        {
            "battery_extrinsic_marks",
            "battery_extrinsic_price",
            "battery_extrinsic_policy",
            "battery_extrinsic_correlation",
            "battery_extrinsic_numeric",
            "battery_extrinsic_terms",
            "battery_extrinsic_kind",
            "battery_extrinsic_work",
            "battery_extrinsic_infeasible",
            "operating_delivery_lifecycle",
            "source_expired",
            "missing_observation",
            "vol_surface_binding_missing",
            "vol_surface_missing",
            "vol_surface_slice_missing",
            "vol_surface_slice_ambiguous",
            "vol_surface_atm_unfitted",
            "vol_surface_atm_nonpositive",
            "vol_surface_stale",
            "vol_surface_arbitrage_refused",
        };
        foreach (var code in unpricedCodes)
        {
            if (!OperatingPortfolio.Unpriced(new MarketDataException(code, "test")))
                throw new Exception($"OperatingPortfolio.Unpriced must classify '{code}' as unpriced.");
        }
        Console.WriteLine("PASS battery extrinsic API: refusal messages and unpriced classification cover all battery extrinsic and ATM surface codes");
    }

    private static void ParseExtrinsicPolicyRoundTripAndRefusals()
    {
        // 1. Valid 1F Arithmetic OU Lattice DP with linear wear deduction
        var p1 = BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.OneFactorOuLatticeDp,
            Parse("""{"meanReversionRate":"6.5","socLevels":17,"throughputLevels":1,"degradation":{"mode":"linear_throughput_v1","costPerMwh":"2.5","basis":"grid_charge_plus_discharge","valuationMode":"deduct_from_pv"}}"""));
        if (p1.Model != BatteryExtrinsicPolicy.OneFactorOuLatticeDp ||
            p1.NumericalPolicy != BatteryExtrinsicPolicy.OneFactorOuNumericalPolicy ||
            p1.OneFactorOuLattice!.MeanReversionRate != ExactDecimal.Parse("6.5") ||
            p1.OneFactorOuLattice.SocLevels != 17 ||
            p1.OneFactorOuLattice.Degradation.Mode != BatteryDegradationPolicy.LinearThroughput ||
            p1.OneFactorOuLattice.Degradation.CostPerMwh != ExactDecimal.Parse("2.5"))
            throw new Exception($"Unexpected 1F OU lattice policy parsed: {p1}");

        // 2. Valid 2F Short/Long Antithetic LSMC with none_v1 degradation
        var p2 = BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"shortMeanReversionRate":"12","longMeanReversionRate":"1.5","shortFactorWeight":"0.7","longFactorWeight":"0.3","shortLongCorrelation":"0.25","socLevels":17,"throughputLevels":1,"pathCount":512,"seed":42,"basisOrder":2,"degradation":{"mode":"none_v1"}}"""));
        if (p2.Model != BatteryExtrinsicPolicy.TwoFactorLsmcModel ||
            p2.NumericalPolicy != BatteryExtrinsicPolicy.TwoFactorLsmcNumericalPolicy ||
            p2.TwoFactorLsmc!.PathCount != 512 || p2.TwoFactorLsmc.Seed != 42L || p2.TwoFactorLsmc.BasisOrder != 2)
            throw new Exception($"Unexpected 2F LSMC policy parsed: {p2}");

        // 3. Valid Rolling Intrinsic + Spread Option Basket with dispatch_hurdle_only degradation
        var p3 = BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.RollingIntrinsicSpreadModel,
            Parse("""{"socLevels":17,"throughputLevels":1,"spreadOptionModel":"kirk_lognormal_v1","correlationDecayRatePerHour":"0.15","basketPairingPolicy":"intraday_greedy_envelope_v1","degradation":{"mode":"linear_throughput_v1","costPerMwh":"3","basis":"discharged_energy","valuationMode":"dispatch_hurdle_only"}}"""));
        if (p3.Model != BatteryExtrinsicPolicy.RollingIntrinsicSpreadModel ||
            p3.NumericalPolicy != BatteryExtrinsicPolicy.RollingIntrinsicNumericalPolicy ||
            p3.RollingIntrinsicSpread!.SpreadOptionModel != BatteryRollingIntrinsicSpreadParameters.KirkLognormal ||
            p3.RollingIntrinsicSpread.Degradation.ValuationMode != BatteryDegradationPolicy.ValuationDispatchHurdleOnly)
            throw new Exception($"Unexpected Rolling Intrinsic policy parsed: {p3}");

        // 4. Closed refusals (zero silent defaults, no unmapped keys, no type coercion, strict degradation & safe-int seed bounds)
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(BatteryExtrinsicPolicy.SuppliedPlan, null));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy("", Parse("{}")));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(BatteryExtrinsicPolicy.OneFactorOuLatticeDp, null));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(BatteryExtrinsicPolicy.OneFactorOuLatticeDp, Parse("[]")));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.OneFactorOuLatticeDp,
            Parse("""{"meanReversionRate":"5","socLevels":11,"throughputLevels":1}""")));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.OneFactorOuLatticeDp,
            Parse("""{"meanReversionRate":"5","socLevels":11,"throughputLevels":1,"degradation":{"mode":"none_v1","costPerMwh":"0"}}""")));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.OneFactorOuLatticeDp,
            Parse("""{"meanReversionRate":5,"socLevels":11,"throughputLevels":1,"degradation":{"mode":"none_v1"}}""")));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.OneFactorOuLatticeDp,
            Parse("""{"meanReversionRate":"5","socLevels":4,"throughputLevels":1,"degradation":{"mode":"none_v1"}}""")));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"shortMeanReversionRate":"1","longMeanReversionRate":"5","shortFactorWeight":"0.7","longFactorWeight":"0.3","shortLongCorrelation":"0.2","socLevels":11,"throughputLevels":1,"pathCount":256,"seed":42,"basisOrder":2,"degradation":{"mode":"none_v1"}}""")));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"shortMeanReversionRate":"5","longMeanReversionRate":"5","shortFactorWeight":"1","longFactorWeight":"1","shortLongCorrelation":"-1","socLevels":11,"throughputLevels":1,"pathCount":256,"seed":42,"basisOrder":2,"degradation":{"mode":"none_v1"}}""")));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"shortMeanReversionRate":"8","longMeanReversionRate":"1","shortFactorWeight":"0.7","longFactorWeight":"0.3","shortLongCorrelation":"0.2","socLevels":11,"throughputLevels":1,"pathCount":255,"seed":42,"basisOrder":2,"degradation":{"mode":"none_v1"}}""")));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"shortMeanReversionRate":"8","longMeanReversionRate":"1","shortFactorWeight":"0.7","longFactorWeight":"0.3","shortLongCorrelation":"0.2","socLevels":11,"throughputLevels":1,"pathCount":256,"seed":9007199254740992,"basisOrder":2,"degradation":{"mode":"none_v1"}}""")));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicStore.ParseExtrinsicPolicy(
            BatteryExtrinsicPolicy.RollingIntrinsicSpreadModel,
            Parse("""{"socLevels":11,"throughputLevels":1,"spreadOptionModel":"unknown","correlationDecayRatePerHour":"0.1","basketPairingPolicy":"intraday_greedy_envelope_v1","degradation":{"mode":"none_v1"}}""")));
        Console.WriteLine("PASS battery extrinsic API: strict closed model and degradation parameter parsing verified");
    }

    private static void MeasureAndModelDescriptors()
    {
        if (OperatingPositions.BatteryExtrinsicMeasure != "battery_extrinsic_present_value" ||
            OperatingPositions.BatteryExtrinsicMeasure == OperatingPositions.Measure ||
            OperatingPositions.BatteryExtrinsicMeasure == OperatingPositions.ExtrinsicMeasure ||
            OperatingPositions.BatteryExtrinsicMeasureLabel != "Battery extrinsic PV")
            throw new Exception("Distinct battery extrinsic valuation measure constants are misconfigured.");

        var descriptors = JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(BatteryExtrinsicStore.ModelDescriptors(), Json));
        var models = descriptors.EnumerateArray().Select(d => d.GetProperty("model").GetString()).ToArray();
        string[] expected =
        [
            BatteryExtrinsicPolicy.SuppliedPlan,
            BatteryExtrinsicPolicy.OneFactorOuLatticeDp,
            BatteryExtrinsicPolicy.TwoFactorLsmcModel,
            BatteryExtrinsicPolicy.RollingIntrinsicSpreadModel
        ];
        if (!models.SequenceEqual(expected))
            throw new Exception($"Unexpected battery extrinsic model descriptors: [{string.Join(", ", models)}]");
        Console.WriteLine("PASS battery extrinsic API: distinct battery_extrinsic_present_value measure and 4 model descriptors verified");
    }

    private static void StrictRequestDeserialization()
    {
        void ExpectJsonError(Action action, string label)
        {
            try { action(); }
            catch (JsonException) { return; }
            throw new Exception($"Expected JsonException for {label}, but succeeded.");
        }

        ExpectJsonError(
            () => JsonSerializer.Deserialize<BatteryExtrinsicRequest>(
                """{"context":{"snapshotId":"00000000-0000-0000-0000-000000000001","convention":"x","knowledgeMode":"current"},"tradeId":"00000000-0000-0000-0000-000000000002","model":"battery_1f_ou_lattice_dp_v1","extra":1}""", Json),
            "unmapped field on BatteryExtrinsicRequest");
        ExpectJsonError(
            () => JsonSerializer.Deserialize<BatteryValuationPolicyRecordRequest>(
                """{"context":{"snapshotId":"00000000-0000-0000-0000-000000000001","convention":"x","knowledgeMode":"current"},"operationId":"00000000-0000-0000-0000-000000000002","tradeId":"00000000-0000-0000-0000-000000000003","expectedRevision":0,"reason":"ok","model":"battery_supplied_plan_v1","unknown":true}""", Json),
            "unmapped field on BatteryValuationPolicyRecordRequest");
        ExpectJsonError(
            () => JsonSerializer.Deserialize<BatteryValuationPolicyHistoryRequest>(
                """{"context":{"snapshotId":"00000000-0000-0000-0000-000000000001","convention":"x","knowledgeMode":"current"},"tradeId":"00000000-0000-0000-0000-000000000002","bogus":1}""", Json),
            "unmapped field on BatteryValuationPolicyHistoryRequest");
        ExpectJsonError(
            () => JsonSerializer.Deserialize<BatteryValuationPolicyStatusRequest>(
                """{"operationId":"00000000-0000-0000-0000-000000000002","extra":"x"}""", Json),
            "unmapped field on BatteryValuationPolicyStatusRequest");
        Console.WriteLine("PASS battery extrinsic API: strict closed JSON deserialization enforced across all 4 request records");
    }
}
