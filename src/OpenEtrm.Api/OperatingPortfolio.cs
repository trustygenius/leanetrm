using System.Collections.Immutable;
using System.Globalization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

internal sealed record OperatingPortfolioInput(PreviewData Data,InputFrame Frame,MarketSnapshot Snapshot,
    ValuationPortfolio Portfolio,ImmutableArray<PortfolioPositionEvidence> Evidence,string Measure=OperatingPositions.Measure)
{
    internal ImmutableArray<RetainedCurveVolSurfaceBinding> CurveVolBindings{get;init;}=[];
    internal ImmutableArray<RetainedVolSurfaceBinding> VolSurfaceBindings{get;init;}=[];
    internal ImmutableDictionary<Guid,BoundVolSurface> BoundVolSurfaces{get;init;}=ImmutableDictionary<Guid,BoundVolSurface>.Empty;
}

internal static class OperatingPortfolio
{
    internal static bool Unpriced(MarketDataException error)=>error.Code is "operating_delivery_lifecycle"
        or "source_expired" or "missing_observation"
        or "thermal_toll_extrinsic_marks" or "thermal_toll_extrinsic_price" or "thermal_toll_extrinsic_policy"
        or "thermal_toll_extrinsic_terms" or "thermal_toll_extrinsic_kind" or "thermal_toll_extrinsic_infeasible"
        or "thermal_toll_extrinsic_numeric" or "thermal_toll_extrinsic_work"
        or "battery_extrinsic_marks" or "battery_extrinsic_price" or "battery_extrinsic_policy"
        or "battery_extrinsic_correlation"
        or "battery_extrinsic_terms" or "battery_extrinsic_kind" or "battery_extrinsic_infeasible"
        or "battery_extrinsic_numeric" or "battery_extrinsic_work"
        or "vol_surface_binding_missing" or "vol_surface_missing" or "vol_surface_slice_missing" or "vol_surface_slice_ambiguous"
        or "vol_surface_atm_unfitted" or "vol_surface_atm_nonpositive" or "vol_surface_stale" or "vol_surface_arbitrage_refused";

    internal static async Task<ImmutableArray<OperatingPortfolioInput>> Prepare(NpgsqlConnection connection,
        PreviewDatabase database,InputFrame frame,ImmutableArray<OperatingPosition> positions,
        ImmutableArray<(PreviewData Data,InputFrame Frame)> supplied,bool requirePinnedSources,CancellationToken ct,
        FuturesOptionValuationPolicy? optionPolicy=null,
        ImmutableDictionary<(Guid DefinitionRevisionId,VolSurfaceProductRef Product),WorkerBoundVolSurface>? workerVolSurfaces=null,
        ImmutableDictionary<(Guid DefinitionRevisionId,string CurveCode),WorkerCurveVolBinding>? workerCurveVolBindings=null,
        ImmutableDictionary<Guid,RetainedThermalTollValuationPolicy>? activePolicies=null,
        ImmutableDictionary<Guid,RetainedBatteryValuationPolicy>? activeBatteryPolicies=null)
    {
        if(positions.IsDefault||supplied.IsDefault||frame.ContextId is not {} contextId)
            throw Invalid("Select exact operating holdings and admitted sources under a certified context.");
        if(positions.IsEmpty)return [];
        var context=PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection,contextId,ct)).Context);
        var businessDate=PublishedSchedules.ContextDate(context);
        var thermalIds=positions.Where(p=>p.Physical.Text("kind")=="thermal").Select(p=>p.Binding).ToArray();
        var policies=activePolicies??(thermalIds.Length==0
            ? ImmutableDictionary<Guid,RetainedThermalTollValuationPolicy>.Empty
            : await ThermalTollExtrinsicStore.ReadActivePolicies(connection,database.Manifest.CatalogId,thermalIds,ct));
        var batteryIds=positions.Where(p=>p.Physical.Text("kind")=="battery").Select(p=>p.Binding).ToArray();
        var batteryPolicies=activeBatteryPolicies??(batteryIds.Length==0
            ? ImmutableDictionary<Guid,RetainedBatteryValuationPolicy>.Empty
            : await BatteryExtrinsicStore.ReadActivePolicies(connection,database.Manifest.CatalogId,batteryIds,ct));

        var result=ImmutableArray.CreateBuilder<OperatingPortfolioInput>();var retained=new RetainedScheduleStore(database);
        foreach(var group in positions.GroupBy(p=>p.Definition).OrderBy(g=>g.Key))
        {
            var references=group.Select(p=>p.Reference).Distinct().ToArray();if(references.Length!=1)throw Invalid("One held definition requires one exact reference revision.");
            var source=await MarketInputSelection.Resolve(database,connection,frame,new(group.Key,references[0].CatalogId,references[0].RevisionId),supplied,requirePinnedSources,ct,referenceScope:ReferenceReadScope.AllVisible);
            MarketInputSelection.Require(source,frame,new(group.Key,references[0].CatalogId,references[0].RevisionId));
            var snapshot=MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame),contextId,SchedulePreview.ParseAt(context.KnownAt));

            var suppliedPositions=new List<OperatingPosition>();
            var extrinsicPositions=new List<(OperatingPosition Position,RetainedThermalTollValuationPolicy Policy)>();
            var batteryExtrinsicPositions=new List<(OperatingPosition Position,RetainedBatteryValuationPolicy Policy)>();
            foreach(var position in group)
            {
                var kind=position.Physical.Text("kind");
                if(kind=="thermal"&&policies.TryGetValue(position.Binding,out var pol)&&pol.IsExtrinsic)
                    extrinsicPositions.Add((position,pol));
                else if(kind=="battery"&&batteryPolicies.TryGetValue(position.Binding,out var bPol)&&bPol.IsExtrinsic)
                    batteryExtrinsicPositions.Add((position,bPol));
                else
                    suppliedPositions.Add(position);
            }

            if(suppliedPositions.Count>0)
            {
                var instruments=new Dictionary<Guid,RetainedOperatingInstrument>();var trades=ImmutableArray.CreateBuilder<Trade>();
                var evidence=ImmutableArray.CreateBuilder<PortfolioPositionEvidence>();
                foreach(var position in suppliedPositions)
                {
                    if(!instruments.TryGetValue(position.Binding,out var instrument))
                    {
                        var programs=await retained.LoadPrograms(connection,position.Binding,contextId,frame.At,ct);
                        var members=position.Head.GetProperty("members").EnumerateArray().ToArray();
                        if(programs.IsDefaultOrEmpty||programs.Length!=members.Length||!programs.Select(p=>p.Slot).Order().SequenceEqual(Enumerable.Range(0,programs.Length)))
                            throw Invalid("An operating holding requires every independently retained program.");
                        var selected=programs.OrderBy(p=>p.Slot).Select(p=>
                        {
                            var member=members.Single(m=>int.Parse(m.Text("slot"),CultureInfo.InvariantCulture)==p.Slot);
                            if(member.Id("sideId")!=p.SideId)throw Invalid("A retained operating Side must match its owned membership.");
                            return new RetainedOperatingMember(p.SideId,ExactDecimal.Parse(member.Text("coefficient")),p.Program);
                        }).ToImmutableArray();
                        instrument=new(position.Binding,new(new(database.Manifest.CatalogId,group.Key),position.Physical.Text("facility_code")),
                            new(ExactDecimal.Parse("1"),position.Quantity),position.Currency,selected);instruments.Add(position.Binding,instrument);
                    }
                    var quantity=instrument.UnitQuantity;var book=position.Book.Id("id");trades.Add(new(position.Trade,book,[new(position.Binding,instrument,quantity)]));
                    evidence.Add(new(position.Trade,int.Parse(position.Head.Text("revision"),CultureInfo.InvariantCulture),position.Binding,position.Binding,position.Binding,book,
                        OperatingPositions.Measure,group.Key,int.Parse(position.Head.Text("publication_order"),CultureInfo.InvariantCulture),quantity)
                        {TradeReference=TradingReference.Trade(position.Head),InstrumentReference=TradingReference.Instrument(position.Head),InstrumentType=OperatingPositions.Type});
                }
                var portfolio=ValuationPortfolio.FromTrades(trades.ToImmutable(),new(ValuationMeasure.PresentValue,
                    ImmutableDictionary<Guid,FuturesMarketBinding>.Empty,new ExplicitDiscounting(ExactDecimal.Parse("1"),DiscountFactorSource.Undiscounted)));
                result.Add(new(source.Data,source.Frame,snapshot,portfolio,evidence.ToImmutable(),OperatingPositions.Measure));
            }

            if(extrinsicPositions.Count>0)
            {
                var compiled=new List<(OperatingPosition Position,RetainedThermalTollValuationPolicy Policy,ResolvedThermalTollContract Contract)>(extrinsicPositions.Count);
                foreach(var (pos,pol) in extrinsicPositions)
                {
                    var contract=await ThermalTollExtrinsicStore.ResolveContract(connection,database.Manifest.CatalogId,source.Data,source.Frame,pos,ct);
                    compiled.Add((pos,pol,contract));
                }
                var volRequests=compiled
                    .SelectMany(x=>x.Contract.Intervals.SelectMany(r=>
                    {
                        var month=new DateOnly(r.Interval.OperatingDate.Year,r.Interval.OperatingDate.Month,1);
                        return new[]{(r.Power.Curve.Code,month),(r.Fuel.Curve.Code,month)};
                    }))
                    .Distinct()
                    .ToImmutableArray();
                var resolved=await PortfolioVolatilityMarket.Resolve(connection,database.Manifest.CatalogId,source.Data,source.Frame,snapshot,businessDate,
                    volRequests,includeCorrelations:true,optionPolicy,workerVolSurfaces,workerCurveVolBindings,ct);

                var trades=ImmutableArray.CreateBuilder<Trade>();var evidence=ImmutableArray.CreateBuilder<PortfolioPositionEvidence>();
                foreach(var (position,activePolicy,contract) in compiled)
                {
                    var parsedPolicy=ThermalTollExtrinsicStore.ParseExtrinsicPolicy(activePolicy.Model,activePolicy.Parameters);
                    var marks=BuildExtrinsicMarks(source.Data.DefinitionRevision,contract,resolved);
                    var instrument=ThermalTollExtrinsicInstrument.Compose(
                        position.Binding,
                        contract.TollTerms,
                        contract.InitialState,
                        contract.SuppliedDispatch,
                        contract.RightQuantity,
                        contract.PowerQuote,
                        contract.FuelQuote,
                        contract.FuelQuantityBasis,
                        contract.VariableCostPerMwh,
                        contract.Intervals,
                        contract.FixedFees,
                        parsedPolicy,
                        marks);
                    var quantity=instrument.UnitQuantity;var book=position.Book.Id("id");
                    trades.Add(new(position.Trade,book,[new(position.Binding,instrument,quantity)]));
                    evidence.Add(new(position.Trade,int.Parse(position.Head.Text("revision"),CultureInfo.InvariantCulture),position.Binding,position.Binding,position.Binding,book,
                        OperatingPositions.ExtrinsicMeasure,group.Key,int.Parse(position.Head.Text("publication_order"),CultureInfo.InvariantCulture),quantity)
                        {TradeReference=TradingReference.Trade(position.Head),InstrumentReference=TradingReference.Instrument(position.Head),InstrumentType=OperatingPositions.Type});
                }
                var portfolio=ValuationPortfolio.FromTrades(trades.ToImmutable(),new(ValuationMeasure.PresentValue,
                    ImmutableDictionary<Guid,FuturesMarketBinding>.Empty,new ExplicitDiscounting(ExactDecimal.Parse("1"),DiscountFactorSource.Undiscounted)));
                result.Add(new(source.Data,source.Frame,snapshot,portfolio,evidence.ToImmutable(),OperatingPositions.ExtrinsicMeasure)
                {
                    CurveVolBindings=resolved.CurveVolBindings,
                    VolSurfaceBindings=resolved.VolSurfaceBindings,
                    BoundVolSurfaces=resolved.BoundVolSurfaces
                });
            }

            if(batteryExtrinsicPositions.Count>0)
            {
                var compiled=new List<(OperatingPosition Position,RetainedBatteryValuationPolicy Policy,ResolvedBatteryContract Contract)>(batteryExtrinsicPositions.Count);
                foreach(var (pos,pol) in batteryExtrinsicPositions)
                {
                    var contract=await BatteryExtrinsicStore.ResolveContract(connection,database.Manifest.CatalogId,source.Data,source.Frame,pos,ct);
                    compiled.Add((pos,pol,contract));
                }
                var volRequests=compiled
                    .SelectMany(x=>x.Contract.Intervals.SelectMany(r=>
                    {
                        var month=new DateOnly(r.Interval.OperatingDate.Year,r.Interval.OperatingDate.Month,1);
                        var list=new List<(string Curve,DateOnly Month)>(2);
                        if(r.DischargeCurve is {} dc)list.Add((dc.Curve.Code,month));
                        if(r.ChargeCurve is {} cc)list.Add((cc.Curve.Code,month));
                        return list;
                    }))
                    .Distinct()
                    .ToImmutableArray();
                var needsCorr=compiled.Any(x=>x.Contract.Intervals
                    .SelectMany(r=>new[]{r.DischargeCurve?.Curve.Code,r.ChargeCurve?.Curve.Code})
                    .Where(c=>c is not null)
                    .Distinct(StringComparer.Ordinal).Skip(1).Any());
                var resolved=await PortfolioVolatilityMarket.Resolve(connection,database.Manifest.CatalogId,source.Data,source.Frame,snapshot,businessDate,
                    volRequests,includeCorrelations:needsCorr,optionPolicy,workerVolSurfaces,workerCurveVolBindings,ct);

                var trades=ImmutableArray.CreateBuilder<Trade>();var evidence=ImmutableArray.CreateBuilder<PortfolioPositionEvidence>();
                foreach(var (position,activePolicy,contract) in compiled)
                {
                    var parsedPolicy=BatteryExtrinsicStore.ParseExtrinsicPolicy(activePolicy.Model,activePolicy.Parameters);
                    var marks=BatteryExtrinsicStore.BuildExtrinsicMarks(source.Data.DefinitionRevision,contract,resolved);
                    var instrument=BatteryExtrinsicInstrument.Compose(
                        position.Binding,
                        contract.Resource,
                        contract.OpeningState,
                        contract.Terminal,
                        contract.Throughput,
                        contract.SuppliedDispatch,
                        contract.RightQuantity,
                        contract.DischargeQuote,
                        contract.ChargeQuote,
                        contract.VariableCostPerMwh,
                        contract.Intervals,
                        contract.FixedFees,
                        parsedPolicy,
                        marks);
                    var quantity=instrument.UnitQuantity;var book=position.Book.Id("id");
                    trades.Add(new(position.Trade,book,[new(position.Binding,instrument,quantity)]));
                    evidence.Add(new(position.Trade,int.Parse(position.Head.Text("revision"),CultureInfo.InvariantCulture),position.Binding,position.Binding,position.Binding,book,
                        OperatingPositions.BatteryExtrinsicMeasure,group.Key,int.Parse(position.Head.Text("publication_order"),CultureInfo.InvariantCulture),quantity)
                        {TradeReference=TradingReference.Trade(position.Head),InstrumentReference=TradingReference.Instrument(position.Head),InstrumentType=OperatingPositions.Type});
                }
                var portfolio=ValuationPortfolio.FromTrades(trades.ToImmutable(),new(ValuationMeasure.PresentValue,
                    ImmutableDictionary<Guid,FuturesMarketBinding>.Empty,new ExplicitDiscounting(ExactDecimal.Parse("1"),DiscountFactorSource.Undiscounted)));
                result.Add(new(source.Data,source.Frame,snapshot,portfolio,evidence.ToImmutable(),OperatingPositions.BatteryExtrinsicMeasure)
                {
                    CurveVolBindings=resolved.CurveVolBindings,
                    VolSurfaceBindings=resolved.VolSurfaceBindings,
                    BoundVolSurfaces=resolved.BoundVolSurfaces
                });
            }
        }
        return result.ToImmutable();
    }

    internal static ThermalTollExtrinsicMarks? BuildExtrinsicMarks(
        DefinitionRevision revision,
        ResolvedThermalTollContract contract,
        ResolvedPortfolioVolatilityMarket resolved)
    {
        var volRequests=contract.Intervals
            .SelectMany(r=>
            {
                var month=new DateOnly(r.Interval.OperatingDate.Year,r.Interval.OperatingDate.Month,1);
                return new[]{(Curve:r.Power.Curve.Code,Month:month),(Curve:r.Fuel.Curve.Code,Month:month)};
            })
            .Distinct()
            .OrderBy(x=>x.Curve,StringComparer.Ordinal).ThenBy(x=>x.Month)
            .ToArray();
        var volMarks=ImmutableArray.CreateBuilder<ThermalTollMonthlyVolatilityMark>(volRequests.Length);
        foreach(var (curve,month) in volRequests)
        {
            if(!resolved.Volatilities.TryGetValue((curve,month),out var input))return null;
            volMarks.Add(new ThermalTollMonthlyVolatilityMark(new CurveKey(revision,curve),month,input));
        }
        var corrRequests=contract.Intervals
            .Select(r=>
            {
                var (first,second)=PortfolioVolatilityMarket.CanonicalPair(r.Power.Curve.Code,r.Fuel.Curve.Code);
                return (First:first,Second:second,Month:new DateOnly(r.Interval.OperatingDate.Year,r.Interval.OperatingDate.Month,1));
            })
            .Distinct()
            .OrderBy(p=>p.First,StringComparer.Ordinal).ThenBy(p=>p.Second,StringComparer.Ordinal).ThenBy(p=>p.Month)
            .ToArray();
        var corrMarks=ImmutableArray.CreateBuilder<ThermalTollCrossCurveCorrelationMark>(corrRequests.Length);
        foreach(var req in corrRequests)
        {
            if(!resolved.Correlations.TryGetValue(req,out var corr))return null;
            corrMarks.Add(new ThermalTollCrossCurveCorrelationMark(new CurveKey(revision,req.First),new CurveKey(revision,req.Second),req.Month,corr.Correlation,corr.MarkId));
        }
        return new ThermalTollExtrinsicMarks(volMarks.MoveToImmutable(),corrMarks.MoveToImmutable(),ExerciseMarks.HeldLogReturn);
    }

    internal static Task<CustomCurves.PreparedMarket> PrepareMarket(NpgsqlConnection connection,PreviewDatabase database,
        OperatingPortfolioInput group,ScheduleContext context,CancellationToken ct)
    {
        var dependencies=group.Portfolio.Declare(group.Snapshot).SelectMany(c=>c.Dependencies).Distinct().ToImmutableArray();
        return CustomCurves.PrepareMarket(connection,database,group.Data,group.Frame,group.Snapshot,context,
            group.Portfolio.Instruments,dependencies,CustomCurves.MarketPreparation.ValuationDependencies,ct,activePrices:[]);
    }
    internal static async Task<ImmutableDictionary<Guid,ExactMoney>> Values(NpgsqlConnection connection,PreviewDatabase database,
        InputFrame frame,ImmutableArray<OperatingPosition> positions,CancellationToken ct,
        ImmutableDictionary<Guid,RetainedThermalTollValuationPolicy>? activePolicies=null,
        ImmutableDictionary<Guid,RetainedBatteryValuationPolicy>? activeBatteryPolicies=null)
    {
        var groups=await Prepare(connection,database,frame,positions,[],false,ct,activePolicies:activePolicies,activeBatteryPolicies:activeBatteryPolicies);var values=ImmutableDictionary.CreateBuilder<Guid,ExactMoney>();
        if(groups.IsEmpty)return values.ToImmutable();
        var context=PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection,frame.ContextId!.Value,ct)).Context);
        foreach(var group in groups)
        {
            var market=await PrepareMarket(connection,database,group,context,ct);
            var prepared=RiskEngine.PrepareConnected(market.Valuation,market.Bindings,[group.Portfolio],market.Authority,ct);
            var run=RiskEngine.CalculateExact(prepared,[],RiskEngine.ExactNumericalPolicy,ct,RiskDetail.Holdings);
            foreach(var value in run.Groups.Single().BasePositions)values.Add(value.BindingId,value.Value);
        }
        return values.ToImmutable();
    }
    internal static async Task<ExactMoney> Value(NpgsqlConnection connection,PreviewDatabase database,InputFrame frame,OperatingPosition position,CancellationToken ct,
        RetainedThermalTollValuationPolicy? activePolicy=null,RetainedBatteryValuationPolicy? activeBatteryPolicy=null)
    {
        var overridePolicies=activePolicy is null
            ? (ImmutableDictionary<Guid,RetainedThermalTollValuationPolicy>?)null
            : ImmutableDictionary<Guid,RetainedThermalTollValuationPolicy>.Empty.Add(position.Binding,activePolicy);
        var overrideBattery=activeBatteryPolicy is null
            ? (ImmutableDictionary<Guid,RetainedBatteryValuationPolicy>?)null
            : ImmutableDictionary<Guid,RetainedBatteryValuationPolicy>.Empty.Add(position.Binding,activeBatteryPolicy);
        var group=(await Prepare(connection,database,frame,[position],[],false,ct,activePolicies:overridePolicies,activeBatteryPolicies:overrideBattery)).Single();
        var context=PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection,frame.ContextId!.Value,ct)).Context);
        var market=await PrepareMarket(connection,database,group,context,ct);
        var prepared=RiskEngine.PrepareConnected(market.Valuation,market.Bindings,[group.Portfolio],market.Authority,ct);
        return RiskEngine.CalculateExact(prepared,[],RiskEngine.ExactNumericalPolicy,ct,RiskDetail.Holdings).Groups.Single().BasePositions.Single().Value;
    }
    private static MarketDataException Invalid(string message)=>new("operating_market_context",message);
}
