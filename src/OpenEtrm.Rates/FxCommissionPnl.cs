using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Rates;

// Unpaid balance bridge under closing knowledge:
//   closing = restated opening + determinations + reversals - payments + FX movement + rounding
// and its restatement of the opening:
//   restated opening = opening + opening FX correction + prior corrections + prior FX movement.
// Every line is measured from native balances and selected rates, and the lines add up by construction. Rounding
// is what converting a balance once leaves against converting its parts one by one, and is bounded as such.
public sealed record FxCommissionAmounts(ExactMoney OpeningUnpaid,ExactMoney OpeningFxCorrection,ExactMoney PriorCorrections,
    ExactMoney PriorFxRemeasurement,ExactMoney PriorKnowledgeAdjustment,ExactMoney RestatedOpeningUnpaid,
    ExactMoney PeriodDeterminations,ExactMoney PeriodReversals,ExactMoney PeriodPayments,ExactMoney FxRemeasurement,
    ExactMoney QuantizationAdjustment,ExactMoney ClosingUnpaid);
// Paid balances are levels at each payment's own rate, so they need FX for every
// payment. restated opening = opening + FX correction + corrections.
public sealed record FxCommissionPaid(ExactMoney Opening,ExactMoney FxCorrection,ExactMoney Corrections,ExactMoney RestatedOpening,ExactMoney Closing);
public sealed record FxCommissionRow(CommissionPnlRow Native,FxCommissionAmounts? Values,string? ErrorCode,string? Detail,
    FxCommissionPaid? Paid,string? PaidErrorCode,string? PaidDetail);
public sealed record FxCommissionReport(string Policy,ReferenceKey Currency,bool OpeningComplete,bool ClosingComplete,ImmutableArray<FxCommissionRow> Rows);

public static class FxCommissionPnl
{
    public const string Policy="fx_commission_unpaid_paid_bridge_v2";
    private static readonly ExactDecimal Minus=ExactDecimal.Parse("-1");

    // A native determination or payment. A payment reduces the unpaid balance by its own amount.
    private sealed record Leaf(Guid Id,ExactMoney Native,DateTimeOffset At,bool Payment,bool Reversal)
    {
        internal ExactMoney Unpaid=>Payment?Native.Scale(Minus):Native;
    }

    // The native facts one book and currency contribute. Queries and Compare read the same plan.
    private sealed class Plan
    {
        internal readonly ReferenceKey Currency;
        internal readonly DateTimeOffset OpenAt,CloseAt,OpenKnown,CloseKnown;
        // Recognized at the opening under opening knowledge; at the opening under closing
        // knowledge; and after the opening up to the closing, in effective order.
        internal readonly ImmutableArray<Leaf> Original,Prior,Period;
        // Opening recognition that differs between the two cutoffs: what it was, what it is now.
        internal readonly ImmutableArray<(Leaf? Was,Leaf? Now)> Corrected;
        internal Plan(CommissionPnlPoint opening,CommissionPnlPoint closing,ReferenceKey currency,IEnumerable<Leaf> atOpening,IEnumerable<Leaf> atClosing)
        {
            Currency=currency;OpenAt=opening.At;CloseAt=closing.At;OpenKnown=opening.KnownAt;CloseKnown=closing.KnownAt;
            Original=[..atOpening.Where(l=>l.At<=OpenAt)];
            var known=atClosing.ToArray();
            Prior=[..known.Where(l=>l.At<=OpenAt)];
            Period=[..known.Where(l=>l.At>OpenAt&&l.At<=CloseAt).OrderBy(l=>l.At)];
            var was=Original.ToDictionary(l=>(l.Id,l.Payment));var now=Prior.ToDictionary(l=>(l.Id,l.Payment));
            Corrected=[..was.Keys.Union(now.Keys).Select(k=>(Was:was.GetValueOrDefault(k),Now:now.GetValueOrDefault(k))).Where(p=>p.Was!=p.Now)];
        }
        private FxPnlRateQuery Rate(DateTimeOffset at,DateTimeOffset known,FxPnlRateUse use)=>new(Currency,at,known,use);
        internal IEnumerable<FxPnlRateQuery> UnpaidQueries()
        {
            if(!Original.IsEmpty)yield return Rate(OpenAt,OpenKnown,FxPnlRateUse.Endpoint);
            if(!Original.IsEmpty||!Prior.IsEmpty)yield return Rate(OpenAt,CloseKnown,FxPnlRateUse.Endpoint);
            if(!Prior.IsEmpty||!Period.IsEmpty)yield return Rate(CloseAt,CloseKnown,FxPnlRateUse.Endpoint);
            foreach(var leaf in Period)yield return Rate(leaf.At,CloseKnown,FxPnlRateUse.Cash);
            foreach(var (was,now) in Corrected)
            {
                if(was is not null)yield return Rate(was.At,CloseKnown,FxPnlRateUse.Cash);
                if(now is not null)yield return Rate(now.At,CloseKnown,FxPnlRateUse.Cash);
            }
        }
        internal IEnumerable<FxPnlRateQuery> PaidQueries()
        {
            foreach(var leaf in Original.Where(l=>l.Payment))
            {
                yield return Rate(leaf.At,OpenKnown,FxPnlRateUse.Cash);
                yield return Rate(leaf.At,CloseKnown,FxPnlRateUse.Cash);
            }
            foreach(var leaf in Prior.Concat(Period).Where(l=>l.Payment))yield return Rate(leaf.At,CloseKnown,FxPnlRateUse.Cash);
        }
    }

    private static ILookup<(Guid Book,ReferenceKey Currency),Leaf> Leaves(CommissionPnlPoint point)=>
        point.Facts.Select(f=>(Key:(f.BookId,f.Amount.Currency),Leaf:new Leaf(f.Id,f.Amount,f.EffectiveAt,false,f.Reverses is not null)))
            .Concat(point.Payments.Select(p=>(Key:(p.Position.BookId,p.Amount.Currency),Leaf:new Leaf(p.AllocationId,p.Amount,p.EffectiveAt,true,false))))
            .ToLookup(item=>item.Key,item=>item.Leaf);

    public static IEnumerable<FxPnlRateQuery> Queries(CommissionPnlPoint opening,CommissionPnlPoint closing)
    {
        if(opening is null||closing is null)throw new MarketDataException("fx_pnl_context","Supply both native commission points.");
        var atOpening=Leaves(opening);var atClosing=Leaves(closing);
        return atOpening.Select(g=>g.Key).Union(atClosing.Select(g=>g.Key))
            .Select(key=>new Plan(opening,closing,key.Currency,atOpening[key],atClosing[key])).SelectMany(plan=>plan.UnpaidQueries().Concat(plan.PaidQueries()));
    }

    public static FxCommissionReport Compare(CommissionPnlReport native,FxReportingMarket market)
    {
        // Validate actual histories independently of the translated values.
        _=CommissionPnl.Compare(native.Opening,native.Closing,native.Policy);
        var rows=ImmutableArray.CreateBuilder<FxCommissionRow>();
        var atOpening=Leaves(native.Opening);var atClosing=Leaves(native.Closing);
        foreach(var row in native.Rows)
        {
            var key=(row.BookId,row.Currency);
            var plan=new Plan(native.Opening,native.Closing,row.Currency,atOpening[key],atClosing[key]);
            FxCommissionAmounts? values=null;string? code=null,detail=null;
            try{values=Unpaid(plan,market);}
            catch(MarketDataException error)when(Unavailable(error)){code=error.Code;detail=error.Message;}
            FxCommissionPaid? paid=null;string? paidCode=null,paidDetail=null;
            try{paid=Paid(plan,market);}
            catch(MarketDataException error)when(Unavailable(error)){paidCode=error.Code;paidDetail=error.Message;}
            rows.Add(new(row,values,code,detail,paid,paidCode,paidDetail));
        }
        return new(Policy,market.Currency,native.OpeningComplete,native.ClosingComplete,rows.ToImmutable());
    }
    private static bool Unavailable(MarketDataException error)=>error.Code is "fx_rate_missing" or "fx_numeric_range";
    private static IEnumerable<ExactMoney> Negative(IEnumerable<ExactMoney> amounts)=>amounts.Select(a=>a.Scale(Minus));

    private static FxCommissionAmounts Unpaid(Plan plan,FxReportingMarket market)
    {
        ExactMoney Sum(IEnumerable<ExactMoney> amounts)=>FxReportingNumerics.Sum(amounts,market.Currency,market.NumericalPolicy);
        ExactMoney AtOpening(Leaf leaf,DateTimeOffset known)=>market.Convert(leaf.Unpaid,plan.OpenAt,known,FxPnlRateUse.Endpoint);
        ExactMoney AtEvent(Leaf leaf)=>market.Convert(leaf.Unpaid,leaf.At,plan.CloseKnown,FxPnlRateUse.Cash);
        var first=plan.Original.Select(l=>AtOpening(l,plan.OpenKnown)).ToArray();
        var restated=plan.Prior.Select(l=>AtOpening(l,plan.CloseKnown)).ToArray();
        var last=plan.Prior.Concat(plan.Period).Select(l=>market.Convert(l.Unpaid,plan.CloseAt,plan.CloseKnown,FxPnlRateUse.Endpoint)).ToArray();

        // Restating the opening. A corrected fee or payment enters at its own event's
        // rate, as it does on the paid side, and is then carried to the opening.
        var openingFx=plan.Original.Select(l=>AtOpening(l,plan.CloseKnown)).Concat(Negative(first)).ToArray();
        var corrections=new List<ExactMoney>();var priorFx=new List<ExactMoney>();
        foreach(var (was,now) in plan.Corrected)
        {
            if(now is not null){corrections.Add(AtEvent(now));priorFx.Add(AtOpening(now,plan.CloseKnown));priorFx.Add(AtEvent(now).Scale(Minus));}
            if(was is not null){corrections.Add(AtEvent(was).Scale(Minus));priorFx.Add(AtOpening(was,plan.CloseKnown).Scale(Minus));priorFx.Add(AtEvent(was));}
        }

        // Each event enters at its own rate. Between events the outstanding native
        // balance is one leaf, moved from one boundary's rate to the next. Each boundary
        // value is converted once and enters both the movement and the rounding.
        var zero=ExactMoney.Parse("0",plan.Currency);var none=ExactMoney.Parse("0",market.Currency);
        ExactMoney Held(ExactMoney balance,DateTimeOffset at,FxPnlRateUse use)=>
            balance.Numerator=="0"?none:market.Convert(balance,at,plan.CloseKnown,use);
        var balance=plan.Prior.Aggregate(zero,(sum,l)=>sum.Add(l.Unpaid));
        var carried=Held(balance,plan.OpenAt,FxPnlRateUse.Endpoint);
        var movement=new List<ExactMoney>();
        // Rounding the balance once differs from rounding its components one by one.
        var rounding=new List<ExactMoney>{carried};
        rounding.AddRange(Negative(restated));
        var determinations=new List<ExactMoney>();var reversals=new List<ExactMoney>();var payments=new List<ExactMoney>();
        foreach(var events in plan.Period.GroupBy(l=>l.At))
        {
            var arriving=Held(balance,events.Key,FxPnlRateUse.Cash);
            movement.Add(arriving);movement.Add(carried.Scale(Minus));
            rounding.Add(arriving.Scale(Minus));
            foreach(var leaf in events)
            {
                var amount=AtEvent(leaf);rounding.Add(amount.Scale(Minus));balance=balance.Add(leaf.Unpaid);
                if(leaf.Payment)payments.Add(amount.Scale(Minus));else if(leaf.Reversal)reversals.Add(amount);else determinations.Add(amount);
            }
            carried=Held(balance,events.Key,FxPnlRateUse.Cash);
            rounding.Add(carried);
        }
        var closing=Held(balance,plan.CloseAt,FxPnlRateUse.Endpoint);
        movement.Add(closing);movement.Add(carried.Scale(Minus));
        rounding.AddRange(last);rounding.Add(closing.Scale(Minus));

        // Each entry is one converted amount, and unrounded they cancel at every boundary. More than half a unit of
        // the last place each is a real difference, which is never reported as rounding.
        var quantization=Sum(rounding);
        if(!FxReportingNumerics.WithinRounding(quantization,rounding.Count,market.NumericalPolicy))
            throw new MarketDataException("fx_commission_bridge","The translated commission lines differ from the translated balances by more than rounding.");
        return new(Sum(first),Sum(openingFx),Sum(corrections),Sum(priorFx),Sum(restated.Concat(Negative(first))),Sum(restated),
            Sum(determinations),Sum(reversals),Sum(payments),Sum(movement),quantization,Sum(last));
    }

    private static FxCommissionPaid Paid(Plan plan,FxReportingMarket market)
    {
        ExactMoney Sum(IEnumerable<ExactMoney> amounts)=>FxReportingNumerics.Sum(amounts,market.Currency,market.NumericalPolicy);
        ExactMoney At(Leaf leaf,DateTimeOffset known)=>market.Convert(leaf.Native,leaf.At,known,FxPnlRateUse.Cash);
        var first=plan.Original.Where(l=>l.Payment).Select(l=>At(l,plan.OpenKnown)).ToArray();
        var restated=plan.Prior.Where(l=>l.Payment).Select(l=>At(l,plan.CloseKnown)).ToArray();
        var period=plan.Period.Where(l=>l.Payment).Select(l=>At(l,plan.CloseKnown));
        var fx=plan.Original.Where(l=>l.Payment).Select(l=>At(l,plan.CloseKnown)).Concat(Negative(first)).ToArray();
        var corrections=new List<ExactMoney>();
        foreach(var (was,now) in plan.Corrected)
        {
            if(now is {Payment:true})corrections.Add(At(now,plan.CloseKnown));
            if(was is {Payment:true})corrections.Add(At(was,plan.CloseKnown).Scale(Minus));
        }
        return new(Sum(first),Sum(fx),Sum(corrections),Sum(restated),Sum(restated.Concat(period)));
    }
}
