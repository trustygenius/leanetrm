using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenEtrm.Api;

// A saved trading P&L report, projected for one bounded read. The report itself can exceed a tool result, so this states
// what it reconciles and the largest of what it attributes, and counts what it leaves out. Nothing is priced or recomputed:
// every amount is the saved report's own exact text, with the default money display (D114), which a person's own precision
// on the page may differ from.
internal static partial class PnlReportSummary
{
    internal const int Largest=10;
    internal const string Version="trading_pnl_report_v2";
    // What a position states of itself; a total states all it reconciles.
    static readonly string[] Held=["economicPnl","valueMovement","cash","explained","residual"];
    static readonly string[] Reconciled=["openingValue","closingValue","valueMovement","cash","priorCash","transfers","economicPnl","commissions","explained","residual"];

    internal static JsonObject Project(PnlReportArtifacts.Saved saved)
    {
        var report=saved.Report;
        // An earlier format is one the page does not show either; it is refused, not guessed at.
        if(Text(report,"version")!=Version)throw new OpenEtrm.MarketData.MarketDataException("pnl_saved_version","This report was saved in an earlier format and cannot be summarized.");
        var scope=report.GetProperty("scope");var time=report.GetProperty("time");var totals=report.GetProperty("totals").EnumerateArray().ToImmutableArray();
        // Fewer rows of each kind as currencies multiply, so a report in several currencies still fits one read.
        var largest=Math.Clamp(3*Largest/Math.Max(1,totals.Length),1,Largest);
        var factors=Labels(report,"factors");var volatilities=Labels(report,"volatilityFactors");var rates=Labels(report,"rateFactors");
        var positions=report.GetProperty("positions").EnumerateArray().ToImmutableArray();
        return new()
        {
            ["id"]=saved.Id,["name"]=saved.Name,["savedAt"]=saved.SavedAt,["version"]=Text(report,"version"),
            ["scope"]=new JsonObject{["books"]=new JsonArray([..scope.GetProperty("books").EnumerateArray().Select(b=>(JsonNode?)Text(b,"name"))]),["tradeSelection"]=Text(scope,"tradeSelection")},
            ["opening"]=Endpoint(report.GetProperty("opening")),["closing"]=Endpoint(report.GetProperty("closing")),
            ["volatilityDynamics"]=Text(report,"volatilityDynamics"),
            ["time"]=new JsonObject{["mode"]=Text(time,"mode"),["status"]=Text(time,"status"),
                ["totals"]=time.TryGetProperty("totals",out var effects)&&effects.ValueKind==JsonValueKind.Array?new JsonArray([..effects.EnumerateArray().Select(t=>(JsonNode?)Money(t,"value"))]):null},
            // The fee ledger's rows are counted, not projected: unpaid and paid commissions are read on the page.
            ["commissionRows"]=report.TryGetProperty("commissions",out var fees)&&fees.ValueKind==JsonValueKind.Object&&fees.TryGetProperty("rows",out var feeRows)&&feeRows.ValueKind==JsonValueKind.Array?feeRows.GetArrayLength():0,
            ["positions"]=positions.Length,["largestShown"]=largest,
            ["totals"]=new JsonArray([..totals.Select(total=>(JsonNode?)Total(total,factors,volatilities,rates,positions,largest))])
        };
    }

    static JsonObject Endpoint(JsonElement endpoint)=>new()
    {
        ["at"]=Text(endpoint,"at"),["knownAt"]=Text(endpoint.GetProperty("context"),"knownAt"),
        ["close"]=endpoint.TryGetProperty("close",out var close)&&close.ValueKind==JsonValueKind.Object
            ?new JsonObject{["session"]=Text(close,"session"),["name"]=Text(close,"name"),["businessDate"]=Text(close,"businessDate")}:null
    };

    static JsonObject Total(JsonElement total,Dictionary<string,string?> factors,Dictionary<string,string?> volatilities,Dictionary<string,string?> rates,ImmutableArray<JsonElement> positions,int largest)
    {
        var currency=total.GetProperty("currency");var currencyKey=CurrencyKey(currency);var values=total.GetProperty("values");
        var held=positions.Where(p=>CurrencyKey(p.GetProperty("values").GetProperty("economicPnl").GetProperty("currency"))==currencyKey).ToImmutableArray();
        var price=Effects(total,"factorEffects",factors,"delta","gamma");
        var volatility=Effects(total,"volatilityFactorEffects",volatilities,"vega");
        var rate=Effects(total,"rateFactorEffects",rates,"rho");
        return new()
        {
            ["currency"]=currencyKey.Code,["currencyKey"]=JsonNode.Parse(currency.GetRawText()),["currencyLabel"]=Text(total,"currencyLabel"),["values"]=Values(values,Reconciled),["greekCoverage"]=Text(total,"greekCoverage"),
            ["bridge"]=new JsonArray([..total.GetProperty("bridge").EnumerateArray().Select(step=>(JsonNode?)new JsonObject
                {["label"]=Text(step,"label"),["kind"]=Text(step,"kind"),["amount"]=Money(step,"amount"),["unavailableEstimates"]=Count(step,"unavailableEstimates")})]),
            ["priceFactors"]=price.Count,["largestPriceFactorEffects"]=Top(price,largest),
            ["volatilityFactors"]=volatility.Count,["largestVolatilityFactorEffects"]=Top(volatility,largest),
            ["rateFactors"]=rate.Count,["largestRateFactorEffects"]=Top(rate,largest),
            ["positions"]=held.Length,
            ["largestPositions"]=Top([..held.Select(p=>
            {
                var own=p.GetProperty("values");
                return (Size(own,"economicPnl"),new JsonObject{["tradeReference"]=Text(p,"tradeReference"),["instrumentReference"]=Text(p,"instrumentReference"),
                    ["state"]=Text(p,"state"),["values"]=Values(own,Held)});
            })],largest)
        };
    }

    // What a total or a position reconciles: each amount the report has, null where it states none, and what kept it from being complete.
    static JsonObject Values(JsonElement values,string[] fields)
    {
        var shown=new JsonObject();
        foreach(var field in fields)if(values.TryGetProperty(field,out _))shown[field]=Money(values,field);
        shown["unavailableEstimates"]=Count(values,"unavailableEstimates");
        foreach(var field in new[]{"incomplete","openingUnassessedDays","closingUnassessedDays"})
            if(values.TryGetProperty(field,out var stated))shown[field]=JsonNode.Parse(stated.GetRawText());
        return shown;
    }

    // Each factor's Greek effects, sized by the sum of the sizes of the available ones, so opposite effects do not cancel, under
    // the label the report gives its axis.
    static List<(BigRational Size,JsonObject Row)> Effects(JsonElement total,string member,Dictionary<string,string?> labels,params string[] greeks)
    {
        var rows=new List<(BigRational,JsonObject)>();
        if(!total.TryGetProperty(member,out var effects)||effects.ValueKind!=JsonValueKind.Array)return rows;
        foreach(var effect in effects.EnumerateArray())
        {
            var axis=Text(effect,"axis");var row=new JsonObject{["axis"]=axis,["factor"]=axis is not null&&labels.TryGetValue(axis,out var label)?label:axis};var size=BigRational.Zero;
            foreach(var greek in greeks)
            {
                var part=effect.GetProperty(greek);
                row[greek]=new JsonObject{["amount"]=Money(part,"amount"),["unavailableEstimates"]=Count(part,"unavailableEstimates")};
                size+=Size(part,"amount");
            }
            rows.Add((size,row));
        }
        return rows;
    }

    // The largest rows by size, in the report's order where sizes tie.
    static JsonArray Top(List<(BigRational Size,JsonObject Row)> rows,int largest)=>
        new([..rows.Select((r,i)=>(r.Size,r.Row,i)).OrderByDescending(r=>r.Size).ThenBy(r=>r.i).Take(largest).Select(r=>(JsonNode?)r.Row)]);

    static Dictionary<string,string?> Labels(JsonElement report,string member)
    {
        var labels=new Dictionary<string,string?>(StringComparer.Ordinal);
        if(report.TryGetProperty(member,out var rows)&&rows.ValueKind==JsonValueKind.Array)
            foreach(var row in rows.EnumerateArray())if(Text(row,"axis") is {} axis)labels[axis]=Text(row,"label");
        return labels;
    }

    static string? Text(JsonElement row,string member)=>row.TryGetProperty(member,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
    static int Count(JsonElement row,string member)=>row.TryGetProperty(member,out var value)&&value.ValueKind==JsonValueKind.Number?value.GetInt32():0;

    // An amount as its exact value, the Risk page's money display and its currency; none where the report states none.
    static JsonObject? Money(JsonElement row,string member)
    {
        if(!row.TryGetProperty(member,out var money)||money.ValueKind!=JsonValueKind.Object||Text(money,"amount") is not {} amount)return null;
        if(!Amount().IsMatch(amount))throw new OpenEtrm.MarketData.MarketDataException("pnl_saved_integrity","A saved amount is not exact decimal or ratio text.");
        var currency=money.GetProperty("currency");var key=CurrencyKey(currency);
        return new(){["value"]=amount,["display"]=UnitOperations.Display([new(amount,DealAmountFormat.Default.Money,null)])[0],
            ["currency"]=key.Code,["currencyKey"]=JsonNode.Parse(currency.GetRawText())};
    }

    static OpenEtrm.MarketData.ReferenceKey CurrencyKey(JsonElement currency)
    {
        var revision=currency.GetProperty("revision");
        return new(new(revision.GetProperty("catalogId").GetGuid(),revision.GetProperty("revisionId").GetGuid()),
            currency.GetProperty("code").GetString()??throw new OpenEtrm.MarketData.MarketDataException("pnl_saved_integrity","A saved currency is missing its code."));
    }

    static BigRational Size(JsonElement row,string member)=>Signed(row,member).Abs();
    static BigRational Signed(JsonElement row,string member)=>
        row.TryGetProperty(member,out var money)&&money.ValueKind==JsonValueKind.Object&&Text(money,"amount") is {} amount&&Amount().IsMatch(amount)?BigRational.Parse(amount):BigRational.Zero;

    [GeneratedRegex(@"^-?[0-9]+(?:\.[0-9]+|/[0-9]+)?\z")] private static partial Regex Amount();

    // An exact amount for ordering alone: a signed numerator over a positive denominator.
    readonly record struct BigRational(BigInteger Numerator,BigInteger Denominator):IComparable<BigRational>
    {
        internal static BigRational Zero=>new(BigInteger.Zero,BigInteger.One);
        internal static BigRational Parse(string text)
        {
            var slash=text.IndexOf('/');var point=text.IndexOf('.');
            if(slash>=0)
            {
                var denominator=BigInteger.Parse(text[(slash+1)..],System.Globalization.CultureInfo.InvariantCulture);
                return denominator.IsZero?Zero:new(BigInteger.Parse(text[..slash],System.Globalization.CultureInfo.InvariantCulture),denominator);
            }
            if(point<0)return new(BigInteger.Parse(text,System.Globalization.CultureInfo.InvariantCulture),BigInteger.One);
            return new(BigInteger.Parse(text.Remove(point,1),System.Globalization.CultureInfo.InvariantCulture),BigInteger.Pow(10,text.Length-point-1));
        }
        internal BigRational Abs()=>new(BigInteger.Abs(Numerator),Denominator);
        public static BigRational operator+(BigRational a,BigRational b)=>new(a.Numerator*b.Denominator+b.Numerator*a.Denominator,a.Denominator*b.Denominator);
        public int CompareTo(BigRational other)=>(Numerator*other.Denominator).CompareTo(other.Numerator*Denominator);
    }
}
