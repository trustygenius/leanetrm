using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Risk;

namespace OpenEtrm.Api;

// Presence selects a new contract. Legacy requests continue to state their absolute bumps.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveRiskSettingsSelection([property:JsonRequired]string Version,
    [property:JsonRequired]ImmutableArray<CurveBumpRequest> Overrides)
{
    public const string Version1="configured_curve_risk_v1";
}

public sealed record CurveRiskSettingsReceipt(CurveRiskAxisRequest Factor,string AxisId,string Selection,string Size,
    string Convention,PriceUnit Unit,string? TradingTick,string? ModelPriceStep,ImmutableArray<CurveShockOwner> Owners,
    ImmutableArray<CurveRiskSettingsSource> Sources)
{public InputKey? QuoteInput{get;init;}public RelativeRiskStability? Stability{get;init;}}

internal static class CurveRiskSettings
{
    internal sealed record NativeOffer(CurveRiskAxisRequest Factor,string AxisId,PriceUnit Unit,CurveShockSizing.ShockDefaultOffer ShockDefault);
    internal static async Task<ImmutableArray<NativeOffer>> NativeOffers(PreviewDatabase database,NpgsqlConnection connection,
        ScheduleContext context,DateTimeOffset at,ImmutableArray<QuoteFactor> factors,ImmutableDictionary<InputKey,ExactDecimal> modelSteps,CancellationToken ct)
    {
        if(factors.IsEmpty)return [];
        var owners=factors.SelectMany(f=>f.Curves).Distinct().Select(c=>(CurveShockOwner)new NativeCurveShockOwner(c)).ToImmutableArray();
        var states=(await new CurveShockDefaultStore(database).Read(connection,null,new(context,at,owners),ct)).ToDictionary(s=>s.Stated);
        return [..factors.Select(f=>new NativeOffer(NativeAxis(f),NativeAxisId(f.Input),f.Unit,
            CurveShockSizing.Offer(f.Curves.Select(c=>states[new NativeCurveShockOwner(c)]),(f.TradingTick,false),
                modelSteps.TryGetValue(f.Input,out var step)?step:null)))];
    }
    private static string NativeAxisId(InputKey input)=>"native_quote_"+Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input,RiskJobs.Json)));
    private static CurveRiskAxisRequest NativeAxis(QuoteFactor factor)=>new("market_quote",new("contract",
        factor.Curves.OrderBy(c=>c.Revision.CatalogId).ThenBy(c=>c.Revision.RevisionId).ThenBy(c=>c.Code,StringComparer.Ordinal).First(),Contract:factor.Contract));
    // Drafts and Options declare native quote inputs directly. They use the same
    // owner lookup, source-policy agreement and fixed/model sizing as portfolio axes.
    internal static async Task<ImmutableArray<CurveRiskSettingsReceipt>> ResolveNative(PreviewDatabase database,NpgsqlConnection connection,
        ScheduleContext context,DateTimeOffset at,ImmutableArray<QuoteFactor> factors,
        ImmutableDictionary<InputKey,ExactDecimal> modelSteps,CurveRiskSettingsSelection selection,CancellationToken ct)
    {
        if(selection.Version!=CurveRiskSettingsSelection.Version1||selection.Overrides.IsDefault||selection.Overrides.Any(b=>b is null)||
            factors.Select(f=>f.Input).Distinct().Count()!=factors.Length||factors.Any(f=>f.Curves.IsDefaultOrEmpty))
            throw new MarketDataException("risk_settings","Select exact distinct native factors and a complete configured settings selection.");
        var overrides=new Dictionary<InputKey,ExactDecimal>();
        foreach(var supplied in selection.Overrides)
        {
            var target=supplied.Factor?.Target;
            var matched=target is null?[]:factors.Where(f=>f.Contract==target.Contract&&f.Curves.Contains(target.Curve)).ToArray();
            if(supplied.Factor?.Coordinate!="market_quote"||target is not{Kind:"contract",Points:null,From:null,To:null,Convention:null}||matched.Length!=1||
                supplied.Convention!=ConnectedRiskBump.Convention||!overrides.TryAdd(matched[0].Input,ExactDecimal.Parse(supplied.Size)))
                throw new MarketDataException("risk_settings_override","A native override must select exactly one declared quoted contract in its native unit.");
        }
        if(factors.IsEmpty)return [];
        var offers=(await NativeOffers(database,connection,context,at,factors,modelSteps,ct)).ToDictionary(o=>o.AxisId);
        return [..factors.Select(factor=>
        {
            var own=factor.Curves.Select(c=>(CurveShockOwner)new NativeCurveShockOwner(c)).ToImmutableArray();
            var offer=offers[NativeAxisId(factor.Input)].ShockDefault;
            var overridden=overrides.TryGetValue(factor.Input,out var stated);
            var size=SelectedSize(offer,overridden?stated:null,factor.Input.Series.Id.ToString());
            return new CurveRiskSettingsReceipt(NativeAxis(factor),NativeAxisId(factor.Input),overridden?"override":"configured",size.ToString(),ConnectedRiskBump.Convention,
                factor.Unit,offer.TradingTick,offer.ModelPriceStep,own,overridden?[]:offer.Sources){QuoteInput=factor.Input,Stability=overridden?null:offer.Stability};
        })];
    }

    private static ExactDecimal SelectedSize(CurveShockSizing.ShockDefaultOffer offer,ExactDecimal? supplied,string label)
    {
        if(supplied is null&&(offer.Status!=CurveShockResolution.Configured||offer.Size is null))
            throw new MarketDataException("risk_settings_"+offer.Status,$"{label}: {offer.Reason} Configure its curves or supply an explicit factor override.");
        var size=supplied??ExactDecimal.Parse(offer.Size!);
        _=new CurveShockDefault(CurveShockDefault.Absolute,size.ToString(),null).Size(null);
        if(offer.ModelPriceStep is {} step&&size.CompareTo(ExactDecimal.Parse(step)*ExactDecimal.Parse("2"))<0)
            throw new MarketDataException("risk_bump",$"{label}: the selected fixed bump is smaller than two declared model price steps.");
        return size;
    }

    internal static void ValidateNative(ImmutableArray<QuoteFactor> factors,ImmutableDictionary<InputKey,ExactDecimal> steps,
        ImmutableArray<CurveRiskSettingsReceipt> receipts)
    {
        if(receipts.IsDefault||receipts.Length!=factors.Length||receipts.Select(r=>r.QuoteInput).Distinct().Count()!=receipts.Length)
            throw new MarketDataException("risk_settings_receipt","Retain exactly one settings receipt for every native price input.");
        foreach(var factor in factors)
        {
            var receipt=receipts.SingleOrDefault(r=>r.QuoteInput==factor.Input);
            var step=steps.TryGetValue(factor.Input,out var value)?(ExactDecimal?)value:null;
            if(receipt is null||receipt.AxisId!=NativeAxisId(factor.Input)||receipt.Factor!=NativeAxis(factor)||
                receipt.Unit!=factor.Unit||receipt.TradingTick!=factor.TradingTick.ToString()||receipt.ModelPriceStep!=step?.ToString()||
                receipt.Convention!=ConnectedRiskBump.Convention||receipt.Owners.IsDefault||
                !receipt.Owners.ToHashSet().SetEquals(factor.Curves.Select(c=>(CurveShockOwner)new NativeCurveShockOwner(c))))
                throw new MarketDataException("risk_settings_receipt","Replay must preserve the native input, all direct owners, units and model resolution.");
            var size=ExactDecimal.Parse(receipt.Size);
            _=new CurveShockDefault(CurveShockDefault.Absolute,receipt.Size,null).Size(null);
            if(step is {} resolution&&size.CompareTo(resolution*ExactDecimal.Parse("2"))<0)
                throw new MarketDataException("risk_settings_receipt","The retained fixed bump is below the declared model resolution.");
            if(receipt.Selection=="override")
            {
                if(receipt.Sources.IsDefault||!receipt.Sources.IsEmpty||receipt.Stability is not null)throw new MarketDataException("risk_settings_receipt","An override cannot claim configured provenance.");
            }
            else if(receipt.Selection=="configured")
            {
                if(receipt.Sources.IsDefaultOrEmpty||receipt.Sources.Any(s=>s is null||s.Owner is null||s.Id is null||s.Revision is null||s.Default is null))
                    throw new MarketDataException("risk_settings_receipt","Configured native settings need exact source revisions.");
                var agreed=CurveShockDefaults.Agree([..receipt.Sources.Select(s=>new CurveShockSource(s.Owner,s.Default))],factor.TradingTick,step);
                if(agreed.Status!=CurveShockResolution.Configured||agreed.Size!=size||agreed.Stability!=receipt.Stability)
                    throw new MarketDataException("risk_settings_receipt","Pinned native policies must reproduce the admitted amount and tolerances.");
            }
            else throw new MarketDataException("risk_settings_receipt","Select configured settings or an explicit factor override.");
        }
    }
    internal static PortfolioRiskPreview.Prepared Replay(PortfolioRiskPreview.Prepared prepared,ImmutableArray<CurveRiskSettingsReceipt> receipts,CancellationToken ct)
    {
        var bumps=prepared.Request.Historical is not null?prepared.HistoricalComparisonBumps:
            prepared.Joint is null?prepared.Bumps:prepared.Joint.Axes.Where(a=>a.Bump is not null).Select(a=>a.Bump!).ToImmutableArray();
        ValidateReplay(prepared.Portfolio,bumps,receipts,ct,prepared.Stress,prepared.VolatilityStress);
        if((prepared.Request.Parametric?.PriceSettings??prepared.Request.Historical?.Comparison?.PriceSettings) is {} selected)
            ValidateReceiptSelection(selected,receipts,factor=>CurveRiskAxes.Resolve(prepared.Portfolio,factor,ct).Id);
        if(prepared.Joint is {} joint)
            foreach(var axis in joint.Axes.Where(a=>a.Bump is not null))
                if(receipts.Single(r=>r.AxisId==axis.Bump!.Axis.Id).Stability is {} stability&&
                    (axis.DeltaTolerance.Relative!=ExactDecimal.Parse(stability.First)||axis.GammaTolerance.Relative!=ExactDecimal.Parse(stability.Second)))
                    throw new MarketDataException("risk_settings_receipt","Replay must keep the admitted relative derivative tolerances.");
        return prepared with{PriceSettings=receipts};
    }
    internal static void ValidateReceiptSelection(CurveRiskSettingsSelection selection,ImmutableArray<CurveRiskSettingsReceipt> receipts,
        Func<CurveRiskAxisRequest,string> resolve)
    {
        if(selection.Version!=CurveRiskSettingsSelection.Version1||selection.Overrides.IsDefault||receipts.IsDefault||
            selection.Overrides.Length!=receipts.Count(r=>r.Selection=="override")||receipts.Select(r=>r.AxisId).Distinct().Count()!=receipts.Length)
            throw new MarketDataException("risk_settings_receipt","Retained settings must keep every requested override exactly once.");
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var supplied in selection.Overrides)
        {
            if(supplied?.Factor is null)throw new MarketDataException("risk_settings_receipt","Retained overrides require exact factors.");
            var axis=resolve(supplied.Factor);var receipt=receipts.SingleOrDefault(r=>r.AxisId==axis);
            if(!seen.Add(axis)||receipt is null||receipt.Selection!="override"||supplied.Convention!=receipt.Convention||
                ExactDecimal.Parse(supplied.Size)!=ExactDecimal.Parse(receipt.Size))
                throw new MarketDataException("risk_settings_receipt","The retained request's override differs from its admitted factor or size.");
        }
    }
    internal static void ValidateReplay(PortfolioValuation.Prepared portfolio,ImmutableArray<PortfolioCurveBump> bumps,
        ImmutableArray<CurveRiskSettingsReceipt> receipts,CancellationToken ct,ImmutableArray<PortfolioCurveShift> stress=default,
        ImmutableArray<PortfolioVolSurfaceShift> volatilityStress=default)
    {
        if(receipts.IsDefault||receipts.Length!=bumps.Length||receipts.Select(r=>r.AxisId).Distinct().Count()!=receipts.Length)
            throw new MarketDataException("risk_settings_receipt","Retain exactly one settings receipt for every price axis.");
        var steps=PortfolioRiskPreview.ModelSteps(portfolio,[..bumps.Select(b=>b.Axis)],stress.IsDefault?[]:stress,volatilityStress.IsDefault?[]:volatilityStress,ct);
        foreach(var receipt in receipts)
        {
            var bump=bumps.SingleOrDefault(b=>b.Axis.Id==receipt.AxisId);
            if(bump is null||receipt.Convention!=ConnectedRiskBump.Convention||receipt.Size!=bump.Size.ToString()||receipt.Unit!=bump.Axis.Unit||
                receipt.QuoteInput!=bump.Axis.Quote?.Input||
                receipt.TradingTick!=CurveShockSizing.Tick(portfolio,bump.Axis).Tick?.ToString()||
                receipt.Owners.IsDefault||!receipt.Owners.ToHashSet().SetEquals(CurveShockSizing.Owners(portfolio,bump.Axis))||
                receipt.ModelPriceStep!=steps.GetValueOrDefault(receipt.AxisId)?.ToString()||
                CurveRiskAxes.Resolve(portfolio,receipt.Factor,ct).Id!=bump.Axis.Id)
                throw new MarketDataException("risk_settings_receipt","Replay requires the admitted axis, native size, unit and declared model resolution.");
            if(receipt.Selection=="override")
            {if(receipt.Sources.IsDefault||!receipt.Sources.IsEmpty||receipt.Stability is not null)throw new MarketDataException("risk_settings_receipt","Overrides do not claim configured settings sources or relative tolerances.");}
            else if(receipt.Selection=="configured")
            {
                if(receipt.Sources.IsDefaultOrEmpty||receipt.Sources.Any(s=>s.Id is null||s.Default is null||s.Revision is null))
                    throw new MarketDataException("risk_settings_receipt","Configured settings require exact immutable source revisions.");
                var resolved=CurveShockDefaults.Agree([..receipt.Sources.Select(s=>new CurveShockSource(s.Owner,s.Default))],
                    receipt.TradingTick is {} tick?ExactDecimal.Parse(tick):null,steps.GetValueOrDefault(receipt.AxisId));
                if(resolved.Status!=CurveShockResolution.Configured||resolved.Size!=bump.Size||resolved.Stability!=receipt.Stability)
                    throw new MarketDataException("risk_settings_receipt","The pinned settings do not resolve to the admitted bump.");
            }
            else throw new MarketDataException("risk_settings_receipt","Select configured settings or an explicit override.");
        }
    }
    internal static async Task<ImmutableArray<CurveRiskSettingsReceipt>> Resolve(PreviewDatabase database,NpgsqlConnection connection,
        PortfolioValuation.Prepared portfolio,DateTimeOffset at,ImmutableArray<PortfolioRiskAxis> axes,CurveRiskSettingsSelection selection,
        CancellationToken ct,ImmutableArray<PortfolioCurveShift> stress=default,ImmutableArray<PortfolioVolSurfaceShift> volatilityStress=default)
    {
        if(selection.Version!=CurveRiskSettingsSelection.Version1||selection.Overrides.IsDefault||selection.Overrides.Any(b=>b is null)||
            axes.Select(a=>a.Id).Distinct().Count()!=axes.Length)
            throw new MarketDataException("risk_settings","Select configured curve settings with an explicit distinct override list.");
        var overrides=new Dictionary<string,ExactDecimal>(StringComparer.Ordinal);
        foreach(var supplied in selection.Overrides)
        {
            var axis=CurveRiskAxes.Resolve(portfolio,supplied.Factor,ct);var size=ExactDecimal.Parse(supplied.Size);
            if(!axes.Any(a=>a.Id==axis.Id)||!overrides.TryAdd(axis.Id,size)||size.CompareTo(default)<=0||supplied.Convention!=ConnectedRiskBump.Convention)
                throw new MarketDataException("risk_settings_override","Each override must select one requested factor and a positive absolute native bump.");
            _=size.DivideExact(ExactDecimal.Parse("2"));
        }
        var offers=await CurveShockSizing.Offers(database,connection,portfolio,at,axes,ct,stress,volatilityStress);
        return [..axes.Select(axis=>
        {
            var offer=offers[axis.Id];var overridden=overrides.TryGetValue(axis.Id,out var size);
            size=SelectedSize(offer,overridden?size:null,axis.Label);
            return new CurveRiskSettingsReceipt(axis.Request,axis.Id,overridden?"override":"configured",size.ToString(),ConnectedRiskBump.Convention,
                axis.Unit,offer.TradingTick,offer.ModelPriceStep,CurveShockSizing.Owners(portfolio,axis),overridden?[]:offer.Sources)
                {QuoteInput=axis.Quote?.Input,Stability=overridden?null:offer.Stability};
        })];
    }
}
