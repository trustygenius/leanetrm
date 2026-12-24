using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;

namespace OpenEtrm.MarketData.Power.Structured;

// The premium is the buyer's total upfront cost. Capacity is a separate
// contractual cost per MW per delivery day, irrespective of the call outcome.
public sealed record HeatRateCallCashTerms(Money Premium, DateTimeOffset PremiumAt,
    Money CapacityPerMwDay, CashRoundingConvention Rounding);

public sealed record HeatRateCallFixing(Guid Id, Guid? CorrectsId, CurveRequest Request, DateOnly IndexDay,
    DeliveryInterval? Interval, ReferenceKey Source, UnitPrice Price, PublicationState State,
    DateTimeOffset PublishedAt, DateTimeOffset KnownAt);

public sealed record HeatRateCallRecord(Guid Id, DateOnly DeliveryDay, DateTimeOffset AsOf, DateTimeOffset KnownAt,
    ImmutableArray<HeatRateCallFixing> Power, HeatRateCallFixing? Fuel, DateTimeOffset? CorrectionDueAt = null);

public sealed record HeatRateCallDetermination(HeatRateCallRecord Record, Guid? PreviousId, HeatRateCallExercise Exercise,
    ExactDecimal ExercisedEnergy, Money Total, Money Contribution)
{
    public bool Exercised => ExercisedEnergy.Sign > 0;
}

public enum HeatRateCallCashKind { Premium = 1, Capacity, Exercise }
public sealed record HeatRateCallCash(Guid TradeId, Guid OptionBindingId, DateOnly? DeliveryDay,
    HeatRateCallCashKind Kind, Guid? DeterminationId, TradeInstrument Holding);

// The same unit instrument can be held in different books, with different
// premiums and opposite signs. History and cash belong to just one holding.
public sealed partial class HeatRateCallSettlement
{
    public Trade Trade { get; }
    public ImmutableArray<HeatRateCallDetermination> History { get; }
    public ImmutableArray<HeatRateCallCash> Cash { get; }
    private readonly TradeInstrument binding;
    private readonly HeatRateCallTerms terms;
    private readonly ImmutableDictionary<DateOnly, HeatRateCallDay> days;
    private readonly ImmutableDictionary<Guid, HeatRateCallFixing> publications;
    private readonly ReferenceKey powerSource, fuelSource;
    private readonly bool intervalPrices;
    private readonly HeatRateCallCashTerms charges;

    public static HeatRateCallSettlement Open(Trade trade, Guid bindingId, ImmutableArray<HeatRateCallDay> plan,
        ReferenceKey powerSource, ReferenceKey fuelSource, bool intervalPrices, HeatRateCallCashTerms charges)
    {
        if (trade?.Instruments.SingleOrDefault(b => b.Id == bindingId) is not { Instrument: HeatRateCallInstrument option } held ||
            held.Quantity.Amount.IsZero || plan.IsDefaultOrEmpty || plan.Any(d => d?.FuelIndexDay is null) ||
            !plan.Select(d => d.Exercise).SequenceEqual(option.Terms.Exercises) ||
            (option.Terms.ExerciseStyle == HeatRateCallTerms.HourlyAutomaticCash && !intervalPrices) ||
            powerSource.Revision != option.Terms.PowerQuote.Key.Revision || fuelSource.Revision != option.Terms.FuelQuote.Key.Revision ||
            string.IsNullOrWhiteSpace(powerSource.Code) || string.IsNullOrWhiteSpace(fuelSource.Code) ||
            charges?.Premium is null || charges.CapacityPerMwDay is null || charges.Rounding is null ||
            charges.Premium.Currency != option.Currency || charges.CapacityPerMwDay.Currency != option.Currency ||
            charges.Premium.Amount.Sign < 0 || charges.CapacityPerMwDay.Amount.Sign < 0 || !Valid(charges.PremiumAt))
            throw new MarketDataException("heat_rate_call_settlement",
                "Supply the exact option holding, schedule with one daily fuel index, sources, price granularity and cash terms.");
        charges.Rounding.Require(option.Currency, CashRoundingStage.Cashflow);
        return new(trade, held, option.Terms, plan, powerSource, fuelSource, intervalPrices, charges);
    }

    private HeatRateCallSettlement(Trade trade, TradeInstrument held, HeatRateCallTerms terms,
        ImmutableArray<HeatRateCallDay> plan, ReferenceKey powerSource, ReferenceKey fuelSource,
        bool intervalPrices, HeatRateCallCashTerms charges)
    {
        Trade = trade;
        binding = held;
        this.terms = terms;
        days = plan.ToImmutableDictionary(d => d.Exercise.DeliveryDay);
        publications = ImmutableDictionary<Guid, HeatRateCallFixing>.Empty;
        this.powerSource = powerSource;
        this.fuelSource = fuelSource;
        this.intervalPrices = intervalPrices;
        this.charges = charges;
        History = [];

        var cash = ImmutableArray.CreateBuilder<HeatRateCallCash>();
        var premium = charges.Premium.Round(charges.Rounding, CashRoundingStage.Cashflow);
        if (!premium.Amount.IsZero)
            cash.Add(Payment(HeatRateCallCashKind.Premium, null, null, charges.PremiumAt,
                held.Quantity.Amount.Sign > 0 ? default(ExactDecimal) - premium.Amount : premium.Amount));
        var fee = ExactMoney.FromMoney(charges.CapacityPerMwDay).Scale(default(ExactDecimal) - held.Quantity.Amount)
            .Round(charges.Rounding, CashRoundingStage.Cashflow);
        if (!fee.Amount.IsZero)
            foreach (var day in terms.Exercises)
                cash.Add(Payment(HeatRateCallCashKind.Capacity, day.DeliveryDay, null, day.PaymentAt, fee.Amount));
        Cash = cash.ToImmutable();
    }

    private HeatRateCallSettlement(HeatRateCallSettlement prior, HeatRateCallDetermination next)
    {
        Trade = prior.Trade;
        binding = prior.binding;
        terms = prior.terms;
        days = prior.days;
        publications = prior.publications.AddRange(next.Record.Power.Append(next.Record.Fuel!)
            .Select(p => KeyValuePair.Create(p.Id, p)));
        powerSource = prior.powerSource;
        fuelSource = prior.fuelSource;
        intervalPrices = prior.intervalPrices;
        charges = prior.charges;
        History = prior.History.Add(next);
        Cash = next.Contribution.Amount.IsZero ? prior.Cash : prior.Cash.Add(
            Payment(HeatRateCallCashKind.Exercise, next.Record.DeliveryDay, next.Record.Id,
                next.Record.CorrectionDueAt ?? next.Exercise.PaymentAt, next.Contribution.Amount));
    }

    private HeatRateCallCash Payment(HeatRateCallCashKind kind, DateOnly? day, Guid? determination,
        DateTimeOffset due, ExactDecimal amount)
    {
        var scope = determination is {} id ? OperationIdentity.For($"heat_rate_call_cash_{binding.Id:D}", id) : binding.Id;
        var key = OperationIdentity.For($"heat_rate_call_{kind}_v1", scope, day?.DayNumber ?? 0);
        var currency = terms.PowerQuote.Currency;
        return new(Trade.Id, binding.Id, day, kind, determination,
            new(key, new TimedCashPayment(currency, due), new(amount, currency)));
    }

    // Crossing the cutoff removes optionality only with evidence. A late
    // publication can never turn an unknown exercise into an expiry for free.
    public ImmutableArray<HeatRateCallExercise> Remaining(DateTimeOffset asOf) => Remaining(asOf, asOf);

    private ImmutableArray<HeatRateCallExercise> Remaining(DateTimeOffset asOf, DateTimeOffset knownAt)
    {
        if (!Valid(asOf) || !Valid(knownAt))
            throw new MarketDataException("heat_rate_call_cutoff", "Supply the valuation and knowledge instants.");
        var determined = History.Where(d => d.Record.AsOf <= asOf && d.Record.KnownAt <= knownAt)
            .Select(d => d.Record.DeliveryDay).ToHashSet();
        if (terms.Exercises.Any(e => e.ExerciseAt <= asOf && !determined.Contains(e.DeliveryDay)))
            throw new MarketDataException("heat_rate_call_missing", "Every elapsed exercise needs its recorded determination.");
        return [.. terms.Exercises.Where(e => e.ExerciseAt > asOf)];
    }

    // Project positions, not payment status. Cash still needs the ordinary
    // paid-state reader. Dropping elapsed rows must also drop unused marks.
    public Trade? TradeAt(DateTimeOffset asOf, DateTimeOffset knownAt)
    {
        var remaining = Remaining(asOf, knownAt);
        var visible = History.Where(d => d.Record.AsOf <= asOf && d.Record.KnownAt <= knownAt)
            .Select(d => d.Record.Id).ToHashSet();
        var holdings = Trade.Instruments.Where(b => b.Id != binding.Id).ToImmutableArray().ToBuilder();
        if (remaining.Length == terms.Exercises.Length) holdings.Add(binding);
        else if (!remaining.IsEmpty)
        {
            var option = (HeatRateCallInstrument)binding.Instrument;
            var id = OperationIdentity.For("heat_rate_call_residual_v1", option.Id, terms.Exercises.Length - remaining.Length);
            var used = remaining.Select(e => e.MarkBucket).ToHashSet();
            var marks = option.CallSide.Marks;
            if (marks is not null) marks = marks with { Buckets = [.. marks.Buckets.Where(b => used.Contains(b.Bucket))] };
            var residual = new HeatRateCallInstrument(id, terms with { Exercises = remaining }, marks);
            holdings.Add(new(binding.Id, residual, binding.Quantity, retainedInstrumentId: binding.RetainedInstrumentId));
        }
        holdings.AddRange(Cash.Where(c => c.DeterminationId is not {} id || visible.Contains(id)).Select(c => c.Holding));
        return holdings.Count == 0 ? null : new Trade(Trade.Id, Trade.BookId, holdings.ToImmutable(), Trade.Booking);
    }

    public HeatRateCallSettlement Record(HeatRateCallRecord command)
    {
        if (command is null || command.Id == Guid.Empty || !days.TryGetValue(command.DeliveryDay, out var day) ||
            !Valid(command.AsOf) || !Valid(command.KnownAt) || command.AsOf < day.Exercise.ExerciseAt ||
            command.KnownAt < day.Exercise.ExerciseAt)
            throw new MarketDataException("heat_rate_call_cutoff", "Determine a retained day at or after its exercise cutoff.");
        if (command.Power.IsDefaultOrEmpty || command.Fuel is null ||
            command.Power.Length != (intervalPrices ? day.Intervals.Length : 1))
            throw InvalidFixing();

        var retry = History.FirstOrDefault(d => d.Record.Id == command.Id);
        if (retry is not null)
        {
            if (retry.Record with { Power = command.Power } != command || !retry.Record.Power.SequenceEqual(command.Power))
                throw new MarketDataException("heat_rate_call_conflict", "The determination id already names different evidence.");
            return this;
        }

        var previous = History.LastOrDefault(d => d.Record.DeliveryDay == command.DeliveryDay);
        var exercise = day.Exercise;
        // Recording late cannot widen the exercise window. Only a correction
        // to an existing determination can use evidence received afterwards.
        var publicationCutoff = previous is null ? exercise.ExerciseAt : command.AsOf;
        var knowledgeCutoff = previous is null ? exercise.ExerciseAt : command.KnownAt;
        var ids = new HashSet<Guid>();
        void Require(HeatRateCallFixing fixing, CurveRequest request, DateOnly indexDay, DeliveryInterval? interval,
            ReferenceKey source, QuoteSpecification quote)
        {
            if (fixing is null || fixing.Id == Guid.Empty || !ids.Add(fixing.Id) || fixing.CorrectsId == fixing.Id ||
                fixing.CorrectsId == Guid.Empty || fixing.State != PublicationState.Final || fixing.Request != request ||
                fixing.Source != source || fixing.Price?.Unit != PriceUnit.FromQuote(quote) || fixing.IndexDay != indexDay ||
                fixing.Interval != interval || (fixing.Interval is {} cell && (!Valid(cell.Start) || !Valid(cell.End))) ||
                !Valid(fixing.PublishedAt) || !Valid(fixing.KnownAt) ||
                fixing.PublishedAt > publicationCutoff || fixing.PublishedAt > fixing.KnownAt || fixing.KnownAt > knowledgeCutoff)
                throw InvalidFixing();
            if (publications.TryGetValue(fixing.Id, out var retained) && retained != fixing)
                throw InvalidCorrection();
            fixing.Price.RequireQuote(quote);
        }
        Require(command.Fuel, exercise.Fuel, day.FuelIndexDay!.Value, null, fuelSource, terms.FuelQuote);
        for (var i = 0; i < command.Power.Length; i++)
            Require(command.Power[i], exercise.Power, command.DeliveryDay, intervalPrices ? day.Intervals[i] : null,
                powerSource, terms.PowerQuote);

        if (previous is not null)
        {
            var prior = previous.Record;
            if (prior.Fuel == command.Fuel && prior.Power.SequenceEqual(command.Power)) return this;
            if (command.AsOf < prior.AsOf || command.KnownAt <= prior.KnownAt ||
                command.CorrectionDueAt is not {} due || !Valid(due) ||
                !Successor(prior.Fuel!, command.Fuel) || prior.Power.Zip(command.Power).Any(p => !Successor(p.First, p.Second)))
                throw InvalidCorrection();
        }
        else if (command.CorrectionDueAt is not null) throw InvalidCorrection();

        var (energy, total) = Calculate(day, command.Power, command.Fuel);
        var contribution = CashRestatement.Contribution(total, previous?.Total);
        return new(this, new(command, previous?.Record.Id, exercise, energy, total, contribution));
    }

    private static bool Successor(HeatRateCallFixing prior, HeatRateCallFixing next) =>
        prior == next || (next.CorrectsId == prior.Id && next.PublishedAt >= prior.PublishedAt && next.KnownAt > prior.KnownAt);

    private (ExactDecimal Energy, Money Total) Calculate(HeatRateCallDay day, ImmutableArray<HeatRateCallFixing> power,
        HeatRateCallFixing fuel)
    {
        var currency = terms.PowerQuote.Currency;
        ExactMoney Price(UnitPrice price) => ExactMoney.FromMoney(new(price.Value, currency)).Scale(price.Unit.Multiplier);
        var cost = Price(fuel.Price).Scale(terms.HeatRate.Value).Add(Price(terms.Strike));
        var zero = ExactMoney.Zero(currency);
        var payoff = zero;
        var energy = default(ExactDecimal);
        // Sum interval margins before flooring a block. For flat capacity this
        // is exactly duration-weighted average price times energy, with no
        // rounded intermediate mean. Repeated clock hours exercise separately.
        var hourly = terms.ExerciseStyle == HeatRateCallTerms.HourlyAutomaticCash;
        foreach (var block in power.GroupBy(p => hourly ? (p.Interval!.HourBeginning, p.Interval.Occurrence) : (0, 0)))
        {
            var margin = zero;
            var hours = default(ExactDecimal);
            foreach (var point in block)
            {
                var duration = point.Interval is {} i
                    ? new ExactQuantity((i.End - i.Start).Ticks, TimeSpan.TicksPerHour, terms.PowerQuote.Quantity).ToQuantity().Amount
                    : day.Exercise.EnergyPerUnit;
                hours += duration;
                margin = margin.Add(Price(point.Price).Subtract(cost).Scale(duration));
            }
            if (margin.CompareTo(zero) <= 0) continue;
            payoff = payoff.Add(margin);
            energy += hours;
        }
        var capacity = binding.Quantity.Amount;
        return (energy * (capacity.Sign > 0 ? capacity : default(ExactDecimal) - capacity),
            payoff.Scale(capacity).Round(charges.Rounding, CashRoundingStage.Cashflow));
    }

    private static bool Valid(DateTimeOffset at) => at != default && TradingInstant.IsSupported(at);
    private static MarketDataException InvalidFixing() => new("heat_rate_call_fixing",
        "Supply one visible final fixing per contracted index and interval, with the exact source, units and dates.");
    private static MarketDataException InvalidCorrection() => new("heat_rate_call_correction",
        "A correction needs the prior fixing, a later knowledge cutoff and an explicit correction due instant.");
}
