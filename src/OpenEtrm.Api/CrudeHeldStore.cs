using System.Collections.Immutable;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;

namespace OpenEtrm.Api;

// The barrels of one accepted receipt that this owner still has in store. Reserved barrels stay owned until they are dispatched.
internal sealed record CrudeOwnedLot(Guid Receipt, DateTimeOffset AcceptedAt, Quantity Owned, Quantity Reserved);

// Where every barrel of one started crude trade is now: still to be delivered, or accepted and then owned or dispatched.
internal sealed record CrudeHeldTrade(CrudeHeldQuantities Quantities, ImmutableArray<CrudeOwnedLot> Lots)
{
    internal Quantity Owned => new(Lots.Aggregate(default(ExactDecimal), (sum, lot) => sum + lot.Owned.Amount), Quantities.Open.Specification);
    // Every barrel was released, so the trade has no value and no risk. Accepted barrels keep it held, even once they are sold and paid.
    internal bool HoldsNothing => Quantities.Open.Amount == default && Quantities.Accepted.Amount == default;
}

internal static class CrudeHeldStore
{
    // Trades whose delivery window has opened. A trade left out of the answer has not started and is held whole.
    internal static async Task<ImmutableDictionary<Guid, CrudeHeldTrade>> Read(NpgsqlConnection connection, Guid catalog,
        ImmutableArray<CrudePosition> positions, DateTimeOffset at, CancellationToken ct)
    {
        var started = positions.Where(p => CrudeLifecycleStore.Time(p.Head, "delivery_from") <= at).ToImmutableDictionary(p => p.Trade);
        if (started.IsEmpty) return ImmutableDictionary<Guid, CrudeHeldTrade>.Empty;
        var states = await LifecycleNative.Read(connection, "SELECT security.read_crude_held_facts($1,$2::uuid[])::text", ct, catalog, started.Keys.ToArray());
        var recorded = new Dictionary<Guid, JsonElement>();
        foreach (var state in states.EnumerateArray()) recorded.Add(state.Id("tradeId"), state);
        var result = ImmutableDictionary.CreateBuilder<Guid, CrudeHeldTrade>();
        foreach (var (trade, position) in started)
        {
            var booked = new Quantity(position.TotalQuantity, position.Quantity);
            var none = new Quantity(default, position.Quantity);
            if (!recorded.Remove(trade, out var state)) { result.Add(trade, new(new(booked, none, none, []), [])); continue; }
            var released = CrudeReleaseStore.Released(state, position.Quantity);
            result.Add(trade, state.Text("profile") == CrudeIndexedCash.Implementation
                ? await Indexed(connection, state, booked, released, at, ct) : Fixed(state, booked, released, at));
        }
        if (recorded.Count != 0) throw new MarketDataException("crude_position_scope", "Recorded crude facts must belong to the selected started trades.");
        return result.ToImmutable();
    }

    private static CrudeHeldTrade Fixed(JsonElement state, Quantity booked, Quantity released, DateTimeOffset at)
    {
        var (balances, inventory, receipts) = CrudeLifecycleStore.Reconcile(state, at);
        var held = CrudeHeldQuantities.From(balances, booked, released);
        if (inventory is null || receipts is null) return new(held, []);
        return new(held, [..receipts.Receipts.Select(receipt =>
        {
            var reserved = receipts.Allocations.Where(a => a.ReceiptId == receipt.Id).Select(a => a.Id).Append(receipt.Id)
                .Aggregate(default(ExactDecimal), (sum, id) => sum + (inventory.RemainingReservations.GetValueOrDefault(id)?.Amount ?? default));
            var available = inventory.Available.GetValueOrDefault(receipt.Id)?.Amount ?? default;
            return new CrudeOwnedLot(receipt.Id, receipt.AcceptedAt, new(available + reserved, booked.Specification), new(reserved, booked.Specification));
        }).Where(lot => lot.Owned.Amount != default)]);
    }

    private static async Task<CrudeHeldTrade> Indexed(NpgsqlConnection connection, JsonElement state, Quantity booked, Quantity released,
        DateTimeOffset at, CancellationToken ct)
    {
        var inputs = await CrudeIndexedCashStore.Parse(connection, state, ct);
        var physical = CrudeReceiptQuantities.Assess(inputs.Physical, inputs.Receipts, at);
        var cash = CrudeIndexedCash.Reconcile(inputs.Terms, inputs.Determinations, inputs.Events, at);
        // Indexed receipts are always taken into store and cannot yet be reserved for a sale.
        return new(CrudeHeldQuantities.From(physical, booked, released, inputs.Determinations, cash, CrudeIndexedCashStore.Fees(state, inputs, at)),
            [..inputs.Receipts.Select(r => new CrudeOwnedLot(r.Id, r.AcceptedAt, r.Quantity, new(default, r.Quantity.Specification)))]);
    }
}
