using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Risk;

// D502: a curve's default price shock is an exact amount in its price unit or whole trading ticks. The sources of one
// shocked coordinate must agree on the size; a missing, conflicting or unresolvable default is reported, never replaced.
internal static class CurveShockDefaultChecks
{
    internal static void Run()
    {
        static ExactDecimal N(string value)=>ExactDecimal.Parse(value);
        static void Equal(string expected,ExactDecimal? actual)
        {
            if(actual!=N(expected))throw new Exception($"Expected {expected}, received {actual?.ToString()??"(none)"}.");
        }
        static void Refused(Action action)
        {
            try{action();}
            catch(MarketDataException error)when(error.Code=="curve_shock_default"){return;}
            throw new Exception("An invalid curve shock default was accepted.");
        }

        var cent=new CurveShockDefault(CurveShockDefault.Absolute,"0.01",null);
        var threeTicks=new CurveShockDefault(CurveShockDefault.TradingTicks,null,3);
        // An absolute amount is the size whatever the tick; ticks scale the shocked quote's own tick.
        Equal("0.01",cent.Size(N("0.005")));
        Equal("0.01",cent.Size(null));
        Equal("0.015",threeTicks.Size(N("0.005")));
        Equal("1.5",new CurveShockDefault(CurveShockDefault.TradingTicks,null,1000).Size(N("0.0015")));
        // Ticks need a tick: a computed output has none, and none is assumed.
        Refused(()=>threeTicks.Size(null));
        Refused(()=>threeTicks.Size(N("0")));
        // Each basis states exactly its own field, within bounds.
        Refused(()=>new CurveShockDefault(CurveShockDefault.Absolute,"0",null).Normalize());
        Refused(()=>new CurveShockDefault(CurveShockDefault.Absolute,"-0.01",null).Normalize());
        Refused(()=>new CurveShockDefault(CurveShockDefault.Absolute,null,null).Normalize());
        Refused(()=>new CurveShockDefault(CurveShockDefault.Absolute,"0.01",1).Normalize());
        Refused(()=>new CurveShockDefault(CurveShockDefault.TradingTicks,null,0).Normalize());
        Refused(()=>new CurveShockDefault(CurveShockDefault.TradingTicks,null,1001).Normalize());
        Refused(()=>new CurveShockDefault(CurveShockDefault.TradingTicks,"0.01",1).Normalize());
        Refused(()=>new CurveShockDefault("relative","0.01",null).Normalize());
        Refused(()=>new CurveShockDefault(CurveShockDefault.Absolute,"1e-2",null).Normalize());
        // Risk evaluates half, nominal and double steps exactly, so a size whose half is not exact is refused.
        Refused(()=>new CurveShockDefault(CurveShockDefault.Absolute,"0.000000000000000001",null).Normalize());
        Refused(()=>new CurveShockDefault(CurveShockDefault.TradingTicks,null,1).Size(N("0.000000000000000001")));
        // The database stores the same range: eighteen places with an exact half, and twice the size below 10^24.
        Equal("0.000000000000000002",new CurveShockDefault(CurveShockDefault.Absolute,"0.000000000000000002",null).Size(null));
        Equal("499999999999999999999999",new CurveShockDefault(CurveShockDefault.Absolute,"499999999999999999999999",null).Size(null));
        Refused(()=>new CurveShockDefault(CurveShockDefault.Absolute,"500000000000000000000000",null).Normalize());
        // Normalization states the amount canonically, so equal facts compare equal.
        if(new CurveShockDefault(CurveShockDefault.Absolute,"0.0100",null).Normalize()!=cent)
            throw new Exception("An absolute amount must normalize to its canonical decimal text.");

        var revision=new DefinitionRevision(Guid.NewGuid(),Guid.NewGuid());
        CurveShockOwner hub=new NativeCurveShockOwner(new(revision,"hub")),basis=new NativeCurveShockOwner(new(revision,"hub_basis")),
            custom=new CustomCurveShockOwner(revision.CatalogId,Guid.NewGuid(),2);
        CurveShockResolution Agree(ExactDecimal? tick,params (CurveShockOwner Owner,CurveShockDefault? Default)[] sources)=>
            CurveShockDefaults.Agree([..sources.Select(s=>new CurveShockSource(s.Owner,s.Default))],tick);

        // Sources agree on the size they produce, not on how they state it.
        var agreed=Agree(N("0.005"),(hub,cent),(basis,new CurveShockDefault(CurveShockDefault.TradingTicks,null,2)));
        var stable=cent with{Stability=new("0.0200","0.040")};
        if(stable.Normalize().Stability!=new RelativeRiskStability("0.02","0.04"))
            throw new Exception("Relative stability tolerances must normalize as immutable policy facts.");
        var stableAgreement=Agree(N("0.005"),(hub,stable),(basis,cent with{Stability=new("0.02","0.04")}));
        if(stableAgreement.Stability!=new RelativeRiskStability("0.02","0.04"))
            throw new Exception("Shared-factor resolution must retain the agreed relative first/second derivative tolerances.");
        if(Agree(N("0.005"),(hub,stable),(basis,cent with{Stability=new("0.03","0.04")})).Status!=CurveShockResolution.Conflict||
            Agree(N("0.005"),(hub,stable),(basis,cent)).Status!=CurveShockResolution.Conflict)
            throw new Exception("Conflicting applicable relative policies must require a complete explicit factor override.");
        Refused(()=>(cent with{Stability=new("-0.01","0.1")}).Normalize());
        Refused(()=>(cent with{Stability=new("0.01","")}).Normalize());
        if((cent with{Stability=new("0","0")}).Normalize().Stability!=new RelativeRiskStability("0","0"))
            throw new Exception("Exact relative agreement is an explicit supported choice.");
        if(agreed.Status!=CurveShockResolution.Configured)throw new Exception("Equal sizes must agree.");
        Equal("0.01",agreed.Size);
        var conflict=Agree(N("0.005"),(hub,cent),(basis,threeTicks));
        if(conflict.Status!=CurveShockResolution.Conflict||conflict.Size is not null||!conflict.Reason!.Contains("differ",StringComparison.Ordinal))
            throw new Exception("Different sizes must be reported as a conflict without a size.");
        var missing=Agree(N("0.005"),(hub,cent),(basis,null));
        if(missing.Status!=CurveShockResolution.Missing||missing.Size is not null||missing.MissingSources.Single()!=basis)
            throw new Exception("A source without a default must be named and leave the coordinate without a size.");
        var unresolved=Agree(null,(custom,threeTicks));
        if(unresolved.Status!=CurveShockResolution.Invalid||unresolved.Size is not null)
            throw new Exception("Ticks on a coordinate without a trading tick must be reported, never sized.");
        Equal("0.01",Agree(null,(custom,cent)).Size);
        // A coordinate is shocked by its sources; none means the request is malformed, not that a default applies.
        try{CurveShockDefaults.Agree([],N("0.005"));throw new Exception("A coordinate needs its sources.");}
        catch(MarketDataException error)when(error.Code=="curve_shock_owner"){}
        // A consumer that needs the size gets a structured refusal.
        try{_=missing.Require();throw new Exception("A missing default must refuse a size.");}
        catch(MarketDataException error)when(error.Code=="curve_shock_default_missing"){}
        try{_=conflict.Require();throw new Exception("A conflict must refuse a size.");}
        catch(MarketDataException error)when(error.Code=="curve_shock_default_conflict"){}
        Equal("0.01",agreed.Require());
        // A model declares 0.013 price steps, the market trades in 0.005 ticks: two steps
        // span six ticks (0.030), four span eleven (0.055). Without a model, use exactly
        // the configured fallback tick count. A fixed bump is never enlarged implicitly.
        var model=new CurveShockDefault("model_price_steps",null,3){PriceSteps=2};
        Equal("0.03",model.Size(N("0.005"),N("0.013")));
        Equal("0.055",(model with{PriceSteps=4}).Size(N("0.005"),N("0.013")));
        Equal("0.015",model.Size(N("0.005"),null));
        Equal("0.026",model.Size(null,N("0.013")));
        Refused(()=>model.Size(null,null));
        Refused(()=>(model with{Ticks=null}).Normalize());
        Refused(()=>(model with{PriceSteps=3}).Normalize());
        Refused(()=>(cent with{PriceSteps=2}).Normalize());
        Refused(()=>cent.Size(N("0.005"),N("0.013")));
        Refused(()=>threeTicks.Size(N("0.005"),N("0.013")));
        Console.WriteLine("Curve shock defaults passed.");
    }
}
