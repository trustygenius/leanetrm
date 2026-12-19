using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;

internal static class FxPnlChecks
{
    internal static int Run()
    {
        var references=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());
        ReferenceKey R(string code)=>new(references,code);
        var at=DateTimeOffset.Parse("2026-11-20T16:00:00Z");var end=at.AddDays(3);var oldKnowledge=end.AddDays(1);var later=oldKnowledge.AddDays(1);
        var owner=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        var flowId=Guid.NewGuid();
        ExactMoney Money(string text,ReferenceKey currency)=>ExactMoney.Parse(text,currency);
        FxPnlPoint Point(DateTimeOffset time,DateTimeOffset known,ReferenceKey currency,string value,ImmutableArray<AccountingFlow> cash)=>
            new(new(Guid.NewGuid(),Guid.NewGuid(),time,known,[new(owner,Money(value,currency))],cash,PnlAccountingCoverage.Complete),
                ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty.Add(owner,FxPnlValueBasis.CurrentPresentValue));
        // These rates are obtained from real same-anchor zero-rate bundles, not
        // translated native cash revisions or fabricated allocation identities.
        FxReportingRate Rate(ReferenceKey currency,DateTimeOffset time,DateTimeOffset known,string mid)=>FxPnlFixture.Rate(currency,R("usd"),time,known,mid);
        foreach(var currency in new[]{R("eur"),R("gbp"),R("cad")})
        {
            var opening=Point(at,oldKnowledge,currency,"100",[]);var closing=Point(end,later,currency,"105",[]);
            var rates=new FxReportingMarket(R("usd"),FxReportingNumerics.Policy,
                [new(new(currency,at,oldKnowledge,FxPnlRateUse.Endpoint),Rate(currency,at,oldKnowledge,"1.1")),
                 new(new(currency,end,later,FxPnlRateUse.Endpoint),Rate(currency,end,later,"1.2"))]);
            var joint=FxReportingPnl.Compare(opening,closing,rates);
            Equal(joint.Total!.EconomicPnl,"16");Equal(joint.Native.Positions.Single().EconomicPnl,"5");
            var paid=new AccountingFlow(flowId,1,owner,end,later,Money("100",currency),AccountingFlowKind.EconomicCash);
            var paidRates=new FxReportingMarket(R("usd"),FxReportingNumerics.Policy,
                [new(new(currency,at,oldKnowledge,FxPnlRateUse.Endpoint),Rate(currency,at,oldKnowledge,"1.1")),
                 new(new(currency,end,later,FxPnlRateUse.Endpoint),Rate(currency,end,later,"1.1")),
                 new(new(currency,end,later,FxPnlRateUse.Cash),Rate(currency,end,later,"1.1"))]);
            var settled=FxReportingPnl.Compare(opening,Point(end,later,currency,"0",[paid]),paidRates);
            Equal(settled.Total!.EconomicPnl,"0");Equal(settled.Total.PeriodCash,"110");
            // FX correction changes no native allocation revision or amount.
            var historical=paid with{EffectiveAt=at.AddHours(-1),KnownAt=oldKnowledge.AddHours(-1)};
            var corrections=new FxReportingMarket(R("usd"),FxReportingNumerics.Policy,
                [new(new(currency,at,oldKnowledge,FxPnlRateUse.Endpoint),Rate(currency,at,oldKnowledge,"1.1")),
                 new(new(currency,end,later,FxPnlRateUse.Endpoint),Rate(currency,end,later,"1.1")),
                 new(new(currency,historical.EffectiveAt,oldKnowledge,FxPnlRateUse.Cash),Rate(currency,historical.EffectiveAt,oldKnowledge,"1.1")),
                 new(new(currency,historical.EffectiveAt,later,FxPnlRateUse.Cash),Rate(currency,historical.EffectiveAt,later,"1.12"))]);
            var corrected=FxReportingPnl.Compare(Point(at,oldKnowledge,currency,"0",[historical]),Point(end,later,currency,"0",[historical]),corrections);
            Equal(corrected.Native.Positions.Single().PriorCashKnowledgeAdjustment,"0");Equal(corrected.Total!.PriorCashKnowledgeAdjustment,"2");
            var revised=historical with{Revision=2,KnownAt=later,Amount=Money("110",currency)};
            var both=FxReportingPnl.Compare(Point(at,oldKnowledge,currency,"0",[historical]),Point(end,later,currency,"0",[revised]),corrections);
            Equal(both.Native.Positions.Single().PriorCashKnowledgeAdjustment,"10");Equal(both.Total!.PriorCashKnowledgeAdjustment,"13.2");
            var restatedRates=new FxReportingMarket(R("usd"),FxReportingNumerics.Policy,
                [new(new(currency,at,later,FxPnlRateUse.Endpoint),Rate(currency,at,later,"1.1")),
                 new(new(currency,end,later,FxPnlRateUse.Endpoint),Rate(currency,end,later,"1.1")),
                 new(new(currency,historical.EffectiveAt,later,FxPnlRateUse.Cash),Rate(currency,historical.EffectiveAt,later,"1.12"))]);
            Equal(FxReportingPnl.Compare(Point(at,later,currency,"0",[revised]),Point(end,later,currency,"0",[revised]),restatedRates).Total!.PriorCashKnowledgeAdjustment,"0");
            var missing=FxReportingPnl.Compare(opening,closing,new(R("usd"),FxReportingNumerics.Policy,[]));
            if(missing.Total is not null||missing.Positions.Single().ErrorCode!="fx_rate_missing")throw new Exception("Missing FX produced a complete reporting total.");
            Equal(missing.Native.Positions.Single().EconomicPnl,"5");
            var untyped=FxReportingPnl.Compare(opening with{ValueBases=ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty},closing,rates);
            if(untyped.Total is not null||untyped.Positions.Single().ErrorCode!="fx_value_basis")throw new Exception("An undeclared native value basis was converted.");
            var fee=new AccountingFlow(Guid.NewGuid(),1,owner,end,later,Money("-3",currency),AccountingFlowKind.Commission);
            var missingFee=FxReportingPnl.Compare(opening,closing with{Accounting=closing.Accounting with{Flows=[fee]}},rates);
            if(missingFee.Total is null)throw new Exception("Missing commission FX hid complete gross reporting P&L.");
            Equal(missingFee.Total.EconomicPnl,"16");
            if(missingFee.Commissions.Amount is not null||missingFee.Positions.Single().Commissions.ErrorCode!="fx_rate_missing")
                throw new Exception("Missing commission FX was reported as a complete fee amount.");
        }
        Console.WriteLine("PASS FX P&L across EUR, GBP and CAD: native values preserved, joint movement, paid lifecycle conservation, independent FX cash corrections and incomplete translation refusal.");
        Knowledge();
        Rows();
        Markets();
        return 4;
    }
    // Cash from before the opening, and a later correction of the opening rate, across the two knowledge cutoffs.
    private static void Knowledge()
    {
        var references=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());
        var eur=new ReferenceKey(references,"eur");var usd=new ReferenceKey(references,"usd");
        var at=DateTimeOffset.Parse("2031-01-02T16:00:00Z");var end=at.AddDays(1);var known=at.AddHours(1);var later=end.AddHours(1);
        var owner=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        var held=ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty.Add(owner,FxPnlValueBasis.CurrentPresentValue);
        FxPnlPoint Point(DateTimeOffset time,DateTimeOffset cutoff,string? value,params AccountingFlow[] cash)=>
            new(new(Guid.NewGuid(),Guid.NewGuid(),time,cutoff,value is null?[]:[new(owner,ExactMoney.Parse(value,eur))],[..cash],PnlAccountingCoverage.Complete),
                value is null?ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty:held);
        FxPnlRateQuery Query(DateTimeOffset time,DateTimeOffset cutoff,FxPnlRateUse use)=>new(eur,time,cutoff,use);
        KeyValuePair<FxPnlRateQuery,FxReportingRate> Rate(DateTimeOffset time,DateTimeOffset cutoff,FxPnlRateUse use,string mid)=>
            new(Query(time,cutoff,use),FxPnlFixture.Rate(eur,usd,time,cutoff,mid));
        FxReportingMarket Market(KeyValuePair<FxPnlRateQuery,FxReportingRate>[] rates,params KeyValuePair<FxPnlRateQuery,FxMissingRate>[] missing)=>
            new(usd,FxReportingNumerics.Policy,rates,missing);
        AccountingFlow Flow(DateTimeOffset time,string amount,AccountingFlowKind kind=AccountingFlowKind.EconomicCash)=>
            new(Guid.NewGuid(),1,owner,time,time,ExactMoney.Parse(amount,eur),kind);
        FxPnlPoint Estimated(FxPnlPoint point)=>point with{Accounting=point.Accounting with{Positions=[..point.Accounting.Positions.Select(p=>p with{UnassessedDays=1})]}};
        void Same<T>(IEnumerable<T> actual,params T[] expected)
        {if(!actual.ToHashSet().SetEquals(expected))throw new Exception($"Expected {expected.Length} distinct entries, got {string.Join("; ",actual)}.");}

        // History from long before any FX source: a receipt, a commission payment and a transfer, none of them revised.
        var longAgo=at.AddDays(-400);
        var receipt=Flow(longAgo,"100");var payment=Flow(longAgo.AddDays(1),"-3",AccountingFlowKind.Commission);
        var transfer=Flow(longAgo.AddDays(2),"25",AccountingFlowKind.NonEarningTransfer);
        var history=new[]{receipt,payment,transfer};
        // A restated report recognizes them equally at both endpoints under one cutoff, so it reads no rate for them.
        var restatedOpening=Point(at,later,"100",history);var restatedClosing=Point(end,later,"100",history);
        Same(FxReportingPnl.Queries(restatedOpening.Accounting,restatedClosing.Accounting),Query(at,later,FxPnlRateUse.Endpoint),Query(end,later,FxPnlRateUse.Endpoint));
        var restated=FxReportingPnl.Compare(restatedOpening,restatedClosing,
            Market([Rate(at,later,FxPnlRateUse.Endpoint,"1.1"),Rate(end,later,FxPnlRateUse.Endpoint,"1.2")]));
        Equal(restated.Total!.EconomicPnl,"10");Equal(restated.Total.PriorCashKnowledgeAdjustment,"0");Equal(restated.Total.NonEarningTransfers,"0");
        Equal(restated.Commissions.Amount!,"0");Equal(restated.OpeningFxCorrection.Amount!,"0");
        if(!restated.UnconvertedPriorFlows.IsEmpty)throw new Exception("A restated report listed cash it never needed to convert.");

        // As known at each endpoint, the same history is converted under both cutoffs.
        var opening=Point(at,known,"100",history);var closing=Point(end,later,"100",history);
        var endpoints=new[]{Rate(at,known,FxPnlRateUse.Endpoint,"1.1"),Rate(end,later,FxPnlRateUse.Endpoint,"1.2"),Rate(at,later,FxPnlRateUse.Endpoint,"1.1")};
        FxPnlRateUse Use(AccountingFlow flow)=>flow.Kind==AccountingFlowKind.NonEarningTransfer?FxPnlRateUse.Transfer:FxPnlRateUse.Cash;
        Same(FxReportingPnl.Queries(opening.Accounting,closing.Accounting),
            [..endpoints.Select(r=>r.Key),..history.SelectMany(f=>new[]{Query(f.EffectiveAt,known,Use(f)),Query(f.EffectiveAt,later,Use(f))})]);
        FxMissingRate NoClose(string? state="2029-11-28:none")=>new("fx_bundle_missing","The scheduled FX close is missing at this knowledge cutoff.",state);
        KeyValuePair<FxPnlRateQuery,FxMissingRate>[] Unread(Func<AccountingFlow,FxMissingRate> before,Func<AccountingFlow,FxMissingRate> after)=>
            [..history.SelectMany(f=>new KeyValuePair<FxPnlRateQuery,FxMissingRate>[]{new(Query(f.EffectiveAt,known,Use(f)),before(f)),new(Query(f.EffectiveAt,later,Use(f)),after(f))})];
        // Neither cutoff can read those instants, for one reason and from one source state: no adjustment, each flow listed.
        var unread=FxReportingPnl.Compare(opening,closing,Market(endpoints,Unread(_=>NoClose(),_=>NoClose())));
        Equal(unread.Total!.EconomicPnl,"10");Equal(unread.Total.PriorCashKnowledgeAdjustment,"0");Equal(unread.Total.NonEarningTransfers,"0");Equal(unread.Commissions.Amount!,"0");
        Same(unread.UnconvertedPriorFlows.Select(f=>(f.Flow,f.Code)),[..history.Select(f=>(f,"fx_bundle_missing"))]);
        // Anything less is not that identity, and stays unavailable: a source state that differs or was not established,
        // a different reason, a rate under only one cutoff, or no stated reason at all.
        void Refused(FxReportingMarket market,string label)
        {
            var report=FxReportingPnl.Compare(opening,closing,market);
            if(report.Total is not null||report.Positions.Single().ErrorCode!="fx_rate_missing"||report.Commissions.Amount is not null||!report.UnconvertedPriorFlows.IsEmpty)
                throw new Exception("Prior cash was treated as unchanged in translation although "+label+".");
        }
        Refused(Market(endpoints,Unread(_=>NoClose(),_=>NoClose("2029-11-28:"+Guid.NewGuid()))),"a close appeared between the cutoffs");
        Refused(Market(endpoints,Unread(_=>NoClose(null),_=>NoClose(null))),"the source state was never established");
        Refused(Market(endpoints,Unread(_=>NoClose(),_=>NoClose()with{Code="fx_carry_age"})),"the two cutoffs fail for different reasons");
        Refused(Market([..endpoints,..history.Select(f=>Rate(f.EffectiveAt,later,Use(f),"1.3"))],
            [..history.Select(f=>new KeyValuePair<FxPnlRateQuery,FxMissingRate>(Query(f.EffectiveAt,known,Use(f)),NoClose()))]),"the later cutoff can read the rate");
        Refused(Market([..endpoints,..history.Select(f=>Rate(f.EffectiveAt,known,Use(f),"1.3"))],
            [..history.Select(f=>new KeyValuePair<FxPnlRateQuery,FxMissingRate>(Query(f.EffectiveAt,later,Use(f)),NoClose()))]),"only the earlier cutoff can read the rate");
        Refused(Market(endpoints),"no reason was stated");
        // One flow with weaker evidence withholds the holding, and nothing is listed beside an unavailable row.
        var mixed=FxReportingPnl.Compare(opening,closing,Market(endpoints,
            Unread(_=>NoClose(),f=>f==transfer?NoClose("2029-11-30:"+Guid.NewGuid()):NoClose())));
        if(mixed.Total is not null||mixed.Positions.Single().ErrorCode!="fx_rate_missing")throw new Exception("One unread transfer with a changed source did not withhold its holding.");
        Equal(mixed.Commissions.Amount!,"0");Same(mixed.UnconvertedPriorFlows.Select(f=>f.Flow),payment);
        // A holding whose native value is only an estimate has no translated row either. Its fee line is stated, so
        // the commission payment behind that line is the one flow listed.
        var unreadEstimate=FxReportingPnl.Compare(Estimated(opening),closing,Market(endpoints,Unread(_=>NoClose(),_=>NoClose())));
        if(unreadEstimate.Total is not null||unreadEstimate.Positions.Single() is not{Values:null,ErrorCode:"pnl_incomplete_valuation"})
            throw new Exception("An estimated native value produced a translated row.");
        Equal(unreadEstimate.Commissions.Amount!,"0");Same(unreadEstimate.UnconvertedPriorFlows.Select(f=>f.Flow),payment);
        // A revised amount is two different leaves, so it needs both rates whatever the source state.
        var revised=receipt with{Revision=2,KnownAt=later,Amount=ExactMoney.Parse("110",eur)};
        var changed=FxReportingPnl.Compare(Point(at,known,"100",receipt),Point(end,later,"100",revised),Market(endpoints,
            new KeyValuePair<FxPnlRateQuery,FxMissingRate>(Query(longAgo,known,FxPnlRateUse.Cash),NoClose()),new(Query(longAgo,later,FxPnlRateUse.Cash),NoClose())));
        if(changed.Total is not null||changed.Positions.Single().ErrorCode!="fx_rate_missing"||!changed.UnconvertedPriorFlows.IsEmpty)
            throw new Exception("A revised prior amount was reported without its two conversions.");

        // The opening rate is corrected from 1.10 to 1.12 after the opening cutoff. EUR 100 is held at the opening and
        // received two hours later: native P&L is nothing, and the report converts the receipt under closing knowledge.
        var received=Flow(at.AddHours(2),"100");
        var paid=Point(end,later,null,received);var start=Point(at,known,"100");
        var cash=Rate(received.EffectiveAt,later,FxPnlRateUse.Cash,"1.12");
        var asKnown=new[]{Rate(at,known,FxPnlRateUse.Endpoint,"1.1"),cash};var correctedOpening=Rate(at,later,FxPnlRateUse.Endpoint,"1.12");
        Same(FxReportingPnl.Queries(start.Accounting,paid.Accounting),[..asKnown.Select(r=>r.Key),correctedOpening.Key]);
        var corrected=FxReportingPnl.Compare(start,paid,Market([..asKnown,correctedOpening]));
        Equal(corrected.Native.Positions.Single().EconomicPnl,"0");Equal(corrected.Total!.PeriodCash,"112");Equal(corrected.Total.EconomicPnl,"2");
        Equal(corrected.OpeningFxCorrection.Amount!,"2");Equal(corrected.Positions.Single().OpeningFxCorrection.Amount!,"2");
        // The line states part of gross P&L; without the corrected opening rate it alone is unavailable.
        var unstated=FxReportingPnl.Compare(start,paid,Market(asKnown));
        Equal(unstated.Total!.EconomicPnl,"2");
        if(unstated.Positions.Single().OpeningFxCorrection is not{Amount:null,ErrorCode:"fx_rate_missing"}||
            unstated.OpeningFxCorrection is not{Amount:null,ErrorCode:"fx_opening_correction_incomplete"})
            throw new Exception("An opening FX correction was stated without the corrected opening rate.");
        // Still held at a closing rate of 1.20: of the USD 10 movement, USD 2 is the correction of the opening rate.
        var kept=FxReportingPnl.Compare(start,Point(end,later,"100"),Market([asKnown[0],correctedOpening,Rate(end,later,FxPnlRateUse.Endpoint,"1.2")]));
        Equal(kept.Total!.EconomicPnl,"10");Equal(kept.OpeningFxCorrection.Amount!,"2");
        // Restated, the opening already uses the corrected rate and there is nothing to state.
        var rerun=FxReportingPnl.Compare(Point(at,later,"100",received),paid,Market([correctedOpening,cash]));
        Equal(rerun.Total!.EconomicPnl,"0");Equal(rerun.OpeningFxCorrection.Amount!,"0");
        // An opening value that is only an estimate cannot state the correction as known, and has none to state restated.
        var estimated=FxReportingPnl.Compare(Estimated(start),paid,Market([..asKnown,correctedOpening]));
        if(estimated.Total is not null||estimated.OpeningFxCorrection.Amount is not null||
            estimated.Positions.Single().OpeningFxCorrection is not{Amount:null,ErrorCode:"pnl_incomplete_valuation"})
            throw new Exception("An opening FX correction was stated on an incomplete opening value.");
        var estimatedRerun=FxReportingPnl.Compare(Estimated(Point(at,later,"100",received)),paid,Market([correctedOpening,cash]));
        if(estimatedRerun.Total is not null||estimatedRerun.Positions.Single() is not{Values:null,ErrorCode:"pnl_incomplete_valuation"})
            throw new Exception("An incomplete opening value produced a translated total.");
        Equal(estimatedRerun.OpeningFxCorrection.Amount!,"0");Equal(estimatedRerun.Positions.Single().OpeningFxCorrection.Amount!,"0");
        Console.WriteLine("PASS FX P&L across knowledge cutoffs: unchanged prior cash reads no rate when restated, an unread rate from one source state is listed with no adjustment, weaker evidence is refused, and a corrected opening rate is stated within gross P&L.");
    }
    // Two holdings in two currencies under one cutoff. Period cash, a transfer and a commission payment each keep
    // their own line and sign, and a holding without a rate withholds the total but not the other holding.
    private static void Rows()
    {
        var references=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());
        var eur=new ReferenceKey(references,"eur");var gbp=new ReferenceKey(references,"gbp");var usd=new ReferenceKey(references,"usd");
        var at=DateTimeOffset.Parse("2031-03-03T16:00:00Z");var end=at.AddDays(1);var known=end.AddHours(1);
        var first=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());var second=new AccountingPositionKey(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        AccountingFlow Flow(int hours,string amount,AccountingFlowKind kind)=>
            new(Guid.NewGuid(),1,first,at.AddHours(hours),at.AddHours(hours),ExactMoney.Parse(amount,eur),kind);
        var received=Flow(2,"10",AccountingFlowKind.EconomicCash);var funded=Flow(3,"25",AccountingFlowKind.NonEarningTransfer);
        var fee=Flow(4,"-3",AccountingFlowKind.Commission);
        FxPnlPoint Point(DateTimeOffset time,string held)=>new(new(Guid.NewGuid(),Guid.NewGuid(),time,known,
                [new(first,ExactMoney.Parse(held,eur)),new(second,ExactMoney.Parse("50",gbp))],[received,funded,fee],PnlAccountingCoverage.Complete),
            ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty.Add(first,FxPnlValueBasis.CurrentPresentValue).Add(second,FxPnlValueBasis.CurrentPresentValue));
        KeyValuePair<FxPnlRateQuery,FxReportingRate> Rate(ReferenceKey currency,DateTimeOffset time,FxPnlRateUse use,string mid)=>
            new(new(currency,time,known,use),FxPnlFixture.Rate(currency,usd,time,known,mid));
        var euro=new[]{Rate(eur,at,FxPnlRateUse.Endpoint,"1.1"),Rate(eur,end,FxPnlRateUse.Endpoint,"1.2"),Rate(eur,received.EffectiveAt,FxPnlRateUse.Cash,"1.15"),
            Rate(eur,funded.EffectiveAt,FxPnlRateUse.Transfer,"1.3"),Rate(eur,fee.EffectiveAt,FxPnlRateUse.Cash,"1.25")};
        var sterling=new[]{Rate(gbp,at,FxPnlRateUse.Endpoint,"1.5"),Rate(gbp,end,FxPnlRateUse.Endpoint,"1.6")};
        var opening=Point(at,"100");var closing=Point(end,"130");
        if(!FxReportingPnl.Queries(opening.Accounting,closing.Accounting).ToHashSet().SetEquals(euro.Concat(sterling).Select(r=>r.Key)))
            throw new Exception("The translated report does not ask for exactly the rates its holdings and period flows need.");
        FxPnlPosition Row(FxPnlReport report,AccountingPositionKey position)=>report.Positions.Single(p=>p.Native.Position==position);

        var report=FxReportingPnl.Compare(opening,closing,new(usd,FxReportingNumerics.Policy,[..euro,..sterling]));
        if(report.Policy!="fx_gross_pnl_translation_v1"||report.NumericalPolicy!="fx_reporting_leaf_half_even_18_v1")
            throw new Exception("The translated report does not state its translation and numerical policies.");
        // EUR 100 at 1.10 to EUR 130 at 1.20 is USD 46. The receipt adds USD 11.50; the transfer of USD 32.50 is not earned.
        var held=Row(report,first).Values!;
        Equal(held.ValueMovement,"46");Equal(held.PeriodCash,"11.5");Equal(held.NonEarningTransfers,"32.5");
        Equal(held.PriorCashKnowledgeAdjustment,"0");Equal(held.EconomicPnl,"25");
        Equal(Row(report,first).Commissions.Amount!,"-3.75");Equal(Row(report,second).Commissions.Amount!,"0");
        Equal(Row(report,second).Values!.EconomicPnl,"5");
        Equal(report.Total!.OpeningValue,"185");Equal(report.Total.ClosingValue,"236");Equal(report.Total.PeriodCash,"11.5");
        Equal(report.Total.NonEarningTransfers,"32.5");Equal(report.Total.EconomicPnl,"30");Equal(report.Commissions.Amount!,"-3.75");
        Equal(report.Native.Positions.Single(p=>p.Position==first).EconomicPnl,"15");

        var partial=FxReportingPnl.Compare(opening,closing,new(usd,FxReportingNumerics.Policy,[..euro,sterling[0]]));
        if(partial.Total is not null||partial.TotalError!="fx_pnl_incomplete"||Row(partial,second) is not{Values:null,ErrorCode:"fx_rate_missing"})
            throw new Exception("A holding without its closing rate did not withhold the translated total.");
        Equal(Row(partial,first).Values!.EconomicPnl,"25");Equal(partial.Commissions.Amount!,"-3.75");
        Console.WriteLine("PASS FX P&L rows: two currencies, signed period cash, transfer and commission lines, exact rate queries, and one unavailable holding withholding only the total.");
    }
    // The prepared market holds one answer per query: a selected rate filed under its own key, or one stated reason.
    private static void Markets()
    {
        var references=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());
        var eur=new ReferenceKey(references,"eur");var gbp=new ReferenceKey(references,"gbp");var usd=new ReferenceKey(references,"usd");
        var at=DateTimeOffset.Parse("2031-03-03T16:00:00Z");var known=at.AddHours(1);
        var query=new FxPnlRateQuery(eur,at,known,FxPnlRateUse.Cash);var rate=FxPnlFixture.Rate(eur,usd,at,known,"1.1");
        FxMissingRate Why(string? state="2031-03-03:none")=>new("fx_bundle_missing","The scheduled FX close is missing at this knowledge cutoff.",state);
        KeyValuePair<FxPnlRateQuery,FxReportingRate> Selected(FxPnlRateQuery filed)=>new(filed,rate);
        KeyValuePair<FxPnlRateQuery,FxMissingRate> Absent(FxPnlRateQuery filed,FxMissingRate why)=>new(filed,why);
        void Refused(string label,ReferenceKey reporting,KeyValuePair<FxPnlRateQuery,FxReportingRate>[] rates,params KeyValuePair<FxPnlRateQuery,FxMissingRate>[] missing)
        {
            try{_=new FxReportingMarket(reporting,FxReportingNumerics.Policy,rates,missing);}
            catch(MarketDataException error)when(error.Code=="fx_rate_context"){return;}
            throw new Exception("The prepared FX market accepted "+label+".");
        }
        Refused("one query selected twice",usd,[Selected(query),Selected(query)]);
        Refused("a rate filed under another instant",usd,[Selected(query with{At=at.AddHours(1)})]);
        Refused("a rate filed under another cutoff",usd,[Selected(query with{KnownAt=known.AddHours(1)})]);
        Refused("a rate filed under another currency",usd,[Selected(query with{Currency=gbp})]);
        Refused("a rate into another reporting currency",gbp,[Selected(query)]);
        Refused("a query both selected and missing",usd,[Selected(query)],Absent(query,Why()));
        Refused("one query missing twice",usd,[],Absent(query,Why()),Absent(query,Why(null)));
        Refused("a missing rate without a reason code",usd,[],Absent(query,Why()with{Code=" "}));
        Refused("a missing rate without a stated reason",usd,[],Absent(query,Why()with{Detail=""}));
        Refused("a blank source state",usd,[],Absent(query,Why(" ")));
        Refused("a missing rate for the reporting currency itself",usd,[],Absent(query with{Currency=usd},Why()));
        var market=new FxReportingMarket(usd,FxReportingNumerics.Policy,[Selected(query)],[Absent(query with{Use=FxPnlRateUse.Transfer},Why(null))]);
        if(market.Rates.Count!=1||market.Missing.Count!=1)throw new Exception("The prepared FX market dropped a selected or missing query.");
        Console.WriteLine("PASS prepared FX market: one selected rate under its exact key or one stated reason per query, and nothing in between.");
    }
    private static void Equal(ExactMoney value,string expected)
    {if(value.ToExactString()!=expected)throw new Exception($"Expected {expected}, got {value.ToExactString()}.");}
}

internal static class FxPnlFixture
{
    internal static FxReportingRate Rate(ReferenceKey from,ReferenceKey to,DateTimeOffset at,DateTimeOffset known,string mid)
        =>FxReportingRate.FromQuote(Curve(from,to,at,known,mid).At(at),false,known);
    internal static FxForwardCurve Curve(ReferenceKey from,ReferenceKey to,DateTimeOffset at,DateTimeOffset known,string mid,
        string baseRate="0",string quoteRate="0",int lag=1)
    {
        var revision=new DefinitionRevision(from.Revision.CatalogId,Guid.NewGuid());var sourceKey=new ReferenceKey(from.Revision,"synthetic_fx");
        var series=Enumerable.Range(0,3).Select(_=>new SeriesKey(revision,Guid.NewGuid())).ToArray();
        var observations=series.Select((s,i)=>new MarketObservation(new(revision.CatalogId,Guid.NewGuid()),s,sourceKey,
            i==0?ObservationRole.IndexFixing:ObservationRole.Parameter,PublicationState.Final,at,ExactDecimal.Parse(i==0?mid:i==1?baseRate:quoteRate))).ToArray();
        var snapshot=new MarketSnapshot(Guid.NewGuid(),revision,at,at,InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering,
            [..observations.Select(o=>new SelectedObservation(new(o.Series,o.Role==ObservationRole.IndexFixing?InputUse.FrozenFact:InputUse.Variable),o))]).WithKnowledge(Guid.NewGuid(),known);
        var day=DateOnly.FromDateTime(at.UtcDateTime);
        var calendar=new CalendarDefinition(new(from.Revision,"synthetic_all_days"),day.AddDays(-1),day.AddDays(366),0,[],CalendarDefinition.Implementation);
        var pair=new FxPairDefinition(new(revision,"synthetic_pair"),from,to,series[0],sourceKey,FxMath.ZeroBasis);
        var clock=OpenEtrm.MarketData.Power.PowerClock.Capture(TimeZoneInfo.Utc);
        var fixing=new FxSpotFixing(Guid.NewGuid(),1,pair,snapshot,observations[0].Key,day,at.AddDays(lag),at,at,new(lag,calendar,calendar,FxSpotSettlement.Policy),
            new(clock,clock,TimeOnly.FromDateTime(at.UtcDateTime),FxSpotDateRule.Policy));
        CurrencyDiscountCurve Curve(ReferenceKey currency,int n)=>new(Guid.NewGuid(),currency,new(new(revision,"rates_"+n),currency,sourceKey,
            RateConventionSet.Parse("actual_365_fixed","simple","linear_zero","none","decimal_per_year"),[new("1Y",series[n],day.AddDays(365))],Guid.NewGuid(),1));
        return new(new(fixing,Curve(from,1),snapshot,Curve(to,2),snapshot,FxForwardCurve.BundlePolicy,RateDiscountTiming.Version));
    }
}
