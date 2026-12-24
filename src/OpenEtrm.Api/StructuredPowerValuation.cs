using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Temporal;

namespace OpenEtrm.Api;

public static partial class StructuredPowerPreview
{
    public const string RightWriterPerspective = "resource_right_writer_v1";
    public const string MonthlyCapacityBasis = "monthly_capacity_v1";

    private sealed record ValuedPlan(StructuredPowerValuationResult Value,OperatingRightInstrument Instrument,ImmutableDictionary<Guid,string> Names);
    static ValuedPlan Value(PreviewData data,InputFrame frame,DateTimeOffset knownAt,Guid id,
        StructuredPowerResolvedTerms resolved,DeliveryInterval[] grid,IReadOnlyDictionary<string,OperatingOutputPort> ports,
        ImmutableArray<OperatingScenarioQuantityCell> cells,StructuredPowerValuationInput input)
    {
        var kind=resolved.CanonicalTerms.Kind;
        ValidateValuationProfile(input.Perspective,input.Measure,input.Discounting,allowWriter:kind=="thermal");
        var monthly=input.AccessFeeBasis==MonthlyCapacityBasis;
        if((monthly||input.Perspective==RightWriterPerspective)&&grid[0].Start<=frame.At)
            throw Error("operating_delivery_lifecycle","Monthly toll fees and writer valuation require an unstarted thermal right.");
        if(input.EnergyPrice is null||input.PaymentRule is null)
            throw Error("structured_power_policy","Select the energy price and payment rule.");
        if(input.StartupPrice is not null||input.StartupQuoteCode is not null||input.StartupFeeBasis is not null)
            throw Error("structured_power_unavailable","Startup fees need an admitted start-count quote; the complete resource-right unit cannot be reused as a start.");
        var definitions=new List<StructuredPowerOperatingSideInput>();
        void Add(string name,string source,StructuredPowerPriceInput price,ExactDecimal sign)=>
            definitions.Add(new(name,name,source,sign.ToString(),"payment",price,input.PaymentRule));
        Add(kind=="battery"?"discharging_energy":kind=="thermal"?"energy_output":"payment_energy",kind=="solar"?"payment":"energy",input.EnergyPrice,One);
        if(kind=="battery")
        {
            if(input.ChargingPrice is null||input.FuelPrice is not null||input.FuelQuantityBasis is not null)throw Error("structured_power_price","Battery valuation needs an explicit charging price and no fuel terms.");
            Add("charging_energy","charge",input.ChargingPrice,MinusOne);
        }
        else if(input.ChargingPrice is not null)throw Error("structured_power_price","A charging price belongs only to a battery preview.");
        if(kind=="thermal")
        {
            if(input.FuelPrice is null||input.FuelQuantityBasis is not("guaranteed" or "consumption"))throw Error("structured_power_price","Thermal valuation needs an explicit fuel price and guaranteed or consumption basis.");
            Add("fuel_input","fuel",input.FuelPrice,MinusOne);
        }
        else if(input.FuelPrice is not null||input.FuelQuantityBasis is not null)throw Error("structured_power_price","Fuel price and basis belong only to thermal previews.");
        if(input.VariablePrice is {} variable)
        {
            var expected=kind switch{"battery"=>"grid_charge_plus_discharge","thermal"=>"energy_output",_=>"payment_energy"};
            if(input.VariableQuantityBasis!=expected)throw Error("structured_power_policy","Select the implemented variable-fee quantity basis explicitly.");
            Add("variable_fee",kind=="battery"?"variable":kind=="solar"?"payment":"energy",new("fixed",input.EnergyPrice.QuoteCode,variable,null,null),MinusOne);
        }
        else if(input.VariableQuantityBasis is not null)throw Error("structured_power_policy","A variable-fee quantity basis requires an explicit variable price.");
        if(input.AccessPrice is {} access)
        {
            if(input.AccessQuoteCode is null||input.AccessFeeBasis is not ("preview_horizon_once_v1" or MonthlyCapacityBasis))
                throw Error("structured_power_policy","Supply the complete-right quote and select a one-time access fee or monthly thermal capacity fee.");
            if(monthly&&(kind!="thermal"||Decimal(access).Sign<0))
                throw Error("structured_power_policy","A monthly capacity fee requires a thermal right and a nonnegative price.");
            Add(monthly?"capacity_fee":"access_fee",monthly?MonthlyCapacityBasis:"horizon_right",
                new("fixed",input.AccessQuoteCode,access,null,null),MinusOne);
        }
        else if(input.AccessQuoteCode is not null||input.AccessFeeBasis is not null)throw Error("structured_power_policy","Access fee reference and basis require an explicit fee amount.");
        return Assemble(data,frame,knownAt,id,resolved,grid,ports,cells,input.CurrencyCode,input.RightQuantityCode,
            definitions.ToArray(),input.Perspective,legacy:true);
    }

    internal const string CompositionImplementation="operating_side_composition_v2";
    internal const int MaximumOperatingSides=8;
    static ValuedPlan ValueComposition(PreviewData data,InputFrame frame,DateTimeOffset knownAt,Guid id,
        StructuredPowerResolvedTerms resolved,DeliveryInterval[] grid,IReadOnlyDictionary<string,OperatingOutputPort> ports,
        ImmutableArray<OperatingScenarioQuantityCell> cells,StructuredPowerCompositionInput input)
    {
        ValidateComposition(input,resolved.CanonicalTerms.Kind);
        return Assemble(data,frame,knownAt,id,resolved,grid,ports,cells,input.CurrencyCode,input.RightQuantityCode,input.Sides,input.Perspective,legacy:false);
    }

    internal static void ValidateValuationProfile(string perspective,string measure,bool discounting,bool allowWriter=false)
    {
        if((perspective!=RightHolderPerspective&&!(allowWriter&&perspective==RightWriterPerspective))||measure!=RemainingValueMeasure)
            throw Error("structured_power_policy","Select a supported contract perspective and the remaining-value measure.");
        if(discounting)throw Error("structured_power_unavailable","Discounting requires a separately admitted currency-rate operation; select explicitly undiscounted.");
    }

    internal static void ValidateComposition(StructuredPowerCompositionInput input,string kind)
    {
        if(input is null||input.Implementation!=CompositionImplementation||input.Sides is not {Length:>=1 and <=MaximumOperatingSides} sides||
            sides.Any(s=>s is null||s.Key is null||!System.Text.RegularExpressions.Regex.IsMatch(s.Key,"^[a-z][a-z0-9_]{0,47}$")||
                string.IsNullOrWhiteSpace(s.Name)||s.Name!=s.Name.Trim()||s.Name.Length>80||s.Coefficient is not("1" or "-1")||
                s.Kind is not("payment" or "delivery")||(s.Kind=="payment")!=(s.PaymentRule is not null)||s.Price is null||
                !SideChoices.Any(c=>c.Kind==kind&&c.Code==s.QuantitySource&&c.AllowedKinds.Contains(s.Kind)))||
            sides.Select(s=>s.Key).Distinct(StringComparer.Ordinal).Count()!=sides.Length||sides.All(s=>s.QuantitySource=="horizon_right"))
            throw Error("operating_composition","Supply one to eight distinctly keyed, explicitly signed concrete Side definitions with supported native sources and independent delivery/payment rules. A whole-horizon right is a payment basis.");
        ValidateValuationProfile(input.Perspective,input.Measure,input.Discounting);
    }

    internal const string GasDayProjection = OperatingContractScheduleSource.GasDaySelection;

    internal static ThermalGasDay FuelClock(PreviewData data)
    {
        var clocks = data.References["clock_rules"].Where(row => row.Text("kind") == "iana" &&
            row.OptionalText("iana_zone") == ThermalGasDay.CentralZone).Take(2).ToArray();
        if (clocks.Length != 1)
            throw Error("structured_power_price", "Gas-day pricing requires one published Central clock in the reference revision.");
        return new(PublishedClocks.Resolve(data, clocks[0].Text("code")));
    }

    // The frame selects the dated strip. A separately selected flat contract would
    // conflict with that instruction. Both valuation paths use the same clock capture.
    internal static ImmutableArray<CurveRequest> GasDayFuelRequests(PreviewData data, InputFrame frame,
        StructuredPowerPriceInput price, QuoteSpecification quote, DeliveryInterval[] grid)
    {
        if (price.Mode != GasDayProjection || price.FixedPrice is not null || price.ContractId is not null ||
            price.CurveCode is not { } curve || data.DefinitionRows("curves", "code", curve).Take(2).ToArray() is not [var definition] ||
            definition.Text("quote_code") != quote.Key.Code)
            throw Error("structured_power_price", "Select one gas-day fuel curve in the native quote without a fixed price or flat contract.");
        var gasDay = FuelClock(data);
        var contracts = data.Requests(frame, curve).Select(request =>
            data.HasCurveMember(curve, request.Contract.Id) && data.ContractRows(request.Contract.Id).Take(2).ToArray() is [var contract]
                ? contract : throw Error("structured_power_price", "Each selected gas contract must be an exact member of the fuel curve."));
        return gasDay.FuelRequests(grid, new(data.DefinitionRevision, curve), [.. contracts]);
    }

    static ValuedPlan Assemble(PreviewData data,InputFrame frame,DateTimeOffset knownAt,Guid id,
        StructuredPowerResolvedTerms resolved,DeliveryInterval[] grid,IReadOnlyDictionary<string,OperatingOutputPort> ports,
        ImmutableArray<OperatingScenarioQuantityCell> cells,string currencyCode,string rightCode,StructuredPowerOperatingSideInput[] definitions,
        string perspective,bool legacy)
    {
        Reference(data,"currencies",currencyCode);var currency=new ReferenceKey(data.ReferenceRevision,currencyCode);
        var right=Quantity(data,rightCode);
        if(right.Unit.Code!="resource_right"||!CompleteRightDimension(data,right.Dimension.Code)||right.Commodity!=resolved.Energy.Commodity)
            throw Error("structured_power_reference","Select an exact compatible complete resource-right quantity for normalization.");
        var unit=new Quantity(One,right.Key);
        var memberships=ImmutableArray.CreateBuilder<SideMembership>();var names=new Dictionary<Guid,string>();var quotes=new Dictionary<Guid,ReferenceKey>();
        QuoteSpecification Quote(string code,QuantitySpecification quantity)
        {
            var matches=data.QuoteRows(code).Take(2).ToArray();if(matches.Length!=1||matches[0].Key.Revision!=data.ReferenceRevision||matches[0].Kind!=QuoteKind.Outright||matches[0].Currency!=currency||matches[0].Quantity!=quantity.Key)
                throw Error("structured_power_price","Select an authorized outright quote in the exact native quantity and preview currency.");
            return matches[0];
        }
        void Add(StructuredPowerOperatingSideInput definition,string portName,QuantitySpecification quantity,bool rightPayment)
        {
            var price=definition.Price;var name=definition.Name;var sign=Decimal(definition.Coefficient);
            if(perspective==RightWriterPerspective)sign*=MinusOne;
            var payment=definition.Kind=="payment"?OperatingPayment(definition.PaymentRule!):null;
            if(price is null)throw Error("structured_power_price","Supply an explicit price for every valued side.");
            var quote=Quote(price.QuoteCode,quantity);CurveRequest? projection=null;FixedPriceTerm? fixedPrice=null;
            ImmutableArray<CurveRequest> gasDayRequests=[];
            switch(price.Mode)
            {
                case "fixed" when price.FixedPrice is {} amount&&price.CurveCode is null&&price.ContractId is null:
                    fixedPrice=new FlatPrice(new(Decimal(amount),PriceUnit.FromQuote(quote)));break;
                case GasDayProjection when portName is "fuel" or "guaranteed_fuel" or "consumption_fuel":
                    gasDayRequests=GasDayFuelRequests(data,frame,price,quote,grid);break;
                case "selected_contract_flat_v1" when price.FixedPrice is null&&price.CurveCode is {} curve&&price.ContractId is {} contract:
                {
                    var requests=data.Requests(frame,curve);var selected=requests.Where(x=>x.Contract.Id==contract).Take(2).ToArray();
                    var definitions=data.Definitions["curves"].Where(x=>x.Text("code")==curve).Take(2).ToArray();
                    var contracts=data.ContractRows(contract).Take(2).ToArray();
                    if(selected.Length!=1||definitions.Length!=1||definitions[0].Text("quote_code")!=quote.Key.Code||contracts.Length!=1||
                        contracts[0].DeliveryFrom>grid[0].OperatingDate||contracts[0].DeliveryTo<=grid[^1].OperatingDate)
                        throw Error("structured_power_price","The explicitly selected price contract must be authorized and cover every operating date in this flat-contract model.");
                    projection=selected[0];break;
                }
                default:throw Error("structured_power_price","Select a fixed price, a flat contract or a gas-day projection for thermal fuel.");
            }
            var sideId=legacy?Identity(new{id,name}):Identity(new{id,key=definition.Key});
            var selectedGrid=definition.QuantitySource switch
            {
                "horizon_right"=>grid.Take(1),
                MonthlyCapacityBasis=>ThermalTollMonthlyCapacityFee.BillingIntervals(grid),
                _=>grid
            };
            var periods=selectedGrid.Select((interval,index)=>
            {
                var month=new DateOnly(interval.OperatingDate.Year,interval.OperatingDate.Month,1);
                OperatingQuantityTerm source=rightPayment?new(null,new(One,right.Key)):new(ports[portName],null);
                return gasDayRequests.IsEmpty
                    ? new OperatingSidePeriod(interval,month,month.AddMonths(1),source,projection)
                    : new GasDayOperatingSidePeriod(interval,month,month.AddMonths(1),source,gasDayRequests[index]);
            }).ToImmutableArray();
            var terms=new OperatingSideTerms(unit,quote,payment,definition.Kind=="payment"?ComponentKind.Payment:ComponentKind.Delivery,periods,OperatingSideTerms.SupportedImplementation,
                new SideCalendarPolicy(CalendarBinding.NotApplicable(),CalendarBinding.NotApplicable(),CalendarBinding.NotApplicable(),SideCalendarPolicy.Implementation));
            Side side=fixedPrice is {} fixedTerm?new FixedSide(sideId,terms,fixedTerm):new FloatingSide(sideId,terms);
            memberships.Add(new(side,sign));names.Add(sideId,name);quotes.Add(sideId,quote.Key);
        }
        foreach(var definition in definitions)
        {
            var rightPayment=definition.QuantitySource is "horizon_right" or MonthlyCapacityBasis;
            var portName=definition.QuantitySource;
            if(!legacy&&!rightPayment)portName=SourcePort(definition.QuantitySource);
            var quantity=rightPayment?right:portName is "fuel" or "guaranteed_fuel" or "consumption_fuel"?resolved.Fuel!:resolved.Energy;
            Add(definition,portName,quantity,rightPayment);
        }
        var instrument=new OperatingRightInstrument(id,resolved.Resource.Asset,unit,currency,memberships.ToImmutable());
        var dependencies=instrument.Dependencies;var snapshot=data.Snapshot(frame);
        if(frame.ContextId is {} contextId)snapshot=snapshot.WithKnowledge(contextId,knownAt);
        var discounting=new ExplicitDiscounting(One,DiscountFactorSource.Undiscounted);
        var context=dependencies.IsEmpty?new SideValuationContext(snapshot,discounting):new SideValuationContext(data.Model.Build(snapshot,dependencies),discounting);
        context=context.WithOperatingQuantities(OperatingQuantityInputs.Scenario(snapshot,cells,OperatingQuantityInputs.ScenarioImplementation));
        var value=instrument.PV(context);
        var sides=value.Sides.Select(contribution=>
        {
            var sideId=contribution.SideId;var evaluated=(OperatingSideValuation)contribution.Value;
            var rows=evaluated.Rows.Select(row=>new StructuredPowerSideRow(row.Interval!,row.ValueAt,row.Quantity,row.PriceComponents[0].Price,row.Amount,row.RequirePresentValue(),row.QuantityState,
                row.OperatingEvidence?.EvidenceId,row.OperatingEvidence?.KnownAt,row.Row.Key.Timing.ToString()){PriceUnitLabel=data.UnitLabel(row.PriceComponents[0].Price.Unit)}).ToImmutableArray();
            return new StructuredPowerSideResult(sideId,names[sideId],contribution.Coefficient.ToString(),quotes[sideId],evaluated.PresentValue,contribution.Contribution,rows);
        }).ToImmutableArray();
        var currencyLabel=data.ReferenceRows("currencies","code",currency.Code).SingleOrDefault().OptionalText("display_code")??currency.Code.ToUpperInvariant();
        return new(new(RemainingValueMeasure,perspective,currency,unit,value.PresentValue,sides,value.NumericalPolicy){CurrencyLabel=currencyLabel},instrument,names.ToImmutableDictionary());
    }
    internal static PaymentRule OperatingPayment(PpaPaymentInput input) => ReferenceLookups.OperatingPayment(input);

}
