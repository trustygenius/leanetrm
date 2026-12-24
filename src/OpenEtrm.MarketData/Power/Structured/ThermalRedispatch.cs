using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.Shared.Numerics;
using static OpenEtrm.MarketData.Power.Structured.ThermalTollExtrinsicSolvers;

namespace OpenEtrm.MarketData.Power.Structured;

public enum RedispatchAuthority { Flexible = 1, MustRun, FollowPlan }

/// <summary>Prices per fuel unit. Resale applies only to unused prepaid supply.
/// The imbalance charge is symmetric around the separately nominated quantity.</summary>
public sealed record ThermalRedispatchGas(UnitPrice Purchase, UnitPrice Prepaid, UnitPrice Resale,
    UnitPrice ImbalancePenalty);

/// <summary>Award in MW over the native interval. Prepaid and nominated fuel are interval quantities.
/// A shortfall charge applies only to MWh below the award. FollowPlan fixes commitment and output.</summary>
public sealed record ThermalRedispatchStep(ThermalTollExtrinsicIntervalSpec Grid, Quantity Award,
    UnitPrice DayAhead, UnitPrice RealTime, RedispatchAuthority Authority, UnitPrice ShortfallPenalty,
    Quantity PrepaidFuel, Quantity NominatedFuel);

public sealed record ThermalRedispatchInputs(ThermalTollTerms Terms, ThermalInitialState Initial,
    ImmutableArray<ThermalDispatchInterval> Plan, int DispatchLevels, UnitPrice VariableCost,
    Money StartupCost, Money ShutdownCost, ThermalGasDay GasClock,
    ImmutableDictionary<DateOnly, ThermalRedispatchGas> Gas, ImmutableArray<ThermalRedispatchStep> Steps);

public sealed record ThermalRedispatchLine(DateOnly GasDay, ExactMoney DayAhead, ExactMoney Deviation,
    ExactMoney FuelCost, ExactMoney Resale, ExactMoney Imbalance, ExactMoney Shortfall,
    ExactMoney VariableCost, ExactMoney TransitionCost)
{
    public ExactMoney Net => DayAhead.Add(Deviation).Subtract(FuelCost).Add(Resale)
        .Subtract(Imbalance).Subtract(Shortfall).Subtract(VariableCost).Subtract(TransitionCost);
}

public sealed record ThermalRedispatchPlan(ThermalTollResult Dispatch, ImmutableArray<ThermalRedispatchLine> Lines,
    ExactMoney Net);

public sealed record ThermalRedispatchResult(ThermalRedispatchPlan Supplied, ThermalRedispatchPlan Recommended)
{
    public ExactMoney Benefit => Recommended.Net.Subtract(Supplied.Net);
}

/// <summary>Undiscounted margin on a single set of forecasts available at the opening decision.
/// Re-plan from the retained state on the thermal dispatch ladder. The caller supplies prices
/// known at that boundary. Startup instructions issued before it remain binding.</summary>
public static class ThermalRedispatch
{
    public const string Model = "thermal_redispatch_avoidable_cost_v1";

    private static MarketDataException Invalid(string message) => new("thermal_redispatch_input", message);

    public static ThermalRedispatchResult Optimize(ThermalRedispatchInputs input, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(input);
        var dispatch = ThermalToll.Evaluate(input.Terms, input.Initial, input.Plan);
        var markets = Markets(input);
        var supplied = Price(dispatch, markets);
        var candidate = Solve(input, markets, ct);
        // Keep a feasible incumbent on ties or if its output lies off the discrete ladder.
        return new(supplied, candidate.Net.CompareTo(supplied.Net) > 0 ? candidate : supplied);
    }

    // The shared graph returns binary64 output labels. Its interior ladder has six decimal
    // places. Require the boundary labels to round-trip too, then price in exact units.
    private static ExactDecimal OutputMw(double mw) =>
        ExactDecimal.Parse(mw.ToString("0.######", CultureInfo.InvariantCulture));

    private static void RequireOutput(Quantity q)
    {
        if (OutputMw(DeterministicBinary64.FromExact(q.Amount)) != q.Amount)
            throw Invalid("Dispatch targets must be exactly recoverable at six decimal places in MW.");
    }

    private static ThermalStateGraph Graph(ThermalRedispatchInputs input, CancellationToken ct)
    {
        var terms = input.Terms;
        var plan = input.Plan;
        var grid = ImmutableArray.CreateBuilder<ThermalTollExtrinsicIntervalSpec>(plan.Length);
        if (terms.MaximumOutput.Amount.CompareTo(ExactDecimal.Parse("1000000000")) >= 0)
            throw Invalid("Dispatch output supports up to nine whole and six fractional MW digits.");
        RequireOutput(terms.MinimumOutput);
        RequireOutput(terms.MaximumOutput);
        RequireOutput(terms.StartupMaximumOutput);
        RequireOutput(terms.ShutdownMaximumOutput);
        RequireOutput(input.Initial.PreviousOutput);
        for (int t = 0; t < plan.Length; t++)
        {
            var step = input.Steps[t];
            // Anchor an exact instruction even when its output is between ladder levels.
            var spec = step.Authority == RedispatchAuthority.FollowPlan
                ? step.Grid with { Available = plan[t].Output } : step.Grid;
            RequireOutput(spec.Available);
            grid.Add(spec);
        }
        return BuildStateGraph(terms, input.Initial, grid.MoveToImmutable(), terms.ConsumptionFuel,
            input.DispatchLevels, ct);
    }

    private static ThermalRedispatchPlan Solve(ThermalRedispatchInputs input, Market[] markets, CancellationToken ct)
    {
        var graph = Graph(input, ct);
        var plan = input.Plan;
        // Physical validation requires a stop and a fresh rest before a second notice.
        int? binding = null;
        for (int t = 0; t < plan.Length; t++)
            if (plan[t].StartupInstructionAt < input.Initial.At) binding = t;

        // Backward induction over the same commitment, ramp and binding-notice states as the toll.
        // A null continuation cannot satisfy a later instruction. Award cash is common to all paths.
        var choices = new Transition?[plan.Length][];
        var zero = ExactMoney.Zero(input.VariableCost.Unit.Currency);
        ExactMoney?[] next = [.. Enumerable.Repeat(zero, graph.StateCounts[^1])];
        for (int t = plan.Length - 1; t >= 0; t--)
        {
            ct.ThrowIfCancellationRequested();
            var layer = graph.Transitions[t];
            var best = new ExactMoney?[layer.Length];
            choices[t] = new Transition?[layer.Length];
            var values = new Dictionary<(double Mw, bool Online, bool Started, bool Stopped), ExactMoney>();
            for (int s = 0; s < layer.Length; s++)
            {
                if ((s & 255) == 0) ct.ThrowIfCancellationRequested();
                foreach (var action in layer[s])
                {
                    if (next[action.NextState] is not { } future || !markets[t].Permits(action, plan[t])) continue;
                    if ((t < binding && action.Online) || (t == binding && !action.Started)) continue;
                    var key = (action.OutputMw, action.Online, action.Started, action.Stopped);
                    if (!values.TryGetValue(key, out var cash))
                        values[key] = cash = markets[t].Margin(action);
                    var value = cash.Add(future);
                    if (best[s] is { } prior && value.CompareTo(prior) <= 0) continue;
                    best[s] = value;
                    choices[t][s] = action;
                }
            }
            next = best;
        }

        // State zero has no prior instruction. Only a retained notice can admit an early start.
        int state = 0;
        if (binding.HasValue)
            for (int s = 1; s < next.Length; s++)
                if (next[s] is { } value && (next[state] is not { } current || value.CompareTo(current) > 0))
                    state = s;
        if (next[state] is not { } optimum)
            throw Invalid("No feasible dispatch on this ladder honors all instructions and minimum times.");

        var terms = input.Terms;
        var selected = ImmutableArray.CreateBuilder<ThermalDispatchInterval>(plan.Length);
        for (int t = 0; t < plan.Length; t++)
        {
            var action = choices[t][state]!;
            selected.Add(plan[t] with
            {
                Commitment = action.Online ? ThermalCommitment.Online : ThermalCommitment.Offline,
                Output = new(OutputMw(action.OutputMw), terms.Power.Key),
                StartupInstructionAt = t == binding ? plan[t].StartupInstructionAt :
                    action.Started ? plan[t].Interval.Start - terms.StartupLeadTime : null
            });
            state = action.NextState;
        }
        var result = Price(ThermalToll.Evaluate(terms, input.Initial, selected.MoveToImmutable()), markets);
        if (result.Net.CompareTo(optimum) != 0)
            throw Invalid("The selected margin does not reconcile to the physical dispatch.");
        return result;
    }

    private static ThermalRedispatchPlan Price(ThermalTollResult plan, Market[] markets)
    {
        var lines = plan.Rows.Select((r, t) => markets[t].Line(r.Energy, r.ConsumptionFuel, r.Started, r.Stopped))
            .ToImmutableArray();
        return new(plan, lines, lines.Select(l => l.Net).Aggregate((a, b) => a.Add(b)));
    }

    private sealed record Market(ThermalRedispatchInputs Input, ThermalRedispatchStep Step, DateOnly Day,
        ThermalRedispatchGas Gas, ExactQuantity Awarded)
    {
        public bool Permits(Transition action, ThermalDispatchInterval plan) => Step.Authority switch
        {
            RedispatchAuthority.Flexible => true,
            RedispatchAuthority.MustRun => action.Online,
            RedispatchAuthority.FollowPlan => action.Online == (plan.Commitment == ThermalCommitment.Online)
                && OutputMw(action.OutputMw) == plan.Output.Amount,
            _ => throw Invalid("Select an explicit dispatch authority.")
        };

        public ExactMoney Margin(Transition action)
        {
            var terms = Input.Terms;
            var model = terms.ConsumptionFuel;
            var energy = ExactQuantity.FromQuantity(new(OutputMw(action.OutputMw), terms.Energy.Key))
                .ScaleFraction(terms.IntervalMinutes, 60);
            var burn = ExactQuantity.FromRatio(energy.Scale(model.IncrementalHeatRate.Value).Ratio, terms.Fuel.Key);
            if (action.Online)
                burn = burn.Add(ExactQuantity.FromQuantity(model.NoLoadFuelPerHour).ScaleFraction(terms.IntervalMinutes, 60));
            if (action.Started) burn = burn.Add(ExactQuantity.FromQuantity(model.StartupFuel));
            return Line(energy, burn, action.Started, action.Stopped).Net;
        }

        public ThermalRedispatchLine Line(ExactQuantity energy, ExactQuantity fuel, bool started, bool stopped)
        {
            // Price exact differences in the validated power and fuel units. An unused
            // prepaid unit earns its resale value and never reverses the original purchase.
            ExactMoney Power(SignedRatio mwh, UnitPrice price) => ExactQuantity.FromRatio(mwh, energy.Specification).Times(price);
            ExactMoney Fuel(SignedRatio units, UnitPrice price) => ExactQuantity.FromRatio(units, fuel.Specification).Times(price);

            var deviation = energy.Ratio - Awarded.Ratio;
            var prepaid = ExactQuantity.FromQuantity(Step.PrepaidFuel);
            var purchase = fuel.Ratio - prepaid.Ratio;
            var imbalance = fuel.Ratio - ExactQuantity.FromQuantity(Step.NominatedFuel).Ratio;
            var zero = ExactMoney.Zero(Input.VariableCost.Unit.Currency);
            var fuelCost = prepaid.Times(Gas.Prepaid);
            if (purchase.Numerator.Sign > 0) fuelCost = fuelCost.Add(Fuel(purchase, Gas.Purchase));
            return new(Day, Awarded.Times(Step.DayAhead), Power(deviation, Step.RealTime), fuelCost,
                purchase.Numerator.Sign < 0 ? Fuel(-purchase, Gas.Resale) : zero,
                Fuel(imbalance.Numerator.Sign < 0 ? -imbalance : imbalance, Gas.ImbalancePenalty),
                deviation.Numerator.Sign < 0 ? Power(-deviation, Step.ShortfallPenalty) : zero,
                energy.Times(Input.VariableCost),
                started ? ExactMoney.FromMoney(Input.StartupCost) : stopped ? ExactMoney.FromMoney(Input.ShutdownCost) : zero);
        }
    }

    private static Market[] Markets(ThermalRedispatchInputs input)
    {
        if (input.Steps.IsDefaultOrEmpty || input.Steps.Length != input.Plan.Length ||
            input.GasClock is null || input.Gas is null || input.VariableCost is null ||
            input.StartupCost is null || input.ShutdownCost is null)
            throw Invalid("Supply daily fuel terms, costs and one redispatch step per native interval.");

        var terms = input.Terms;
        var currency = input.VariableCost.Unit.Currency;
        bool PriceFor(UnitPrice price, ReferenceKey unit) =>
            price is not null && price.Unit.Currency == currency && price.Unit.Quantity == unit;
        bool Fuel(Quantity q) => q is not null && q.Specification == terms.Fuel.Key && q.Amount.Sign >= 0;
        if (!PriceFor(input.VariableCost, terms.Energy.Key) || input.VariableCost.Value.Sign < 0 ||
            input.StartupCost.Currency != currency || input.ShutdownCost.Currency != currency ||
            input.StartupCost.Amount.Sign < 0 || input.ShutdownCost.Amount.Sign < 0)
            throw Invalid("Use nonnegative operating, start and stop costs in one currency.");

        var markets = new Market[input.Steps.Length];
        for (var t = 0; t < markets.Length; t++)
        {
            var step = input.Steps[t];
            var row = input.Plan[t];
            if (step?.Grid is null || step.Grid.Interval != row.Interval || step.Grid.Available != row.Available ||
                !Enum.IsDefined(step.Authority) ||
                step.Authority == RedispatchAuthority.MustRun && row.Commitment != ThermalCommitment.Online ||
                step.Award is null || step.Award.Specification != terms.Power.Key || step.Award.Amount.Sign < 0 ||
                !PriceFor(step.DayAhead, terms.Energy.Key) || !PriceFor(step.RealTime, terms.Energy.Key) ||
                !PriceFor(step.ShortfallPenalty, terms.Energy.Key) || step.ShortfallPenalty.Value.Sign < 0)
                throw Invalid($"Match plan, authority, award MW, energy prices and nonnegative shortfall penalty at interval {t}.");

            var day = input.GasClock.FlowDate(row.Interval);
            if (!input.Gas.TryGetValue(day, out var gas) || gas is null ||
                !PriceFor(gas.Purchase, terms.Fuel.Key) || !PriceFor(gas.Prepaid, terms.Fuel.Key) ||
                !PriceFor(gas.Resale, terms.Fuel.Key) || !PriceFor(gas.ImbalancePenalty, terms.Fuel.Key) ||
                gas.ImbalancePenalty.Value.Sign < 0 || !Fuel(step.PrepaidFuel) || !Fuel(step.NominatedFuel))
                throw Invalid($"Supply compatible fuel prices, quantities and nonnegative imbalance charge for {day:yyyy-MM-dd}.");

            var award = ExactQuantity.FromQuantity(new(step.Award.Amount, terms.Energy.Key))
                .ScaleFraction(terms.IntervalMinutes, 60);
            markets[t] = new(input, step, day, gas, award);
        }
        return markets;
    }
}
