using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.MarketData.Power.Structured;
using static StructuredPowerChecks;

internal static class ThermalGasDayApiChecks
{
    private const string Mode = "gas_day_0900_central_v1";

    internal static void Run()
    {
        var fixture = Fixture();
        var references = fixture.Data.References.ToDictionary();
        var definitions = fixture.Data.Definitions.ToDictionary();
        var clock = PowerClock.Capture(TimeZoneInfo.FindSystemTimeZoneById("America/Chicago"))
            .CaptureForDelivery(new(2041, 1, 1), new(2041, 2, 1));
        references["clock_rules"] = references["clock_rules"].Add(Row(new
        {
            code = "central", kind = "iana", iana_zone = clock.Id, tzdb_version = "synthetic", fixed_offset_seconds = (int?)null
        }));
        references["clock_captures"] = [Row(new
        {
            clock_code = "central", coverage_from = "2041-01-01", coverage_to = "2041-02-01",
            tzdb_version = "synthetic", payload = clock.Rules, definition_digest = "\\x" + clock.Fingerprint
        })];
        references["settlement_targets"] = [Row(new { code = "target", kind = "index", index_a_code = "gas", index_b_code = (string?)null })];
        var contracts = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var series = new[] { Guid.NewGuid(), Guid.NewGuid() };
        definitions["contracts"] = [.. contracts.Select((id, i) => Row(new
        {
            id, kind = "forward", delivery_from = $"2041-01-0{4+i}", delivery_to = $"2041-01-0{5+i}",
            expiry_at = "2041-01-03T00:00:00Z", futures_series_code = (string?)null, futures_option_series_code = (string?)null
        }))];
        definitions["curves"] = [Row(new { code = "gas", quote_code = "fuel_price", location_code = "hub",
            profile_code = "uniform", settlement_target_code = "target", rule = "direct", direct_role = "trader_mark", direct_source_code = "marks" })];
        definitions["curve_members"] = [.. contracts.Select((id, ordinal) => Row(new { curve_code = "gas", contract_id = id, ordinal }))];
        definitions["series"] = [.. series.Select((id, i) => Row(new { id, contract_id = contracts[i], quote_code = "fuel_price", value_specification_code = (string?)null }))];
        ImmutableArray<JsonElement> marks = [.. series.Select((id, i) => Row(new
        {
            id = Guid.NewGuid(), series_id = id, source_code = "marks", role = "trader_mark", publication_state = "final",
            observed_at = "2041-01-01T00:00:00Z", value = i == 0 ? "3" : "5", corrects_id = (Guid?)null
        }))];
        var power = Guid.NewGuid();
        definitions["contracts"] = definitions["contracts"].Add(Row(new { id = power, kind = "forward",
            delivery_from = "2041-01-05", delivery_to = "2041-01-07", expiry_at = "2041-01-03T00:00:00Z",
            futures_series_code = (string?)null, futures_option_series_code = (string?)null }));
        definitions["curves"] = definitions["curves"].Add(Row(new { code = "power", quote_code = "energy_price", location_code = "hub",
            profile_code = "uniform", settlement_target_code = "power_target", rule = "direct", direct_role = "trader_mark", direct_source_code = "marks" }));
        definitions["series"] = definitions["series"].Add(Row(new { id = Guid.NewGuid(), contract_id = power, quote_code = "energy_price", value_specification_code = (string?)null }));
        definitions["curve_members"] = definitions["curve_members"].Add(Row(new { curve_code = "power", contract_id = power, ordinal = 0 }));
        references["settlement_targets"] = references["settlement_targets"].Add(Row(new { code = "power_target", kind = "index", index_a_code = "power", index_b_code = (string?)null }));
        references["calendars"] = [Row(new { code = "business", coverage_from = "2040-12-01", coverage_to = "2041-03-01", weekend_mask = "96" })];
        references["calendar_days"] = [];
        var data = new PreviewData(fixture.Manifest, definitions, references, marks) { CalendarDaysRead = true };
        var frame = new InputFrame(Guid.NewGuid(), "January fuel", DateTimeOffset.Parse("2041-01-02T00:00:00Z"),
            new(2041, 1, 2), [.. marks.Select(x => x.Id("id"))], ImmutableDictionary<string, ImmutableArray<Guid>>.Empty.Add("gas", [.. contracts]).Add("power", [power]));
        var facility = new StructuredPowerFacilityVersion(Guid.NewGuid(), 1, "2041-01-01T00:00:00Z", "2041-02-01T00:00:00Z",
            fixture.Terms with { Kind = "thermal", Battery = null, FuelQuantityCode = "fuel",
                Thermal = new("0","500","500","500","500","500",0,0,0,3,"7","0","0") });
        // Midnight Eastern is 05:00 UTC. Saved plans use a UTC facility grid.
        var side = new StructuredPowerOperatingSideInput("fuel", "Gas input", "consumption_fuel", "-1", "delivery",
            new(Mode, "fuel_price", null, "gas", null), null);
        var plan = new StructuredPowerPreviewRequest(frame.Id, facility.Id, 1, new("2041-01-05", 6), null, [],
            new("2041-01-05T05:00:00Z", "online", 60, "500", 0, "8", "0", "0", "require_minimum_times_satisfied", "thermal_exact_elapsed_quantity_v1"),
            [.. Enumerable.Repeat(new StructuredThermalDispatchInput("online", "500", "500", null), 24)], null, [], null)
        {
            Composition = new("operating_side_composition_v2", "resource_right_holder_v1", "remaining_operating_value_v1", "usd", "right", false, [side])
        };
        var prepared = StructuredPowerPreview.Prepare(data, frame, facility, frame.At, plan);
        var value = prepared.Preview.Valuation!.Sides.Single();
        if (value.Contribution.ToExactString() != "-350000" || value.Rows.Length != 24 ||
            value.Rows.Take(10).Select(x => x.Quantity).Aggregate((a, b) => a.Add(b)).ToExactString() != "35000" ||
            value.Rows.Skip(10).Select(x => x.Quantity).Aggregate((a, b) => a.Add(b)).ToExactString() != "49000" ||
            value.Rows.Take(10).Any(x => x.Amount.ToExactString() != "10500") || value.Rows.Skip(10).Any(x => x.Amount.ToExactString() != "17500"))
            throw new Exception("TM-02 requires 35,000 MMBtu at 3 and 49,000 at 5.");
        var instrument = prepared.Instrument!;
        var member = instrument.Sides.Single();
        var compiled = BookedSideProgram.Compile(ScheduleDefinitionCompiler.Generate(member.Side, operatingInputs: prepared.Quantities));
        var program = BookedSideProgram.Read(compiled.Write(), compiled.Identity);
        var prices = program.Document.Instructions.Where(x => x.Output.Operation == "operating_contract_price").ToArray();
        var expected = Enumerable.Repeat(contracts[0], 10).Concat(Enumerable.Repeat(contracts[1], 14));
        if (prices.Any(x => x.Output.Parameters["selection"] != Mode) ||
            !prices.Select(x => x.Bindings.Single(b => b.Kind == "contract_price").Market!.Value.Contract.Id).SequenceEqual(expected))
            throw new Exception("TM-02 must retain the policy and exact dated bindings.");
        var retained = new RetainedSideProgram(0, member.Side.Id, Guid.NewGuid(), program.Identity, program);
        var market = data.Model.Build(data.Snapshot(frame).WithKnowledge(Guid.NewGuid(), frame.At),
            [.. prices.SelectMany(x => x.Bindings).Where(x => x.Kind == "contract_price").Select(x => x.Market!.Value).Distinct()]);
        var savedSide = RetainedProgramSide.ForOperating(member.Side.Id, program, prepared.Preview.Valuation.RightQuantity,
            prepared.Preview.Valuation.Currency);
        var discount = new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted);
        if (savedSide.PV(SideValuationContext.ForRetainedPrograms(market, market, discount)).Execution.PresentValue.ToExactString() != "350000")
            throw new Exception("Repricing the reloaded fuel program changed its gross expense.");
        var physical = Row(new { kind = "thermal", facility_code = fixture.Terms.FacilityCode, reference_catalog_id = data.ReferenceRevision.CatalogId,
            reference_revision_id = data.ReferenceRevision.RevisionId, quantity_code = "right", currency_code = "usd" });
        OperatingPosition Position(StructuredPowerPreviewRequest request) => new(JsonSerializer.SerializeToElement(new
        {
            instrument_id = instrument.Id, catalog_id = data.DefinitionRevision.CatalogId, definition_revision_id = data.DefinitionRevision.RevisionId,
            request = new { plan = request }, members = new[] { new { slot = 0, sideId = member.Side.Id, name = side.Name, coefficient = "-1" } }
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Row(new { }), physical);
        var shown = PowerSidePresentation.Operating(Position(plan), [retained]).Sides.Single().OverviewSections.SelectMany(s => s.Values).ToArray();
        if (!shown.Any(x => x.Label == "Market curve" && x.Value == "gas") || !shown.Any(x => x.Label == "Price policy" && x.Value == Mode)
            || shown.Any(x => x.Label == "Market contract")) throw new Exception("The saved gas-day strip must not be described as one flat contract.");
        foreach (var price in new[] { side.Price with { ContractId = contracts[1] }, side.Price with { CurveCode = "other" },
            side.Price with { Mode = "selected_contract_flat_v1", ContractId = contracts[0] } })
        {
            var changed = plan with { Composition = plan.Composition with { Sides = [side with { Price = price }] } };
            try { PowerSidePresentation.Operating(Position(changed), [retained]); throw new Exception("A different retained fuel declaration was accepted."); }
            catch (MarketDataException ex) when (ex.Code == "instrument_side_presentation") { }
        }
        var output = new StructuredPowerOperatingSideInput("output", "Energy", "energy_output", "1", "delivery",
            new("selected_contract_flat_v1", "energy_price", null, "power", power), null);
        var booked = plan with { Composition = plan.Composition with { Sides = [output, side] } };
        var resolved = ThermalTollExtrinsicStore.ResolveBookedPlan(data, frame, facility, "utc", booked);
        if (!resolved.Intervals.Select(row => row.Fuel.Contract.Id).SequenceEqual(expected) ||
            resolved.Intervals.Any(row => row.Power.Contract.Id != power)) throw new Exception("The booked toll changed its strip.");
        Console.WriteLine("PASS TM-02 API preview, retained program replay and booked composition: 35000/49000 MMBtu, 350000 fuel expense");
        CheckHeatRateBooking(data, frame, power, contracts);
    }

    private static void CheckHeatRateBooking(PreviewData data, InputFrame frame, Guid power, Guid[] gas)
    {
        var day = new DateOnly(2041, 1, 5);
        var exercise = new HeatRateCallExerciseRuleInput(HeatRateCallExerciseRule.BusinessDayLead, 1, "11:00", "business", Mode);
        var terms = new HeatRateCallTermsInput(data.DefinitionRevision.RevisionId, data.ReferenceRevision.CatalogId,
            data.ReferenceRevision.RevisionId, "500", "power", "power", "gas", "7", "3", HeatRateCallTerms.DailyAutomaticCash,
            OpenEtrm.MarketData.Options.KirkSpreadCall.Implementation, HeatRateCallTerms.ActualOver365, "2041-01-05", "2041-01-06",
            "central", 60, new("all", null, null, "business"), exercise,
            new("monthly", "days_after_period_end", 1, null, "calendar_days", null, "unadjusted", null, PaymentRule.Implementation));
        var request = new HeatRateCallBookRequest(new(frame.Id, HeatRateCallStore.Convention, "current"), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), 1, "Synthetic exercise schedule", terms);
        HeatRateCallPreparedExercise Prepare(HeatRateCallExerciseRuleInput rule)
        {
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var input = JsonSerializer.Serialize(request with { Terms = terms with { ExerciseRule = rule } }, json);
            return HeatRateCallStore.PrepareSchedule(data, frame, JsonSerializer.Deserialize<HeatRateCallBookRequest>(input, json)!,
                day, day.AddDays(1), new(BlockMembership.All, null, [])).Exercises.Single();
        }
        var prior = Prepare(exercise with { GasIndexLagDays = 1 });
        var same = Prepare(exercise with { GasIndexLagDays = 0 });
        if (prior.PowerContractId != power || prior.FuelContractId != gas[0] || prior.EnergyPerUnit != "24" ||
            same != (prior with { FuelContractId = gas[1] }) || same != Prepare(exercise with { FuelDateMode = null }))
            throw new Exception("HR-14 requires an independent gas index with unchanged power, exercise and payment dates.");
        try { Prepare(exercise); throw new Exception("Ambiguous daily gas index accepted."); }
        catch (MarketDataException e) when (e.Code == "heat_rate_call_schedule") { }
        foreach (var invalid in new[] { exercise with { FuelDateMode = null, GasIndexLagDays = 1 },
            exercise with { FuelDateMode = "unknown" }, exercise with { GasIndexLagDays = -1 } })
        {
            try { Prepare(invalid); throw new Exception("Invalid gas indexing terms accepted."); }
            catch (MarketDataException e) when (e.Code is "heat_rate_call_terms" or "heat_rate_call_schedule") { }
        }
        Console.WriteLine("PASS HR-14 API booking preparation: explicit prior and same-day gas, split-contract refusal and delivery-date compatibility");
    }
}
