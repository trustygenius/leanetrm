using System.Text.Json;
using System.Text.Json.Nodes;
using OpenEtrm.Api;

// The bounded summary of a saved P&L report: the report's own amounts, the largest of what it attributes, and nothing computed.
static class PnlSummaryChecks
{
    internal static void Run()
    {
        var revision=new{catalogId="11111111-1111-1111-1111-111111111111",revisionId="22222222-2222-2222-2222-222222222222"};
        object Money(string amount,string code="USD")=>new{amount,currency=new{code,revision}};
        object Values(string pnl,string code="USD")=>new{openingValue=Money("100",code),closingValue=Money("100",code),valueMovement=Money("0",code),cash=Money(pnl,code),priorCash=Money("0",code),transfers=Money("0",code),
            economicPnl=Money(pnl,code),explained=(object?)null,residual=Money(pnl,code),unavailableEstimates=1};
        var amounts=Enumerable.Range(1,12).Select(n=>n%2==0?$"-{n}.5":$"{n}/3").ToArray();
        object Report(int currencies,string version="trading_pnl_report_v2")=>new
        {
            id=Guid.Empty,version,scope=new{books=new[]{new{id=Guid.Empty,name="Synthetic book"}},tradeSelection="Selected trades"},
            opening=new{at="2026-01-01T00:00:00Z",context=new{knownAt="2026-01-01T01:00:00Z"},close=new{session="synthetic",name="Synthetic close",businessDate="2026-01-01"}},
            closing=new{at="2026-01-02T00:00:00Z",context=new{knownAt="2026-01-02T01:00:00Z"}},
            time=new{mode="one_day",status="complete",totals=new[]{new{value=Money("-3")}}},commissions=new{rows=new[]{new{},new{}}},
            factors=new[]{new{axis="a",label="Synthetic factor A"},new{axis="b",label="Synthetic factor B"}},
            totals=Enumerable.Range(0,currencies).Select(n=>new{currency=new{code=n==0?"USD":"X"+n,revision},currencyLabel="US dollar",values=Values("1234567.8912",n==0?"USD":"X"+n),greekCoverage="partial",
                bridge=new[]{new{label="Delta",kind="greek",amount=(object?)Money("5",n==0?"USD":"X"+n),unavailableEstimates=0},new{label="Residual",kind="residual",amount=(object?)null,unavailableEstimates=2}},
                factorEffects=new[]{new{axis="a",delta=new{amount=(object?)Money("1",n==0?"USD":"X"+n),unavailableEstimates=0},gamma=new{amount=(object?)null,unavailableEstimates=1}},
                    new{axis="b",delta=new{amount=(object?)Money("-7",n==0?"USD":"X"+n),unavailableEstimates=0},gamma=new{amount=(object?)Money("2",n==0?"USD":"X"+n),unavailableEstimates=0}},
                    new{axis="c",delta=new{amount=(object?)Money("4",n==0?"USD":"X"+n),unavailableEstimates=0},gamma=new{amount=(object?)Money("-4",n==0?"USD":"X"+n),unavailableEstimates=0}}}}),
            positions=amounts.Select((a,i)=>new{tradeReference=$"TR-{i+1}",instrumentReference=(string?)null,state="held",values=Values(a)})
        };
        JsonElement Summary(object report)=>JsonSerializer.SerializeToElement(PnlReportSummary.Project(new(Guid.Empty,"Synthetic","hash","2026-01-03T00:00:00Z",JsonSerializer.SerializeToElement(report))));
        var summary=Summary(Report(1));
        var withRates=JsonSerializer.SerializeToNode(Report(1))!.AsObject();
        withRates["rateFactors"]=JsonSerializer.SerializeToNode(new[]{new{axis="yield",label="Synthetic yield"}});
        withRates["totals"]![0]!["rateFactorEffects"]=JsonSerializer.SerializeToNode(new[]{new{axis="yield",rho=new{amount=Money("-2"),unavailableEstimates=0}}});
        var rateSummary=Summary(withRates).GetProperty("totals")[0];
        if(rateSummary.GetProperty("rateFactors").GetInt32()!=1||
            rateSummary.GetProperty("largestRateFactorEffects")[0].GetProperty("rho").GetProperty("amount").GetProperty("value").GetString()!="-2")
            throw new Exception("Saved P&L summaries must retain parallel rho effects and their exact amounts.");
        var total=summary.GetProperty("totals")[0];var pnl=total.GetProperty("values").GetProperty("economicPnl");
        if(pnl.GetProperty("value").GetString()!="1234567.8912"||pnl.GetProperty("display").GetString()!="1,234,567.891"||pnl.GetProperty("currency").GetString()!="USD")
            throw new Exception("A summary amount must keep its exact value beside the money display: "+pnl.GetRawText());
        if(total.GetProperty("values").GetProperty("explained").ValueKind!=JsonValueKind.Null||total.GetProperty("values").GetProperty("unavailableEstimates").GetInt32()!=1||
            total.GetProperty("bridge")[1].GetProperty("amount").ValueKind!=JsonValueKind.Null||total.GetProperty("values").TryGetProperty("commissions",out _))
            throw new Exception("An amount the report states as none must be null, one it lacks absent, with unavailable estimates counted.");
        // Twelve positions: the ten largest by size whatever their sign, 12.5 and 11/3 first, and the two smallest left out but counted.
        var largest=total.GetProperty("largestPositions").EnumerateArray().Select(p=>p.GetProperty("tradeReference").GetString()).ToArray();
        if(summary.GetProperty("positions").GetInt32()!=12||total.GetProperty("positions").GetInt32()!=12||largest.Length!=PnlReportSummary.Largest||
            !largest.Take(4).SequenceEqual(new[]{"TR-12","TR-10","TR-8","TR-6"})||largest.Contains("TR-1")||largest.Contains("TR-3"))
            throw new Exception("The largest positions must be the ten largest by exact size: "+string.Join(',',largest));
        var effects=total.GetProperty("largestPriceFactorEffects");
        // Opposite Greeks do not cancel: the unlabelled factor c, +4 and -4, is sized 8 and comes before A's 1.
        if(total.GetProperty("priceFactors").GetInt32()!=3||effects[0].GetProperty("factor").GetString()!="Synthetic factor B"||effects[1].GetProperty("factor").GetString()!="c"||
            effects[2].GetProperty("gamma").GetProperty("amount").ValueKind!=JsonValueKind.Null||total.GetProperty("volatilityFactors").GetInt32()!=0)
            throw new Exception("Factor effects must be named by their label and ordered by the size of their available Greeks.");
        if(summary.GetProperty("opening").GetProperty("close").GetProperty("name").GetString()!="Synthetic close"||summary.GetProperty("closing").GetProperty("close").ValueKind!=JsonValueKind.Null||
            summary.GetProperty("closing").GetProperty("knownAt").GetString()!="2026-01-02T01:00:00Z")
            throw new Exception("Each date must state its instant, its knowledge cutoff and its recorded close where it has one.");
        if(summary.GetProperty("time").GetProperty("totals")[0].GetProperty("value").GetString()!="-3"||summary.GetProperty("commissionRows").GetInt32()!=2||
            total.GetProperty("largestPositions")[0].GetProperty("values").TryGetProperty("openingValue",out _))
            throw new Exception("The time effect is stated, fee rows are counted and a position states only its own result.");
        // The same display code can refer to distinct versioned currencies. Their
        // positions and exact identities must not be merged in a bounded summary.
        var split=JsonNode.Parse(JsonSerializer.Serialize(Report(1)))!.AsObject();
        var otherCurrency=JsonNode.Parse("""{"code":"USD","revision":{"catalogId":"11111111-1111-1111-1111-111111111111","revisionId":"33333333-3333-3333-3333-333333333333"}}""")!;
        void ReplaceCurrency(JsonNode? node,JsonNode currency)
        {
            if(node is JsonObject obj)
            {
                if(obj["currency"] is JsonObject) obj["currency"]=currency.DeepClone();
                foreach(var pair in obj.ToArray())ReplaceCurrency(pair.Value,currency);
            }
            else if(node is JsonArray array)foreach(var item in array)ReplaceCurrency(item,currency);
        }
        var otherTotal=split["totals"]![0]!.DeepClone();ReplaceCurrency(otherTotal,otherCurrency);
        split["totals"]!.AsArray().Add(otherTotal);
        var otherPosition=split["positions"]![0]!.DeepClone();ReplaceCurrency(otherPosition,otherCurrency);otherPosition["tradeReference"]="OTHER";
        otherPosition["values"]!["economicPnl"]!["amount"]="500";
        split["positions"]!.AsArray().Add(otherPosition);
        var thirdCurrency=JsonNode.Parse("""{"code":"USD","revision":{"catalogId":"44444444-4444-4444-4444-444444444444","revisionId":"22222222-2222-2222-2222-222222222222"}}""")!;
        var thirdTotal=split["totals"]![0]!.DeepClone();ReplaceCurrency(thirdTotal,thirdCurrency);split["totals"]!.AsArray().Add(thirdTotal);
        var thirdPosition=split["positions"]![0]!.DeepClone();ReplaceCurrency(thirdPosition,thirdCurrency);thirdPosition["tradeReference"]="THIRD";split["positions"]!.AsArray().Add(thirdPosition);
        split["factors"]![1]!["label"]="Synthetic factor A";
        var splitSummary=Summary(split);var first=splitSummary.GetProperty("totals")[0];var second=splitSummary.GetProperty("totals")[1];var third=splitSummary.GetProperty("totals")[2];
        if(first.GetProperty("positions").GetInt32()!=12||second.GetProperty("positions").GetInt32()!=1||
            second.GetProperty("largestPositions")[0].GetProperty("tradeReference").GetString()!="OTHER"||
            third.GetProperty("positions").GetInt32()!=1||third.GetProperty("largestPositions")[0].GetProperty("tradeReference").GetString()!="THIRD"||
            third.GetProperty("currencyKey").GetProperty("revision").GetProperty("catalogId").GetString()!="44444444-4444-4444-4444-444444444444"||
            first.GetProperty("currencyKey").GetProperty("revision").GetProperty("revisionId").GetString()!=revision.revisionId||
            second.GetProperty("currencyKey").GetProperty("revision").GetProperty("revisionId").GetString()!="33333333-3333-3333-3333-333333333333"||
            second.GetProperty("largestPositions")[0].GetProperty("values").GetProperty("economicPnl").GetProperty("currencyKey").GetProperty("revision").GetProperty("revisionId").GetString()!="33333333-3333-3333-3333-333333333333")
            throw new Exception("A summary must group and identify currencies by the full versioned reference.");
        var sameLabels=first.GetProperty("largestPriceFactorEffects").EnumerateArray().Where(x=>x.GetProperty("factor").GetString()=="Synthetic factor A").ToArray();
        if(sameLabels.Length!=2||sameLabels.Select(x=>x.GetProperty("axis").GetString()).Distinct().Count()!=2||
            sameLabels[0].GetProperty("delta").GetProperty("amount").GetProperty("currencyKey").GetProperty("revision").GetProperty("revisionId").GetString()!=revision.revisionId||
            splitSummary.GetProperty("time").GetProperty("totals")[0].GetProperty("currencyKey").GetProperty("revision").GetProperty("revisionId").GetString()!=revision.revisionId)
            throw new Exception("The summary must retain exact factor axes and versioned currencies on factor and time amounts.");
        // Six currencies show five rows of each kind apiece; an earlier format is refused rather than read.
        var many=Summary(Report(6));
        if(many.GetProperty("largestShown").GetInt32()!=5||many.GetProperty("totals")[0].GetProperty("largestPositions").GetArrayLength()!=5||many.GetRawText().Length>=65536)
            throw new Exception("A report in several currencies must show fewer rows of each kind and stay within one read.");
        try{Summary(Report(1,"trading_pnl_report_v1"));throw new Exception("An earlier report format was summarized.");}
        catch(OpenEtrm.MarketData.MarketDataException e)when(e.Code=="pnl_saved_version"){}
        Console.WriteLine("PASS saved P&L summary: exact amounts with display, unstated amounts, largest positions by exact size, labelled factor effects, both dates, several currencies and an earlier format.");
    }
}
