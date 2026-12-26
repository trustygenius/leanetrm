using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;
using OpenEtrm.Shared.Numerics;

// A value discounted by UTC date converts with the rate its own bundle gives on that basis. The expectations are closed
// forms of simple Actual/365 discounting, worked in decimal arithmetic beside the implementation.
internal static class FxDateBasisChecks
{
    private const decimal EurRate=0.05m,UsdRate=0.03m,Mid=1.1m;
    internal static int Run()
    {
        var refs=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());ReferenceKey C(string code)=>new(refs,code);
        var eur=C("eur");var usd=C("usd");
        ExactMoney M(string value,ReferenceKey currency)=>ExactMoney.Parse(value,currency);
        // The fixing is at 16:00 UTC and spot settles two days later at 22:00 UTC.
        var at=DateTimeOffset.Parse("2031-01-01T16:00:00Z");var known=at.AddDays(1);var day=DateOnly.FromDateTime(at.UtcDateTime);
        FxForwardCurve Curve(DateTimeOffset anchor,DateTimeOffset knownAt,string mid)=>
            FxPnlFixture.Curve(eur,usd,anchor,knownAt,mid,"0.05","0.03",2,new TimeOnly(22,0));
        var curve=Curve(at,known,"1.1");
        decimal Usd(SignedRatio rate)=>Amount(FxReportingNumerics.Translate(M("1000000",eur),usd,rate,FxReportingNumerics.Policy));

        // By date, spot is two days away in both currencies.
        var dated=Mid*Factor(UsdRate,2)/Factor(EurRate,2);
        // From the instant, a factor is read two thirds of the way through the first day and eleven twelfths through the third.
        static decimal Instant(decimal rate)=>(Factor(rate,2)+11m/12m*(Factor(rate,3)-Factor(rate,2)))/(1m+2m/3m*(Factor(rate,1)-1m));
        var instant=Mid*Instant(UsdRate)/Instant(EurRate);
        Near(Usd(curve.OnAnchorDate().Factor),1000000m*dated,"The dated anchor rate must be spot carried by each currency's dated factor to the spot date.");
        Near(Usd(curve.At(at).Factor),1000000m*instant,"The anchor rate from the instant must keep its exact-instant factors.");
        if(!curve.OnAnchorDate().DateBasis||curve.At(at).DateBasis||curve.OnAnchorDate().At!=at)
            throw new Exception("A quote must state whether its factors are dated, at the bundle's own anchor.");
        // The two differ by a quarter of a day of the rate differential, about USD 15 on EUR 1,000,000 here.
        if(Math.Abs(1000000m*(dated-instant))<10m)throw new Exception("The example must separate the two timing bases.");

        // EUR 1,000,000 due in 100 days, sold forward at the parity forward for that date. Each side is discounted by date
        // in its own currency, so the position is worth nothing, in either currency.
        var due=day.AddDays(100);
        var receivable=M("1000000",eur).Scale(PaymentDiscount.Resolve(true,eur,due,curve.Bundle.BaseSource,curve.Bundle.BaseMapping).Factor);
        Near(Amount(receivable),1000000m*Factor(EurRate,100),"The dated provider must discount the receivable by whole days.");
        var forward=dated*Factor(EurRate,100)/Factor(UsdRate,100);
        var payable=M((-1000000m*forward*Factor(UsdRate,100)).ToString("0.##################",CultureInfo.InvariantCulture),usd);
        var long_=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        var short_=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        var before=new FxPnlPoint(new(Guid.NewGuid(),Guid.NewGuid(),at.AddDays(-1),known,[],[],PnlAccountingCoverage.Complete),
            ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty);
        FxPnlPoint Covered(FxPnlValueBasis basis)=>new(new(Guid.NewGuid(),Guid.NewGuid(),at,known,
            [new(long_,receivable),new(short_,payable)],[],PnlAccountingCoverage.Complete),
            ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty.Add(long_,basis).Add(short_,basis));
        FxReportingRate Dated(FxForwardCurve source,DateTimeOffset knownAt)=>FxReportingRate.FromQuote(source.OnAnchorDate(),false,knownAt);
        FxReportingRate FromInstant(FxForwardCurve source,DateTimeOffset knownAt)=>FxReportingRate.FromQuote(source.At(source.Anchor),false,knownAt);
        var market=new FxReportingMarket(usd,FxReportingNumerics.Policy,
            [new(new(eur,at,known,FxPnlRateUse.DatedEndpoint),Dated(curve,known)),new(new(eur,at,known,FxPnlRateUse.Endpoint),FromInstant(curve,known))]);
        var covered=FxReportingPnl.Compare(before,Covered(FxPnlValueBasis.DatedPresentValue),market);
        Near(Amount(covered.Total!.ClosingValue),0m,"A dated receivable sold at the dated parity forward must translate to nothing.");
        var mismatched=FxReportingPnl.Compare(before,Covered(FxPnlValueBasis.CurrentPresentValue),market);
        if(Math.Abs(Amount(mismatched.Total!.ClosingValue))<10m)
            throw new Exception("The same values declared on the instant basis must show what converting them with the other basis costs.");

        // Each holding reads the rate of its own basis at each endpoint, and a correction to the opening rate on that basis.
        var end=at.AddDays(1);var later=end.AddDays(1);var closingCurve=Curve(end,later,"1.2");var revised=Curve(at,later,"1.11");
        var byDate=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        var byInstant=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        var unstated=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        FxPnlPoint Point(DateTimeOffset time,DateTimeOffset knownAt,bool withUnstated)
        {
            var bases=ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty.Add(byDate,FxPnlValueBasis.DatedPresentValue).Add(byInstant,FxPnlValueBasis.CurrentPresentValue);
            ImmutableArray<PnlPositionValue> held=[new(byDate,M("100",eur)),new(byInstant,M("100",eur))];
            return new(new(Guid.NewGuid(),Guid.NewGuid(),time,knownAt,withUnstated?held.Add(new(unstated,M("100",eur))):held,[],PnlAccountingCoverage.Complete),
                withUnstated?bases.Add(unstated,FxPnlValueBasis.UnstatedTiming):bases);
        }
        var opening=Point(at,known,false);var closing=Point(end,later,false);
        FxPnlRateQuery Query(DateTimeOffset time,DateTimeOffset knownAt,FxPnlRateUse use)=>new(eur,time,knownAt,use);
        var rates=new KeyValuePair<FxPnlRateQuery,FxReportingRate>[]
        {
            new(Query(at,known,FxPnlRateUse.DatedEndpoint),Dated(curve,known)),new(Query(at,known,FxPnlRateUse.Endpoint),FromInstant(curve,known)),
            new(Query(end,later,FxPnlRateUse.DatedEndpoint),Dated(closingCurve,later)),new(Query(end,later,FxPnlRateUse.Endpoint),FromInstant(closingCurve,later)),
            new(Query(at,later,FxPnlRateUse.DatedEndpoint),Dated(revised,later)),new(Query(at,later,FxPnlRateUse.Endpoint),FromInstant(revised,later))
        };
        if(!FxReportingPnl.Queries(opening,closing).ToHashSet().SetEquals(rates.Select(r=>r.Key)))
            throw new Exception("Each holding must ask for the endpoint rate of its own timing basis, and for no other.");
        var report=FxReportingPnl.Compare(opening,closing,new(usd,FxReportingNumerics.Policy,rates));
        ExactMoney At(FxReportingRate rate)=>FxReportingNumerics.Translate(M("100",eur),usd,rate.Factor,FxReportingNumerics.Policy);
        void Row(FxPnlReport stated,AccountingPositionKey key,int open,int close,int corrected,string basis)
        {
            var row=stated.Positions.Single(p=>p.Native.Position==key);
            if(row.Values is not {} values||values.OpeningValue!=At(rates[open].Value)||values.ClosingValue!=At(rates[close].Value)||
                row.OpeningFxCorrection.Amount!=At(rates[corrected].Value).Subtract(At(rates[open].Value)))
                throw new Exception($"The {basis} holding must convert both endpoints and its opening correction with its own rate.");
        }
        Row(report,byDate,0,2,4,"dated");Row(report,byInstant,1,3,5,"instant");
        if(report.Positions.Single(p=>p.Native.Position==byDate).Values!.OpeningValue==report.Positions.Single(p=>p.Native.Position==byInstant).Values!.OpeningValue)
            throw new Exception("Equal native values on different timing bases must not translate alike here.");

        // A holding whose basis changes between the endpoints reads each endpoint on that endpoint's basis, and corrects
        // the opening rate on the opening's. Nothing else is prepared, so a rate asked on the other basis would be missing.
        var turns=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        FxPnlPoint Turning(DateTimeOffset time,DateTimeOffset knownAt,FxPnlValueBasis basis)=>
            new(new(Guid.NewGuid(),Guid.NewGuid(),time,knownAt,[new(turns,M("100",eur))],[],PnlAccountingCoverage.Complete),
                ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty.Add(turns,basis));
        var(turnOpening,turnClosing)=(Turning(at,known,FxPnlValueBasis.DatedPresentValue),Turning(end,later,FxPnlValueBasis.CurrentPresentValue));
        var turned=new[]{rates[0],rates[3],rates[4]};
        if(!FxReportingPnl.Queries(turnOpening,turnClosing).ToHashSet().SetEquals(turned.Select(r=>r.Key)))
            throw new Exception("A holding whose basis changes must ask for each endpoint on its own basis and the opening correction on the opening's.");
        Row(FxReportingPnl.Compare(turnOpening,turnClosing,new(usd,FxReportingNumerics.Policy,turned)),turns,0,3,4,"turning");

        // A current PV that states no single timing basis is withheld, with the holdings beside it stated.
        var withheld=FxReportingPnl.Compare(Point(at,known,true),Point(end,later,true),new(usd,FxReportingNumerics.Policy,rates));
        var refused=withheld.Positions.Single(p=>p.Native.Position==unstated);
        if(refused.Values is not null||refused.ErrorCode!="fx_value_timing"||withheld.Total is not null||withheld.TotalError!="fx_pnl_incomplete"||
            withheld.Positions.Count(p=>p.Values is not null)!=2)
            throw new Exception("A holding with no single stated timing basis must be unavailable, alone, with the total withheld.");

        // A current present value already in the reporting currency reads no rate, so its timing basis selects nothing:
        // it is stated at face on every basis, with no rate prepared. A value that is no current present value stays out.
        var home=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        FxPnlPoint Home(DateTimeOffset time,DateTimeOffset knownAt,string value,FxPnlValueBasis basis)=>
            new(new(Guid.NewGuid(),Guid.NewGuid(),time,knownAt,[new(home,M(value,usd))],[],PnlAccountingCoverage.Complete),
                ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty.Add(home,basis));
        var none=new FxReportingMarket(usd,FxReportingNumerics.Policy,[]);
        foreach(var basis in new[]{FxPnlValueBasis.CurrentPresentValue,FxPnlValueBasis.DatedPresentValue,FxPnlValueBasis.UnstatedTiming})
        {
            var own=FxReportingPnl.Compare(Home(at,known,"100",basis),Home(end,later,"250",basis),none);
            if(own.TotalError is not null||own.Total is not {} stated||stated.OpeningValue!=M("100",usd)||stated.ClosingValue!=M("250",usd)||
                stated.EconomicPnl!=M("150",usd)||own.OpeningFxCorrection.Amount!=M("0",usd))
                throw new Exception($"A {basis} value already in the reporting currency must be stated at face: {own.Positions.Single().ErrorCode??own.TotalError}.");
        }
        var unqualified=FxReportingPnl.Compare(Home(at,known,"100",FxPnlValueBasis.Unsupported),Home(end,later,"250",FxPnlValueBasis.Unsupported),none);
        if(unqualified.Total is not null||unqualified.Positions.Single().ErrorCode!="fx_value_basis")
            throw new Exception("A value that is no current present value must stay unavailable in its own currency too.");

        // A rate is filed under the use its factors were built for.
        foreach(var (use,rate) in new[]{(FxPnlRateUse.Endpoint,Dated(curve,known)),(FxPnlRateUse.DatedEndpoint,FromInstant(curve,known))})
            Rejects(()=>new FxReportingMarket(usd,FxReportingNumerics.Policy,[new(Query(at,known,use),rate)]),"fx_rate_context");
        // So is a triangulated rate, in each of its legs: one leg on the other basis refuses the whole path.
        var gbp=C("gbp");var cross=FxPnlFixture.Curve(gbp,eur,at,known,"1.2","0.04","0.05",2,new TimeOnly(22,0));
        FxReportingMarket Path(FxPnlRateUse use,bool firstDated,bool secondDated)=>new(usd,FxReportingNumerics.Policy,[new(new(gbp,at,known,use),
            (firstDated?Dated(cross,known):FromInstant(cross,known)).Then(secondDated?Dated(curve,known):FromInstant(curve,known)))]);
        foreach(var use in new[]{FxPnlRateUse.Endpoint,FxPnlRateUse.DatedEndpoint})
        {
            var dates=use==FxPnlRateUse.DatedEndpoint;
            if(Path(use,dates,dates).Rates.Count!=1)throw new Exception("A path whose legs all carry the asked basis must be accepted.");
            Rejects(()=>Path(use,dates,!dates),"fx_rate_context");Rejects(()=>Path(use,!dates,dates),"fx_rate_context");Rejects(()=>Path(use,!dates,!dates),"fx_rate_context");
        }
        Console.WriteLine("PASS FX date basis: the dated anchor rate against its closed form beside the instant one, a dated receivable sold at parity translating to nothing, each holding converted on its own basis including its opening correction, a holding whose basis changes between the endpoints, an unstated basis withheld alone, a value already in the reporting currency stated at face on every basis, and a rate or any leg of a path refused under the other basis's use.");
        return 1;
    }
    private static decimal Factor(decimal rate,int days)=>1m/(1m+rate*days/365m);
    private static decimal Amount(ExactMoney amount)=>decimal.Parse(amount.ToExactString(),CultureInfo.InvariantCulture);
    private static void Near(decimal actual,decimal expected,string message)
    {if(Math.Abs(actual-expected)>0.000000001m)throw new Exception($"{message} Expected {expected}, got {actual}.");}
    private static void Rejects(Action action,string code)
    {
        try{action();}catch(MarketDataException error)when(error.Code==code){return;}
        throw new Exception($"Expected {code}.");
    }
}
