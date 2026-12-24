using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Power.Structured;

/// <summary>
/// Resolved per-interval market inputs for one extrinsic thermal tolling valuation under a single scenario.
/// Constructed purely from PricingInputs (forwards, volatilities, discounts) and bound correlation marks.
/// </summary>
internal sealed record ThermalTollResolvedIntervalInputs(
    ThermalTollExtrinsicIntervalSpec Spec,
    DateOnly DeliveryMonth,
    double YearsToStart,
    ExactDecimal ForwardPowerPrice,
    ExactDecimal ForwardFuelPrice,
    ExactDecimal VariableCostPerMwh,
    LatticeDecimal PowerVolatility,
    LatticeDecimal FuelVolatility,
    LatticeDecimal PowerFuelCorrelation,
    LatticeDecimal PowerDiscountFactor,
    LatticeDecimal FuelDiscountFactor);

internal sealed record ThermalTollSolverOutput(
    ExactDecimal OperatingPresentValue,
    ExactDecimal IntrinsicOperatingPresentValue,
    ExactDecimal SuppliedPlanOperatingPresentValue,
    ExactDecimal ExpectedTotalEnergyMwh,
    ExactDecimal ExpectedTotalFuel,
    ExactDecimal ExpectedTotalStarts,
    ImmutableArray<ThermalTollExpectedInterval> ExpectedIntervals,
    ThermalTollExtrinsicWork Work,
    Func<ExactDecimal> PerfectForesightOperatingPv);

/// <summary>
/// Operating values excluding access fees. The benchmark re-optimizes with full path knowledge
/// on the same physical graph and market paths. It never participates in pricing or risk.
/// </summary>
public sealed record ThermalTollBenchmark(string Model, ExactMoney PolicyOperatingPv,
    ExactMoney PerfectForesightOperatingPv)
{
    public static ThermalTollBenchmark Evaluate(ThermalTollExtrinsicInstrument instrument, CurveBuild build,
        ISideDiscounting discounting, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(build);
        ArgumentNullException.ThrowIfNull(discounting);
        ct.ThrowIfCancellationRequested();
        var setup = new ValuationSetup(ValuationMeasure.PresentValue,
            ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, discounting);
        var declaration = instrument.Declare(new UnitValuationContext(build.Snapshot, setup));
        build.Pricing.RequireInputs([declaration]);
        var context = new UnitValuationContext(build.Snapshot, setup, build.Pricing, declaration, ct).SideContext();
        instrument.RequireBeforeValuation(context);
        var result = instrument.ExtrinsicSide.SolveOperating(context, includeDetail: false);
        ExactMoney Amount(ExactDecimal value) => ExactMoney.FromMoney(new Money(value, instrument.Currency));
        return new(instrument.Policy.Model, Amount(result.OperatingPresentValue), Amount(result.PerfectForesightOperatingPv()));
    }
}

/// <summary>
/// Deterministic numerical solvers for D512 Increment 8 Slice 8C (D577):
/// 1) 1-Factor Forward-Calibrated Arithmetic OU Spark-Spread Trinomial Lattice DP (thermal_toll_1f_spark_lattice_dp_v1)
/// 2) 2-Factor Correlated Power + Fuel Recombining Lattice DP with Fréchet-Hoeffding 3x3 Coupling (thermal_toll_2f_lattice_dp_v1)
/// 3) 2-Factor Correlated Power + Fuel Deterministic-Seed Antithetic LSMC (thermal_toll_2f_lsmc_v1)
/// </summary>
internal static class ThermalTollExtrinsicSolvers
{
    public const int MaximumPhysicalStates = 250_000;
    public const long MaximumDpEvaluations = 80_000_000;
    private const double TicksPerYearDouble = 365.0 * TimeSpan.TicksPerDay;
    private const double MaxLogArg = 48.0;
    private const double RidgeLambda = 1e-10;
    private const int OneFactorLeadNodesSingle = 512;
    private const int OneFactorLeadNodesMulti = 64;
    private const int OneFactorTargetEpochs = 96;
    private const int TwoFactorLeadNodesSingle = 96;
    private const int TwoFactorLeadNodesMedium = 12;
    private const int TwoFactorLeadNodesMulti = 10;
    private const int TwoFactorTargetEpochs = 8;

    private static readonly (double[] Nodes, double[] Weights) LeadQuad1FSingle = BuildNormalMidpointQuadrature(OneFactorLeadNodesSingle, 5.5);
    private static readonly (double[] Nodes, double[] Weights) LeadQuad1FMulti = BuildNormalMidpointQuadrature(OneFactorLeadNodesMulti, 5.2);
    private static readonly (double[] Nodes, double[] Weights) LeadQuad2FSingle = BuildNormalMidpointQuadrature(TwoFactorLeadNodesSingle, 5.0);
    private static readonly (double[] Nodes, double[] Weights) LeadQuad2FMedium = BuildNormalMidpointQuadrature(TwoFactorLeadNodesMedium, 4.4);
    private static readonly (double[] Nodes, double[] Weights) LeadQuad2FMulti = BuildNormalMidpointQuadrature(TwoFactorLeadNodesMulti, 4.2);

    internal readonly record struct StateKey(bool Online, int Timer, int OutputIdx, int StartsUsed, bool InitialRun,
        int Pending = 0);

    internal sealed record Transition(
        int NextState,
        bool Online,
        bool Started,
        bool Stopped,
        double OutputMw,
        double EnergyMwh,
        double IncrementalFuel,
        double NoLoadFuel,
        double StartupFuel,
        double TotalFuel);

    internal sealed record ThermalStateGraph(
        int Intervals,
        int NoticeSteps,
        double[] RequiredOpeningGapYears,
        int DispatchLevels,
        int PeakStates,
        int TotalStates,
        int[] StateCounts,
        Transition[][][] Transitions) // [t][state][action]
    {
        // The graph is cached across valuations. State zero waits. Each subsequent
        // state commits before any price observation, in order of increasing notice gap.
        internal int OpeningChoices { get; private init; } = 1;

        internal ThermalStateGraph AtValuation(double yearsToOpen)
        {
            int choices = 1;
            while (choices < RequiredOpeningGapYears.Length && yearsToOpen >= RequiredOpeningGapYears[choices])
                choices++;
            return choices == OpeningChoices ? this : this with { OpeningChoices = choices };
        }

        // One market observation prices the whole block. A binding instruction and
        // the start it commits must always fall in different blocks.
        internal int BlockSize(int targetEpochs)
        {
            var size = CeilDiv(Intervals, targetEpochs);
            return NoticeSteps > 0 ? Math.Min(size, NoticeSteps) : size;
        }
    }

    // One interval's actions in contiguous arrays. Actions with the same energy and fuel share one payoff.
    private sealed record DispatchTable(int States, int NextStates, int[] FirstAction, int[] NextState,
        int[] PayoffIndex, (double Energy, double Fuel)[] Payoffs)
    {
        internal static DispatchTable Create(Transition[][] transitions, int nextStates)
        {
            var actions = transitions.SelectMany(state => state).ToArray();
            var payoffs = actions.Select(tr => (tr.EnergyMwh, tr.TotalFuel)).Distinct().ToArray();
            var firstAction = new int[transitions.Length + 1];
            for (var s = 0; s < transitions.Length; s++) firstAction[s + 1] = firstAction[s] + transitions[s].Length;
            return new DispatchTable(transitions.Length, nextStates, firstAction,
                [.. actions.Select(tr => tr.NextState)],
                [.. actions.Select(tr => Array.IndexOf(payoffs, (tr.EnergyMwh, tr.TotalFuel)))], payoffs);
        }

        // Value every state at one market node, with one lead point in each vector lane. The first action
        // wins a tie. The caller supplies room for the payoffs because a lattice repeats this at every node.
        internal void Optimize(Vector<double> netPower, Vector<double> fuel, int node, Vector<double>[] payoffs,
            Vector<double>[] continuation, Vector<double>[] values, int[][]? bestActions)
        {
            for (var k = 0; k < payoffs.Length; k++) payoffs[k] = netPower * Payoffs[k].Energy - fuel * Payoffs[k].Fuel;
            var firstAction = FirstAction;
            var nextState = NextState;
            var payoffIndex = PayoffIndex;
            var state = node * States;
            var next = node * NextStates;
            for (var s = 0; s < firstAction.Length - 1; s++)
            {
                var best = new Vector<double>(double.NegativeInfinity);
                var bestAction = Vector<long>.Zero;
                for (var a = firstAction[s]; a < firstAction[s + 1]; a++)
                {
                    var value = payoffs[payoffIndex[a]] + continuation[next + nextState[a]];
                    var better = Vector.GreaterThan(value, best);
                    best = Vector.ConditionalSelect(better, value, best);
                    if (bestActions is not null)
                        bestAction = Vector.ConditionalSelect(better, new Vector<long>(a - firstAction[s]), bestAction);
                }
                values[state + s] = best;
                for (var lane = 0; lane < bestActions?.Length; lane++) bestActions[lane][state + s] = (int)bestAction[lane];
            }
        }
    }

    // =========================================================================
    // Exact Physical Unit-Commitment / Ramp / Min-Up-Down / Starts State Graph
    // =========================================================================
    // Booked solvers share the same binding instructions in intrinsic, lattice and both LSMC passes.
    // The supplied scenario tree has its own notice counter and requests only the physical graph.
    internal static ThermalStateGraph BuildStateGraph(ThermalTollTerms terms, ThermalInitialState initial,
        ImmutableArray<ThermalTollExtrinsicIntervalSpec> intervals, ThermalFuelTerms fuelTerms,
        int dispatchLevels, CancellationToken ct)
    {
        var ticks = TimeSpan.FromMinutes(terms.IntervalMinutes).Ticks;
        if (terms.StartupLeadTime.Ticks % ticks != 0)
            throw new MarketDataException("thermal_toll_extrinsic_terms",
                "The facility's startup lead must be a whole number of dispatch intervals for a stochastic model. Record thermal_toll_supplied_plan_v1 to value the supplied dispatch instead.");
        var notice = (int)Math.Min(intervals.Length, terms.StartupLeadTime.Ticks / ticks);
        return BuildStateGraph(terms, initial, intervals, fuelTerms, dispatchLevels, ct, null, null, notice);
    }

    internal static ThermalStateGraph BuildStateGraph(
        ThermalTollTerms terms,
        ThermalInitialState initial,
        ImmutableArray<ThermalTollExtrinsicIntervalSpec> intervals,
        ThermalFuelTerms fuelTerms,
        int dispatchLevels,
        CancellationToken ct,
        int? rampUpMinutes,
        int? rampDownMinutes,
        int noticeSteps = 0)
    {
        ct.ThrowIfCancellationRequested();
        var n = intervals.Length;
        if (n <= 0 || n > ThermalToll.MaximumIntervals)
            throw new MarketDataException("thermal_grid", "Supply a bounded nonempty native 15- or 60-minute grid.");
        if (dispatchLevels < ThermalTollOneFactorSparkLatticeParameters.MinDispatchLevels ||
            dispatchLevels > ThermalTollOneFactorSparkLatticeParameters.MaxDispatchLevels)
            throw new MarketDataException("thermal_toll_extrinsic_policy", "Select between 2 and 9 discrete dispatch output levels.");

        var stepTicks = TimeSpan.FromMinutes(terms.IntervalMinutes).Ticks;
        var minUpSteps = CeilDiv(terms.MinimumUpTime.Ticks, stepTicks);
        var minDownTermSteps = CeilDiv(terms.MinimumDownTime.Ticks, stepTicks);
        var minDownPlusLead = terms.MinimumDownTime + terms.StartupLeadTime;
        var minDownStartSteps = CeilDiv(minDownPlusLead.Ticks, stepTicks);
        var maxOfflineTimer = Math.Max(minDownTermSteps, minDownStartSteps);
        var minOut = terms.MinimumOutput.Amount;
        var maxOut = terms.MaximumOutput.Amount;
        var startupMax = terms.StartupMaximumOutput.Amount;
        var shutdownMax = terms.ShutdownMaximumOutput.Amount;

        // Build discrete online output ladder spanning [MinimumOutput, MaximumOutput], always retaining
        // physical boundary anchors (StartupMaximumOutput, ShutdownMaximumOutput, availability, and online initial output).
        var baseLevels = BuildBaseOutputLadder(minOut, maxOut, dispatchLevels);
        var onlineLevels = new ExactDecimal[n][];
        for (var t = 0; t < n; t++)
        {
            var avail = intervals[t].Available.Amount;
            if (avail.CompareTo(minOut) < 0)
            {
                onlineLevels[t] = [];
                continue;
            }
            var list = new List<ExactDecimal>(baseLevels.Length + 4);
            void AddLevel(ExactDecimal candidate)
            {
                if (candidate.CompareTo(minOut) < 0 || candidate.CompareTo(maxOut) > 0 || candidate.CompareTo(avail) > 0)
                    return;
                if (!list.Contains(candidate))
                    list.Add(candidate);
            }
            foreach (var lvl in baseLevels) AddLevel(lvl);
            AddLevel(avail);
            AddLevel(startupMax);
            AddLevel(shutdownMax);
            if (initial.Commitment == ThermalCommitment.Online)
                AddLevel(initial.PreviousOutput.Amount);
            list.Sort((a, b) => a.CompareTo(b));
            onlineLevels[t] = [.. list];
        }

        // Exact state-dimension compression (preserves 100% of reachable transitions identically).
        var spanScaled = maxOut.ScaledValue - minOut.ScaledValue;
        // Compare elapsed time by cross multiplication. Optional traversal times can
        // tighten a facility limit without rounding a repeating rate to a decimal.
        bool CanRamp(BigInteger magnitude, bool up)
        {
            var rate = up ? terms.RampUpMwPerHour : terms.RampDownMwPerHour;
            var duration = up ? rampUpMinutes : rampDownMinutes;
            return magnitude * TimeSpan.TicksPerHour <= rate.ScaledValue * stepTicks &&
                (duration is null || magnitude * duration.Value <= spanScaled * terms.IntervalMinutes);
        }
        var rampUpCanSpan = CanRamp(spanScaled, true);
        var rampDownCanSpan = CanRamp(spanScaled, false);
        var shutdownCanStopFromMax = maxOut.CompareTo(shutdownMax) <= 0;
        var trackOutput = maxOut.CompareTo(minOut) > 0 && (!rampUpCanSpan || !rampDownCanSpan || !shutdownCanStopFromMax);

        var cycleLen = Math.Max(1, minUpSteps + Math.Max(1, minDownStartSteps));
        var maxPossibleStarts = Math.Min(n, (n + cycleLen - 1) / cycleLen + 1);
        var remainingStarts = terms.MaximumStarts - initial.StartsUsed;
        var trackStarts = remainingStarts < maxPossibleStarts;

        // Forward reachability from exact initial state at t = 0.
        var layerStates = new List<StateKey>[n + 1];
        var rawTransitions = new List<Transition>[n][];

        var initKey = new StateKey(
            initial.Commitment == ThermalCommitment.Online,
            0,
            0,
            trackStarts ? initial.StartsUsed : 0,
            InitialRun: true);
        layerStates[0] = [initKey];

        // Commit at valuation to a start whose notice falls before the grid.
        // Count downtime through the start so notice can follow the minimum rest.
        if (!initKey.Online && remainingStarts > 0)
        {
            var firstStart = CeilDiv((minDownPlusLead - initial.ElapsedInState).Ticks, stepTicks);
            // Latest start first keeps the choices still open at valuation contiguous after waiting.
            for (int t = noticeSteps - 1; t >= firstStart; t--)
                if (onlineLevels[t].Length > 0)
                    layerStates[0].Add(initKey with { Pending = t + 1 });
        }

        var heatRateScaled = fuelTerms.IncrementalHeatRate.Value.ScaledValue;
        var noLoadPerIntervalExact = ExactQuantity.FromQuantity(fuelTerms.NoLoadFuelPerHour)
            .ScaleFraction(stepTicks, TimeSpan.TicksPerHour);
        var noLoadPerIntervalD = DeterministicBinary64.FromRatio(new SignedRatio(noLoadPerIntervalExact.NumeratorValue, noLoadPerIntervalExact.DenominatorValue));
        var startupFuelD = DeterministicBinary64.FromExact(fuelTerms.StartupFuel.Amount);

        var totalForwardStates = layerStates[0].Count;
        for (var t = 0; t < n; t++)
        {
            ct.ThrowIfCancellationRequested();
            var states = layerStates[t];
            var nextStates = new List<StateKey>();
            var nextIndex = new Dictionary<StateKey, int>();
            var tTrans = new List<Transition>[states.Count];
            var outputs = onlineLevels[t];
            var prevOutputs = t > 0 ? onlineLevels[t - 1] : null;
            var elapsedIfInitial = initial.ElapsedInState + TimeSpan.FromTicks(t * stepTicks);

            int GetOrAddNext(StateKey key)
            {
                if (!nextIndex.TryGetValue(key, out var idx))
                {
                    idx = nextStates.Count;
                    nextStates.Add(key);
                    nextIndex[key] = idx;
                    totalForwardStates++;
                    if (totalForwardStates > MaximumPhysicalStates)
                        throw new MarketDataException("thermal_toll_extrinsic_work",
                            "The thermal commitment and ramp state graph exceeds its maximum bound; reduce dispatch levels or horizon length.");
                }
                return idx;
            }

            for (var s = 0; s < states.Count; s++)
            {
                var st = states[s];
                var actions = new List<Transition>(outputs.Length + 1);
                var startsLeft = trackStarts ? st.StartsUsed < terms.MaximumStarts : remainingStarts > 0;
                var elapsed = st.InitialRun ? elapsedIfInitial : TimeSpan.FromTicks(st.Timer * stepTicks);
                var prevOutput = !st.Online
                    ? default
                    : (t == 0 ? initial.PreviousOutput.Amount : (trackOutput ? prevOutputs![st.OutputIdx] : default));

                // Pending 1 forces a start now. Larger counts force waiting, with no cancellation.
                // A notice issued now consumes this offline interval, including a stop if downtime is zero.
                void Offline(StateKey next)
                {
                    void Add(int pending)
                    {
                        var idx = GetOrAddNext(next with { Pending = pending });
                        actions.Add(new Transition(idx, false, false, st.Online, 0, 0, 0, 0, 0, 0));
                    }

                    if (st.Pending > 0)
                    {
                        if (st.Pending > 1) Add(st.Pending - 1);
                        return;
                    }
                    Add(0);
                    var rested = st.Online ? terms.MinimumDownTime == TimeSpan.Zero : elapsed >= terms.MinimumDownTime;
                    if (noticeSteps > 0 && t + noticeSteps < n && rested && startsLeft)
                        Add(noticeSteps);
                }

                if (!st.Online)
                {
                    var nextTimer = st.InitialRun ? 0 : Math.Min(maxOfflineTimer, st.Timer + 1);
                    Offline(new StateKey(false, nextTimer, 0, st.StartsUsed, st.InitialRun));
                }
                else
                {
                    var canStopTime = elapsed >= terms.MinimumUpTime;
                    var canStopOutput = t == 0
                        ? initial.PreviousOutput.Amount.CompareTo(shutdownMax) <= 0
                        : (shutdownCanStopFromMax || (trackOutput && prevOutput.CompareTo(shutdownMax) <= 0));
                    if (canStopTime && canStopOutput)
                    {
                        var nextTimer = Math.Min(maxOfflineTimer, 1);
                        Offline(new StateKey(false, nextTimer, 0, st.StartsUsed, InitialRun: false));
                    }
                }

                // A start is binding, but its feasible output can respond to the delivery price.
                if (outputs.Length > 0)
                {
                    var started = !st.Online;
                    var canStart = !started || ((noticeSteps == 0 || st.Pending == 1) && elapsed >= minDownPlusLead && startsLeft);
                    if (canStart)
                    {
                        for (var k = 0; k < outputs.Length; k++)
                        {
                            var q = outputs[k];
                            if (started)
                            {
                                if (q.CompareTo(terms.StartupMaximumOutput.Amount) > 0)
                                    continue;
                            }
                            else
                            {
                                if (trackOutput || t == 0)
                                {
                                    var prev = t == 0 ? initial.PreviousOutput.Amount : prevOutput;
                                    var change = q.ScaledValue - prev.ScaledValue;
                                    if (!CanRamp(BigInteger.Abs(change), change.Sign >= 0))
                                        continue;
                                }
                            }

                            var nextOnlineTimer = started
                                ? Math.Min(minUpSteps, 1)
                                : (st.InitialRun ? 0 : Math.Min(minUpSteps, st.Timer + 1));
                            var nextStarts = started && trackStarts ? st.StartsUsed + 1 : st.StartsUsed;
                            var nextKey = new StateKey(true, nextOnlineTimer, trackOutput ? k : 0, nextStarts, !started && st.InitialRun);
                            var nextIdx = GetOrAddNext(nextKey);

                            var qExact = ExactQuantity.FromQuantity(new Quantity(q, terms.Energy.Key))
                                .ScaleFraction(stepTicks, TimeSpan.TicksPerHour);
                            var incExact = new ExactQuantity(
                                qExact.NumeratorValue * heatRateScaled,
                                qExact.DenominatorValue * ExactDecimal.WorkingScale,
                                terms.Fuel.Key);
                            var qD = DeterministicBinary64.FromExact(q);
                            var energyD = DeterministicBinary64.FromRatio(new SignedRatio(qExact.NumeratorValue, qExact.DenominatorValue));
                            var incD = DeterministicBinary64.FromRatio(new SignedRatio(incExact.NumeratorValue, incExact.DenominatorValue));
                            var startD = started ? startupFuelD : 0.0;
                            actions.Add(new Transition(nextIdx, true, started, false, qD, energyD, incD, noLoadPerIntervalD, startD, incD + noLoadPerIntervalD + startD));
                        }
                    }
                }

                tTrans[s] = actions;
            }

            layerStates[t + 1] = nextStates;
            rawTransitions[t] = tTrans;
        }

        // Backward reachability from valid terminal states (RequireMinimumTimesSatisfied).
        var valid = new bool[n + 1][];
        var terminalStates = layerStates[n];
        valid[n] = new bool[terminalStates.Count];
        var terminalElapsedIfInitial = initial.ElapsedInState + TimeSpan.FromTicks(n * stepTicks);
        for (var s = 0; s < terminalStates.Count; s++)
        {
            var st = terminalStates[s];
            var elapsed = st.InitialRun ? terminalElapsedIfInitial : TimeSpan.FromTicks(st.Timer * stepTicks);
            var required = st.Online ? terms.MinimumUpTime : terms.MinimumDownTime;
            valid[n][s] = elapsed >= required;
        }

        for (var t = n - 1; t >= 0; t--)
        {
            ct.ThrowIfCancellationRequested();
            var states = layerStates[t];
            valid[t] = new bool[states.Count];
            var nextValid = valid[t + 1];
            var tTrans = rawTransitions[t];
            for (var s = 0; s < states.Count; s++)
            {
                foreach (var tr in tTrans[s])
                {
                    if (nextValid[tr.NextState])
                    {
                        valid[t][s] = true;
                        break;
                    }
                }
            }
        }

        if (!valid[0][0])
            throw new MarketDataException("thermal_toll_extrinsic_infeasible",
                "No physically admissible thermal schedule on this dispatch ladder satisfies minimum up/down times, ramps, availability, start limits and terminal obligations.");

        // Compactly re-index only states that are both forward- and backward-reachable.
        var remap = new int[n + 1][];
        var stateCounts = new int[n + 1];
        var peakStates = 0;
        var totalStates = 0;
        for (var t = 0; t <= n; t++)
        {
            var oldCount = layerStates[t].Count;
            remap[t] = new int[oldCount];
            var kept = 0;
            for (var s = 0; s < oldCount; s++)
            {
                remap[t][s] = valid[t][s] ? kept++ : -1;
            }
            stateCounts[t] = kept;
            if (kept > peakStates) peakStates = kept;
            totalStates += kept;
        }

        var compactTransitions = new Transition[n][][];
        for (var t = 0; t < n; t++)
        {
            var kept = stateCounts[t];
            compactTransitions[t] = new Transition[kept][];
            var oldCount = layerStates[t].Count;
            for (var s = 0; s < oldCount; s++)
            {
                var newS = remap[t][s];
                if (newS < 0) continue;
                var list = new List<Transition>(rawTransitions[t][s].Count);
                foreach (var tr in rawTransitions[t][s])
                {
                    var newNext = remap[t + 1][tr.NextState];
                    if (newNext >= 0)
                        list.Add(tr with { NextState = newNext });
                }
                compactTransitions[t][newS] = [.. list];
            }
        }

        // Availability and terminal constraints can leave holes in the possible start times.
        // Use each surviving start's actual offset and the full lead, even on a shorter grid.
        var requiredOpeningGapYears = new double[stateCounts[0]];
        for (int s = 1; s < layerStates[0].Count; s++)
        {
            int index = remap[0][s];
            if (index < 0) continue;
            long offsetTicks = (layerStates[0][s].Pending - 1) * stepTicks;
            requiredOpeningGapYears[index] = (terms.StartupLeadTime.Ticks - offsetTicks) / TicksPerYearDouble;
        }
        return new ThermalStateGraph(n, noticeSteps, requiredOpeningGapYears, dispatchLevels,
            peakStates, totalStates, stateCounts, compactTransitions);
    }

    private static ExactDecimal[] BuildBaseOutputLadder(ExactDecimal minOut, ExactDecimal maxOut, int levels)
    {
        if (minOut == maxOut) return [minOut];
        var result = new List<ExactDecimal>(levels) { minOut };
        var span = maxOut.ScaledValue - minOut.ScaledValue;
        var divisor = new BigInteger(levels - 1);
        var scale12 = BigInteger.Pow(10, 12); // round to 6 fractional digits in 10^18 working scale
        for (var k = 1; k < levels - 1; k++)
        {
            var raw = minOut.ScaledValue + IntegerRounding.RoundQuotient(span * k, divisor, MidpointRounding.ToEven);
            var rounded = IntegerRounding.RoundQuotient(raw, scale12, MidpointRounding.ToEven) * scale12;
            var candidate = ExactDecimal.FromScaled(rounded);
            if (candidate.CompareTo(minOut) < 0) candidate = minOut;
            if (candidate.CompareTo(maxOut) > 0) candidate = maxOut;
            if (candidate.CompareTo(result[^1]) > 0 && candidate.CompareTo(maxOut) < 0)
                result.Add(candidate);
        }
        if (maxOut.CompareTo(result[^1]) > 0) result.Add(maxOut);
        return [.. result];
    }

    private static int CeilDiv(long num, long den) =>
        num <= 0 ? 0 : (int)((num + den - 1) / den);

    // =========================================================================
    // Main Entrypoint + Deterministic Intrinsic & Supplied-Plan Baselines
    // =========================================================================
    internal static ThermalTollSolverOutput Solve(
        ThermalStateGraph graph,
        ThermalFuelTerms fuelTerms,
        ThermalTollResult suppliedResult,
        string fuelQuantityBasis,
        ThermalTollExtrinsicPolicy policy,
        ImmutableArray<ThermalTollResolvedIntervalInputs> intervals,
        bool includeDetail,
        CancellationToken ct)
    {
        policy.Validate();
        var n = intervals.Length;
        var allZeroVol = true;

        var pEff = new double[n];
        var fEff = new double[n];
        var varCostEff = new double[n];
        var sigP = new double[n];
        var sigF = new double[n];
        var rho = new double[n];
        var tYears = new double[n];
        var heatRateD = DeterministicBinary64.FromExact(fuelTerms.IncrementalHeatRate.Value);

        for (var t = 0; t < n; t++)
        {
            var row = intervals[t];
            if (row.YearsToStart <= 0.0)
                throw new MarketDataException("operating_delivery_lifecycle",
                    "A started thermal tolling right requires a separately qualified operational lifecycle.");
            var fp = DeterministicBinary64.FromExact(row.ForwardPowerPrice);
            var ff = DeterministicBinary64.FromExact(row.ForwardFuelPrice);
            if (fp <= 0.0 || ff <= 0.0)
                throw new MarketDataException("thermal_toll_extrinsic_price",
                    "Stochastic thermal tolling models calibrated to relative log-return volatility marks require strictly positive forward power and fuel prices on every interval (negative spark spreads remain supported natively).");
            var sp = DeterministicBinary64.FromExact(row.PowerVolatility.ToExact());
            var sf = DeterministicBinary64.FromExact(row.FuelVolatility.ToExact());
            if (sp < 0.0 || sf < 0.0)
                throw new MarketDataException("thermal_toll_extrinsic_marks", "Curve volatilities must be nonnegative.");
            if (sp > 0.0 || sf > 0.0) allZeroVol = false;

            var dfP = DeterministicBinary64.FromExact(row.PowerDiscountFactor.ToExact());
            var dfF = DeterministicBinary64.FromExact(row.FuelDiscountFactor.ToExact());
            pEff[t] = fp * dfP;
            fEff[t] = ff * dfF;
            varCostEff[t] = DeterministicBinary64.FromExact(row.VariableCostPerMwh) * dfP;
            sigP[t] = sp;
            sigF[t] = sf;
            rho[t] = Math.Clamp(DeterministicBinary64.FromExact(row.PowerFuelCorrelation.ToExact()), -1.0, 1.0);
            tYears[t] = row.YearsToStart;
        }

        graph = graph.AtValuation(tYears[0]);

        // Compute exact supplied-plan PV and deterministic intrinsic DP baseline when needed.
        var suppliedOpPv = includeDetail
            ? ComputeSuppliedPlanOperatingPv(suppliedResult, fuelQuantityBasis, intervals)
            : default;

        var needIntrinsic = includeDetail || allZeroVol;
        double intrinsicOpD = 0.0;
        ImmutableArray<ThermalTollExpectedInterval> intrinsicExpected = [];
        double intrEnergy = 0.0, intrFuel = 0.0, intrStarts = 0.0;
        if (needIntrinsic)
        {
            (intrinsicOpD, intrinsicExpected, intrEnergy, intrFuel, intrStarts) = SolveIntrinsic(
                graph, intervals, pEff, fEff, varCostEff, heatRateD, includeDetail, ct);
        }
        var intrinsicOpPv = DoubleToExact(intrinsicOpD, 12);

        // Exact zero-volatility collapse across all three stochastic models.
        if (allZeroVol)
        {
            var work = new ThermalTollExtrinsicWork(
                n,
                graph.DispatchLevels,
                graph.PeakStates,
                graph.TotalStates,
                1,
                1,
                1,
                graph.TotalStates,
                policy.Model == ThermalTollExtrinsicPolicy.TwoFactorLsmcModel ? policy.TwoFactorLsmc!.PathCount : 0,
                policy.Model == ThermalTollExtrinsicPolicy.TwoFactorLsmcModel ? policy.TwoFactorLsmc!.BasisOrder : 0);
            return new ThermalTollSolverOutput(
                intrinsicOpPv,
                intrinsicOpPv,
                suppliedOpPv,
                DoubleToExact(intrEnergy, 6),
                DoubleToExact(intrFuel, 6),
                DoubleToExact(intrStarts, 6),
                includeDetail ? intrinsicExpected : [],
                work, () => intrinsicOpPv);
        }

        return policy.Model switch
        {
            ThermalTollExtrinsicPolicy.OneFactorSparkLatticeDp =>
                SolveOneFactorSparkLatticeDp(graph, policy.OneFactorSparkLattice!, intervals, pEff, fEff, varCostEff, sigP, sigF, rho, tYears, heatRateD, intrinsicOpPv, suppliedOpPv, includeDetail, ct),
            ThermalTollExtrinsicPolicy.TwoFactorLatticeDp =>
                SolveTwoFactorLatticeDp(graph, policy.TwoFactorLattice!, intervals, pEff, fEff, varCostEff, sigP, sigF, rho, tYears, heatRateD, intrinsicOpPv, suppliedOpPv, includeDetail, ct),
            ThermalTollExtrinsicPolicy.TwoFactorLsmcModel =>
                SolveTwoFactorLsmc(graph, policy.TwoFactorLsmc!, intervals, pEff, fEff, varCostEff, sigP, sigF, rho, tYears, heatRateD, intrinsicOpPv, suppliedOpPv, includeDetail, ct),
            _ => throw new MarketDataException("thermal_toll_extrinsic_policy", "Select a supported stochastic thermal tolling model explicitly.")
        };
    }

    private static ExactDecimal ComputeSuppliedPlanOperatingPv(
        ThermalTollResult supplied,
        string fuelQuantityBasis,
        ImmutableArray<ThermalTollResolvedIntervalInputs> intervals)
    {
        var total = 0.0;
        for (var t = 0; t < intervals.Length; t++)
        {
            var row = supplied.Rows[t];
            var mkt = intervals[t];
            var energy = DeterministicBinary64.FromRatio(new SignedRatio(row.Energy.NumeratorValue, row.Energy.DenominatorValue));
            var fuelQ = fuelQuantityBasis == "guaranteed" ? row.GuaranteedFuel : row.ConsumptionFuel;
            var fuel = DeterministicBinary64.FromRatio(new SignedRatio(fuelQ.NumeratorValue, fuelQ.DenominatorValue));
            var dfP = DeterministicBinary64.FromExact(mkt.PowerDiscountFactor.ToExact());
            var dfF = DeterministicBinary64.FromExact(mkt.FuelDiscountFactor.ToExact());
            var netPower = (DeterministicBinary64.FromExact(mkt.ForwardPowerPrice) - DeterministicBinary64.FromExact(mkt.VariableCostPerMwh)) * dfP;
            var fuelPx = DeterministicBinary64.FromExact(mkt.ForwardFuelPrice) * dfF;
            total += netPower * energy - fuelPx * fuel;
        }
        return DoubleToExact(total, 12);
    }

    // A spark price already includes incremental fuel. Startup and no-load fuel still cost cash.
    private readonly record struct DispatchPrice(double NetPower, double Fuel, bool IsSpark = false)
    {
        public double Payoff(Transition tr) => tr.Online
            ? NetPower * tr.EnergyMwh - Fuel * (IsSpark ? tr.NoLoadFuel + tr.StartupFuel : tr.TotalFuel)
            : 0;
    }

    // Compare unconditional values at valuation. Prefer waiting on a tie, then the earliest start.
    private static int BestOpening(ReadOnlySpan<double> values)
    {
        int best = 0;
        for (int s = values.Length - 1; s > 0; s--)
            if (values[s] > values[best]) best = s;
        return best;
    }

    // A deterministic optimum on one complete price path. Intrinsic uses forwards.
    // Perfect foresight uses realizations, retaining every physical and notice constraint.
    private static (double Value, int Opening) OptimizePath(ThermalStateGraph graph, DispatchPrice[] prices, CancellationToken ct,
        int[][]? bestAction = null)
    {
        var n = graph.Intervals;
        var nextV = new double[graph.PeakStates];
        var curV = new double[graph.PeakStates];

        for (var t = n - 1; t >= 0; t--)
        {
            ct.ThrowIfCancellationRequested();
            var sCount = graph.StateCounts[t];
            var actions = bestAction is null ? null : (bestAction[t] = new int[sCount]);
            var price = prices[t];
            var tTrans = graph.Transitions[t];

            for (var s = 0; s < sCount; s++)
            {
                var trs = tTrans[s];
                var best = double.NegativeInfinity;
                var bestIdx = 0;
                for (var a = 0; a < trs.Length; a++)
                {
                    var tr = trs[a];
                    var val = price.Payoff(tr) + nextV[tr.NextState];
                    if (val > best)
                    {
                        best = val;
                        bestIdx = a;
                    }
                }
                curV[s] = best;
                if (actions is not null) actions[s] = bestIdx;
            }
            (nextV, curV) = (curV, nextV);
        }

        int opening = BestOpening(nextV.AsSpan(0, graph.OpeningChoices));
        return (nextV[opening], opening);
    }

    internal static ExactDecimal SimulationPerfectForesight(ThermalStateGraph graph, TwoFactorPaths evaluation,
        double[] costs, CancellationToken ct)
    {
        var prices = new DispatchPrice[graph.Intervals];
        var values = new double[evaluation.SpotP[0].Length];
        for (var m = 0; m < values.Length; m++)
        {
            for (var t = 0; t < prices.Length; t++)
                prices[t] = new(evaluation.SpotP[t][m] - costs[t], evaluation.SpotF[t][m]);
            values[m] = OptimizePath(graph, prices, ct).Value;
        }
        return DoubleToExact(DeterministicBinary64.CanonicalSum(values) / values.Length, 12);
    }

    private static (double OpPv, ImmutableArray<ThermalTollExpectedInterval> Intervals, double TotalEnergy, double TotalFuel, double TotalStarts)
        SolveIntrinsic(
            ThermalStateGraph graph,
            ImmutableArray<ThermalTollResolvedIntervalInputs> intervals,
            double[] pEff,
            double[] fEff,
            double[] varCostEff,
            double heatRateD,
            bool includeDetail,
            CancellationToken ct)
    {
        var n = graph.Intervals;
        var bestAction = includeDetail ? new int[n][] : null;
        var prices = new DispatchPrice[n];
        for (int t = 0; t < n; t++) prices[t] = new(pEff[t] - varCostEff[t], fEff[t]);
        var (value, state) = OptimizePath(graph, prices, ct, bestAction);
        if (!includeDetail)
            return (value, [], 0.0, 0.0, 0.0);

        var expected = ImmutableArray.CreateBuilder<ThermalTollExpectedInterval>(n);
        double sumEnergy = 0.0, sumFuel = 0.0, sumStarts = 0.0;
        for (var t = 0; t < n; t++)
        {
            var tr = graph.Transitions[t][state][bestAction![t][state]];
            sumEnergy += tr.EnergyMwh;
            sumFuel += tr.TotalFuel;
            if (tr.Started) sumStarts += 1.0;
            expected.Add(BuildExpectedRow(
                intervals[t], heatRateD,
                tr.OutputMw, tr.EnergyMwh, tr.TotalFuel,
                tr.Online ? 1.0 : 0.0, tr.Started ? 1.0 : 0.0));
            state = tr.NextState;
        }
        return (value, expected.MoveToImmutable(), sumEnergy, sumFuel, sumStarts);
    }

    // =========================================================================
    // Model 1: 1-Factor Forward-Calibrated Arithmetic OU (Hull-White) Spark-Spread Lattice DP
    // Uses exact orthogonal decomposition y(t) = exp(-alpha*(t-T0))*y(T0) + y_tilde(t):
    //   - Lead-time factor y(T0) integrated via fine symmetric Gaussian midpoint quadrature
    //     (512 nodes single-epoch, 96 nodes multi-epoch) for smooth finite-difference Gamma/Vanna/Volga
    //   - Within-delivery OU factor y_tilde(t) stepped on exact zero-diffusion trinomial tree
    //   - Handles negative spark spreads natively (with positive forward power & fuel under relative vol marks)
    // =========================================================================
    private sealed record OneFactorOuStep(int ChildDown, int ChildMid, int ChildUp, double Pd, double Pm, double Pu);

    private sealed record DeliveryOuTree(
        int Epochs,
        int SubStepsPerEpoch,
        double Dy,
        int[] EpochStepIndex,
        int[] MinIdx,
        int[] MaxIdx,
        OneFactorOuStep[][] Transitions,
        double[][] NodeProbs,
        double[] EpochDiscreteVar);

    // Recombining paths can reach the same price with different earlier optima. Enumerate
    // complete histories only on explicit benchmark requests and bound the work before descent.
    private static ExactDecimal LatticePerfectForesight(ThermalStateGraph graph, double[] weights,
        int blockSize, DeliveryOuTree power, DeliveryOuTree? fuel, double[][]? joint,
        Func<int, int, int, int, DispatchPrice> price, CancellationToken ct)
    {
        var work = (long)graph.TotalStates * weights.Length;
        for (int step = 0; step < power.Transitions.Length; step++)
        {
            work *= fuel is null ? 3 : 9;
            if (work > MaximumDpEvaluations)
                throw new MarketDataException("thermal_toll_extrinsic_work",
                    "Exact perfect-foresight path enumeration exceeds the lattice work bound. Shorten the benchmark horizon.");
        }

        static int Child(OneFactorOuStep row, int k) => k switch
        {
            0 => row.ChildDown, 1 => row.ChildMid, _ => row.ChildUp
        };

        var prices = new DispatchPrice[graph.Intervals];
        double Visit(int q, int step, int i, int j)
        {
            if (step % power.SubStepsPerEpoch == 0)
            {
                var start = step / power.SubStepsPerEpoch * blockSize;
                for (int t = start; t < Math.Min(prices.Length, start + blockSize); t++)
                    prices[t] = price(t, q, i, j);
            }
            if (step == power.Transitions.Length) return OptimizePath(graph, prices, ct).Value;

            var p = power.Transitions[step][i];
            var sum = 0.0;
            for (int r = 0; r < 3; r++)
            {
                int nextI = Child(p, r) - power.MinIdx[step + 1];
                if (fuel is null)
                {
                    var weight = r switch { 0 => p.Pd, 1 => p.Pm, _ => p.Pu };
                    sum += weight * Visit(q, step + 1, nextI, 0);
                    continue;
                }
                var width = fuel.MaxIdx[step] - fuel.MinIdx[step] + 1;
                var offset = (i * width + j) * 9 + r * 3;
                for (int c = 0; c < 3; c++)
                {
                    var weight = joint![step][offset + c];
                    if (weight == 0) continue;
                    var nextJ = Child(fuel.Transitions[step][j], c) - fuel.MinIdx[step + 1];
                    sum += weight * Visit(q, step + 1, nextI, nextJ);
                }
            }
            return sum;
        }

        var values = new double[weights.Length];
        for (int q = 0; q < weights.Length; q++) values[q] = weights[q] * Visit(q, 0, 0, 0);
        return DoubleToExact(DeterministicBinary64.CanonicalSum(values), 12);
    }

    private static DeliveryOuTree BuildDeliveryOuTree(
        int epochs,
        double epochDt,
        double alpha,
        int subSteps,
        double tailSigmas,
        int minJCap,
        CancellationToken ct)
    {
        if (epochs <= 1)
        {
            return new DeliveryOuTree(1, 1, 1.0, [0], [0], [0], [], [[1.0]], [0.0]);
        }

        var dt = epochDt / subSteps;
        var totalSteps = (epochs - 1) * subSteps;
        var vStep = OuVariance(alpha, dt);
        var dy = Math.Sqrt(3.0 * vStep);
        var decay = alpha <= 0.0 ? 1.0 : DeterministicBinary64.Exp(-alpha * dt);

        var minIdx = new int[totalSteps + 1];
        var maxIdx = new int[totalSteps + 1];
        var transitions = new OneFactorOuStep[totalSteps][];
        var nodeProbs = new double[totalSteps + 1][];
        minIdx[0] = 0;
        maxIdx[0] = 0;
        nodeProbs[0] = [1.0];

        var elapsed = 0.0;
        long epochNodes = 1;
        for (var step = 0; step < totalSteps; step++)
        {
            ct.ThrowIfCancellationRequested();
            elapsed += dt;
            var varTotal = OuVariance(alpha, elapsed);
            var sigmaIdx = Math.Sqrt(varTotal) / dy;
            var jCap = Math.Max(minJCap, (int)Math.Ceiling(tailSigmas * sigmaIdx));

            var lo = minIdx[step];
            var hi = maxIdx[step];
            var width = hi - lo + 1;
            var stepTrans = new OneFactorOuStep[width];
            var nextLo = int.MaxValue;
            var nextHi = int.MinValue;

            for (var i = 0; i < width; i++)
            {
                var j = lo + i;
                var meanCoord = j * decay;
                var k = (int)Math.Round(meanCoord, MidpointRounding.ToEven);
                var eta = meanCoord - k;
                // Because vStep / dy^2 == 1/3 identically and |eta| <= 0.5, all three probabilities >= 1/24 > 0.
                var vOverDySq = 1.0 / 3.0;
                var pu = 0.5 * (vOverDySq + eta * eta + eta);
                var pd = 0.5 * (vOverDySq + eta * eta - eta);
                var pm = 1.0 - pu - pd;
                var cDown = Math.Clamp(k - 1, -jCap, jCap);
                var cMid = Math.Clamp(k, -jCap, jCap);
                var cUp = Math.Clamp(k + 1, -jCap, jCap);
                stepTrans[i] = new OneFactorOuStep(cDown, cMid, cUp, pd, pm, pu);
                if (cDown < nextLo) nextLo = cDown;
                if (cUp > nextHi) nextHi = cUp;
            }

            transitions[step] = stepTrans;
            minIdx[step + 1] = nextLo;
            maxIdx[step + 1] = nextHi;
            var nextWidth = nextHi - nextLo + 1;
            // A short notice can require many more epochs than the usual target.
            // Stop oversized trees early, even assuming a single state and the smallest quadrature.
            if ((step + 1) % subSteps == 0) epochNodes += nextWidth;
            if (epochNodes * OneFactorLeadNodesMulti > MaximumDpEvaluations)
                throw new MarketDataException("thermal_toll_extrinsic_work",
                    "The lattice exceeds its evaluation work bound. A short startup notice needs one price block per notice period. Use thermal_toll_2f_lsmc_v1 or shorten the horizon.");
            var nextProbs = new double[nextWidth];
            var curProbs = nodeProbs[step];
            for (var i = 0; i < width; i++)
            {
                var p = curProbs[i];
                if (p == 0.0) continue;
                var tr = stepTrans[i];
                nextProbs[tr.ChildDown - nextLo] += p * tr.Pd;
                nextProbs[tr.ChildMid - nextLo] += p * tr.Pm;
                nextProbs[tr.ChildUp - nextLo] += p * tr.Pu;
            }
            nodeProbs[step + 1] = nextProbs;
        }

        var epochStepIndex = new int[epochs];
        var epochVar = new double[epochs];
        for (var e = 0; e < epochs; e++)
        {
            var sIdx = e * subSteps;
            epochStepIndex[e] = sIdx;
            var lo = minIdx[sIdx];
            var probs = nodeProbs[sIdx];
            var mean = 0.0;
            for (var i = 0; i < probs.Length; i++) mean += probs[i] * ((lo + i) * dy);
            var v = 0.0;
            for (var i = 0; i < probs.Length; i++)
            {
                var diff = (lo + i) * dy - mean;
                v += probs[i] * diff * diff;
            }
            epochVar[e] = v;
        }

        return new DeliveryOuTree(epochs, subSteps, dy, epochStepIndex, minIdx, maxIdx, transitions, nodeProbs, epochVar);
    }

    // A lead quadrature point is an observation at delivery. Average each
    // commitment over all lead points before choosing the common opening state.
    // When several openings compete, replay only for detail instead of retaining
    // the action tables for every quadrature point simultaneously.
    // The backward pass values several consecutive lead points together, one in each lane. It returns
    // their opening values by state and then lane, and fills actions by lane and then interval.
    private static double PriceLatticeOpenings(ThermalStateGraph graph, double[] weights, int lanes,
        Func<int, int[][][]?, double[]> backward, Action<int, double, int[][]> forward,
        bool includeDetail, CancellationToken ct, bool twoFactor)
    {
        var values = new double[graph.OpeningChoices][];
        for (int s = 0; s < values.Length; s++) values[s] = new double[weights.Length];
        int[][][] NewActions() => [.. Enumerable.Range(0, lanes).Select(_ => new int[graph.Intervals][])];
        void Evaluate(int batch)
        {
            ct.ThrowIfCancellationRequested();
            var first = batch * lanes;
            var actions = includeDetail && values.Length == 1 ? NewActions() : null;
            var roots = backward(first, actions);
            for (int q = first; q < Math.Min(first + lanes, weights.Length); q++)
            {
                for (int s = 0; s < values.Length; s++) values[s][q] = weights[q] * roots[s * lanes + q - first];
                if (actions is not null) forward(0, weights[q], actions[q - first]);
            }
        }

        // Preserve the serial 1F sum and the deterministic parallel 2F price reduction.
        // Detail adds to shared totals, so the pass that fills them stays serial.
        var batches = CeilDiv(weights.Length, lanes);
        if (!twoFactor || (includeDetail && values.Length == 1))
        {
            for (int batch = 0; batch < batches; batch++) Evaluate(batch);
        }
        else
        {
            Parallel.For(0, batches, new ParallelOptions { CancellationToken = ct }, Evaluate);
        }

        var expected = new double[values.Length];
        for (int s = 0; s < values.Length; s++)
        {
            if (twoFactor) expected[s] = DeterministicBinary64.CanonicalSum(values[s]);
            else foreach (double value in values[s]) expected[s] += value;
        }
        int opening = BestOpening(expected);
        if (includeDetail && values.Length > 1)
        {
            for (int first = 0; first < weights.Length; first += lanes)
            {
                ct.ThrowIfCancellationRequested();
                var actions = NewActions();
                backward(first, actions);
                for (int q = first; q < Math.Min(first + lanes, weights.Length); q++)
                    forward(opening, weights[q], actions[q - first]);
            }
        }
        return expected[opening];
    }

    private static ThermalTollSolverOutput SolveOneFactorSparkLatticeDp(
        ThermalStateGraph graph,
        ThermalTollOneFactorSparkLatticeParameters parameters,
        ImmutableArray<ThermalTollResolvedIntervalInputs> intervals,
        double[] pEff,
        double[] fEff,
        double[] varCostEff,
        double[] sigP,
        double[] sigF,
        double[] rho,
        double[] tYears,
        double heatRateD,
        ExactDecimal intrinsicOpPv,
        ExactDecimal suppliedOpPv,
        bool includeDetail,
        CancellationToken ct)
    {
        var n = graph.Intervals;
        var alpha = DeterministicBinary64.FromExact(parameters.MeanReversionRate);
        var blockSize = graph.BlockSize(OneFactorTargetEpochs);
        var epochs = (n + blockSize - 1) / blockSize;
        var intervalDt = (intervals[0].Spec.Interval.End - intervals[0].Spec.Interval.Start).Ticks / TicksPerYearDouble;
        var epochDt = blockSize * intervalDt;
        var subSteps = alpha <= 0.0 ? 1 : Math.Clamp((int)Math.Ceiling(alpha * epochDt / 0.05), 1, 16);
        var tree = BuildDeliveryOuTree(epochs, epochDt, alpha, subSteps, tailSigmas: 5.5, minJCap: 6, ct);

        var t0 = tYears[0];
        var vLead = OuVariance(alpha, t0);
        var sqrtVLead = Math.Sqrt(vLead);

        // Precompute per-interval spark spread forward, local $/MWh spread vol, and epoch-consistent lead/term scaling.
        var sparkBar = new double[n];
        var sparkSigmaSqrtT = new double[n];
        var leadCoeff = new double[n];
        var termCoeff = new double[n];
        var intervalEpoch = new int[n];

        for (var t = 0; t < n; t++)
        {
            var e = t / blockSize;
            intervalEpoch[t] = e;
            var pTerm = pEff[t] * sigP[t];
            var fTerm = heatRateD * fEff[t] * sigF[t];
            var spreadVar = Math.Max(0.0, pTerm * pTerm + fTerm * fTerm - 2.0 * rho[t] * pTerm * fTerm);
            sparkBar[t] = pEff[t] - heatRateD * fEff[t] - varCostEff[t];
            sparkSigmaSqrtT[t] = Math.Sqrt(spreadVar * tYears[t]);

            var epochElapsed = e * epochDt;
            var decayLead = alpha <= 0.0 ? 1.0 : DeterministicBinary64.Exp(-alpha * epochElapsed);
            var totalDiscreteVar = decayLead * decayLead * vLead + tree.EpochDiscreteVar[e];
            var invStd = totalDiscreteVar > 0.0 ? 1.0 / Math.Sqrt(totalDiscreteVar) : 0.0;
            leadCoeff[t] = sparkSigmaSqrtT[t] * decayLead * sqrtVLead * invStd;
            termCoeff[t] = sparkSigmaSqrtT[t] * invStd;
        }

        var (ghNodes, ghWeights) = epochs == 1 ? LeadQuad1FSingle : LeadQuad1FMulti;
        var leadCount = ghNodes.Length;

        // Check work budget upfront.
        var maxWidth = 1;
        long singleLeadEvals = 0;
        for (var t = 0; t < n; t++)
        {
            var sIdx = tree.EpochStepIndex[intervalEpoch[t]];
            var w = tree.MaxIdx[sIdx] - tree.MinIdx[sIdx] + 1;
            if (w > maxWidth) maxWidth = w;
            singleLeadEvals += (long)w * graph.StateCounts[t];
        }
        var totalEvals = singleLeadEvals * leadCount * (includeDetail && graph.OpeningChoices > 1 ? 2 : 1);
        if (totalEvals > MaximumDpEvaluations)
            throw new MarketDataException("thermal_toll_extrinsic_work",
                "The 1-factor spark-spread lattice exceeds its evaluation work bound. A short startup notice needs one price block per notice period. Use thermal_toll_2f_lsmc_v1, reduce dispatch levels or shorten the horizon.");

        var expOutput = includeDetail ? new double[n] : null;
        var expEnergy = includeDetail ? new double[n] : null;
        var expFuel = includeDetail ? new double[n] : null;
        var expOnline = includeDetail ? new double[n] : null;
        var expStart = includeDetail ? new double[n] : null;

        DispatchPrice Price(int t, int q, int node, int _)
        {
            var lo = tree.MinIdx[tree.EpochStepIndex[intervalEpoch[t]]];
            var spread = sparkBar[t] + leadCoeff[t] * ghNodes[q] + termCoeff[t] * ((lo + node) * tree.Dy);
            return new(spread, fEff[t], IsSpark: true);
        }

        double[] EvaluateLeadPoint(int q, int[][]? optActions)
        {
            var lastSIdx = tree.EpochStepIndex[epochs - 1];
            var lastWidth = tree.MaxIdx[lastSIdx] - tree.MinIdx[lastSIdx] + 1;
            var nextV = new double[lastWidth * graph.StateCounts[n]];

            for (var t = n - 1; t >= 0; t--)
            {
                var e = intervalEpoch[t];
                var sIdx = tree.EpochStepIndex[e];
                var lo = tree.MinIdx[sIdx];
                var width = tree.MaxIdx[sIdx] - lo + 1;
                var sCount = graph.StateCounts[t];
                var nextSCount = graph.StateCounts[t + 1];

                // If t is the last interval of epoch e (and not the final interval n-1), take expectation over next epoch!
                double[] contAfter;
                if (t < n - 1 && intervalEpoch[t + 1] > e)
                {
                    contAfter = Propagate1FBackward(nextV, sIdx, tree.EpochStepIndex[e + 1], nextSCount, tree);
                }
                else
                {
                    contAfter = nextV;
                }

                var curV = new double[width * sCount];
                var actions = optActions is null ? null : (optActions[t] = new int[width * sCount]);
                var tTrans = graph.Transitions[t];

                for (var node = 0; node < width; node++)
                {
                    var price = Price(t, q, node, 0);
                    var curOff = node * sCount;
                    var contOff = node * nextSCount;

                    for (var s = 0; s < sCount; s++)
                    {
                        var trs = tTrans[s];
                        var best = double.NegativeInfinity;
                        var bestA = 0;
                        for (var a = 0; a < trs.Length; a++)
                        {
                            var tr = trs[a];
                            var val = price.Payoff(tr) + contAfter[contOff + tr.NextState];
                            if (val > best)
                            {
                                best = val;
                                bestA = a;
                            }
                        }
                        curV[curOff + s] = best;
                        if (actions is not null) actions[curOff + s] = bestA;
                    }
                }
                nextV = curV;
            }

            return nextV;
        }

        void Forward(int opening, double weight, int[][] optActions)
        {
            var prob = new double[graph.StateCounts[0]];
            prob[opening] = weight;
            for (var t = 0; t < n; t++)
            {
                var e = intervalEpoch[t];
                var sIdx = tree.EpochStepIndex[e];
                var width = tree.MaxIdx[sIdx] - tree.MinIdx[sIdx] + 1;
                var sCount = graph.StateCounts[t];
                var nextSCount = graph.StateCounts[t + 1];
                var actions = optActions[t];
                var tTrans = graph.Transitions[t];
                var post = new double[width * nextSCount];

                for (var node = 0; node < width; node++)
                {
                    var curOff = node * sCount;
                    var postOff = node * nextSCount;
                    for (var s = 0; s < sCount; s++)
                    {
                        var p = prob[curOff + s];
                        if (p <= 0.0) continue;
                        var tr = tTrans[s][actions[curOff + s]];
                        if (tr.Online)
                        {
                            expOutput![t] += p * tr.OutputMw;
                            expEnergy![t] += p * tr.EnergyMwh;
                            expFuel![t] += p * tr.TotalFuel;
                            expOnline![t] += p;
                            if (tr.Started) expStart![t] += p;
                        }
                        post[postOff + tr.NextState] += p;
                    }
                }

                if (t < n - 1 && intervalEpoch[t + 1] > e)
                    prob = Propagate1FForward(post, sIdx, tree.EpochStepIndex[e + 1], nextSCount, tree);
                else
                    prob = post;
            }
        }

        var totalPv = PriceLatticeOpenings(graph, ghWeights, lanes: 1, (q, actions) => EvaluateLeadPoint(q, actions?[0]), Forward,
            includeDetail, ct, twoFactor: false);
        var expectedRows = ImmutableArray<ThermalTollExpectedInterval>.Empty;
        double sumEnergy = 0.0, sumFuel = 0.0, sumStarts = 0.0;
        if (includeDetail)
        {
            var b = ImmutableArray.CreateBuilder<ThermalTollExpectedInterval>(n);
            for (var t = 0; t < n; t++)
            {
                sumEnergy += expEnergy![t];
                sumFuel += expFuel![t];
                sumStarts += expStart![t];
                b.Add(BuildExpectedRow(intervals[t], heatRateD, expOutput![t], expEnergy[t], expFuel[t], expOnline![t], expStart[t]));
            }
            expectedRows = b.MoveToImmutable();
        }

        return new ThermalTollSolverOutput(
            DoubleToExact(totalPv, 12),
            intrinsicOpPv,
            suppliedOpPv,
            DoubleToExact(sumEnergy, 6),
            DoubleToExact(sumFuel, 6),
            DoubleToExact(sumStarts, 6),
            expectedRows,
            new ThermalTollExtrinsicWork(n, graph.DispatchLevels, graph.PeakStates, graph.TotalStates, epochs, leadCount, maxWidth, totalEvals, 0, 0),
            () => LatticePerfectForesight(graph, ghWeights, blockSize, tree, null, null, Price, ct));
    }

    private static double[] Propagate1FBackward(double[] values, int fromStep, int toStep, int stateCount, DeliveryOuTree tree)
    {
        var cur = values;
        for (var s = toStep - 1; s >= fromStep; s--)
        {
            var width = tree.MaxIdx[s] - tree.MinIdx[s] + 1;
            var nextLo = tree.MinIdx[s + 1];
            var trans = tree.Transitions[s];
            var prev = new double[width * stateCount];
            for (var node = 0; node < width; node++)
            {
                var tr = trans[node];
                var dOff = (tr.ChildDown - nextLo) * stateCount;
                var mOff = (tr.ChildMid - nextLo) * stateCount;
                var uOff = (tr.ChildUp - nextLo) * stateCount;
                var pOff = node * stateCount;
                for (var st = 0; st < stateCount; st++)
                    prev[pOff + st] = tr.Pd * cur[dOff + st] + tr.Pm * cur[mOff + st] + tr.Pu * cur[uOff + st];
            }
            cur = prev;
        }
        return cur;
    }

    private static double[] Propagate1FForward(double[] probs, int fromStep, int toStep, int stateCount, DeliveryOuTree tree)
    {
        var cur = probs;
        for (var s = fromStep; s < toStep; s++)
        {
            var width = tree.MaxIdx[s] - tree.MinIdx[s] + 1;
            var nextLo = tree.MinIdx[s + 1];
            var nextWidth = tree.MaxIdx[s + 1] - nextLo + 1;
            var trans = tree.Transitions[s];
            var next = new double[nextWidth * stateCount];
            for (var node = 0; node < width; node++)
            {
                var tr = trans[node];
                var dOff = (tr.ChildDown - nextLo) * stateCount;
                var mOff = (tr.ChildMid - nextLo) * stateCount;
                var uOff = (tr.ChildUp - nextLo) * stateCount;
                var pOff = node * stateCount;
                for (var st = 0; st < stateCount; st++)
                {
                    var p = cur[pOff + st];
                    if (p <= 0.0) continue;
                    next[dOff + st] += p * tr.Pd;
                    next[mOff + st] += p * tr.Pm;
                    next[uOff + st] += p * tr.Pu;
                }
            }
            cur = next;
        }
        return cur;
    }

    // =========================================================================
    // Model 2: 2-Factor Correlated Power + Fuel Recombining Lattice DP
    //   - Orthogonal lead/term OU decomposition on both factors
    //   - Fine correlated bivariate Gaussian midpoint lead quadrature (96x96 single-epoch, 16x16 / 12x12 multi-epoch)
    //   - Exact Fréchet-Hoeffding convex-mixture 3x3 joint transition coupling (non-negative for ALL rho in [-1, 1]!)
    //   - Exact discrete forward martingale drift calibration (E[P_t] = F_{P,t}, E[F_t] = F_{F,t})
    // =========================================================================
    private static void ComputeFrechetHoeffding3x3(
        double p0, double p1, double p2,
        double q0, double q1, double q2,
        double targetRho,
        Span<double> joint9)
    {
        // Marginals p = (p_d, p_m, p_u) on {-1, 0, +1} and q = (q_d, q_m, q_u) on {-1, 0, +1}.
        var muP = p2 - p0;
        var varP = Math.Max(0.0, p0 + p2 - muP * muP);
        var muQ = q2 - q0;
        var varQ = Math.Max(0.0, q0 + q2 - muQ * muQ);
        var prodMean = muP * muQ;

        Span<double> pArr = [p0, p1, p2];
        Span<double> qArr = [q0, q1, q2];

        // Independent coupling M_ind[r*3 + c] = p[r] * q[c] (Cov = 0).
        for (var r = 0; r < 3; r++)
            for (var c = 0; c < 3; c++)
                joint9[r * 3 + c] = pArr[r] * qArr[c];

        if (varP <= 0.0 || varQ <= 0.0 || targetRho == 0.0)
            return;

        var targetCov = Math.Clamp(targetRho, -1.0, 1.0) * Math.Sqrt(varP * varQ);

        // Build extremal Fréchet-Hoeffding coupling via North-West corner rule on CDFs.
        Span<double> ext = stackalloc double[9];
        Span<double> remP = [p0, p1, p2];
        if (targetCov > 0.0)
        {
            // Upper Fréchet-Hoeffding (comonotonic): align (-1,-1), (0,0), (+1,+1).
            Span<double> remQ = [q0, q1, q2];
            int r = 0, c = 0;
            while (r < 3 && c < 3)
            {
                var mass = Math.Min(remP[r], remQ[c]);
                ext[r * 3 + c] = mass;
                remP[r] -= mass;
                remQ[c] -= mass;
                if (remP[r] <= remQ[c]) r++;
                else c++;
            }
        }
        else
        {
            // Lower Fréchet-Hoeffding (countermonotonic): align p = (-1,0,+1) with reversed q = (+1,0,-1).
            Span<double> remQ = [q2, q1, q0];
            int r = 0, cRev = 0;
            while (r < 3 && cRev < 3)
            {
                var c = 2 - cRev;
                var mass = Math.Min(remP[r], remQ[cRev]);
                ext[r * 3 + c] = mass;
                remP[r] -= mass;
                remQ[cRev] -= mass;
                if (remP[r] <= remQ[cRev]) r++;
                else cRev++;
            }
        }

        // Compute exact covariance of extremal coupling.
        var extExp = 0.0;
        for (var r = 0; r < 3; r++)
        {
            var vp = r - 1;
            for (var c = 0; c < 3; c++)
                extExp += ext[r * 3 + c] * (vp * (c - 1));
        }
        var extCov = extExp - prodMean;
        var lambda = 0.0;
        if (targetCov > 0.0 && extCov > 0.0)
            lambda = Math.Min(1.0, targetCov / extCov);
        else if (targetCov < 0.0 && extCov < 0.0)
            lambda = Math.Min(1.0, targetCov / extCov);

        var oneMinus = 1.0 - lambda;
        for (var i = 0; i < 9; i++)
            joint9[i] = oneMinus * joint9[i] + lambda * ext[i];
    }

    private static ThermalTollSolverOutput SolveTwoFactorLatticeDp(
        ThermalStateGraph graph,
        ThermalTollTwoFactorLatticeParameters parameters,
        ImmutableArray<ThermalTollResolvedIntervalInputs> intervals,
        double[] pEff,
        double[] fEff,
        double[] varCostEff,
        double[] sigP,
        double[] sigF,
        double[] rho,
        double[] tYears,
        double heatRateD,
        ExactDecimal intrinsicOpPv,
        ExactDecimal suppliedOpPv,
        bool includeDetail,
        CancellationToken ct)
    {
        var n = graph.Intervals;
        var alphaP = DeterministicBinary64.FromExact(parameters.PowerMeanReversionRate);
        var alphaF = DeterministicBinary64.FromExact(parameters.FuelMeanReversionRate);
        var blockSize = graph.BlockSize(TwoFactorTargetEpochs);
        var epochs = (n + blockSize - 1) / blockSize;
        var intervalDt = (intervals[0].Spec.Interval.End - intervals[0].Spec.Interval.Start).Ticks / TicksPerYearDouble;
        var epochDt = blockSize * intervalDt;

        var subP = alphaP <= 0.0 ? 1 : Math.Clamp((int)Math.Ceiling(alphaP * epochDt / 0.15), 1, 6);
        var subF = alphaF <= 0.0 ? 1 : Math.Clamp((int)Math.Ceiling(alphaF * epochDt / 0.15), 1, 6);
        var subSteps = epochs <= 1 ? 1 : Math.Max(subP, subF);

        var treeP = BuildDeliveryOuTree(epochs, epochDt, alphaP, subSteps, tailSigmas: 3.8, minJCap: 4, ct);
        var treeF = BuildDeliveryOuTree(epochs, epochDt, alphaF, subSteps, tailSigmas: 3.8, minJCap: 4, ct);

        // Precompute step-level correlation for every delivery sub-step using Fréchet-Hoeffding 3x3 coupling.
        var totalSubSteps = epochs <= 1 ? 0 : (epochs - 1) * subSteps;
        var dtSub = epochDt / subSteps;
        var stepRho = new double[totalSubSteps];
        var covScale = OuCrossFactorScale(alphaP, alphaF, dtSub);
        for (var e = 0; e < epochs - 1; e++)
        {
            var rEpoch = rho[Math.Min(n - 1, (e + 1) * blockSize)];
            var rSub = Math.Clamp(rEpoch * covScale, -1.0, 1.0);
            for (var sub = 0; sub < subSteps; sub++)
                stepRho[e * subSteps + sub] = rSub;
        }

        // Fine correlated bivariate Gaussian midpoint lead quadrature at T_0.
        // Marked rho[0] is the terminal log-return correlation at T_0 (do not attenuate with OuCrossFactorScale over [0, T_0]).
        var t0 = tYears[0];
        var vLeadP = OuVariance(alphaP, t0);
        var vLeadF = OuVariance(alphaF, t0);
        var sqrtVLeadP = Math.Sqrt(vLeadP);
        var sqrtVLeadF = Math.Sqrt(vLeadF);
        var rhoLead = Math.Clamp(rho[0], -1.0, 1.0);
        var rhoLeadOrtho = Math.Sqrt(Math.Max(0.0, 1.0 - rhoLead * rhoLead));

        var (ghNodes, ghWeights) = epochs == 1
            ? LeadQuad2FSingle
            : (epochs <= 6 ? LeadQuad2FMedium : LeadQuad2FMulti);
        var leadSide = ghNodes.Length;
        var leadCount = leadSide * leadSide;
        var leadZp = new double[leadCount];
        var leadZf = new double[leadCount];
        var leadW = new double[leadCount];
        for (var a = 0; a < leadSide; a++)
        {
            for (var b = 0; b < leadSide; b++)
            {
                var idx = a * leadSide + b;
                leadZp[idx] = ghNodes[a];
                leadZf[idx] = rhoLead * ghNodes[a] + rhoLeadOrtho * ghNodes[b];
                leadW[idx] = ghWeights[a] * ghWeights[b];
            }
        }

        // Precompute exact discrete martingale drift calibration for P_t and F_t on every interval t.
        var intervalEpoch = new int[n];
        var pLeadFactor = new double[n][]; // [t][leadIdx]
        var fLeadFactor = new double[n][]; // [t][leadIdx]
        var pTermFactor = new double[n][]; // [t][nodeP]
        var fTermFactor = new double[n][]; // [t][nodeF]

        for (var t = 0; t < n; t++)
        {
            var e = t / blockSize;
            intervalEpoch[t] = e;
            var sIdx = treeP.EpochStepIndex[e];
            var epochElapsed = e * epochDt;

            // Power martingale factors (epoch-consistent decay matching treeP.EpochDiscreteVar[e])
            var decayP = alphaP <= 0.0 ? 1.0 : DeterministicBinary64.Exp(-alphaP * epochElapsed);
            var varP = decayP * decayP * vLeadP + treeP.EpochDiscreteVar[e];
            var invStdP = varP > 0.0 ? 1.0 / Math.Sqrt(varP) : 0.0;
            var sLeadP = sigP[t] * Math.Sqrt(tYears[t]) * decayP * sqrtVLeadP * invStdP;
            var sTermP = sigP[t] * Math.Sqrt(tYears[t]) * invStdP;

            var pLeadArr = new double[leadCount];
            var pLeadMean = 0.0;
            for (var q = 0; q < leadCount; q++)
            {
                var v = DeterministicBinary64.Exp(Math.Clamp(sLeadP * leadZp[q], -MaxLogArg, MaxLogArg));
                pLeadArr[q] = v;
                pLeadMean += leadW[q] * v;
            }
            for (var q = 0; q < leadCount; q++) pLeadArr[q] /= pLeadMean;

            var loP = treeP.MinIdx[sIdx];
            var wP = treeP.MaxIdx[sIdx] - loP + 1;
            var probsP = treeP.NodeProbs[sIdx];
            var pTermArr = new double[wP];
            var pTermMean = 0.0;
            for (var i = 0; i < wP; i++)
            {
                var v = DeterministicBinary64.Exp(Math.Clamp(sTermP * ((loP + i) * treeP.Dy), -MaxLogArg, MaxLogArg));
                pTermArr[i] = v;
                pTermMean += probsP[i] * v;
            }
            var pScale = pEff[t] / pTermMean;
            for (var i = 0; i < wP; i++) pTermArr[i] *= pScale;
            pLeadFactor[t] = pLeadArr;
            pTermFactor[t] = pTermArr;

            // Fuel martingale factors (epoch-consistent decay matching treeF.EpochDiscreteVar[e])
            var decayF = alphaF <= 0.0 ? 1.0 : DeterministicBinary64.Exp(-alphaF * epochElapsed);
            var varF = decayF * decayF * vLeadF + treeF.EpochDiscreteVar[e];
            var invStdF = varF > 0.0 ? 1.0 / Math.Sqrt(varF) : 0.0;
            var sLeadF = sigF[t] * Math.Sqrt(tYears[t]) * decayF * sqrtVLeadF * invStdF;
            var sTermF = sigF[t] * Math.Sqrt(tYears[t]) * invStdF;

            var fLeadArr = new double[leadCount];
            var fLeadMean = 0.0;
            for (var q = 0; q < leadCount; q++)
            {
                var v = DeterministicBinary64.Exp(Math.Clamp(sLeadF * leadZf[q], -MaxLogArg, MaxLogArg));
                fLeadArr[q] = v;
                fLeadMean += leadW[q] * v;
            }
            for (var q = 0; q < leadCount; q++) fLeadArr[q] /= fLeadMean;

            var loF = treeF.MinIdx[sIdx];
            var wF = treeF.MaxIdx[sIdx] - loF + 1;
            var probsF = treeF.NodeProbs[sIdx];
            var fTermArr = new double[wF];
            var fTermMean = 0.0;
            for (var j = 0; j < wF; j++)
            {
                var v = DeterministicBinary64.Exp(Math.Clamp(sTermF * ((loF + j) * treeF.Dy), -MaxLogArg, MaxLogArg));
                fTermArr[j] = v;
                fTermMean += probsF[j] * v;
            }
            var fScale = fEff[t] / fTermMean;
            for (var j = 0; j < wF; j++) fTermArr[j] *= fScale;
            fLeadFactor[t] = fLeadArr;
            fTermFactor[t] = fTermArr;
        }

        // Work budget check.
        var maxMarketNodes = 1;
        var maxLayer = 0; // node values before or after a decision
        long singleLeadEvals = 0;
        for (var t = 0; t < n; t++)
        {
            var sIdx = treeP.EpochStepIndex[intervalEpoch[t]];
            var wP = treeP.MaxIdx[sIdx] - treeP.MinIdx[sIdx] + 1;
            var wF = treeF.MaxIdx[sIdx] - treeF.MinIdx[sIdx] + 1;
            var mNodes = wP * wF;
            if (mNodes > maxMarketNodes) maxMarketNodes = mNodes;
            maxLayer = Math.Max(maxLayer, mNodes * Math.Max(graph.StateCounts[t], graph.StateCounts[t + 1]));
            singleLeadEvals += (long)mNodes * graph.StateCounts[t];
        }
        var totalEvals = singleLeadEvals * leadCount * (includeDetail && graph.OpeningChoices > 1 ? 2 : 1);
        if (totalEvals > MaximumDpEvaluations)
            throw new MarketDataException("thermal_toll_extrinsic_work",
                "The 2-factor correlated lattice exceeds its evaluation work bound. A short startup notice needs one price block per notice period. Use thermal_toll_2f_lsmc_v1, reduce dispatch levels or shorten the horizon.");

        // Precompute exact 3x3 Fréchet-Hoeffding joint probability tables per sub-step & (nodeP, nodeF).
        var jointSteps = new double[totalSubSteps][];
        for (var s = 0; s < totalSubSteps; s++)
        {
            var wP = treeP.MaxIdx[s] - treeP.MinIdx[s] + 1;
            var wF = treeF.MaxIdx[s] - treeF.MinIdx[s] + 1;
            var table = new double[wP * wF * 9];
            var trsP = treeP.Transitions[s];
            var trsF = treeF.Transitions[s];
            var rSub = stepRho[s];
            for (var i = 0; i < wP; i++)
            {
                var tp = trsP[i];
                for (var j = 0; j < wF; j++)
                {
                    var tf = trsF[j];
                    var offset = (i * wF + j) * 9;
                    ComputeFrechetHoeffding3x3(tp.Pd, tp.Pm, tp.Pu, tf.Pd, tf.Pm, tf.Pu, rSub, table.AsSpan(offset, 9));
                }
            }
            jointSteps[s] = table;
        }

        var expOutput = includeDetail ? new double[n] : null;
        var expEnergy = includeDetail ? new double[n] : null;
        var expFuel = includeDetail ? new double[n] : null;
        var expOnline = includeDetail ? new double[n] : null;
        var expStart = includeDetail ? new double[n] : null;

        DispatchPrice Price(int t, int q, int i, int j) =>
            new(pLeadFactor[t][q] * pTermFactor[t][i] - varCostEff[t], fLeadFactor[t][q] * fTermFactor[t][j]);

        var tables = graph.Transitions.Select((layer, t) => DispatchTable.Create(layer, graph.StateCounts[t + 1])).ToArray();

        // Load consecutive lead points into vector lanes. The last point fills any lanes left over.
        Vector<double> Lanes(double[] leadFactor, int first) =>
            new([.. Enumerable.Range(first, Vector<double>.Count).Select(q => leadFactor[Math.Min(q, leadCount - 1)])]);

        // Lead points share the lattice and differ only in price. Two buffers hold every layer from the
        // end of delivery back to its start. The trees never narrow, so a step between epochs fits as well.
        double[] EvaluateLeadPoints(int first, int[][][]? optActions)
        {
            var nextV = new Vector<double>[maxLayer];
            var curV = new Vector<double>[nextV.Length];

            for (var t = n - 1; t >= 0; t--)
            {
                var e = intervalEpoch[t];
                var sIdx = treeP.EpochStepIndex[e];
                var wP = treeP.MaxIdx[sIdx] - treeP.MinIdx[sIdx] + 1;
                var wF = treeF.MaxIdx[sIdx] - treeF.MinIdx[sIdx] + 1;
                if (t < n - 1 && intervalEpoch[t + 1] > e)
                    Propagate2FBackward(ref nextV, ref curV, sIdx, treeP.EpochStepIndex[e + 1], graph.StateCounts[t + 1], treeP, treeF, jointSteps);

                var table = tables[t];
                var payoffs = new Vector<double>[table.Payoffs.Length];
                var actions = optActions is null ? null : new int[optActions.Length][];
                for (var lane = 0; lane < actions?.Length; lane++)
                    optActions![lane][t] = actions[lane] = new int[wP * wF * table.States];
                var pLead = Lanes(pLeadFactor[t], first);
                var fLead = Lanes(fLeadFactor[t], first);
                var varCost = new Vector<double>(varCostEff[t]);
                // The prices of Price(), which the perfect-foresight benchmark reads.
                for (var i = 0; i < wP; i++)
                {
                    var netPower = pLead * pTermFactor[t][i] - varCost;
                    for (var j = 0; j < wF; j++)
                        table.Optimize(netPower, fLead * fTermFactor[t][j], i * wF + j, payoffs, nextV, curV, actions);
                }
                (nextV, curV) = (curV, nextV);
            }

            var roots = new double[graph.OpeningChoices * Vector<double>.Count];
            for (var s = 0; s < graph.OpeningChoices; s++) nextV[s].CopyTo(roots, s * Vector<double>.Count);
            return roots;
        }

        void Forward(int opening, double weight, int[][] optActions)
        {
            var prob = new double[graph.StateCounts[0]];
            prob[opening] = weight;
            for (var t = 0; t < n; t++)
            {
                var e = intervalEpoch[t];
                var sIdx = treeP.EpochStepIndex[e];
                var wP = treeP.MaxIdx[sIdx] - treeP.MinIdx[sIdx] + 1;
                var wF = treeF.MaxIdx[sIdx] - treeF.MinIdx[sIdx] + 1;
                var totalNodes = wP * wF;
                var sCount = graph.StateCounts[t];
                var nextSCount = graph.StateCounts[t + 1];
                var actions = optActions[t];
                var tTrans = graph.Transitions[t];
                var post = new double[totalNodes * nextSCount];

                for (var nodeIdx = 0; nodeIdx < totalNodes; nodeIdx++)
                {
                    var curOff = nodeIdx * sCount;
                    var postOff = nodeIdx * nextSCount;
                    for (var s = 0; s < sCount; s++)
                    {
                        var p = prob[curOff + s];
                        if (p <= 0.0) continue;
                        var tr = tTrans[s][actions[curOff + s]];
                        if (tr.Online)
                        {
                            expOutput![t] += p * tr.OutputMw;
                            expEnergy![t] += p * tr.EnergyMwh;
                            expFuel![t] += p * tr.TotalFuel;
                            expOnline![t] += p;
                            if (tr.Started) expStart![t] += p;
                        }
                        post[postOff + tr.NextState] += p;
                    }
                }

                if (t < n - 1 && intervalEpoch[t + 1] > e)
                    prob = Propagate2FForward(post, sIdx, treeP.EpochStepIndex[e + 1], nextSCount, treeP, treeF, jointSteps);
                else
                    prob = post;
            }
        }

        var totalPv = PriceLatticeOpenings(graph, leadW, Vector<double>.Count, EvaluateLeadPoints, Forward,
            includeDetail, ct, twoFactor: true);

        var expectedRows = ImmutableArray<ThermalTollExpectedInterval>.Empty;
        double sumEnergy = 0.0, sumFuel = 0.0, sumStarts = 0.0;
        if (includeDetail)
        {
            var b = ImmutableArray.CreateBuilder<ThermalTollExpectedInterval>(n);
            for (var t = 0; t < n; t++)
            {
                sumEnergy += expEnergy![t];
                sumFuel += expFuel![t];
                sumStarts += expStart![t];
                b.Add(BuildExpectedRow(intervals[t], heatRateD, expOutput![t], expEnergy[t], expFuel[t], expOnline![t], expStart[t]));
            }
            expectedRows = b.MoveToImmutable();
        }

        return new ThermalTollSolverOutput(
            DoubleToExact(totalPv, 12),
            intrinsicOpPv,
            suppliedOpPv,
            DoubleToExact(sumEnergy, 6),
            DoubleToExact(sumFuel, 6),
            DoubleToExact(sumStarts, 6),
            expectedRows,
            new ThermalTollExtrinsicWork(n, graph.DispatchLevels, graph.PeakStates, graph.TotalStates, epochs, leadCount, maxMarketNodes, totalEvals, 0, 0),
            () => LatticePerfectForesight(graph, leadW, blockSize, treeP, treeF, jointSteps, Price, ct));
    }

    // Offsets of the nine joint moves, in the order of their probabilities in a joint step table.
    private static void FindChildren(OneFactorOuStep power, OneFactorOuStep fuel, int nextLoP, int nextLoF, int nextWf,
        int stateCount, int[] child)
    {
        for (var k = 0; k < 9; k++)
        {
            var p = (k / 3) switch { 0 => power.ChildDown, 1 => power.ChildMid, _ => power.ChildUp };
            var f = (k % 3) switch { 0 => fuel.ChildDown, 1 => fuel.ChildMid, _ => fuel.ChildUp };
            child[k] = ((p - nextLoP) * nextWf + f - nextLoF) * stateCount;
        }
    }

    // Replace the values after an epoch by their expectation at its start. Each step reads one buffer and fills the other.
    private static void Propagate2FBackward(
        ref Vector<double>[] values, ref Vector<double>[] spare, int fromStep, int toStep, int stateCount,
        DeliveryOuTree treeP, DeliveryOuTree treeF, double[][] jointSteps)
    {
        var child = new int[9];
        for (var s = toStep - 1; s >= fromStep; s--)
        {
            var wP = treeP.MaxIdx[s] - treeP.MinIdx[s] + 1;
            var wF = treeF.MaxIdx[s] - treeF.MinIdx[s] + 1;
            var nextLoP = treeP.MinIdx[s + 1];
            var nextLoF = treeF.MinIdx[s + 1];
            var nextWf = treeF.MaxIdx[s + 1] - nextLoF + 1;
            var trsP = treeP.Transitions[s];
            var trsF = treeF.Transitions[s];
            var table = jointSteps[s];
            var next = values;
            var current = spare;

            for (var node = 0; node < wP * wF; node++)
            {
                FindChildren(trsP[node / wF], trsF[node % wF], nextLoP, nextLoF, nextWf, stateCount, child);
                var weights = node * 9;
                var target = node * stateCount;
                for (var st = 0; st < stateCount; st++)
                {
                    var sum = Vector<double>.Zero;
                    for (var k = 0; k < 9; k++) sum += table[weights + k] * next[child[k] + st];
                    current[target + st] = sum;
                }
            }
            (values, spare) = (current, next);
        }
    }

    private static double[] Propagate2FForward(
        double[] probs, int fromStep, int toStep, int stateCount,
        DeliveryOuTree treeP, DeliveryOuTree treeF, double[][] jointSteps)
    {
        var cur = probs;
        var child = new int[9];
        for (var s = fromStep; s < toStep; s++)
        {
            var wP = treeP.MaxIdx[s] - treeP.MinIdx[s] + 1;
            var wF = treeF.MaxIdx[s] - treeF.MinIdx[s] + 1;
            var nextLoP = treeP.MinIdx[s + 1];
            var nextWp = treeP.MaxIdx[s + 1] - nextLoP + 1;
            var nextLoF = treeF.MinIdx[s + 1];
            var nextWf = treeF.MaxIdx[s + 1] - nextLoF + 1;
            var trsP = treeP.Transitions[s];
            var trsF = treeF.Transitions[s];
            var table = jointSteps[s];
            var next = new double[nextWp * nextWf * stateCount];

            for (var node = 0; node < wP * wF; node++)
            {
                FindChildren(trsP[node / wF], trsF[node % wF], nextLoP, nextLoF, nextWf, stateCount, child);
                var weights = node * 9;
                var source = node * stateCount;
                for (var st = 0; st < stateCount; st++)
                {
                    var p = cur[source + st];
                    if (p <= 0.0) continue;
                    for (var k = 0; k < 9; k++) next[child[k] + st] += p * table[weights + k];
                }
            }
            cur = next;
        }
        return cur;
    }

    // =========================================================================
    // Model 3: 2-Factor Correlated Power + Fuel Deterministic-Seed Antithetic LSMC
    //   - Deterministic SplitMix64 + Marsaglia polar exact antithetic pairing (pure IEEE-754, zero libm)
    //   - Exact antithetic martingale drift matching on both power & fuel
    //   - Ridge-stabilized polynomial regression (order 1 or 2) trained on Pass 1 paths
    //   - Independent out-of-sample antithetic Pass 2 forward policy rollout (derived seed) for unbiased lower-bound PV & smooth CRN Greeks
    // =========================================================================
    internal sealed record TwoFactorPaths(double[][] Up, double[][] Uf, double[][] SpotP, double[][] SpotF);
    internal sealed record LsmcPolicy(int BasisOrder, double[][] Betas, int Opening);
    internal sealed record LsmcRollout(double[] PathPvs, double[]? Output, double[]? Energy,
        double[]? Fuel, double[]? Online, double[]? Starts);

    internal static TwoFactorPaths SimulateTwoFactorPaths(
        int n,
        int paths,
        long seed,
        double alphaP,
        double alphaF,
        double[] pEff,
        double[] fEff,
        double[] sigP,
        double[] sigF,
        double[] rho,
        double[] tYears,
        CancellationToken ct)
    {
        var half = paths / 2;
        var uP = new double[n][];
        var uF = new double[n][];
        var spotP = new double[n][];
        var spotF = new double[n][];
        var yP = new double[paths];
        var yF = new double[paths];

        var rng = unchecked((ulong)seed) ^ 0x9E3779B97F4A7C15UL;
        if (rng == 0) rng = 0xD1B54A32D192ED03UL;

        for (var t = 0; t < n; t++)
        {
            ct.ThrowIfCancellationRequested();
            var dt = t == 0 ? tYears[0] : tYears[t] - tYears[t - 1];
            var decayP = t == 0 ? 0.0 : (alphaP <= 0.0 ? 1.0 : DeterministicBinary64.Exp(-alphaP * dt));
            var decayF = t == 0 ? 0.0 : (alphaF <= 0.0 ? 1.0 : DeterministicBinary64.Exp(-alphaF * dt));
            var stdStepP = Math.Sqrt(OuVariance(alphaP, dt));
            var stdStepF = Math.Sqrt(OuVariance(alphaF, dt));
            // Marked rho[0] is the terminal log-return correlation at T_0 (no OuCrossFactorScale attenuation on lead).
            var rStep = t == 0
                ? Math.Clamp(rho[0], -1.0, 1.0)
                : Math.Clamp(rho[t] * OuCrossFactorScale(alphaP, alphaF, dt), -1.0, 1.0);
            var rStepOrtho = Math.Sqrt(Math.Max(0.0, 1.0 - rStep * rStep));

            var invStdTotalP = 1.0 / Math.Sqrt(OuVariance(alphaP, tYears[t]));
            var invStdTotalF = 1.0 / Math.Sqrt(OuVariance(alphaF, tYears[t]));
            var spSqrtT = sigP[t] * Math.Sqrt(tYears[t]);
            var sfSqrtT = sigF[t] * Math.Sqrt(tYears[t]);

            var uPt = new double[paths];
            var uFt = new double[paths];
            var sPt = new double[paths];
            var sFt = new double[paths];

            for (var pair = 0; pair < half; pair++)
            {
                var (z1, z2) = NextNormalPair(ref rng);
                var eP = z1;
                var eF = rStep * z1 + rStepOrtho * z2;

                var m0 = 2 * pair;
                var m1 = m0 + 1;
                yP[m0] = decayP * yP[m0] + stdStepP * eP;
                yF[m0] = decayF * yF[m0] + stdStepF * eF;
                yP[m1] = decayP * yP[m1] - stdStepP * eP;
                yF[m1] = decayF * yF[m1] - stdStepF * eF;

                var up0 = yP[m0] * invStdTotalP;
                var uf0 = yF[m0] * invStdTotalF;
                var up1 = yP[m1] * invStdTotalP;
                var uf1 = yF[m1] * invStdTotalF;
                uPt[m0] = up0; uFt[m0] = uf0;
                uPt[m1] = up1; uFt[m1] = uf1;

                sPt[m0] = DeterministicBinary64.Exp(Math.Clamp(spSqrtT * up0, -MaxLogArg, MaxLogArg));
                sFt[m0] = DeterministicBinary64.Exp(Math.Clamp(sfSqrtT * uf0, -MaxLogArg, MaxLogArg));
                sPt[m1] = DeterministicBinary64.Exp(Math.Clamp(spSqrtT * up1, -MaxLogArg, MaxLogArg));
                sFt[m1] = DeterministicBinary64.Exp(Math.Clamp(sfSqrtT * uf1, -MaxLogArg, MaxLogArg));
            }

            var sumExpP = DeterministicBinary64.CanonicalSum(sPt);
            var sumExpF = DeterministicBinary64.CanonicalSum(sFt);
            var scaleP = pEff[t] * paths / sumExpP;
            var scaleF = fEff[t] * paths / sumExpF;
            for (var m = 0; m < paths; m++)
            {
                sPt[m] *= scaleP;
                sFt[m] *= scaleF;
            }

            uP[t] = uPt;
            uF[t] = uFt;
            spotP[t] = sPt;
            spotF[t] = sFt;
        }

        return new(uP, uF, spotP, spotF);
    }

    private static ThermalTollSolverOutput SolveTwoFactorLsmc(
        ThermalStateGraph graph,
        ThermalTollTwoFactorLsmcParameters parameters,
        ImmutableArray<ThermalTollResolvedIntervalInputs> intervals,
        double[] pEff,
        double[] fEff,
        double[] varCostEff,
        double[] sigP,
        double[] sigF,
        double[] rho,
        double[] tYears,
        double heatRateD,
        ExactDecimal intrinsicOpPv,
        ExactDecimal suppliedOpPv,
        bool includeDetail,
        CancellationToken ct)
    {
        var n = graph.Intervals;
        var paths = parameters.PathCount;
        var basisOrder = parameters.BasisOrder;
        var alphaP = DeterministicBinary64.FromExact(parameters.PowerMeanReversionRate);
        var alphaF = DeterministicBinary64.FromExact(parameters.FuelMeanReversionRate);

        var totalEvals = (long)paths * (graph.TotalStates + n);
        if (totalEvals > MaximumDpEvaluations)
            throw new MarketDataException("thermal_toll_extrinsic_work",
                "The 2-factor LSMC simulation exceeds its evaluation work bound; reduce path count, dispatch levels or horizon.");

        var training = SimulateTwoFactorPaths(
            n, paths, parameters.Seed, alphaP, alphaF, pEff, fEff, sigP, sigF, rho, tYears, ct);
        var policy = TrainLsmc(graph, training, varCostEff, basisOrder, ct);

        // Freeze the policy before drawing independent antithetic paths for the forward pass.
        var evalSeed = parameters.Seed ^ 0x517CC1B727220A95L;
        var evaluation = SimulateTwoFactorPaths(
            n, paths, evalSeed, alphaP, alphaF, pEff, fEff, sigP, sigF, rho, tYears, ct);
        var (pathPvs, expOutput, expEnergy, expFuel, expOnline, expStart) =
            EvaluateLsmc(graph, evaluation, varCostEff, policy, includeDetail, ct);
        var invPaths = 1.0 / paths;

        var sumPv = DeterministicBinary64.CanonicalSum(pathPvs);
        var expectedRows = ImmutableArray<ThermalTollExpectedInterval>.Empty;
        double sumEnergy = 0.0, sumFuel = 0.0, sumStarts = 0.0;
        if (includeDetail)
        {
            var b = ImmutableArray.CreateBuilder<ThermalTollExpectedInterval>(n);
            for (var t = 0; t < n; t++)
            {
                var o = expOutput![t] * invPaths;
                var e = expEnergy![t] * invPaths;
                var f = expFuel![t] * invPaths;
                var on = expOnline![t] * invPaths;
                var st = expStart![t] * invPaths;
                sumEnergy += e;
                sumFuel += f;
                sumStarts += st;
                b.Add(BuildExpectedRow(intervals[t], heatRateD, o, e, f, on, st));
            }
            expectedRows = b.MoveToImmutable();
        }

        return new ThermalTollSolverOutput(
            DoubleToExact(sumPv * invPaths, 12),
            intrinsicOpPv,
            suppliedOpPv,
            DoubleToExact(sumEnergy, 6),
            DoubleToExact(sumFuel, 6),
            DoubleToExact(sumStarts, 6),
            expectedRows,
            new ThermalTollExtrinsicWork(n, graph.DispatchLevels, graph.PeakStates, graph.TotalStates, n, 0, paths, totalEvals, paths, basisOrder),
            () => SimulationPerfectForesight(graph, evaluation, varCostEff, ct));
    }

    internal static LsmcPolicy TrainLsmc(ThermalStateGraph graph, TwoFactorPaths training,
        double[] varCostEff, int basisOrder, CancellationToken ct)
    {
        var (uP, uF, spotP, spotF) = training;
        var n = graph.Intervals;
        var paths = spotP[0].Length;
        var basisDim = basisOrder == 1 ? 3 : 6;
        // Store beta[t][nextState * basisDim + b] for t = 0 .. n-2 for out-of-sample forward policy rollout.
        var betas = new double[n][];
        var nextValues = new double[paths * graph.StateCounts[n]]; // terminal values = 0
        var features = new double[basisDim];
        var xtx = new double[basisDim * basisDim];
        var chol = new double[basisDim * basisDim];

        for (var t = n - 1; t >= 0; t--)
        {
            ct.ThrowIfCancellationRequested();
            var sCount = graph.StateCounts[t];
            var nextSCount = graph.StateCounts[t + 1];
            var sPt = spotP[t];
            var sFt = spotF[t];
            var varC = varCostEff[t];
            var tTrans = graph.Transitions[t];
            var curValues = new double[paths * sCount];

            if (t == n - 1)
            {
                // Exact terminal decision (continuation = 0 identically).
                for (var m = 0; m < paths; m++)
                {
                    var netP = sPt[m] - varC;
                    var fP = sFt[m];
                    var mOff = m * sCount;
                    for (var s = 0; s < sCount; s++)
                    {
                        var trs = tTrans[s];
                        var best = double.NegativeInfinity;
                        for (var a = 0; a < trs.Length; a++)
                        {
                            var tr = trs[a];
                            var val = tr.Online ? netP * tr.EnergyMwh - fP * tr.TotalFuel : 0.0;
                            if (val > best) best = val;
                        }
                        curValues[mOff + s] = best;
                    }
                }
            }
            else
            {
                // Factorize (X_t^T X_t + lambda * I) ONCE per interval t and solve for all nextSCount states!
                var uPt = uP[t];
                var uFt = uF[t];
                Array.Clear(xtx);
                for (var m = 0; m < paths; m++)
                {
                    FillBasis(uPt[m], uFt[m], basisOrder, features);
                    for (var r = 0; r < basisDim; r++)
                    {
                        var fr = features[r];
                        for (var c = 0; c <= r; c++)
                            xtx[r * basisDim + c] += fr * features[c];
                    }
                }
                for (var r = 0; r < basisDim; r++)
                {
                    xtx[r * basisDim + r] += RidgeLambda * paths;
                    for (var c = r + 1; c < basisDim; c++)
                        xtx[r * basisDim + c] = xtx[c * basisDim + r];
                }
                CholeskyFactor(xtx, chol, basisDim);

                var tBeta = new double[nextSCount * basisDim];
                var xty = new double[basisDim];
                var fittedCont = new double[paths * nextSCount];

                for (var ns = 0; ns < nextSCount; ns++)
                {
                    Array.Clear(xty);
                    for (var m = 0; m < paths; m++)
                    {
                        var yVal = nextValues[m * nextSCount + ns];
                        FillBasis(uPt[m], uFt[m], basisOrder, features);
                        for (var b = 0; b < basisDim; b++)
                            xty[b] += features[b] * yVal;
                    }
                    var betaSpan = tBeta.AsSpan(ns * basisDim, basisDim);
                    CholeskySolve(chol, xty, betaSpan, basisDim);

                    for (var m = 0; m < paths; m++)
                    {
                        FillBasis(uPt[m], uFt[m], basisOrder, features);
                        var est = 0.0;
                        for (var b = 0; b < basisDim; b++) est += betaSpan[b] * features[b];
                        fittedCont[m * nextSCount + ns] = est;
                    }
                }
                betas[t] = tBeta;

                // Choose action using FITTED continuation, record REALIZED path value.
                for (var m = 0; m < paths; m++)
                {
                    var netP = sPt[m] - varC;
                    var fP = sFt[m];
                    var mOff = m * sCount;
                    var nOff = m * nextSCount;
                    for (var s = 0; s < sCount; s++)
                    {
                        var trs = tTrans[s];
                        var bestScore = double.NegativeInfinity;
                        var bestPayoff = 0.0;
                        var bestNext = 0;
                        for (var a = 0; a < trs.Length; a++)
                        {
                            var tr = trs[a];
                            var payoff = tr.Online ? netP * tr.EnergyMwh - fP * tr.TotalFuel : 0.0;
                            var score = payoff + fittedCont[nOff + tr.NextState];
                            if (score > bestScore)
                            {
                                bestScore = score;
                                bestPayoff = payoff;
                                bestNext = tr.NextState;
                            }
                        }
                        curValues[mOff + s] = bestPayoff + nextValues[nOff + bestNext];
                    }
                }
            }

            nextValues = curValues;
        }

        // At valuation there are no observed price factors. Compare training
        // means once and freeze the same opening choice for every held-out path.
        var openingValues = new double[graph.OpeningChoices];
        if (graph.OpeningChoices > 1)
        {
            for (int m = 0; m < paths; m++)
                for (int s = 0; s < openingValues.Length; s++)
                    openingValues[s] += nextValues[m * graph.StateCounts[0] + s];
        }
        return new(basisOrder, betas, BestOpening(openingValues));
    }

    internal static LsmcRollout EvaluateLsmc(ThermalStateGraph graph, TwoFactorPaths evaluation,
        double[] varCostEff, LsmcPolicy policy, bool includeDetail, CancellationToken ct)
    {
        var (evalUp, evalUf, evalSpotP, evalSpotF) = evaluation;
        var (basisOrder, betas, opening) = policy;
        var basisDim = basisOrder == 1 ? 3 : 6;
        var features = new double[basisDim];
        var n = graph.Intervals;
        var paths = evalSpotP[0].Length;
        var pathStates = new int[paths];
        Array.Fill(pathStates, opening);
        var pathPvs = new double[paths];
        var expOutput = includeDetail ? new double[n] : null;
        var expEnergy = includeDetail ? new double[n] : null;
        var expFuel = includeDetail ? new double[n] : null;
        var expOnline = includeDetail ? new double[n] : null;
        var expStart = includeDetail ? new double[n] : null;

        for (var t = 0; t < n; t++)
        {
            ct.ThrowIfCancellationRequested();
            var sPt = evalSpotP[t];
            var sFt = evalSpotF[t];
            var uPt = evalUp[t];
            var uFt = evalUf[t];
            var varC = varCostEff[t];
            var tTrans = graph.Transitions[t];
            var tBeta = betas[t];

            for (var m = 0; m < paths; m++)
            {
                var s = pathStates[m];
                var trs = tTrans[s];
                var netP = sPt[m] - varC;
                var fP = sFt[m];
                if (tBeta is not null) FillBasis(uPt[m], uFt[m], basisOrder, features);

                var bestScore = double.NegativeInfinity;
                var bestIdx = 0;
                var bestPayoff = 0.0;
                for (var a = 0; a < trs.Length; a++)
                {
                    var tr = trs[a];
                    var payoff = tr.Online ? netP * tr.EnergyMwh - fP * tr.TotalFuel : 0.0;
                    var cont = 0.0;
                    if (tBeta is not null)
                    {
                        var bOff = tr.NextState * basisDim;
                        for (var b = 0; b < basisDim; b++) cont += tBeta[bOff + b] * features[b];
                    }
                    var score = payoff + cont;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestIdx = a;
                        bestPayoff = payoff;
                    }
                }

                var chosen = trs[bestIdx];
                pathPvs[m] += bestPayoff;
                pathStates[m] = chosen.NextState;
                if (includeDetail && chosen.Online)
                {
                    expOutput![t] += chosen.OutputMw;
                    expEnergy![t] += chosen.EnergyMwh;
                    expFuel![t] += chosen.TotalFuel;
                    expOnline![t] += 1.0;
                    if (chosen.Started) expStart![t] += 1.0;
                }
            }
        }

        return new(pathPvs, expOutput, expEnergy, expFuel, expOnline, expStart);
    }

    // =========================================================================
    // Numerical Utilities (OU moments, Gaussian midpoint quadrature, SplitMix64, Cholesky OLS)
    // All transcendental calls use DeterministicBinary64 (pure IEEE-754, cross-architecture deterministic).
    // =========================================================================
    private static double OuVariance(double alpha, double dt)
    {
        if (dt <= 0.0) return 0.0;
        if (alpha <= 0.0) return dt;
        var x = 2.0 * alpha * dt;
        if (x < 1e-6) return dt * (1.0 - 0.5 * x + x * x / 6.0 - x * x * x / 24.0);
        return (1.0 - DeterministicBinary64.Exp(-x)) / (2.0 * alpha);
    }

    private static double OuCrossFactorScale(double alphaP, double alphaF, double dt)
    {
        if (dt <= 0.0) return 1.0;
        if (alphaP == alphaF) return 1.0;
        var sum = alphaP + alphaF;
        var x = sum * dt;
        var cross = x < 1e-6
            ? dt * (1.0 - 0.5 * x + x * x / 6.0 - x * x * x / 24.0)
            : (1.0 - DeterministicBinary64.Exp(-x)) / sum;
        var denom = Math.Sqrt(OuVariance(alphaP, dt) * OuVariance(alphaF, dt));
        return denom > 0.0 ? Math.Clamp(cross / denom, 0.0, 1.0) : 1.0;
    }

    private static (double[] Nodes, double[] Weights) BuildNormalMidpointQuadrature(int n, double halfWidth)
    {
        // Symmetric uniform midpoint rule on [-L, +L] weighted by standard normal pdf phi(x),
        // scaled to exact unit variance (mean = 0 identically, Poisson-summation accuracy on kinked option payoffs).
        var h = 2.0 * halfWidth / n;
        var nodes = new double[n];
        var weights = new double[n];
        var wSum = 0.0;
        for (var i = 0; i < n; i++)
        {
            var x = -halfWidth + (i + 0.5) * h;
            var w = DeterministicBinary64.Exp(-0.5 * x * x);
            nodes[i] = x;
            weights[i] = w;
            wSum += w;
        }
        var varRaw = 0.0;
        for (var i = 0; i < n; i++)
        {
            weights[i] /= wSum;
            varRaw += weights[i] * nodes[i] * nodes[i];
        }
        var invStd = 1.0 / Math.Sqrt(varRaw);
        for (var i = 0; i < n; i++) nodes[i] *= invStd;
        return (nodes, weights);
    }

    private static void FillBasis(double uP, double uF, int order, double[] dst)
    {
        dst[0] = 1.0;
        dst[1] = uP;
        dst[2] = uF;
        if (order == 2)
        {
            dst[3] = uP * uP;
            dst[4] = uP * uF;
            dst[5] = uF * uF;
        }
    }

    private static void CholeskyFactor(double[] a, double[] l, int dim)
    {
        Array.Clear(l);
        for (var i = 0; i < dim; i++)
        {
            for (var j = 0; j <= i; j++)
            {
                var sum = a[i * dim + j];
                for (var k = 0; k < j; k++)
                    sum -= l[i * dim + k] * l[j * dim + k];
                l[i * dim + j] = i == j
                    ? Math.Sqrt(Math.Max(1e-30, sum))
                    : sum / l[j * dim + j];
            }
        }
    }

    private static void CholeskySolve(double[] l, double[] b, Span<double> x, int dim)
    {
        Span<double> y = stackalloc double[dim];
        for (var i = 0; i < dim; i++)
        {
            var sum = b[i];
            for (var k = 0; k < i; k++) sum -= l[i * dim + k] * y[k];
            y[i] = sum / l[i * dim + i];
        }
        for (var i = dim - 1; i >= 0; i--)
        {
            var sum = y[i];
            for (var k = i + 1; k < dim; k++) sum -= l[k * dim + i] * x[k];
            x[i] = sum / l[i * dim + i];
        }
    }

    private static ulong NextSplitMix64(ref ulong state)
    {
        state = unchecked(state + 0x9E3779B97F4A7C15UL);
        var z = state;
        z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
        z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
        return z ^ (z >> 31);
    }

    private static double NextUniformOpen01(ref ulong state)
    {
        const double Inv = 1.0 / 9007199254740992.0; // 2^-53
        var bits = NextSplitMix64(ref state) >> 11;
        return (bits + 0.5) * Inv;
    }

    // Marsaglia polar method using pure IEEE-754 arithmetic + DeterministicBinary64.Log (zero libm sin/cos).
    private static (double Z1, double Z2) NextNormalPair(ref ulong state)
    {
        while (true)
        {
            var u = 2.0 * NextUniformOpen01(ref state) - 1.0;
            var v = 2.0 * NextUniformOpen01(ref state) - 1.0;
            var s = u * u + v * v;
            if (s > 0.0 && s < 1.0)
            {
                var scale = Math.Sqrt(-2.0 * DeterministicBinary64.Log(s) / s);
                return (u * scale, v * scale);
            }
        }
    }

    private static ThermalTollExpectedInterval BuildExpectedRow(
        ThermalTollResolvedIntervalInputs row,
        double heatRateD,
        double expOutputMw,
        double expEnergyMwh,
        double expFuel,
        double expOnlineProb,
        double expStartProb)
    {
        var fp = DeterministicBinary64.FromExact(row.ForwardPowerPrice);
        var ff = DeterministicBinary64.FromExact(row.ForwardFuelPrice);
        var vc = DeterministicBinary64.FromExact(row.VariableCostPerMwh);
        var spark = fp - heatRateD * ff - vc;
        return new ThermalTollExpectedInterval(
            row.Spec.Interval,
            DoubleToExact(expOutputMw, 6),
            DoubleToExact(expEnergyMwh, 6),
            DoubleToExact(expFuel, 6),
            DoubleToExact(Math.Clamp(expOnlineProb, 0.0, 1.0), 6),
            DoubleToExact(Math.Clamp(expStartProb, 0.0, 1.0), 6),
            row.Spec.Available.Amount,
            row.ForwardPowerPrice,
            row.ForwardFuelPrice,
            DoubleToExact(spark, 6),
            row.PowerVolatility.ToExact(),
            row.FuelVolatility.ToExact(),
            row.PowerFuelCorrelation.ToExact());
    }

    private static ExactDecimal DoubleToExact(double value, int decimals)
    {
        if (!double.IsFinite(value) || Math.Abs(value) >= 1e24)
            throw new MarketDataException("thermal_toll_extrinsic_numeric",
                "The thermal tolling stochastic solver produced a non-finite or out-of-range value.");
        if (value == 0.0) return default;
        var bits = BitConverter.DoubleToUInt64Bits(value);
        var exponent = (int)((bits >> 52) & 2047);
        var mantissa = new BigInteger(bits & 0xfffffffffffffUL);
        if (exponent != 0) mantissa += BigInteger.One << 52;
        var power = exponent == 0 ? -1074 : exponent - 1075;
        var targetScale = BigInteger.Pow(10, decimals);
        var n = mantissa * targetScale;
        var denom = BigInteger.One;
        if (power >= 0) n <<= power; else denom <<= -power;
        var rounded = IntegerRounding.RoundQuotient(n, denom, MidpointRounding.ToEven);
        if (rounded.IsZero) return default;
        var working = rounded * (ExactDecimal.WorkingScale / targetScale);
        try
        {
            return ExactDecimal.FromScaled((bits >> 63) == 0 ? working : -working);
        }
        catch (Exception ex) when (ex is OverflowException or ArgumentOutOfRangeException)
        {
            throw new MarketDataException("thermal_toll_extrinsic_numeric",
                "The thermal tolling stochastic solver exceeded its exact decimal range.");
        }
    }
}
