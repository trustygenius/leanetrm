using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenEtrm.Api;
using OpenEtrm.Api.Presentation;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;

internal static class CurvesLoadPerformanceChecks
{
    internal static void Run()
    {
        var count = 0;
        void Check(string name, Action test)
        {
            test();
            count++;
            Console.WriteLine("PASS curves load perf checks: " + name);
        }

        Check("ReferenceJson.PreserveNumericLexemes matches JsonNode oracle across all JSON shapes", CheckPreserveNumericLexemes);
        Check("PowerClock.FromRule caches safely across repeated calls while preserving tzdb checks and lazy metadata", CheckPowerClockFromRule);
        Check("CurveDisplay.ShapeBatch equals per-curve CurveDisplay.Shape across priced, partial, expired and failed curves", CheckShapeBatchParity);
        Check("MarketDates.QualifyCurve with shared MarketSnapshot matches fresh-snapshot behavior", CheckQualifyCurveSnapshotParity);

        Console.WriteLine($"{count} curves load perf checks passed.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject(string expectedCode, Action action)
    {
        try
        {
            action();
        }
        catch (MarketDataException ex) when (ex.Code == expectedCode)
        {
            return;
        }
        throw new Exception($"Expected MarketDataException('{expectedCode}').");
    }

    private static JsonElement OraclePreserveNumericLexemes(string json)
    {
        var row = JsonNode.Parse(json)!.AsObject();
        foreach (var field in row.ToArray())
            if (field.Key != "ordinal" && field.Value is JsonValue value && value.GetValueKind() == JsonValueKind.Number)
                row[field.Key] = value.ToJsonString();
        return JsonSerializer.SerializeToElement(row);
    }

    private static void AssertJsonEqual(JsonElement actual, JsonElement expected, string context)
    {
        Require(actual.ValueKind == expected.ValueKind, $"{context}: kind {actual.ValueKind} != {expected.ValueKind}");
        switch (actual.ValueKind)
        {
            case JsonValueKind.Object:
                var actualProps = actual.EnumerateObject().ToList();
                var expectedProps = expected.EnumerateObject().ToList();
                Require(actualProps.Count == expectedProps.Count, $"{context}: property count {actualProps.Count} != {expectedProps.Count}");
                for (var i = 0; i < actualProps.Count; i++)
                {
                    Require(actualProps[i].Name == expectedProps[i].Name, $"{context}: property {i} name {actualProps[i].Name} != {expectedProps[i].Name}");
                    AssertJsonEqual(actualProps[i].Value, expectedProps[i].Value, $"{context}.{actualProps[i].Name}");
                }
                break;
            case JsonValueKind.Array:
                var actualItems = actual.EnumerateArray().ToList();
                var expectedItems = expected.EnumerateArray().ToList();
                Require(actualItems.Count == expectedItems.Count, $"{context}: array length {actualItems.Count} != {expectedItems.Count}");
                for (var i = 0; i < actualItems.Count; i++)
                    AssertJsonEqual(actualItems[i], expectedItems[i], $"{context}[{i}]");
                break;
            case JsonValueKind.String:
                Require(actual.GetString() == expected.GetString(), $"{context}: string '{actual.GetString()}' != '{expected.GetString()}'");
                break;
            case JsonValueKind.Number:
                Require(actual.GetRawText() == expected.GetRawText(), $"{context}: number {actual.GetRawText()} != {expected.GetRawText()}");
                break;
            default:
                Require(actual.GetRawText() == expected.GetRawText(), $"{context}: raw {actual.GetRawText()} != {expected.GetRawText()}");
                break;
        }
    }

    private static void CheckPreserveNumericLexemes()
    {
        string[] samples =
        [
            "{}",
            """{"id":"00000000-0000-0000-0000-000000000001","code":"ng_monthly","name":"Henry Hub \"Synthetic\" \\ / \n","active":true,"note":null}""",
            """{"curve_code":"ng_monthly","contract_id":"00000000-0000-0000-0000-000000000002","ordinal":12}""",
            """{"ordinal":0,"value":12345678901234567890.0001234500,"tick":0.001,"neg":-0.0000001,"sci":1e-6,"zero":0,"flag":false,"empty":null}""",
            """{"ordinal":3,"nested":{"amount":42.5,"ordinal":7},"items":[1,2.5,{"x":9}],"top":99.9500,"label":"a\u0020b"}""",
            """{"a":"123","b":123,"ordinal":99,"c":-45000000000000000000.125}"""
        ];

        foreach (var sample in samples)
        {
            var actual = ReferenceJson.PreserveNumericLexemes(sample);
            var expected = OraclePreserveNumericLexemes(sample);
            AssertJsonEqual(actual, expected, sample);
        }
    }

    private static void CheckPowerClockFromRule()
    {
        var installed = TimeZoneDatabase.Installed();
        var version = installed.Version();
        var rule = new ClockRule("synthetic_ny", "iana", null, "America/New_York", version);

        var first = PowerClock.FromRule(rule, installed);
        var second = PowerClock.FromRule(rule, installed);
        Require(first.Id == "America/New_York" && second.Id == "America/New_York", "IANA id must be preserved.");
        Require(first.Rules == second.Rules && first.Fingerprint == second.Fingerprint, "Lazy Rules and Fingerprint must match across repeated FromRule calls.");
        Require(first.StartOfDay(new(2026, 11, 2)) == second.StartOfDay(new(2026, 11, 2)), "Operating day start must match across repeated FromRule calls.");

        // DST invalid and ambiguous local times remain refused.
        Reject("clock_rule", () => second.AtLocal(new(2026, 3, 8), new(2, 30)));
        Reject("clock_rule", () => second.AtLocal(new(2026, 11, 1), new(1, 30)));

        // Custom TimeZoneSource checks must never be bypassed by caching.
        static TimeZoneSource Source(params string[] versions)
        {
            var index = 0;
            return new(() => versions[Math.Min(index++, versions.Length - 1)], id => id == "America/New_York");
        }
        var customRule = new ClockRule("synthetic_custom", "iana", null, "America/New_York", "2099z");
        var custom = PowerClock.FromRule(customRule, Source("2099z"));
        Require(custom.Id == "America/New_York" && custom.Rules.Length > 0 && custom.Fingerprint.Length == 64, "Custom matching tzdb source must succeed.");
        Reject("clock_tzdb", () => PowerClock.FromRule(customRule, Source("2026c")));
        Reject("clock_tzdb", () => PowerClock.FromRule(customRule, Source("2099z", "2100a")));
        Reject("clock_rule", () => PowerClock.FromRule(customRule with { IanaZone = "Synthetic/Missing" }, Source("2099z")));

        var fixedRule = new ClockRule("synthetic_fixed", "fixed_offset", -18000, null, null);
        var fixedA = PowerClock.FromRule(fixedRule, installed);
        var fixedB = PowerClock.FromRule(fixedRule, installed);
        Require(fixedA.Rules == fixedB.Rules && fixedA.Fingerprint == fixedB.Fingerprint, "Fixed-offset clock Rules/Fingerprint must match.");
    }

    private static (PreviewData Data, InputFrame Frame) BuildMultiCurveFixture()
    {
        var baseFixture = PreviewDataChecks.Fixture(4);
        var definitions = new Dictionary<string, ImmutableArray<JsonElement>>(baseFixture.Definitions);
        var references = new Dictionary<string, ImmutableArray<JsonElement>>(baseFixture.References);
        var contracts = definitions["contracts"];
        var series = definitions["series"];
        var observations = baseFixture.Observations;

        // Add a 2nd curve ("partial_curve") whose 2nd contract is missing its observation,
        // and a 3rd curve ("expired_curve") whose contracts have all expired before frame.At.
        var expiredContractId = Guid.NewGuid();
        var expiredSeriesId = Guid.NewGuid();
        static JsonElement Row(object value) => ReferenceJson.PreserveNumericLexemes(JsonSerializer.Serialize(value));

        var updatedContracts = contracts.Add(Row(new
        {
            id = expiredContractId,
            kind = "future",
            delivery_from = "2040-01-01",
            delivery_to = "2040-01-05",
            expiry_at = "2040-01-05T00:00:00Z",
            futures_series_code = "synthetic_expired",
            futures_option_series_code = (string?)null
        }));
        definitions["contracts"] = updatedContracts;
        definitions["series"] = series.Add(Row(new
        {
            id = expiredSeriesId,
            contract_id = expiredContractId,
            quote_code = "price",
            value_specification_code = (string?)null
        }));
        references["futures_series"] = references["futures_series"].Add(Row(new
        {
            code = "synthetic_expired",
            product_code = "product",
            delivery_from = "2040-01-01",
            delivery_to = "2040-01-05"
        }));
        references["futures_milestones"] = references["futures_milestones"]
            .Add(Row(new { series_code = "synthetic_expired", milestone = "first_trading", value_state = "known", event_at = "2039-12-01T00:00:00Z" }))
            .Add(Row(new { series_code = "synthetic_expired", milestone = "last_trading", value_state = "known", event_at = "2040-01-05T00:00:00Z" }));
        references["currencies"] = [Row(new { code = "usd", display_code = "USD" })];
        references["units"] = [Row(new { code = "mwh", symbol = "MWh" })];

        // Curves:
        // 1. "future": contracts 0, 1 (all priced)
        // 2. "partial_curve": contracts 2 (priced), 3 (missing observation!)
        // 3. "expired_curve": expiredContractId (0 eligible live contracts)
        // 4. "healthy_second": contracts 0, 2 (all priced)
        var c0 = contracts[0].Id("id");
        var c1 = contracts[1].Id("id");
        var c2 = contracts[2].Id("id");
        var c3 = contracts[3].Id("id");
        var s3 = series[3].Id("id");

        definitions["curves"] =
        [
            Row(new { code = "future", quote_code = "price", location_code = "hub", profile_code = "uniform", settlement_target_code = "target", rule = "direct", direct_role = "daily_settlement", direct_source_code = "synthetic" }),
            Row(new { code = "healthy_second", quote_code = "price", location_code = "hub", profile_code = "uniform", settlement_target_code = "target", rule = "direct", direct_role = "daily_settlement", direct_source_code = "synthetic" }),
            Row(new { code = "partial_curve", quote_code = "price", location_code = "hub", profile_code = "uniform", settlement_target_code = "target", rule = "direct", direct_role = "daily_settlement", direct_source_code = "synthetic" }),
            Row(new { code = "expired_curve", quote_code = "price", location_code = "hub", profile_code = "uniform", settlement_target_code = "target", rule = "direct", direct_role = "daily_settlement", direct_source_code = "synthetic" }),
        ];
        definitions["curve_members"] =
        [
            Row(new { curve_code = "future", contract_id = c0, ordinal = 0 }),
            Row(new { curve_code = "future", contract_id = c1, ordinal = 1 }),
            Row(new { curve_code = "healthy_second", contract_id = c0, ordinal = 0 }),
            Row(new { curve_code = "healthy_second", contract_id = c2, ordinal = 1 }),
            Row(new { curve_code = "partial_curve", contract_id = c2, ordinal = 0 }),
            Row(new { curve_code = "partial_curve", contract_id = c3, ordinal = 1 }),
            Row(new { curve_code = "expired_curve", contract_id = expiredContractId, ordinal = 0 }),
        ];

        // Drop observation for series 3 so partial_curve has 1 priced + 1 unpriced contract.
        var filteredObs = observations.Where(o => o.Id("series_id") != s3).ToImmutableArray();
        var filteredPins = filteredObs.Select(o => o.Id("id")).ToImmutableArray();
        var curveContracts = ImmutableDictionary<string, ImmutableArray<Guid>>.Empty
            .Add("future", [c0, c1])
            .Add("healthy_second", [c0, c2])
            .Add("partial_curve", [c2, c3])
            .Add("expired_curve", [expiredContractId]);

        var frame = baseFixture.Frame with
        {
            ObservationIds = filteredPins,
            CurveContracts = curveContracts
        };
        var data = new PreviewData(baseFixture.Manifest, definitions, references, filteredObs);
        return (data, frame);
    }

    private static void CheckShapeBatchParity()
    {
        var (data, frame) = BuildMultiCurveFixture();
        var snapshot = data.Snapshot(frame);
        string[] allCurves = ["future", "healthy_second", "partial_curve", "expired_curve", "unknown_curve"];
        string[] healthyOnly = ["future", "healthy_second", "expired_curve"];

        foreach (var selection in new[]
        {
            new CurveDisplaySelection(CurveDisplay.Version, CurveDisplay.Live),
            new CurveDisplaySelection(CurveDisplay.Version, CurveDisplay.All),
        })
        {
            foreach (var list in new[] { healthyOnly, allCurves })
            {
                var batched = CurveDisplay.ShapeBatch(data, snapshot, frame, list, selection);
                Require(batched.Length == list.Length, "ShapeBatch must preserve curve count.");
                for (var i = 0; i < list.Length; i++)
                {
                    var expected = CurveDisplay.Shape(data, snapshot, frame, list[i], selection);
                    var actualJson = JsonSerializer.Serialize(batched[i]);
                    var expectedJson = JsonSerializer.Serialize(expected);
                    Require(actualJson == expectedJson, $"ShapeBatch mismatch for {list[i]} ({selection.Contracts}):\nactual={actualJson}\nexpected={expectedJson}");
                }
            }
        }
    }

    private static void CheckQualifyCurveSnapshotParity()
    {
        var (data, frame) = BuildMultiCurveFixture();
        var snapshot = data.Snapshot(frame);
        var emptyRates = new Dictionary<string, RateTenorSource>(StringComparer.Ordinal);

        // Priced curves pass with both fresh and shared snapshot.
        MarketDates.QualifyCurve(data, frame, "future", emptyRates);
        MarketDates.QualifyCurve(data, snapshot, frame, "future", emptyRates);

        // Partial curve still qualifies because 1 of 2 live contracts is priced.
        MarketDates.QualifyCurve(data, frame, "partial_curve", emptyRates);
        MarketDates.QualifyCurve(data, snapshot, frame, "partial_curve", emptyRates);

        // Expired-only curve raises identical market_data_unavailable code.
        Reject("market_data_unavailable", () => MarketDates.QualifyCurve(data, frame, "expired_curve", emptyRates));
        Reject("market_data_unavailable", () => MarketDates.QualifyCurve(data, snapshot, frame, "expired_curve", emptyRates));

        // 4-arg QualifyCurve must still check LiveRequests before Snapshot (expired curve on broken frame stays market_data_unavailable).
        var brokenFrame = frame with { ObservationIds = frame.ObservationIds.Add(Guid.NewGuid()) };
        Reject("market_data_unavailable", () => MarketDates.QualifyCurve(data, brokenFrame, "expired_curve", emptyRates));
    }
}
