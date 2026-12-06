using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Risk;

public static partial class RiskEngine
{
    public const string CentralRho="central_parallel_rate_difference_v1";
    public static readonly ExactDecimal RateBasisPoint=ExactDecimal.Parse("0.0001");

    // New rate consumers explicitly admit complete payment inputs. Older price/volatility
    // contracts retain their original declarations and retained identities.
    public static PreparedConnectedPortfolioRisk WithParallelRateInputs(PreparedConnectedPortfolioRisk prepared,CancellationToken ct=default)
    {
        if(prepared.ParallelRateInputs)return prepared;
        if(prepared.Scenario.Parent is not null)throw new MarketDataException("risk_rate_inputs","Admit rate inputs before constructing scenario layers.");
        var groups=prepared.Portfolios.Select((portfolio,g)=>portfolio.Scopes.Select((scope,n)=>
        {
            ct.ThrowIfCancellationRequested();
            var contract=prepared.Contracts[g][n];
            if(!contract.DiscountInputs.IsEmpty)return contract;
            if(scope.Instrument is FuturesContract or FuturesOptionInstrument or CashPaymentInstrument)return contract;
            if(scope.BindingState is {} binding&&portfolio.Setup.BindingStates[binding] is ProjectedSwapValuation)return contract;
            if(scope.Instrument is SidedInstrument booked&&scope.BindingState is {} key&&portfolio.Setup.BindingStates[key] is SwapBindingValuation swap)
                return contract with{DiscountInputs=[..swap.Settlement.DiscountKeys(booked,prepared.Market.Snapshot).Select(p=>new DiscountInput(p,swap.Discounting))]};
            if(scope.Instrument is not SidedInstrument sided||scope.BindingState is not null||
                sided.GenerateSchedule().Entries.Any(e=>e.Schedule is not SidePaymentSchedule))
                throw new MarketDataException("risk_rate_inputs","This valuation has no complete supported payment declaration for parallel rate risk.");
            var context=new UnitValuationContext(prepared.Market.Snapshot,portfolio.Setup,calculationAt:prepared.Scenario.CalculationAt);
            var provider=context.PaymentDiscounting(scope.Instrument.Id);
            var payments=sided.GenerateSchedule().Rows.Select(r=>r.Row.Key)
                .Where(p=>!p.ReachedValuationBoundary(prepared.Scenario.CalculationAt)&&!p.OnPaymentDay(prepared.Scenario.CalculationAt)).Distinct();
            return contract with{DiscountInputs=[..payments.Select(p=>new DiscountInput(p,provider))]};
        }).ToImmutableArray()).ToImmutableArray();
        prepared.Market.RequireInputs(groups.SelectMany(g=>g));
        return new(prepared.Valuation,prepared.Market,prepared.Portfolios,groups,prepared.Factors,prepared.Bindings,
            intervalBasis:prepared.IntervalBasis){ParallelRateInputs=true};
    }

    public static ImmutableArray<SidePaymentFactor> RateInputs(PreparedConnectedPortfolioRisk prepared)
    {
        if(!prepared.ParallelRateInputs)throw new MarketDataException("risk_rate_inputs","Select the versioned parallel rate input contract.");
        return [..prepared.UnitContracts.SelectMany(c=>c.DiscountInputs).Select(prepared.Market.Discount)
            .Where(f=>f.RateDefinition is not null).Distinct()];
    }

    internal static ImmutableDictionary<(AccountingOwnerKey Owner,Guid BindingId),ImmutableHashSet<CurveKey>> HoldingRateInputs(PreparedConnectedPortfolioRisk prepared)
    {
        var result=ImmutableDictionary.CreateBuilder<(AccountingOwnerKey,Guid),ImmutableHashSet<CurveKey>>();
        for(var g=0;g<prepared.Portfolios.Length;g++)
        {
            var portfolio=prepared.Portfolios[g];
            var curves=prepared.Contracts[g].Select(c=>c.DiscountInputs.Select(prepared.Market.Discount)
                .Where(f=>f.RateDefinition is not null).Select(f=>f.RateDefinition!.Curve).ToImmutableHashSet()).ToArray();
            foreach(var p in portfolio.Positions)result.Add((p.Owner,p.BindingId),curves[portfolio.ScopeIndex(p)]);
        }
        return result.ToImmutable();
    }
}
