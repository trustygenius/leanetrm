using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolatilityRiskSettingsSelection([property:JsonRequired]string Version,[property:JsonRequired]string Selection)
{
    public const string Version1="configured_volatility_risk_v1";
}

public sealed record VolatilityRiskSettingsReceipt(VolSurfaceBumpRequest Requested,VolSurfaceBumpRequest Bump,string AxisId,
    ImmutableArray<Guid> InputIds,CurveVolShockDefaultRevision? CurveSource,VolSurfaceShockDefaultRevision? SurfaceSource,
    RelativeRiskStability? Stability);

internal static class VolatilityRiskSettings
{
    internal static async Task<VolatilityRiskSettingsReceipt> Resolve(PreviewDatabase database,NpgsqlConnection connection,
        PortfolioValuation.Prepared portfolio,DateTimeOffset at,PortfolioRiskPreview.VolatilityShockResolver resolver,
        VolSurfaceBumpRequest request,CancellationToken ct)
    {
        var selection=request.Settings;
        if(selection is not{Version:VolatilityRiskSettingsSelection.Version1,Selection:"configured" or "override"})throw Invalid();
        var target=resolver.ResolveTarget(request.Target);
        CurveVolShockDefaultRevision? curve=null;
        VolSurfaceShockDefaultRevision? surface=null;
        var compiled=request with{Settings=null};
        RelativeRiskStability? stability=null;
        if(selection.Selection=="configured")
        {
            if(request.Size!=""||request.Parameter is not null||request.Basis is not(VolSurfaceShockDefault.Absolute or VolSurfaceShockDefault.Relative))throw Invalid();
            var catalog=database.Manifest.CatalogId;var context=portfolio.Context.ContextId!.Value;
            if(target.IsCurveVol)
                curve=(await CurveVolShockDefaultStore.ReadActive(connection,catalog,context,at,
                    [new(catalog,target.DefinitionRevisionId,target.Curve!)],ct)).Single().Selected;
            else
                surface=(await VolSurfaceShockDefaultStore.ReadActive(connection,catalog,context,at,
                    [new(catalog,target.DefinitionId,target.DefinitionVersion)],ct)).Single().Selected;
            var policy=curve?.Default??surface?.Default??throw new MarketDataException("risk_settings_missing",
                "The selected volatility source has no risk settings at this context. Configure it or supply a complete explicit override.");
            if(request.Basis!=policy.Basis)throw new MarketDataException("risk_settings_conflict",
                "The requested volatility convention differs from its configured policy. Select that convention or an explicit override.");
            compiled=compiled with{Size=policy.Size().ToString()};stability=policy.Stability;
        }
        var bump=resolver.ResolveBump(compiled);
        compiled=new(bump.Target.Request,bump.Basis,bump.Size.ToString(),bump.Convention,bump.Parameter);
        var receipt=new VolatilityRiskSettingsReceipt(request,compiled,bump.Id,[..resolver.TouchedInputIds(target).Order()],curve,surface,stability);
        Validate(database.Manifest.CatalogId,resolver,bump,receipt);
        return receipt;
    }

    internal static void Validate(Guid catalog,PortfolioRiskPreview.VolatilityShockResolver resolver,PortfolioVolSurfaceBump bump,
        VolatilityRiskSettingsReceipt receipt)
    {
        var requested=receipt.Requested;
        if(requested?.Settings is not{Version:VolatilityRiskSettingsSelection.Version1,Selection:"configured" or "override"} choice||
            receipt.Bump is null||receipt.Bump.Settings is not null||requested.Target!=receipt.Bump.Target||
            requested.Basis!=receipt.Bump.Basis||requested.Convention!=receipt.Bump.Convention||requested.Parameter!=receipt.Bump.Parameter||
            resolver.ResolveBump(receipt.Bump)!=bump||receipt.AxisId!=bump.Id||receipt.InputIds.IsDefault||
            !receipt.InputIds.SequenceEqual(resolver.TouchedInputIds(bump.Target).Order()))throw Invalid();
        if(choice.Selection=="override")
        {
            if(ExactDecimal.Parse(requested.Size)!=ExactDecimal.Parse(receipt.Bump.Size)||receipt.CurveSource is not null||receipt.SurfaceSource is not null||receipt.Stability is not null)throw Invalid();
            return;
        }
        if(requested.Size!=""||requested.Parameter is not null)throw Invalid();
        VolSurfaceShockDefault policy;
        if(bump.Target.IsCurveVol)
        {
            if(receipt.SurfaceSource is not null||receipt.CurveSource is not {} source||source.Id==Guid.Empty||source.Revision<1||
                source.Owner!=new CurveVolShockOwner(catalog,bump.Target.DefinitionRevisionId,bump.Target.Curve!))throw Invalid();
            policy=source.Default;
        }
        else
        {
            if(receipt.CurveSource is not null||receipt.SurfaceSource is not {} source||source.Id==Guid.Empty||source.Revision<1||
                source.Owner!=new VolSurfaceShockOwner(catalog,bump.Target.DefinitionId,bump.Target.DefinitionVersion))throw Invalid();
            policy=source.Default;
        }
        if(policy is null||policy.Basis!=bump.Basis||policy.Size()!=bump.Size||policy.Stability!=receipt.Stability)throw Invalid();
    }

    internal static PortfolioRiskPreview.Prepared Replay(Guid catalog,PortfolioRiskPreview.Prepared prepared,
        ImmutableArray<VolatilityRiskSettingsReceipt> receipts)
    {
        var resolver=new PortfolioRiskPreview.VolatilityShockResolver(catalog,prepared.Portfolio);
        var bumps=prepared.Joint is {} joint?joint.Axes.Where(a=>a.VolatilityBump is not null).Select(a=>a.VolatilityBump!).ToArray():[..prepared.VolatilityBumps];
        if(receipts.IsDefault||receipts.Select(r=>r.AxisId).Distinct().Count()!=receipts.Length)throw Invalid();
        foreach(var receipt in receipts)
        {
            var bump=bumps.SingleOrDefault(b=>b.Id==receipt.AxisId)??throw Invalid();
            Validate(catalog,resolver,bump,receipt);
            if(prepared.Joint is {} derivatives&&receipt.Stability is {} stability)
            {
                var axis=derivatives.Axes.Single(a=>a.VolatilityBump?.Id==bump.Id);
                if(axis.DeltaTolerance.Relative!=ExactDecimal.Parse(stability.First)||axis.GammaTolerance.Relative!=ExactDecimal.Parse(stability.Second))throw Invalid();
            }
        }
        return prepared with{VolatilitySettings=receipts};
    }
    private static MarketDataException Invalid()=>new("risk_settings_receipt","Volatility settings must preserve the exact declared inputs, source policy, sizing convention and override selection.");
}
