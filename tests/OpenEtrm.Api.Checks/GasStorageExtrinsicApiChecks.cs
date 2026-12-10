using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;

// Increment 8B (D512 / D576) API-layer contract checks without a database:
// - GasStorageStore.Refusal and GasStoragePortfolio.Unpriced coverage for extrinsic + ATM surface codes,
// - GasStorageExtrinsicStore.ParseExtrinsicPolicy strict closed parsing and refusals across all 3 stochastic models,
// - Distinct extrinsic valuation measure constants and model descriptor metadata,
// - Strict closed JSON deserialization ([JsonUnmappedMemberHandling(Disallow)]) on all extrinsic endpoints.
internal static class GasStorageExtrinsicApiChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static void Run()
    {
        RefusalMappingsAndUnpriced();
        ParseExtrinsicPolicyRoundTripAndRefusals();
        MeasureAndModelDescriptors();
        StrictRequestDeserialization();
        Console.WriteLine("Gas storage extrinsic API checks passed.");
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
            "gas_storage_extrinsic_policy",
            "gas_storage_extrinsic_marks",
            "gas_storage_extrinsic_price",
            "gas_storage_extrinsic_correlation",
            "gas_storage_extrinsic_numeric",
            "gas_storage_policy_stale",
            "gas_storage_policy_time",
            "gas_storage_infeasible",
            "gas_storage_step",
            "gas_storage_work",
            "gas_storage_input",
        };
        var fallback = GasStorageStore.Refusal("unlisted_unknown_code");
        foreach (var code in extrinsicCodes)
        {
            var text = GasStorageStore.Refusal(code);
            if (string.IsNullOrWhiteSpace(text) || text == fallback)
                throw new Exception($"Missing specific GasStorageStore.Refusal message for '{code}'.");
        }

        var unpricedCodes = new[]
        {
            "gas_storage_extrinsic_marks",
            "gas_storage_extrinsic_price",
            "gas_storage_extrinsic_policy",
            "gas_storage_extrinsic_correlation",
            "gas_storage_extrinsic_numeric",
            "gas_storage_infeasible",
            "gas_storage_step",
            "gas_storage_work",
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
            if (!GasStoragePortfolio.Unpriced(new MarketDataException(code, "test")))
                throw new Exception($"GasStoragePortfolio.Unpriced must classify '{code}' as unpriced.");
        }
        Console.WriteLine("PASS gas storage extrinsic API: refusal messages and unpriced classification cover all extrinsic and ATM surface codes");
    }

    private static void ParseExtrinsicPolicyRoundTripAndRefusals()
    {
        // 1. Valid 1F Trinomial DP
        var p1 = GasStorageExtrinsicStore.ParseExtrinsicPolicy(
            GasStorageExtrinsicPolicy.OneFactorTrinomialDp,
            Parse("""{"inventoryStep":"500","meanReversionRate":"2.5"}"""));
        if (p1.Model != GasStorageExtrinsicPolicy.OneFactorTrinomialDp ||
            p1.NumericalPolicy != GasStorageExtrinsicPolicy.OneFactorNumericalPolicy ||
            p1.OneFactorTrinomial!.InventoryStep != ExactDecimal.Parse("500") ||
            p1.OneFactorTrinomial.MeanReversionRate != ExactDecimal.Parse("2.5"))
            throw new Exception($"Unexpected 1F policy parsed: {p1}");

        // 2. Valid 2F LSMC
        var p2 = GasStorageExtrinsicStore.ParseExtrinsicPolicy(
            GasStorageExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"inventoryStep":"495","meanReversionRate":"3.0","shortFactorWeight":"0.7","longFactorWeight":"0.3","shortLongCorrelation":"0.25","pathCount":1024,"seed":42,"basisOrder":2}"""));
        if (p2.Model != GasStorageExtrinsicPolicy.TwoFactorLsmcModel ||
            p2.TwoFactorLsmc!.PathCount != 1024 || p2.TwoFactorLsmc.Seed != 42L || p2.TwoFactorLsmc.BasisOrder != 2)
            throw new Exception($"Unexpected 2F policy parsed: {p2}");

        // 3. Valid CSO (exponential decay + explicit matrix)
        var p3a = GasStorageExtrinsicStore.ParseExtrinsicPolicy(
            GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel,
            Parse("""{"inventoryStep":"500","spreadOptionModel":"kirk_lognormal_v1","correlationPolicy":"exponential_decay_v1","correlationDecayRate":"1.5","pairCorrelations":null,"basketPairingPolicy":"monthly_greedy_capacity_v1"}"""));
        if (p3a.RollingIntrinsicCso!.SpreadOptionModel != GasStorageExtrinsicPolicy.SpreadOptionKirk ||
            p3a.RollingIntrinsicCso.CorrelationDecayRate != ExactDecimal.Parse("1.5"))
            throw new Exception($"Unexpected CSO decay policy parsed: {p3a}");

        var p3b = GasStorageExtrinsicStore.ParseExtrinsicPolicy(
            GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel,
            Parse("""{"inventoryStep":"500","spreadOptionModel":"bachelier_normal_v1","correlationPolicy":"explicit_matrix_v1","correlationDecayRate":null,"pairCorrelations":[{"firstMonth":"2041-01","secondMonth":"2041-02","correlation":"0.65"}],"basketPairingPolicy":"monthly_greedy_capacity_v1"}"""));
        if (p3b.RollingIntrinsicCso!.SpreadOptionModel != GasStorageExtrinsicPolicy.SpreadOptionBachelier ||
            p3b.RollingIntrinsicCso.PairCorrelations!.Value.Length != 1 ||
            p3b.RollingIntrinsicCso.PairCorrelations.Value[0].FirstMonth != new DateOnly(2041, 1, 1))
            throw new Exception($"Unexpected CSO matrix policy parsed: {p3b}");

        // 4. Closed refusals (no silent defaults, no unmapped keys, no type coercion, safe-int seed bounds, non-object parameters)
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy(GasStorageExtrinsicPolicy.PlanValuation, null));
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy("", Parse("{}")));
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy(GasStorageExtrinsicPolicy.OneFactorTrinomialDp, null));
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy(GasStorageExtrinsicPolicy.OneFactorTrinomialDp, Parse("[]")));
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy(GasStorageExtrinsicPolicy.OneFactorTrinomialDp, Parse("123")));
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy(
            GasStorageExtrinsicPolicy.OneFactorTrinomialDp, Parse("""{"inventoryStep":"500","meanReversionRate":"2.5","extra":"1"}""")));
        Reject("gas_storage_step", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy(
            GasStorageExtrinsicPolicy.OneFactorTrinomialDp, Parse("""{"inventoryStep":500,"meanReversionRate":"2.5"}""")));
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy(
            GasStorageExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"inventoryStep":"500","meanReversionRate":"3","shortFactorWeight":"0.7","longFactorWeight":"0.3","shortLongCorrelation":"0.2","pathCount":"1024","seed":42,"basisOrder":2}""")));
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy(
            GasStorageExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"inventoryStep":"500","meanReversionRate":"3","shortFactorWeight":"0.7","longFactorWeight":"0.3","shortLongCorrelation":"0.2","pathCount":1024,"seed":9007199254740992,"basisOrder":2}""")));
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy(
            GasStorageExtrinsicPolicy.TwoFactorLsmcModel,
            Parse("""{"inventoryStep":"500","meanReversionRate":"3","shortFactorWeight":"0.7","longFactorWeight":"0.3","shortLongCorrelation":"0.2","pathCount":1024,"seed":-9007199254740992,"basisOrder":2}""")));
        Reject("gas_storage_extrinsic_correlation", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy(
            GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel,
            Parse("""{"inventoryStep":"500","spreadOptionModel":"kirk_lognormal_v1","correlationPolicy":"explicit_matrix_v1","correlationDecayRate":null,"pairCorrelations":[{"firstMonth":"2041-02","secondMonth":"2041-01","correlation":"0.65"}],"basketPairingPolicy":"monthly_greedy_capacity_v1"}""")));
        Reject("gas_storage_extrinsic_correlation", () => GasStorageExtrinsicStore.ParseExtrinsicPolicy(
            GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel,
            Parse("""{"inventoryStep":"500","spreadOptionModel":"kirk_lognormal_v1","correlationPolicy":"explicit_matrix_v1","correlationDecayRate":null,"pairCorrelations":[{"firstMonth":"2041-01-15","secondMonth":"2041-02","correlation":"0.65"}],"basketPairingPolicy":"monthly_greedy_capacity_v1"}""")));

        Console.WriteLine("PASS gas storage extrinsic API: strict closed policy parser accepts all three models and refuses invalid payloads");
    }

    private static void MeasureAndModelDescriptors()
    {
        if (GasStoragePositions.ExtrinsicMeasure != "gas_storage_extrinsic_present_value" ||
            GasStoragePositions.ExtrinsicMeasure == GasStoragePositions.Measure ||
            GasStoragePositions.ExtrinsicMeasureLabel != "Storage extrinsic PV")
            throw new Exception("Extrinsic storage measure constants must stay distinct from plan measure.");

        var json = JsonSerializer.Serialize(GasStorageExtrinsicStore.ModelDescriptors(), Json);
        var arr = Parse(json);
        if (arr.GetArrayLength() != 4)
            throw new Exception($"Expected 4 model descriptors, got {arr.GetArrayLength()}");
        var models = arr.EnumerateArray().Select(e => e.GetProperty("model").GetString()).ToHashSet(StringComparer.Ordinal);
        foreach (var expected in new[]
        {
            GasStorageExtrinsicPolicy.PlanValuation,
            GasStorageExtrinsicPolicy.OneFactorTrinomialDp,
            GasStorageExtrinsicPolicy.TwoFactorLsmcModel,
            GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel,
        })
        {
            if (!models.Contains(expected))
                throw new Exception($"ModelDescriptors missing '{expected}'.");
        }
        Console.WriteLine("PASS gas storage extrinsic API: distinct measure constants and 4 versioned model descriptors published");
    }

    private static void StrictRequestDeserialization()
    {
        static void RejectUnknown<T>(string json)
        {
            try { JsonSerializer.Deserialize<T>(json, Json); }
            catch (JsonException) { return; }
            throw new Exception($"Expected JsonException for unknown field on {typeof(T).Name}.");
        }

        var ctx = """{"snapshotId":"11111111-1111-1111-1111-111111111111","convention":"gas_storage_trade_v1","knowledgeMode":"current","contextId":null}""";
        var id = "22222222-2222-2222-2222-222222222222";
        RejectUnknown<GasStorageExtrinsicRequest>($$"""{"context":{{ctx}},"tradeId":"{{id}}","model":"gas_storage_1f_trinomial_dp_v1","parameters":{},"extra":true}""");
        RejectUnknown<GasStorageValuationPolicyRecordRequest>($$"""{"context":{{ctx}},"operationId":"{{id}}","tradeId":"{{id}}","expectedRevision":0,"reason":"r","model":"gas_storage_plan_v1","parameters":null,"unknown":1}""");
        RejectUnknown<GasStorageValuationPolicyHistoryRequest>($$"""{"context":{{ctx}},"tradeId":"{{id}}","extra":1}""");
        RejectUnknown<GasStorageValuationPolicyStatusRequest>($$"""{"operationId":"{{id}}","extra":1}""");
        Console.WriteLine("PASS gas storage extrinsic API: request records enforce JsonUnmappedMemberHandling.Disallow");
    }
}
