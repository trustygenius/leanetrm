using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;

public static class StructuredPowerChecks
{
    public static int Run()
    {
        var f=Fixture();var data=f.Data;var terms=f.Terms;var from=DateTimeOffset.Parse("2040-02-01T00:00:00Z");var to=from.AddYears(1);
        var resolved=StructuredPowerPreview.ResolveTerms(data,terms,from,to);
        var catalog=StructuredPowerPreview.Catalog(data,true,true);
        Equal(catalog.EnergyQuantities.Single(x=>x.Code=="energy").Label,"energy");
        Equal(resolved.CanonicalTerms,terms);Equal(resolved.Battery!.Limits.MaximumStoredEnergy.Amount.ToString(),"20");
        Reject("structured_power_pin",()=>StructuredPowerPreview.ResolveTerms(data,terms with{ReferenceRevisionId=Guid.NewGuid()},from,to));
        Reject("structured_power_reference",()=>StructuredPowerPreview.ResolveTerms(data,terms with{FacilityCode="absent"},from,to));
        Reject("structured_power_union",()=>StructuredPowerPreview.ResolveTerms(data,terms with{Solar=new("delivered")},from,to));
        Reject("structured_power_policy",()=>StructuredPowerPreview.ResolveTerms(data,terms with{Battery=terms.Battery! with{CapacityPolicy="degrading"}},from,to));
        Reject("structured_power_policy",()=>StructuredPowerPreview.ResolveTerms(data,terms with{Battery=terms.Battery! with{ThroughputPolicy="uncapped",MaximumThroughputMwh="1"}},from,to));
        Reject("battery_efficiency",()=>StructuredPowerPreview.ResolveTerms(data,terms with{Battery=terms.Battery! with{ChargeEfficiency="0"}},from,to));
        Reject("structured_power_time",()=>StructuredPowerPreview.ResolveTerms(data,terms,to,from));
        var duplicate=data.References.ToDictionary(x=>x.Key,x=>x.Value);duplicate["locations"]=duplicate["locations"].Add(duplicate["locations"][0]);
        Reject("structured_power_reference",()=>StructuredPowerPreview.ResolveTerms(NewData(f.Manifest,duplicate),terms,from,to));
        var json=JsonSerializer.Serialize(terms,Options);RejectJson(json.Replace("\"kind\":\"battery\"","\"kind\":\"battery\",\"fallback\":true"));
        RejectJson(json.Replace("\"maximumStoredMwh\":\"20\",", ""));
        Calculations(f,from,to);
        ThermalCapacityAndPerspective();
        OperatingCompositionChecks.Run();
        OperatingSideSelectionChecks.Run();
        Console.WriteLine("PASS strict structured power facility references, variants, policies and required JSON fields");return 27;
    }
    static void RejectJson(string json){try{JsonSerializer.Deserialize<StructuredPowerFacilityTerms>(json,Options);throw new Exception("Expected closed JSON rejection.");}catch(JsonException){}}
    static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web);
    static void Equal<T>(T actual,T expected){if(!Equals(actual,expected))throw new Exception($"Expected {expected}; got {actual}.");}
    static void Reject(string code,Action run){try{run();throw new Exception("Expected "+code);}catch(MarketDataException e)when(e.Code==code){}}
    public sealed record TestFixture(PreviewManifest Manifest,PreviewData Data,StructuredPowerFacilityTerms Terms);
    public static TestFixture Fixture()
    {
        var cat=Guid.Parse("f0df1a57-0cae-4464-8df9-73994e69caca");var rev=Guid.Parse("4cc6c754-9a70-44da-a457-a18ab5dc4521");
        var rcat=Guid.Parse("1d795743-2b7d-4ec1-9e42-9c5f115c8334");var rrev=Guid.Parse("73335e64-3411-4723-bab7-8e28f9b5921c");
        var manifest=new PreviewManifest("local-synthetic-preview",cat,rev,rcat,rrev,Guid.NewGuid(),Guid.NewGuid(),[],null);
        Dictionary<string,ImmutableArray<JsonElement>> refs=new()
        {
            ["quantity_specifications"]=[Q("power","megawatt","power"),Q("energy","megawatt_hour","energy"),Q("right","resource_right","count"),Row(new{code="fuel",commodity_code="gas",basis_code="energy",unit_code="megawatt_hour",dimension_code="energy"})],
            ["quote_specifications"]=[Price("energy_price","energy"),Price("fuel_price","fuel"),Price("right_price","right")],
            ["trading_close_times"]=[],["currencies"]=[Row(new{code="usd",display_code="USD"})],["settlement_targets"]=[],["value_specifications"]=[],["futures_basis_settlements"]=[],
            ["locations"]=[Row(new{code="synthetic_facility",clock_code="utc"})],
            ["clock_rules"]=[Row(new{code="utc",kind="fixed_offset",fixed_offset_seconds=0,iana_zone=(string?)null,tzdb_version=(string?)null})],
            ["commodities"]=[Row(new{code="power"}),Row(new{code="gas"})],
            ["measurement_bases"]=[Row(new{code="power"}),Row(new{code="energy"}),Row(new{code="count",mass_power=0,length_power=0,time_power=0,temperature_power=0,amount_power=0,current_power=0,luminous_power=0})],
            ["dimensions"]=[Row(new{code="power"}),Row(new{code="energy"}),Row(new{code="count",mass_power=0,length_power=0,time_power=0,temperature_power=0,amount_power=0,current_power=0,luminous_power=0})],
            ["units"]=[Row(new{code="megawatt",symbol="MW",dimension_code="power"}),Row(new{code="megawatt_hour",symbol="MWh",dimension_code="energy"}),Row(new{code="resource_right",symbol="right",dimension_code="count"})]
        };
        var terms=new StructuredPowerFacilityTerms("battery",cat,rev,rcat,rrev,"synthetic_facility","utc",60,"power","energy",null,
            new("10","10","0","20","0.9","0.9","grid_side_ac","zero_auxiliary_and_self_discharge","fixed","prohibited","grid","uncapped",null),null,null,"structured_power_facility_v1");
        return new(manifest,NewData(manifest,refs),terms);
    }
    static void Calculations(TestFixture f,DateTimeOffset from,DateTimeOffset to)
    {
        var frame=new InputFrame(Guid.Parse("b0edf4c6-f994-4a0e-8b63-e94d59a4d8d2"),"Synthetic operating preview",from.AddDays(-1),DateOnly.FromDateTime(from.AddDays(-1).UtcDateTime),[],ImmutableDictionary<string,ImmutableArray<Guid>>.Empty);
        var saved=new StructuredPowerFacilityVersion(Guid.Parse("c7f520fb-9ad7-4023-b456-e5d04a740373"),1,"2040-02-01T00:00:00Z","2041-02-01T00:00:00Z",f.Terms);
        var valuation=new StructuredPowerValuationInput("resource_right_holder_v1","remaining_operating_value_v1","usd","right",false,
            new("monthly","days_after_period_end",18,null,"calendar_days",null,"unadjusted",null,OpenEtrm.MarketData.Trading.PaymentRule.Implementation),
            new("fixed","energy_price","100",null,null),new("fixed","energy_price","20",null,null),null,null,"right_price","5","preview_horizon_once_v1","1","grid_charge_plus_discharge",null,null,null);
        var request=new StructuredPowerPreviewRequest(frame.Id,saved.Id,1,new("2040-02-01",1),new("2040-02-01T00:00:00Z","0","0","0","0"),
            [new("10","0","1"),new("0","8.1","1")],null,[],null,[],valuation);
        var result=StructuredPowerPreview.Calculate(f.Data,frame,saved,frame.At,request);
        var command = new StructuredPowerBookRequest(Guid.NewGuid(), null, 0, Guid.NewGuid(), Guid.NewGuid(), 1,
            Guid.NewGuid(), 1, "Battery plan", StructuredPowerBookingStore.Convention, request);
        var utc = StructuredPowerBookingStore.PreparePlan(f.Data, frame, saved, frame.At, command, Guid.NewGuid());
        Equal(utc.Retained.Instrument, utc.Plan.Instrument);
        var eastern = EasternToll();
        Reject("operating_booking_clock", () => StructuredPowerBookingStore.PreparePlan(eastern.Data, frame,
            saved with { Terms = saved.Terms with { ClockCode = "eastern" } }, frame.At, command, Guid.NewGuid()));
        Reject("structured_power_policy",()=>StructuredPowerPreview.Calculate(f.Data,frame,saved,frame.At,
            request with{Valuation=valuation with{AccessFeeBasis="monthly_capacity_v1"}}));
        Reject("structured_power_policy",()=>StructuredPowerPreview.Calculate(f.Data,frame,saved,frame.At,
            request with{Valuation=valuation with{Perspective="resource_right_writer_v1"}}));
        Equal(result.Valuation!.Value.Numerator,"5869");Equal(result.Valuation.Value.Denominator,"10");
        var malformed=f.Data.References.ToDictionary(x=>x.Key,x=>x.Value);
        malformed["dimensions"]=malformed["dimensions"].Where(x=>x.GetProperty("code").GetString()!="count").Append(Row(new{code="count",mass_power=1,length_power=0,time_power=0,temperature_power=0,amount_power=0,current_power=0,luminous_power=0})).ToImmutableArray();
        Reject("structured_power_reference",()=>StructuredPowerPreview.Calculate(NewData(f.Manifest,malformed),frame,saved,frame.At,request));
        malformed["dimensions"]=malformed["dimensions"].Where(x=>x.GetProperty("code").GetString()!="count").Append(Row(new{code="count",mass_power=0})).ToImmutableArray();
        Reject("structured_power_reference",()=>StructuredPowerPreview.Calculate(NewData(f.Manifest,malformed),frame,saved,frame.At,request));
        Equal(result.Valuation.Sides.Length,4);Equal(result.ClosingState!.Quantities[0].Quantity.Numerator,"0");
        Equal(result.Valuation.Sides[0].Rows[0].State,OpenEtrm.MarketData.Power.VolumeState.Forecast);
        Equal(result.Valuation.Sides[0].Rows[0].PriceUnitLabel,"USD/MWh");
        var displayRow=JsonSerializer.SerializeToElement(result.Valuation.Sides[0].Rows[0]);
        Equal(displayRow.TryGetProperty("ValueTiming",out var timing)?timing.GetString():null,"UtcPaymentDay");
        Equal(result.Valuation.Sides[0].Rows[0].EvidenceId,null);
        Equal(JsonSerializer.Serialize(result),JsonSerializer.Serialize(StructuredPowerPreview.Calculate(f.Data,frame,saved,frame.At,request)));
        Reject("battery_simultaneous",()=>StructuredPowerPreview.Calculate(f.Data,frame,saved,frame.At,request with{BatteryDispatch=[new("1","1","1")]}));
        Reject("structured_power_context",()=>StructuredPowerPreview.Calculate(f.Data,frame,saved,frame.At,request with{SnapshotId=Guid.NewGuid()}));
        Reject("structured_power_policy",()=>StructuredPowerPreview.Calculate(f.Data,frame,saved,frame.At,request with{Valuation=valuation with{VariableQuantityBasis=null}}));
        Reject("structured_power_reference",()=>StructuredPowerPreview.Calculate(f.Data,frame,saved,frame.At,request with{Valuation=valuation with{RightQuantityCode="energy"}}));
        Reject("structured_power_unavailable",()=>StructuredPowerPreview.Calculate(f.Data,frame,saved,frame.At,request with{Valuation=valuation with{Discounting=true}}));
        var opening=request with{BatteryState=new("2040-02-01T00:00:00Z","10","0","0","0"),BatteryDispatch=[new("0","9","1")],Valuation=valuation with{AccessPrice=null,AccessQuoteCode=null,AccessFeeBasis=null,VariablePrice=null,VariableQuantityBasis=null}};
        Equal(StructuredPowerPreview.Calculate(f.Data,frame,saved,frame.At,opening).Valuation!.Value.Numerator,"900");
        var solar=saved with{Terms=f.Terms with{Kind="solar",PowerQuantityCode=null,Battery=null,Solar=new("delivered")}};
        var solarPrice=valuation with{ChargingPrice=null,AccessQuoteCode=null,AccessPrice=null,AccessFeeBasis=null,VariablePrice=null,VariableQuantityBasis=null};
        var solarRequest=request with{BatteryState=null,BatteryDispatch=[],SolarRight=new("hypothetical_supplied_forecast_v1","1","2","as_produced","produced_only"),SolarDispatch=[new("10",null)],Valuation=solarPrice};
        var solarResult=StructuredPowerPreview.Calculate(f.Data,frame,solar,frame.At,solarRequest);Equal(solarResult.Valuation!.Value.Numerator,"500");
        Equal(solarResult.Intervals[0].Quantities.Single(x=>x.Name=="eligible_actual_energy").Quantity.Numerator,"0");
        var firm=solarRequest with{SolarRight=solarRequest.SolarRight! with{DeliveryBasis="fixed_profile",PaymentBasis="delivery_obligation"},SolarDispatch=[new("10","12")],Valuation=null};
        Reject("structured_power_unavailable",()=>StructuredPowerPreview.Calculate(f.Data,frame,solar,frame.At,firm with{Valuation=solarPrice}));
        var firmResult=StructuredPowerPreview.Calculate(f.Data,frame,solar,frame.At,firm);Equal(firmResult.Valuation,null);Equal(firmResult.Intervals[0].Quantities.Single(x=>x.Name=="replacement_energy").Quantity.Numerator,"7");
        Equal(StructuredPowerPreview.Calculate(f.Data,frame,solar,frame.At.AddHours(1),solarRequest).Valuation!.Value.Numerator,"500");
        var thermal=saved with{Terms=f.Terms with{Kind="thermal",Battery=null,FuelQuantityCode="fuel",Thermal=new("0","10","100","100","10","10",0,0,0,3,"1.5","0","1")}};
        var thermalPrice=solarPrice with{FuelPrice=new("fixed","fuel_price","10",null,null),FuelQuantityBasis="guaranteed"};
        var thermalRequest=request with{BatteryState=null,BatteryDispatch=[],ThermalState=new("2040-02-01T00:00:00Z","offline",60,"0",0,"2","1","3","require_minimum_times_satisfied","thermal_exact_elapsed_quantity_v1"),ThermalDispatch=[new("online","10","10","2040-02-01T00:00:00Z")],Valuation=thermalPrice};
        var thermalResult=StructuredPowerPreview.Calculate(f.Data,frame,thermal,frame.At,thermalRequest);
        Equal(thermalResult.Valuation!.Value.Numerator,"760");
        Equal(thermalResult.ClosingState!.Quantities.Single(x=>x.Name=="previous_output").Quantity.Numerator,"10");
        Equal(StructuredPowerPreview.Calculate(f.Data,frame,thermal,frame.At,thermalRequest with{Valuation=thermalPrice with{FuelQuantityBasis="consumption"}}).Valuation!.Value.Numerator,"840");
        Console.WriteLine("PASS supplied battery/thermal/solar plans, exact gross side valuation, carried opening state and deterministic context");
    }
    internal static TestFixture EasternToll()
    {
        var fixture = Fixture();
        var refs = fixture.Data.References.ToDictionary();
        var clock = PowerClock.Capture(TimeZoneInfo.FindSystemTimeZoneById("America/New_York"))
            .CaptureForDelivery(new(2040, 3, 1), new(2040, 12, 1));
        refs["locations"] = [Row(new { code = "synthetic_facility", clock_code = "eastern" })];
        refs["clock_rules"] = refs["clock_rules"].Add(Row(new
        {
            code = "eastern", kind = "iana", iana_zone = clock.Id, tzdb_version = "synthetic", fixed_offset_seconds = (int?)null
        }));
        refs["clock_captures"] = [Row(new
        {
            clock_code = "eastern", coverage_from = "2040-03-01", coverage_to = "2040-12-01",
            tzdb_version = "synthetic", payload = clock.Rules, definition_digest = "\\x" + clock.Fingerprint
        })];
        var terms = fixture.Terms with
        {
            Kind = "thermal", ClockCode = "eastern", Battery = null, FuelQuantityCode = "fuel",
            Thermal = new("0", "10", "100", "100", "10", "10", 0, 0, 0, 3, "2", "0", "0")
        };
        return new(fixture.Manifest, NewData(fixture.Manifest, refs), terms);
    }

    internal static StructuredPowerPreviewRequest ThermalPlan(InputFrame frame, StructuredPowerFacilityVersion facility,
        string date, DateTimeOffset start, int count, int first = 1) =>
        new(frame.Id, facility.Id, facility.Version, new(date, first), null, [],
            new(start.ToString("O"), "online", 60, "10", 0, "2", "0", "0", "require_minimum_times_satisfied",
                "thermal_exact_elapsed_quantity_v1"),
            [.. Enumerable.Repeat(new StructuredThermalDispatchInput("online", "10", "10", null), count)], null, [],
            new("resource_right_holder_v1", "remaining_operating_value_v1", "usd", "right", false,
                new("monthly", "days_after_period_end", 18, null, "calendar_days", null, "unadjusted", null,
                    OpenEtrm.MarketData.Trading.PaymentRule.Implementation),
                new("fixed", "energy_price", "100", null, null), null, new("fixed", "fuel_price", "10", null, null),
                "guaranteed", "right_price", "50", "preview_horizon_once_v1", "2", "energy_output", null, null, null));

    static void ThermalCapacityAndPerspective()
    {
        var f = EasternToll();
        var frame = new InputFrame(Guid.NewGuid(), "Thermal right", DateTimeOffset.Parse("2040-03-01T00:00:00Z"),
            new(2040, 3, 1), [], ImmutableDictionary<string, ImmutableArray<Guid>>.Empty);
        var facility = new StructuredPowerFacilityVersion(Guid.NewGuid(), 1, "2040-03-01T00:00:00Z", "2040-12-01T00:00:00Z", f.Terms);
        // All three starts are in April UTC. Only the first belongs to March in New York.
        var start = DateTimeOffset.Parse("2040-04-01T03:00:00Z");
        var plan = ThermalPlan(frame, facility, "2040-03-31", start, 3, 24);
        var monthly = plan.Valuation! with { AccessFeeBasis = "monthly_capacity_v1" };
        var writer = monthly with { Perspective = "resource_right_writer_v1" };
        StructuredPowerPreviewResult Preview(StructuredPowerValuationInput terms, StructuredPowerPreviewRequest? request = null,
            DateTimeOffset? asOf = null)
        {
            var input = JsonSerializer.Deserialize<StructuredPowerPreviewRequest>(
                JsonSerializer.Serialize((request ?? plan) with { Valuation = terms }, Options), Options)!;
            var market = frame with { At = asOf ?? frame.At };
            return StructuredPowerPreview.Calculate(f.Data, market, facility, market.At, input);
        }
        var held = Preview(monthly);
        var written = Preview(writer);
        Equal(held.Valuation!.Perspective, monthly.Perspective);
        Equal(written.Valuation!.Perspective, writer.Perspective);
        Equal(held.Valuation.Value.ToExactString(), "2240");
        Equal(written.Valuation.Value.ToExactString(), "-2240");
        Equal(JsonSerializer.Serialize(held.Intervals), JsonSerializer.Serialize(written.Intervals));
        Equal(JsonSerializer.Serialize(held.ClosingState), JsonSerializer.Serialize(written.ClosingState));
        foreach (var (name, amount, sign) in new[] { ("energy_output", "3000", "1"), ("fuel_input", "600", "-1"),
                     ("variable_fee", "60", "-1"), ("capacity_fee", "100", "-1") })
        {
            var h = held.Valuation.Sides.Single(x => x.Name == name);
            var w = written.Valuation.Sides.Single(x => x.Name == name);
            Equal(h.Coefficient, sign);
            Equal(w.Coefficient, sign == "1" ? "-1" : "1");
            Equal(h.GrossValue.ToExactString(), amount);
            Equal(w.GrossValue, h.GrossValue);
            Equal(h.Contribution.ToExactString(), sign == "1" ? amount : "-" + amount);
            Equal(w.Contribution.ToExactString(), sign == "1" ? "-" + amount : amount);
            Equal(w.Rows.SequenceEqual(h.Rows), true);
        }
        var fees = held.Valuation.Sides.Single(x => x.Name == "capacity_fee").Rows;
        Equal(fees.Length, 2);
        Equal(fees[0].Interval.Start, start);
        Equal(fees[1].Interval.Start, start.AddHours(1));
        Equal(fees[0].PaymentAt, DateTimeOffset.Parse("2040-04-18T00:00:00Z"));
        Equal(fees[1].PaymentAt, DateTimeOffset.Parse("2040-05-18T00:00:00Z"));
        Equal(fees.All(x => x.Quantity.ToExactString() == "1" && x.Amount.ToExactString() == "50"), true);
        var outage = plan with
        {
            ThermalState = plan.ThermalState! with { Commitment = "offline", PreviousOutputMw = "0" },
            ThermalDispatch = [.. Enumerable.Repeat(new StructuredThermalDispatchInput("offline", "0", "0", null), 3)]
        };
        Equal(Preview(monthly, outage).Valuation!.Value.ToExactString(), "-100");
        Equal(Preview(writer, outage).Valuation!.Value.ToExactString(), "100");
        var once = Preview(plan.Valuation!).Valuation!;
        Equal(once.Sides.Single(x => x.Name == "access_fee").Rows.Length, 1);
        Equal(once.Value.ToExactString(), "2290");
        Equal(Preview(monthly with { AccessPrice = "0" }).Valuation!.Value.ToExactString(), "2340");
        foreach (var invalid in new[] { monthly with { AccessPrice = "-1" }, monthly with { AccessQuoteCode = null },
                     monthly with { AccessPrice = null }, monthly with { AccessFeeBasis = "unknown" },
                     monthly with { Perspective = "unknown" } })
            Reject("structured_power_policy", () => Preview(invalid));
        Reject("structured_power_price", () => Preview(monthly with { AccessQuoteCode = "energy_price" }));
        Reject("operating_delivery_lifecycle", () => Preview(monthly, asOf: start));
        Reject("operating_delivery_lifecycle", () => Preview(plan.Valuation! with { Perspective = writer.Perspective }, asOf: start));
        Console.WriteLine("PASS TL-02/TL-03 thermal preview: opposite cash flows, monthly capacity, outage and one-time fees");
    }

    static JsonElement Price(string code,string quantity)=>Row(new{code,kind="outright",currency_code="usd",quantity_code=quantity,multiplier="1",trading_tick="0.001",clearing_increment="0.001",minimum="-1000",maximum="1000"});
    static JsonElement Q(string code,string unit,string dimension)=>Row(new{code,commodity_code="power",basis_code=dimension=="power"?"energy":dimension,unit_code=unit,dimension_code=dimension});
    public static JsonElement Row(object value)=>JsonSerializer.SerializeToElement(value);
    static PreviewData NewData(PreviewManifest manifest,IReadOnlyDictionary<string,ImmutableArray<JsonElement>> refs)
    {
        var definitions=new Dictionary<string,ImmutableArray<JsonElement>>();
        foreach(var table in new[]{"contracts","curves","curve_members","series","curve_inputs","constituent_mappings","rate_curves","rate_curve_points","revision_periods","contract_intervals","curve_expiry_rules"})definitions[table]=[];
        definitions["revisions"]=[Row(new{catalog_id=manifest.CatalogId,id=manifest.RevisionId,reference_catalog_id=manifest.ReferenceCatalogId,reference_revision_id=manifest.ReferenceRevisionId,state="sealed"})];
        return new(manifest,definitions,refs,[]);
    }
}
