using System.Text.Json;
using OpenEtrm.Api;

// The bounded summary of a saved P&L report: the report's own amounts, the largest of what it attributes, and nothing computed.
static class PnlSummaryChecks
{
    internal static void Run()
    {
        object Money(string amount)=>new{amount,currency=new{code="USD"}};
        object Values(string pnl)=>new{openingValue=Money("100"),closingValue=Money("100"),valueMovement=Money("0"),cash=Money(pnl),priorCash=Money("0"),transfers=Money("0"),
            economicPnl=Money(pnl),explained=(object?)null,residual=Money(pnl),unavailableEstimates=1};
        var amounts=Enumerable.Range(1,12).Select(n=>n%2==0?$"-{n}.5":$"{n}/3").ToArray();
        object Report(int currencies,string version="trading_pnl_report_v2")=>new
        {
            id=Guid.Empty,version,scope=new{books=new[]{new{id=Guid.Empty,name="Synthetic book"}},tradeSelection="Selected trades"},
            opening=new{at="2026-01-01T00:00:00Z",context=new{knownAt="2026-01-01T01:00:00Z"},close=new{session="synthetic",name="Synthetic close",businessDate="2026-01-01"}},
            closing=new{at="2026-01-02T00:00:00Z",context=new{knownAt="2026-01-02T01:00:00Z"}},
            time=new{mode="one_day",status="complete",totals=new[]{new{value=Money("-3")}}},commissions=new{rows=new[]{new{},new{}}},
            factors=new[]{new{axis="a",label="Synthetic factor A"},new{axis="b",label="Synthetic factor B"}},
            totals=Enumerable.Range(0,currencies).Select(n=>new{currency=new{code=n==0?"USD":"X"+n},currencyLabel="US dollar",values=Values("1234567.8912"),greekCoverage="partial",
                bridge=new[]{new{label="Delta",kind="greek",amount=(object?)Money("5"),unavailableEstimates=0},new{label="Residual",kind="residual",amount=(object?)null,unavailableEstimates=2}},
                factorEffects=new[]{new{axis="a",delta=new{amount=(object?)Money("1"),unavailableEstimates=0},gamma=new{amount=(object?)null,unavailableEstimates=1}},
                    new{axis="b",delta=new{amount=(object?)Money("-7"),unavailableEstimates=0},gamma=new{amount=(object?)Money("2"),unavailableEstimates=0}},
                    new{axis="c",delta=new{amount=(object?)Money("4"),unavailableEstimates=0},gamma=new{amount=(object?)Money("-4"),unavailableEstimates=0}}}}),
            positions=amounts.Select((a,i)=>new{tradeReference=$"TR-{i+1}",instrumentReference=(string?)null,state="held",values=Values(a)})
        };
        JsonElement Summary(object report)=>JsonSerializer.SerializeToElement(PnlReportSummary.Project(new(Guid.Empty,"Synthetic","hash","2026-01-03T00:00:00Z",JsonSerializer.SerializeToElement(report))));
        var summary=Summary(Report(1));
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
        // Six currencies show five rows of each kind apiece; an earlier format is refused rather than read.
        var many=Summary(Report(6));
        if(many.GetProperty("largestShown").GetInt32()!=5||many.GetProperty("totals")[0].GetProperty("largestPositions").GetArrayLength()!=5||many.GetRawText().Length>=65536)
            throw new Exception("A report in several currencies must show fewer rows of each kind and stay within one read.");
        try{Summary(Report(1,"trading_pnl_report_v1"));throw new Exception("An earlier report format was summarized.");}
        catch(OpenEtrm.MarketData.MarketDataException e)when(e.Code=="pnl_saved_version"){}
        Console.WriteLine("PASS saved P&L summary: exact amounts with display, unstated amounts, largest positions by exact size, labelled factor effects, both dates, several currencies and an earlier format.");
    }
}
