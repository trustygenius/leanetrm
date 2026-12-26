using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;

// Under a scheduled bundle each endpoint value converts on the timing its own discount factors carry, and the store
// reads that timing's rate from the bundle. An observed table states one rate for a date, so only the declared value
// basis decides there.
internal static class FxReportingValueBasisChecks
{
    internal static void Run()
    {
        ValueBases();
        BundleRates();
        BlotterUses();
    }
    // A blotter row whose valuation declares a current present value states the discount timing of that one valuation,
    // and converts with the endpoint rate the translated P&L would use for the same holding, or is refused as it is. A
    // row that states no timing converts with the instant endpoint rate, as before.
    private static void BlotterUses()
    {
        var held=new DiscountTimingFixture();
        var stated=RiskEngine.AccountingDiscountTiming(held.Point);
        var leg=new FxReportingLegSelection(Guid.NewGuid(),"eur_usd","synthetic_fx",1,false);
        var bundle=new FxReportingSelection(held.Eur,FxReportingNumerics.Policy,FxReportingSelection.CurrentPv,[new(held.Usd,[leg])]);
        var table=new FxReportingSelection(held.Eur,FxReportingNumerics.Policy,FxReportingSelection.CurrentPv,[],
            new FxTableSelection(Guid.NewGuid(),1,[new(held.Usd,[new("eur","usd",true)])]));
        string Use(FxReportingSelection selection,AccountingPositionKey position,ReferenceKey currency)
        {
            try{return FxReportingStore.EndpointUse(selection,stated.TryGetValue(position,out var timing)?timing:null,currency).ToString();}
            catch(MarketDataException error)when(error.Code=="fx_value_timing"){return error.Code;}
        }
        void Expect(FxReportingSelection selection,string source,ReferenceKey currency,params (string Holding,AccountingPositionKey Position,string Use)[] expected)
        {
            foreach(var(holding,position,use) in expected)
                if(Use(selection,position,currency) is var actual&&actual!=use)
                    throw new Exception($"{holding} on the blotter under {source}: expected {use}, got {actual}.");
        }
        Expect(bundle,"a scheduled bundle, in a foreign currency",held.Usd,
            ("A forward discounted by UTC date",held.Dated,nameof(FxPnlRateUse.DatedEndpoint)),
            ("Cash discounted from the valuation instant",held.Instant,nameof(FxPnlRateUse.Endpoint)),
            ("A forward whose payments are all due on the valuation date",held.Due,nameof(FxPnlRateUse.Endpoint)),
            ("A forward with one payment on each timing law",held.Mixed,"fx_value_timing"),
            ("A forward discounted by a supplied scalar",held.Scalar,"fx_value_timing"),
            ("Timed cash carried at its face amount inside a value declared present",held.FaceCash,"fx_value_timing"),
            ("A forward booked undiscounted, which states no timing",held.Nominal,nameof(FxPnlRateUse.Endpoint)));
        // A value already in the reporting currency reads no rate, so its discount timing selects none.
        Expect(bundle,"a scheduled bundle, in the reporting currency",held.Eur,
            ("A forward with one payment on each timing law",held.Mixed,nameof(FxPnlRateUse.Endpoint)));
        Expect(table,"an observed table",held.Usd,
            ("A forward discounted by UTC date",held.Dated,nameof(FxPnlRateUse.Endpoint)),
            ("A forward with one payment on each timing law",held.Mixed,nameof(FxPnlRateUse.Endpoint)));
        Console.WriteLine("PASS blotter reporting-currency rates: a row whose valuation declares a current present value converts with the endpoint rate of the discount timing that valuation states, and is refused where the translated P&L refuses the same timing.");
    }
    // One bundle anchored at 16:00 UTC, with its release scheduled and made at 16:05, under the released-bundle cash
    // policy. Spot settles two days later at 22:00, and the currencies carry different rates, so the instant and
    // dated rates differ.
    private static void BundleRates()
    {
        var refs=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());var(eur,usd)=(new ReferenceKey(refs,"eur"),new ReferenceKey(refs,"usd"));
        var at=DateTimeOffset.Parse("2031-01-01T16:00:00Z");var known=at.AddDays(1);var day=DateOnly.FromDateTime(at.UtcDateTime);
        FxForwardCurve Curve(DateTimeOffset published)=>FxPnlFixture.Curve(eur,usd,at,known,"1.1","0.05","0.03",2,new TimeOnly(22,0),published);
        var clock=PowerClock.Capture(TimeZoneInfo.Utc);
        var schedule=new FxFixingSchedule(new(refs,"synthetic_profile"),
            new(new(refs,"synthetic_all_days"),day.AddDays(-1),day.AddDays(366),0,[],CalendarDefinition.Implementation),
            clock,new(16,0),new(16,5),FxFixingSchedule.FinalMid,FxFixingSchedule.FrozenCarry);
        var inputs=new ReadInputCoordinates(day,known,"synthetic",1);
        var leg=new FxReportingLegSelection(Guid.NewGuid(),"eur_usd","synthetic_fx",1,false);
        FxReportingRate Read(FxForwardCurve curve,DateTimeOffset when,FxPnlRateUse use)=>FxReportingStore.Finish(leg,new(eur,when,known,use),
            new(curve.Bundle,schedule,clock,day,inputs,inputs,Guid.NewGuid(),JsonSerializer.SerializeToElement(new{})),null).Rate;
        var released=Curve(at.AddMinutes(5));var afterRelease=at.AddMinutes(10);
        var(instant,dated,cash,transfer)=(Read(released,at,FxPnlRateUse.Endpoint),Read(released,at,FxPnlRateUse.DatedEndpoint),
            Read(released,afterRelease,FxPnlRateUse.Cash),Read(released,afterRelease,FxPnlRateUse.Transfer));
        if(instant.Factor!=released.At(at).Factor||dated.Factor!=released.OnAnchorDate().Factor||instant.Factor==dated.Factor||
            cash.Factor!=released.At(afterRelease).Factor||transfer.Factor!=cash.Factor)
            throw new Exception("The store must read each use's rate from the bundle on that use's own timing basis.");
        if(!dated.Legs.Single().Quote!.DateBasis||new[]{instant,cash,transfer}.Any(r=>r.Legs.Single().Quote!.DateBasis))
            throw new Exception("Only the dated endpoint rate carries date-basis factors.");
        // Each rate is admitted under the use it was read for.
        _=new FxReportingMarket(usd,FxReportingNumerics.Policy,[new(new(eur,at,known,FxPnlRateUse.Endpoint),instant),new(new(eur,at,known,FxPnlRateUse.DatedEndpoint),dated),
            new(new(eur,afterRelease,known,FxPnlRateUse.Cash),cash),new(new(eur,afterRelease,known,FxPnlRateUse.Transfer),transfer)]);
        // An endpoint on either basis is valued at its own anchor, before the release that cash at the anchor waits for.
        Rejects("fx_fixing_missing",()=>Read(released,at,FxPnlRateUse.Cash));
        // A bundle published before its scheduled release is not the scheduled fixing, for an endpoint on either basis.
        foreach(var use in new[]{FxPnlRateUse.Endpoint,FxPnlRateUse.DatedEndpoint})Rejects("fx_fixing_revision",()=>Read(Curve(at),at,use));
        Console.WriteLine("PASS translated P&L bundle rates: the store reads an endpoint's instant or dated rate at its anchor and cash at its own instant from one bundle, and refuses an early publication for either endpoint basis.");
    }
    private static void Rejects(string code,Action action)
    {
        try{action();}catch(MarketDataException error)when(error.Code==code){return;}
        throw new Exception($"Expected {code}.");
    }
    private static void ValueBases()
    {
        var held=new DiscountTimingFixture();
        var leg=new FxReportingLegSelection(Guid.NewGuid(),"eur_usd","synthetic_fx",1,false);
        var bundle=new FxReportingSelection(held.Usd,FxReportingNumerics.Policy,FxReportingSelection.CurrentPv,[new(held.Eur,[leg])]);
        var table=new FxReportingSelection(held.Usd,FxReportingNumerics.Policy,FxReportingSelection.CurrentPv,[],
            new FxTableSelection(Guid.NewGuid(),1,[new(held.Eur,[new("eur","usd",false)])]));
        void Expect(FxReportingSelection selection,string source,params (string Holding,AccountingPositionKey Position,FxPnlValueBasis Basis)[] expected)
        {
            var bases=FxReportingStore.Point(held.Point,selection).ValueBases;
            foreach(var(holding,position,basis) in expected)
                if(bases[position]!=basis)throw new Exception($"{holding} under {source}: expected {basis}, got {bases[position]}.");
        }
        Expect(bundle,"a scheduled bundle",
            ("A forward discounted by UTC date",held.Dated,FxPnlValueBasis.DatedPresentValue),
            ("Cash discounted from the valuation instant",held.Instant,FxPnlValueBasis.CurrentPresentValue),
            ("A forward whose payments are all due on the valuation date",held.Due,FxPnlValueBasis.CurrentPresentValue),
            ("A forward with one payment on each timing law",held.Mixed,FxPnlValueBasis.UnstatedTiming),
            ("A forward discounted by a supplied scalar",held.Scalar,FxPnlValueBasis.UnstatedTiming),
            ("Timed cash carried at its face amount inside a value declared present",held.FaceCash,FxPnlValueBasis.UnstatedTiming),
            ("A forward booked undiscounted",held.Nominal,FxPnlValueBasis.Unsupported),
            ("An undiscounted forward whose payments are all due on the valuation date",held.NominalDue,FxPnlValueBasis.Unsupported));
        Expect(table,"an observed table",
            ("A forward discounted by UTC date",held.Dated,FxPnlValueBasis.CurrentPresentValue),
            ("Cash discounted from the valuation instant",held.Instant,FxPnlValueBasis.CurrentPresentValue),
            ("A forward with one payment on each timing law",held.Mixed,FxPnlValueBasis.CurrentPresentValue),
            ("A forward discounted by a supplied scalar",held.Scalar,FxPnlValueBasis.CurrentPresentValue),
            ("Timed cash carried at its face amount inside a value declared present",held.FaceCash,FxPnlValueBasis.CurrentPresentValue),
            ("A forward booked undiscounted",held.Nominal,FxPnlValueBasis.Unsupported),
            ("An undiscounted forward whose payments are all due on the valuation date",held.NominalDue,FxPnlValueBasis.Unsupported));
        // The same valued holdings reported in the other currency, so each is foreign, after an opening that held none:
        // what the store classified decides which rates the translation asks for, which holdings it states and which it
        // withholds.
        var foreign=FxReportingStore.Point(held.Point,new(held.Eur,FxReportingNumerics.Policy,FxReportingSelection.CurrentPv,[new(held.Usd,[leg])]));
        var(at,known)=(held.Point.At,held.Point.KnownAt);
        var before=new FxPnlPoint(new(Guid.NewGuid(),Guid.NewGuid(),at.AddDays(-1),known,[],[],PnlAccountingCoverage.Complete),
            ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty);
        var curve=FxPnlFixture.Curve(held.Usd,held.Eur,at,known,"0.9","0.05","0.02",2,new TimeOnly(22,0));
        var rates=new Dictionary<FxPnlRateQuery,FxReportingRate>{
            [new(held.Usd,at,known,FxPnlRateUse.Endpoint)]=FxReportingRate.FromQuote(curve.At(at),false,known),
            [new(held.Usd,at,known,FxPnlRateUse.DatedEndpoint)]=FxReportingRate.FromQuote(curve.OnAnchorDate(),false,known)};
        if(!FxReportingPnl.Queries(before,foreign).ToHashSet().SetEquals(rates.Keys))
            throw new Exception("Valued foreign holdings must ask for the endpoint rate of each stated timing and for no other.");
        var report=FxReportingPnl.Compare(before,foreign,new(held.Eur,FxReportingNumerics.Policy,rates));
        foreach(var(holding,position,code) in new (string,AccountingPositionKey,string?)[]{
            ("A forward discounted by UTC date",held.Dated,null),("Cash discounted from the valuation instant",held.Instant,null),
            ("A forward whose payments are all due on the valuation date",held.Due,null),
            ("A forward with one payment on each timing law",held.Mixed,"fx_value_timing"),("A forward discounted by a supplied scalar",held.Scalar,"fx_value_timing"),
            ("Timed cash carried at its face amount inside a value declared present",held.FaceCash,"fx_value_timing"),
            ("A forward booked undiscounted",held.Nominal,"fx_value_basis"),("An undiscounted forward whose payments are all due on the valuation date",held.NominalDue,"fx_value_basis")})
            if(report.Positions.Single(p=>p.Native.Position==position).ErrorCode!=code)
                throw new Exception($"{holding}, in a foreign currency under a scheduled bundle: expected {code??"a translated value"}, got {report.Positions.Single(p=>p.Native.Position==position).ErrorCode??"a translated value"}.");
        if(report.Total is not null||report.TotalError!="fx_pnl_incomplete")throw new Exception("A withheld holding must withhold the consolidated total.");
        Console.WriteLine("PASS translated P&L value basis: under a scheduled bundle the store states each valued holding's discount timing, and in a foreign currency the translation asks for that timing's rate alone and withholds a mixed, unstated or undeclared value with the total; a table reads the declared basis alone.");
    }
}
