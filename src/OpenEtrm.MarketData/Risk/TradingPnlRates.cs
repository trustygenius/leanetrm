using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Risk;

public static partial class TradingPnlAttribution
{
    private static IEnumerable<(AccountingPositionKey,PnlGreekContribution)> RateContributions(PnlGreekRun source,
        ConnectedDerivativeResult derivative,PnlRateMovement movement,Dictionary<AccountingPositionKey,PnlAccountingPosition> actual)
    {
        var axis=source.Risk.Request.Axes.SingleOrDefault(a=>a.Id==derivative.Id);
        if(axis?.Bump is not ParallelRateSensitivityInput rate||rate.Curve!=movement.Curve||
            !derivative.Axes.SequenceEqual(new[]{axis.Id})||derivative.FactorUnits.Length!=(derivative.Formula==RiskEngine.CentralGamma?2:1)||
            derivative.FactorUnits.Any(u=>u!=ScenarioFactorUnit.AnnualZeroRate))
            throw Error("pnl_greek_context","A rate derivative must retain its exact parallel yield curve and annual-rate coordinate.");
        ValidateGroups(derivative,source.Risk.Repricing);
        // Rate convexity and cross terms remain residual in this version.
        if(derivative.Formula==RiskEngine.CentralGamma)yield break;
        var declared=RiskEngine.HoldingRateInputs(source.Prepared);
        foreach(var group in derivative.Groups)foreach(var position in group.Positions)
        {
            var key=new AccountingPositionKey(position.Owner,position.BindingId,position.BookId);
            var estimate=position.Estimate;
            if(!actual.TryGetValue(key,out var row)||!row.HeldAtOpening||
                new[]{estimate.Half,estimate.Nominal,estimate.Double}.Any(v=>v.Currency!=row.Currency)||
                RiskEngine.AssessFiniteDifference(estimate.Half,estimate.Nominal,estimate.Double,axis.DeltaTolerance).Stable!=estimate.Stable||
                !declared.TryGetValue((position.Owner,position.BindingId),out var curves))
                throw Error("pnl_greek_context","Rate estimates require the exact opening holding, currency, dependency declaration and stability tolerance.");
            if(!curves.Contains(rate.Curve))
            {
                if(new[]{estimate.Half,estimate.Nominal,estimate.Double}.Any(v=>v.Numerator!="0"))
                    throw Error("pnl_greek_context","A holding moved with a rate outside its declared discount inputs.");
                continue;
            }
            var amount=estimate.Stable&&movement.Change is {} change?estimate.Nominal.Scale(change):null;
            yield return(key,new(RiskEngine.CentralRho,derivative.Axes,[],estimate,amount,
                amount is not null?null:movement.Change is null?movement.UnavailableReason:UnstableEstimate)
                {Measure="signed_currency_per_positive_basis_point",FactorUnits=derivative.FactorUnits,
                 PerBasisPoint=estimate.Stable?estimate.Nominal.Scale(RiskEngine.RateBasisPoint):null});
        }
    }

    /// <summary>Certify a common parallel change from exact tenor series, never from an average.
    /// Full curve terms are required even when a holding consumes only one interpolation bracket.</summary>
    public static PnlRateMovement RateMovement(string axis,CurveKey curve,ImmutableArray<SidePaymentFactor> opening,ImmutableArray<SidePaymentFactor> closing)
    {
        var evidence=ImmutableArray.CreateBuilder<PnlRateEndpointEvidence>();
        PnlRateMovement Missing(string reason)=>new(axis,curve,null,reason){Evidence=evidence.ToImmutable()};
        var first=opening.Where(f=>f.RateDefinition?.Curve==curve).ToArray();
        var last=closing.Where(f=>f.RateDefinition?.Curve==curve).ToArray();
        if(first.Length==0||last.Length==0)return Missing("closing_rate_curve_unavailable");
        var a=first[0].RateDefinition!;var b=last[0].RateDefinition!;
        if((a.CurveTerms??a.ParallelCurveTerms) is not {} at||(b.CurveTerms??b.ParallelCurveTerms) is not {} bt)return Missing("complete_rate_tenors_unavailable");
        void Retain(string endpoint,SidePaymentFactor[] factors,RateDiscountCurveTerms terms,RateConventionSet conventions)
        {
            var series=terms.Tenors.Select(t=>t.Series).ToHashSet();
            foreach(var snapshot in factors.Select(f=>f.Snapshot).Distinct())
                evidence.Add(new(endpoint,snapshot.Id,snapshot.ValuationAt,terms,conventions,
                    [..snapshot.Selections.Where(s=>s.Input.Use==InputUse.Variable&&series.Contains(s.Input.Series)).Select(s=>s.Observation)]));
        }
        Retain("opening",first,at,a.Conventions);Retain("closing",last,bt,b.Conventions);
        if(first.Any(f=>f.RateDefinition!.Conventions!=a.Conventions||f.RateDefinition.Source!=a.Source)||
            last.Any(f=>f.RateDefinition!.Conventions!=b.Conventions||f.RateDefinition.Source!=b.Source))return Missing("rate_curve_definition_changed");
        if(at.DefinitionId!=bt.DefinitionId||at.DefinitionVersion!=bt.DefinitionVersion||a.Conventions!=b.Conventions||a.Source!=b.Source||
            !at.Tenors.Select(t=>t.Series).ToHashSet().SetEquals(bt.Tenors.Select(t=>t.Series)))return Missing("rate_curve_definition_changed");
        ExactDecimal? parallel=null;
        foreach(var tenor in at.Tenors)
        {
            var from=first.SelectMany(f=>f.Snapshot.Selections).Where(s=>s.Input==new InputKey(tenor.Series,InputUse.Variable)).Select(s=>s.Observation).Distinct().ToArray();
            var to=last.SelectMany(f=>f.Snapshot.Selections).Where(s=>s.Input==new InputKey(tenor.Series,InputUse.Variable)).Select(s=>s.Observation).Distinct().ToArray();
            if(from.Length!=1||to.Length!=1||from[0].Source!=a.Source||to[0].Source!=b.Source)return Missing("complete_rate_tenors_unavailable");
            var change=RateCurveMath.DecimalRate(to[0].Value,b.Conventions.MarkUnit)-RateCurveMath.DecimalRate(from[0].Value,a.Conventions.MarkUnit);
            if(parallel is {} prior&&prior!=change)return Missing("nonparallel_rate_change");
            parallel=change;
        }
        return parallel is {} value?new(axis,curve,value,null){Evidence=evidence.ToImmutable()}:Missing("complete_rate_tenors_unavailable");
    }
}
