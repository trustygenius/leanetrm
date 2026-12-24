using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;
using static StructuredPowerChecks;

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
        DaylightSavingTolls();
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

    private static void DaylightSavingTolls()
    {
        var f = EasternToll();
        var refs = f.Data.References.ToDictionary();
        var definitions = f.Data.Definitions.ToDictionary();
        var curves = new[] { (Code: "power", Quote: "energy_price", Price: "100"), (Code: "gas", Quote: "fuel_price", Price: "10") };
        var contracts = curves.ToDictionary(x => x.Code, _ => Guid.NewGuid());
        var series = curves.ToDictionary(x => x.Code, _ => Guid.NewGuid());
        refs["settlement_targets"] = [.. curves.Select(x => Row(new
        {
            code = x.Code, kind = "index", index_a_code = x.Code, index_b_code = (string?)null
        }))];
        definitions["contracts"] = [.. contracts.Values.Select(id => Row(new
        {
            id, kind = "forward", delivery_from = "2040-03-01", delivery_to = "2040-12-01",
            expiry_at = "2040-02-28T00:00:00Z", futures_series_code = (string?)null, futures_option_series_code = (string?)null
        }))];
        definitions["curves"] = [.. curves.Select(x => Row(new
        {
            code = x.Code, quote_code = x.Quote, location_code = "hub", profile_code = "uniform",
            settlement_target_code = x.Code, rule = "direct", direct_role = "trader_mark", direct_source_code = "marks"
        }))];
        definitions["curve_members"] = [.. curves.Select(x => Row(new { curve_code = x.Code, contract_id = contracts[x.Code], ordinal = 0 }))];
        definitions["series"] = [.. curves.Select(x => Row(new
        {
            id = series[x.Code], contract_id = contracts[x.Code], quote_code = x.Quote, value_specification_code = (string?)null
        }))];
        ImmutableArray<JsonElement> observations = [.. curves.Select(x => Row(new
        {
            id = Guid.NewGuid(), series_id = series[x.Code], source_code = "marks", role = "trader_mark",
            publication_state = "final", observed_at = "2040-02-01T00:00:00Z", value = x.Price, corrects_id = (Guid?)null
        }))];
        var data = new PreviewData(f.Manifest, definitions, refs, observations);
        var frame = new InputFrame(Guid.NewGuid(), "Thermal forwards", DateTimeOffset.Parse("2040-02-02T00:00:00Z"),
            new(2040, 2, 2), [.. observations.Select(x => x.Id("id"))],
            contracts.ToImmutableDictionary(x => x.Key, x => ImmutableArray.Create(x.Value)));
        var saved = new StructuredPowerFacilityVersion(Guid.NewGuid(), 1, "2040-03-01T00:00:00Z", "2040-12-01T05:00:00Z", f.Terms);
        var catalog = StructuredPowerPreview.Catalog(data, true, true);
        if (catalog.Clocks.Single(c => c.Code == "eastern").Label != "America/New_York" ||
            !catalog.OperatingBookingClockCodes.SequenceEqual(["utc"]) ||
            !catalog.ThermalPlanClockCodes.SequenceEqual(["utc", "eastern"]))
            throw new Exception("Only thermal plans may use the published Eastern clock.");

        StructuredPowerPreviewRequest Floating(StructuredPowerPreviewRequest request) => request with
        {
            Valuation = request.Valuation! with
            {
                EnergyPrice = new("selected_contract_flat_v1", "energy_price", null, "power", contracts["power"]),
                FuelPrice = new("selected_contract_flat_v1", "fuel_price", null, "gas", contracts["gas"])
            }
        };
        var across = Floating(ThermalPlan(frame, saved, "2040-03-31", DateTimeOffset.Parse("2040-04-01T03:00:00Z"), 3, 24));
        var monthEnd = ThermalTollExtrinsicStore.ResolveBookedPlan(data, frame, saved, "eastern", across);
        var april = DateTimeOffset.Parse("2040-04-18T00:00:00Z");
        var may = DateTimeOffset.Parse("2040-05-18T00:00:00Z");
        if (!monthEnd.Intervals.Select(x => x.PowerPaymentAt).SequenceEqual([april, may, may]) ||
            !monthEnd.Intervals.Select(x => x.FuelPaymentAt).SequenceEqual([april, may, may]) ||
            monthEnd.FixedFees.Single().PaymentAt != april)
            throw new Exception("Power, fuel and the one-time fee must bill by operating month even across UTC month-end.");
        Reject("structured_power_reference", () => ThermalTollExtrinsicStore.ResolveBookedPlan(data, frame, saved, "utc", across));
        var missing = new PreviewData(f.Manifest, definitions, data.References.Remove("clock_captures"), observations);
        Reject("clock_reference", () => ThermalTollExtrinsicStore.ResolveBookedPlan(missing, frame, saved, "eastern", across));
        var invalidCapture = JsonSerializer.SerializeToNode(refs["clock_captures"].Single())!;
        invalidCapture["tzdb_version"] = "different";
        var invalid = new PreviewData(f.Manifest, definitions, data.References.SetItem("clock_captures",
            [JsonSerializer.SerializeToElement(invalidCapture)]), observations);
        var outside = Floating(ThermalPlan(frame, saved, "2040-12-01", DateTimeOffset.Parse("2040-12-01T05:00:00Z"), 1));
        Reject("clock_rule", () => ThermalTollExtrinsicStore.ResolveBookedPlan(data, frame, saved, "eastern", outside));

        foreach (var (date, hour, hours, payment) in new[] { ("2040-03-11", 5, 23, "2040-04-18"), ("2040-11-04", 4, 25, "2040-12-18") })
        foreach (var minutes in new[] { 60, 15 })
        {
            var day = DateOnly.ParseExact(date, "yyyy-MM-dd");
            var start = DateTimeOffset.Parse($"{date}T0{hour}:00:00Z");
            var payAt = DateTimeOffset.Parse(payment + "T00:00:00Z");
            var facility = saved with { Terms = saved.Terms with { IntervalMinutes = minutes } };
            var count = hours * 60 / minutes;
            var plan = Floating(ThermalPlan(frame, facility, date, start, count));
            var command = new StructuredPowerBookRequest(Guid.NewGuid(), null, 0, Guid.NewGuid(), Guid.NewGuid(), 1,
                Guid.NewGuid(), 1, "Thermal plan", StructuredPowerBookingStore.Convention, plan);
            StructuredPowerBookingPrepared Prepare(StructuredPowerPreviewRequest p, PreviewData market) =>
                StructuredPowerBookingStore.PreparePlan(market, frame, facility, frame.At, command with { Plan = p }, Guid.NewGuid());
            var booking = Prepare(plan, data);
            var retained = booking.Retained;
            if (retained.Instrument != booking.Plan.Instrument || retained.OperatingQuantities != booking.Plan.Quantities ||
                retained.Reference != data.ReferenceRevision)
                throw new Exception("Booking must retain the priced thermal plan and its exact reference revision.");
            var prepared = booking.Plan;
            var grid = prepared.Grid;
            if (grid.Length != count || grid[^1].End != start.AddHours(hours) ||
                grid.Where((x, i) => x.Start != start.AddMinutes(i * minutes) || x.End != x.Start.AddMinutes(minutes) ||
                    x.OperatingDate != day || x.Minute != i * minutes % 60).Any() ||
                grid.Count(x => x.HourBeginning == 2) != (hours == 23 ? 0 : 60 / minutes) ||
                grid.Count(x => x.HourBeginning == 1 && x.Occurrence == 1) != 60 / minutes ||
                grid.Count(x => x.HourBeginning == 1 && x.Occurrence == 2) != (hours == 25 ? 60 / minutes : 0))
                throw new Exception($"Invalid local intervals on {date} at {minutes} minutes.");
            var expected = (780 * hours - 50).ToString();
            if (prepared.Preview.Valuation!.Value.ToExactString() != expected ||
                prepared.Preview.Valuation.Sides.SelectMany(x => x.Rows).Any(x => x.PaymentAt != payAt))
                throw new Exception("The supplied plan must price each elapsed MWh and use the operating month for payment.");
            foreach (var membership in prepared.Instrument!.Sides)
            {
                var program = BookedSideProgram.Compile(ScheduleDefinitionCompiler.Generate(membership.Side, operatingInputs: prepared.Quantities));
                var restored = BookedSideProgram.Read(program.Write(), program.Identity);
                var rows = restored.Document.Instructions.Select(x => x.Output).Where(x => x.Operation == "output_guard").ToArray();
                var once = prepared.SideNames[membership.Side.Id] == "access_fee";
                if (!rows.Select(x => x.Interval).SequenceEqual(grid.Take(once ? 1 : count)) || rows.Any(x => x.ValueAt != payAt))
                    throw new Exception("Reloading the retained program changed local labels or payments.");
            }
            var replay = JsonSerializer.Deserialize<StructuredPowerPreviewRequest>(JsonSerializer.Serialize(plan, Json), Json)!;
            var booked = ThermalTollExtrinsicStore.ResolveBookedPlan(data, frame, facility, "eastern", replay);
            if (!booked.Intervals.Select(x => x.Interval).SequenceEqual(grid) || booked.FixedFees.Single().PaymentAt != payAt ||
                booked.Intervals.Any(x => x.PowerPaymentAt != payAt || x.FuelPaymentAt != payAt))
                throw new Exception("Extrinsic reconstruction changed the native grid or a value date.");
            if (minutes == 60) CheckDispatch(data, frame, booked, hours, expected);

            Reject("structured_power_grid", () => Prepare(plan with { Grid = new(date, count + 1) }, data));
            var last = plan with { Grid = new(date, count), ThermalDispatch = [plan.ThermalDispatch[^1]],
                ThermalState = plan.ThermalState! with { At = grid[^1].Start.ToString("O") } };
            if (Prepare(last, data).Plan.Grid.Single() != grid[^1]) throw new Exception("The last native ordinal was lost.");
            Reject("thermal_grid", () => Prepare(last with { ThermalState = last.ThermalState! with { At = start.ToString("O") } }, data));
            Reject("operating_booking_clock", () => Prepare(plan, missing));
            Reject("clock_reference", () => Prepare(plan, invalid));
        }
        Console.WriteLine("PASS thermal booking preparation, retained programs and extrinsic valuation on 23/25-hour days");
    }

    private static void CheckDispatch(PreviewData data, InputFrame frame, ResolvedThermalTollContract booked, int hours, string expected)
    {
        var first = booked.Intervals[0];
        var month = new DateOnly(2040, first.Interval.OperatingDate.Month, 1);
        var (a, b) = (first.Fuel.Curve, first.Power.Curve);
        VolatilityInput Zero(CurveKey curve) => new(Guid.NewGuid(), "0", VolatilityInput.Annualized)
        {
            SurfaceId = CurveVolatilityTermStructures.TargetId(data.DefinitionRevision.CatalogId, data.DefinitionRevision.RevisionId, curve.Code),
            BucketMonth = month, SourceKind = VolatilityInput.CurveTermStructureSource
        };
        var marks = new ThermalTollExtrinsicMarks([new(a, month, Zero(a)), new(b, month, Zero(b))],
            [new(a, b, month, "0", Guid.NewGuid())], ExerciseMarks.HeldLogReturn);
        var instrument = ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), booked.TollTerms, booked.InitialState,
            booked.SuppliedDispatch, booked.RightQuantity, booked.PowerQuote, booked.FuelQuote, booked.FuelQuantityBasis,
            booked.VariableCostPerMwh, booked.Intervals, booked.FixedFees,
            ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(ExactDecimal.Parse("1"), 2)), marks);
        var result = instrument.EvaluateDetail(data.Model.Build(data.Snapshot(frame), instrument.Dependencies),
            new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted));
        if (result.ExpectedTotalEnergyMwh.ToString() != (10 * hours).ToString() ||
            result.ExpectedTotalFuel.ToString() != (20 * hours).ToString() || result.TotalPresentValue.ToExactString() != expected ||
            result.SuppliedPlanPresentValue.ToExactString() != expected)
            throw new Exception("Zero-volatility dispatch must value exactly the elapsed hours of this profitable toll.");
    }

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
