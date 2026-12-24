using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;

// Increment 8C (D512 / D577) API-layer contract checks without a database:
// - ThermalTollExtrinsicStore.Refusal and OperatingPortfolio.Unpriced coverage for extrinsic + ATM surface codes,
// - ThermalTollExtrinsicStore.ParseExtrinsicPolicy strict closed parsing and refusals across all 3 stochastic models,
// - Distinct extrinsic valuation measure constants (thermal_toll_extrinsic_present_value) and 4 model descriptors,
// - Strict closed JSON deserialization ([JsonUnmappedMemberHandling(Disallow)]) on all extrinsic endpoints.
internal static class ThermalTollExtrinsicApiChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static void Run()
    {
        RefusalMappingsAndUnpriced();
        ParseExtrinsicPolicyRoundTripAndRefusals();
        MeasureAndModelDescriptors();
        StrictRequestDeserialization();
        ThermalGasDayApiChecks.Run();
        Console.WriteLine("Thermal toll extrinsic API checks passed.");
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
        var extrinsicCodes = new[]
        {
            "thermal_toll_extrinsic_policy",
            "thermal_toll_extrinsic_marks",
            "thermal_toll_extrinsic_price",
            "thermal_toll_extrinsic_numeric",
            "thermal_toll_extrinsic_terms",
            "thermal_toll_extrinsic_kind",
            "thermal_toll_extrinsic_work",
            "thermal_toll_extrinsic_infeasible",
            "thermal_toll_quantity",
            "thermal_toll_policy_stale",
            "thermal_toll_policy_time",
            "thermal_toll_request_conflict",
            "thermal_toll_input",
            "operating_delivery_lifecycle",
            "operating_position_unavailable",
            "operating_booking_denied",
        };
        var fallback = ThermalTollExtrinsicStore.Refusal("unlisted_unknown_code");
        foreach (var code in extrinsicCodes)
        {
            var text = ThermalTollExtrinsicStore.Refusal(code);
            if (string.IsNullOrWhiteSpace(text) || text == fallback)
                throw new Exception($"Missing specific ThermalTollExtrinsicStore.Refusal message for '{code}'.");
        }

        var unpricedCodes = new[]
        {
            "thermal_toll_extrinsic_marks",
            "thermal_toll_extrinsic_price",
            "thermal_toll_extrinsic_policy",
            "thermal_toll_extrinsic_numeric",
            "thermal_toll_extrinsic_terms",
            "thermal_toll_extrinsic_kind",
            "thermal_toll_extrinsic_work",
            "thermal_toll_extrinsic_infeasible",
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
        Console.WriteLine("PASS thermal toll extrinsic API: refusal messages and unpriced classification cover all extrinsic and ATM surface codes");
    }

    private static void ParseExtrinsicPolicyRoundTripAndRefusals()
    {
        // 1. Valid 2F Correlated Lattice DP
        var p1 = ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.TwoFactorLatticeDp,
            Parse("""{"powerMeanReversionRate":"2.5","fuelMeanReversionRate":"1.25","dispatchLevels":5}"""));
        if (p1.Model != ThermalTollExtrinsicPolicy.TwoFactorLatticeDp ||
            p1.NumericalPolicy != ThermalTollExtrinsicPolicy.TwoFactorLatticeNumericalPolicy ||
            p1.TwoFactorLattice!.PowerMeanReversionRate != ExactDecimal.Parse("2.5") ||
            p1.TwoFactorLattice.FuelMeanReversionRate != ExactDecimal.Parse("1.25") ||
            p1.TwoFactorLattice.DispatchLevels != 5)
            throw new Exception($"Unexpected 2F lattice policy parsed: {p1}");

        // 2. Valid 2F Correlated LSMC
        var p2 = ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"powerMeanReversionRate":"2.5","fuelMeanReversionRate":"1.25","dispatchLevels":5,"pathCount":512,"seed":42,"basisOrder":2}"""));
        if (p2.Model != ThermalTollExtrinsicPolicy.TwoFactorLsmcModel ||
            p2.NumericalPolicy != ThermalTollExtrinsicPolicy.TwoFactorLsmcNumericalPolicy ||
            p2.TwoFactorLsmc!.PathCount != 512 || p2.TwoFactorLsmc.Seed != 42L || p2.TwoFactorLsmc.BasisOrder != 2)
            throw new Exception($"Unexpected 2F LSMC policy parsed: {p2}");

        // 3. Valid 1F Spark-Spread Lattice DP
        var p3 = ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.OneFactorSparkLatticeDp,
            Parse("""{"meanReversionRate":"2.0","dispatchLevels":5}"""));
        if (p3.Model != ThermalTollExtrinsicPolicy.OneFactorSparkLatticeDp ||
            p3.NumericalPolicy != ThermalTollExtrinsicPolicy.OneFactorSparkNumericalPolicy ||
            p3.OneFactorSparkLattice!.MeanReversionRate != ExactDecimal.Parse("2.0") ||
            p3.OneFactorSparkLattice.DispatchLevels != 5)
            throw new Exception($"Unexpected 1F spark policy parsed: {p3}");

        // 4. Closed refusals (zero silent defaults, no unmapped keys, no type coercion, safe-int seed bounds, non-object parameters)
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(ThermalTollExtrinsicPolicy.SuppliedPlan, null));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy("", Parse("{}")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(ThermalTollExtrinsicPolicy.TwoFactorLatticeDp, null));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(ThermalTollExtrinsicPolicy.TwoFactorLatticeDp, Parse("[]")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(ThermalTollExtrinsicPolicy.TwoFactorLatticeDp, Parse("123")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.TwoFactorLatticeDp,
            Parse("""{"powerMeanReversionRate":"2.5","fuelMeanReversionRate":"1.25","dispatchLevels":5,"extra":"1"}""")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.TwoFactorLatticeDp,
            Parse("""{"powerMeanReversionRate":2.5,"fuelMeanReversionRate":"1.25","dispatchLevels":5}""")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.TwoFactorLatticeDp,
            Parse("""{"powerMeanReversionRate":"2.5","fuelMeanReversionRate":"1.25","dispatchLevels":1}""")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.TwoFactorLatticeDp,
            Parse("""{"powerMeanReversionRate":"2.5","fuelMeanReversionRate":"1.25","dispatchLevels":10}""")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"powerMeanReversionRate":"2.5","fuelMeanReversionRate":"1.25","dispatchLevels":5,"pathCount":"512","seed":42,"basisOrder":2}""")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"powerMeanReversionRate":"2.5","fuelMeanReversionRate":"1.25","dispatchLevels":5,"pathCount":511,"seed":42,"basisOrder":2}""")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"powerMeanReversionRate":"2.5","fuelMeanReversionRate":"1.25","dispatchLevels":5,"pathCount":512,"seed":9007199254740992,"basisOrder":2}""")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"powerMeanReversionRate":"2.5","fuelMeanReversionRate":"1.25","dispatchLevels":5,"pathCount":512,"seed":-9007199254740992,"basisOrder":2}""")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.OneFactorSparkLatticeDp,
            Parse("""{"meanReversionRate":"-0.1","dispatchLevels":5}""")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.OneFactorSparkLatticeDp,
            Parse("""{"meanReversionRate":"50.1","dispatchLevels":5}""")));
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicStore.ParseExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.OneFactorSparkLatticeDp,
            Parse("""{"meanReversionRate":"2.0","dispatchLevels":"5"}""")));

        Console.WriteLine("PASS thermal toll extrinsic API: strict closed policy parser accepts all three stochastic models and refuses invalid payloads");
    }

    private static void MeasureAndModelDescriptors()
    {
        if (OperatingPositions.ExtrinsicMeasure != "thermal_toll_extrinsic_present_value" ||
            OperatingPositions.ExtrinsicMeasure == OperatingPositions.Measure ||
            OperatingPositions.ExtrinsicMeasureLabel != "Thermal toll extrinsic PV")
            throw new Exception("Extrinsic thermal toll measure constants must stay distinct from supplied operating-right measure.");

        var json = JsonSerializer.Serialize(ThermalTollExtrinsicStore.ModelDescriptors(), Json);
        var arr = Parse(json);
        if (arr.GetArrayLength() != 4)
            throw new Exception($"Expected 4 model descriptors, got {arr.GetArrayLength()}");
        var models = arr.EnumerateArray().Select(e => e.GetProperty("model").GetString()).ToHashSet(StringComparer.Ordinal);
        foreach (var expected in new[]
        {
            ThermalTollExtrinsicPolicy.SuppliedPlan,
            ThermalTollExtrinsicPolicy.TwoFactorLatticeDp,
            ThermalTollExtrinsicPolicy.TwoFactorLsmcModel,
            ThermalTollExtrinsicPolicy.OneFactorSparkLatticeDp,
        })
        {
            if (!models.Contains(expected))
                throw new Exception($"ModelDescriptors missing '{expected}'.");
        }
        Console.WriteLine("PASS thermal toll extrinsic API: distinct measure constants and 4 versioned model descriptors published");
    }

    private static void StrictRequestDeserialization()
    {
        static void RejectUnknown<T>(string json)
        {
            try { JsonSerializer.Deserialize<T>(json, Json); }
            catch (JsonException) { return; }
            throw new Exception($"Expected JsonException for unknown field on {typeof(T).Name}.");
        }

        var ctx = """{"snapshotId":"11111111-1111-1111-1111-111111111111","convention":"trading_workspace_v1","knowledgeMode":"current","contextId":null}""";
        var id = "22222222-2222-2222-2222-222222222222";
        var dark = $$$"""{"context":{{{ctx}}},"trade":{"kind":"CleanDark","payoff":"Call","currency":"EUR","signedMwh":2,"strikePerMwh":0,"thermalMwhPerTonne":5,"efficiency":0.4,"tonnesCo2PerMwh":1,"discountFactor":1,"cases":[{"probability":1,"powerPerMwh":100,"coalPerTonne":120,"carbonPerTonneCo2":30}]}}""";
        var example = JsonSerializer.Deserialize<DarkSpreadPreviewRequest>(dark, Json)!;
        if (DarkSpread.Price(example.Trade).PresentValue != 20m) throw new Exception("Incorrect clean dark call.");
        RejectUnknown<DarkSpreadPreviewRequest>(dark.Replace("\"powerPerMwh\"", "\"price\""));
        var scenario = $$$"""{"context":{{{ctx}}},"tradeId":"{{{id}}}","inputs":{"dispatchLevels":3,"startupCost":0,"shutdownCost":0,"steps":[]}}""";
        if (JsonSerializer.Deserialize<ThermalScenarioPreviewRequest>(scenario, Json)!.Inputs.DispatchLevels != 3)
            throw new Exception("Scenario settings missing.");
        RejectUnknown<ThermalScenarioPreviewRequest>(scenario.Replace("\"startupCost\":0,", ""));
        RejectUnknown<ThermalScenarioPreviewRequest>(scenario.Replace("\"steps\"", "\"unexpected\":1,\"steps\""));
        RejectUnknown<ThermalTollExtrinsicRequest>($$"""{"context":{{ctx}},"tradeId":"{{id}}","model":"thermal_toll_2f_lattice_dp_v1","parameters":{},"extra":true}""");
        RejectUnknown<ThermalTollValuationPolicyRecordRequest>($$"""{"context":{{ctx}},"operationId":"{{id}}","tradeId":"{{id}}","expectedRevision":0,"reason":"r","model":"thermal_toll_supplied_plan_v1","parameters":null,"unknown":1}""");
        RejectUnknown<ThermalTollValuationPolicyHistoryRequest>($$"""{"context":{{ctx}},"tradeId":"{{id}}","extra":1}""");
        RejectUnknown<ThermalTollValuationPolicyStatusRequest>($$"""{"operationId":"{{id}}","extra":1}""");
        Console.WriteLine("PASS thermal toll extrinsic API: request records enforce JsonUnmappedMemberHandling.Disallow");
    }
}
