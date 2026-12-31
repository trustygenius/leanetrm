using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

// What one immutable definition revision publishes about index observations. Every period of every swap asks, so each answer is
// worked out once for the revision instead of from all its published fixings each time.
internal sealed class ObservationDefinitions(ImmutableDictionary<string, ImmutableArray<JsonElement>> definitions,
    ImmutableArray<MarketContract> contracts)
{
    private readonly Lazy<ILookup<(string Index, DateOnly From, DateOnly To), JsonElement>> fixings = new(() =>
        definitions["index_fixing_observations"].ToLookup(row => (row.Text("index_code"),
            DateWorkspace.Date(row.Text("observation_from")), DateWorkspace.Date(row.Text("observation_to")))));
    private readonly Lazy<ILookup<Guid, JsonElement>> series = new(() => definitions["series"].ToLookup(row => row.Id("id")));
    private readonly ConcurrentDictionary<string, ImmutableArray<MarketContract>> forwards = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Curve, PriceSettlementSelection Settlement), ImmutableArray<SwapObservationMode>> samplings = new();

    internal IEnumerable<JsonElement> Fixings(string index, DateOnly from, DateOnly to) => fixings.Value[(index, from, to)];
    internal IEnumerable<JsonElement> Series(Guid id) => series.Value[id];

    // A curve's forward contracts in delivery order.
    internal ImmutableArray<MarketContract> Forwards(string curve) => forwards.GetOrAdd(curve, code =>
    {
        var members = definitions["curve_members"].Where(row => row.Text("curve_code") == code)
            .Select(row => row.Id("contract_id")).ToHashSet();
        return [.. contracts.Where(contract => members.Contains(contract.Key.Id) && contract.Kind == ContractKind.Forward)
            .OrderBy(contract => contract.DeliveryFrom).ThenBy(contract => contract.DeliveryTo)];
    });

    internal ImmutableArray<SwapObservationMode> Samplings(string curve, PriceSettlementSelection settlement,
        Func<ImmutableArray<SwapObservationMode>> derive) => samplings.GetOrAdd((curve, settlement), _ => derive());
}
