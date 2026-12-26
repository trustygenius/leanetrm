using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Rates;

// A current present value states how it measures time to the payments it discounts. CurrentPresentValue measures from the
// valuation instant, or discounts no payment still to come. DatedPresentValue measures whole UTC days, with a factor of one
// on the valuation date. UnstatedTiming is a current present value that is neither: it mixes the two or names no basis.
public enum FxPnlValueBasis { CurrentPresentValue=1,Unsupported,DatedPresentValue,UnstatedTiming }
public sealed record FxPnlPoint(PnlAccountingPoint Accounting,ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis> ValueBases);
public sealed record FxPnlAmounts(ExactMoney OpeningValue,ExactMoney ClosingValue,ExactMoney ValueMovement,ExactMoney PeriodCash,
    ExactMoney PriorCashKnowledgeAdjustment,ExactMoney NonEarningTransfers,ExactMoney EconomicPnl);
// A stated line that can be unavailable without withholding the lines beside it.
public sealed record FxPnlLine(ExactMoney? Amount,string? ErrorCode,string? Detail);
// A flow both endpoints recognize unchanged whose rate neither cutoff can read, for one reason and from one retained source
// state. Its translated knowledge adjustment is nothing; it is listed because that was not established by converting it.
public sealed record FxUnconvertedPriorFlow(AccountingFlow Flow,string Code,string Detail);
public sealed record FxPnlPosition(PnlAccountingPosition Native,FxPnlAmounts? Values,string? ErrorCode,string? Detail,FxPnlLine Commissions,
    FxPnlLine OpeningFxCorrection);
// OpeningFxCorrection is part of gross P&L, not an addition to it: the opening holdings at the opening rate as the closing
// cutoff knows it, less the same holdings at the rate the opening cutoff knew.
public sealed record FxPnlReport(PnlAccountingReport Native,ReferenceKey Currency,string NumericalPolicy,string Policy,
    ImmutableArray<FxPnlPosition> Positions,FxPnlAmounts? Total,string? TotalError,FxPnlLine Commissions,FxPnlLine OpeningFxCorrection,
    ImmutableArray<FxUnconvertedPriorFlow> UnconvertedPriorFlows,FxReportingMarket Market);

public static class FxReportingPnl
{
    public const string Policy="fx_gross_pnl_translation_v2";
    private static readonly ExactDecimal Minus=ExactDecimal.Parse("-1");

    // Every conversion Compare can read for these endpoints. A holding it then withholds for an estimated native value,
    // which is not known here, is still asked; one it withholds for its declared value basis reads no rate and asks none.
    public static IEnumerable<FxPnlRateQuery> Queries(FxPnlPoint from,FxPnlPoint to)
    {
        if(from?.Accounting is not {} opening||to?.Accounting is not {} closing||from.ValueBases is null||to.ValueBases is null)
            throw new MarketDataException("fx_pnl_context","Supply both native accounting points and their declared value bases.");
        foreach(var point in new[]{from,to})
            foreach(var held in point.Accounting.Positions)
                if(EndpointUse(point,held.Position) is {} use)
                {
                    yield return new(held.RemainingValue.Currency,point.Accounting.At,point.Accounting.KnownAt,use);
                    if(ReferenceEquals(point,from)&&opening.KnownAt!=closing.KnownAt)yield return new(held.RemainingValue.Currency,opening.At,closing.KnownAt,use);
                }
        var first=new Endpoint(opening);var last=new Endpoint(closing);
        foreach(var position in first.Flows.Select(g=>g.Key).Union(last.Flows.Select(g=>g.Key)))
            foreach(var cash in Recognized(first,last,position))
            {
                if(cash.Cancels)continue;
                if(cash.Before is {} before)yield return before;
                if(cash.After is {} after)yield return after;
            }
    }

    public static FxPnlReport Compare(FxPnlPoint opening,FxPnlPoint closing,FxReportingMarket market)
    {
        if(opening?.ValueBases is null||closing?.ValueBases is null||market is null)
            throw new MarketDataException("fx_pnl_context","Supply both native accounting points, declared value bases and the prepared reporting market.");
        // Validate native completeness and allocation revisions before converting.
        // Translated amounts never masquerade as revisions in the native ledger.
        var native=TradingPnlAccounting.Compare(opening.Accounting,closing.Accounting,TradingPnlAccounting.Version1);
        var first=new Endpoint(opening.Accounting);var last=new Endpoint(closing.Accounting);
        foreach(var (point,held) in new[]{(opening,first),(closing,last)})
            if(point.ValueBases.Keys.Any(k=>!held.Positions.ContainsKey(k))||point.ValueBases.Values.Any(v=>!Enum.IsDefined(v)))
                throw new MarketDataException("fx_pnl_context","Value-basis declarations must belong to exact native endpoint holdings.");
        var restated=opening.Accounting.KnownAt==closing.Accounting.KnownAt;
        var rows=ImmutableArray.CreateBuilder<FxPnlPosition>();var unconverted=ImmutableArray.CreateBuilder<FxUnconvertedPriorFlow>();
        // Keep original converted leaves for final aggregation; a row subtotal
        // cannot discard the absolute-leaf numerical admission budget.
        var totals=new Leaves();var allCommissions=new List<ExactMoney>();var allCorrections=new List<ExactMoney>();
        ExactMoney Sum(IEnumerable<ExactMoney> leaves)=>FxReportingNumerics.Sum(leaves,market.Currency,market.NumericalPolicy);
        foreach(var row in native.Positions)
        {
            // Converts what each endpoint recognizes of one kind of flow, and returns the flows it could not convert
            // and did not need to. The caller lists them only beside a figure it goes on to state.
            List<FxUnconvertedPriorFlow> Cash(bool commissions,Action<AccountingFlow,ExactMoney> accept)
            {
                var listed=new List<FxUnconvertedPriorFlow>();
                foreach(var cash in Recognized(first,last,row.Position).Where(c=>c.Flow.Kind==AccountingFlowKind.Commission==commissions))
                {
                    if(cash.Cancels)continue;
                    if(cash is {Before:{} before,After:{} after}&&market.SameSourceMissing(before,after,out var reason))
                    {listed.Add(new(cash.Flow,reason.Code,reason.Detail));continue;}
                    if(cash.Was is {} was)accept(was,market.Convert(was.Amount,was.EffectiveAt,opening.Accounting.KnownAt,cash.Before!.Use).Scale(Minus));
                    if(cash.Now is {} now)accept(now,market.Convert(now.Amount,now.EffectiveAt,closing.Accounting.KnownAt,cash.After!.Use));
                }
                return listed;
            }
            ExactMoney Value(FxPnlPoint point,Endpoint endpoint,DateTimeOffset knownAt)
            {
                if(!endpoint.Positions.TryGetValue(row.Position,out var held))return ExactMoney.Parse("0",market.Currency);
                return market.Convert(held.RemainingValue,point.Accounting.At,knownAt,
                    EndpointRate(point.ValueBases.GetValueOrDefault(row.Position),held.RemainingValue.Currency,market.Currency));
            }
            FxPnlLine Line(Func<List<ExactMoney>> leaves,List<ExactMoney> all)
            {
                try{var own=leaves();var line=new FxPnlLine(Sum(own),null,null);all.AddRange(own);return line;}
                catch(MarketDataException error)when(Unavailable(error)){return new(null,error.Code,error.Message);}
            }
            var unpaid=new List<FxUnconvertedPriorFlow>();
            var fee=Line(()=>{var leaves=new List<ExactMoney>();unpaid=Cash(true,(_,amount)=>leaves.Add(amount));return leaves;},allCommissions);
            if(fee.Amount is not null)unconverted.AddRange(unpaid);
            // One cutoff knows one opening rate, so a restated report has nothing to correct, whatever its holdings lack.
            var corrects=!restated&&first.Positions.ContainsKey(row.Position);
            var correction=corrects&&row.OpeningUnassessedDays!=0
                ?new FxPnlLine(null,"pnl_incomplete_valuation","The native opening remaining-value estimate is incomplete.")
                :Line(()=>corrects?[Value(opening,first,closing.Accounting.KnownAt),Value(opening,first,opening.Accounting.KnownAt).Scale(Minus)]:[],allCorrections);
            try
            {
                var leaves=new Leaves();
                leaves.Opening.Add(Value(opening,first,opening.Accounting.KnownAt));leaves.Closing.Add(Value(closing,last,closing.Accounting.KnownAt));
                var listed=Cash(false,(flow,amount)=>
                {
                    if(flow.Kind==AccountingFlowKind.NonEarningTransfer)leaves.Transfers.Add(amount);
                    else if(flow.EffectiveAt<=opening.Accounting.At)leaves.PriorCash.Add(amount);
                    else leaves.PeriodCash.Add(amount);
                });
                var values=leaves.Sum(market);
                if(row.Incomplete)rows.Add(new(row,null,"pnl_incomplete_valuation","The native remaining-value estimate is incomplete.",fee,correction));
                else{rows.Add(new(row,values,null,null,fee,correction));totals.Add(leaves);unconverted.AddRange(listed);}
            }
            catch(MarketDataException error)when(Unavailable(error))
            {rows.Add(new(row,null,error.Code,error.Message,fee,correction));}
        }
        FxPnlAmounts? total=null;string? totalError=null;
        if(rows.Any(r=>r.Values is null))totalError="fx_pnl_incomplete";
        else
        {
            try{total=totals.Sum(market);}
            catch(MarketDataException error)when(error.Code=="fx_numeric_range"){totalError=error.Code;}
        }
        FxPnlLine Total(Func<FxPnlPosition,FxPnlLine> line,List<ExactMoney> leaves,string code,string detail)
        {
            if(rows.Any(r=>line(r).Amount is null))return new(null,code,detail);
            try{return new(Sum(leaves),null,null);}
            catch(MarketDataException error)when(Unavailable(error)){return new(null,error.Code,error.Message);}
        }
        return new(native,market.Currency,market.NumericalPolicy,Policy,rows.ToImmutable(),total,totalError,
            Total(r=>r.Commissions,allCommissions,"fx_fees_incomplete","One or more commission payment translations are unavailable."),
            Total(r=>r.OpeningFxCorrection,allCorrections,"fx_opening_correction_incomplete","One or more opening FX corrections are unavailable."),
            unconverted.ToImmutable(),market);
    }
    private static bool Unavailable(MarketDataException error)=>error.Code is "fx_rate_missing" or "fx_value_basis" or "fx_value_timing" or "fx_numeric_range";
    // The endpoint rate a held value in the given currency converts with, on the timing basis it declares. A current
    // present value already in the reporting currency reads no rate, so its discount timing selects none. Other values
    // are refused.
    public static FxPnlRateUse EndpointRate(FxPnlValueBasis basis,ReferenceKey valueCurrency,ReferenceKey reportingCurrency)
    {
        if(RateOf(basis) is {} use)return use;
        if(basis!=FxPnlValueBasis.UnstatedTiming)
            throw new MarketDataException("fx_value_basis","The native endpoint value has no qualified current-PV conversion contract.");
        return valueCurrency==reportingCurrency?FxPnlRateUse.Endpoint:
            throw new MarketDataException("fx_value_timing","The native endpoint value discounts its payments on no single stated timing basis.");
    }
    // The endpoint rate a held value converts with, on the timing basis it declares. Other values convert with none.
    private static FxPnlRateUse? EndpointUse(FxPnlPoint point,AccountingPositionKey position)=>RateOf(point.ValueBases.GetValueOrDefault(position));
    private static FxPnlRateUse? RateOf(FxPnlValueBasis basis)=>basis switch
    {
        FxPnlValueBasis.CurrentPresentValue=>FxPnlRateUse.Endpoint,FxPnlValueBasis.DatedPresentValue=>FxPnlRateUse.DatedEndpoint,_=>null
    };

    // One flow as the endpoints recognize it: Was under the opening cutoff, Now under the closing cutoff, or both when both
    // recognize the same amount at the same effective instant. Before and After are the conversions those leaves read.
    private sealed record Recognition(AccountingFlow? Was,AccountingFlow? Now,FxPnlRateQuery? Before,FxPnlRateQuery? After)
    {
        internal AccountingFlow Flow=>Now??Was!;
        // The same amount under the same rate, once added and once subtracted.
        internal bool Cancels=>Was is not null&&Now is not null&&Before==After;
    }
    private static IEnumerable<Recognition> Recognized(Endpoint first,Endpoint last,AccountingPositionKey position)
    {
        static FxPnlRateQuery Query(AccountingFlow flow,DateTimeOffset knownAt)=>new(flow.Amount.Currency,flow.EffectiveAt,knownAt,
            flow.Kind==AccountingFlowKind.NonEarningTransfer?FxPnlRateUse.Transfer:FxPnlRateUse.Cash);
        // The native comparison has already refused an allocation that changes its position between the cutoffs.
        var recognized=last.Flows[position].ToDictionary(f=>f.AllocationId);var unchanged=new HashSet<Guid>();
        foreach(var was in first.Flows[position])
        {
            var before=Query(was,first.Point.KnownAt);
            if(recognized.TryGetValue(was.AllocationId,out var now)&&(now.EffectiveAt,now.Amount)==(was.EffectiveAt,was.Amount))
            {unchanged.Add(was.AllocationId);yield return new(was,now,before,Query(now,last.Point.KnownAt));}
            else yield return new(was,null,before,null);
        }
        foreach(var now in last.Flows[position])
            if(!unchanged.Contains(now.AllocationId))yield return new(null,now,null,Query(now,last.Point.KnownAt));
    }
    private sealed class Endpoint(PnlAccountingPoint point)
    {
        internal readonly PnlAccountingPoint Point=point;
        internal readonly Dictionary<AccountingPositionKey,PnlPositionValue> Positions=point.Positions.ToDictionary(p=>p.Position);
        internal readonly ILookup<AccountingPositionKey,AccountingFlow> Flows=point.Flows.Where(f=>f.EffectiveAt<=point.At).ToLookup(f=>f.Position);
    }
    private sealed class Leaves
    {
        internal readonly List<ExactMoney> Opening=[],Closing=[],PeriodCash=[],PriorCash=[],Transfers=[];
        internal void Add(Leaves other)
        {Opening.AddRange(other.Opening);Closing.AddRange(other.Closing);PeriodCash.AddRange(other.PeriodCash);PriorCash.AddRange(other.PriorCash);Transfers.AddRange(other.Transfers);}
        internal FxPnlAmounts Sum(FxReportingMarket market)
        {
            ExactMoney Sum(IEnumerable<ExactMoney> values)=>FxReportingNumerics.Sum(values,market.Currency,market.NumericalPolicy);
            IEnumerable<ExactMoney> Negative(IEnumerable<ExactMoney> values)=>values.Select(v=>v.Scale(Minus));
            var movement=Closing.Concat(Negative(Opening)).ToArray();
            return new(Sum(Opening),Sum(Closing),Sum(movement),Sum(PeriodCash),Sum(PriorCash),Sum(Transfers),
                Sum(movement.Concat(PeriodCash).Concat(PriorCash).Concat(Negative(Transfers))));
        }
    }
}
