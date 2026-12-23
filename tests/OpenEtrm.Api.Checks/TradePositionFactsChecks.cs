using System.Collections.Immutable;
using OpenEtrm.Api;
using OpenEtrm.MarketData;

static class TradePositionFactsChecks
{
    internal static void Run()
    {
        var first=Guid.Parse("00000000-0000-0000-0000-000000000001");
        var second=Guid.Parse("00000000-0000-0000-0000-000000000002");
        TradePositionFact Position(Guid binding,string reference)=>new(Guid.NewGuid(),binding,2,reference,Guid.NewGuid(),"Synthetic book",
            "ppa",null,"2031-11-01T04:00:00Z","2031-12-01T05:00:00Z","80","MW");
        ImmutableArray<(int Reference,TradePositionFact Position)> values=[(1000000,Position(first,"TR-1000000")),
            (999999,Position(second,"TR-999999")),(999999,Position(first,"TR-999999"))];
        var request=System.Text.Json.JsonSerializer.Deserialize<TradingPositionsRequest>("""
            {"context":{"snapshotId":"00000000-0000-0000-0000-000000000001","convention":"trading_workspace_v1","knowledgeMode":"current"},
             "bookIds":[],"portfolioIds":[],"offset":0,"limit":10,
             "tradeFilters":{"indexes":["north","south"],"instrumentTypes":["ppa"],"commodities":["power"]}}
            """,TradingBlotter.Json);
        var filters=request?.TradeFilters??throw new Exception("A position read must accept a trade query.");
        var power=new TradeTerms([new("power","Synthetic power")],[new(new(Guid.NewGuid(),Guid.NewGuid()),"south")]);
        var indexed=Position(first,"TR-3") with{Terms=power};
        var other=indexed with{BindingId=second,Terms=new([],[])};
        var on=new DateOnly(2031,12,1);
        var at=new DateTimeOffset(2031,12,1,5,0,0,TimeSpan.Zero);
        var matches=filters.Select([(1,Position(first,"TR-1") with{Terms=power with{Indexes=[]}}),
            (2,Position(first,"TR-2") with{Terms=power,InstrumentType="future"}),(3,indexed),(3,other),
            (4,Position(first,"TR-4") with{Terms=power with{Commodities=[new("gas","Synthetic gas")]}})],on,at);
        if(matches.Length!=2||matches[0].Position!=indexed||matches[1].Position!=other)
            throw new Exception("Either index must match, all selected fields must match and a matched trade keeps every binding.");
        var later=other with{DeliveryTo="2031-12-02"};
        var original=Position(first,"TR-5") with{Revision=1,DeliveryFrom="2032-01-01",DeliveryTo="2032-01-02"};
        var due=Position(first,"TR-6") with{DeliveryTo="2031-12-01"};
        var future=Position(first,"TR-7") with{InstrumentType="future",DeliveryTo="2032-02-01",ExpiresAt=at};
        var closed=Position(first,"TR-8") with{ExpiresAt=at.AddDays(1),OptionState="closed"};
        ImmutableArray<(int Reference,TradePositionFact Position)> scope=[(1,indexed),(1,later),(2,original),(3,due),(4,future),(5,closed)];
        var active=new TradeFilters([],[],[],["active"]);
        var amended=active with{Revisions=["amended"]};
        void Expect(TradeFilters query,params int[] references)
        {
            if(!query.Select(scope,on,at).Select(f=>f.Reference).SequenceEqual(references))
                throw new Exception("Lifecycle selection must honor expiry, revisions, exclusive ends and all bindings.");
        }
        var missing=Position(first,"TR-9") with{DeliveryTo=null};
        var offsetEnd=Position(first,"TR-10") with{DeliveryTo="2031-12-01T01:00:00.0000000-04:00"};
        var undated=active with{Stages=["undated"]};
        if(!active.Select([(1,missing),(2,offsetEnd)],on,at).IsEmpty||
           undated.Select([(1,missing),(2,offsetEnd)],on,at).Single().Reference!=1||
           active.Select([(1,due)],on.AddDays(-1),at).Length!=1||
           active.Select([(1,offsetEnd)],on,at.AddTicks(-1)).Length!=1)
            throw new Exception("A missing end stays separate. Calendar boundaries use the business date and instants respect offsets.");
        Expect(active,1,1,2);
        Expect(amended,1,1);
        Expect(active with{Revisions=["original"]},2);
        Expect(amended with{Stages=["expired"]},3,4);
        Expect(active with{Stages=["expired","closed"]},3,4,5);
        Expect(new([],[],[]),1,1,2,3,4,5);
        if(active.SameAs(amended)||active.SameAs(active with{Stages=["expired"]})||
           (active with{Stages=["active","active"]}).Valid()||(active with{Revisions=["draft"]}).Valid()||
           active.Select([(1,indexed),(2,future)],on,at.AddTicks(-1)).Length!=2||!active.Select([(1,indexed)],on,at).IsEmpty)
            throw new Exception("Lifecycle filters must be exact, distinct and use the selected instant.");
        var page=TradePositionFacts.Page(values,0,2);
        if(page.Total!=3||page.NextOffset!=2||page.Positions.Select(p=>p.BindingId).SequenceEqual(new[]{first,second}) is false||
            page.Positions.Any(p=>p.TradeReference!="TR-999999"))
            throw new Exception("Fact pages must follow retained numeric trade references and binding IDs, independent of query or label order.");
        var last=TradePositionFacts.Page(values,2,2);
        if(last.Positions.Length!=1||last.Positions[0].TradeReference!="TR-1000000"||last.NextOffset is not null||
            !TradePositionFacts.Page(values,3,2).Positions.IsEmpty)
            throw new Exception("Fact paging must count bindings and terminate without fabricating positions.");
        foreach(var(offset,limit)in new[]{(-1,1),(0,0),(0,65)})
        {
            try{TradePositionFacts.Page(values,offset,limit);throw new Exception("Accepted an unbounded facts page.");}
            catch(MarketDataException error)when(error.Code=="position_page"){}
        }
        var gasRequest=new TradePositionReadRequest(new FuturesReadRequest(Guid.NewGuid(),"trading_workspace_v1","current",null),Guid.NewGuid(),Guid.NewGuid(),1,"physical_gas");
        if(TradePositionSelection.From(gasRequest).InstrumentType!="physical_gas")throw new Exception("Physical gas must use the exact shared position selection contract.");
        Console.WriteLine("PASS position facts: stable numeric-reference/binding paging and explicit page bounds");
    }
}
