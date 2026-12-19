using System.Collections.Immutable;
using System.Numerics;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;
using OpenEtrm.Shared.Numerics;

internal static class FxCommissionChecks
{
    private static readonly ReferenceRevision Refs=new(Guid.NewGuid(),Guid.NewGuid());
    private static ReferenceKey C(string code)=>new(Refs,code);
    private static readonly DateTimeOffset At=DateTimeOffset.Parse("2031-01-01T16:00:00Z");
    private static readonly DateTimeOffset End=At.AddDays(2);

    // One fee payable in one currency with its own cash binding, and payments against it.
    private sealed class Book(string currency="eur")
    {
        internal readonly Guid Trade=Guid.NewGuid(),Id=Guid.NewGuid();
        internal readonly List<CommissionPnlFact> Facts=[];
        internal CommissionPnlFact Charge(string amount,DateTimeOffset at,DateTimeOffset? known=null)
        {
            var fact=new CommissionPnlFact(Guid.NewGuid(),Trade,Id,1,ExecutionCommission.Execution,at,known??at,ExactMoney.Parse(amount,C(currency)),null,Guid.NewGuid());
            Facts.Add(fact);return fact;
        }
        internal AccountingFlow Payment(CommissionPnlFact charge,string amount,DateTimeOffset at)=>
            new(Guid.NewGuid(),1,new(Trade,charge.BindingId!.Value,Id),at,at,ExactMoney.Parse(amount,C(currency)),AccountingFlowKind.Commission);
        internal CommissionPnlPoint Point(DateTimeOffset time,DateTimeOffset known,params AccountingFlow[] payments)=>
            new(Guid.NewGuid(),Guid.NewGuid(),time,known,[..Facts.Where(f=>f.KnownAt<=known)],[..payments],
                [new(Trade,Id,1,new(ExecutionCommission.Execution,ExecutionCommission.Determined,null,C(currency)))]);
    }
    // Rates stated directly as exact ratios, so each expected figure can be worked by hand.
    private static FxReportingRate Rate(FxPnlRateQuery q,SignedRatio rate)=>FxReportingRate.FromTableQuote(
        new(Guid.NewGuid(),1,"synthetic",q.Currency,C("usd"),DateOnly.FromDateTime(q.At.UtcDateTime),rate,DateOnly.FromDateTime(q.At.UtcDateTime),
            "fx_table_spot_only_v1","none",q.At,q.At,[]),false,q.At,q.KnownAt);
    private static FxCommissionRow Bridge(CommissionPnlPoint first,CommissionPnlPoint last,Func<FxPnlRateQuery,SignedRatio?> rate)
    {
        var market=new FxReportingMarket(C("usd"),FxReportingNumerics.Policy,FxCommissionPnl.Queries(first,last).Distinct()
            .Select(q=>(Query:q,Rate:rate(q))).Where(p=>p.Rate is not null).Select(p=>KeyValuePair.Create(p.Query,Rate(p.Query,p.Rate!.Value))));
        return FxCommissionPnl.Compare(CommissionPnl.Compare(first,last,CommissionPnl.Policy),market).Rows.Single();
    }
    // A market holding exactly the rates listed by hand. The bridge must ask for those and no others: a rate it reads
    // without asking is missing here, and one it asks for without need fails the comparison.
    private static FxCommissionReport Exact(CommissionPnlPoint first,CommissionPnlPoint last,params (FxPnlRateQuery Query,SignedRatio Rate)[] rates)
    {
        var asked=FxCommissionPnl.Queries(first,last).ToHashSet();
        if(!asked.SetEquals(rates.Select(r=>r.Query)))throw new Exception($"The fee bridge asks for {asked.Count} rates where these {rates.Length} are what it needs.");
        return FxCommissionPnl.Compare(CommissionPnl.Compare(first,last,CommissionPnl.Policy),
            new(C("usd"),FxReportingNumerics.Policy,rates.Select(r=>KeyValuePair.Create(r.Query,Rate(r.Query,r.Rate)))));
    }
    private static (FxPnlRateQuery,SignedRatio) Q(DateTimeOffset at,DateTimeOffset known,FxPnlRateUse use,long hundredths,string currency="eur")=>
        (new(C(currency),at,known,use),R(hundredths,100));
    private static SignedRatio R(long numerator,long denominator)=>new(numerator,denominator);
    private static SignedRatio? ByInstant(FxPnlRateQuery q)=>q.At==At?R(110,100):q.At==End?R(120,100):R(115,100);

    internal static int Run()
    {
        var known=End.AddDays(1);

        // The design's worked case: EUR -100 unpaid at 1.10, pay -40 at 1.15, close at 1.20.
        var book=new Book();var charge=book.Charge("-100",At);var payment=book.Payment(charge,"-40",At.AddDays(1));
        var worked=Exact(book.Point(At,known,payment),book.Point(End,known.AddDays(1),payment),Q(At,known,FxPnlRateUse.Endpoint,110),
            Q(At,known.AddDays(1),FxPnlRateUse.Endpoint,110),Q(payment.EffectiveAt,known.AddDays(1),FxPnlRateUse.Cash,115),Q(End,known.AddDays(1),FxPnlRateUse.Endpoint,120));
        if(worked.Policy!="fx_commission_unpaid_paid_bridge_v2")throw new Exception("The translated fee bridge does not state its policy.");
        var row=worked.Rows.Single();var v=row.Values!;
        Equal(v.OpeningUnpaid,"-110");Equal(v.PeriodPayments,"-46");Equal(v.ClosingUnpaid,"-72");
        // -100 x (1.15 - 1.10) before the payment, -60 x (1.20 - 1.15) after it.
        Equal(v.FxRemeasurement,"-8");Equal(v.QuantizationAdjustment,"0");
        Equal(v.PriorKnowledgeAdjustment,"0");Equal(v.OpeningFxCorrection,"0");Equal(v.PriorCorrections,"0");Equal(v.PriorFxRemeasurement,"0");
        Equal(row.Paid!.Opening,"0");Equal(row.Paid.Closing,"-46");

        // The same case with the payment corrected to -45 in a later view.
        var corrected=payment with{Revision=2,KnownAt=known.AddHours(1),Amount=ExactMoney.Parse("-45",C("eur"))};
        var later=Bridge(book.Point(At,known,payment),book.Point(End,known.AddDays(1),corrected),ByInstant).Values!;
        Equal(later.PeriodPayments,"-51.75");Equal(later.FxRemeasurement,"-7.75");Equal(later.ClosingUnpaid,"-66");Equal(later.OpeningUnpaid,"-110");

        // Three EUR -1 fees at 1/3, then 2/3. Each fee rounds on its own; the outstanding
        // EUR -3 moves by exactly -1, and the two roundings are stated, not booked as FX.
        var thirds=new Book();foreach(var _ in Enumerable.Range(0,3))thirds.Charge("-1",At.AddHours(-1));
        var exact=Bridge(thirds.Point(At,known),thirds.Point(End,known),q=>q.At==End?R(2,3):R(1,3)).Values!;
        Equal(exact.RestatedOpeningUnpaid,"-0.999999999999999999");Equal(exact.ClosingUnpaid,"-2.000000000000000001");
        Equal(exact.FxRemeasurement,"-1");Equal(exact.QuantizationAdjustment,"-0.000000000000000002");

        // A payment before the opening corrected from -40 to -45: paid at 1.05, opening at 1.10.
        // Native paid + unpaid is unchanged, so the translated total moves only by labelled FX.
        var prior=new Book();var old=prior.Charge("-100",At.AddDays(-2));var paid=prior.Payment(old,"-40",At.AddDays(-1));
        var repaid=paid with{Revision=2,KnownAt=At.AddHours(2),Amount=ExactMoney.Parse("-45",C("eur"))};
        SignedRatio? Prior(FxPnlRateQuery q)=>q.Use==FxPnlRateUse.Cash?R(105,100):q.At==End?R(120,100):R(110,100);
        var split=Bridge(prior.Point(At,At.AddHours(1),paid),prior.Point(End,End.AddHours(1),repaid),Prior);var s=split.Values!;
        Equal(s.OpeningUnpaid,"-66");Equal(s.RestatedOpeningUnpaid,"-60.5");Equal(s.PriorKnowledgeAdjustment,"5.5");
        Equal(s.PriorCorrections,"5.25");Equal(s.PriorFxRemeasurement,"0.25");Equal(s.OpeningFxCorrection,"0");
        Equal(split.Paid!.Opening,"-42");Equal(split.Paid.Corrections,"-5.25");Equal(split.Paid.FxCorrection,"0");Equal(split.Paid.RestatedOpening,"-47.25");
        Equal(s.PriorCorrections.Add(split.Paid.Corrections),"0");
        Equal(s.FxRemeasurement,"-5.5");Equal(s.ClosingUnpaid,"-66");

        // The opening rate itself corrected between the cutoffs, 1.10 to 1.12, and the old
        // payment's rate corrected from 1.05 to 1.06. No native fact changes.
        SignedRatio? Revised(FxPnlRateQuery q)=>q.Use==FxPnlRateUse.Cash?q.KnownAt==At.AddHours(1)?R(105,100):R(106,100):
            q.At==End?R(120,100):q.KnownAt==At.AddHours(1)?R(110,100):R(112,100);
        var evidence=Bridge(prior.Point(At,At.AddHours(1),paid),prior.Point(End,End.AddHours(1),paid),Revised);var e=evidence.Values!;
        Equal(e.OpeningUnpaid,"-66");Equal(e.OpeningFxCorrection,"-1.2");Equal(e.PriorCorrections,"0");Equal(e.PriorFxRemeasurement,"0");
        Equal(e.RestatedOpeningUnpaid,"-67.2");Equal(e.FxRemeasurement,"-4.8");
        Equal(evidence.Paid!.FxCorrection,"-0.4");Equal(evidence.Paid.Corrections,"0");Equal(evidence.Paid.RestatedOpening,"-42.4");

        // A fee first known after the opening cutoff but effective before the opening:
        // it enters at its own event's rate and is carried to the opening.
        var backdated=new Book();backdated.Charge("-100",At.AddDays(-2));backdated.Charge("-10",At.AddDays(-1),At.AddHours(2));
        var late=Bridge(backdated.Point(At,At.AddHours(1)),backdated.Point(End,End.AddHours(1)),Prior).Values!;
        Equal(late.OpeningUnpaid,"-110");Equal(late.PriorCorrections,"-10.5");Equal(late.PriorFxRemeasurement,"-0.5");Equal(late.RestatedOpeningUnpaid,"-121");

        // The same late fee where the opening cutoff knew of no fee at all: nothing was outstanding as known, and the
        // restated opening reads the opening rate under the closing cutoff alone.
        var unknown=new Book();unknown.Charge("-10",At.AddDays(-1),At.AddHours(2));
        var surfaced=Exact(unknown.Point(At,At.AddHours(1)),unknown.Point(End,End.AddHours(1)),Q(At,End.AddHours(1),FxPnlRateUse.Endpoint,110),
            Q(At.AddDays(-1),End.AddHours(1),FxPnlRateUse.Cash,105),Q(End,End.AddHours(1),FxPnlRateUse.Endpoint,120)).Rows.Single().Values!;
        Equal(surfaced.OpeningUnpaid,"0");Equal(surfaced.PriorCorrections,"-10.5");Equal(surfaced.PriorFxRemeasurement,"-0.5");
        Equal(surfaced.RestatedOpeningUnpaid,"-11");Equal(surfaced.FxRemeasurement,"-1");Equal(surfaced.ClosingUnpaid,"-12");

        // A first fee charged within the period. Nothing is outstanding at the opening, so no opening rate is read;
        // the fee enters at 1.15 and is carried to the closing 1.20.
        var fresh=new Book();var charged=fresh.Charge("-100",At.AddDays(1));
        var opened=Exact(fresh.Point(At,known),fresh.Point(End,known.AddDays(1)),
            Q(charged.EffectiveAt,known.AddDays(1),FxPnlRateUse.Cash,115),Q(End,known.AddDays(1),FxPnlRateUse.Endpoint,120)).Rows.Single();
        Equal(opened.Values!.OpeningUnpaid,"0");Equal(opened.Values.RestatedOpeningUnpaid,"0");Equal(opened.Values.PeriodDeterminations,"-115");
        Equal(opened.Values.FxRemeasurement,"-5");Equal(opened.Values.QuantizationAdjustment,"0");Equal(opened.Values.ClosingUnpaid,"-120");
        Equal(opened.Paid!.Opening,"0");Equal(opened.Paid.Closing,"0");

        // A payment recorded before the opening and later corrected to have been made after it. It leaves the opening
        // at its old event's rate, 1.05, and is paid in the period at its new one, 1.15.
        var moved=new Book();var owed=moved.Charge("-100",At.AddDays(-2));var early=moved.Payment(owed,"-40",At.AddDays(-1));
        var deferred=early with{Revision=2,KnownAt=At.AddHours(2),EffectiveAt=At.AddDays(1)};var was=At.AddHours(1);var now=End.AddHours(1);
        var shifted=Exact(moved.Point(At,was,early),moved.Point(End,now,deferred),Q(At,was,FxPnlRateUse.Endpoint,110),Q(At,now,FxPnlRateUse.Endpoint,110),
            Q(End,now,FxPnlRateUse.Endpoint,120),Q(early.EffectiveAt,was,FxPnlRateUse.Cash,105),Q(early.EffectiveAt,now,FxPnlRateUse.Cash,105),
            Q(deferred.EffectiveAt,now,FxPnlRateUse.Cash,115)).Rows.Single();
        Equal(shifted.Values!.OpeningUnpaid,"-66");Equal(shifted.Values.PriorCorrections,"-42");Equal(shifted.Values.PriorFxRemeasurement,"-2");
        Equal(shifted.Values.RestatedOpeningUnpaid,"-110");Equal(shifted.Values.PeriodPayments,"-46");Equal(shifted.Values.FxRemeasurement,"-8");
        Equal(shifted.Values.ClosingUnpaid,"-72");
        Equal(shifted.Paid!.Opening,"-42");Equal(shifted.Paid.FxCorrection,"0");Equal(shifted.Paid.Corrections,"42");
        Equal(shifted.Paid.RestatedOpening,"0");Equal(shifted.Paid.Closing,"-46");

        // Two books in two currencies stay two rows, each at its own currency's rates.
        var euros=new Book();euros.Charge("-100",At.AddHours(-1));var pounds=new Book("gbp");pounds.Charge("-10",At.AddHours(-1));
        CommissionPnlPoint Both(DateTimeOffset time)
        {
            var one=euros.Point(time,known);var other=pounds.Point(time,known);
            return one with{Facts=[..one.Facts,..other.Facts],Assessments=[..one.Assessments,..other.Assessments]};
        }
        var pair=Exact(Both(At),Both(End),Q(At,known,FxPnlRateUse.Endpoint,110),Q(End,known,FxPnlRateUse.Endpoint,120),
            Q(At,known,FxPnlRateUse.Endpoint,130,"gbp"),Q(End,known,FxPnlRateUse.Endpoint,150,"gbp")).Rows;
        var inEuros=pair.Single(r=>r.Native.BookId==euros.Id).Values!;var inPounds=pair.Single(r=>r.Native.BookId==pounds.Id).Values!;
        Equal(inEuros.OpeningUnpaid,"-110");Equal(inEuros.FxRemeasurement,"-10");Equal(inEuros.ClosingUnpaid,"-120");
        Equal(inPounds.OpeningUnpaid,"-13");Equal(inPounds.FxRemeasurement,"-2");Equal(inPounds.ClosingUnpaid,"-15");

        // A payment made exactly at the closing instant under a cash rate that differs
        // from the endpoint rate there: the difference on the remaining balance is FX.
        var atClose=new Book();var due=atClose.Charge("-100",At.AddHours(-1));var settle=atClose.Payment(due,"-40",End);
        var edge=Bridge(atClose.Point(At,known,settle),atClose.Point(End,known,settle),q=>q.At==At?R(110,100):q.Use==FxPnlRateUse.Cash?R(115,100):R(120,100)).Values!;
        Equal(edge.PeriodPayments,"-46");Equal(edge.FxRemeasurement,"-8");Equal(edge.ClosingUnpaid,"-72");

        // Many fees, payments and a reversal at awkward rates, each amount a whole number of EUR tenths at a rate over
        // 997. Every level and period line is worked here leaf by leaf with its own half-even rounding. The FX line is
        // compared with the exact movement of each fee and payment from its own entry rate to the closing rate, a
        // different route to the same figure, and may differ from it only by rounding.
        var many=new Book();var flows=new List<AccountingFlow>();var leaves=new List<(long Tenths,DateTimeOffset At,string Line)>();
        long Rate997(DateTimeOffset at)=>1000+(at-At).Ticks/TimeSpan.TicksPerHour*7;
        for(var n=0;n<40;n++)
        {
            var feeTenths=-((n+1)*10+n*7%10);var feeAt=At.AddHours(n-10);
            var fee=many.Charge("-"+(n+1)+"."+(n*7%10),feeAt);leaves.Add((feeTenths,feeAt,"determination"));
            if(n%3!=0)continue;
            flows.Add(many.Payment(fee,"-"+(n+1),feeAt.AddHours(5)));leaves.Add(((n+1)*10,feeAt.AddHours(5),"payment"));
        }
        var undone=many.Facts[5];var undoneAt=At.AddHours(20);leaves.Add((65,undoneAt,"reversal"));
        many.Facts.Add(undone with{Id=Guid.NewGuid(),EffectiveAt=undoneAt,KnownAt=undoneAt,Amount=undone.Amount.Scale(ExactDecimal.Parse("-1")),Reverses=undone.Id,BindingId=Guid.NewGuid()});
        var busy=Bridge(many.Point(At,known,[..flows]),many.Point(End,known,[..flows]),q=>R(Rate997(q.At),997)).Values!;
        // Tenths of EUR at a rate over 997, in units of the eighteenth decimal place.
        BigInteger Converted(long tenths,long rate)=>HalfEven(tenths*rate*BigInteger.Pow(10,18),9970);
        BigInteger Sum(IEnumerable<BigInteger> values)=>values.Aggregate(BigInteger.Zero,(sum,value)=>sum+value);
        BigInteger Line(string line)=>Sum(leaves.Where(l=>l.At>At&&l.Line==line).Select(l=>Converted(l.Tenths,Rate997(l.At))));
        Same(busy.RestatedOpeningUnpaid,Sum(leaves.Where(l=>l.At<=At).Select(l=>Converted(l.Tenths,Rate997(At)))));
        Same(busy.ClosingUnpaid,Sum(leaves.Select(l=>Converted(l.Tenths,Rate997(End)))));
        Same(busy.PeriodDeterminations,Line("determination"));Same(busy.PeriodPayments,-Line("payment"));
        Same(busy.PeriodReversals,Line("reversal"));Equal(busy.PeriodReversals,"7.432296890672016048");
        var instants=leaves.Where(l=>l.At>At).Select(l=>l.At).Distinct().Count();
        var exactMovement=Sum(leaves.Select(l=>l.Tenths*(Rate997(End)-Rate997(l.At<=At?At:l.At))*BigInteger.One));
        // exactMovement is in tenths of EUR times rate numerators over 997; each segment end rounds once.
        if(BigInteger.Abs(Scaled(busy.FxRemeasurement)*9970-exactMovement*BigInteger.Pow(10,18))>(instants+1)*9970)
            throw new Exception("FX on the outstanding balance departs from the exact per-fact movement by more than its rounding.");
        // What is left is rounding: at most half a unit of the last place for each amount converted on the way.
        var quantized=Scaled(busy.ClosingUnpaid)-Scaled(busy.RestatedOpeningUnpaid)-Scaled(busy.PeriodDeterminations)-Scaled(busy.PeriodReversals)
            +Scaled(busy.PeriodPayments)-Scaled(busy.FxRemeasurement);
        Same(busy.QuantizationAdjustment,quantized);
        if(BigInteger.Abs(quantized)*2>2*leaves.Count+2*instants+2)throw new Exception("The stated rounding exceeds what rounding the converted amounts can produce.");

        // The bound the bridge holds that line to: half a unit of the eighteenth place for each converted amount.
        bool Rounding(string amount,int amounts)=>FxReportingNumerics.WithinRounding(ExactMoney.Parse(amount,C("usd")),amounts,FxReportingNumerics.Policy);
        if(!Rounding("0",0)||!Rounding("-0.000000000000000001",2)||!Rounding("0.000000000000000002",4)||
            Rounding("0.000000000000000001",1)||Rounding("-0.000000000000000002",3)||Rounding("0.01",1000))
            throw new Exception("The rounding bound is not half a unit of the last place per converted amount.");

        // Missing FX never becomes zero. A missing rate for an old payment withholds the
        // paid balances only; the unpaid bridge does not read it.
        var none=Bridge(book.Point(At,known,payment),book.Point(End,known.AddDays(1),payment),_=>null);
        if(none.Values is not null||none.ErrorCode!="fx_rate_missing"||none.Paid is not null||none.PaidErrorCode!="fx_rate_missing")throw new Exception("Missing fee FX became zero.");
        var history=Bridge(prior.Point(At,known,paid),prior.Point(End,known,paid),q=>q.Use==FxPnlRateUse.Cash?null:ByInstant(q));
        if(history.Values is null||history.Paid is not null||history.PaidErrorCode!="fx_rate_missing")throw new Exception("An old payment without FX withheld the unpaid bridge.");
        Equal(history.Values.OpeningUnpaid,"-66");Equal(history.Values.FxRemeasurement,"-6");
        Equal(CommissionPnl.Compare(book.Point(At,known,payment),book.Point(End,known.AddDays(1),payment),CommissionPnl.Policy).Rows.Single().ClosingUnpaid,"-60");
        Console.WriteLine("PASS translated fee bridge: FX on the outstanding balance between events, stated rounding, corrected prior fees and payments at their own rates, opening and payment FX corrections, and missing FX withheld per balance.");
        return 1;
    }
    // The amount in units of the eighteenth decimal place.
    private static BigInteger Scaled(ExactMoney money)
    {
        var text=money.ToExactString();var point=text.IndexOf('.');var decimals=point<0?0:text.Length-point-1;
        return BigInteger.Parse(text.Replace(".",""))*BigInteger.Pow(10,18-decimals);
    }
    // The nearest whole number to a fraction with a positive denominator, a tie going to the even neighbour.
    private static BigInteger HalfEven(BigInteger numerator,BigInteger denominator)
    {
        var whole=BigInteger.DivRem(numerator,denominator,out var remainder);var twice=BigInteger.Abs(remainder)*2;
        return twice>denominator||twice==denominator&&!whole.IsEven?whole+numerator.Sign:whole;
    }
    private static void Same(ExactMoney money,BigInteger expected)
    {if(Scaled(money)!=expected)throw new Exception($"Expected {expected} in the eighteenth place, got {money.ToExactString()}.");}
    private static void Equal(ExactMoney money,string expected)
    {if(money.ToExactString()!=expected)throw new Exception($"Expected {expected}, got {money.ToExactString()}.");}
}
