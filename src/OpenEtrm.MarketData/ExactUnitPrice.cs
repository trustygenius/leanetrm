using System.Numerics;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData;

// A quoted amount per the exact price unit. A mean retains its rational value;
// display formatting never rounds the retained calculation input.
public sealed record ExactUnitPrice
{
    private readonly SignedRatio value;
    private BigInteger numerator=>value.Numerator;
    private BigInteger denominator=>value.Denominator;
    public PriceUnit Unit {get;}
    public string Numerator=>numerator.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string Denominator=>denominator.ToString(System.Globalization.CultureInfo.InvariantCulture);
    internal BigInteger NumeratorValue=>numerator;
    internal BigInteger DenominatorValue=>denominator;
    private ExactUnitPrice(BigInteger value,BigInteger divisor,PriceUnit unit)
    {
        if(divisor<=0)throw new MarketDataException("numeric_division","A quoted rational amount needs a positive divisor.");
        this.value=new(value,divisor);Unit=unit;
    }
    private ExactUnitPrice(SignedRatio value,PriceUnit unit) { this.value=value;Unit=unit; }
    // Report transport retains nonterminating prices without display rounding.
    public static ExactUnitPrice Parse(string value,PriceUnit unit)
    {
        var (n,d)=ExactNumberText.Parse(value);return new(n,d,unit);
    }
    internal SignedRatio Ratio=>value;
    public string ToExactString()=>ExactNumberText.Format(value);
    public static ExactUnitPrice FromPrice(UnitPrice price)=>FromExactDecimal(price.Value,price.Unit);
    internal static ExactUnitPrice FromExactDecimal(ExactDecimal value,PriceUnit unit)=>
        value.TryGetScaledInt128(out var fast)
            ? new(new SignedRatio(fast,ExactDecimal.WorkingScaleInt64),unit)
            : new(value.ScaledValue,ExactDecimal.WorkingScale,unit);
    internal static ExactUnitPrice FromFraction(BigInteger numerator,BigInteger denominator,PriceUnit unit)=>new(numerator,denominator,unit);
    internal ExactUnitPrice ScaleFraction(BigInteger factor,BigInteger divisor)
    {
        if(divisor<=0)throw new MarketDataException("numeric_division","A quoted rational amount needs a positive divisor.");
        var result=new ExactUnitPrice(value * new SignedRatio(factor,divisor),Unit);
        if(!result.value.IsInline)RequireFractionRange(result.numerator,result.denominator);
        return result;
    }
    internal static void RequireFractionRange(BigInteger numerator,BigInteger denominator)
    {if(numerator.GetBitLength()>4096||denominator.GetBitLength()>4096)throw new MarketDataException("numeric_range","The compounded exact price exceeds the supported 4096-bit bound.");}
    public ExactUnitPrice Add(ExactUnitPrice other)
    {
        if(Unit!=other.Unit)throw new MarketDataException("unit_mismatch","Curve aggregation requires identical price units.");
        return new(value+other.value,Unit);
    }
    public ExactUnitPrice Subtract(ExactUnitPrice other)
    {
        if(Unit!=other.Unit)throw new MarketDataException("unit_mismatch","Price arithmetic requires identical price units.");
        return new(value-other.value,Unit);
    }
    public ExactUnitPrice Divide(int count)=>count>0?new(value / (Int128)count,Unit):throw new MarketDataException("numeric_division","An average requires observations.");
    public ExactUnitPrice Scale(ExactDecimal weight)
    {
        if(weight.IsZero||value.IsZero)return new(SignedRatio.Zero,Unit);
        if(weight.TryGetScaledInt128(out var fast))
            return fast==ExactDecimal.WorkingScaleInt64?this:new(value * new SignedRatio(fast,ExactDecimal.WorkingScaleInt64),Unit);
        return new(value * new SignedRatio(weight.ScaledValue,ExactDecimal.WorkingScale),Unit);
    }
    public ExactUnitPrice Divide(ExactDecimal divisor)
    {
        if(divisor.Sign<=0)throw new MarketDataException("numeric_division","A curve average requires a positive divisor.");
        if(divisor.TryGetScaledInt128(out var fast))
            return fast==ExactDecimal.WorkingScaleInt64?this:new(value * new SignedRatio(ExactDecimal.WorkingScaleInt64,fast),Unit);
        return new(value * new SignedRatio(ExactDecimal.WorkingScale,divisor.ScaledValue),Unit);
    }
    public ExactMoney ExactTimes(Quantity quantity)
    {
        if(quantity.Specification!=Unit.Quantity)
            throw new MarketDataException("quantity_mismatch","A curve price requires its exact quantity basis.");
        var qtyRatio=quantity.Amount.TryGetScaledInt128(out var qFast)
            ?new SignedRatio(qFast,ExactDecimal.WorkingScaleInt64)
            :new SignedRatio(quantity.Amount.ScaledValue,ExactDecimal.WorkingScale);
        var multRatio=Unit.Multiplier.TryGetScaledInt128(out var mFast)
            ?new SignedRatio(mFast,ExactDecimal.WorkingScaleInt64)
            :new SignedRatio(Unit.Multiplier.ScaledValue,ExactDecimal.WorkingScale);
        return ExactMoney.FromRatio(value*qtyRatio*multRatio,Unit.Currency);
    }
    internal ExactDecimal ToExactDecimal()=>
        value.TryScaleToInt128(ExactDecimal.WorkingScaleInt64,out var inlineValue,out var overflowValue) switch
        {
            ScaleToInt128Status.Inline => ExactDecimal.FromScaled(inlineValue),
            ScaleToInt128Status.Overflow => ExactDecimal.FromScaled(overflowValue),
            _ => throw new MarketDataException("precision_loss","A rational curve price requires an explicit rounding policy before working-decimal projection.")
        };
    internal void RequireQuoteExact(QuoteSpecification specification,PriceUnit quoteUnit)
    {
        var exact=ToExactDecimal();
        if(Unit!=quoteUnit)
            throw new MarketDataException("unit_mismatch","Calculated price must retain the exact selected quote unit.");
        if(exact.CompareTo(specification.Minimum)<0||exact.CompareTo(specification.Maximum)>0)
            throw new MarketDataException("price_domain","Calculated value lies outside the declared domain.");
    }
    public UnitPrice ToUnitPriceExact()=>new(ToExactDecimal(),Unit);
    public string Format(AmountFormat format)=>format.FormatFraction(numerator,denominator);
}
