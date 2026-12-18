using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;

static class GasStorageDraftChecks
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static JsonElement Row(object value)=>JsonSerializer.SerializeToElement(value,Json);
    private static JsonElement Dates(JsonElement row,int month)
    {
        var result=JsonNode.Parse(row.GetRawText())!;var start=new DateOnly(2040,2,1).AddMonths(month);
        result["delivery_from"]=start.ToString("yyyy-MM-dd");result["delivery_to"]=start.AddMonths(1).ToString("yyyy-MM-dd");
        return JsonSerializer.SerializeToElement(result);
    }
    private static void Require(bool value,string message){if(!value)throw new Exception(message);}
    private static void Reject(string code,Action calculate)
    {try{calculate();throw new Exception("Expected "+code);}catch(MarketDataException error)when(error.Code==code){}}
    private static void CheckStatement(GasStorageContract contract)
    {
        var contractWithFuel=contract with{Entitlement=contract.Entitlement with{InjectionFuel=ExactDecimal.Parse("0.01"),WithdrawalFuel=ExactDecimal.Parse("0.1")}};
        var plan=GasStoragePlans.Evaluate(contractWithFuel.Entitlement,contract.Opening,contract.Terminal,
            GasStoragePortfolio.Plan(contractWithFuel,contract.Days.Select((_,i)=>("0",i==0?"90":"0"))),GasStoragePlans.Implementation);
        var end=contract.Days[1].GasDay.End;
        GasStorageStatementDayInput first=new("2040-02-01","100","0","199","3",null);
        GasStorageStatementDayInput second=new("2040-02-02","0","90","99",null,"4");
        var statement=GasStorageStore.Reconcile(contractWithFuel,plan,end,"100",[first,second]);
        var a=statement.Days[0];var b=statement.Days[1];var february=statement.Payments.Single();
        Require(a.InjectionFuel=="1"&&b.WithdrawalFuel=="10"&&b.CalculatedClosing=="99"&&b.ClosingVariance=="0"&&b.PlanVariance=="99",
            "Gross receipts add 99, 90 delivered draws 100. Measured closing and its two variances must remain distinct.");
        Require(!february.Complete&&february.Capacity=="-50"&&february.InjectionCharge=="-20"&&february.WithdrawalCharge=="-27"&&
            february.Commodity=="60"&&february.Net=="-37","All-in prices must not receive a second locational adjustment. Capacity is charged once.");
        var unpriced=GasStorageStore.Reconcile(contractWithFuel,plan,end,"100",[first with{InjectionPrice=null},second]);
        Require(unpriced.Payments.Single() is {Commodity:null,Net:null,Charges:"-97"},"Missing commodity prices cannot become zero.");
        var variance=GasStorageStore.Reconcile(contractWithFuel,plan,end,"100",[first with{Closing="200"},second]);
        Require(variance.Days[0].ClosingVariance=="1"&&variance.Days[1].CalculatedClosing=="100"&&variance.Days[1].ClosingVariance=="-1",
            "Carry reported inventory, preserving each variance independently.");
        var breach=GasStorageStore.Reconcile(contractWithFuel,plan,end,"100",[first with{Injection="1100",Closing="1189"},second]);
        Require(breach.Days[0].Exceptions.Contains("ratchet")&&breach.Days[0].Exceptions.Contains("inventory")&&
            breach.Days[1].Exceptions.Contains("opening_outside_bands"),"Keep measured breaches and never assume a ratchet outside its range.");
        var term=contract.Days.Take(30).Select((d,i)=>i==0?first:i==1?second:
            new GasStorageStatementDayInput(d.GasDay.OperatingDate.ToString("yyyy-MM-dd"),"0","0","99",null,null)).ToImmutableArray();
        var periods=GasStorageStore.Reconcile(contractWithFuel,plan,contract.Days[29].GasDay.End,"100",term).Payments;
        Require(periods.Length==2&&periods[0].Complete&&!periods[1].Complete&&periods[0].Net=="-37"&&periods[1].Net=="-50","Charge two distinct months across leap day.");
        Reject("gas_storage_statement",()=>GasStorageStore.Reconcile(contractWithFuel,plan,end.AddTicks(-1),"100",[first,second]));
        Reject("gas_storage_statement",()=>GasStorageStore.Reconcile(contractWithFuel,plan,end,"100",[second]));
        Reject("gas_storage_statement",()=>GasStorageStore.Reconcile(contractWithFuel,plan,end,"100",[first,first]));
        Reject("gas_storage_statement",()=>GasStorageStore.Reconcile(contractWithFuel,plan,end,"100",[first with{Injection="-1"}]));
        Reject("gas_storage_settlement_incomplete",()=>GasStorageStore.Settlement(statement,"2040-02-01","-37",contract.Quote.Currency));
        var full=GasStorageStore.Reconcile(contractWithFuel,plan,contract.Days[29].GasDay.End,"100",term);
        Require(GasStorageStore.Settlement(full,"2040-02-01","-37.0",contract.Quote.Currency).Net=="-37",
            "Only a complete month with the reviewed signed amount can be posted.");
        foreach(var invalid in new[]{"37","unknown","1/0",""})
            Reject("gas_storage_settlement_value",()=>GasStorageStore.Settlement(full,"2040-02-01",invalid,contract.Quote.Currency));
        Require(GasStorageStore.Settlement(full,"2040-02-01","-74/2",contract.Quote.Currency).Net=="-37",
            "Exact fractional review amounts must match the signed cash without rounding.");
        Reject("gas_storage_settlement_incomplete",()=>GasStorageStore.Settlement(full,"2040-03-01","-50",contract.Quote.Currency));
        var wrongClose=GasStorageStore.Reconcile(contractWithFuel,plan,contract.Days[29].GasDay.End,"100",term.SetItem(0,first with{Closing="201"}));
        Reject("gas_storage_settlement_balance",()=>GasStorageStore.Settlement(wrongClose,"2040-02-01","-37",contract.Quote.Currency));
        var missing=GasStorageStore.Reconcile(contractWithFuel,plan,contract.Days[29].GasDay.End,"100",term.SetItem(1,second with{WithdrawalPrice=null}));
        Reject("gas_storage_settlement_incomplete",()=>GasStorageStore.Settlement(missing,"2040-02-01","-37",contract.Quote.Currency));
        Require(GasStorageStore.SettlementRefusal(full,full.Payments[0]) is null&&
            GasStorageStore.SettlementRefusal(wrongClose,wrongClose.Payments[0])=="gas_storage_settlement_balance"&&
            GasStorageStore.SettlementRefusal(missing,missing.Payments[0])=="gas_storage_settlement_incomplete"&&
            GasStorageStore.SettlementRefusal(statement,statement.Payments[0])=="gas_storage_settlement_incomplete",
            "A month offered for review must pass the same coverage, price and balance checks as a posting.");

        // D601: Service-fee volumetric lease statements omit commodity prices and settle only capacity + injection + withdrawal charges.
        var volFirst=first with{InjectionPrice=null,WithdrawalPrice=null};
        var volSecond=second with{InjectionPrice=null,WithdrawalPrice=null};
        var volTerm=contract.Days.Take(30).Select((d,i)=>i==0?volFirst:i==1?volSecond:
            new GasStorageStatementDayInput(d.GasDay.OperatingDate.ToString("yyyy-MM-dd"),"0","0","99",null,null)).ToImmutableArray();
        var volFull=GasStorageStore.Reconcile(contractWithFuel,plan,contract.Days[29].GasDay.End,"100",volTerm,GasStorageStore.VolumeStatementConvention);
        Require(volFull.Payments[0] is {Complete:true,Capacity:"-50",InjectionCharge:"-20",WithdrawalCharge:"-27",Charges:"-97",Commodity:"0",Net:"-97"}&&
            volFull.Payments[1] is {Complete:false,Capacity:"-50",Charges:"-50",Commodity:"0",Net:"-50"},
            "Volumetric service lease statement settles only storage fees with zero commodity cash.");
        // Volumetric statements refuse commodity prices rather than silently dropping them.
        Reject("gas_storage_statement",()=>GasStorageStore.Reconcile(contractWithFuel,plan,end,"100",[first,volSecond],GasStorageStore.VolumeStatementConvention));
        Reject("gas_storage_statement",()=>GasStorageStore.Reconcile(contractWithFuel,plan,end,"100",[volFirst,second],GasStorageStore.VolumeStatementConvention));
        // Service-fee settlement requires exact fee net and rejects cross-convention mismatches.
        Require(GasStorageStore.Settlement(volFull,"2040-02-01","-97",contract.Quote.Currency,
            GasStorageStore.ServiceFeeSettlementConvention,GasStorageStore.VolumeStatementConvention).Net=="-97",
            "Complete breach-free service lease month posts exact fee-only net.");
        Reject("gas_storage_settlement_value",()=>GasStorageStore.Settlement(volFull,"2040-02-01","-37",contract.Quote.Currency,
            GasStorageStore.ServiceFeeSettlementConvention,GasStorageStore.VolumeStatementConvention));
        Reject("gas_storage_settlement_convention",()=>GasStorageStore.Settlement(volFull,"2040-02-01","-97",contract.Quote.Currency,
            GasStorageStore.BundledSettlementConvention,GasStorageStore.VolumeStatementConvention));
        Reject("gas_storage_settlement_convention",()=>GasStorageStore.Settlement(full,"2040-02-01","-97",contract.Quote.Currency,
            GasStorageStore.ServiceFeeSettlementConvention,GasStorageStore.AllInStatementConvention));
        var volWrongClose=GasStorageStore.Reconcile(contractWithFuel,plan,contract.Days[29].GasDay.End,"100",
            volTerm.SetItem(0,volFirst with{Closing="201"}),GasStorageStore.VolumeStatementConvention);
        Reject("gas_storage_settlement_balance",()=>GasStorageStore.Settlement(volWrongClose,"2040-02-01","-97",contract.Quote.Currency,
            GasStorageStore.ServiceFeeSettlementConvention,GasStorageStore.VolumeStatementConvention));
        Console.WriteLine("PASS storage settlement admission requires complete, balanced, priced and reviewed monthly cash");
        Console.WriteLine("PASS storage statements, fuel, ratchets, reported variances, monthly charge and price completeness");
        Console.WriteLine("PASS D601 service-fee volumetric storage statements settle fees only and reject price or convention mismatches");
    }
    internal static void Run()
    {
        var f=PreviewDataChecks.Fixture(12);
        f.Definitions["contracts"]=[..f.Definitions["contracts"].Select(Dates)];
        f.References["futures_series"]=[..f.References["futures_series"].Select(Dates)];
        f.References["clock_rules"]=[Row(new{code="storage_test_utc",kind="fixed_offset",fixed_offset_seconds=0,iana_zone=(string?)null,tzdb_version=(string?)null})];
        var observations=f.Observations.Select(row=>{var node=JsonNode.Parse(row.GetRawText())!;node["value"]="100";return JsonSerializer.SerializeToElement(node);}).ToImmutableArray();
        var data=new PreviewData(f.Manifest,f.Definitions,f.References,observations);
        var terms=Row(new{definitionRevisionId=f.Manifest.RevisionId,referenceCatalogId=f.Manifest.ReferenceCatalogId,referenceRevisionId=f.Manifest.ReferenceRevisionId,
            quantity="quantity",injectionCurve="future",withdrawalCurve="future",minimumInventory="0",maximumInventory="1000",
            ratchets=new[]{new{lower="0",upper="1000",maximumDailyInjection="1000",maximumDailyWithdrawal="1000"}},
            injectionFuel="0",withdrawalFuel="0",ratchetBasis=GasStorageEntitlement.OpeningInventoryBand,flowPolicy=GasStorageEntitlement.SingleDirection,fuelBasis=GasStorageEntitlement.InKindAtPoint,
            openingInventory="100",terminalMinimum="0",terminalMaximum="0",injectionCharge="0.2",withdrawalCharge="0.3",monthlyCapacityCharge="0.05",
            termFrom="2040-02-01",termTo="2041-02-01",clock="storage_test_utc",dayStartMinute=0,
            paymentRule=new{frequency="monthly",rule="days_after_period_end",days=20,dayOfMonth=(int?)null,dayBasis="calendar_days",shortMonth=(string?)null,
                adjustment="unadjusted",calendar=(string?)null,implementation="monthly_payment_date_rules_v1"}}).Deserialize<GasStorageTermsInput>(Json)!;
        var id=Guid.NewGuid();
        var compiled=GasStorageStore.Compile(data,f.Frame,terms,id,ExactDecimal.Parse("1.3"),ExactDecimal.Parse("0.7"));
        Require(compiled.Prepared.InstrumentId==id&&compiled.Prepared.Days.Length==366,"an annual leap term retains every gas day");
        Require(compiled.Contract.Days.Select(d=>d.Injection.Contract).Distinct().Count()==12,"daily scheduling maps to exactly twelve explicitly delivering monthly contracts");
        CheckStatement(compiled.Contract);
        var result=GasStorageDraft.Price(data,f.Frame,compiled.Contract,id,new(GasStoragePlanProposals.RangeImplementation,"10"),default);
        Require(result.Objective=="10040"&&result.PresentValue=="9440","draft PV includes physical-price adjustments, flow fees and twelve original monthly capacity charges exactly once");
        Require(result.Plan.Days.Aggregate(default(ExactDecimal),(sum,d)=>sum+d.Day.Withdrawal.Amount).ToString()=="100","the admitted daily plan liquidates exactly the stated opening amount");
        Reject("gas_storage_search",()=>GasStorageDraft.Price(data,f.Frame,compiled.Contract,id,new("missing","10"),default));
        foreach(var step in new string?[]{null,""," "})
            Reject("gas_storage_step",()=>GasStorageDraft.Price(data,f.Frame,compiled.Contract,id,new(GasStoragePlanProposals.RangeImplementation,step!),default));
        Reject("gas_storage_started",()=>GasStorageDraft.Price(data,f.Frame with{At=compiled.Contract.Opening.At},compiled.Contract,id,new(GasStoragePlanProposals.RangeImplementation,"10"),default));
        Reject("gas_storage_contract",()=>GasStorageStore.Compile(data,f.Frame,terms with{TermTo="2041-03-01"},id,default,default));
        // D602 in-term plan validation & structured refusal wording checks.
        foreach(var code in new[]{"gas_storage_actuals_missing","gas_storage_actuals_breach","gas_storage_in_term_plan_breach","gas_storage_matured","gas_storage_settlement_convention"})
        {
            var msg=GasStorageStore.Refusal(code);
            Require(msg!="Supply the complete, exact gas storage command."&&!msg.Contains("Coming soon",StringComparison.OrdinalIgnoreCase),"distinct trader-facing refusal for "+code);
        }
        var unit=compiled.Contract.Entitlement.Quantity;
        var day0=compiled.Contract.Days[0].GasDay;
        var day1=compiled.Contract.Days[1].GasDay;
        var actDay0=new GasStorageActualDay(day0,new(ExactDecimal.Parse("50"),unit),new(ExactDecimal.Parse("0"),unit),ExactQuantity.FromQuantity(new(ExactDecimal.Parse("150"),unit)));
        var actRec=new GasStorageActualsRecord(Guid.NewGuid(),1,compiled.Contract.Opening.Inventory,[actDay0]);
        var validInTerm=compiled.Contract.Days.Select((d,i)=>i switch{
            0=>new GasStorageDay(d.GasDay,new(ExactDecimal.Parse("50"),unit),new(ExactDecimal.Parse("0"),unit)),
            2=>new GasStorageDay(d.GasDay,new(ExactDecimal.Parse("0"),unit),new(ExactDecimal.Parse("150"),unit)),
            _=>new GasStorageDay(d.GasDay,new(ExactDecimal.Parse("0"),unit),new(ExactDecimal.Parse("0"),unit))}).ToImmutableArray();
        var validated=GasStorageInTerm.ValidateInTermPlan(compiled.Contract.Entitlement,compiled.Contract.Opening,compiled.Contract.Terminal,compiled.Contract.Days,day1.Start,actRec,validInTerm);
        Require(validated.Days.Length==compiled.Contract.Days.Length-1&&validated.Opening.Inventory.ToExactString()=="150","D602 ValidateInTermPlan admits remaining days from actual closing");
        var alteredDay0=validInTerm.SetItem(0,new GasStorageDay(day0,new(ExactDecimal.Parse("40"),unit),new(ExactDecimal.Parse("0"),unit)));
        Reject("gas_storage_in_term_plan_breach",()=>GasStorageInTerm.ValidateInTermPlan(compiled.Contract.Entitlement,compiled.Contract.Opening,compiled.Contract.Terminal,compiled.Contract.Days,day1.Start,actRec,alteredDay0));
        Console.WriteLine("PASS storage draft: complete annual daily/monthly coverage, exact Side PV and explicit search; missing coverage and started legacy terms refuse");
        Console.WriteLine("PASS D602 in-term plan admission and trader-facing refusal coverage");
    }
}
