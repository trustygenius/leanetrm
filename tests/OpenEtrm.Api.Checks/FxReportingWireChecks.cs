using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;

internal static class FxReportingWireChecks
{
    // One book paid a commission long before the opening, and neither cutoff can read its rate, for one reason and
    // from one source state. Another paid one in the period, and its rate is missing. The first book's translated
    // commission payments are stated and rest on the listed payment; the second book's, and the report's, are not.
    internal static void Run()
    {
        var refs=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());
        var eur=new ReferenceKey(refs,"eur");var usd=new ReferenceKey(refs,"usd");
        var at=DateTimeOffset.Parse("2031-03-03T16:00:00Z");var end=at.AddDays(1);var known0=at.AddHours(1);var known1=end.AddHours(1);
        AccountingPositionKey Book()=>new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
        var settled=Book();var paying=Book();
        AccountingFlow Paid(AccountingPositionKey book,DateTimeOffset on)=>new(Guid.NewGuid(),1,book,on,on,ExactMoney.Parse("-5",eur),AccountingFlowKind.Commission);
        var old=Paid(settled,at.AddDays(-400));var recent=Paid(paying,at.AddHours(2));
        FxPnlPoint Point(DateTimeOffset time,DateTimeOffset known,params AccountingFlow[] flows)=>
            new(new(Guid.NewGuid(),Guid.NewGuid(),time,known,[],[..flows],PnlAccountingCoverage.Complete),ImmutableDictionary<AccountingPositionKey,FxPnlValueBasis>.Empty);
        var opening=Point(at,known0,old);var closing=Point(end,known1,old,recent);
        KeyValuePair<FxPnlRateQuery,FxMissingRate> Unread(AccountingFlow flow,DateTimeOffset known,string? state)=>
            new(new(eur,flow.EffectiveAt,known,FxPnlRateUse.Cash),new("fx_bundle_missing","Synthetic missing close.",state));
        var market=new FxReportingMarket(usd,FxReportingNumerics.Policy,[],
            [Unread(old,known0,"2030-01-27:none"),Unread(old,known1,"2030-01-27:none"),Unread(recent,known1,null)]);
        var wire=JsonSerializer.SerializeToElement(FxReportingStore.Wire(FxReportingPnl.Compare(opening,closing,market),[]),RiskJobs.Json);

        JsonElement Row(AccountingPositionKey book)=>wire.GetProperty("positions").EnumerateArray()
            .Single(p=>p.GetProperty("position").GetProperty("bookId").GetGuid()==book.BookId);
        var listed=wire.GetProperty("unconvertedPriorFlows").EnumerateArray().Single();
        if(listed.GetProperty("allocationId").GetGuid()!=old.AllocationId||listed.GetProperty("kind").GetString()!="commission")
            throw new Exception("The unread earlier commission payment is not listed.");
        // A listed flow stands beside the figure that rests on it.
        if(Row(settled).GetProperty("commissions").GetProperty("amount").GetProperty("amount").GetString()!="0")
            throw new Exception("The wire lists an unread commission payment without the commission figure that rests on it.");
        if(Row(paying).GetProperty("commissions").GetProperty("amount").ValueKind!=JsonValueKind.Null||
            Row(paying).GetProperty("commissions").GetProperty("errorCode").GetString()!="fx_rate_missing"||
            wire.GetProperty("commissions").GetProperty("amount").ValueKind!=JsonValueKind.Null)
            throw new Exception("An unavailable commission translation must stay unavailable on its own row and on the report.");
        Console.WriteLine("PASS translated P&L wire: each position states its own commission payments beside the unread earlier payments they rest on.");
    }
}
