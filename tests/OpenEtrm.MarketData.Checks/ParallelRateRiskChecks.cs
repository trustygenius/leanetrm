using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

internal static class ParallelRateRiskChecks
{
    internal static void Run()
    {
        var f=new Fixture();var original=f.Snapshot();
        var observation=new MarketObservation(new(f.Revision.CatalogId,Guid.NewGuid()),new(f.Revision,Guid.NewGuid()),f.R("source"),
            ObservationRole.Parameter,PublicationState.Final,original.ValuationAt,N("0.25"));
        var source=original with{Selections=[..original.Selections,new(new(observation.Series,InputUse.Variable),observation)]};
        var currency=f.R("currency");var curve=f.C("rates");var due=source.ValuationAt.AddDays(365);
        var day=DateOnly.FromDateTime(source.ValuationAt.UtcDateTime);
        var definition=new RateDiscountDefinition(Guid.NewGuid(),curve,currency,observation.Source,day,day.AddDays(365),
            RateConventionSet.Parse("actual_365_fixed","simple","linear_zero","flat_zero","decimal_per_year"),RateCurveMath.Policy,[new(day.AddDays(365),observation)]);
        var payment=new SidePaymentKey(Guid.NewGuid(),0,due,currency);
        var factor=new SidePaymentFactor(payment,N("0.8"),source,DiscountFactorSource.CurrencyDefault){RateDefinition=definition};
        var provider=new Frozen(factor);
        var shifted=new ParallelRateDiscounting(provider,[new(curve,N("0.25"),ParallelRateShift.Convention)]);
        var up=shifted.Resolve([payment],source).Single();
        // One-year simple discount: 1/(1 + .25 + .25), rounded once to 18 places.
        if(up.DiscountFactor!=N("0.666666666666666667"))throw new Exception("Parallel rates did not rebuild the discount factor.");
        if(up.RateDefinition!.Pillars.Single().Observation!=observation||factor.DiscountFactor!=N("0.8"))
            throw new Exception("Rate shocks mutated the observed source or parent factor.");
        var other=new ParallelRateDiscounting(provider,[new(f.C("other_rates"),N("0.25"),ParallelRateShift.Convention)]);
        if(other.Resolve([payment],source).Single()!=factor)throw new Exception("An unrelated curve received a rate shock.");
        Reject(()=>new ParallelRateDiscounting(provider,[new(curve,N("-1.25"),ParallelRateShift.Convention)]).Resolve([payment],source));
        Reject(()=>new ParallelRateDiscounting(provider,[new(curve,N("0.01"),"key_rate")]).Resolve([payment],source));
        Reject(()=>new ParallelRateDiscounting(provider,[new(curve,N("0.01"),ParallelRateShift.Convention),new(curve,N("0.02"),ParallelRateShift.Convention)]));
        ConnectedCash();
        ConnectedCash("due");
        ConnectedCash("paid");
        ParallelMovement();
        // A scope whose payment inputs cannot be established states no discount timing. It is not read as having none.
        var undeclared=new JointScenarioRiskChecks.Fixture((x,_)=>x).Prepared;
        try{RiskEngine.WithParallelRateInputs(undeclared);throw new Exception("The specimen must have no complete payment declaration.");}
        catch(MarketDataException e)when(e.Code=="risk_rate_inputs"){}
        if(RiskEngine.DiscountTiming(undeclared,0,0)!=ValuationDiscountTiming.Unstated)
            throw new Exception("A scope with no complete payment declaration must leave its discount timing unstated.");
        Console.WriteLine("PASS parallel annual-rate shocks: independent simple-discount oracle, original observations, owner isolation, invalid-domain refusal and no discount timing without a complete payment declaration");
    }
    private static void ConnectedCash(string endpoint="future")
    {
        var seed=new JointScenarioRiskChecks.Fixture((x,_)=>x);
        var original=seed.Prepared.Valuation.Snapshot;var graph=seed.Prepared.Scenario;
        var currency=seed.Unit.Currency;var curve=new CurveKey(original.Definitions,"cash_yield");
        var observed=new MarketObservation(new(original.Definitions.CatalogId,Guid.NewGuid()),new(original.Definitions,Guid.NewGuid()),
            new(currency.Revision,"source"),ObservationRole.Parameter,PublicationState.Final,original.ValuationAt,N("0.25"));
        var source=(original with{Selections=original.Selections.Add(new(new(observed.Series,InputUse.Variable),observed))})
            .WithKnowledge(graph.Plan.Context.ContextId,graph.Plan.Context.KnownAt);
        CashPaymentInstrument cash=endpoint=="future"?new TimedCashPayment(currency,source.ValuationAt.AddDays(365)):
            new CashPayment(currency,PaymentDatePolicy.Date(source.ValuationAt).AddDays(endpoint=="paid"?365:0));
        var book=Guid.NewGuid();
        var owners=Enumerable.Range(0,2).Select(_=>new AccountingPositionKey(new AccountingOwnerKey(AccountingOwnerKind.NativeHolding,Guid.NewGuid()),Guid.NewGuid(),book)).ToArray();
        var states=owners.Select(o=>new RecordedCashValuation(o,cash,new(N("62.5"),currency),endpoint=="paid"?
            [new(Guid.NewGuid(),1,o,source.ValuationAt,source.Knowledge!.KnownAt,ExactMoney.Parse("62.5",currency),AccountingFlowKind.EconomicCash)]:[],RecordedCashValuation.Policy,
            source.Knowledge!.ContextId,source.Knowledge.KnownAt)).ToArray();
        var positions=owners.Select((o,i)=>new RiskPosition(o.Owner,o.BindingId,book,cash.Id,states[i].Quantity,
            new(new Money(default,currency),currency),new(default,currency))).ToImmutableArray();
        var setup=new ValuationSetup(ValuationMeasure.PresentValue,ImmutableDictionary<Guid,FuturesMarketBinding>.Empty,new CashCurve(curve,source,observed)){
            BindingStates=states.ToImmutableDictionary(s=>new MeasureBinding(s.Owner,s.BindingId),s=>(IBindingValuationState)s)};
        var prepared=RiskEngine.PrepareConnected(ConnectedValuation.Prepare(graph,source),ImmutableDictionary<CurveRequest,CurvePointKey>.Empty,[new ValuationPortfolio([cash],positions,setup)]);
        Reject(()=>RiskEngine.CalculateScenarios(prepared,new("rates","v1",ConnectedRiskScenarioSet.Independent,
            [new("up","Parallel up",[]){Rates=[new(curve,N("0.001"),ParallelRateShift.Convention)]}]),RiskEngine.ExactNumericalPolicy));
        prepared=RiskEngine.WithParallelRateInputs(prepared);
        if(endpoint!="future")
        {
            if(!RiskEngine.RateInputs(prepared).IsEmpty)throw new Exception("Due or fully paid dated cash has no discount-rate exposure.");
            return;
        }
        var axis=new ParallelRateSensitivityInput(curve,N("0.001"),ParallelRateShift.Convention);
        var result=RiskEngine.CalculateFiniteDifferences(prepared,new(ConnectedFiniteDifferenceRequest.HalfNominalDouble,
            [new("rho",axis,new(N("0.000001"),N("0.001")),new(N("0.000001"),N("0.001")))],[]),RiskEngine.ExactNumericalPolicy,detail:RiskDetail.Holdings);
        var delta=result.Derivatives.Single(d=>d.Formula==RiskEngine.CentralDelta).Groups.Single().Totals.Single().Estimate;
        // Independent central difference of 125/(1+r), with h=.001. One basis point is .0001.
        var expected=-125m/(1.25m*1.25m-0.001m*0.001m)*0.0001m;
        var actual=decimal.Parse(delta.Nominal.Scale(N("0.0001")).Format(new(18,CashTieRule.ToEven,false,true)),System.Globalization.CultureInfo.InvariantCulture);
        if(Math.Abs(actual-expected)>0.000000000001m||!delta.Stable)throw new Exception($"Incorrect rho: {actual} instead of {expected}");
        if(result.Repricing.Scenarios.Any(s=>s.Groups.Single().UnitPricerCalls!=1))throw new Exception("Shared rate inputs must reprice one shared unit per scenario.");
        var capture=PnlGreekRun.Capture(prepared,result);
        var opening=capture.OpeningPoint([],PnlAccountingCoverage.Complete);
        var closing=opening with{ContextId=Guid.NewGuid(),SnapshotId=Guid.NewGuid(),At=opening.At.AddDays(1),KnownAt=opening.KnownAt.AddDays(1),
            Positions=[..opening.Positions.Select(p=>p with{RemainingValue=p.RemainingValue.Subtract(ExactMoney.Parse("1",currency))})]};
        var accounting=TradingPnlAccounting.Compare(opening,closing,TradingPnlAccounting.Version1);
        var explained=TradingPnlAttribution.Explain(accounting,[capture],[],[],[new("rho",curve,N("0.01"),null)],TradingPnlAttribution.OpeningGreeksWithRates);
        var effect=TradingPnlAttribution.Effect(explained.Positions,RiskEngine.CentralRho);
        if(TradingPnlAttribution.RhoPerBasisPoint(explained.Positions,"rho").Amount!=delta.Nominal.Scale(RiskEngine.RateBasisPoint))
            throw new Exception("Reported portfolio rho must aggregate signed currency per positive basis point, independently of movement or numerical bump.");
        var expectedEffect=delta.Nominal.Scale(N("0.01"));
        if(effect.Amount!=expectedEffect||effect.Unavailable!=0||explained.Positions.Any(p=>p.Contributions.Length!=1))
            throw new Exception("Parallel rho must explain the annual-rate move, independently of bump size, leaving curvature in residual.");
        var unavailable=TradingPnlAttribution.Explain(accounting,[capture],[],[],[new("rho",curve,null,"nonparallel_rate_change")],TradingPnlAttribution.OpeningGreeksWithRates);
        if(TradingPnlAttribution.Effect(unavailable.Positions,RiskEngine.CentralRho) is not{Amount:null,Unavailable:2}||
            unavailable.Positions.Any(p=>p.ResidualValueMovement!=p.Accounting.ValueMovement))
            throw new Exception("A nonparallel rate move must remain unavailable and fully residual.");
    }
    private static void ParallelMovement()
    {
        var f=new Fixture();var snapshot=f.Snapshot();var curve=f.C("rho_curve");var currency=f.R("currency");
        var today=DateOnly.FromDateTime(snapshot.ValuationAt.UtcDateTime);var definitionId=Guid.NewGuid();
        var observations=Enumerable.Range(0,2).Select(i=>new MarketObservation(new(f.Revision.CatalogId,Guid.NewGuid()),
            new(f.Revision,Guid.NewGuid()),f.R("source"),ObservationRole.Parameter,PublicationState.Final,snapshot.ValuationAt,N(i==0?"2":"3"))).ToImmutableArray();
        SidePaymentFactor Point(bool closing,string second="4",bool omit=false,int version=1)
        {
            var at=snapshot.ValuationAt.AddDays(closing?1:0);var day=today.AddDays(closing?1:0);
            var obs=closing?observations.Select((o,i)=>o with{Key=new(f.Revision.CatalogId,Guid.NewGuid()),ObservedAt=at,Value=N(i==0?"3":second)}).ToImmutableArray():observations;
            var source=snapshot with{Id=Guid.NewGuid(),ValuationAt=at,MarketCutoff=at,Selections=[..obs.Take(omit?1:2).Select(o=>new SelectedObservation(new(o.Series,InputUse.Variable),o))]};
            var terms=new RateDiscountCurveTerms(definitionId,version,[..observations.Select((o,i)=>new RateDiscountTenor(o.Series,day.AddDays((i+1)*365)))]);
            return new(new(Guid.NewGuid(),0,at.AddDays(365),currency),N("1"),source,DiscountFactorSource.CurrencyDefault){
                RateDefinition=new(Guid.NewGuid(),curve,currency,f.R("source"),day,day.AddDays(365),
                    RateConventionSet.Parse("actual_365_fixed","simple","linear_zero","flat_zero","percent_per_year"),RateCurveMath.Policy,[new(day.AddDays(365),obs[0])])
                    {ParallelCurveTerms=terms}};
        }
        var open=Point(false);var parallel=TradingPnlAttribution.RateMovement("rho",curve,[open],[Point(true)]);
        if(parallel.Change!=N("0.01")||parallel.UnavailableReason is not null||parallel.Evidence.Length!=2||parallel.Evidence.Any(e=>e.Observations.Length!=2))
            throw new Exception("A 1 percentage-point move across exact rolling tenors must be .01 annual-rate change with complete evidence.");
        if(TradingPnlAttribution.RateMovement("rho",curve,[open],[Point(true,"5")]).UnavailableReason!="nonparallel_rate_change"||
            TradingPnlAttribution.RateMovement("rho",curve,[open],[Point(true,omit:true)]).UnavailableReason!="complete_rate_tenors_unavailable"||
            TradingPnlAttribution.RateMovement("rho",curve,[open],[Point(true,version:2)]).UnavailableReason!="rate_curve_definition_changed")
            throw new Exception("Nonparallel, incomplete or changed-definition rate movements must never be averaged or inferred.");
    }
    private sealed class CashCurve(CurveKey curve,MarketSnapshot snapshot,MarketObservation observation):ISideDiscounting
    {
        private readonly Guid mapping=Guid.NewGuid();
        public ImmutableArray<SidePaymentFactor> Resolve(ImmutableArray<SidePaymentKey> payments,MarketSnapshot source)=>[..payments.Select(p=>
        {
            var day=DateOnly.FromDateTime(snapshot.ValuationAt.UtcDateTime);
            return new SidePaymentFactor(p,N("0.8"),snapshot,DiscountFactorSource.CurrencyDefault){RateDefinition=new(mapping,curve,p.Currency,observation.Source,
                day,day.AddDays(365),RateConventionSet.Parse("actual_365_fixed","simple","linear_zero","flat_zero","decimal_per_year"),RateCurveMath.Policy,[new(day.AddDays(365),observation)])};
        })];
    }
    private sealed class Frozen(SidePaymentFactor factor):ISideDiscounting
    {
        public ImmutableArray<SidePaymentFactor> Resolve(ImmutableArray<SidePaymentKey> payments,MarketSnapshot snapshot)=>
            [..payments.Select(p=>p==factor.Payment&&snapshot.HasSameInputs(factor.Snapshot)?factor:throw new Exception("Incorrect retained input"))];
    }
    private static ExactDecimal N(string value)=>ExactDecimal.Parse(value);
    private static void Reject(Action action){try{action();}catch(MarketDataException){return;}throw new Exception("Invalid rate shock accepted");}
}
