using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Iso.Physical;

internal sealed record GenerationMonth(DateOnly From, DateOnly To, ScheduleRow Row);

internal sealed record IsoGenerationSchedule : SideSchedule
{
    private readonly IsoGenerationSide side;
    public override ImmutableArray<CurveRequest> Dependencies => [];
    public override ImmutableArray<CurveRequest> DependenciesAt(MarketSnapshot snapshot) => side.DependenciesAt(snapshot);
    public override IReadOnlyList<ScheduleRow> Rows { get; }
    public override SideValuation Evaluate(SideValuationContext context) => side.PV(context);

    internal IsoGenerationSchedule(IsoGenerationSide side)
        : base(side.Id, side.Position.Market.Currency, side.UnitQuantity, side.Position.SettlementPolicy)
    {
        this.side = side;
        Rows = side.Months.Select(m => m.Row).ToImmutableArray();
    }
}

public sealed record IsoGenerationValuation : SideValuation
{
    public ImmutableArray<ScheduleRowValue> Rows { get; }

    internal IsoGenerationValuation(SideSchedule schedule, SideValuationContext context, ImmutableArray<ScheduleRowValue> rows)
        : base(schedule, context, rows.Aggregate(ExactMoney.Zero(schedule.Currency), (sum, row) => sum.Add(row.RequirePresentValue())))
    {
        Rows = rows;
    }

    public override SideScheduleSnapshot InspectSchedule(string manifest, ExactDecimal scale, SignedRatio coefficient,
        Func<DateOnly, DateTimeOffset> boundary) => SideScheduleSnapshot.FromRows(this, Rows, manifest, scale, coefficient, boundary);
}

// Both Sides use the same monthly payment contract. Native lines stay independent
// so a missing reading cannot suppress a day-ahead amount in the report.
public abstract record IsoGenerationSide : Side
{
    protected static readonly ExactDecimal One = ExactDecimal.Parse("1");
    private static readonly ConditionalWeakTable<IsoGenerationSide, IsoGenerationSchedule> Schedules = new();
    [IdentityField] public IsoGenerationTerms Position { get; }
    public IsoGenerationEvidence Evidence { get; }
    public Quantity UnitQuantity { get; }
    public override DefinitionIdentity PricingBindingIdentity => Evidence.Identity;
    public override ImmutableArray<CurveRequest> Dependencies => [];
    internal ImmutableArray<GenerationMonth> Months { get; }

    private protected IsoGenerationSide(Guid id, IsoGenerationTerms position, IsoGenerationEvidence evidence)
        : base(id, position.Calendars)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (position != evidence.Position)
            throw new MarketDataException("iso_generation_binding", "Use evidence for this exact generation position.");
        Position = position;
        Evidence = evidence;
        UnitQuantity = new(One, position.PositionUnit);
        Months = BuildMonths();
    }

    private ImmutableArray<GenerationMonth> BuildMonths()
    {
        var months = ImmutableArray.CreateBuilder<GenerationMonth>();
        var currency = Position.Market.Currency;
        for (var from = Position.From; from < Position.To;)
        {
            var first = new DateOnly(from.Year, from.Month, 1);
            var next = first.AddMonths(1);
            var to = next < Position.To ? next : Position.To;
            var start = Position.Clock.StartOfDay(from).ToUniversalTime();
            var end = Position.Clock.StartOfDay(to).ToUniversalTime();
            var pay = PaymentDatePolicy.Start(Position.Payment.Generate(first, next).Date);
            if (Position.Payment.Calendar is not null)
                CalendarPolicy.RequirePayment(first, next, pay, Position.Payment);
            // Both grids cover every minute of each operating day. Compare instants,
            // since midnight UTC can fall inside the final local operating day.
            if (pay < end)
                throw new MarketDataException("payment_before_completion", "Generation payment precedes the final interval of the month.");
            var key = new SidePaymentKey(Id, months.Count, pay, currency);
            var term = new ValueSideTerm(months.Count, ComponentKind.Payment, start, end, pay, key, null);
            var row = new ValueScheduleRow(Id, currency, UnitQuantity, term, Position.SettlementPolicy);
            months.Add(new(from, to, new ScheduleRow(row)));
            from = to;
        }
        return months.ToImmutable();
    }

    public sealed override SideSchedule GenerateSchedule() => Schedules.GetValue(this, static side => new(side));

    public IsoGenerationReport Report(DateOnly day, DateTimeOffset valuationAt)
    {
        if (day < Position.From || day >= Position.To || day < Evidence.From || day >= Evidence.To)
            throw new MarketDataException("iso_generation_window", "Select a loaded operating day in the participation term.");
        if (!TradingInstant.IsSupported(valuationAt))
            throw new MarketDataException("side_context", "Supply an exact UTC valuation instant.");
        return new(day, valuationAt, [.. Lines(day, valuationAt, Evidence.Cutoff)]);
    }

    private protected abstract IEnumerable<IsoGenerationLine> Lines(DateOnly day, DateTimeOffset at, DateTimeOffset cutoff);

    private protected ExactQuantity Energy(ExactDecimal mw, DeliveryInterval interval) =>
        ExactQuantity.FromQuantity(new(mw, Position.Market.EnergyQuantity))
            .ScaleFraction((interval.End - interval.Start).Ticks, TimeSpan.TicksPerHour);

    private protected MarketDataException Gap(IsoGenerationLine line, string reason) =>
        new("iso_generation_gap", $"Generation position {Position.Resource.Code}, Side {Id}, interval {line.Interval.Start:O}: {reason}.");

    private protected virtual ExactUnitPrice OpenPrice(IsoGenerationLine line, SideValuationContext context) =>
        throw Gap(line, "day_ahead_price");

    public sealed override IsoGenerationValuation PV(SideValuationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var snapshot = context.Snapshot;
        var at = snapshot.ValuationAt;
        var unpaid = Months.Where(m => !PaymentDatePolicy.IsDue(m.Row.PaymentAt, at)).ToArray();
        Evidence.RequireValueWindow(unpaid.FirstOrDefault()?.From, snapshot.Knowledge?.KnownAt ?? snapshot.MarketCutoff);
        var payments = new List<(ScheduleRow Row, ExactMoney Cash, ImmutableArray<PriceComponent> Prices)>();
        foreach (var month in unpaid)
        {
            var prices = ImmutableArray.CreateBuilder<PriceComponent>();
            var cash = ExactMoney.Zero(Position.Market.Currency);
            var hasLines = false;
            for (var day = month.From; day < month.To; day = day.AddDays(1))
            {
                ExactUnitPrice? mark = null;
                foreach (var line in Lines(day, at, Evidence.Cutoff))
                {
                    if (line.Reason is {} reason) throw Gap(line, reason);
                    hasLines = true;
                    var energy = line.Energy!;
                    if (line.Amount is {} amount)
                    {
                        cash = cash.Add(amount);
                        prices.Add(new(energy, ExactUnitPrice.FromPrice(line.Price!.Total), RowPriceState.Actual, null, null, One, null));
                    }
                    else if (!energy.NumeratorValue.IsZero)
                    {
                        mark ??= OpenPrice(line, context);
                        cash = cash.Add(energy.Times(mark));
                        prices.Add(new(energy, mark, RowPriceState.Projected, Evidence.Curve, null, One, null));
                    }
                }
            }
            if (hasLines) payments.Add((month.Row, cash, prices.ToImmutable()));
        }

        if (payments.Count == 0) return new(GenerateSchedule(), context, []);
        var factors = SidePaymentSchedule.ResolveFactors(context.Discounting, snapshot, [..payments.Select(p => p.Row.Key)]);
        var rows = ImmutableArray.CreateBuilder<ScheduleRowValue>();
        foreach (var (row, cash, prices) in payments)
        {
            var factor = factors[row.Key];
            rows.Add(new ScheduleRowValue(Id, null, ComponentKind.Payment, null, ExactQuantity.FromQuantity(UnitQuantity),
                VolumeState.Contractual, null, [], [], prices, cash, One, PaymentRule.Implementation, row.PaymentAt,
                factor, cash.Scale(factor.DiscountFactor), null, null, ValueCoverage.UnpaidCashPresentValue, null) { Row = row });
        }
        return new(GenerateSchedule(), context, rows.ToImmutable());
    }
}
