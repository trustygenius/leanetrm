using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;

namespace OpenEtrm.Api;

internal sealed record JointBookValue(string Measure,Guid BookId,ExactScenarioValues Values,int BaseUnassessedDays,int UnassessedDays);
internal sealed record JointPositionValue(string Measure,ScenarioPositionValue Position);
internal sealed record JointSampleValue(string Id,string Label,ImmutableArray<JointBookValue> Totals,ImmutableArray<JointPositionValue> Positions);
internal sealed record JointDerivativeBook(string Measure,Guid BookId,ExactFiniteDifferenceEstimate Estimate);
internal sealed record JointDerivativePosition(string Measure,DerivativePositionValue Position);
internal sealed record JointDerivativeDefinition(string Id,string Formula,ImmutableArray<string> Axes,ImmutableArray<ScenarioFactorUnit> Units,FiniteDifferenceTolerance Tolerance);
internal sealed record JointDerivativeValue(JointDerivativeDefinition Definition,ImmutableArray<JointDerivativeBook> Totals,ImmutableArray<JointDerivativePosition> Positions);
internal sealed record JointPartition(PortfolioValuation.MarketPartition Market,ConnectedScenarioRiskRun Run,ImmutableArray<ConnectedDerivativeResult> Derivatives,ImmutableArray<string> ApplicableAxes);
internal sealed record PortfolioJointRun(ImmutableArray<JointPartition> Partitions,ImmutableArray<PortfolioTotal> BaseTotals,
    ImmutableArray<JointSampleValue> Samples,ImmutableArray<JointDerivativeValue> Derivatives,RiskWork Work);

internal static class PortfolioJointCalculation
{
    internal const long MaximumOptionTreeNodes=100_000_000;
    internal static void RequireWork(PortfolioValuation.Prepared portfolio,PortfolioJointRisk.Resolved joint,RiskDetail detail)
    {
        RiskValuationAdmission.Require([RiskValuationAdmission.Work(portfolio,[..portfolio.Markets.Select(_=>1+joint.ChildCount)],detail)],
            joint.Factors.DistinctBy(a=>a.Id).Count()+joint.VolatilityFactorCount);
    }
    internal static ScenarioFactorUnit AxisUnit(PortfolioJointRisk.Axis axis)=>axis.VolatilityBump is {} vb
        ?(vb.Basis==ConnectedVolatilityBump.ModelParameterBasis
            ?vb.ParameterSpec!.FactorUnit
            :vb.Basis==VolSurfaceShockDefault.Relative
                ?ScenarioFactorUnit.RelativeVolatility
                :ScenarioFactorUnit.AnnualizedVolatility)
        :ScenarioFactorUnit.ForPrice(axis.Bump!.Axis.Unit);

    internal static PortfolioJointRun Calculate(PortfolioValuation.Prepared portfolio,PortfolioJointRisk.Resolved joint,
        ImmutableArray<PortfolioCurveShift> stress,RiskDetail detail,CancellationToken ct,string? statisticalMethod=null,
        ImmutableArray<PortfolioVolSurfaceShift> volStress=default)
    {
        RequireWork(portfolio,joint,detail);ct.ThrowIfCancellationRequested();
        if(!joint.Scenarios)RiskEngine.RequireStaticDerivatives(portfolio.Markets.SelectMany(m=>m.Connected.UnitContracts));
        var partitions=ImmutableArray.CreateBuilder<JointPartition>();
        foreach(var market in portfolio.Markets)
        {
            var parent=market.Connected;
            foreach(var layer in stress)
                if(CurveRiskAxes.InMarket(layer.Axis,market,ct) is {} axis)
                    parent=RiskEngine.WithShifts(parent,[new(axis.Coordinate,axis.Target,axis.Unit,layer.Size,CurveShift.ParentAdditive)],ct);
            if(!volStress.IsDefaultOrEmpty)
                foreach(var layer in volStress)
                    if(PortfolioJointRisk.VolatilityApplies(parent,market.Snapshot.Definitions.RevisionId,layer.Target))
                        parent=RiskEngine.WithLayer(parent,[],null,[layer.ToShift()],ct);
            if(joint.Scenarios)
            {
                var volatilityIds=parent.UnitContracts.SelectMany(c=>c.Volatility).Select(v=>v.Id).ToHashSet();
                var localSamples=joint.Samples.Select(s=>
                {
                    var shifts=s.Shifts.Select(x=>CurveRiskAxes.InMarket(x.Axis,market,ct) is {} axis?
                        new CurveShift(axis.Coordinate,axis.Target,axis.Unit,x.Size,CurveShift.ParentAdditive):null).OfType<CurveShift>().ToImmutableArray();
                    var volatility=ImmutableArray.CreateBuilder<VolatilityShift>();
                    volatility.AddRange(s.Volatility.Where(v=>volatilityIds.Contains(v.InputId)));
                    foreach(var sv in s.SurfaceVolatility)
                        if(PortfolioJointRisk.VolatilityApplies(parent,market.Snapshot.Definitions.RevisionId,sv.Target))
                            volatility.Add(sv.ToShift());
                    var volArray=volatility.ToImmutable();
                    return new ConnectedRiskScenario(s.Id,s.Label,shifts){Volatility=volArray,Unchanged=shifts.IsEmpty&&volArray.IsEmpty};
                }).ToImmutableArray();
                var set=joint.Request.Scenarios!;
                var scenarioSet=new ConnectedRiskScenarioSet(set.Id,set.Version,set.Convention,localSamples);
                var run=statisticalMethod switch{
                    HistoricalRiskPolicy.Version1=>RiskEngine.CalculateHistoricalScenarios(parent,scenarioSet,portfolio.Policy.RiskNumericalPolicy,ct,detail),
                    MonteCarloRiskPolicy.Version1=>RiskEngine.CalculateMonteCarloScenarios(parent,scenarioSet,portfolio.Policy.RiskNumericalPolicy,ct,detail),
                    null=>RiskEngine.CalculateScenarios(parent,scenarioSet,portfolio.Policy.RiskNumericalPolicy,ct,detail),
                    _=>throw new MarketDataException("risk_scenarios","Unsupported statistical scenario method.")};
                partitions.Add(new(market,run,[],[]));
            }
            else
            {
                var localAxes=ImmutableArray.CreateBuilder<ConnectedSensitivityAxis>();
                foreach(var a in joint.Axes)
                {
                    if(a.VolatilityBump is {} vb)
                    {
                        if(!PortfolioJointRisk.VolatilityApplies(parent,market.Snapshot.Definitions.RevisionId,vb.Target))continue;
                        SensitivityInput input=vb.Basis==ConnectedVolatilityBump.ModelParameterBasis
                            ?new ModelParameterVolatilitySensitivityInput(vb.Target.SurfaceRevisionId,vb.Target.Model,vb.Parameter!,vb.Size,ModelParameterVolatilitySensitivityInput.Convention){Slice=vb.Target.Slice}
                            :new ParallelVolatilitySensitivityInput(vb.Target.SurfaceRevisionId,vb.Size,vb.Basis,ParallelVolatilitySensitivityInput.Convention){Slice=vb.Target.Slice,BucketMonth=vb.Target.BucketMonth};
                        localAxes.Add(new(a.Id,input,a.DeltaTolerance,a.GammaTolerance));
                    }
                    else if(CurveRiskAxes.InMarket(a.Bump!.Axis,market,ct) is {} axis)
                    {
                        localAxes.Add(new(a.Id,new PriceSensitivityInput(new(axis.Coordinate,axis.Target,axis.Unit,a.Bump.Size,ConnectedRiskBump.Convention)),a.DeltaTolerance,a.GammaTolerance));
                    }
                }
                var axes=localAxes.ToImmutable();
                var ids=axes.Select(a=>a.Id).ToHashSet(StringComparer.Ordinal);
                if(axes.IsEmpty)
                {
                    var run=RiskEngine.CalculateScenarios(parent,new("unaffected_partition","1",ConnectedRiskScenarioSet.Independent,
                        [new("unchanged","No selected axis in this market",[]){Unchanged=true}]),portfolio.Policy.RiskNumericalPolicy,ct,detail);
                    partitions.Add(new(market,run,[],[]));
                }
                else
                {
                    var request=new ConnectedFiniteDifferenceRequest(joint.Request.Derivatives!.Convention,axes,
                        [..joint.Mixed.Where(p=>ids.Contains(p.FirstAxis)&&ids.Contains(p.SecondAxis))]);
                    var run=RiskEngine.CalculateFiniteDifferences(parent,request,portfolio.Policy.RiskNumericalPolicy,ct,detail);
                    partitions.Add(new(market,run.Repricing,run.Derivatives,[..axes.Select(a=>a.Id)]));
                }
            }
        }
        var parts=partitions.ToImmutable();
        var bases=parts.SelectMany(p=>p.Run.Groups.SelectMany((g,n)=>g.Values.Select(v=>new PortfolioTotal(p.Market.Measures[n],v.BookId,v.Value){UnassessedDays=v.UnassessedDays})))
            .GroupBy(v=>(v.Measure,v.BookId,v.Value.Currency)).Select(g=>new PortfolioTotal(g.Key.Measure,g.Key.BookId,g.Select(v=>v.Value).Aggregate((a,b)=>a.Add(b))){UnassessedDays=g.Sum(v=>v.UnassessedDays)}).ToImmutableArray();
        var samples=joint.Samples.Select((sample,index)=>
        {
            var totals=parts.SelectMany(p=>p.Run.Scenarios[index].Groups.SelectMany(g=>g.Totals.Select(v=>new JointBookValue(p.Market.Measures[g.Group],v.BookId,v.Values,v.BaseUnassessedDays,v.UnassessedDays))))
                .GroupBy(v=>(v.Measure,v.BookId,v.Values.Base.Currency)).Select(g=>new JointBookValue(g.Key.Measure,g.Key.BookId,g.Select(v=>v.Values).Aggregate(Add),g.Sum(v=>v.BaseUnassessedDays),g.Sum(v=>v.UnassessedDays))).ToImmutableArray();
            var positions=parts.SelectMany(p=>p.Run.Scenarios[index].Groups.SelectMany(g=>g.Positions.Select(v=>new JointPositionValue(p.Market.Measures[g.Group],v)))).ToImmutableArray();
            return new JointSampleValue(sample.Id,sample.Label,totals,positions);
        }).ToImmutableArray();
        var definitions=ImmutableArray.CreateBuilder<JointDerivativeDefinition>();
        foreach(var axis in joint.Axes)
        {
            var unit=AxisUnit(axis);
            definitions.Add(new(axis.Id,RiskEngine.CentralDelta,[axis.Id],[unit],axis.DeltaTolerance));
            definitions.Add(new(axis.Id,RiskEngine.CentralGamma,[axis.Id],[unit,unit],axis.GammaTolerance));
        }
        var byId=joint.Axes.ToDictionary(a=>a.Id,StringComparer.Ordinal);
        definitions.AddRange(joint.Mixed.Select(p=>new JointDerivativeDefinition(p.Id,RiskEngine.CentralMixedGamma,[p.FirstAxis,p.SecondAxis],
            [AxisUnit(byId[p.FirstAxis]),AxisUnit(byId[p.SecondAxis])],p.Tolerance)));
        var derivatives=definitions.Select(definition=>
        {
            var books=new List<JointDerivativeBook>();var positions=ImmutableArray.CreateBuilder<JointDerivativePosition>();
            foreach(var part in parts)
            {
                var local=part.Derivatives.SingleOrDefault(d=>d.Id==definition.Id&&d.Formula==definition.Formula);
                foreach(var (group,index) in part.Run.Groups.Select((g,n)=>(g,n)))
                {
                    var values=local?.Groups.Single(g=>g.Group==index);
                    foreach(var book in group.Values)
                        books.Add(new(part.Market.Measures[index],book.BookId,values?.Totals.Single(v=>v.BookId==book.BookId&&v.Estimate.Nominal.Currency==book.Value.Currency).Estimate??Zero(book.Value)));
                    foreach(var position in group.Positions)
                    {
                        var value=values?.Positions.Single(v=>v.Owner==position.Owner&&v.BindingId==position.BindingId).Estimate??Zero(position.Value);
                        positions.Add(new(part.Market.Measures[index],new(position.TradeId,position.BindingId,position.BookId,position.ValuationId,value){Owner=position.Owner}));
                    }
                }
            }
            var totals=books.GroupBy(v=>(v.Measure,v.BookId,v.Estimate.Nominal.Currency))
                .Select(g=>new JointDerivativeBook(g.Key.Measure,g.Key.BookId,PortfolioJointRisk.SumEstimates(g.Select(v=>v.Estimate),definition.Tolerance))).ToImmutableArray();
            return new JointDerivativeValue(definition,totals,positions.ToImmutable());
        }).ToImmutableArray();
        ct.ThrowIfCancellationRequested();
        return new(parts,bases,samples,derivatives,PortfolioValuation.CombineWork(portfolio,parts.Select(p=>PortfolioValuation.Work(p.Run.Work,p.Run.GraphWork)),1+joint.ChildCount));
    }
    private static ExactScenarioValues Add(ExactScenarioValues a,ExactScenarioValues b)=>new(a.Base.Add(b.Base),a.Value.Add(b.Value),a.Pnl.Add(b.Pnl),a.Loss.Add(b.Loss));
    private static ExactFiniteDifferenceEstimate Zero(ExactMoney basis)
    {var zero=basis.Subtract(basis);return new(zero,zero,zero,true);}
}
