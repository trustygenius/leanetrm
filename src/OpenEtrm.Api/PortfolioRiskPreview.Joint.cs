using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

public sealed partial class PortfolioRiskPreview
{
    private sealed record JointSurfaceVolatilityShiftReport(VolSurfaceShockTargetRequest Target,string Size,string Convention,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Parameter,
        string Label,string ScopeLabel,string UnitLabel,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ModelParameterLabel);

    private sealed record JointSampleReport(string Id,string Label,IEnumerable<object> Shifts,IEnumerable<object> Totals,IEnumerable<object> Positions,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<PortfolioVolatilityShiftRequest> Volatility,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<JointSurfaceVolatilityShiftReport> SurfaceVolatility=default);

    private static string FactorUnitLabel(ImmutableArray<PreviewData> markets,ScenarioFactorUnit unit)=>unit.Price is {} price
        ?Unit(markets,price)
        :unit.Dimension switch
        {
            "annualized_decimal_volatility"=>"annualized vol",
            "relative_annualized_volatility"=>"relative vol",
            "annualized_decimal_volatility_per_log_moneyness"=>"vol / ln(K/F)",
            "annualized_decimal_volatility_per_log_moneyness_sq"=>"vol / (ln(K/F))²",
            "total_variance"=>"total variance",
            "total_variance_per_log_moneyness"=>"total var / ln(K/F)",
            "dimensionless_skew_rotation"=>"skew rotation (rho)",
            "log_moneyness"=>"ln(K/F)",
            _=>unit.Dimension
        };

    private static object CalculateJoint(Prepared prepared,CancellationToken ct)
    {
        var request=prepared.Joint!;var before=prepared.Portfolio.Options?.TreePrices??0;
        var run=PortfolioJointCalculation.Calculate(prepared.Portfolio,request,prepared.Stress,prepared.Detail,ct,volStress:prepared.VolatilityStress);
        var markets=prepared.Portfolio.Markets.Select(m=>m.Data).ToImmutableArray();
        var contracts=PortfolioValuation.ModelContracts(run.Partitions.SelectMany(p=>p.Run.Groups).SelectMany(g=>g.Contracts));
        var evidence=prepared.Portfolio.Positions.ToDictionary(p=>(p.Owner,p.BindingId));
        var coverage=run.Partitions.SelectMany(part=>part.Run.Groups).SelectMany(group=>group.Positions)
            .ToDictionary(position=>(position.Owner,position.BindingId),position=>position.UnassessedDays);
        string Book(Guid id)=>prepared.Books.Single(b=>b.Id("id")==id).Text("name");
        var bookCoverage=run.BaseTotals.ToDictionary(total=>(total.Measure,total.BookId,total.Value.Currency),total=>total.UnassessedDays);
        object BookTotal(string measure,Guid book,ReferenceKey currency,object values,int? baseDays=null,int? shockedDays=null)
        {
            var baseCount=baseDays??bookCoverage[(measure,book,currency)];
            var count=shockedDays??baseCount;
            return new{measure,measureLabel=MeasureLabel(measure),bookId=book,book=Book(book),baseUnassessedDays=baseCount,unassessedDays=count,incomplete=baseCount!=0||count!=0,values};
        }
        object Value(ExactScenarioValues value)=>new{ @base=value.Base.ToExactString(),value=value.Value.ToExactString(),pnl=value.Pnl.ToExactString(),loss=value.Loss.ToExactString(),
            currency=Currency(markets,value.Base.Currency),currencyReference=value.Base.Currency,
            display=new{@base=Displayed(value.Base),value=Displayed(value.Value),pnl=Displayed(value.Pnl),loss=Displayed(value.Loss)}};
        string DerivativeUnit(ReferenceKey currency,ImmutableArray<ScenarioFactorUnit> units)=>
            $"{Currency(markets,currency)} / ({string.Join(" × ",units.Select(u=>$"({FactorUnitLabel(markets,u)})"))})";
        object Estimate(ExactFiniteDifferenceEstimate value,JointDerivativeDefinition definition)=>new{
            half=value.Half.ToExactString(),nominal=value.Nominal.ToExactString(),@double=value.Double.ToExactString(),value.Stable,
            currency=Currency(markets,value.Nominal.Currency),currencyReference=value.Nominal.Currency,unit=DerivativeUnit(value.Nominal.Currency,definition.Units),
            tolerance=new{absolute=definition.Tolerance.Absolute.ToString(),relative=definition.Tolerance.Relative.ToString()},
            display=new{half=Displayed(value.Half),nominal=Displayed(value.Nominal),@double=Displayed(value.Double)}};
        object Position(AccountingOwnerKey owner,Guid binding,Guid book,string measure,object values)
        {
            var p=evidence[(owner,binding)];
            var unknown=coverage[(owner,binding)];
            return new{unassessedDays=unknown,incomplete=unknown!=0,owner,tradeId=owner.TradeId,bindingId=binding,bookId=book,book=Book(book),p.ValuationId,p.TradeReference,p.InstrumentReference,p.InstrumentType,
                measure,measureLabel=MeasureLabel(measure),values};
        }
        object ScenarioPosition(JointPositionValue holding)
        {
            var p=holding.Position;
            var position=Position(p.Owner,p.BindingId,p.BookId,holding.Measure,Value(p.Values));
            if(p.Groups.IsEmpty&&p.QuantitySwing is null&&!p.Incomplete)return position;
            var row=JsonSerializer.SerializeToNode(position,RiskJobs.Json)!.AsObject();
            row["baseUnassessedDays"]=p.BaseUnassessedDays;
            row["unassessedDays"]=p.UnassessedDays;
            row["incomplete"]=p.Incomplete;
            row["baseMissingAssessments"]=JsonSerializer.SerializeToNode(p.BaseMissingAssessments,RiskJobs.Json);
            row["missingAssessments"]=JsonSerializer.SerializeToNode(p.MissingAssessments,RiskJobs.Json);
            if(p.QuantitySwing is {} swing)row["swingRights"]=JsonSerializer.SerializeToNode(new{@base=new[]{SwingRightReport.FromValue(p.BaseQuantitySwing!)},
                value=new[]{SwingRightReport.FromValue(swing)}},RiskJobs.Json);
            if(!p.Groups.IsEmpty)row["groups"]=JsonSerializer.SerializeToNode(new{@base=p.BaseGroups.Select(ExerciseGroupReport.FromValue),
                value=p.Groups.Select(ExerciseGroupReport.FromValue)},RiskJobs.Json);
            return row;
        }
        JointSurfaceVolatilityShiftReport SurfaceVolatilityShift(PortfolioVolSurfaceShift sv)
        {
            var curveName=sv.Target.IsCurveVol?CurveName(markets,sv.Target.DefinitionRevisionId,sv.Target.Curve!):null;
            var productName=sv.Target.IsCurveVol?(string?)null:OptionProductName(markets,sv.Target.Product!);
            var baseLabel=sv.Target.IsCurveVol
                ?(curveName==sv.Target.Curve?curveName!:$"{curveName} ({sv.Target.Curve})")
                :$"{productName} ({sv.Target.Product!.Code})";
            var label=sv.Target.BucketMonth is {} bm?$"{baseLabel} — {bm.ToString("MMM yyyy",CultureInfo.InvariantCulture)}"
                :sv.Target.Slice is {} sl?$"{baseLabel} — {SliceLabel(sl)}"
                :baseLabel;
            var scopeLabel=sv.Target.IsCurveVol
                ?(sv.Target.BucketMonth is not null?"Curve volatility bucket":"Curve volatility term structure")
                :(sv.Target.Slice is not null?"Volatility surface slice":"Volatility surface");
            var spec=sv.Parameter is not null&&!sv.Target.IsCurveVol?VolModels.Require(sv.Target.Model).RequireParameter(sv.Parameter):null;
            var unitLabel=spec is not null?spec.Label
                :sv.Convention==VolatilityShift.ParentMultiplicative?"Relative volatility"
                :"Annualized volatility";
            return new(sv.Target.Request,sv.Size.ToString(),sv.Convention,sv.Parameter,label,scopeLabel,unitLabel,spec?.Label);
        }
        JointSampleReport Sample(JointSampleValue sample)
        {
            var selected=request.Samples.Single(s=>s.Id==sample.Id);
            return new(sample.Id,sample.Label,selected.Shifts.Select(x=>new{factor=Factor(markets,x.Axis),size=x.Size.ToString()}),
                sample.Totals.Select(v=>BookTotal(v.Measure,v.BookId,v.Values.Base.Currency,Value(v.Values),v.BaseUnassessedDays,v.UnassessedDays)),
                sample.Positions.Select(ScenarioPosition),
                selected.Volatility.IsEmpty?default:[..selected.Volatility.Select(v=>new PortfolioVolatilityShiftRequest(v.InputId,v.Size.ToString(),v.Convention))],
                selected.SurfaceVolatility.IsEmpty?default:[..selected.SurfaceVolatility.Select(SurfaceVolatilityShift)]);
        }
        var connected=run.Partitions.Select(p=>new PortfolioConnectedScenario(p.Market.Snapshot.Definitions,p.Run.BaseScenario.ManifestId,p.Run.BaseScenario.Id,
            p.Run.BaseScenario.ParentId,p.Run.BaseScenario.Depth,p.Run.GraphWork,p.Market.Preparation)).ToImmutableArray();
        var dynamics=ResultVolatilityDynamics(prepared.Request,prepared.Portfolio);
        var axesById=request.Axes.ToDictionary(a=>a.Id,StringComparer.Ordinal);
        (string? Measure,string Label) DerivativeMeasure(JointDerivativeDefinition def)
        {
            if(def.Formula==RiskEngine.CentralMixedGamma)
            {
                var first=axesById[def.Axes[0]];var second=axesById[def.Axes[1]];
                if(first.IsVolatility&&second.IsVolatility)return("cross_volga","Cross-volga");
                if(first.IsVolatility||second.IsVolatility)return("vanna","Vanna");
                return(dynamics is null?null:VolSurfaceDynamics.MixedGammaMeasure(dynamics),"Cross-gamma");
            }
            var axis=axesById[def.Axes[0]];
            if(axis.VolatilityBump is {} vb)
            {
                if(def.Formula==RiskEngine.CentralDelta)
                    return(vb.Measure,vb.ParameterSpec?.MeasureLabel??(vb.Basis==VolSurfaceShockDefault.Relative?"Relative vega":"Vega"));
                if(def.Formula==RiskEngine.CentralGamma)
                    return(vb.ParameterSpec is {} spec?$"{spec.Measure}_convexity":vb.Basis==VolSurfaceShockDefault.Relative?"relative_volga":"volga",
                        vb.ParameterSpec is {} ps?$"{ps.MeasureLabel} convexity":vb.Basis==VolSurfaceShockDefault.Relative?"Relative volga":"Volga");
            }
            return def.Formula switch
            {
                RiskEngine.CentralDelta=>(dynamics is null?null:VolSurfaceDynamics.DeltaMeasure(dynamics),"Delta"),
                RiskEngine.CentralGamma=>(dynamics is null?null:VolSurfaceDynamics.GammaMeasure(dynamics),"Gamma"),
                _=>((string?)null,def.Formula)
            };
        }
        object AxisReport(PortfolioJointRisk.Axis a)
        {
            if(a.VolatilityBump is {} vb)
            {
                var curveName=vb.Target.IsCurveVol?CurveName(markets,vb.Target.DefinitionRevisionId,vb.Target.Curve!):null;
                var productName=vb.Target.IsCurveVol?(string?)null:OptionProductName(markets,vb.Target.Product!);
                var baseLabel=vb.Target.IsCurveVol
                    ?(curveName==vb.Target.Curve?curveName!:$"{curveName} ({vb.Target.Curve})")
                    :$"{productName} ({vb.Target.Product!.Code})";
                var label=vb.Target.BucketMonth is {} bm?$"{baseLabel} — {bm.ToString("MMM yyyy",CultureInfo.InvariantCulture)}"
                    :vb.Target.Slice is {} sl?$"{baseLabel} — {SliceLabel(sl)}"
                    :baseLabel;
                return new
                {
                    a.Id,
                    kind="volatility",
                    volatilityFactor=new
                    {
                        id=vb.Id,
                        kind=vb.Target.IsCurveVol?PortfolioVolSurfaceTarget.CurveVolKind:"listed_surface",
                        label,
                        target=vb.Target.Request,
                        curveCode=vb.Target.Curve,
                        curveName,
                        bucketMonth=vb.Target.BucketMonth?.ToString("yyyy-MM",CultureInfo.InvariantCulture),
                        productCode=vb.Target.IsCurveVol?(string?)null:vb.Target.Product!.Code,
                        productName,
                        basis=vb.Basis,
                        bumpConvention=vb.Convention,
                        modelParameter=vb.Parameter,
                        modelParameterLabel=vb.ParameterSpec?.Label
                    },
                    bump=vb.Size.ToString()
                };
            }
            return new{a.Id,kind="price",factor=Factor(markets,a.Bump!.Axis),bump=a.Bump.Size.ToString()};
        }
        return new{unassessedDays=run.BaseTotals.Sum(total=>total.UnassessedDays),incomplete=run.BaseTotals.Any(total=>total.Incomplete),detail=prepared.Detail.ToString(),tradeIds=prepared.Request.TradeIds,convention=Convention,numericalPolicy=RiskEngine.ExactNumericalPolicy,
            engineVersion=RiskJobs.EngineVersion,displayPolicy=new{implementation="risk_decimal_display_v1",decimalPlaces=12,tieRule="to_even"},
            run.Work,snapshotId=prepared.Portfolio.SnapshotId,connectedScenarios=connected,scenario=Scenario(prepared),heldInstruments=prepared.Portfolio.Positions.Select(p=>p.InstrumentId).Distinct().Count(),
            excludedPositions=prepared.Portfolio.Excluded,scenarioPolicy=prepared.Portfolio.Options is null?null:prepared.Portfolio.Policy.FuturesOptions!.ScenarioPolicy,
            volatilityDynamics=dynamics,
            deltaMeasure=dynamics is null?null:VolSurfaceDynamics.DeltaMeasure(dynamics),
            gammaMeasure=dynamics is null?null:VolSurfaceDynamics.GammaMeasure(dynamics),
            mixedGammaMeasure=dynamics is null?null:VolSurfaceDynamics.MixedGammaMeasure(dynamics),
            optionCalibrations=prepared.Portfolio.OptionCalibrations,
            optionWork=prepared.Portfolio.OptionWork is {} work?work with{ScenarioTreePrices=prepared.Portfolio.Options!.TreePrices-before}:null,
            fallbackPositions=prepared.Portfolio.OptionModes.Values.Count(ImpliedVolatility.IsFallback),
            projectionPolicies=ProjectionPolicyReceipts.For(contracts),ppaMeasures=run.Partitions.SelectMany(p=>p.Run.Groups.Where((g,n)=>p.Market.Measures[n]==PortfolioValuation.PpaMeasure).SelectMany(g=>g.Measures)),
            inputs=new{pricingPolicy=prepared.Portfolio.Policy,ppaReceipts=prepared.Portfolio.IntervalReceipts.Select(r=>r.ApiProjection),
                markets=prepared.Portfolio.Markets.Select(m=>new{definitions=m.Snapshot.Definitions,snapshotId=m.Snapshot.Id,m.Snapshot.ValuationAt,m.Snapshot.MarketCutoff,
                    curveNumericalPolicy=CurveModel.NumericalPolicy,selectionPolicy=m.Snapshot.SelectionPolicy.ToString(),observations=m.Snapshot.Selections.Select(s=>new{s.Input,s.Observation.Key,
                        s.Observation.Series,s.Observation.Source,role=s.Observation.Role.ToString(),state=s.Observation.State.ToString(),s.Observation.ObservedAt,value=s.Observation.Value.ToString()})}),
                positions=prepared.Portfolio.Positions,discountInputs=DiscountEvidenceProjection.Create(prepared.Portfolio.DiscountInputs.AddRange(prepared.Portfolio.IntervalDiscountInputs),"risk_discount_evidence"),
                instantDiscountInputs=DiscountEvidenceProjection.CreateInstant(prepared.Portfolio.InstantDiscountInputs,"risk_discount_evidence"),
                connectedMarkets=prepared.Portfolio.ConnectedMarkets},
            modelContracts=contracts.Select(c=>new{c.Id,c.ModelVersion,c.Dependencies,c.Quantity,c.Currency,c.ScheduleIdentity,c.SettlementProjections}),
            joint=new{kind=request.Scenarios?"scenarios":"derivatives",request=request.Request,
                baseTotals=run.BaseTotals.Select(v=>new{v.UnassessedDays,v.Incomplete,v.Measure,measureLabel=MeasureLabel(v.Measure),v.BookId,book=Book(v.BookId),value=v.Value.ToExactString(),display=Displayed(v.Value),
                    currency=Currency(markets,v.Value.Currency),currencyReference=v.Value.Currency}),
                axes=request.Axes.Select(AxisReport),
                samples=run.Samples.Select(Sample),
                derivatives=run.Derivatives.Select(d=>
                {
                    var (measure,measureLabel)=DerivativeMeasure(d.Definition);
                    return new{d.Definition.Id,d.Definition.Formula,measure,measureLabel,d.Definition.Axes,
                        factorUnits=d.Definition.Units.Select(u=>(object)(u.Price is {} p
                            ?new{unit=Unit(markets,p),priceUnit=PriceUnitReference(p)}
                            :new{unit=FactorUnitLabel(markets,u),dimension=u.Dimension})),
                        totals=d.Totals.Select(v=>BookTotal(v.Measure,v.BookId,v.Estimate.Nominal.Currency,Estimate(v.Estimate,d.Definition))),
                        positions=d.Positions.Select(v=>Position(v.Position.Owner,v.Position.BindingId,v.Position.BookId,v.Measure,Estimate(v.Position.Estimate,d.Definition)))};
                }),
                partitions=run.Partitions.Select(p=>new{definitions=p.Market.Snapshot.Definitions,p.Run.BaseScenario,p.Run.BaseLayers,p.ApplicableAxes,p.Run.Work,p.Run.GraphWork,
                    samples=p.Run.Scenarios.Select((s,n)=>new{s.Id,unchanged=p.Run.Set.Scenarios[n].Unchanged,s.Scenario,s.GraphWork})})}};
    }
}
