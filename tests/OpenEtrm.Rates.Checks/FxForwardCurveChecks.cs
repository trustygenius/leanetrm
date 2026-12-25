using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;

internal static class FxForwardCurveChecks
{
    internal static int Run()
    {
        var catalog=Guid.NewGuid();var revision=new DefinitionRevision(catalog,Guid.NewGuid());var refs=new ReferenceRevision(catalog,Guid.NewGuid());
        ReferenceKey R(string code)=>new(refs,code);
        var anchor=new DateTimeOffset(2031,1,1,0,0,0,TimeSpan.Zero);var cutoff=anchor.AddDays(2);
        var usdSeries=new SeriesKey(revision,Guid.NewGuid());var cadSeries=new SeriesKey(revision,Guid.NewGuid());var spotSeries=new SeriesKey(revision,Guid.NewGuid());
        MarketObservation Observation(SeriesKey series,string value,ObservationRole role)=>new(new(catalog,Guid.NewGuid()),series,R("synthetic_source"),role,PublicationState.Final,anchor,ExactDecimal.Parse(value));
        var spot=Observation(spotSeries,"1.1",ObservationRole.IndexFixing);
        var source=new MarketSnapshot(Guid.NewGuid(),revision,anchor,anchor,InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering,
            [..new[]{Observation(usdSeries,"0.25",ObservationRole.Parameter),Observation(cadSeries,"0.5625",ObservationRole.Parameter),spot}
                .Select(o=>new SelectedObservation(new(o.Series,o.Role==ObservationRole.IndexFixing?InputUse.FrozenFact:InputUse.Variable),o))]).WithKnowledge(Guid.NewGuid(),cutoff);
        CurrencyDiscountCurve Curve(string code,SeriesKey series)=>new(Guid.NewGuid(),R(code),new(new(revision,code+"_rates"),R(code),R("synthetic_source"),
            RateConventionSet.Parse("actual_365_fixed","simple","linear_zero","none","decimal_per_year"),
            [new("1Y",series,new(2032,1,1))],Guid.NewGuid(),1));
        CalendarDefinition Calendar(string code)=>new(R(code),new(2031,1,1),new(2032,1,2),96,[],CalendarDefinition.Implementation);
        var settlement=new FxSpotSettlement(1,Calendar("cad_days"),Calendar("usd_days"),FxSpotSettlement.Policy);
        var pair=new FxPairDefinition(new(revision,"usd_cad"),R("usd"),R("cad"),spotSeries,R("synthetic_source"),FxMath.ZeroBasis);
        var clock=OpenEtrm.MarketData.Power.PowerClock.Capture(TimeZoneInfo.Utc);
        var fixing=new FxSpotFixing(Guid.NewGuid(),1,pair,source,spot.Key,new(2031,1,1),anchor.AddDays(1),anchor.AddMinutes(5),anchor.AddMinutes(6),settlement,
            new(clock,clock,new(0,0),FxSpotDateRule.Policy));
        var usd=Curve("usd",usdSeries);var cad=Curve("cad",cadSeries);
        FxMarketBundle Bundle(FxSpotFixing selected,MarketSnapshot baseSource,MarketSnapshot quoteSource)=>
            new(selected,usd,baseSource,cad,quoteSource,FxForwardCurve.BundlePolicy,RateDiscountTiming.Version);
        FxForwardCurve Build(FxSpotFixing selected,MarketSnapshot baseSource,MarketSnapshot quoteSource)=>
            new(Bundle(selected,baseSource,quoteSource));
        var curve=Build(fixing,source,source);var future=curve.At(anchor.AddDays(365));var immediate=curve.At(anchor);
        // At the spot value date, parity must reproduce the retained outright spot exactly.
        if(curve.At(fixing.SpotAt).Factor!=new OpenEtrm.Shared.Numerics.SignedRatio(11,10))throw new Exception("Spot-date forward did not recover its retained fixing.");
        var nativePv=ExactMoney.Parse("80",R("usd"));
        var direct=FxReportingNumerics.Translate(nativePv,R("cad"),immediate.Factor,FxReportingNumerics.Policy);
        var viaFuture=FxReportingNumerics.Translate(ExactMoney.Parse("64",R("usd")),R("cad"),future.Factor,FxReportingNumerics.Policy);
        if(direct!=viaFuture||future.BaseMaturity.Factor.ToString()!="0.8"||future.QuoteMaturity.Factor.ToString()!="0.64")
            throw new Exception("Native PV and forward-converted discounted cash failed the same-bundle parity identity.");
        if(future.BaseMaturity.Definition?.CurveTerms?.DefinitionId!=usd.Definition.DefinitionId||future.QuoteMaturity.Definition?.CurveTerms?.DefinitionId!=cad.Definition.DefinitionId)
            throw new Exception("FX forward lost the exact currency curve definitions.");
        Reject("fx_bundle",()=>Build(fixing,source with{ValuationAt=anchor.AddHours(1)},source));
        Reject("fx_bundle",()=>Build(fixing,source,source.WithKnowledge(Guid.NewGuid(),cutoff.AddDays(1))));
        Reject("fx_fixing",()=>Build(fixing with{KnownAt=cutoff.AddDays(1)},source,source));
        Reject("fx_settlement",()=>Build(fixing with{SpotAt=anchor.AddDays(2)},source,source));
        Reject("fx_settlement",()=>Build(fixing with{SpotAt=anchor.AddDays(1).AddHours(1)},source,source));
        Reject("fx_settlement",()=>Build(fixing with{TradeDate=new(2031,1,2),SpotAt=anchor.AddDays(2)},source,source));
        Reject("fx_date",()=>curve.At(anchor.AddTicks(-10)));
        Reject("discount_coverage",()=>curve.At(anchor.AddDays(366)));
        var profile=new FxFixingSchedule(R("synthetic_midnight"),Calendar("publication"),OpenEtrm.MarketData.Power.PowerClock.Capture(TimeZoneInfo.Utc),
            new(0,0),new(0,5),FxFixingSchedule.FinalMid,FxFixingSchedule.FrozenCarry);
        var originalSource=source.WithKnowledge(Guid.NewGuid(),anchor.AddHours(11));
        var original=Bundle(fixing with{Snapshot=originalSource},originalSource,originalSource);
        // A curve-only correction is a new complete bundle revision, even when
        // the spot observation itself is unchanged.
        var revisedSource=source with{Id=Guid.NewGuid(),Selections=[..source.Selections.Select(s=>s.Input.Series==cadSeries?
            s with{Observation=s.Observation with{Key=new(catalog,Guid.NewGuid()),Value=ExactDecimal.Parse("0.25")}}:s)]};
        var corrected=Bundle(fixing with{Revision=2,KnownAt=anchor.AddDays(1),Snapshot=revisedSource},revisedSource,revisedSource);
        var payment=anchor.AddHours(10);
        if(FxFixingSelection.Select(pair,profile,[corrected,original],payment,anchor.AddHours(11))!=original||
            FxFixingSelection.Select(pair,profile,[original,corrected],payment,cutoff)!=corrected)
            throw new Exception("Cash fixing revisions must resolve independently under original and restated knowledge.");
        if(new FxForwardCurve(original).At(anchor).Factor==new FxForwardCurve(corrected).At(anchor).Factor)
            throw new Exception("A retained curve-only correction did not change the conversion factor.");
        Reject("fx_fixing_missing",()=>FxFixingSelection.Select(pair,profile,[],payment,cutoff));
        Reject("fx_fixing_missing",()=>FxFixingSelection.Select(pair,profile,[original],anchor.AddDays(1).AddHours(10),cutoff));
        Reject("fx_fixing_revision",()=>FxFixingSelection.Select(pair,profile,[original,corrected with{Fixing=corrected.Fixing with{KnownAt=fixing.KnownAt}}],payment,cutoff));
        Reject("fx_bundle_knowledge",()=>FxFixingSelection.Select(pair,profile,[Bundle(fixing,source,source)],payment,anchor.AddHours(11)));
        var carried=FxReportingRate.FromQuote(new FxForwardCurve(original).At(payment),false,cutoff);
        if(carried.KnownAt!=cutoff||carried.Legs[0].Quote?.Bundle!=original)
            throw new Exception("Report selection cutoff replaced the older retained bundle context.");
        Reject("fx_bundle_knowledge",()=>FxReportingRate.FromQuote(curve.At(anchor),false,anchor.AddHours(11)));
        Console.WriteLine("PASS FX curve: same-anchor currency curves, spot-date normalization, exact parity and retained curve/fixing evidence.");
        CashFixing();
        return 2;
    }
    // Anchor 16:00 UTC and release 16:05 UTC on every day. One day's close is 1.1 and the next day's is 1.2, with
    // flat zero rate curves, so each bundle converts at its own fixing.
    private static void CashFixing()
    {
        var refs=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());ReferenceKey R(string code)=>new(refs,code);
        var eur=R("eur");var usd=R("usd");var bundles=new Bundles(refs,eur,usd);
        FxFixingSchedule Schedule(string policy)=>new(R("synthetic_profile"),bundles.Calendar,bundles.Clock,new(16,0),new(16,5),policy,FxFixingSchedule.FrozenCarry);
        var released=Schedule(FxFixingSchedule.FinalMid);var anchored=Schedule(FxFixingSchedule.FinalMidAtAnchor);
        var a0=DateTimeOffset.Parse("2031-01-02T16:00:00Z");var a1=a0.AddDays(1);var known0=a0.AddHours(1);var known=a1.AddDays(1);
        var yesterday=bundles.Bundle(a0,"1.1",1,Guid.NewGuid(),a0.AddMinutes(5),a0.AddMinutes(6),known0);
        var today=bundles.Bundle(a1,"1.2",1,Guid.NewGuid(),a1.AddMinutes(5),a1.AddMinutes(6),known);
        FxMarketBundle Select(FxFixingSchedule schedule,DateTimeOffset at,DateTimeOffset cutoff,params FxMarketBundle[] history)=>
            FxFixingSelection.Select(bundles.Pair,schedule,[..history],at,cutoff);

        // From its anchor on, a day's bundle converts that day's cash under the anchor policy. The released-bundle
        // policy keeps the previous bundle until the scheduled release.
        foreach(var (at,byAnchor,byRelease) in new[]{(a1.AddTicks(-10),yesterday,yesterday),(a1,today,yesterday),(a1.AddMinutes(2),today,yesterday),
            (a1.AddMinutes(5),today,today),(a1.AddHours(3),today,today)})
            if(Select(anchored,at,known,yesterday,today)!=byAnchor||Select(released,at,known,today,yesterday)!=byRelease)
                throw new Exception($"Cash at {at:O} selected the wrong scheduled bundle.");
        // A bundle published late is still the one its anchor selects once it is known. The released-bundle policy
        // refuses cash that fell between the scheduled release and the late publication.
        var late=bundles.Bundle(a1,"1.2",1,Guid.NewGuid(),a1.AddMinutes(20),a1.AddMinutes(21),known);
        if(Select(anchored,a1.AddMinutes(10),known,yesterday,late)!=late||Select(anchored,a1,known,yesterday,late)!=late)
            throw new Exception("The anchor policy refused a known bundle for its publication time.");
        Reject("fx_fixing_missing",()=>Select(released,a1.AddMinutes(10),known,yesterday,late));
        // A bundle published before its scheduled release is not the scheduled fixing, under either policy.
        var early=bundles.Bundle(a1,"1.2",1,Guid.NewGuid(),a1.AddMinutes(1),a1.AddMinutes(6),known);
        Reject("fx_fixing_revision",()=>Select(anchored,a1.AddMinutes(2),known,yesterday,early));
        Reject("fx_fixing_revision",()=>Select(released,a1.AddMinutes(10),known,yesterday,early));
        // Knowledge still decides what can be read: before the bundle is known there is no rate, and the earlier
        // bundle is not substituted. A fixing known by the cutoff whose curve inputs are not is refused, not read.
        Reject("fx_fixing_missing",()=>Select(anchored,a1.AddMinutes(2),a1.AddMinutes(3),yesterday,today));
        Reject("fx_fixing_missing",()=>Select(anchored,a1.AddMinutes(2),known,yesterday));
        Reject("fx_bundle_knowledge",()=>Select(anchored,a1.AddMinutes(2),a1.AddMinutes(10),yesterday,today));
        // A correction resolves by the cutoff under either policy.
        var corrected=bundles.Bundle(a1,"1.25",2,today.Fixing.BundleId,a1.AddMinutes(5),known.AddHours(1),known.AddHours(1));
        foreach(var(schedule,at) in new[]{(anchored,a1),(released,a1.AddMinutes(10))})
            if(Select(schedule,at,known,yesterday,today,corrected)!=today||Select(schedule,at,known.AddHours(1),yesterday,corrected,today)!=corrected)
                throw new Exception("A corrected bundle must resolve by the knowledge cutoff under each policy.");

        // The consequence in translated P&L. EUR 100 is held at one close (USD 110). At the next day's close it is
        // either still held (USD 120) or paid at that very instant. Under the anchor policy both report USD 10;
        // under the released-bundle policy the receipt converts at the earlier 1.1 and the paid holding reports nothing.
        var owner=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        var receipt=new AccountingFlow(Guid.NewGuid(),1,owner,a1,a1,ExactMoney.Parse("100",eur),AccountingFlowKind.EconomicCash);
        FxPnlPoint Point(DateTimeOffset time,DateTimeOffset cutoff,bool held,params AccountingFlow[] flows)=>
            new(new(Guid.NewGuid(),Guid.NewGuid(),time,cutoff,held?[new(owner,ExactMoney.Parse("100",eur))]:[],[..flows],PnlAccountingCoverage.Complete),
                held?ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty.Add(owner,FxPnlValueBasis.CurrentPresentValue):
                    ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty);
        FxReportingRate At(FxMarketBundle bundle,DateTimeOffset time,DateTimeOffset cutoff)=>FxReportingRate.FromQuote(new FxForwardCurve(bundle).At(time),false,cutoff);
        string Pnl(FxFixingSchedule? cash,bool held)
        {
            var rates=new List<KeyValuePair<FxPnlRateQuery,FxReportingRate>>{new(new(eur,a0,known0,FxPnlRateUse.Endpoint),At(yesterday,a0,known0))};
            if(held)rates.Add(new(new(eur,a1,known,FxPnlRateUse.Endpoint),At(today,a1,known)));
            else rates.Add(new(new(eur,a1,known,FxPnlRateUse.Cash),At(Select(cash!,a1,known,yesterday,today),a1,known)));
            var report=FxReportingPnl.Compare(Point(a0,known0,true),held?Point(a1,known,true):Point(a1,known,false,receipt),new(usd,FxReportingNumerics.Policy,rates));
            return report.Total?.EconomicPnl.ToExactString()??throw new Exception("The translated total is unavailable: "+report.TotalError);
        }
        if(Pnl(null,true)!="10"||Pnl(anchored,false)!="10")
            throw new Exception("A holding paid at the closing instant must report the same translated P&L as one still held at that instant.");
        if(Pnl(released,false)!="0")throw new Exception("The released-bundle policy must keep converting cash at the closing anchor with the previous bundle.");
        Console.WriteLine("PASS FX cash fixing: anchor and released-bundle selection at the anchor, before the release, after a late or early publication and "+
            "under knowledge cutoffs; cash at the closing instant translates at the closing rate under the anchor policy.");
    }
    private sealed class Bundles
    {
        internal readonly FxPairDefinition Pair;
        internal readonly CalendarDefinition Calendar;
        internal readonly OpenEtrm.MarketData.Power.PowerClock Clock=OpenEtrm.MarketData.Power.PowerClock.Capture(TimeZoneInfo.Utc);
        private readonly DefinitionRevision revision;private readonly ReferenceKey source;private readonly SeriesKey[] series;
        private readonly CurrencyDiscountCurve baseCurve,quoteCurve;
        internal Bundles(ReferenceRevision refs,ReferenceKey from,ReferenceKey to)
        {
            revision=new(refs.CatalogId,Guid.NewGuid());source=new(refs,"synthetic_fx");
            series=[..Enumerable.Range(0,3).Select(_=>new SeriesKey(revision,Guid.NewGuid()))];
            Calendar=new(new(refs,"synthetic_all_days"),new(2030,12,1),new(2032,12,31),0,[],CalendarDefinition.Implementation);
            Pair=new(new(revision,"synthetic_pair"),from,to,series[0],source,FxMath.ZeroBasis);
            CurrencyDiscountCurve Curve(ReferenceKey currency,int n)=>new(Guid.NewGuid(),currency,new(new(revision,"rates_"+n),currency,source,
                RateConventionSet.Parse("actual_365_fixed","simple","linear_zero","none","decimal_per_year"),[new("1Y",series[n],new(2032,6,1))],Guid.NewGuid(),1));
            baseCurve=Curve(from,1);quoteCurve=Curve(to,2);
        }
        internal FxMarketBundle Bundle(DateTimeOffset anchor,string mid,int revisionNumber,Guid bundleId,DateTimeOffset published,DateTimeOffset fixingKnown,
            DateTimeOffset snapshotKnown)
        {
            var observations=series.Select((s,i)=>new MarketObservation(new(revision.CatalogId,Guid.NewGuid()),s,source,
                i==0?ObservationRole.IndexFixing:ObservationRole.Parameter,PublicationState.Final,anchor,ExactDecimal.Parse(i==0?mid:"0"))).ToArray();
            var snapshot=new MarketSnapshot(Guid.NewGuid(),revision,anchor,anchor,InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering,
                [..observations.Select(o=>new SelectedObservation(new(o.Series,o.Role==ObservationRole.IndexFixing?InputUse.FrozenFact:InputUse.Variable),o))])
                .WithKnowledge(Guid.NewGuid(),snapshotKnown);
            var fixing=new FxSpotFixing(bundleId,revisionNumber,Pair,snapshot,observations[0].Key,DateOnly.FromDateTime(anchor.UtcDateTime),anchor.AddDays(1),
                published,fixingKnown,new(1,Calendar,Calendar,FxSpotSettlement.Policy),new(Clock,Clock,new(16,0),FxSpotDateRule.Policy));
            return new(fixing,baseCurve,snapshot,quoteCurve,snapshot,FxForwardCurve.BundlePolicy,RateDiscountTiming.Version);
        }
    }
    private static void Reject(string code,Action action)
    {try{action();}catch(MarketDataException e)when(e.Code==code){return;}throw new Exception("Expected "+code);}
}
