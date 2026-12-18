using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;
using static OpenEtrm.MarketData.Power.Structured.ThermalTollExtrinsicSolvers;

namespace OpenEtrm.MarketData.Power.Structured;

/// <summary>A joint power and fuel observation. Parent indexes the previous step, or -1 at the root.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalPriceNode(
    [property: JsonRequired] int Parent,
    [property: JsonRequired] decimal Probability,
    [property: JsonRequired] decimal PowerPerMwh,
    [property: JsonRequired] decimal FuelPerUnit);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalScenarioStep(
    [property: JsonRequired] DateTimeOffset Start,
    [property: JsonRequired] decimal PowerDiscount,
    [property: JsonRequired] decimal FuelDiscount,
    [property: JsonRequired] decimal PowerLossFraction,
    [property: JsonRequired] decimal FuelTransportFraction,
    [property: JsonRequired] decimal FuelAdder,
    [property: JsonRequired] ImmutableArray<ThermalPriceNode> Nodes);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalScenarioInputs(
    [property: JsonRequired] int DispatchLevels,
    [property: JsonRequired] decimal StartupCost,
    [property: JsonRequired] decimal ShutdownCost,
    [property: JsonRequired] ImmutableArray<ThermalScenarioStep> Steps,
    int? RampUpMinutes = null,
    int? RampDownMinutes = null);

public sealed record ThermalScenarioResult(string Model, decimal OperatingPv, decimal IntrinsicPv,
    decimal ExtrinsicPv, decimal ExpectedMwh, decimal ExpectedDeliveredMwh, decimal ExpectedPurchasedFuel,
    decimal ExpectedStarts, decimal ExpectedStops);

/// <summary>Pre-delivery operating value under a supplied tree of conditional pricing probabilities.</summary>
public static class ThermalScenarioToll
{
    public const string Model = "thermal_toll_binding_notice_tree_v1";
    private const long MaxCells = 1_000_000;
    private static MarketDataException Invalid(string reason) => new("thermal_scenario_input", reason);

    public static ThermalScenarioResult Price(ThermalTollTerms terms, ThermalInitialState initial,
        ImmutableArray<ThermalDispatchInterval> plan, ImmutableArray<ThermalTollExtrinsicIntervalSpec> grid,
        string fuelBasis, ExactDecimal variableCostPerMwh, ThermalScenarioInputs inputs, CancellationToken ct = default)
    {
        if (inputs is null || inputs.StartupCost < 0 || inputs.ShutdownCost < 0 ||
            inputs.Steps.IsDefaultOrEmpty || inputs.Steps.Length > 2976 || plan.IsDefaultOrEmpty ||
            grid.IsDefaultOrEmpty || inputs.Steps.Length != plan.Length || grid.Length != plan.Length)
            throw Invalid("Supply nonnegative start and stop costs and one step per native interval, at most 2976.");
        if (inputs.RampUpMinutes is <= 0 || inputs.RampDownMinutes is <= 0)
            throw Invalid("Additional ramp durations must be positive minutes from minimum to maximum or back.");
        ct.ThrowIfCancellationRequested();
        ThermalToll.Evaluate(terms, initial, plan);
        var fuel = fuelBasis switch
        {
            "consumption" => terms.ConsumptionFuel,
            "guaranteed" => terms.GuaranteedFuel,
            _ => throw Invalid("Select guaranteed or consumption fuel.")
        };
        var ticks = TimeSpan.FromMinutes(terms.IntervalMinutes).Ticks;
        if (terms.StartupLeadTime.Ticks % ticks != 0)
            throw Invalid("Binding notice time must be a whole number of dispatch intervals.");
        var lead = (int)Math.Min(plan.Length, terms.StartupLeadTime.Ticks / ticks);
        try
        {
            var means = ValidateTree(inputs.Steps, plan, grid, ct);
            var graph = BuildStateGraph(terms, initial, grid, fuel, inputs.DispatchLevels, ct,
                inputs.RampUpMinutes, inputs.RampDownMinutes);
            var cost = decimal.Parse(variableCostPerMwh.ToString(), CultureInfo.InvariantCulture);
            var value = Optimize(inputs.Steps, graph, inputs, lead, cost, ct);
            var baseline = Optimize(means, graph, inputs, lead, cost, ct);
            return new(Model, value.Pv, baseline.Pv, value.Pv - baseline.Pv, value.Mwh,
                value.Delivered, value.Fuel, value.Starts, value.Stops);
        }
        catch (ArithmeticException ex)
        {
            throw new MarketDataException("thermal_scenario_input", "A scenario amount exceeds the supported decimal range.", ex);
        }
    }

    // The intrinsic benchmark has one node per step with the unconditional forward means.
    private static ImmutableArray<ThermalScenarioStep> ValidateTree(ImmutableArray<ThermalScenarioStep> steps,
        ImmutableArray<ThermalDispatchInterval> plan, ImmutableArray<ThermalTollExtrinsicIntervalSpec> grid, CancellationToken ct)
    {
        var means = ImmutableArray.CreateBuilder<ThermalScenarioStep>(steps.Length);
        decimal[] weights = [1m];
        long nodes = 0;
        for (int t = 0; t < steps.Length; ++t)
        {
            ct.ThrowIfCancellationRequested();
            var step = steps[t];
            if (step is null || grid[t] is null || grid[t].Interval != plan[t].Interval ||
                grid[t].Available != plan[t].Available || step.Start.Offset != TimeSpan.Zero ||
                step.Start != plan[t].Interval.Start || step.Nodes.IsDefaultOrEmpty ||
                (nodes += step.Nodes.Length) > 65536 || step.PowerDiscount <= 0 || step.FuelDiscount <= 0 ||
                step.PowerLossFraction is < 0 or >= 1 || step.FuelTransportFraction is < 0 or > 1)
                throw Invalid("Check native UTC boundaries, capacity, discount factors, losses and the 65536-node limit.");
            var sums = new decimal[weights.Length];
            var next = new decimal[step.Nodes.Length];
            decimal power = 0, fuel = 0;
            for (var i = 0; i < step.Nodes.Length; ++i)
            {
                var node = step.Nodes[i];
                if (node is null || node.Probability is <= 0 or > 1 ||
                    (t == 0 ? node.Parent != -1 : (uint)node.Parent >= weights.Length))
                    throw Invalid("Each node needs a valid parent and positive conditional probability.");
                var parent = t == 0 ? 0 : node.Parent;
                sums[parent] += node.Probability;
                next[i] = weights[parent] * node.Probability;
                if (next[i] == 0) throw Invalid("Path probability is below decimal precision.");
                power += next[i] * node.PowerPerMwh;
                fuel += next[i] * node.FuelPerUnit;
            }
            if (sums.Any(sum => sum != 1))
                throw Invalid("Every parent needs children with conditional probabilities summing to one.");
            means.Add(step with { Nodes = [new(t == 0 ? -1 : 0, 1, power, fuel)] });
            weights = next;
        }
        return means.MoveToImmutable();
    }

    private readonly record struct Value(decimal Pv, decimal Mwh, decimal Delivered, decimal Fuel, decimal Starts, decimal Stops)
    {
        public Value Accumulate(Value row, decimal weight) => new(Pv + row.Pv * weight, Mwh + row.Mwh * weight,
            Delivered + row.Delivered * weight, Fuel + row.Fuel * weight, Starts + row.Starts * weight, Stops + row.Stops * weight);
    }

    private static Value Cash(Transition action, ThermalPriceNode price, ThermalScenarioStep step,
        ThermalScenarioInputs inputs, decimal variableCost)
    {
        var generated = (decimal)action.EnergyMwh;
        var delivered = generated * (1 - step.PowerLossFraction);
        var fuel = (decimal)action.TotalFuel * (1 + step.FuelTransportFraction);
        var pv = (delivered * price.PowerPerMwh - generated * variableCost -
            (action.Started ? inputs.StartupCost : 0) - (action.Stopped ? inputs.ShutdownCost : 0)) * step.PowerDiscount
            - fuel * (price.FuelPerUnit + step.FuelAdder) * step.FuelDiscount;
        return new(pv, generated, delivered, fuel, action.Started ? 1 : 0, action.Stopped ? 1 : 0);
    }

    // Each layer integrates child values only after choosing actions at the observed node.
    // Pending 0 means free, 1 means start now, k > 1 means stay offline and count down.
    private static Value Optimize(ImmutableArray<ThermalScenarioStep> steps, ThermalStateGraph graph,
        ThermalScenarioInputs inputs, int lead, decimal variableCost, CancellationToken ct)
    {
        long work = 0;
        Value?[,,]? next = null;
        for (int t = steps.Length - 1; t >= 0; --t)
        {
            ct.ThrowIfCancellationRequested();
            var step = steps[t];
            var parents = t == 0 ? 1 : steps[t - 1].Nodes.Length;
            work += (long)step.Nodes.Length * graph.StateCounts[t] * (lead + 1);
            if (work > MaxCells)
                throw Invalid("Reduce the horizon, branch count, dispatch levels or notice length.");
            var layer = new Value?[parents, graph.StateCounts[t], lead + 1];
            for (var i = 0; i < step.Nodes.Length; ++i)
            {
                var node = step.Nodes[i];
                var parent = t == 0 ? 0 : node.Parent;
                for (var s = 0; s < graph.StateCounts[t]; ++s)
                {
                    if ((s & 255) == 0) ct.ThrowIfCancellationRequested();
                    Value? free = null, due = null;
                    foreach (var action in graph.Transitions[t][s])
                    {
                        var cash = Cash(action, node, step, inputs, variableCost);
                        Value? future = next is null ? default(Value) : next[i, action.NextState, 0];
                        if (future.HasValue)
                        {
                            var value = cash.Accumulate(future.Value, 1);
                            if (action.Started && lead > 0) Improve(ref due, value);
                            else Improve(ref free, value);
                        }
                        // A notice consumes this offline interval. The physical graph checks that the
                        // later start follows both the minimum downtime and the entire notice period.
                        if (lead == 0 || next is null || action.Online) continue;
                        if (next[i, action.NextState, lead] is { } issued)
                            Improve(ref free, cash.Accumulate(issued, 1));
                        // With zero downtime a stop may also issue notice, but a previously
                        // issued notice must have started while offline.
                        if (action.Stopped) continue;
                        for (var k = 2; k <= lead; ++k)
                            Add(ref layer[parent, s, k], next[i, action.NextState, k - 1], node.Probability);
                    }
                    Add(ref layer[parent, s, 0], free, node.Probability);
                    if (lead > 0) Add(ref layer[parent, s, 1], due, node.Probability);
                }
            }
            next = layer;
        }
        return next![0, 0, 0] ?? throw Invalid("No feasible schedule without outstanding startup instructions at inception.");
    }

    private static void Improve(ref Value? best, Value candidate)
    {
        if (best is null || candidate.Pv > best.Value.Pv) best = candidate;
    }

    // Feasibility depends on the shared physical grid, never on market prices.
    private static void Add(ref Value? sum, Value? current, decimal probability)
    {
        if (current is { } row) sum = sum.GetValueOrDefault().Accumulate(row, probability);
    }
}
