using System.Text.Json.Serialization;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Trading;

// Exact calibrated input, retaining up to 30 decimal places without imposing a
// model's numerical type on the common valuation contract.
public sealed record VolatilityInput
{
    public const string Annualized="annualized_decimal_volatility_exact_series_v1";
    public const string CurveTermStructureSource="curve_term_structure_v1";
    public const string SurfaceAtmForwardSource="surface_atm_forward_v1";
    public const string SurfaceOffAnchorSource="surface_off_anchor_v1";
    private readonly Guid? surfaceId;
    private readonly DateOnly? bucketMonth;
    private readonly string? sourceKind;
    public Guid Id{get;}
    public string Value{get;}
    public string Convention{get;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SurfaceId
    {
        get=>surfaceId;
        init
        {
            if(value==Guid.Empty)throw new MarketDataException("volatility_input","A volatility surface identity must be non-empty when stated.");
            surfaceId=value;
        }
    }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? BucketMonth
    {
        get=>bucketMonth;
        init
        {
            if(value is {} month&&(month==default||month.Day!=1||month<new DateOnly(1901,1,1)||month>=new DateOnly(2200,1,1)))
                throw new MarketDataException("volatility_input","A volatility bucket month must be the first day of a supported calendar month (1901-01 to 2199-12).");
            bucketMonth=value;
        }
    }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceKind
    {
        get=>sourceKind;
        init
        {
            if(value is not null and not CurveTermStructureSource and not SurfaceAtmForwardSource and not SurfaceOffAnchorSource)
                throw new MarketDataException("volatility_input",$"Unsupported volatility input source kind '{value}'.");
            sourceKind=value;
        }
    }
    [JsonIgnore]
    public Options.SurfaceSliceTransport? Transport{get;init;}
    public VolatilityInput(Guid id,string value,string convention)
    {
        if(id==Guid.Empty||convention!=Annualized||value is null||value.Length>60||
            !SignedRatio.TryParse(value,out var ratio)||ratio.Numerator.Sign<0||ratio.Format(30,MidpointRounding.ToEven)!=value)
            throw new MarketDataException("volatility_input","Supply an exact nonnegative annualized series volatility with at most 30 decimal places.");
        Id=id;Value=value;Convention=convention;
    }
    public void RequireOffset(ExactDecimal offset)
    {
        SignedRatio.TryParse(offset.ToString(),out var shift);
        if((Ratio+shift).Numerator.Sign<0)throw new MarketDataException("scenario_volatility","A shifted volatility cannot be negative.");
    }
    public void RequireShift(ExactDecimal size,string convention)
    {
        if(convention==Calculation.VolatilityShift.ParentAdditive){RequireOffset(size);return;}
        if(convention==Calculation.VolatilityShift.ParentMultiplicative)
        {
            if(size.CompareTo(ExactDecimal.Parse("-1"))<=0)throw new MarketDataException("scenario_volatility","A relative volatility shift must keep (1 + shift) strictly positive.");
            return;
        }
        throw new MarketDataException("scenario_volatility","Unsupported volatility shift convention.");
    }
    internal SignedRatio Ratio {get{SignedRatio.TryParse(Value,out var ratio);return ratio;}}
}
