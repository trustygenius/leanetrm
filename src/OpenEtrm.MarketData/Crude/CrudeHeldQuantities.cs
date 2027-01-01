using System.Collections.Immutable;

namespace OpenEtrm.MarketData.Crude;

// Splits one booked crude quantity into what is still open, what was accepted and what was released. Each barrel is in exactly one
// of the three. Settled gives, for each cash component in membership order, the payments and document rounding already recorded.
public sealed record CrudeHeldQuantities
{
    public Quantity Booked { get; }
    public Quantity Accepted { get; }
    public Quantity Released { get; }
    public Quantity Open => new(Booked.Amount - Accepted.Amount - Released.Amount, Booked.Specification);
    public ImmutableArray<ExactMoney> Settled { get; }

    public CrudeHeldQuantities(Quantity booked, Quantity accepted, Quantity released, ImmutableArray<ExactMoney> settled)
    {
        if (booked is null || accepted is null || released is null || booked.Amount.CompareTo(default) <= 0 ||
            accepted.Amount.CompareTo(default) < 0 || released.Amount.CompareTo(default) < 0 ||
            accepted.Specification != booked.Specification || released.Specification != booked.Specification ||
            (accepted.Amount + released.Amount).CompareTo(booked.Amount) > 0)
            throw new MarketDataException("crude_held_quantity", "Accepted and released barrels cannot exceed the booked quantity.");
        if (settled.IsDefault || accepted.Amount != default && settled.IsEmpty || settled.Any(s => s is null || accepted.Amount == default && s.Numerator != "0"))
            throw new MarketDataException("crude_held_cash", "Payments belong to accepted barrels and need one settled amount for each cash component.");
        Booked = booked; Accepted = accepted; Released = released; Settled = settled;
    }

    // Owed is the exact contract amount until a document fixes it, then the rounded document amount, less what was paid.
    public static CrudeHeldQuantities From(CrudeReceiptCashResult cash, Quantity booked, Quantity released) =>
        new(booked, cash.AcceptedQuantity, released, [..cash.Cash.Select(Settle)]);

    // An indexed purchase owes its current price, so a provisional invoice fixes nothing. Its rounding is fixed once every accepted
    // barrel has a final determination.
    public static CrudeHeldQuantities From(CrudeReceiptQuantityState receipts, Quantity booked, Quantity released,
        ImmutableArray<CrudeIndexedDetermination> determinations, CrudeIndexedCashState cash, CrudeReceiptFeeState? fee)
    {
        if (receipts.Accepted.Amount == default) return new(booked, receipts.Accepted, released, []);
        var paid = ExactMoney.FromMoney(cash.Paid); var zero = ExactMoney.Parse("0", cash.Paid.Currency);
        var current = determinations.Where(d => !determinations.Any(later => later.PreviousReceiptId == d.Id)).ToArray();
        var final = current.All(d => d.Stage == CrudeDeterminationStage.Final) &&
            current.Aggregate(default(ExactDecimal), (sum, d) => sum + d.Receipt.Quantity.Amount) == receipts.Accepted.Amount;
        var rounding = final ? ExactMoney.FromMoney(determinations[^1].RoundedTotal).Subtract(determinations[^1].ExactTotal) : zero;
        ImmutableArray<ExactMoney> settled = [rounding.Subtract(paid)];
        return new(booked, receipts.Accepted, released, fee is null ? settled : settled.Add(Settle(fee.Cash)));
    }

    private static ExactMoney Settle(CrudeComponentCashBalance cash) =>
        ExactMoney.FromMoney(cash.Invoiced).Subtract(cash.ExactInvoiced).Subtract(ExactMoney.FromMoney(cash.Paid));
}
