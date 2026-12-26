using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Risk;

// Complete, authorized ledger facts for one held occurrence at an exact context.
// An explicit empty ledger attests no cash; a missing capability attests nothing.
public sealed record BindingAccountingFacts(AccountingPositionKey Position,Guid ContextId,DateTimeOffset KnownAt,
    ImmutableArray<AccountingFlow> Flows);

public static partial class RiskEngine
{
    public static PnlAccountingPoint CaptureAccounting(PreparedConnectedPortfolioRisk prepared,PnlGreekRun greeks,CancellationToken cancellation=default)
    {
        if(greeks is null||!ReferenceEquals(prepared,greeks.Prepared))
            throw Error("pnl_greek_context","Accounting and Greeks must share the exact prepared valuation source.");
        return greeks.OpeningPoint(AccountingFlows(prepared,cancellation),PnlAccountingCoverage.Complete);
    }
    public static PnlAccountingPoint CaptureAccounting(PreparedConnectedPortfolioRisk prepared,CancellationToken cancellation=default)
    {
        var flows=AccountingFlows(prepared,cancellation);var context=prepared.Scenario.Plan.Context;
        var values=CalculateExact(prepared,[],ExactNumericalPolicy,cancellation,RiskDetail.Holdings);
        var bases=AccountingValueBases(prepared);
        return new(context.ContextId,values.SnapshotId,context.ValuationAt,context.KnownAt,
            [..values.Groups.SelectMany(g=>g.BasePositions).Select(p=>new PnlPositionValue(new(p.Owner,p.BindingId,p.BookId),p.Value){ValueBasis=bases[new(p.Owner,p.BindingId,p.BookId)],UnassessedDays=p.UnassessedDays,MissingAssessments=[..p.Entries.SelectMany(e=>e.MissingAssessments).Distinct()]})],
            flows,PnlAccountingCoverage.Complete){ValueSources=[prepared]};
    }
    internal static ImmutableDictionary<AccountingPositionKey,ValuationValueBasis> AccountingValueBases(PreparedConnectedPortfolioRisk prepared)=>
        prepared.Portfolios.SelectMany((portfolio,index)=>portfolio.Positions.Select(p=>KeyValuePair.Create(
            new AccountingPositionKey(p.Owner,p.BindingId,p.BookId),prepared.Contracts[index][portfolio.ScopeIndex(p)].ValueBasis))).ToImmutableDictionary();
    // The discount timing of each held current present value at this endpoint, read from the exact prepared source
    // that valued it. A holding that declares no current present value, or that no retained source valued, has no entry.
    public static ImmutableDictionary<AccountingPositionKey,ValuationDiscountTiming> AccountingDiscountTiming(PnlAccountingPoint point,CancellationToken cancellation=default)
    {
        var result=ImmutableDictionary.CreateBuilder<AccountingPositionKey,ValuationDiscountTiming>();
        foreach(var prepared in point.ValueSources)result.AddRange(DiscountTimings(prepared,cancellation));
        return result.ToImmutable();
    }
    // The timing on which a valuation's discount factors discounted its payments. A payment due on the valuation date
    // carries a factor of one and no timing. A supplied scalar and an undiscounted amount each leave the timing unstated.
    public static ValuationDiscountTiming DiscountTiming(IEnumerable<SidePaymentFactor> factors)
    {
        var(dated,instant)=(false,false);
        foreach(var factor in factors)
        {
            if(factor.Source==DiscountFactorSource.PaymentDay)continue;
            if(factor.Source!=DiscountFactorSource.CurrencyDefault||factor.RateDefinition is not {} rate)return ValuationDiscountTiming.Unstated;
            if(rate.Timing is null)dated=true;else instant=true;
        }
        return dated&&instant?ValuationDiscountTiming.Mixed:dated?ValuationDiscountTiming.UtcDate:instant?ValuationDiscountTiming.Instant:ValuationDiscountTiming.None;
    }
    // The timing on which one valued payment instrument discounted the payments still remaining at its own calculation instant.
    public static ValuationDiscountTiming DiscountTiming(InstrumentValuation value)
    {
        var at=value.Context.UnitEvaluation.CalculationAt;
        return DiscountTiming(value.Sides.SelectMany(s=>((PaymentSideValuation)s.Value).Payments).Select(p=>p.PaymentDiscount)
            .Where(f=>!f.Payment.ReachedValuationBoundary(at)&&!f.Payment.OnPaymentDay(at)));
    }
    // The discount timing of each held current present value one prepared source values. A holding that declares no
    // current present value has no entry.
    public static ImmutableDictionary<AccountingPositionKey,ValuationDiscountTiming> DiscountTimings(PreparedConnectedPortfolioRisk prepared,CancellationToken cancellation=default)
    {
        var result=ImmutableDictionary.CreateBuilder<AccountingPositionKey,ValuationDiscountTiming>();
        for(var g=0;g<prepared.Portfolios.Length;g++)
        {
            var portfolio=prepared.Portfolios[g];var scopes=new ValuationDiscountTiming?[portfolio.Scopes.Length];
            foreach(var held in portfolio.Positions)
            {
                cancellation.ThrowIfCancellationRequested();
                var scope=portfolio.ScopeIndex(held);
                if(prepared.Contracts[g][scope].ValueBasis!=ValuationValueBasis.CurrentPresentValue)continue;
                result.Add(new(held.Owner,held.BindingId,held.BookId),scopes[scope]??=DiscountTiming(prepared,g,scope));
            }
        }
        return result.ToImmutable();
    }
    internal static void RequireActualAccounting(PreparedConnectedPortfolioRisk prepared)
    {
        if(prepared.Scenario.ParentId is not null)
            throw Error("pnl_actual_context","Actual accounting requires the retained source base, not a hypothetical valuation layer.");
    }
    private static ImmutableArray<AccountingFlow> AccountingFlows(PreparedConnectedPortfolioRisk prepared,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if(prepared is null)throw Error("pnl_context","Supply an exact prepared valuation context.");
        var context=prepared.Scenario.Plan.Context;
        RequireActualAccounting(prepared);
        var flows=ImmutableArray.CreateBuilder<AccountingFlow>();
        foreach(var portfolio in prepared.Portfolios)
        {
            if(portfolio.Setup.Measure!=ValuationMeasure.PresentValue)
                throw Error("pnl_pv_basis","Trading P&L requires remaining PV. An execution-P&L or overdue-excluding measure cannot substitute for it.");
            foreach(var held in portfolio.Positions)
            {
                cancellation.ThrowIfCancellationRequested();
                var owner=new AccountingPositionKey(held.Owner,held.BindingId,held.BookId);
                if(!portfolio.Setup.AccountingFacts.TryGetValue(new(held.Owner,held.BindingId),out var facts)||facts.Position!=owner||
                    facts.ContextId!=context.ContextId||facts.KnownAt!=context.KnownAt||facts.Flows.IsDefault||
                    facts.Flows.Any(f=>f.Position!=owner||f.KnownAt>context.KnownAt||f.Amount.Currency!=held.FixedBasis.Currency))
                    throw Error("pnl_accounting_coverage","Every held occurrence requires complete authorized cash and transfer facts at its exact retained context.");
            }
            foreach(var (key,facts) in portfolio.Setup.AccountingFacts)
            {
                // Retired bindings may still carry cash in the interval. Ledger coverage is not limited to endpoint PV rows.
                if(facts is null||!facts.Position.IsValid||!key.Owner.Matches(key.TradeId)||facts.Position.Owner!=key.Owner||facts.Position.BindingId!=key.BindingId||
                    facts.ContextId!=context.ContextId||facts.KnownAt!=context.KnownAt||facts.Flows.IsDefault||
                    facts.Flows.Any(f=>f.Position!=facts.Position||f.KnownAt>context.KnownAt))
                    throw Error("pnl_accounting_coverage","Every ledger-only contribution requires exact owned binding and knowledge coverage.");
                flows.AddRange(facts.Flows);
            }
        }
        return flows.ToImmutable();
    }
}
