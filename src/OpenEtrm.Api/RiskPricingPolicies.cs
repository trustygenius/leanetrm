using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;

namespace OpenEtrm.Api;

internal sealed record RiskPricingPolicyChoice(string Id,string Label,PortfolioValuationPolicy PricingPolicy,bool WholeBooksOnly);
internal sealed record RiskPricingSetup(ImmutableArray<RiskPricingPolicyChoice> PricingPolicies,string SelectedPricingPolicyId);

// These are executable choices for ordinary Risk setup. Calculation requests
// retain their full policy; an identity never replaces that financial contract.
internal static class RiskPricingPolicies
{
    internal static PortfolioValuationPolicy Base=>PortfolioRiskPreview.AccountingPricingPolicy;
    internal static PortfolioValuationPolicy SurfaceBound=>Base with{FuturesOptions=FuturesOptionValuationPolicy.SurfaceBound};
    internal static PortfolioValuationPolicy NativeGas=>Base with{GasOwned=new(GasOwnedValuationPolicy.Version,
        GasOwnedValuationPolicy.WholeBooks,GasOwnedValuationPolicy.CurrencyDefault,RateDiscountTiming.Version)};
    internal static PortfolioValuationPolicy CurveHeatRate=>Base with{HeatRateCalls=HeatRateCallValuationPolicy.CurveMarks};
    internal static PortfolioValuationPolicy SurfaceCurveHeatRate=>SurfaceBound with{HeatRateCalls=HeatRateCallValuationPolicy.CurveMarks};
    internal static PortfolioValuationPolicy GasCurveHeatRate=>NativeGas with{HeatRateCalls=HeatRateCallValuationPolicy.CurveMarks};

    internal static ImmutableArray<RiskPricingPolicyChoice> Choices(bool canReadGas,bool wholeBooks,bool crudeInStore=false)
    {
        var result=ImmutableArray.CreateBuilder<RiskPricingPolicyChoice>();
        result.Add(new("base","Contractual positions",Base,false));
        result.Add(new("surface-bound-v1","Contractual positions (surface-backed option volatility)",SurfaceBound,false));
        result.Add(new("curve-heat-rate-v1","Contractual positions (curve-mark heat-rate volatility)",CurveHeatRate,false));
        result.Add(new("surface-curve-heat-rate-v1","Contractual positions (surface-backed options and curve-mark heat-rate volatility)",SurfaceCurveHeatRate,false));
        if(canReadGas&&wholeBooks){result.Add(new("native-gas-v1","Contractual positions and independent gas holdings",NativeGas,true));
            result.Add(new("native-gas-curve-heat-rate-v1","Contractual positions and gas holdings (curve-mark heat-rate volatility)",GasCurveHeatRate,true));}
        return crudeInStore?[..result.Select(choice=>choice with{Id=choice.Id+"-crude-in-store-v1",Label=choice.Label+", with crude in store",
            PricingPolicy=choice.PricingPolicy.ForCrudeInStore(true)})]:result.ToImmutable();
    }

    internal static bool Same(PortfolioValuationPolicy left,PortfolioValuationPolicy right)=>
        JsonNode.DeepEquals(JsonSerializer.SerializeToNode(left,RiskJobs.Json),JsonSerializer.SerializeToNode(right,RiskJobs.Json));

    internal static PortfolioValuationPolicy Resolve(PortfolioValuationPolicy? selected,bool canReadGas,ImmutableArray<Guid>? trades)
    {
        if(selected is null)return Base;
        PortfolioValuation.ValidatePolicy(selected);
        if(selected.CrudeOwned is not null)return Resolve(selected.ForCrudeInStore(false),canReadGas,trades).ForCrudeInStore(true);
        if(Same(selected,Base))return Base;
        if(Same(selected,SurfaceBound))return SurfaceBound;
        if(Same(selected,CurveHeatRate))return CurveHeatRate;
        if(Same(selected,SurfaceCurveHeatRate))return SurfaceCurveHeatRate;
        if(!Same(selected,NativeGas)&&!Same(selected,GasCurveHeatRate))
            throw new MarketDataException("risk_pricing_policy","Select one exact pricing policy offered by ordinary Risk setup.");
        if(trades is not null)
            throw new MarketDataException("gas_owned_scope","Independent gas ownership requires the complete book scope. Select contractual pricing for individual trades.");
        if(!canReadGas)throw new PreviewDeniedException();
        return Same(selected,GasCurveHeatRate)?GasCurveHeatRate:NativeGas;
    }

    internal static string? StatedId(JsonNode? report)
    {
        if(report is not JsonObject value||!PortfolioRiskPreview.IsExactRationalReport(value)||value["inputs"] is not JsonObject inputs||inputs["pricingPolicy"] is not {} policy)return null;
        foreach(var choice in Choices(true,true).Concat(Choices(true,true,true)))
            if(JsonNode.DeepEquals(policy,JsonSerializer.SerializeToNode(choice.PricingPolicy,RiskJobs.Json)))return choice.Id;
        return null;
    }

    internal static void RequireScopePolicy(PortfolioRiskCatalogRequest scope,PortfolioValuationPolicy policy)
    {
        if(scope is not null&&scope.PricingPolicy is {} selected&&!Same(selected,policy))
            throw new MarketDataException("risk_pricing_policy","The scope and calculation must identify the same complete pricing policy.");
    }
}
