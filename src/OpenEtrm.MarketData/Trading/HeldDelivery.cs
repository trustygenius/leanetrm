using System.Collections.Immutable;

namespace OpenEtrm.MarketData.Trading;

// Once a delivery window opens, one physical trade is held as two occurrences so that every unit counts once: what is still
// undelivered keeps the contract's Sides, and what was accepted keeps only its cash Sides. The sealed programs and booked terms
// stay as they were; these held facts are what lets a started program be valued at all.
public sealed record UndeliveredState : IBindingValuationState
{
    public Guid TradeId { get; }
    public Guid BindingId { get; }
    public Guid? BookId { get; }
    public Quantity Quantity { get; }
    public UndeliveredState(Guid tradeId, Guid bindingId, Guid? bookId, Quantity undelivered)
    {
        HeldDelivery.RequireOccurrence(tradeId, bindingId, bookId, undelivered);
        TradeId = tradeId; BindingId = bindingId; BookId = bookId; Quantity = undelivered;
    }
}

// Settled holds, for each cash Side in membership order, the signed amount that is already dealt with: recorded payments taken
// off what is owed, and the rounding that issued documents have fixed. It is in the holding's own cash direction.
public sealed record AcceptedCashState : IBindingValuationState
{
    public Guid TradeId { get; }
    public Guid BindingId { get; }
    public Guid? BookId { get; }
    public Quantity Quantity { get; }
    public ImmutableArray<ExactMoney> Settled { get; }
    public AcceptedCashState(Guid tradeId, Guid bindingId, Guid? bookId, Quantity accepted, ImmutableArray<ExactMoney> settled)
    {
        HeldDelivery.RequireOccurrence(tradeId, bindingId, bookId, accepted);
        if (settled.IsDefaultOrEmpty || settled.Any(amount => amount is null))
            throw new MarketDataException("held_cash", "Supply the settled amount of every cash Side, zero included.");
        TradeId = tradeId; BindingId = bindingId; BookId = bookId; Quantity = accepted; Settled = settled;
    }
}

internal static class HeldDelivery
{
    internal static void RequireOccurrence(Guid trade, Guid binding, Guid? book, Quantity quantity)
    {
        if (trade == Guid.Empty || binding == Guid.Empty || book == Guid.Empty || quantity is null || quantity.Amount.CompareTo(default) <= 0)
            throw new MarketDataException("held_delivery", "Select the exact trade occurrence and the positive quantity it still holds.");
    }
}

// Held facts prepared for the Sides of one occurrence: the state itself and each Side's fixed amount per held unit.
internal sealed record HeldProgramFacts(IBindingValuationState State, ImmutableArray<ExactMoney> UnitAmounts);
