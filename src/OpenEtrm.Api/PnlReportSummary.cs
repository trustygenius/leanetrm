using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenEtrm.Api;

// A saved trading P&L report, projected for one bounded read. The report itself can exceed a tool result, so this states
// what it reconciles and the largest of what it attributes, and counts what it leaves out. Nothing is priced or recomputed:
// every amount is the saved report's own exact text, with the display the Risk page gives money (D114).
internal static partial class PnlReportSummary
{
    internal const int Largest=10;
    static readonly string[] Reconciled=["openingValue","closingValue","valueMovement","cash","priorCash","transfers","economicPnl","commissions","explained","residual"];

    internal static JsonObject Project(PnlReportArtifacts.Saved saved)
    {
        var report=saved.Report;var scope=report.GetProperty("scope");
        var factors=Labels(report,"factors");var volatilities=Labels(report,"volatilityFactors");
        var positions=report.GetProperty("positions").EnumerateArray().ToImmutableArray();
        return new()
        {
            ["id"]=saved.Id,["name"]=saved.Name,["savedAt"]=saved.SavedAt,["version"]=Text(report,"version"),
            ["scope"]=new JsonObject{["books"]=new JsonArray([..scope.GetProperty("books").EnumerateArray().Select(b=>(JsonNode?)Text(b,"name"))]),["tradeSelection"]=Text(scope,"tradeSelection")},
            ["opening"]=Endpoint(report.GetProperty("opening")),["closing"]=Endpoint(report.GetProperty("closing")),
            ["volatilityDynamics"]=Text(report,"volatilityDynamics"),
            ["time"]=new JsonObject{["mode"]=Text(report.GetProperty("time"),"mode"),["status"]=Text(report.GetProperty("time"),"status")},
            ["positions"]=positions.Length,
            ["totals"]=new JsonArray([..report.GetProperty("totals").EnumerateArray().Select(total=>(JsonNode?)Total(total,factors,volatilities,positions))])
        };
    }

    static JsonObject Endpoint(JsonElement endpoint)=>new()
    {
        ["at"]=Text(endpoint,"at"),["knownAt"]=Text(endpoint.GetProperty("context"),"knownAt"),
        ["close"]=endpoint.TryGetProperty("close",out var close)&&close.ValueKind==JsonValueKind.Object
            ?new JsonObject{["session"]=Text(close,"session"),["name"]=Text(close,"name"),["businessDate"]=Text(close,"businessDate")}:null
    };

    static JsonObject Total(JsonElement total,Dictionary<string,string?> factors,Dictionary<string,string?> volatilities,ImmutableArray<JsonElement> positions)
    {
        var currency=Text(total.GetProperty("currency"),"code");var values=total.GetProperty("values");
        var held=positions.Where(p=>Text(p.GetProperty("values").GetProperty("economicPnl").GetProperty("currency"),"code")==currency).ToImmutableArray();
        var price=Effects(total,"factorEffects",factors,"delta","gamma");
        var volatility=Effects(total,"volatilityFactorEffects",volatilities,"vega");
        return new()
        {
            ["currency"]=currency,["currencyLabel"]=Text(total,"currencyLabel"),["values"]=Values(values),["greekCoverage"]=Text(total,"greekCoverage"),
            ["bridge"]=new JsonArray([..total.GetProperty("bridge").EnumerateArray().Select(step=>(JsonNode?)new JsonObject
                {["label"]=Text(step,"label"),["kind"]=Text(step,"kind"),["amount"]=Money(step,"amount"),["unavailableEstimates"]=Count(step,"unavailableEstimates")})]),
            ["priceFactors"]=price.Count,["largestPriceFactorEffects"]=Top(price),
            ["volatilityFactors"]=volatility.Count,["largestVolatilityFactorEffects"]=Top(volatility),
            ["positions"]=held.Length,
            ["largestPositions"]=Top([..held.Select(p=>
            {
                var own=p.GetProperty("values");
                return (Size(own,"economicPnl"),new JsonObject{["tradeReference"]=Text(p,"tradeReference"),["instrumentReference"]=Text(p,"instrumentReference"),
                    ["state"]=Text(p,"state"),["values"]=Values(own)});
            })])
        };
    }

    // What a total or a position reconciles: each stated amount, and what kept it from being complete.
    static JsonObject Values(JsonElement values)
    {
        var shown=new JsonObject();
        foreach(var field in Reconciled)if(values.TryGetProperty(field,out _))shown[field]=Money(values,field);
        shown["unavailableEstimates"]=Count(values,"unavailableEstimates");
        foreach(var field in new[]{"incomplete","openingUnassessedDays","closingUnassessedDays"})
            if(values.TryGetProperty(field,out var stated))shown[field]=JsonNode.Parse(stated.GetRawText());
        return shown;
    }

    // Each factor's Greek effects, sized by the sum of the available ones, under the label the report gives its axis.
    static List<(BigRational Size,JsonObject Row)> Effects(JsonElement total,string member,Dictionary<string,string?> labels,params string[] greeks)
    {
        var rows=new List<(BigRational,JsonObject)>();
        if(!total.TryGetProperty(member,out var effects)||effects.ValueKind!=JsonValueKind.Array)return rows;
        foreach(var effect in effects.EnumerateArray())
        {
            var axis=Text(effect,"axis");var row=new JsonObject{["factor"]=axis is not null&&labels.TryGetValue(axis,out var label)?label:axis};var size=BigRational.Zero;
            foreach(var greek in greeks)
            {
                var part=effect.GetProperty(greek);
                row[greek]=new JsonObject{["amount"]=Money(part,"amount"),["unavailableEstimates"]=Count(part,"unavailableEstimates")};
                size+=Signed(part,"amount");
            }
            rows.Add((size.Abs(),row));
        }
        return rows;
    }

    // The largest rows by size, in the report's order where sizes tie.
    static JsonArray Top(List<(BigRational Size,JsonObject Row)> rows)=>
        new([..rows.Select((r,i)=>(r.Size,r.Row,i)).OrderByDescending(r=>r.Size).ThenBy(r=>r.i).Take(Largest).Select(r=>(JsonNode?)r.Row)]);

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
        return new(){["value"]=amount,["display"]=UnitOperations.Display([new(amount,DealAmountFormat.Default.Money,null)])[0],["currency"]=Text(money.GetProperty("currency"),"code")};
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
