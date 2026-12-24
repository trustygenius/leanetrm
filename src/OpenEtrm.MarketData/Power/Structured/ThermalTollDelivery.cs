using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Power.Structured;

public enum TollFuelRule { Guaranteed = 1, Metered }
public enum TollOutput { Open = 1, Estimated, Actual, Missing }
public enum TollOutageCause { OwnerForced = 1, Planned, FuelSupply, Dispatch, Unspecified }

public sealed record TollParty(Guid Trade, Guid Book, Guid Entity, ReferenceKey Location,
    DateTimeOffset From, DateTimeOffset To, ExactDecimal Share);
public sealed record TollPair(TollParty Holder, TollParty Position, ThermalTollPerspective Perspective,
    string OperatorResource, Guid SettlementNode, Guid DeskProfile, ReferenceKey FuelPoint,
    bool SignedMeter, bool OverlappingClaim);
public sealed record TollDeliveryTerms(TollPair Pair, TollFuelRule FuelRule, Quantity Contracted, UnitPrice VariableCost,
    ThermalTollMonthlyCapacityFee Fee, UnitPrice? CreditRate, PaymentRule GenerationPayment);

// The caller supplies native generation lines, including the empty cells of the open grid,
// at one certified cutoff. Each revision identifies the retained inputs of that line.
public sealed record TollRevision(Guid Source, int Revision, DateTimeOffset KnownAt);
public sealed record TollOutage(TollRevision Evidence, TollOutageCause Cause, ExactDecimal? OwnerAvailableMw);
public sealed record TollDetermination(DateOnly OperatingDay, int Sequence, string Digest);
public sealed record TollPowerSlot(DeliveryInterval Interval, TollRevision Evidence,
    ExactDecimal? InstructionMw, ExactDecimal? AvailableMw, ExactDecimal? ExpectedMw, TollOutput State,
    ExactDecimal? MeterMwh, ExactUnitPrice? RealTime, ExactUnitPrice? Forward, string? Gap,
    ImmutableArray<TollOutage> Outages);
public sealed record TollPowerHour(DeliveryInterval Interval, TollRevision Evidence, ExactDecimal? AwardMw,
    ExactUnitPrice? DayAhead, ImmutableArray<TollPowerSlot> Slots, QuantityCell? Burn, Money? StartCharge,
    TollDetermination? Determination);

// One selected whole-day supply head per obligation. A purchase contributes its own
// cash and receipt. Confirmation, schedule and allocation are comparisons only.
public sealed record TollPurchase(Guid Trade, ExactQuantity Quantity, ExactUnitPrice? Price);
public sealed record TollSupply(Guid Obligation, DateTimeOffset EffectiveAt, TollRevision Evidence,
    ExactQuantity? Confirmed, ExactQuantity? Scheduled, ExactQuantity? Allocated, TollPurchase? Purchase);
public sealed record TollCommitment(ReferenceKey Resource, ReferenceKey Point, DateOnly GasDay,
    DateTimeOffset From, DateTimeOffset To, DateTimeOffset EffectiveAt,
    DateTimeOffset Cutoff, QuantityFactor HeatRate, ExactQuantity ImpliedFuel, ImmutableArray<Guid> Obligations);
public sealed record TollGasInput(DateOnly Day, ReferenceKey Point, TollRevision Evidence, ExactUnitPrice? Price,
    ImmutableArray<TollSupply> Supply, TollCommitment? Commitment);
public sealed record TollDeliveryInput(TollDeliveryTerms Terms, ThermalTollResult Plan, DateTimeOffset At,
    DateTimeOffset Cutoff, ThermalGasDay GasClock, ImmutableArray<TollPowerHour> Hours, ImmutableArray<TollGasInput> Gas);

public sealed record TollSlotResult(TollPowerSlot Input, ExactQuantity? Output, ExactQuantity ForwardEnergy,
    ExactMoney? ForwardRevenue, ExactQuantity? Deviation, ExactMoney? DeviationAmount, ExactMoney? Replacement,
    TollOutage? Assessment, ExactQuantity CreditEnergy, string? Gap);
public sealed record TollHourResult(TollPowerHour Input, DateOnly GasDay, ImmutableArray<TollSlotResult> Slots,
    ExactQuantity? Output, ExactQuantity ForwardEnergy, ExactMoney? ForwardRevenue, ExactQuantity? Deviation,
    ExactMoney? DayAhead, ExactMoney? Generation, ExactMoney? Replacement, ExactMoney? VariableCost,
    ExactQuantity? PlanningFuel, ExactQuantity? ContractFuel, ExactQuantity? Burn, ExactQuantity? HolderFuel,
    ExactQuantity? OwnerFuel, string? FuelGap, bool GenerationDue)
{
    public bool Estimated => Slots.Any(s => s.Input.State == TollOutput.Estimated);
    public string? DayAheadGap => DayAhead is not null ? null : Input.AwardMw is null ? "no_award" : "day_ahead_price";
    public bool Closed => OwnerFuel is not null;
    public ExactQuantity? Variance => Closed ? ExactQuantity.FromRatio(Burn!.Ratio - ContractFuel!.Ratio, Burn.Specification) : null;
    public SignedRatio? ActualHeatRate => Closed && !Output!.Ratio.IsZero
        ? new(Burn!.NumeratorValue * Output.DenominatorValue, Burn.DenominatorValue * Output.NumeratorValue) : null;
}

public sealed record TollGasResult(TollGasInput Input, ExactQuantity? Required, ExactQuantity Confirmed,
    ExactQuantity? Scheduled, ExactQuantity? Allocated, bool Matched, ExactQuantity? OpenFuel, ExactQuantity? PipelineCut,
    ExactQuantity? Change, ExactQuantity? ScheduledBalance, ExactQuantity? ProvisionalBalance,
    ExactQuantity? BurnLessAllocation, ExactMoney? FuelInKind, ExactMoney? Receipt, ExactMoney? PurchaseCash, string? Gap)
{
    public ExactMoney? PurchaseValue => PurchaseCash is null ? null : Receipt?.Add(PurchaseCash);
}

public sealed record TollMonthFee(DateOnly Month, DateTimeOffset PaymentAt, ExactMoney Charge, ExactMoney Credit, bool Closed)
{
    public ExactMoney NetFee => ExactMoney.Zero(Charge.Currency).Subtract(Charge).Subtract(Credit);
}

// Undiscounted reconciliation only. Cash is the projection before payment, never a determination.
public sealed record TollDeliveryReport(TollDeliveryInput Input, ImmutableArray<TollHourResult> Hours,
    ImmutableArray<TollGasResult> Gas, ImmutableArray<TollMonthFee> Fees, ExactMoney? Generation,
    ExactMoney? PlantMargin, ExactMoney? TollCash, ExactMoney? Toll, ExactMoney? Combined, ExactMoney? Cash);

public static class ThermalTollDelivery
{
    private static readonly ExactDecimal One = ExactDecimal.Parse("1");
    private static MarketDataException Invalid(string message) => new("thermal_toll_delivery", message);

    private static ExactMoney? Total(IEnumerable<ExactMoney?> amounts, ReferenceKey currency)
    {
        var sum = ExactMoney.Zero(currency);
        foreach (var amount in amounts)
        {
            if (amount is null) return null;
            sum = sum.Add(amount);
        }
        return sum;
    }

    private static ExactQuantity? Sum(IEnumerable<ExactQuantity?> quantities, ReferenceKey unit)
    {
        var sum = new ExactQuantity(0, 1, unit);
        foreach (var quantity in quantities)
        {
            if (quantity is null) return null;
            sum = sum.Add(quantity);
        }
        return sum;
    }

    public static TollDeliveryReport Calculate(TollDeliveryInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Validate(input);
        var currency = input.Terms.VariableCost.Unit.Currency;
        var zero = ExactMoney.Zero(currency);
        var hours = input.Hours.Select((hour, index) => CalculateHour(input, hour, index)).ToImmutableArray();
        var days = hours.GroupBy(h => h.GasDay).ToArray();
        if (input.Gas.IsDefault || input.Gas.Length != days.Length || input.Gas.DistinctBy(g => g.Day).Count() != days.Length)
            throw Invalid("Supply one gas input per participating flow day.");
        var markets = input.Gas.ToDictionary(g => g.Day);
        var gas = days.Select(day => markets.TryGetValue(day.Key, out var market)
            ? Reconcile(input, market, day.ToArray()) : throw Invalid("Match fuel prices to the gas flow dates.")).ToImmutableArray();
        var fees = hours.GroupBy(h => Month(h.Input.Interval)).Select(group => Fee(input, group)).ToImmutableArray();

        var generation = Total(hours.Where(h => !h.GenerationDue).Select(h => h.Generation), currency);
        var costs = Total(hours.Select(h => h.VariableCost?.Add(h.Input.StartCharge is { } start
            ? ExactMoney.FromMoney(start) : zero)), currency);
        var netFee = Total(fees.Select(f => f.NetFee), currency)!;
        var tollCash = costs is null ? null : zero.Subtract(costs).Subtract(netFee);
        var operating = costs is null ? null : Total(hours.Select(h => h.ForwardRevenue)
            .Concat(gas.Select(g => g.FuelInKind)), currency)?.Subtract(costs);
        var toll = operating?.Subtract(netFee);
        var margin = generation is null ? null : operating?.Add(generation);
        var combined = Total([generation, toll, .. gas.Select(g => g.PurchaseValue)], currency);
        var cash = Total([tollCash, .. hours.Select(h => h.Generation), .. gas.Select(g => g.PurchaseCash)], currency);
        return new(input, hours, gas, fees, generation, margin, tollCash, toll, combined, cash);
    }

    private static void Validate(TollDeliveryInput input)
    {
        var terms = input.Terms;
        var pair = terms.Pair;
        var holder = pair.Holder;
        var position = pair.Position;
        var plant = input.Plan.Terms;
        ThermalToll.ValidateTerms(plant);
        Money.RequireKey(holder.Location);
        Money.RequireKey(position.Location);
        Money.RequireKey(pair.FuelPoint);
        if (pair.Perspective != ThermalTollPerspective.Holder || pair.SignedMeter || pair.OverlappingClaim ||
            holder.Share != One || position.Share != One || holder.Trade == Guid.Empty || position.Trade == Guid.Empty ||
            holder.Trade == position.Trade || holder.Entity == Guid.Empty || holder.Entity != position.Entity ||
            holder.Book == Guid.Empty || holder.Book != position.Book || position.From > holder.From || position.To < holder.To ||
            holder.Location.Revision.CatalogId != plant.Power.Key.Revision.CatalogId ||
            holder.Location.Code != plant.Resource.Asset.Code || pair.DeskProfile == Guid.Empty ||
            holder.Location.Revision.CatalogId != position.Location.Revision.CatalogId || holder.Location.Code != position.Location.Code ||
            pair.SettlementNode == Guid.Empty || string.IsNullOrWhiteSpace(pair.OperatorResource))
            throw Invalid("Link one entire holder and one covering nonnegative generation position on the same book, entity and site.");
        if (terms.Contracted.Specification != plant.Power.Key || terms.Contracted.Amount.Sign <= 0 ||
            terms.Contracted.Amount.CompareTo(plant.MaximumOutput.Amount) > 0)
            throw Invalid("Supply the contracted capacity in MW within the plant rating.");
        if (!Enum.IsDefined(terms.FuelRule) || !plant.GuaranteedFuel.NoLoadFuelPerHour.Amount.IsZero ||
            !plant.GuaranteedFuel.StartupFuel.Amount.IsZero || terms.VariableCost.Unit.Quantity != plant.Energy.Key ||
            terms.VariableCost.Value.Sign < 0 || terms.CreditRate is { } rate && (rate.Value.Sign < 0 ||
                rate.Unit.Quantity != plant.Energy.Key || rate.Unit.Currency != terms.VariableCost.Unit.Currency))
            throw Invalid("Select a flat contractual fuel rate, a fuel allocation rule and nonnegative cost and credit terms.");
        if (!TradingInstant.IsSupported(input.At) || !TradingInstant.IsSupported(input.Cutoff) ||
            !TradingInstant.IsSupported(holder.From) || !TradingInstant.IsSupported(holder.To) ||
            !TradingInstant.IsSupported(position.From) || !TradingInstant.IsSupported(position.To) ||
            plant.OperatingClock.Id != "America/New_York" || input.Hours.IsDefaultOrEmpty || input.Plan.Rows.IsDefaultOrEmpty ||
            input.Hours.Length * (60 / plant.IntervalMinutes) != input.Plan.Rows.Length ||
            holder.From != input.Hours[0].Interval.Start || holder.To != input.Hours[^1].Interval.End)
            throw Invalid("Supply a complete hourly PJM term, the evaluated plan, valuation instant and knowledge cutoff.");
    }

    private static void Evidence(TollRevision revision, DateTimeOffset cutoff)
    {
        if (revision.Source == Guid.Empty || revision.Revision < 1 || !TradingInstant.IsSupported(revision.KnownAt) ||
            revision.KnownAt > cutoff)
            throw Invalid("Use identifiable source revisions visible at the common cutoff.");
    }

    private static DateOnly Month(DeliveryInterval interval) => new(interval.OperatingDate.Year, interval.OperatingDate.Month, 1);

    private static TollHourResult CalculateHour(TollDeliveryInput input, TollPowerHour hour, int index)
    {
        var plant = input.Plan.Terms;
        var energy = plant.Energy.Key;
        var fuel = plant.Fuel.Key;
        var currency = input.Terms.VariableCost.Unit.Currency;
        var zero = ExactMoney.Zero(currency);
        var interval = hour.Interval;
        var start = input.Terms.Pair.Holder.From.AddHours(index);
        var step = plant.IntervalMinutes;
        var first = index * (60 / step);
        Evidence(hour.Evidence, input.Cutoff);
        if (interval != (input.Plan.Rows[first].Interval with { End = start.AddHours(1) }) ||
            interval.Start != start || interval.Minute != 0 || !PowerHours.IsCell(plant.OperatingClock, start, TimeSpan.FromHours(1)) ||
            hour.Slots.IsDefault || hour.Slots.Length != 12 || hour.AwardMw?.Sign < 0 ||
            hour.StartCharge is { } charge && (charge.Currency != currency || charge.Amount.Sign < 0) ||
            hour.Determination is { } receipt && (receipt.OperatingDay != interval.OperatingDate || receipt.Sequence < 1 ||
                string.IsNullOrWhiteSpace(receipt.Digest)))
            throw Invalid("Match each hourly award and receipt to a complete native plan hour.");
        var lines = ImmutableArray.CreateBuilder<TollSlotResult>(12);
        for (var i = 0; i < 12; i++)
        {
            var slot = hour.Slots[i];
            var plan = input.Plan.Rows[first + i * 5 / step];
            var expected = interval with { Start = start.AddMinutes(i * 5), End = start.AddMinutes((i + 1) * 5), Minute = i * 5 };
            if (slot.Interval != expected || plan.Interval.Start > expected.Start || plan.Interval.End < expected.End ||
                plan.Interval.End - plan.Interval.Start != TimeSpan.FromMinutes(step))
                throw Invalid("Supply one ordered reading per five-minute UTC span within its native plan row.");
            lines.Add(CalculateSlot(input, hour.AwardMw, plan.Output.Amount, slot));
        }
        var slots = lines.MoveToImmutable();
        var output = Sum(slots.Select(s => s.Output), energy);
        var forward = Sum(slots.Select(s => s.ForwardEnergy), energy)!;
        var deviation = Sum(slots.Select(s => s.Deviation), energy);
        var dayAhead = hour.AwardMw is { } award
            ? hour.DayAhead is { } price ? ExactQuantity.FromQuantity(new(award, energy)).Times(price) : null
            : slots.Any(s => s.Gap == "no_award") ? null : zero;
        var generation = dayAhead is null ? null : Total(slots.Select(s => s.DeviationAmount), currency)?.Add(dayAhead);
        var month = Month(interval);
        var due = PaymentDatePolicy.Start(input.Terms.GenerationPayment.Generate(month, month.AddMonths(1)).Date);
        if (due < interval.End) throw Invalid("Generation payment precedes the end of delivery.");

        ExactQuantity? burn = null;
        if (hour.Burn is { } meter && interval.End <= input.At)
        {
            Evidence(new(meter.ContextId, meter.Revision, meter.KnownAt), input.Cutoff);
            if (meter.Start != start || meter.End != interval.End || meter.Value.Sign < 0)
                throw Invalid("Match nonnegative hourly measured burn to the generating hour.");
            burn = ExactQuantity.FromQuantity(new(meter.Value, fuel));
        }
        var planning = output is null ? null : ExactQuantity.FromRatio(
            output.Scale(plant.GuaranteedFuel.IncrementalHeatRate.Value).Ratio, fuel);
        var unawarded = slots.Any(s => s.Gap == "no_award");
        var actual = slots.All(s => s.Input.State == TollOutput.Actual) && output is not null;
        var contract = actual ? planning : null;
        var metered = input.Terms.FuelRule == TollFuelRule.Metered;
        var holder = unawarded ? null : actual && metered ? burn : planning;
        var owner = actual && burn is not null && holder is not null
            ? ExactQuantity.FromRatio(burn.Ratio - holder.Ratio, fuel) : null;
        var fuelGap = unawarded ? "no_award" : actual && metered && burn is null ? "burn_missing" : null;
        return new(hour, input.GasClock.FlowDate(interval), slots, output, forward,
            Total(slots.Select(s => s.ForwardRevenue), currency), deviation, dayAhead, generation,
            Total(slots.Select(s => s.Replacement), currency), unawarded ? null : output?.Times(input.Terms.VariableCost),
            planning, contract, burn, holder, owner, fuelGap, PaymentDatePolicy.IsDue(due, input.At));
    }

    private static TollSlotResult CalculateSlot(TollDeliveryInput input, ExactDecimal? award,
        ExactDecimal planned, TollPowerSlot slot)
    {
        Evidence(slot.Evidence, input.Cutoff);
        var ended = slot.Interval.End <= input.At;
        var available = slot.AvailableMw;
        var instruction = slot.InstructionMw;
        var energy = input.Plan.Terms.Energy.Key;
        var zero = ExactMoney.Zero(input.Terms.VariableCost.Unit.Currency);
        ExactQuantity Mwh(ExactDecimal mw) => ExactQuantity.FromQuantity(new(mw, energy)).ScaleFraction(1, 12);
        ExactDecimal Cap(ExactDecimal mw) => available is { } v && v.CompareTo(mw) < 0 ? v : mw;
        var expected = Cap(instruction ?? award ?? default);
        if (instruction?.Sign < 0 || available?.Sign < 0 || !Enum.IsDefined(slot.State) ||
            ended == (slot.State == TollOutput.Open) || slot.ExpectedMw is { } supplied && supplied != expected ||
            ended && (slot.State == TollOutput.Actual) != slot.MeterMwh.HasValue ||
            slot.State == TollOutput.Missing && string.IsNullOrWhiteSpace(slot.Gap))
            throw Invalid("Match the expected MW, reading state and named gaps to the native generation line.");

        // The open unawarded plan can be sold only until an instruction takes control.
        var gap = award is null && (ended || instruction.HasValue) ? "no_award" : slot.Gap;
        var headroom = !ended && instruction is null && Cap(planned).CompareTo(expected) > 0
            ? Cap(planned) - expected : default;
        var forward = Mwh(headroom);
        var projection = headroom.IsZero ? zero : slot.Forward is { } mark ? forward.Times(mark) : null;
        var reading = ended ? slot.MeterMwh : null;
        if (reading?.Sign < 0) gap ??= "reading_out_of_range";
        ExactQuantity? q = slot.State switch
        {
            TollOutput.Missing => null,
            TollOutput.Actual => reading is { Sign: >= 0 } value ? ExactQuantity.FromQuantity(new(value, energy)) : null,
            _ => Mwh(expected)
        };
        var output = q?.Add(forward);
        var deviation = q is null || gap == "no_award" ? null :
            ExactQuantity.FromRatio(q.Ratio - Mwh(award ?? default).Ratio, energy);
        ExactMoney? amount = null, replacement = null;
        if (deviation is not null)
        {
            if (award is null || !ended && deviation.Ratio.IsZero)
                amount = replacement = zero;
            else if (slot.RealTime is { } price)
            {
                amount = deviation.Times(price);
                replacement = deviation.NumeratorValue.Sign < 0 ? zero.Subtract(amount) : zero;
            }
            else gap ??= ended ? "real_time_price" : "no_real_time_mark";
        }
        var assessment = Assessment(slot.Outages, input.Cutoff);
        var lost = default(ExactDecimal);
        if (ended && available is { } limit && assessment is { Cause: TollOutageCause.OwnerForced, OwnerAvailableMw: { } owner })
        {
            var capacity = input.Terms.Contracted.Amount;
            var remaining = limit.CompareTo(owner) > 0 ? limit : owner;
            if (remaining.CompareTo(capacity) < 0) lost = capacity - remaining;
        }
        // A gap on the toll's own forward does not invalidate a priced generation line.
        return new(slot, output, forward, projection, deviation, gap is null ? amount : null,
            replacement, assessment, Mwh(lost), gap ?? (projection is null ? "no_power_forward" : null));
    }

    private static TollOutage? Assessment(ImmutableArray<TollOutage> history, DateTimeOffset cutoff)
    {
        if (history.IsDefault) throw Invalid("Supply the owner outage history, including withdrawals.");
        TollOutage? selected = null;
        foreach (var row in history.Where(r => r.Evidence.KnownAt <= cutoff).OrderBy(r => r.Evidence.Revision))
        {
            Evidence(row.Evidence, cutoff);
            if (!Enum.IsDefined(row.Cause) || row.OwnerAvailableMw?.Sign < 0 || selected is not null &&
                (selected.Evidence.Revision == row.Evidence.Revision || selected.Evidence.KnownAt > row.Evidence.KnownAt))
                throw Invalid("Supply one consolidated owner capacity per slot and revision in knowledge order.");
            selected = row;
        }
        return selected;
    }

    private static TollMonthFee Fee(TollDeliveryInput input, IGrouping<DateOnly, TollHourResult> month)
    {
        var currency = input.Terms.VariableCost.Unit.Currency;
        var payment = input.Terms.Fee.Payments([month.First().Input.Interval], currency).Single();
        var charge = ExactMoney.FromMoney(input.Terms.Fee.Amount);
        var lost = Sum(month.SelectMany(h => h.Slots).Select(s => s.CreditEnergy), input.Plan.Terms.Energy.Key)!;
        var credit = input.Terms.CreditRate is { } rate ? lost.Times(rate) : ExactMoney.Zero(currency);
        if (credit.CompareTo(charge) > 0) credit = charge;
        return new(month.Key, payment.PaymentAt, charge.Scale(payment.Coefficient), credit,
            month.Last().Input.Interval.End <= input.At);
    }

    private static TollGasResult Reconcile(TollDeliveryInput input, TollGasInput gas, TollHourResult[] hours)
    {
        Evidence(gas.Evidence, input.Cutoff);
        var plant = input.Plan.Terms;
        var fuel = plant.Fuel.Key;
        var currency = input.Terms.VariableCost.Unit.Currency;
        var zero = ExactMoney.Zero(currency);
        var supply = gas.Supply;
        if (gas.Point != input.Terms.Pair.FuelPoint || supply.IsDefault ||
            supply.DistinctBy(s => s.Obligation).Count() != supply.Length)
            throw Invalid("Bind each obligation once at the holder's fuel point and flow date.");
        bool InvalidFuel(ExactQuantity? q) => q is not null && (q.Specification != fuel || q.NumeratorValue.Sign < 0);
        foreach (var row in supply)
        {
            Evidence(row.Evidence, input.Cutoff);
            if (row.Obligation == Guid.Empty || !TradingInstant.IsSupported(row.EffectiveAt) || row.EffectiveAt > input.At ||
                InvalidFuel(row.Confirmed) || InvalidFuel(row.Scheduled) || InvalidFuel(row.Allocated) ||
                InvalidFuel(row.Purchase?.Quantity) || row.Scheduled is { } s &&
                (row.Confirmed is null || s.Ratio.CompareTo(row.Confirmed.Ratio) > 0))
                throw Invalid("Use effective nonnegative quantities and a covering confirmation for each schedule.");
        }
        var required = Sum(hours.Select(h => h.HolderFuel), fuel);
        var confirmedRows = supply.Where(s => s.Confirmed is not null).ToArray();
        var confirmed = Sum(confirmedRows.Select(s => s.Confirmed), fuel)!;
        var scheduled = confirmedRows.Length == 0 ? null : Sum(confirmedRows.Select(s => s.Scheduled), fuel);
        var allocated = supply.Any(s => s.Allocated is not null)
            ? Sum(supply.Where(s => s.Confirmed is not null || s.Allocated is not null).Select(s => s.Allocated), fuel) : null;
        ExactQuantity? Difference(ExactQuantity? left, ExactQuantity? right) => left is null || right is null
            ? null : ExactQuantity.FromRatio(left.Ratio - right.Ratio, fuel);
        var from = hours[0].Input.Interval.Start;
        var to = hours[^1].Input.Interval.End;
        var comparison = gas.Commitment;
        var matched = comparison is not null && comparison.From == from && comparison.To == to &&
            comparison.Resource == input.Terms.Pair.Position.Location && comparison.Point == gas.Point &&
            comparison.GasDay == gas.Day &&
            comparison.EffectiveAt == input.At && comparison.Cutoff == input.Cutoff &&
            comparison.HeatRate == plant.GuaranteedFuel.IncrementalHeatRate && !InvalidFuel(comparison.ImpliedFuel) &&
            !comparison.Obligations.IsDefault && comparison.Obligations.Length == supply.Length &&
            comparison.Obligations.ToHashSet().SetEquals(supply.Select(s => s.Obligation));
        var implied = matched ? comparison!.ImpliedFuel : null;
        var cut = Difference(confirmed, scheduled);
        // Test both edges in the published flow clock, including short and long gas days.
        var whole = hours.Length >= 23 && input.GasClock.FlowDate(hours[0].Input.Interval with
            { Start = from.AddHours(-1), End = from }) != gas.Day &&
            input.GasClock.FlowDate(hours[^1].Input.Interval with
            { Start = to, End = to.AddHours(1) }) != gas.Day;
        var imbalance = whole ? Difference(Sum(hours.Select(h => h.Burn), fuel), allocated) : null;

        var purchases = supply.Select(s => s.Purchase).OfType<TollPurchase>().ToArray();
        var identified = purchases.All(p => p.Trade != Guid.Empty) && purchases.DistinctBy(p => p.Trade).Count() == purchases.Length;
        var received = Sum(purchases.Select(p => p.Quantity), fuel)!;
        ExactMoney? Mark(ExactQuantity? volume) => volume is null ? null :
            volume.Ratio.IsZero ? zero : gas.Price is { } price ? volume.Times(price) : null;
        var cost = Mark(required);
        var receipt = identified ? Mark(received) : null;
        var invoice = Total(purchases.Select(p => p.Price is { } price ? zero.Subtract(p.Quantity.Times(price)) : null), currency);
        var gap = !identified ? "purchase_receipt" : invoice is null ? "purchase_price" :
            receipt is null || required is not null && cost is null ? "gas_price" : null;
        return new(gas, required, confirmed, scheduled, allocated, matched, Difference(implied, confirmed), cut,
            Difference(required, implied), Difference(required, scheduled),
            scheduled is null ? Difference(required, confirmed) : null, imbalance,
            cost is null ? null : zero.Subtract(cost), receipt, identified ? invoice : null, gap);
    }
}
