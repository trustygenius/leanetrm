using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Power.Structured;

// Price the swap's two cash memberships with the same interval plan as a
// virtual PPA. The swap keeps its own economic identity and trade binding.
public static class PowerSwap
{
    public const string Implementation = "interval_power_swap_v1";

    public static FinancialSwapInstrument Create(Guid id, SideMembership strike, SideMembership index, bool discounting)
    {
        if (strike is not { Side: FixedSide { IntervalDefinition: { Quantity: ProfileQuantity } fixedTerms }, QuantityRatio: null } ||
            index is not { Side: FloatingSide { IntervalDefinition: { Quantity: ProfileQuantity } terms } floating, QuantityRatio: null } ||
            terms.Schedule.Cadence != IntervalScheduleCadence.NativeIntervals ||
            DefinitionIdentity.For(fixedTerms) != DefinitionIdentity.For(terms) || floating.Price.Settlement is not null)
            throw new MarketDataException("swap_instrument", "An interval power swap requires matching contractual MW profiles, delivery and payment terms and a native interval index.");

        var plan = new PpaInstrument(id, floating.Price.Curve.Revision, terms.Currency.Revision,
            [new(new(PpaRole.StrikePayment), strike.Side, strike.Coefficient),
             new(new(PpaRole.IndexedPayment), floating, index.Coefficient)], discounting, PpaInstrument.Implementation);
        return new(plan, Implementation, discounting);
    }

    public static PpaInstrument Plan(FinancialSwapInstrument swap) =>
        swap?.IntervalPlan as PpaInstrument ??
            throw new MarketDataException("swap_instrument", "Select an interval power swap for native pricing.");
}

public sealed record PowerSwapCash(int Intervals, ExactQuantity Energy, ExactMoney Strike, ExactMoney Indexed)
{
    public ExactMoney Net => Strike.Add(Indexed);

    internal PowerSwapCash Add(ScheduleRowValue strike, ScheduleRowValue index) =>
        new(Intervals + 1, Energy.Add(index.Quantity), Strike.Add(strike.Amount), Indexed.Add(index.Amount));
}

// Group nominal cash by index fixing. Delivery independently determines when
// the two signed amounts become realised in the interval measures.
public sealed class PowerSwapProjection
{
    private readonly FinancialSwapInstrument swap;
    private readonly BookValueMeasures book;
    private readonly DeliveryCoverage coverage;
    public PowerSwapCash Fixed { get; }
    public PowerSwapCash Forward { get; }

    public PowerSwapProjection(Trade trade, BookValueMeasures book)
    {
        // Identical sides can be shared by different contracts, including virtual PPAs.
        if (trade is null || book is null || book.BookId != trade.BookId ||
            book.Bindings.IsDefaultOrEmpty || book.Bindings.Length != 1) throw Invalid();
        var binding = book.Bindings[0];
        var position = trade.Instruments.SingleOrDefault(i => i.Id == binding.BindingId);
        if (binding.TradeId != trade.Id || !binding.Owner.Matches(trade.Id) || position?.Coverage is null ||
            position.Instrument is not FinancialSwapInstrument { IntervalPlan: PpaInstrument } instrument ||
            book.Currency != instrument.Currency || book.Measures.Currency != instrument.Currency ||
            book.Measures.Rows.IsDefaultOrEmpty || book.Measures.Periods.Sum(p => p.Rows) != book.Measures.Rows.Length)
            throw Invalid();
        swap = instrument;
        coverage = position.Coverage;
        this.book = book;
        var zero = ExactMoney.Parse("0", swap.Currency);
        Fixed = Forward = new(0, ExactQuantity.Parse("0", swap.Fixed.Terms.ScheduleQuantity), zero, zero);
        var strikes = new Dictionary<DeliveryInterval, ScheduleRowValue>();
        foreach (var row in book.Measures.Rows)
        {
            if (row.Kind != ComponentKind.Payment || row.NativeInterval is null ||
                !coverage.Contains(row.Interval.Start, row.Interval.End) ||
                row.QuantityState != VolumeState.Contractual || row.PriceComponents.Length != 1)
                throw Invalid();
            if (row.SideId == swap.Fixed.Id)
            {
                if (row.Coefficient != swap.Sides[0].Coefficient || row.PriceComponents[0].State != RowPriceState.Fixed ||
                    !strikes.TryAdd(row.Interval, row)) throw Invalid();
            }
            else if (row.SideId != swap.Floating.Id || row.Coefficient != swap.Sides[1].Coefficient) throw Invalid();
        }
        foreach (var index in book.Measures.Rows.Where(r => r.SideId == swap.Floating.Id))
        {
            if (!strikes.Remove(index.Interval, out var strike) || strike.Quantity != index.Quantity ||
                strike.ValueAt != index.ValueAt) throw Invalid();
            switch (index.PriceComponents[0].State)
            {
                case RowPriceState.Actual: Fixed = Fixed.Add(strike, index); break;
                case RowPriceState.Projected: Forward = Forward.Add(strike, index); break;
                default: throw Invalid();
            }
        }
        if (strikes.Count != 0) throw Invalid();
    }

    // Preview original gross amounts for a complete operating month. Round once
    // per membership after summing signed cash. No determination or cash is posted.
    public ImmutableArray<SwapNetCandidate> MonthlyPayments(DateOnly month, Guid strikeId, Guid indexId, SwapNetTerms terms)
    {
        if (strikeId == Guid.Empty || indexId == Guid.Empty || strikeId == indexId ||
            terms?.Rounding?.Currency != swap.Currency ||
            swap.Fixed.GenerateSchedule() is not IntervalSideSchedule schedule ||
            schedule.Months.SingleOrDefault(m => m.Month == month) is not { } plan)
            throw new MarketDataException("settlement_occurrence", "Select a scheduled swap month, two gross payment identities and the contract currency.");
        var end = month.AddMonths(1);
        var clock = swap.Fixed.Terms.Schedule.Clock;
        var rows = book.Measures.Rows.Where(r => r.Interval.OperatingDate >= month && r.Interval.OperatingDate < end).ToArray();
        if (!coverage.Contains(clock.StartOfDay(month), clock.StartOfDay(end)) ||
            rows.Length != 2 * plan.Intervals.Length || rows.Length == 0 ||
            rows.Any(r => r.Lifecycle != PaymentLifecycle.DeliveredUnsettled || r.Class != EconomicClass.Realised ||
                r.ValueAt != plan.Payment.PaymentAt || r.SideId == swap.Floating.Id && r.PriceComponents[0].State != RowPriceState.Actual))
            throw new MarketDataException("settlement_not_final", "A monthly swap payment requires all contracted intervals delivered and fixed.");

        var zero = ExactMoney.Parse("0", swap.Currency);
        SwapNetCandidate Gross(int ordinal, Guid id)
        {
            var sideId = swap.Sides[ordinal].Side.Id;
            var amount = rows.Where(r => r.SideId == sideId).Aggregate(zero, (sum, r) => sum.Add(r.Amount));
            var rounded = ExactMoney.FromMoney(amount.ToMoney(terms.Rounding.Format));
            return new(book.Bindings[0].TradeId, new(id, ordinal, month, end, 1, plan.Payment.PaymentAt, rounded, zero), terms);
        }
        return [Gross(0, strikeId), Gross(1, indexId)];
    }

    public PpaContractualChange ChangeTo(PowerSwapProjection closing)
    {
        if (closing is null || swap.Id != closing.swap.Id || swap.Discounting || coverage != closing.coverage ||
            book.BookId != closing.book.BookId || book.Bindings[0] != closing.book.Bindings[0]) throw Invalid();
        swap.RequireSameDefinition(closing.swap);
        return PpaContractualChange.Reconcile(book.Measures, closing.book.Measures, swap.Floating.Id);
    }

    private static MarketDataException Invalid() => new("swap_pnl_scope",
        "Select one interval power swap binding with complete matching strike and index rows, actual or projected.");
}
