using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;
using OpenEtrm.Shared.Numerics;

// Eight holdings valued by real discount providers six hours into a UTC day, where discounting by whole UTC days and
// discounting from the valuation instant differ. Each is its own portfolio, so each keeps its own provider.
internal sealed class DiscountTimingFixture
{
    internal PnlAccountingPoint Point{get;}
    internal ReferenceKey Eur{get;}
    internal ReferenceKey Usd{get;}
    // An FX forward discounted on each currency's dated curve, timed cash discounted from the valuation instant, a forward
    // with one payment on each timing law, one discounted by a supplied scalar, one whose payments are all due on the
    // valuation date, and one booked undiscounted. Then timed cash carried at its face amount inside a value declared
    // present, and an undiscounted forward with nothing left to discount.
    internal AccountingPositionKey Dated{get;}
    internal AccountingPositionKey Instant{get;}
    internal AccountingPositionKey Mixed{get;}
    internal AccountingPositionKey Scalar{get;}
    internal AccountingPositionKey Due{get;}
    internal AccountingPositionKey Nominal{get;}
    internal AccountingPositionKey FaceCash{get;}
    internal AccountingPositionKey NominalDue{get;}
    internal ValuationValueBasis DiscountedSwapBasis{get;}
    internal ValuationValueBasis NominalSwapBasis{get;}
    internal DiscountTimingFixture()
    {
        var catalog=Guid.NewGuid();var references=new ReferenceRevision(catalog,Guid.NewGuid());var definitions=new DefinitionRevision(catalog,Guid.NewGuid());
        ReferenceKey R(string code)=>new(references,code);
        var(eur,usd,source)=(R("eur"),R("usd"),R("desk_rates"));(Eur,Usd)=(eur,usd);
        var day=new DateOnly(2031,1,1);var at=new DateTimeOffset(2031,1,1,6,0,0,TimeSpan.Zero);var known=at.AddHours(1);
        var(near,far)=(new DateOnly(2031,7,1),new DateOnly(2032,1,1));
        var conventions=RateConventionSet.Parse("actual_365_fixed","simple","log_linear_discount","none","decimal_per_year");
        var selections=ImmutableArray.CreateBuilder<SelectedObservation>();
        CurrencyDiscountCurve Mapping(ReferenceKey currency,string rate)
        {
            var tenors=new[]{near,far}.Select((maturity,n)=>
            {
                var series=new SeriesKey(definitions,Guid.NewGuid());
                selections.Add(new(new(series,InputUse.Variable),new(new(catalog,Guid.NewGuid()),series,source,ObservationRole.Parameter,
                    PublicationState.Final,at,ExactDecimal.Parse(rate))));
                return new RateTenor(n==0?"6M":"1Y",series,maturity);
            }).ToImmutableArray();
            return new(Guid.NewGuid(),currency,new(new(definitions,currency.Code+"_ois"),currency,source,conventions,tenors,Guid.NewGuid(),1));
        }
        var(eurCurve,usdCurve)=(Mapping(eur,"0.02"),Mapping(usd,"0.05"));
        var snapshot=new MarketSnapshot(Guid.NewGuid(),definitions,at,at,InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering,
            selections.ToImmutable()).WithKnowledge(Guid.NewGuid(),known);
        var defaults=new Dictionary<ReferenceKey,CurrencyDiscountCurve?>{[eur]=eurCurve,[usd]=usdCurve};
        var table=new FxObservedTable(catalog,Guid.NewGuid(),1,"desk_fx","Desk FX table",references,day,FxObservedTable.LinearDaysInterpolation,
            FxObservedTable.NoExtrapolation,at,known,[new(eur,usd,day,ExactDecimal.Parse("1.10"),true),new(eur,usd,far,ExactDecimal.Parse("1.15"),false)]);
        var fx=new FxValuationBinding(table,ImmutableDictionary.CreateRange([
            KeyValuePair.Create((eur,usd),ImmutableArray.Create(new FxTableLeg(eur,usd,false))),
            KeyValuePair.Create((usd,eur),ImmutableArray.Create(new FxTableLeg(eur,usd,true)))]));
        var context=new ResolvedCalculationContext(snapshot.Knowledge!.ContextId,"discount_timing_check_v1",at,known,at,at);
        var valuation=ConnectedValuation.Prepare(ConnectedScenario.Base(ConnectedCurves.Compile([],[],context,new NoCurves())),snapshot).WithFxTables([table]);

        var portfolios=ImmutableArray.CreateBuilder<ValuationPortfolio>();
        AccountingPositionKey Hold(Instrument instrument,ReferenceKey quantity,ISideDiscounting provider,Func<Trade,Guid,IBindingValuationState>? state=null)
        {
            var binding=Guid.NewGuid();
            var trade=new Trade(Guid.NewGuid(),Guid.NewGuid(),[new(binding,instrument,new(ExactDecimal.Parse("1000000"),quantity))]);
            var position=new AccountingPositionKey(trade.Id,binding,trade.BookId);
            var key=new MeasureBinding(trade.Id,binding);
            portfolios.Add(ValuationPortfolio.FromTrades([trade],new(ValuationMeasure.PresentValue,ImmutableDictionary<Guid,FuturesMarketBinding>.Empty,provider)
            {
                FxBinding=fx,
                BindingStates=state is null?ImmutableDictionary<MeasureBinding,IBindingValuationState>.Empty:
                    ImmutableDictionary<MeasureBinding,IBindingValuationState>.Empty.Add(key,state(trade,binding)),
                AccountingFacts=ImmutableDictionary<MeasureBinding,BindingAccountingFacts>.Empty.Add(key,new(position,context.ContextId,context.KnownAt,[]))
            }));
            return position;
        }
        FxForwardInstrument Forward(DateOnly valueDate,string rate,bool discounting)
        {
            var k=ExactDecimal.Parse(rate);
            return new(FxForwardInstrument.CanonicalId(catalog,eur,usd,usd,FxValuationPolicy.TwoCurveSpotPv,valueDate,k,discounting),
                eur,usd,usd,FxValuationPolicy.TwoCurveSpotPv,valueDate,k,discounting);
        }
        ISideDiscounting ByDate(SidedInstrument fxInstrument)=>
            new MultiCurrencyDefaultDiscounting([..fxInstrument.Sides.Select(s=>((CurrencyCashSide)s.Side).Payment)],snapshot,true,defaults);

        var datedForward=Forward(far,"1.12",true);
        Dated=Hold(datedForward,eur,ByDate(datedForward));
        var cash=new TimedCashPayment(usd,at.AddDays(200));
        Instant=Hold(cash,usd,new InstantCurrencyDiscounting([cash.Payment],snapshot,usdCurve,RateDiscountTiming.Version),
            (trade,binding)=>new RecordedCashValuation(trade,binding,[],RecordedCashValuation.Policy,context.ContextId,context.KnownAt));
        var mixedForward=Forward(far,"1.13",true);
        Mixed=Hold(mixedForward,eur,new EachCurrency(
            new InstantCurrencyDiscounting([mixedForward.BaseSide.Payment],snapshot,eurCurve,RateDiscountTiming.Version),
            new CurrencyDefaultDiscounting([mixedForward.QuoteSide.Payment],snapshot,true,usdCurve),eur));
        Scalar=Hold(Forward(far,"1.14",true),eur,new ExplicitDiscounting(ExactDecimal.Parse("0.97"),DiscountFactorSource.Explicit));
        var dueForward=Forward(day,"1.12",true);
        Due=Hold(dueForward,eur,ByDate(dueForward));
        var undiscounted=new ExplicitDiscounting(ExactDecimal.Parse("1"),DiscountFactorSource.Undiscounted);
        Nominal=Hold(Forward(far,"1.12",false),eur,undiscounted);
        var faceCash=new TimedCashPayment(usd,at.AddDays(300));
        FaceCash=Hold(faceCash,usd,undiscounted,
            (trade,binding)=>new RecordedCashValuation(trade,binding,[],RecordedCashValuation.Policy,context.ContextId,context.KnownAt));
        NominalDue=Hold(Forward(day,"1.13",false),eur,undiscounted);

        Point=RiskEngine.CaptureAccounting(RiskEngine.PrepareConnected(valuation,ImmutableDictionary<CurveRequest,CurvePointKey>.Empty,portfolios.ToImmutable()));
        var(swapDiscounted,swapNominal)=(Swap(true),Swap(false));
        DiscountedSwapBasis=Declared(swapDiscounted,ByDate(swapDiscounted));
        NominalSwapBasis=Declared(swapNominal,new ExplicitDiscounting(ExactDecimal.Parse("1"),DiscountFactorSource.Undiscounted));

        FxSwapInstrument Swap(bool discounting)
        {
            var(nearRate,farRate)=(ExactDecimal.Parse("1.10"),ExactDecimal.Parse("1.12"));
            return new(FxSwapInstrument.CanonicalId(catalog,eur,usd,usd,FxValuationPolicy.TwoCurveSpotPv,near,nearRate,far,farRate,ExactRatio.One,discounting),
                eur,usd,usd,FxValuationPolicy.TwoCurveSpotPv,near,nearRate,far,farRate,ExactRatio.One,discounting);
        }
        ValuationValueBasis Declared(FxSwapInstrument swap,ISideDiscounting provider)
        {
            var trade=new Trade(Guid.NewGuid(),Guid.NewGuid(),[new(Guid.NewGuid(),swap,new(ExactDecimal.Parse("1000000"),eur))]);
            var portfolio=ValuationPortfolio.FromTrades([trade],new(ValuationMeasure.PresentValue,ImmutableDictionary<Guid,FuturesMarketBinding>.Empty,provider){FxBinding=fx});
            return RiskEngine.PrepareConnected(valuation,ImmutableDictionary<CurveRequest,CurvePointKey>.Empty,[portfolio]).UnitContracts.Single().ValueBasis;
        }
    }
    // Each currency's payments go to that currency's own provider.
    private sealed class EachCurrency(ISideDiscounting first,ISideDiscounting second,ReferenceKey firstCurrency):ISideDiscounting
    {
        public ImmutableArray<SidePaymentFactor> Resolve(ImmutableArray<SidePaymentKey> payments,MarketSnapshot snapshot)=>
            [..payments.Select(p=>(p.Currency==firstCurrency?first:second).Resolve([p],snapshot).Single())];
    }
    private sealed class NoCurves:ICurveBindingResolver
    {
        public CurveKey Resolve(LogicalCurveKey logical,ResolvedCalculationContext context)=>throw new MarketDataException("discount_timing_check","Unexpected curve lookup.");
        public void RequireVisible(CurveKey exact,ResolvedCalculationContext context){}
    }
}
