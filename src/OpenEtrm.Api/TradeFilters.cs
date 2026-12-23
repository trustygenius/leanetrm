using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TradingDirectoryRequest(Guid SnapshotId,string? Convention,string? KnowledgeMode,Guid? ContextId=null,
    TradeChoiceScope? TradeChoices=null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TradeChoiceScope([property:JsonRequired] ImmutableArray<Guid> BookIds,[property:JsonRequired] ImmutableArray<Guid> PortfolioIds);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TradeFilters([property:JsonRequired] ImmutableArray<string> Indexes,
    [property:JsonRequired] ImmutableArray<string> InstrumentTypes,[property:JsonRequired] ImmutableArray<string> Commodities)
{
    internal bool Valid()
    {
        static bool Codes(ImmutableArray<string> codes)=>!codes.IsDefault&&codes.Length<=256&&codes.Distinct().Count()==codes.Length&&
            codes.All(code=>code is not null&&System.Text.RegularExpressions.Regex.IsMatch(code,@"\A[a-z][a-z0-9_.-]{0,63}\z"));
        return Codes(Indexes)&&Codes(InstrumentTypes)&&Codes(Commodities);
    }
    internal bool SameAs(TradeFilters? other)=>other is not null&&Indexes.ToHashSet().SetEquals(other.Indexes)&&
        InstrumentTypes.ToHashSet().SetEquals(other.InstrumentTypes)&&Commodities.ToHashSet().SetEquals(other.Commodities);

    // An index on either side selects the entire trade, including its cash bindings.
    internal ImmutableArray<(int Reference,TradePositionFact Position)> Select(ImmutableArray<(int Reference,TradePositionFact Position)> facts)
    {
        if(!Valid())throw TradingBlotter.Invalid();
        var indexes=Indexes.ToHashSet();var commodities=Commodities.ToHashSet();var types=InstrumentTypes.ToHashSet();
        var trades=facts.Select(f=>f.Position).GroupBy(p=>p.TradeId).Where(trade=>
            (types.Count==0||types.Contains(trade.First().InstrumentType))&&
            (commodities.Count==0||trade.Any(p=>p.Terms.Commodities.Any(c=>commodities.Contains(c.Code))))&&
            (indexes.Count==0||trade.Any(p=>p.Terms.Indexes.Any(key=>indexes.Contains(key.Code))))).Select(t=>t.Key).ToHashSet();
        return [..facts.Where(f=>trades.Contains(f.Position.TradeId))];
    }
}

// Only retained terms contribute choices. A code can recur across reference revisions.
// Resolve labels at their exact revisions, grouping by code only for the search.
internal sealed record TradeTerms(ImmutableArray<TradeTerms.Choice> Commodities,ImmutableArray<ReferenceKey> Indexes)
{
    internal sealed record Choice(string Code,string Name);
    internal static TradeTerms Commodity(JsonElement row,string name="commodity_name",string code="commodity_code")=>
        new([new(TradePositionFacts.RequiredText(row,code),TradePositionFacts.RequiredText(row,name))],[]);
    internal static TradeTerms From(IEnumerable<JsonElement> terms)
    {
        var rows=terms.ToArray();
        return new([..rows.Select(r=>new Choice(TradePositionFacts.RequiredText(r,"commodity_code"),TradePositionFacts.RequiredText(r,"commodity_name"))).Distinct()],
            [..rows.SelectMany(row=>new[]{"index_code","settlement_index_code"}.Select(field=>TradePositionFacts.OptionalText(row,field))
                .OfType<string>().Select(code=>new ReferenceKey(new(row.Id("reference_catalog_id"),row.Id("reference_revision_id")),code))).Distinct()]);
    }
    internal static async Task<object> Choices(NpgsqlConnection connection,ImmutableArray<(int Reference,TradePositionFact Position)> facts,CancellationToken ct)
    {
        var positions=facts.Select(f=>f.Position).ToArray();
        var indexes=positions.SelectMany(p=>p.Terms.Indexes).Distinct().ToArray();
        var names=await IndexDisplayNames.Read(connection,indexes,ct);
        static Choice[] List(IEnumerable<Choice> choices)=>[..choices.GroupBy(c=>c.Code)
            .Select(g=>new Choice(g.Key,string.Join(" / ",g.Select(c=>c.Name).Distinct().Order(StringComparer.Ordinal))))
            .OrderBy(c=>c.Name,StringComparer.Ordinal).ThenBy(c=>c.Code,StringComparer.Ordinal)];
        return new{indexes=List(indexes.Select(key=>new Choice(key.Code,names[key].Name))),
            instrumentTypes=positions.Select(p=>p.InstrumentType).Distinct().Order(StringComparer.Ordinal).ToArray(),
            commodities=List(positions.SelectMany(p=>p.Terms.Commodities))};
    }
}
