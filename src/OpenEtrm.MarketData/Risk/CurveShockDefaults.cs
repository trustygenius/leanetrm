using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace OpenEtrm.MarketData.Risk;

// D502: the curve whose coordinate a price shock moves owns that shock's default size. These identities are the
// persisted owners: a seeded curve in its market revision, an exact curve-definition version or an exact custom-curve version.
[JsonPolymorphic(TypeDiscriminatorPropertyName="kind")]
[JsonDerivedType(typeof(NativeCurveShockOwner),"native_curve")]
[JsonDerivedType(typeof(DefinedCurveShockOwner),"defined_curve")]
[JsonDerivedType(typeof(CustomCurveShockOwner),"custom_curve")]
public abstract record CurveShockOwner;
public sealed record NativeCurveShockOwner(CurveKey Curve):CurveShockOwner;
public sealed record DefinedCurveShockOwner(Guid CatalogId,Guid DefinitionId,int Version):CurveShockOwner;
public sealed record CustomCurveShockOwner(Guid CatalogId,Guid CurveId,int Version):CurveShockOwner;

// Immutable policy provenance shared by the portfolio and listed-option reports.
public sealed record CurveRiskSettingsSource(CurveShockOwner Owner,int? Revision,CurveShockDefault? Default,DateTimeOffset? EffectiveAt,DateTimeOffset? KnownAt)
{public Guid? Id{get;init;}}
public sealed record NativeCurveRiskSettings(InputKey Input,string Selection,string Size,PriceUnit Unit,
    string? TradingTick,string? ModelPriceStep,ImmutableArray<CurveShockOwner> Owners,ImmutableArray<CurveRiskSettingsSource> Sources,
    RelativeRiskStability? Stability);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RelativeRiskStability([property:JsonRequired]string First,[property:JsonRequired]string Second)
{
    public RelativeRiskStability Normalize()
    {
        if(First is null||Second is null)throw new MarketDataException("curve_shock_default","State both relative stability tolerances.");
        try
        {
            var first=ExactDecimal.Parse(First);var second=ExactDecimal.Parse(Second);
            if(first.CompareTo(default)<0||second.CompareTo(default)<0)throw new MarketDataException("curve_shock_default","Relative stability tolerances must be nonnegative.");
            return new(first.ToString(),second.ToString());
        }
        catch(MarketDataException error){throw new MarketDataException("curve_shock_default","State both nonnegative relative stability tolerances as exact decimals.",error);}
    }
}

/// <summary>A curve's default price shock: an exact positive amount in the curve's own price unit, or a whole number of
/// the shocked quote's trading ticks. It sizes the symmetric bumps of a risk run; it is not a shock itself.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveShockDefault(string Basis,string? Amount,int? Ticks)
{
    public const string Absolute="absolute",TradingTicks="trading_ticks",ModelPriceSteps="model_price_steps";
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? PriceSteps{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public RelativeRiskStability? Stability{get;init;}
    public const int MaximumTicks=1000;
    private static readonly ExactDecimal Two=ExactDecimal.Parse("2"),Bound=ExactDecimal.Parse("500000000000000000000000");

    /// <summary>The validated default, with its amount in canonical decimal text.</summary>
    public CurveShockDefault Normalize()
    {
        var stability=Stability?.Normalize();
        switch(Basis)
        {
            case Absolute when Amount is not null&&Ticks is null&&PriceSteps is null:
                var amount=Number(Amount);
                RequireSize(amount);
                return this with{Amount=amount.ToString(),Stability=stability};
            case TradingTicks when Amount is null&&Ticks is >=1 and <=MaximumTicks&&PriceSteps is null:
            case ModelPriceSteps when Amount is null&&Ticks is >=1 and <=MaximumTicks&&PriceSteps is 2 or 4:
                return this with{Stability=stability};
            default:
                throw Invalid($"State an absolute amount, 1 to {MaximumTicks} trading ticks, or two/four model price steps with an explicit fallback tick count.");
        }
    }

    /// <summary>The bump this default gives a coordinate quoted with <paramref name="tradingTick"/>; a computed output has none.</summary>
    public ExactDecimal Size(ExactDecimal? tradingTick,ExactDecimal? modelPriceStep=null)
    {
        var selected=Normalize();
        if(modelPriceStep is {} invalid&&invalid.CompareTo(default)<=0)
            throw Invalid("A declared model price step must be positive.");
        ExactDecimal size;
        try
        {
            if(selected.Basis==Absolute)size=ExactDecimal.Parse(selected.Amount!);
            else if(selected.Basis==ModelPriceSteps&&modelPriceStep is {} step)
                size=tradingTick is {} tick?new PnlFactorBump(selected.Ticks!.Value,selected.PriceSteps).Size(tick,step):
                    step*ExactDecimal.Parse(selected.PriceSteps!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            else if(tradingTick is {} tick&&tick.CompareTo(default)>0)
                size=ExactDecimal.Parse(selected.Ticks!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))*tick;
            else throw Invalid("This coordinate has no trading tick or selected model step; state an absolute amount.");
        }
        catch(MarketDataException error)when(error.Code!="curve_shock_default")
        {throw new MarketDataException("curve_shock_default","The selected sizing policy gives no valid exact size.",error);}
        RequireSize(size);
        if(modelPriceStep is {} declared&&size.CompareTo(declared+declared)<0)
            throw Invalid("The fixed bump is smaller than two declared model price steps; configure a larger bump or explicitly select model price steps.");
        return size;
    }

    private static ExactDecimal Number(string text)
    {
        try{return ExactDecimal.Parse(text);}
        catch(MarketDataException error){throw new MarketDataException("curve_shock_default","State the amount as a plain decimal with at most 18 fractional digits.",error);}
    }
    // Risk evaluates the half, nominal and double steps exactly; each must be representable and within the stored bound.
    private static void RequireSize(ExactDecimal size)
    {
        if(size.CompareTo(default)<=0)throw Invalid("A default shock must be positive.");
        // Twice the size stays within the stored exact-number range, as the database checks.
        if(size.CompareTo(Bound)>=0)throw Invalid("A default shock must be below 500,000,000,000,000,000,000,000.");
        try{_=size.DivideExact(Two);}
        catch(MarketDataException error){throw new MarketDataException("curve_shock_default","A default shock must have an exact half step.",error);}
    }
    private static MarketDataException Invalid(string message)=>new("curve_shock_default",message);
}

public sealed record CurveShockSource(CurveShockOwner Owner,CurveShockDefault? Default);

/// <summary>What one shocked coordinate's sources say about its size. Only <see cref="Configured"/> carries one.</summary>
public sealed record CurveShockResolution(string Status,ExactDecimal? Size,ImmutableArray<CurveShockOwner> MissingSources,string? Reason)
{
    public RelativeRiskStability? Stability{get;init;}
    public const string Configured="configured",Missing="missing",Conflict="conflict",Invalid="invalid";
    public ExactDecimal Require()=>Status switch
    {
        Configured=>Size!.Value,
        Missing=>throw new MarketDataException("curve_shock_default_missing",Reason!),
        Conflict=>throw new MarketDataException("curve_shock_default_conflict",Reason!),
        _=>throw new MarketDataException("curve_shock_default",Reason!)
    };
}

public static class CurveShockDefaults
{
    /// <summary>Every curve that publishes the shocked coordinate is a source. They must all state a default, and their
    /// defaults must give one size for the coordinate's trading tick; how each states it does not matter.</summary>
    public static CurveShockResolution Agree(ImmutableArray<CurveShockSource> sources,ExactDecimal? tradingTick,ExactDecimal? modelPriceStep=null)
    {
        if(sources.IsDefaultOrEmpty||sources.Any(s=>s?.Owner is null)||sources.Select(s=>s.Owner).Distinct().Count()!=sources.Length)
            throw new MarketDataException("curve_shock_owner","Name each distinct curve that publishes the shocked coordinate.");
        var missing=sources.Where(s=>s.Default is null).Select(s=>s.Owner).ToImmutableArray();
        if(!missing.IsEmpty)
            return new(CurveShockResolution.Missing,null,missing,missing.Length==sources.Length?"This coordinate's curve has no default shock; enter a size.":
                "Not every curve that publishes this coordinate has a default shock; enter a size.");
        var sizes=new List<ExactDecimal>();
        foreach(var source in sources)
        {
            try{sizes.Add(source.Default!.Size(tradingTick,modelPriceStep));}
            catch(MarketDataException error)when(error.Code=="curve_shock_default"){return new(CurveShockResolution.Invalid,null,[],error.Message);}
        }
        var policies=sources.Select(s=>s.Default!.Normalize().Stability).Distinct().ToArray();
        if(policies.Length>1)return new(CurveShockResolution.Conflict,null,[],"The curves that publish this coordinate have conflicting relative stability policies; supply a complete explicit factor override.");
        return sizes.Distinct().Count()==1?new(CurveShockResolution.Configured,sizes[0],[],null){Stability=policies[0]}:
            new(CurveShockResolution.Conflict,null,[],"The curves that publish this coordinate have default shocks that differ; enter a size.");
    }
}
