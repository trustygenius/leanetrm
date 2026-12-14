using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData.Options;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Power.Structured;

/// <summary>
/// Deterministic stochastic optimization solvers for booked battery energy storage rights
/// (D512 Increment 8 Slice 8D / D579):
/// - Exact Deterministic Bellman Intrinsic DP (baseline for all three models)
/// - 1-Factor Forward-Calibrated Arithmetic OU (Hull-White) Trinomial Lattice DP
/// - 2-Factor Short/Long Mean-Reverting Seeded Antithetic Out-of-Sample LSMC
/// - Rolling Intrinsic + Intraday/Inter-Period Spread Option Basket (Bachelier / Kirk)
/// All exponentials, logs, normals and summations use DeterministicBinary64 / Marsaglia polar
/// / LatticeDecimal for cross-platform bit-reproducibility.
/// </summary>
internal static class BatteryExtrinsicSolvers
{
    private const double Eps = 1e-10;
    private const double NegInf = -1e200;
    private const double MaxRepresentableDouble = 1e24;
    private const int OneFactorMaxEpochs = 48;
    private const int MaxWorkStates = 50_000_000;
    private const long OutOfSampleSeedMask = 0x517CC1B727220A95L;

    internal sealed record PreparedInputs(
        BatteryResource Resource,
        BatteryState OpeningState,
        BatteryTerminalConstraint Terminal,
        BatteryThroughputConstraint Throughput,
        ImmutableArray<BatteryExtrinsicIntervalSpec> Intervals,
        ExactDecimal VariableCostPerMwh,
        double[] DischargeForwards,
        double[] ChargeForwards,
        double[] DischargeVols,
        double[] ChargeVols,
        double[] PairCorrelations,
        int[] DischargeCurveIndex,
        int[] ChargeCurveIndex,
        double[] CrossCurveMonthCorrelations,
        double[] DischargeDiscounts,
        double[] ChargeDiscounts,
        double[] ThroughputDiscounts,
        double[] IntervalStartYears,
        double[] IntervalHours,
        double[] MaxChargeMwh,
        double[] MaxDischargeMwh,
        double[] AvailableFractions,
        bool HasFloatingDischarge,
        bool HasFloatingCharge,
        bool DistinctFloatingCurves,
        double EtaCharge,
        double EtaDischarge,
        double MinSoc,
        double MaxSoc,
        double OpeningSoc,
        double TerminalMinSoc,
        double TerminalMaxSoc,
        double OpeningThroughput,
        double? MaxThroughput,
        double VariableCost);

    internal sealed record BatteryStateGraph(
        double[] SocGrid,
        double[] ThroughputGrid,
        int OpeningSocIndex,
        int OpeningTpIndex,
        bool[] TerminalSocAllowed,
        bool[,,] Reachable, // [t=0..N, s, u]
        int PeakPhysicalStates,
        int TotalPhysicalStates);

    internal sealed record IntrinsicDpResult(
        double OperatingPv,
        double DegradationCost,
        double TotalChargeMwh,
        double TotalDischargeMwh,
        double TotalThroughputMwh,
        double ClosingSocMwh,
        double[] ChargeMwh,
        double[] DischargeMwh,
        double[] OpeningSocMwh,
        double[] ClosingSocMwhArray,
        double[] CumulativeThroughputMwh,
        double[] IntervalDegradationCost,
        int[] PolicySocPath);

    internal sealed record SolverOutput(
        double OperatingPv,
        double IntrinsicOperatingPv,
        double ExpectedDegradationCost,
        double IntrinsicDegradationCost,
        double ExpectedTotalChargeMwh,
        double ExpectedTotalDischargeMwh,
        double ExpectedTotalThroughputMwh,
        double ExpectedClosingSocMwh,
        double[] ExpectedChargeMwh,
        double[] ExpectedDischargeMwh,
        double[] ExpectedOpeningSocMwh,
        double[] ExpectedClosingSocMwhArray,
        double[] ExpectedThroughputMwh,
        double[] ExpectedIntervalDegradation,
        ImmutableArray<BatterySpreadBasketLeg> SpreadBasket,
        BatteryExtrinsicWork Work);

    internal static BatteryStateGraph BuildStateGraph(PreparedInputs input, int socLevels, int throughputLevels)
    {
        var n = input.Intervals.Length;
        var uncapped = input.Throughput.Policy == BatteryThroughputPolicy.Uncapped;
        if (uncapped && throughputLevels != 1)
            throw new MarketDataException("battery_extrinsic_policy",
                "An uncapped battery throughput policy requires throughputLevels = 1.");
        if (!uncapped && input.MaxThroughput is { } maxTp && maxTp > input.OpeningThroughput + Eps && throughputLevels < 2)
            throw new MarketDataException("battery_extrinsic_policy",
                "A capped battery throughput policy with remaining budget requires throughputLevels between 2 and 17.");

        // Build anchored SoC grid preserving min, max, opening, and terminal bounds exactly.
        var socCandidates = new List<double>(socLevels + 4);
        var span = input.MaxSoc - input.MinSoc;
        if (span <= Eps)
        {
            socCandidates.Add(input.MinSoc);
        }
        else
        {
            for (var i = 0; i < socLevels; i++)
                socCandidates.Add(input.MinSoc + span * i / (socLevels - 1));
            socCandidates.Add(input.OpeningSoc);
            socCandidates.Add(input.TerminalMinSoc);
            socCandidates.Add(input.TerminalMaxSoc);
        }
        socCandidates.Sort();
        var socGrid = DeduplicateSorted(socCandidates, 1e-9);
        var sCount = socGrid.Length;

        var openSocIdx = FindExactIndex(socGrid, input.OpeningSoc);
        var termAllowed = new bool[sCount];
        for (var s = 0; s < sCount; s++)
            termAllowed[s] = socGrid[s] >= input.TerminalMinSoc - 1e-8 && socGrid[s] <= input.TerminalMaxSoc + 1e-8;

        // Build throughput grid.
        double[] tpGrid;
        if (uncapped || input.MaxThroughput is not { } cap || cap <= input.OpeningThroughput + Eps)
        {
            tpGrid = [input.OpeningThroughput];
        }
        else
        {
            var tpCount = Math.Max(2, throughputLevels);
            tpGrid = new double[tpCount];
            var rem = cap - input.OpeningThroughput;
            for (var u = 0; u < tpCount; u++)
                tpGrid[u] = input.OpeningThroughput + rem * u / (tpCount - 1);
        }
        var uCount = tpGrid.Length;
        const long maxStateGraphEntries = 5_000_000;
        if ((long)(n + 1) * sCount * uCount > maxStateGraphEntries)
            throw new MarketDataException("battery_extrinsic_work",
                $"Battery state graph ({(long)(n + 1) * sCount * uCount:N0} entries) exceeds the safety ceiling ({maxStateGraphEntries:N0}). Reduce horizon length, socLevels, or throughputLevels.");

        // Forward reachability from (0, openSocIdx, 0).
        var fwd = new bool[n + 1, sCount, uCount];
        fwd[0, openSocIdx, 0] = true;
        for (var t = 0; t < n; t++)
        {
            var maxChg = input.MaxChargeMwh[t];
            var maxDis = input.MaxDischargeMwh[t];
            for (var s = 0; s < sCount; s++)
            {
                for (var u = 0; u < uCount; u++)
                {
                    if (!fwd[t, s, u]) continue;
                    var e = socGrid[s];
                    var tp = tpGrid[u];
                    for (var ns = 0; ns < sCount; ns++)
                    {
                        if (!TryTransition(e, socGrid[ns], input.EtaCharge, input.EtaDischarge, maxChg, maxDis, tp, input.MaxThroughput, out _, out _, out var dTp))
                            continue;
                        if (uCount == 1)
                        {
                            fwd[t + 1, ns, 0] = true;
                        }
                        else
                        {
                            var nextTp = tp + dTp;
                            LocateThroughputBracket(tpGrid, nextTp, out var u0, out var u1, out _);
                            fwd[t + 1, ns, u0] = true;
                            fwd[t + 1, ns, u1] = true;
                        }
                    }
                }
            }
        }

        // Backward reachability from feasible terminal states.
        var bwd = new bool[n + 1, sCount, uCount];
        for (var s = 0; s < sCount; s++)
        {
            if (!termAllowed[s]) continue;
            for (var u = 0; u < uCount; u++)
                bwd[n, s, u] = true;
        }
        for (var t = n - 1; t >= 0; t--)
        {
            var maxChg = input.MaxChargeMwh[t];
            var maxDis = input.MaxDischargeMwh[t];
            for (var s = 0; s < sCount; s++)
            {
                var e = socGrid[s];
                for (var u = 0; u < uCount; u++)
                {
                    var tp = tpGrid[u];
                    var ok = false;
                    for (var ns = 0; ns < sCount; ns++)
                    {
                        if (!TryTransition(e, socGrid[ns], input.EtaCharge, input.EtaDischarge, maxChg, maxDis, tp, input.MaxThroughput, out _, out _, out var dTp))
                            continue;
                        if (uCount == 1)
                        {
                            if (bwd[t + 1, ns, 0]) { ok = true; break; }
                        }
                        else
                        {
                            LocateThroughputBracket(tpGrid, tp + dTp, out var u0, out var u1, out var w1);
                            var feasibleNext = (w1 <= Eps && bwd[t + 1, ns, u0]) ||
                                               (w1 >= 1.0 - Eps && bwd[t + 1, ns, u1]) ||
                                               (bwd[t + 1, ns, u0] && bwd[t + 1, ns, u1]);
                            if (feasibleNext) { ok = true; break; }
                        }
                    }
                    bwd[t, s, u] = ok;
                }
            }
        }

        if (!bwd[0, openSocIdx, 0])
            throw new MarketDataException("battery_extrinsic_infeasible",
                "No feasible battery dispatch path exists from the opening stored energy to the terminal stored-energy bounds within the facility power and throughput limits.");

        var reachable = new bool[n + 1, sCount, uCount];
        var peak = 0;
        var total = 0;
        for (var t = 0; t <= n; t++)
        {
            var count = 0;
            for (var s = 0; s < sCount; s++)
                for (var u = 0; u < uCount; u++)
                {
                    var r = fwd[t, s, u] && bwd[t, s, u];
                    reachable[t, s, u] = r;
                    if (r) count++;
                }
            if (count > peak) peak = count;
            total += count;
        }

        return new BatteryStateGraph(socGrid, tpGrid, openSocIdx, 0, termAllowed, reachable, peak, total);
    }

    internal static IntrinsicDpResult SolveIntrinsicDp(
        PreparedInputs input,
        BatteryStateGraph graph,
        BatteryDegradationPolicy degradation)
    {
        var n = input.Intervals.Length;
        var sCount = graph.SocGrid.Length;
        var uCount = graph.ThroughputGrid.Length;
        var hurdleOnly = degradation.Mode == BatteryDegradationPolicy.LinearThroughput &&
                         degradation.ValuationMode == BatteryDegradationPolicy.ValuationDispatchHurdleOnly;

        var vObjNext = new double[sCount, uCount];
        var vCashNext = new double[sCount, uCount];
        var vDegNext = new double[sCount, uCount];
        for (var s = 0; s < sCount; s++)
            for (var u = 0; u < uCount; u++)
            {
                var ok = graph.Reachable[n, s, u] && graph.TerminalSocAllowed[s];
                vObjNext[s, u] = ok ? 0.0 : NegInf;
                vCashNext[s, u] = ok ? 0.0 : NegInf;
                vDegNext[s, u] = 0.0;
            }

        var vObjTable = new double[n + 1][,];
        vObjTable[n] = vObjNext;

        var degParsed = ParsedDegradation.Parse(degradation);

        for (var t = n - 1; t >= 0; t--)
        {
            var vObjCurr = new double[sCount, uCount];
            var vCashCurr = new double[sCount, uCount];
            var vDegCurr = new double[sCount, uCount];
            var pDis = input.DischargeForwards[t];
            var pChg = input.ChargeForwards[t];
            var dfDis = input.DischargeDiscounts[t];
            var dfChg = input.ChargeDiscounts[t];
            var dfVar = input.ThroughputDiscounts[t];
            var maxChg = input.MaxChargeMwh[t];
            var maxDis = input.MaxDischargeMwh[t];

            for (var s = 0; s < sCount; s++)
            {
                var e = graph.SocGrid[s];
                for (var u = 0; u < uCount; u++)
                {
                    if (!graph.Reachable[t, s, u])
                    {
                        vObjCurr[s, u] = NegInf;
                        vCashCurr[s, u] = NegInf;
                        continue;
                    }
                    var tp = graph.ThroughputGrid[u];
                    var bestObj = NegInf;
                    var bestCash = 0.0;
                    var bestDeg = 0.0;
                    var bestNs = -1;

                    for (var ns = 0; ns < sCount; ns++)
                    {
                        if (!TryTransition(e, graph.SocGrid[ns], input.EtaCharge, input.EtaDischarge, maxChg, maxDis, tp, input.MaxThroughput, out var qChg, out var qDis, out var dTp))
                            continue;
                        if (!TryInterpolateNext(graph, vObjNext, t + 1, ns, tp + dTp, out var contObj, out var u0, out var u1, out var w1))
                            continue;

                        var cf = dfDis * pDis * qDis - dfChg * pChg * qChg - dfVar * input.VariableCost * (qChg + qDis);
                        var deg = degParsed.Cost(qChg, qDis, input.EtaCharge, input.EtaDischarge, dfVar);
                        var totalObj = cf - deg + contObj;
                        if (totalObj > bestObj + 1e-12 || (Math.Abs(totalObj - bestObj) <= 1e-12 && bestNs >= 0 && Math.Abs(ns - s) < Math.Abs(bestNs - s)))
                        {
                            bestObj = totalObj;
                            bestNs = ns;
                            var contCash = (1.0 - w1) * vCashNext[ns, u0] + w1 * vCashNext[ns, u1];
                            var contDeg = (1.0 - w1) * vDegNext[ns, u0] + w1 * vDegNext[ns, u1];
                            bestCash = cf + contCash;
                            bestDeg = deg + contDeg;
                        }
                    }

                    vObjCurr[s, u] = bestObj;
                    vCashCurr[s, u] = bestNs >= 0 ? bestCash : NegInf;
                    vDegCurr[s, u] = bestNs >= 0 ? bestDeg : 0.0;
                }
            }
            vObjTable[t] = vObjCurr;
            vObjNext = vObjCurr;
            vCashNext = vCashCurr;
            vDegNext = vDegCurr;
        }

        var rootObj = vObjNext[graph.OpeningSocIndex, graph.OpeningTpIndex];
        var rootCash = vCashNext[graph.OpeningSocIndex, graph.OpeningTpIndex];
        var rootDeg = vDegNext[graph.OpeningSocIndex, graph.OpeningTpIndex];
        if (rootObj <= NegInf * 0.5)
            throw new MarketDataException("battery_extrinsic_infeasible",
                "No feasible deterministic optimal battery dispatch path exists.");

        // Forward rollout for exact deterministic trajectory at exact cumulative throughput curTp,
        // evaluating optimal continuation from vObjTable[t + 1] so throughput & terminal bounds always hold.
        var qChgArr = new double[n];
        var qDisArr = new double[n];
        var openSocArr = new double[n];
        var closeSocArr = new double[n];
        var tpArr = new double[n];
        var degArr = new double[n];
        var socPath = new int[n + 1];
        var curS = graph.OpeningSocIndex;
        var curTp = input.OpeningThroughput;
        socPath[0] = curS;
        double sumChg = 0, sumDis = 0;

        for (var t = 0; t < n; t++)
        {
            var e = graph.SocGrid[curS];
            var pDis = input.DischargeForwards[t];
            var pChg = input.ChargeForwards[t];
            var dfDis = input.DischargeDiscounts[t];
            var dfChg = input.ChargeDiscounts[t];
            var dfVar = input.ThroughputDiscounts[t];
            var maxChg = input.MaxChargeMwh[t];
            var maxDis = input.MaxDischargeMwh[t];
            var nextTable = vObjTable[t + 1];

            var bestNs = -1;
            var bestScore = NegInf;
            double bestQChg = 0, bestQDis = 0, bestDTp = 0, bestDg = 0;

            for (var ns = 0; ns < sCount; ns++)
            {
                if (!TryTransition(e, graph.SocGrid[ns], input.EtaCharge, input.EtaDischarge, maxChg, maxDis, curTp, input.MaxThroughput, out var qChg, out var qDis, out var dTp))
                    continue;
                if (t == n - 1 && !graph.TerminalSocAllowed[ns])
                    continue;
                if (!TryInterpolateNext(graph, nextTable, t + 1, ns, curTp + dTp, out var contObj, out _, out _, out _))
                    continue;

                var cf = dfDis * pDis * qDis - dfChg * pChg * qChg - dfVar * input.VariableCost * (qChg + qDis);
                var deg = degParsed.Cost(qChg, qDis, input.EtaCharge, input.EtaDischarge, dfVar);
                var score = cf - deg + contObj;
                if (score > bestScore + 1e-12 || (Math.Abs(score - bestScore) <= 1e-12 && bestNs >= 0 && Math.Abs(ns - curS) < Math.Abs(bestNs - curS)))
                {
                    bestScore = score;
                    bestNs = ns;
                    bestQChg = qChg;
                    bestQDis = qDis;
                    bestDTp = dTp;
                    bestDg = deg;
                }
            }

            if (bestNs < 0)
                throw new MarketDataException("battery_extrinsic_infeasible",
                    "No feasible deterministic battery dispatch rollout satisfies throughput and terminal constraints.");

            openSocArr[t] = e;
            closeSocArr[t] = graph.SocGrid[bestNs];
            qChgArr[t] = bestQChg;
            qDisArr[t] = bestQDis;
            curTp += bestDTp;
            tpArr[t] = curTp;
            degArr[t] = bestDg;
            sumChg += bestQChg;
            sumDis += bestQDis;
            curS = bestNs;
            socPath[t + 1] = curS;
        }

        // Use exact Bellman root value for PV consistency (and exact rollout for trajectory).
        var operatingPv = hurdleOnly ? rootCash : rootObj;
        return new IntrinsicDpResult(
            operatingPv,
            rootDeg,
            sumChg,
            sumDis,
            sumChg + sumDis,
            closeSocArr[n - 1],
            qChgArr,
            qDisArr,
            openSocArr,
            closeSocArr,
            tpArr,
            degArr,
            socPath);
    }

    internal static SolverOutput Solve(
        PreparedInputs input,
        BatteryStateGraph graph,
        BatteryExtrinsicPolicy policy,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var intrinsic = SolveIntrinsicDp(input, graph, policy.Degradation);
        ct.ThrowIfCancellationRequested();
        return policy.Model switch
        {
            BatteryExtrinsicPolicy.OneFactorOuLatticeDp =>
                SolveOneFactorOuLatticeDp(input, graph, policy.OneFactorOuLattice!, intrinsic, ct),
            BatteryExtrinsicPolicy.TwoFactorLsmcModel =>
                SolveTwoFactorLsmc(input, graph, policy.TwoFactorLsmc!, intrinsic, ct),
            BatteryExtrinsicPolicy.RollingIntrinsicSpreadModel =>
                SolveRollingIntrinsicSpread(input, graph, policy.RollingIntrinsicSpread!, intrinsic, ct),
            _ => throw new MarketDataException("battery_extrinsic_policy",
                "Select a supported stochastic battery valuation model explicitly.")
        };
    }

    /// <summary>
    /// 1-Factor forward-calibrated arithmetic OU (Hull-White) trinomial lattice DP.
    /// Standardized unit-vol OU trinomial tree (v_norm = 0.5 -> p_u, p_m, p_d >= 0.125)
    /// coupled with symmetric Gaussian midpoint lead quadrature over [0, T_0] using the
    /// algebraically exact OU lead weight c_0(t), yielding exact martingale forwards, exact
    /// marginal variances, exact cross-time OU correlation, native negative realized prices,
    /// and exact zero-volatility collapse to SolveIntrinsicDp.
    /// </summary>
    private static SolverOutput SolveOneFactorOuLatticeDp(
        PreparedInputs input,
        BatteryStateGraph graph,
        BatteryOneFactorOuLatticeParameters parameters,
        IntrinsicDpResult intrinsic,
        CancellationToken ct)
    {
        var n = input.Intervals.Length;
        RequirePositiveFloatingForwards(input);

        // Enforce single-factor cross-curve guard: distinct floating curves require correlation == 1.
        if (input.DistinctFloatingCurves)
        {
            for (var t = 0; t < n; t++)
            {
                if (Math.Abs(input.CrossCurveMonthCorrelations[t] - 1.0) > 1e-9)
                    throw new MarketDataException("battery_extrinsic_correlation",
                        "1-factor arithmetic OU lattice DP requires identical charge and discharge curves or perfect cross-curve correlation (rho = 1). Select 2-factor LSMC or Rolling Intrinsic + Spread Basket for imperfectly correlated charge/discharge curves.");
            }
        }

        // Check zero-volatility collapse directly.
        var maxVol = 0.0;
        for (var t = 0; t < n; t++)
        {
            if (input.HasFloatingDischarge && input.DischargeVols[t] > maxVol) maxVol = input.DischargeVols[t];
            if (input.HasFloatingCharge && input.ChargeVols[t] > maxVol) maxVol = input.ChargeVols[t];
        }
        if (maxVol <= 1e-12)
        {
            return BuildZeroVolOutput(input, graph, intrinsic, 0, 0, 0, 0, 0, 0);
        }

        var alpha = ExactToDouble(parameters.MeanReversionRate);
        var sCount = graph.SocGrid.Length;
        var uCount = graph.ThroughputGrid.Length;
        var hurdleOnly = parameters.Degradation.Mode == BatteryDegradationPolicy.LinearThroughput &&
                         parameters.Degradation.ValuationMode == BatteryDegradationPolicy.ValuationDispatchHurdleOnly;

        // Partition intervals into epochs (up to OneFactorMaxEpochs).
        var epochCount = Math.Min(n, OneFactorMaxEpochs);
        var epochOfInterval = new int[n];
        var epochStartInterval = new int[epochCount];
        var epochEndInterval = new int[epochCount];
        for (var e = 0; e < epochCount; e++)
        {
            var a = (int)((long)e * n / epochCount);
            var b = (int)((long)(e + 1) * n / epochCount);
            epochStartInterval[e] = a;
            epochEndInterval[e] = b;
            for (var t = a; t < b; t++) epochOfInterval[t] = e;
        }

        var t0 = input.IntervalStartYears[0];
        var epochTimes = new double[epochCount];
        for (var e = 0; e < epochCount; e++)
            epochTimes[e] = input.IntervalStartYears[epochStartInterval[e]];

        // Build standardized Hull-White trinomial tree for delivery epochs e = 0 .. epochCount-1.
        var tree = BuildStandardizedOuTree(epochCount, epochTimes, alpha);

        // Compute per-interval target normal std dev W_t and exact OU lead weight c_0(e) at epoch start epochTimes[e]
        // so the stochastic OU factor is piecewise-constant within each epoch and updates strictly at epoch branches,
        // preserving the exact alpha = 0 martingale property for all n (including n > OneFactorMaxEpochs).
        var wDis = new double[n];
        var wChg = new double[n];
        var cLead = new double[n];
        var cTree = new double[n];
        for (var t = 0; t < n; t++)
        {
            var e = epochOfInterval[t];
            var yr = epochTimes[e];
            var sqrtT = yr > 0.0 ? Math.Sqrt(yr) : 0.0;
            wDis[t] = input.HasFloatingDischarge ? input.DischargeVols[t] * input.DischargeForwards[t] * sqrtT : 0.0;
            wChg[t] = input.HasFloatingCharge ? input.ChargeVols[t] * input.ChargeForwards[t] * sqrtT : 0.0;

            if (e == 0 || tree.NodeScale[e] <= 1e-15)
            {
                cLead[t] = 1.0;
                cTree[t] = 0.0;
            }
            else if (t0 <= 1e-15)
            {
                cLead[t] = 0.0;
                cTree[t] = 1.0;
            }
            else
            {
                var v0 = OuVariance(alpha, t0);
                var vt = OuVariance(alpha, yr);
                var decay = alpha > 1e-12 ? DeterministicBinary64.Exp(-alpha * (yr - t0)) : 1.0;
                var lead = vt > 1e-18 ? Math.Min(1.0, decay * Math.Sqrt(v0 / vt)) : 1.0;
                cLead[t] = lead;
                cTree[t] = Math.Sqrt(Math.Max(0.0, 1.0 - lead * lead));
            }
        }

        // Symmetric Gaussian midpoint lead quadrature over [0, T_0].
        var leadNodes = t0 <= 1e-12 ? 1 : (epochCount == 1 ? 512 : 64);
        BuildGaussianQuadrature(leadNodes, 4.2, out var leadZ, out var leadW);

        long estStates = (long)leadNodes * graph.TotalPhysicalStates * tree.MaxNodes;
        if (estStates > MaxWorkStates)
            throw new MarketDataException("battery_extrinsic_work",
                $"1-factor OU lattice work estimate ({estStates:N0} states) exceeds the safety ceiling ({MaxWorkStates:N0}). Reduce socLevels or throughputLevels.");

        var degParsed = ParsedDegradation.Parse(parameters.Degradation);
        var transitionTable = BuildTransitionTable(input, graph, degParsed);

        var perLeadPv = new double[leadNodes];
        var perLeadDeg = new double[leadNodes];
        var perLeadChg = new double[leadNodes][];
        var perLeadDis = new double[leadNodes][];
        var perLeadOpenSoc = new double[leadNodes][];
        var perLeadCloseSoc = new double[leadNodes][];
        var perLeadTp = new double[leadNodes][];
        var perLeadIntDeg = new double[leadNodes][];
        var perLeadEvaluated = new long[leadNodes];

        Parallel.For(0, leadNodes, new ParallelOptions { CancellationToken = ct }, li =>
        {
            var z0 = leadZ[li];
            var w0 = leadW[li];
            var res = SolveOneFactorSlice(
                input, graph, transitionTable, hurdleOnly,
                epochCount, epochOfInterval, tree,
                wDis, wChg, cLead, cTree, z0);

            perLeadPv[li] = w0 * res.RootPv;
            perLeadDeg[li] = w0 * res.RootDeg;
            perLeadChg[li] = res.ExpChg;
            perLeadDis[li] = res.ExpDis;
            perLeadOpenSoc[li] = res.ExpOpenSoc;
            perLeadCloseSoc[li] = res.ExpCloseSoc;
            perLeadTp[li] = res.ExpTp;
            perLeadIntDeg[li] = res.ExpDeg;
            perLeadEvaluated[li] = res.EvaluatedStates;
        });

        var totalPv = DeterministicBinary64.CanonicalSum(perLeadPv);
        var totalDeg = DeterministicBinary64.CanonicalSum(perLeadDeg);
        var expChg = new double[n];
        var expDis = new double[n];
        var expOpenSoc = new double[n];
        var expCloseSoc = new double[n];
        var expTp = new double[n];
        var expIntDeg = new double[n];
        var tmp = new double[leadNodes];
        for (var t = 0; t < n; t++)
        {
            for (var li = 0; li < leadNodes; li++) tmp[li] = leadW[li] * perLeadChg[li][t];
            expChg[t] = DeterministicBinary64.CanonicalSum(tmp);
            for (var li = 0; li < leadNodes; li++) tmp[li] = leadW[li] * perLeadDis[li][t];
            expDis[t] = DeterministicBinary64.CanonicalSum(tmp);
            for (var li = 0; li < leadNodes; li++) tmp[li] = leadW[li] * perLeadOpenSoc[li][t];
            expOpenSoc[t] = DeterministicBinary64.CanonicalSum(tmp);
            for (var li = 0; li < leadNodes; li++) tmp[li] = leadW[li] * perLeadCloseSoc[li][t];
            expCloseSoc[t] = DeterministicBinary64.CanonicalSum(tmp);
            for (var li = 0; li < leadNodes; li++) tmp[li] = leadW[li] * perLeadTp[li][t];
            expTp[t] = DeterministicBinary64.CanonicalSum(tmp);
            for (var li = 0; li < leadNodes; li++) tmp[li] = leadW[li] * perLeadIntDeg[li][t];
            expIntDeg[t] = DeterministicBinary64.CanonicalSum(tmp);
        }

        long evaluated = 0;
        for (var li = 0; li < leadNodes; li++) evaluated += perLeadEvaluated[li];
        var sumChg = DeterministicBinary64.CanonicalSum(expChg);
        var sumDis = DeterministicBinary64.CanonicalSum(expDis);

        var work = new BatteryExtrinsicWork(
            n, sCount, uCount, graph.PeakPhysicalStates, graph.TotalPhysicalStates,
            epochCount, leadNodes, tree.MaxNodes, evaluated, 0, 0, 0);

        return new SolverOutput(
            totalPv,
            intrinsic.OperatingPv,
            totalDeg,
            intrinsic.DegradationCost,
            sumChg,
            sumDis,
            sumChg + sumDis,
            expCloseSoc[n - 1],
            expChg,
            expDis,
            expOpenSoc,
            expCloseSoc,
            expTp,
            expIntDeg,
            [],
            work);
    }

    private sealed record SliceResult(
        double RootPv,
        double RootDeg,
        double[] ExpChg,
        double[] ExpDis,
        double[] ExpOpenSoc,
        double[] ExpCloseSoc,
        double[] ExpTp,
        double[] ExpDeg,
        long EvaluatedStates);

    private static SliceResult SolveOneFactorSlice(
        PreparedInputs input,
        BatteryStateGraph graph,
        FeasibleTransition[][,][] transitionTable,
        bool hurdleOnly,
        int epochCount,
        int[] epochOfInterval,
        StandardizedOuTree tree,
        double[] wDis,
        double[] wChg,
        double[] cLead,
        double[] cTree,
        double z0)
    {
        var n = input.Intervals.Length;
        var sCount = graph.SocGrid.Length;
        var uCount = graph.ThroughputGrid.Length;

        var lastNodes = tree.NodeCount[epochCount - 1];
        var vObjNext = new double[lastNodes, sCount, uCount];
        var vCashNext = new double[lastNodes, sCount, uCount];
        var vDegNext = new double[lastNodes, sCount, uCount];
        for (var m = 0; m < lastNodes; m++)
            for (var s = 0; s < sCount; s++)
                for (var u = 0; u < uCount; u++)
                {
                    var ok = graph.Reachable[n, s, u] && graph.TerminalSocAllowed[s];
                    vObjNext[m, s, u] = ok ? 0.0 : NegInf;
                    vCashNext[m, s, u] = ok ? 0.0 : NegInf;
                }

        var actions = new int[n][,,];
        long evaluated = 0;

        for (var t = n - 1; t >= 0; t--)
        {
            var e = epochOfInterval[t];
            var mCount = tree.NodeCount[e];
            var crossesEpoch = t < n - 1 && epochOfInterval[t + 1] != e;

            // Expected continuation values at end of interval t conditioned on epoch e node m.
            double[,,] contObjGrid;
            double[,,] contCashGrid;
            double[,,] contDegGrid;
            if (!crossesEpoch)
            {
                contObjGrid = vObjNext;
                contCashGrid = vCashNext;
                contDegGrid = vDegNext;
            }
            else
            {
                contObjGrid = new double[mCount, sCount, uCount];
                contCashGrid = new double[mCount, sCount, uCount];
                contDegGrid = new double[mCount, sCount, uCount];
                var step = tree.Steps[e];
                for (var m = 0; m < mCount; m++)
                {
                    var kd = step.DownIdx[m];
                    var km = step.MidIdx[m];
                    var ku = step.UpIdx[m];
                    var pd = step.ProbDown[m];
                    var pm = step.ProbMid[m];
                    var pu = step.ProbUp[m];
                    for (var s = 0; s < sCount; s++)
                        for (var u = 0; u < uCount; u++)
                        {
                            if (!graph.Reachable[t + 1, s, u])
                            {
                                contObjGrid[m, s, u] = NegInf;
                                contCashGrid[m, s, u] = NegInf;
                                continue;
                            }
                            contObjGrid[m, s, u] = pd * vObjNext[kd, s, u] + pm * vObjNext[km, s, u] + pu * vObjNext[ku, s, u];
                            contCashGrid[m, s, u] = pd * vCashNext[kd, s, u] + pm * vCashNext[km, s, u] + pu * vCashNext[ku, s, u];
                            contDegGrid[m, s, u] = pd * vDegNext[kd, s, u] + pm * vDegNext[km, s, u] + pu * vDegNext[ku, s, u];
                        }
                }
            }

            var vObjCurr = new double[mCount, sCount, uCount];
            var vCashCurr = new double[mCount, sCount, uCount];
            var vDegCurr = new double[mCount, sCount, uCount];
            var actT = new int[mCount, sCount, uCount];
            actions[t] = actT;

            var fDis = input.DischargeForwards[t];
            var fChg = input.ChargeForwards[t];
            var dfDis = input.DischargeDiscounts[t];
            var dfChg = input.ChargeDiscounts[t];
            var wd = wDis[t];
            var wc = wChg[t];
            var cl = cLead[t];
            var ct = cTree[t];
            var nodeVals = tree.NormalizedNodeValues[e];
            var transT = transitionTable[t];

            for (var m = 0; m < mCount; m++)
            {
                var zEff = cl * z0 + ct * nodeVals[m];
                var pDisScaled = dfDis * (fDis + wd * zEff);
                var pChgScaled = dfChg * (fChg + wc * zEff);

                for (var s = 0; s < sCount; s++)
                {
                    for (var u = 0; u < uCount; u++)
                    {
                        var trans = transT[s, u];
                        if (trans is null)
                        {
                            vObjCurr[m, s, u] = NegInf;
                            vCashCurr[m, s, u] = NegInf;
                            actT[m, s, u] = -1;
                            continue;
                        }
                        evaluated++;
                        var bestObj = NegInf;
                        var bestCash = 0.0;
                        var bestDeg = 0.0;
                        var bestIdx = -1;
                        var bestDist = int.MaxValue;

                        for (var ti = 0; ti < trans.Length; ti++)
                        {
                            ref readonly var tr = ref trans[ti];
                            var v0 = contObjGrid[m, tr.NextSoc, tr.U0];
                            var v1 = contObjGrid[m, tr.NextSoc, tr.U1];
                            if (v0 <= NegInf * 0.5 || v1 <= NegInf * 0.5) continue;

                            var contObj = tr.W0 * v0 + tr.W1 * v1;
                            var cf = pDisScaled * tr.QDis - pChgScaled * tr.QChg - tr.VarFee;
                            var totalObj = cf - tr.DegCost + contObj;
                            var dist = Math.Abs(tr.NextSoc - s);
                            if (totalObj > bestObj + 1e-12 || (Math.Abs(totalObj - bestObj) <= 1e-12 && bestIdx >= 0 && dist < bestDist))
                            {
                                bestObj = totalObj;
                                bestIdx = ti;
                                bestDist = dist;
                                var contCash = tr.W0 * contCashGrid[m, tr.NextSoc, tr.U0] + tr.W1 * contCashGrid[m, tr.NextSoc, tr.U1];
                                var contDeg = tr.W0 * contDegGrid[m, tr.NextSoc, tr.U0] + tr.W1 * contDegGrid[m, tr.NextSoc, tr.U1];
                                bestCash = cf + contCash;
                                bestDeg = tr.DegCost + contDeg;
                            }
                        }

                        vObjCurr[m, s, u] = bestObj;
                        vCashCurr[m, s, u] = bestIdx >= 0 ? bestCash : NegInf;
                        vDegCurr[m, s, u] = bestIdx >= 0 ? bestDeg : 0.0;
                        actT[m, s, u] = bestIdx;
                    }
                }
            }

            vObjNext = vObjCurr;
            vCashNext = vCashCurr;
            vDegNext = vDegCurr;
        }

        var rootPv = hurdleOnly
            ? vCashNext[0, graph.OpeningSocIndex, graph.OpeningTpIndex]
            : vObjNext[0, graph.OpeningSocIndex, graph.OpeningTpIndex];
        var rootDeg = vDegNext[0, graph.OpeningSocIndex, graph.OpeningTpIndex];

        // Forward probability propagation for expected dispatch & SoC trajectory.
        var expChg = new double[n];
        var expDis = new double[n];
        var expOpenSoc = new double[n];
        var expCloseSoc = new double[n];
        var expTp = new double[n];
        var expDeg = new double[n];

        var prob = new double[1, sCount, uCount];
        prob[0, graph.OpeningSocIndex, graph.OpeningTpIndex] = 1.0;

        for (var t = 0; t < n; t++)
        {
            var e = epochOfInterval[t];
            var mCount = tree.NodeCount[e];
            var crossesEpoch = t < n - 1 && epochOfInterval[t + 1] != e;
            var nextMCount = crossesEpoch ? tree.NodeCount[e + 1] : mCount;
            var nextProb = new double[nextMCount, sCount, uCount];
            var actT = actions[t];
            var transT = transitionTable[t];
            var step = crossesEpoch ? tree.Steps[e] : null;

            double sumC = 0, sumD = 0, sumOS = 0, sumCS = 0, sumTp = 0, sumDg = 0;
            for (var m = 0; m < mCount; m++)
            {
                for (var s = 0; s < sCount; s++)
                {
                    var eSoc = graph.SocGrid[s];
                    for (var u = 0; u < uCount; u++)
                    {
                        var p = prob[m, s, u];
                        if (p <= 1e-15) continue;
                        var ti = actT[m, s, u];
                        var trans = transT[s, u];
                        if (ti < 0 || trans is null) continue;
                        ref readonly var tr = ref trans[ti];

                        sumC += p * tr.QChg;
                        sumD += p * tr.QDis;
                        sumOS += p * eSoc;
                        sumCS += p * graph.SocGrid[tr.NextSoc];
                        sumTp += p * tr.NextTp;
                        sumDg += p * tr.DegCost;

                        if (!crossesEpoch)
                        {
                            nextProb[m, tr.NextSoc, tr.U0] += p * tr.W0;
                            if (tr.U1 != tr.U0) nextProb[m, tr.NextSoc, tr.U1] += p * tr.W1;
                        }
                        else
                        {
                            var pd = p * step!.ProbDown[m];
                            var pm = p * step.ProbMid[m];
                            var pu = p * step.ProbUp[m];
                            nextProb[step.DownIdx[m], tr.NextSoc, tr.U0] += pd * tr.W0;
                            nextProb[step.MidIdx[m], tr.NextSoc, tr.U0] += pm * tr.W0;
                            nextProb[step.UpIdx[m], tr.NextSoc, tr.U0] += pu * tr.W0;
                            if (tr.U1 != tr.U0)
                            {
                                nextProb[step.DownIdx[m], tr.NextSoc, tr.U1] += pd * tr.W1;
                                nextProb[step.MidIdx[m], tr.NextSoc, tr.U1] += pm * tr.W1;
                                nextProb[step.UpIdx[m], tr.NextSoc, tr.U1] += pu * tr.W1;
                            }
                        }
                    }
                }
            }
            expChg[t] = sumC;
            expDis[t] = sumD;
            expOpenSoc[t] = sumOS;
            expCloseSoc[t] = sumCS;
            expTp[t] = sumTp;
            expDeg[t] = sumDg;
            prob = nextProb;
        }

        return new SliceResult(rootPv, rootDeg, expChg, expDis, expOpenSoc, expCloseSoc, expTp, expDeg, evaluated);
    }

    /// <summary>
    /// 2-Factor Short/Long mean-reverting seeded antithetic LSMC with ridge-stabilized Cholesky OLS
    /// (Pass 1 policy estimation) and independent out-of-sample antithetic forward policy rollout (Pass 2).
    /// Supports both single-curve and dual-curve (distinct charge/discharge curve with explicit rho_cd)
    /// battery contracts, with native negative realized prices.
    /// </summary>
    private static SolverOutput SolveTwoFactorLsmc(
        PreparedInputs input,
        BatteryStateGraph graph,
        BatteryTwoFactorLsmcParameters parameters,
        IntrinsicDpResult intrinsic,
        CancellationToken ct)
    {
        var n = input.Intervals.Length;
        RequirePositiveFloatingForwards(input);

        var maxVol = 0.0;
        for (var t = 0; t < n; t++)
        {
            if (input.HasFloatingDischarge && input.DischargeVols[t] > maxVol) maxVol = input.DischargeVols[t];
            if (input.HasFloatingCharge && input.ChargeVols[t] > maxVol) maxVol = input.ChargeVols[t];
        }
        if (maxVol <= 1e-12)
        {
            return BuildZeroVolOutput(input, graph, intrinsic, 0, 0, 0, 0, parameters.PathCount, parameters.BasisOrder);
        }

        var alphaS = ExactToDouble(parameters.ShortMeanReversionRate);
        var alphaL = ExactToDouble(parameters.LongMeanReversionRate);
        var wS = ExactToDouble(parameters.ShortFactorWeight);
        var wL = ExactToDouble(parameters.LongFactorWeight);
        var rhoSL = ExactToDouble(parameters.ShortLongCorrelation);
        var paths = parameters.PathCount;
        var basisOrder = parameters.BasisOrder;
        var sCount = graph.SocGrid.Length;
        var uCount = graph.ThroughputGrid.Length;
        var hurdleOnly = parameters.Degradation.Mode == BatteryDegradationPolicy.LinearThroughput &&
                         parameters.Degradation.ValuationMode == BatteryDegradationPolicy.ValuationDispatchHurdleOnly;

        long estStates = (long)paths * graph.TotalPhysicalStates * 2L;
        if (estStates > MaxWorkStates)
            throw new MarketDataException("battery_extrinsic_work",
                $"2-factor LSMC work estimate ({estStates:N0} path-states) exceeds the safety ceiling ({MaxWorkStates:N0}). Reduce pathCount, socLevels or throughputLevels.");

        var activeS = wS > 1e-12;
        var activeL = wL > 1e-12;
        var dualFloating = input.DistinctFloatingCurves;
        var basisCount = BasisColumnCount(activeS, activeL, dualFloating, basisOrder);
        var degParsed = ParsedDegradation.Parse(parameters.Degradation);

        // Pass 1: Simulate in-sample antithetic paths and fit continuation-value regression coefficients.
        ct.ThrowIfCancellationRequested();
        var sim1 = SimulateTwoFactorPaths(input, alphaS, alphaL, wS, wL, rhoSL, paths, parameters.Seed);
        var coeffs = new double[n][,][]; // [t][s, u] -> beta[basisCount]

        // Terminal continuation values = 0 on feasible states, null on infeasible.
        var contNext = new double[sCount, uCount][];
        for (var s = 0; s < sCount; s++)
            for (var u = 0; u < uCount; u++)
                if (graph.Reachable[n, s, u] && graph.TerminalSocAllowed[s])
                    contNext[s, u] = new double[paths];

        var feat = new double[paths][];
        for (var p = 0; p < paths; p++) feat[p] = new double[basisCount];

        for (var t = n - 1; t >= 0; t--)
        {
            ct.ThrowIfCancellationRequested();
            var coeffsT = new double[sCount, uCount][];
            coeffs[t] = coeffsT;

            // Fit continuation regression beta(t, ns, nu) on features at time t for every reachable (t+1, ns, nu).
            if (t < n - 1)
            {
                FillBasisMatrix(feat, sim1, t, activeS, activeL, dualFloating, basisOrder);
                var xtx = ComputeGramMatrix(feat, paths, basisCount);
                var gramL = FactorCholesky(xtx, basisCount);
                for (var ns = 0; ns < sCount; ns++)
                    for (var nu = 0; nu < uCount; nu++)
                    {
                        if (!graph.Reachable[t + 1, ns, nu] || contNext[ns, nu] is null) continue;
                        coeffsT[ns, nu] = FitRidgeOls(gramL, feat, contNext[ns, nu], paths, basisCount);
                    }
            }

            // Backward Bellman update on Pass 1 paths using fitted continuation surface.
            var contCurr = new double[sCount, uCount][];
            var dfDis = input.DischargeDiscounts[t];
            var dfChg = input.ChargeDiscounts[t];
            var dfVar = input.ThroughputDiscounts[t];
            var maxChg = input.MaxChargeMwh[t];
            var maxDis = input.MaxDischargeMwh[t];
            var pDisT = sim1.DischargePrices[t];
            var pChgT = sim1.ChargePrices[t];

            // Precompute predicted continuation matrix for all reachable (t+1, ns, nu) across paths.
            double[,][]? predNext = null;
            if (t < n - 1)
            {
                predNext = new double[sCount, uCount][];
                for (var ns = 0; ns < sCount; ns++)
                    for (var nu = 0; nu < uCount; nu++)
                    {
                        var beta = coeffsT[ns, nu];
                        if (beta is null) continue;
                        var arr = new double[paths];
                        for (var p = 0; p < paths; p++) arr[p] = Dot(beta, feat[p]);
                        predNext[ns, nu] = arr;
                    }
            }

            for (var s = 0; s < sCount; s++)
            {
                var eSoc = graph.SocGrid[s];
                for (var u = 0; u < uCount; u++)
                {
                    if (!graph.Reachable[t, s, u]) continue;
                    var tp = graph.ThroughputGrid[u];
                    var valArr = new double[paths];
                    contCurr[s, u] = valArr;

                    // Precompute feasible transitions from (s, u) at interval t.
                    var transitions = CollectFeasibleTransitions(input, graph, degParsed, t, eSoc, tp, maxChg, maxDis, dfVar);
                    if (transitions.Count == 0)
                        throw new MarketDataException("battery_extrinsic_infeasible",
                            $"2-factor LSMC backward pass encountered a reachable state with no feasible transitions at interval {t}.");

                    for (var p = 0; p < paths; p++)
                    {
                        var pd = pDisT[p];
                        var pc = pChgT[p];
                        var bestDec = NegInf;
                        var bestVal = NegInf;
                        var bestDist = int.MaxValue;

                        for (var k = 0; k < transitions.Count; k++)
                        {
                            var tr = transitions[k];
                            var cf = dfDis * pd * tr.QDis - dfChg * pc * tr.QChg - tr.VarFee;
                            var immObj = cf - tr.DegCost;
                            var estCont = 0.0;
                            var realCont = 0.0;
                            if (t < n - 1)
                            {
                                var p0 = predNext![tr.NextSoc, tr.U0]![p];
                                var p1 = predNext[tr.NextSoc, tr.U1]![p];
                                estCont = tr.W0 * p0 + tr.W1 * p1;
                                var r0 = contNext[tr.NextSoc, tr.U0]![p];
                                var r1 = contNext[tr.NextSoc, tr.U1]![p];
                                realCont = tr.W0 * r0 + tr.W1 * r1;
                            }
                            var score = immObj + estCont;
                            var dist = Math.Abs(tr.NextSoc - s);
                            if (score > bestDec + 1e-12 || (Math.Abs(score - bestDec) <= 1e-12 && dist < bestDist))
                            {
                                bestDec = score;
                                bestVal = immObj + realCont;
                                bestDist = dist;
                            }
                        }
                        valArr[p] = bestVal;
                    }
                }
            }

            contNext = contCurr;
        }

        // Pass 2: Independent out-of-sample antithetic forward policy rollout (eliminates in-sample foresight bias).
        ct.ThrowIfCancellationRequested();
        var evalSeed = unchecked(parameters.Seed ^ OutOfSampleSeedMask);
        var sim2 = SimulateTwoFactorPaths(input, alphaS, alphaL, wS, wL, rhoSL, paths, evalSeed);
        var pathPvs = new double[paths];
        var pathDegs = new double[paths];
        var expChg = new double[n];
        var expDis = new double[n];
        var expOpenSoc = new double[n];
        var expCloseSoc = new double[n];
        var expTp = new double[n];
        var expIntDeg = new double[n];
        var fVec = new double[basisCount];

        var invPaths = 1.0 / paths;
        for (var p = 0; p < paths; p++)
        {
            if ((p & 63) == 0) ct.ThrowIfCancellationRequested();
            var curS = graph.OpeningSocIndex;
            var curTp = input.OpeningThroughput;
            double pCash = 0.0, pDeg = 0.0;

            for (var t = 0; t < n; t++)
            {
                var eSoc = graph.SocGrid[curS];
                var pd = sim2.DischargePrices[t][p];
                var pc = sim2.ChargePrices[t][p];
                var dfDis = input.DischargeDiscounts[t];
                var dfChg = input.ChargeDiscounts[t];
                var dfVar = input.ThroughputDiscounts[t];
                var maxChg = input.MaxChargeMwh[t];
                var maxDis = input.MaxDischargeMwh[t];

                if (t < n - 1)
                    FillBasisRow(fVec, sim2, t, p, activeS, activeL, dualFloating, basisOrder);

                var bestScore = NegInf;
                var bestNs = -1;
                var bestDist = int.MaxValue;
                double bestQChg = 0, bestQDis = 0, bestDTp = 0, bestCf = 0, bestDg = 0;

                var coeffsT = coeffs[t];
                for (var ns = 0; ns < sCount; ns++)
                {
                    if (!TryTransition(eSoc, graph.SocGrid[ns], input.EtaCharge, input.EtaDischarge, maxChg, maxDis, curTp, input.MaxThroughput, out var qChg, out var qDis, out var dTp))
                        continue;

                    var nextTp = curTp + dTp;
                    LocateThroughputBracket(graph.ThroughputGrid, nextTp, out var u0, out var u1, out var w1);
                    if (t == n - 1)
                    {
                        if (!graph.TerminalSocAllowed[ns]) continue;
                    }
                    else
                    {
                        var b0 = coeffsT[ns, u0];
                        var b1 = coeffsT[ns, u1];
                        if (b0 is null || b1 is null) continue;
                    }

                    var cf = dfDis * pd * qDis - dfChg * pc * qChg - dfVar * input.VariableCost * (qChg + qDis);
                    var deg = degParsed.Cost(qChg, qDis, input.EtaCharge, input.EtaDischarge, dfVar);
                    var estCont = 0.0;
                    if (t < n - 1)
                        estCont = (1.0 - w1) * Dot(coeffsT[ns, u0]!, fVec) + w1 * Dot(coeffsT[ns, u1]!, fVec);

                    var score = cf - deg + estCont;
                    var dist = Math.Abs(ns - curS);
                    if (score > bestScore + 1e-12 || (Math.Abs(score - bestScore) <= 1e-12 && bestNs >= 0 && dist < bestDist))
                    {
                        bestScore = score;
                        bestNs = ns;
                        bestDist = dist;
                        bestQChg = qChg;
                        bestQDis = qDis;
                        bestDTp = dTp;
                        bestCf = cf;
                        bestDg = deg;
                    }
                }

                if (bestNs < 0)
                    throw new MarketDataException("battery_extrinsic_infeasible",
                        $"2-factor LSMC forward rollout encountered an infeasible state transition at interval {t}.");

                expOpenSoc[t] += eSoc * invPaths;
                expCloseSoc[t] += graph.SocGrid[bestNs] * invPaths;
                expChg[t] += bestQChg * invPaths;
                expDis[t] += bestQDis * invPaths;
                curTp += bestDTp;
                expTp[t] += curTp * invPaths;
                expIntDeg[t] += bestDg * invPaths;
                pCash += bestCf;
                pDeg += bestDg;
                curS = bestNs;
            }

            pathPvs[p] = hurdleOnly ? pCash : (pCash - pDeg);
            pathDegs[p] = pDeg;
        }

        var operatingPv = DeterministicBinary64.CanonicalSum(pathPvs) * invPaths;
        var expectedDeg = DeterministicBinary64.CanonicalSum(pathDegs) * invPaths;
        var sumChg = DeterministicBinary64.CanonicalSum(expChg);
        var sumDis = DeterministicBinary64.CanonicalSum(expDis);

        var work = new BatteryExtrinsicWork(
            n, sCount, uCount, graph.PeakPhysicalStates, graph.TotalPhysicalStates,
            n, 0, 0, (long)paths * graph.TotalPhysicalStates * 2L, paths, basisOrder, 0);

        return new SolverOutput(
            operatingPv,
            intrinsic.OperatingPv,
            expectedDeg,
            intrinsic.DegradationCost,
            sumChg,
            sumDis,
            sumChg + sumDis,
            expCloseSoc[n - 1],
            expChg,
            expDis,
            expOpenSoc,
            expCloseSoc,
            expTp,
            expIntDeg,
            [],
            work);
    }

    /// <summary>
    /// Exact Deterministic Intrinsic DP baseline plus a physically capacity-, SoC-envelope-,
    /// efficiency- and throughput-conserving Rolling Arbitrage Spread Option Basket
    /// (Bachelier normal or Kirk lognormal, exponential inter-interval correlation decay).
    /// </summary>
    private static SolverOutput SolveRollingIntrinsicSpread(
        PreparedInputs input,
        BatteryStateGraph graph,
        BatteryRollingIntrinsicSpreadParameters parameters,
        IntrinsicDpResult intrinsic,
        CancellationToken ct)
    {
        var n = input.Intervals.Length;
        RequirePositiveFloatingForwards(input);
        ct.ThrowIfCancellationRequested();

        var maxVol = 0.0;
        for (var t = 0; t < n; t++)
        {
            if (input.HasFloatingDischarge && input.DischargeVols[t] > maxVol) maxVol = input.DischargeVols[t];
            if (input.HasFloatingCharge && input.ChargeVols[t] > maxVol) maxVol = input.ChargeVols[t];
        }
        if (maxVol <= 1e-12 || n < 2 || input.MaxSoc - input.MinSoc <= Eps)
        {
            return BuildZeroVolOutput(input, graph, intrinsic, 0, 0, 0, 0, 0, 0);
        }

        var decayPerHour = ExactToDouble(parameters.CorrelationDecayRatePerHour);
        var isKirk = parameters.SpreadOptionModel == BatteryRollingIntrinsicSpreadParameters.KirkLognormal;
        var hurdleOnly = parameters.Degradation.Mode == BatteryDegradationPolicy.LinearThroughput &&
                         parameters.Degradation.ValuationMode == BatteryDegradationPolicy.ValuationDispatchHurdleOnly;
        var degParsed = ParsedDegradation.Parse(parameters.Degradation);

        // Full per-interval internal power capacities and intrinsic baseline schedule (in internal MWh).
        var maxChgInt = new double[n];
        var maxDisInt = new double[n];
        var intrChgInt = new double[n];
        var intrDisInt = new double[n];
        var intrChgRem = new double[n];
        var intrDisRem = new double[n];
        var remChgInt = new double[n];
        var remDisInt = new double[n];
        var usedDir = new int[n]; // 0 = unused, +1 = charge, -1 = discharge (single-direction lock per interval)

        for (var t = 0; t < n; t++)
        {
            maxChgInt[t] = input.MaxChargeMwh[t] * input.EtaCharge;
            maxDisInt[t] = input.MaxDischargeMwh[t] / input.EtaDischarge;
            intrChgInt[t] = intrinsic.ChargeMwh[t] * input.EtaCharge;
            intrDisInt[t] = intrinsic.DischargeMwh[t] / input.EtaDischarge;
            intrChgRem[t] = intrChgInt[t];
            intrDisRem[t] = intrDisInt[t];

            if (intrChgInt[t] > Eps)
            {
                usedDir[t] = 1;
                remChgInt[t] = Math.Max(0.0, maxChgInt[t] - intrChgInt[t]);
                remDisInt[t] = 0.0;
            }
            else if (intrDisInt[t] > Eps)
            {
                usedDir[t] = -1;
                remChgInt[t] = 0.0;
                remDisInt[t] = Math.Max(0.0, maxDisInt[t] - intrDisInt[t]);
            }
            else
            {
                remChgInt[t] = maxChgInt[t];
                remDisInt[t] = maxDisInt[t];
            }
        }

        // Exact physical SoC envelope: socMinEnv[t] <= E[t] <= socMaxEnv[t] after interval t,
        // propagated forward from OpeningSoc and tightened backward from [TerminalMinSoc, TerminalMaxSoc].
        var socMinEnv = new double[n];
        var socMaxEnv = new double[n];
        var curMin = input.OpeningSoc;
        var curMax = input.OpeningSoc;
        for (var t = 0; t < n; t++)
        {
            curMax = Math.Min(input.MaxSoc, curMax + maxChgInt[t]);
            curMin = Math.Max(input.MinSoc, curMin - maxDisInt[t]);
            socMaxEnv[t] = curMax;
            socMinEnv[t] = curMin;
        }
        var bMin = input.TerminalMinSoc;
        var bMax = input.TerminalMaxSoc;
        for (var t = n - 1; t >= 0; t--)
        {
            socMaxEnv[t] = Math.Min(socMaxEnv[t], bMax);
            socMinEnv[t] = Math.Max(socMinEnv[t], bMin);
            bMax = Math.Min(input.MaxSoc, socMaxEnv[t] + maxDisInt[t]);
            bMin = Math.Max(input.MinSoc, socMinEnv[t] - maxChgInt[t]);
        }

        // Directional SoC headroom anchored to the deterministic intrinsic SoC trajectory E_intr[t]:
        // - upHeadroom[k]   = socMaxEnv[k] - E_intr[k]: max upward SoC perturbation (Phase B forward cycles & Phase A reverse unwinds)
        // - downHeadroom[k] = E_intr[k] - socMinEnv[k]: max downward SoC perturbation (Phase A forward unwinds & Phase B reverse cycles)
        var upHeadroom = new double[n];
        var downHeadroom = new double[n];
        for (var t = 0; t < n; t++)
        {
            var eIntr = intrinsic.ClosingSocMwhArray[t];
            upHeadroom[t] = Math.Max(0.0, socMaxEnv[t] - eIntr);
            downHeadroom[t] = Math.Max(0.0, eIntr - socMinEnv[t]);
        }

        // Remaining cumulative grid throughput budget AFTER the deterministic intrinsic schedule.
        var remainingGridTp = input.MaxThroughput is { } maxTp
            ? Math.Max(0.0, maxTp - input.OpeningThroughput - intrinsic.TotalThroughputMwh)
            : double.PositiveInfinity;
        var gridTpPerInternalMwh = (1.0 / input.EtaCharge) + input.EtaDischarge;

        // Helper to evaluate spread option economics for a candidate (tc, td) pair.
        bool TryBuildCandidate(int tc, int td, bool isUnwind, out CandidateSpreadPair candidate)
        {
            candidate = default!;
            var firstIdx = Math.Min(tc, td);
            var years = input.IntervalStartYears[firstIdx];
            if (years <= 1e-12) return false;

            var isReverse = td < tc;
            var lo = Math.Min(tc, td);
            var hi = Math.Max(tc, td) - 1;
            // Forward unwind (tc < td) lowers SoC -> bounded by downHeadroom; reverse unwind (td < tc) raises SoC -> bounded by upHeadroom.
            // Residual forward (tc < td) raises SoC -> bounded by upHeadroom; residual reverse (td < tc) lowers SoC -> bounded by downHeadroom.
            var env = isUnwind
                ? (isReverse ? upHeadroom : downHeadroom)
                : (isReverse ? downHeadroom : upHeadroom);
            if (MinEnvelopeSpan(env, lo, hi) <= Eps) return false;

            var dfDis = input.DischargeDiscounts[td];
            var dfChg = input.ChargeDiscounts[tc];
            var dfVarD = input.ThroughputDiscounts[td];
            var dfVarC = input.ThroughputDiscounts[tc];

            var longLeg = dfDis * input.EtaDischarge * input.DischargeForwards[td];
            var shortLeg = dfChg * (input.ChargeForwards[tc] / input.EtaCharge);
            var varStrike = dfVarD * input.VariableCost * input.EtaDischarge + dfVarC * input.VariableCost / input.EtaCharge;
            var (degC, degD) = degParsed.SplitPerInternalMwh(input.EtaCharge, input.EtaDischarge, dfVarC, dfVarD);
            var degStrike = degC + degD;
            var totalStrike = varStrike + degStrike;

            // Phase A only unwinds positive-spread intrinsic cycles.
            if (isUnwind && longLeg - shortLeg <= totalStrike) return false;

            var volL = input.HasFloatingDischarge ? input.DischargeVols[td] : 0.0;
            var volS = input.HasFloatingCharge ? input.ChargeVols[tc] : 0.0;
            if (volL <= 1e-12 && volS <= 1e-12) return false;

            var dtHours = Math.Abs((input.Intervals[td].Interval.Start - input.Intervals[tc].Interval.Start).TotalHours);
            var sameCurve = input.DischargeCurveIndex[td] == input.ChargeCurveIndex[tc];
            var baseCurveRho = sameCurve ? 1.0 : input.CrossCurveMonthCorrelations[firstIdx];
            var rho = Math.Clamp(baseCurveRho * DeterministicBinary64.Exp(-decayPerHour * dtHours), -1.0, 1.0);

            var (optUnit, intrUnit, extrUnit, exerciseProb) = PriceSpreadPair(
                longLeg, shortLeg, totalStrike, volL, volS, rho, years, isKirk);
            if (extrUnit <= 1e-10) return false;

            var intrHit = isUnwind ? 1.0 : 0.0;
            var degDeltaUnit = degStrike * (exerciseProb - intrHit);
            var effectiveIntr = hurdleOnly ? intrUnit + degStrike * intrHit : intrUnit;
            var effectiveOpt = hurdleOnly ? optUnit + degStrike * exerciseProb : optUnit;
            var effectiveExtr = hurdleOnly ? extrUnit + degDeltaUnit : extrUnit;

            candidate = new CandidateSpreadPair(
                tc, td, isReverse, isUnwind, totalStrike, rho, years,
                effectiveIntr, effectiveOpt, extrUnit, effectiveExtr,
                degC, degD, exerciseProb, intrHit);
            return true;
        }

        static int CompareCandidates(CandidateSpreadPair a, CandidateSpreadPair b)
        {
            var cmp = b.ObjectiveExtrinsicUnit.CompareTo(a.ObjectiveExtrinsicUnit);
            if (cmp != 0) return cmp;
            cmp = a.ChargeIdx.CompareTo(b.ChargeIdx);
            return cmp != 0 ? cmp : a.DischargeIdx.CompareTo(b.DischargeIdx);
        }

        // Phase A: Match planned intrinsic cycles for stochastic unwind optionality (zero additional throughput).
        var unwindCandidates = new List<CandidateSpreadPair>();
        for (var tc = 0; tc < n; tc++)
        {
            if (intrChgInt[tc] <= Eps) continue;
            for (var td = 0; td < n; td++)
            {
                if (tc == td || intrDisInt[td] <= Eps) continue;
                if (TryBuildCandidate(tc, td, isUnwind: true, out var cand))
                    unwindCandidates.Add(cand);
            }
        }
        unwindCandidates.Sort(CompareCandidates);

        var legs = ImmutableArray.CreateBuilder<BatterySpreadBasketLeg>();
        var extrContributions = new List<double>();
        var degDeltaContributions = new List<double>();
        var expIntDeg = (double[])intrinsic.IntervalDegradationCost.Clone();

        var charge = (double[])intrinsic.ChargeMwh.Clone();
        var discharge = (double[])intrinsic.DischargeMwh.Clone();
        void RecordActivity(CandidateSpreadPair pair, double allocation)
        {
            // Matched cycles are already in the intrinsic plan. Residual cycles start at zero.
            var probabilityChange = pair.ExerciseProb - pair.IntrinsicHit;
            var delta = allocation * probabilityChange;
            charge[pair.ChargeIdx] += delta / input.EtaCharge;
            discharge[pair.DischargeIdx] += delta * input.EtaDischarge;
            degDeltaContributions.Add(allocation * (pair.DegChargeUnit + pair.DegDischargeUnit) * probabilityChange);
            expIntDeg[pair.ChargeIdx] += allocation * pair.DegChargeUnit * probabilityChange;
            expIntDeg[pair.DischargeIdx] += allocation * pair.DegDischargeUnit * probabilityChange;
        }

        for (var i = 0; i < unwindCandidates.Count; i++)
        {
            var c = unwindCandidates[i];
            var env = c.IsReverse ? upHeadroom : downHeadroom;
            var lo = Math.Min(c.ChargeIdx, c.DischargeIdx);
            var hi = Math.Max(c.ChargeIdx, c.DischargeIdx) - 1;
            var spanCap = MinEnvelopeSpan(env, lo, hi);

            var allocInt = Math.Min(Math.Min(intrChgRem[c.ChargeIdx], intrDisRem[c.DischargeIdx]), spanCap);
            if (allocInt <= Eps) continue;

            intrChgRem[c.ChargeIdx] -= allocInt;
            intrDisRem[c.DischargeIdx] -= allocInt;
            for (var k = lo; k <= hi; k++) env[k] = Math.Max(0.0, env[k] - allocInt);

            var contrib = allocInt * c.ExtrinsicUnit;
            extrContributions.Add(contrib);
            RecordActivity(c, allocInt);

            legs.Add(new BatterySpreadBasketLeg(
                c.ChargeIdx,
                input.Intervals[c.ChargeIdx].Interval.Start,
                c.DischargeIdx,
                input.Intervals[c.DischargeIdx].Interval.Start,
                c.IsReverse,
                DoubleToExact(allocInt),
                DoubleToExact(allocInt / input.EtaCharge),
                DoubleToExact(allocInt * input.EtaDischarge),
                DoubleToExact(input.DischargeForwards[c.DischargeIdx]),
                DoubleToExact(input.ChargeForwards[c.ChargeIdx]),
                DoubleToExact(c.TotalStrike),
                DoubleToExact(c.Rho),
                DoubleToExact(c.Years),
                DoubleToExact(c.IntrinsicUnit),
                DoubleToExact(c.OptionUnit),
                DoubleToExact(c.ExtrinsicUnit),
                DoubleToExact(contrib)));
        }

        // Phase B: Allocate residual arbitrage spread options strictly within remaining power, directional SoC headroom,
        // single-direction locks, and remaining throughput cap.
        ct.ThrowIfCancellationRequested();
        var residualCandidates = new List<CandidateSpreadPair>();
        if (remainingGridTp > Eps)
        {
            for (var tc = 0; tc < n; tc++)
            {
                if (remChgInt[tc] <= Eps || usedDir[tc] == -1) continue;
                for (var td = 0; td < n; td++)
                {
                    if (tc == td || remDisInt[td] <= Eps || usedDir[td] == 1) continue;
                    if (TryBuildCandidate(tc, td, isUnwind: false, out var cand))
                        residualCandidates.Add(cand);
                }
            }
            residualCandidates.Sort(CompareCandidates);
        }

        for (var i = 0; i < residualCandidates.Count; i++)
        {
            var c = residualCandidates[i];
            if (usedDir[c.ChargeIdx] == -1 || usedDir[c.DischargeIdx] == 1)
                continue;

            var env = c.IsReverse ? downHeadroom : upHeadroom;
            var lo = Math.Min(c.ChargeIdx, c.DischargeIdx);
            var hi = Math.Max(c.ChargeIdx, c.DischargeIdx) - 1;
            var spanCap = MinEnvelopeSpan(env, lo, hi);
            var tpCap = double.IsPositiveInfinity(remainingGridTp)
                ? double.PositiveInfinity
                : remainingGridTp / gridTpPerInternalMwh;

            var allocInt = Math.Min(Math.Min(remChgInt[c.ChargeIdx], remDisInt[c.DischargeIdx]), Math.Min(spanCap, tpCap));
            if (allocInt <= Eps) continue;

            remChgInt[c.ChargeIdx] -= allocInt;
            remDisInt[c.DischargeIdx] -= allocInt;
            usedDir[c.ChargeIdx] = 1;
            usedDir[c.DischargeIdx] = -1;
            for (var k = lo; k <= hi; k++) env[k] = Math.Max(0.0, env[k] - allocInt);
            if (!double.IsPositiveInfinity(remainingGridTp))
                remainingGridTp = Math.Max(0.0, remainingGridTp - allocInt * gridTpPerInternalMwh);

            var contrib = allocInt * c.ExtrinsicUnit;
            extrContributions.Add(contrib);
            RecordActivity(c, allocInt);

            legs.Add(new BatterySpreadBasketLeg(
                c.ChargeIdx,
                input.Intervals[c.ChargeIdx].Interval.Start,
                c.DischargeIdx,
                input.Intervals[c.DischargeIdx].Interval.Start,
                c.IsReverse,
                DoubleToExact(allocInt),
                DoubleToExact(allocInt / input.EtaCharge),
                DoubleToExact(allocInt * input.EtaDischarge),
                DoubleToExact(input.DischargeForwards[c.DischargeIdx]),
                DoubleToExact(input.ChargeForwards[c.ChargeIdx]),
                DoubleToExact(c.TotalStrike),
                DoubleToExact(c.Rho),
                DoubleToExact(c.Years),
                DoubleToExact(c.IntrinsicUnit),
                DoubleToExact(c.OptionUnit),
                DoubleToExact(c.ExtrinsicUnit),
                DoubleToExact(contrib)));
        }

        var openingSoc = new double[n];
        var closingSoc = new double[n];
        var throughput = new double[n];
        var soc = input.OpeningSoc;
        var totalCharge = 0.0;
        var totalDischarge = 0.0;
        for (var t = 0; t < n; t++)
        {
            if (expIntDeg[t] < 0.0 && expIntDeg[t] > -1e-10) expIntDeg[t] = 0.0;
            openingSoc[t] = soc;
            totalCharge += charge[t];
            totalDischarge += discharge[t];
            soc += charge[t] * input.EtaCharge - discharge[t] / input.EtaDischarge;
            closingSoc[t] = soc;
            throughput[t] = input.OpeningThroughput + totalCharge + totalDischarge;
        }

        var basketExtrinsic = extrContributions.Count == 0
            ? 0.0
            : DeterministicBinary64.CanonicalSum(extrContributions.ToArray());
        var basketDegDelta = degDeltaContributions.Count == 0
            ? 0.0
            : DeterministicBinary64.CanonicalSum(degDeltaContributions.ToArray());
        var totalOperatingPv = intrinsic.OperatingPv + basketExtrinsic;
        var expectedDegradation = intrinsic.DegradationCost + basketDegDelta;
        if (expectedDegradation < 0.0 && expectedDegradation > -1e-10) expectedDegradation = 0.0;

        var work = new BatteryExtrinsicWork(
            n, graph.SocGrid.Length, graph.ThroughputGrid.Length,
            graph.PeakPhysicalStates, graph.TotalPhysicalStates,
            0, 0, 0, graph.TotalPhysicalStates + unwindCandidates.Count + residualCandidates.Count, 0, 0, legs.Count);

        return new SolverOutput(
            totalOperatingPv,
            intrinsic.OperatingPv,
            expectedDegradation,
            intrinsic.DegradationCost,
            totalCharge,
            totalDischarge,
            totalCharge + totalDischarge,
            soc,
            charge,
            discharge,
            openingSoc,
            closingSoc,
            throughput,
            expIntDeg,
            legs.ToImmutable(),
            work);
    }

    private sealed record CandidateSpreadPair(
        int ChargeIdx,
        int DischargeIdx,
        bool IsReverse,
        bool IsUnwind,
        double TotalStrike,
        double Rho,
        double Years,
        double IntrinsicUnit,
        double OptionUnit,
        double ObjectiveExtrinsicUnit,
        double ExtrinsicUnit,
        double DegChargeUnit,
        double DegDischargeUnit,
        double ExerciseProb,
        double IntrinsicHit);

    private static (double OptionUnit, double IntrinsicUnit, double ExtrinsicUnit, double ExerciseProb) PriceSpreadPair(
        double longLeg,
        double shortLeg,
        double strike,
        double volL,
        double volS,
        double rho,
        double years,
        bool isKirk)
    {
        var intrinsic = Math.Max(0.0, longLeg - shortLeg - strike);
        var sqrtT = Math.Sqrt(years);

        if (!isKirk)
        {
            // Bachelier normal spread call using exact 30-place LatticeDecimal.BachelierCallUnitPrice.
            var sL = volL * longLeg;
            var sS = volS * shortLeg;
            var varSpread = Math.Max(0.0, sL * sL + sS * sS - 2.0 * rho * sL * sS);
            var nu = Math.Sqrt(varSpread) * sqrtT;
            if (nu <= 1e-12)
                return (intrinsic, intrinsic, 0.0, longLeg - shortLeg > strike ? 1.0 : 0.0);

            var fwdSpread = longLeg - shortLeg - strike;
            var priceLd = LatticeDecimal.BachelierCallUnitPrice(
                LatticeDecimal.From(DoubleToExact(fwdSpread)),
                LatticeDecimal.From(DoubleToExact(nu)));
            var price = ExactToDouble(priceLd.ToExact());
            var d = fwdSpread / nu;
            var prob = DeterministicBinary64.NormalCdf(d);
            var opt = Math.Max(intrinsic, price);
            return (opt, intrinsic, Math.Max(0.0, opt - intrinsic), prob);
        }

        // Kirk lognormal spread call using exact 30-place KirkSpreadCall.UnitPrice.
        if (longLeg <= 1e-12 || shortLeg <= 1e-12 || shortLeg + strike <= 1e-12)
            throw new MarketDataException("battery_extrinsic_price",
                "Kirk lognormal spread option requires strictly positive discharge and charge legs with shortLeg + strike > 0.");

        var ratio = shortLeg / (shortLeg + strike);
        var effVar = Math.Max(0.0, volL * volL - 2.0 * rho * volL * volS * ratio + volS * volS * ratio * ratio);
        var sigmaK = Math.Sqrt(effVar) * sqrtT;
        if (sigmaK <= 1e-12)
            return (intrinsic, intrinsic, 0.0, longLeg > shortLeg + strike ? 1.0 : 0.0);

        var inputs = new SpreadCallInputs(
            LatticeDecimal.From(DoubleToExact(longLeg)),
            LatticeDecimal.From(DoubleToExact(shortLeg)),
            LatticeDecimal.From(DoubleToExact(strike)),
            LatticeDecimal.From(DoubleToExact(volL)),
            LatticeDecimal.From(DoubleToExact(volS)),
            LatticeDecimal.From(DoubleToExact(rho)),
            LatticeDecimal.From(DoubleToExact(years)),
            LatticeDecimal.From(ExactDecimal.Parse("1")));
        var kirkPrice = ExactToDouble(KirkSpreadCall.UnitPrice(inputs).ToExact());
        var optK = Math.Max(intrinsic, kirkPrice);

        // Compute Kirk exercise probability Phi(d2) directly in DeterministicBinary64.
        var d2 = (DeterministicBinary64.Log(longLeg / (shortLeg + strike)) - 0.5 * effVar * years) / sigmaK;
        var probK = DeterministicBinary64.NormalCdf(d2);
        return (optK, intrinsic, Math.Max(0.0, optK - intrinsic), probK);
    }

    private static double MinEnvelopeSpan(double[] env, int lo, int hi)
    {
        var min = double.PositiveInfinity;
        for (var k = lo; k <= hi; k++)
            if (env[k] < min) min = env[k];
        return min;
    }

    // ---- Standardized Hull-White Arithmetic OU Trinomial Tree ----

    private sealed record OuTreeStep(int[] DownIdx, int[] MidIdx, int[] UpIdx, double[] ProbDown, double[] ProbMid, double[] ProbUp);

    private sealed record StandardizedOuTree(
        int[] NodeCount,
        double[][] NormalizedNodeValues,
        double[] NodeScale,
        OuTreeStep[] Steps,
        int MaxNodes);

    private static StandardizedOuTree BuildStandardizedOuTree(int epochCount, double[] epochTimes, double alpha)
    {
        var nodeCount = new int[epochCount];
        var rawVals = new double[epochCount][];
        var normVals = new double[epochCount][];
        var nodeScale = new double[epochCount];
        var steps = new OuTreeStep[Math.Max(0, epochCount - 1)];

        nodeCount[0] = 1;
        rawVals[0] = [0.0];
        normVals[0] = [0.0];
        nodeScale[0] = 0.0;
        if (epochCount == 1)
            return new StandardizedOuTree(nodeCount, normVals, nodeScale, steps, 1);

        // Compute median positive step spacing so standardized variance v_norm stays tightly centered around 0.5.
        var qSteps = new double[epochCount - 1];
        var qMax = 0.0;
        for (var e = 0; e < epochCount - 1; e++)
        {
            var dt = Math.Max(1e-12, epochTimes[e + 1] - epochTimes[e]);
            var q = OuVariance(alpha, dt);
            qSteps[e] = q;
            if (q > qMax) qMax = q;
        }
        // Choose dy = sqrt(2 * qMax) so q_e / dy^2 <= 0.5 for every step.
        var dy = Math.Sqrt(2.0 * Math.Max(qMax, 1e-18));
        var maxHalfWidth = 24; // Limits tree width to <= 49 nodes per epoch (well over +-6 sigma)

        var half = new int[epochCount];
        half[0] = 0;
        var probs = new double[1] { 1.0 };
        var maxNodes = 1;

        for (var e = 0; e < epochCount - 1; e++)
        {
            var dt = Math.Max(1e-12, epochTimes[e + 1] - epochTimes[e]);
            var decay = alpha > 1e-12 ? DeterministicBinary64.Exp(-alpha * dt) : 1.0;
            var vNorm = qSteps[e] / (dy * dy); // in (0, 0.5]
            var prevHalf = half[e];
            var nextHalf = Math.Min(maxHalfWidth, prevHalf + 1);
            half[e + 1] = nextHalf;

            var mPrev = 2 * prevHalf + 1;
            var mNext = 2 * nextHalf + 1;
            nodeCount[e + 1] = mNext;
            if (mNext > maxNodes) maxNodes = mNext;

            var downIdx = new int[mPrev];
            var midIdx = new int[mPrev];
            var upIdx = new int[mPrev];
            var pDown = new double[mPrev];
            var pMid = new double[mPrev];
            var pUp = new double[mPrev];
            var nextProbs = new double[mNext];

            for (var m = 0; m < mPrev; m++)
            {
                var j = m - prevHalf;
                var mu = decay * j;
                var k = (int)Math.Round(mu, MidpointRounding.ToEven);
                // Clamp center so {k-1, k, k+1} fits inside [-nextHalf, +nextHalf].
                if (k > nextHalf - 1) k = nextHalf - 1;
                if (k < -(nextHalf - 1)) k = -(nextHalf - 1);
                var eta = mu - k;

                double pu, pm, pd;
                if (vNorm + eta * eta >= Math.Abs(eta) && vNorm + eta * eta <= 1.0)
                {
                    pu = 0.5 * (vNorm + eta * eta + eta);
                    pd = 0.5 * (vNorm + eta * eta - eta);
                    pm = 1.0 - vNorm - eta * eta;
                }
                else
                {
                    // Guard for highly non-uniform step sizes: exact mean-preserving nonnegative 3-point weights.
                    var clampedEta = Math.Clamp(eta, -1.0, 1.0);
                    var vEff = Math.Clamp(vNorm, Math.Abs(clampedEta) - clampedEta * clampedEta, 1.0 - clampedEta * clampedEta);
                    pu = Math.Max(0.0, 0.5 * (vEff + clampedEta * clampedEta + clampedEta));
                    pd = Math.Max(0.0, 0.5 * (vEff + clampedEta * clampedEta - clampedEta));
                    pm = Math.Max(0.0, 1.0 - pu - pd);
                    var sum = pu + pm + pd;
                    pu /= sum;
                    pm /= sum;
                    pd /= sum;
                }

                downIdx[m] = (k - 1) + nextHalf;
                midIdx[m] = k + nextHalf;
                upIdx[m] = (k + 1) + nextHalf;
                pDown[m] = pd;
                pMid[m] = pm;
                pUp[m] = pu;

                nextProbs[downIdx[m]] += probs[m] * pd;
                nextProbs[midIdx[m]] += probs[m] * pm;
                nextProbs[upIdx[m]] += probs[m] * pu;
            }

            steps[e] = new OuTreeStep(downIdx, midIdx, upIdx, pDown, pMid, pUp);
            probs = nextProbs;

            var rv = new double[mNext];
            double mean = 0.0;
            for (var m = 0; m < mNext; m++)
            {
                rv[m] = (m - nextHalf) * dy;
                mean += probs[m] * rv[m];
            }
            double variance = 0.0;
            for (var m = 0; m < mNext; m++)
            {
                var d = rv[m] - mean;
                variance += probs[m] * d * d;
            }
            var sd = variance > 1e-18 ? Math.Sqrt(variance) : 0.0;
            rawVals[e + 1] = rv;
            nodeScale[e + 1] = sd;
            var nv = new double[mNext];
            for (var m = 0; m < mNext; m++)
                nv[m] = sd > 1e-18 ? (rv[m] - mean) / sd : 0.0;
            normVals[e + 1] = nv;
        }

        return new StandardizedOuTree(nodeCount, normVals, nodeScale, steps, maxNodes);
    }

    // ---- 2-Factor Short/Long Correlated OU Simulation for LSMC ----

    private sealed record TwoFactorSimulation(
        double[][] DischargePrices,
        double[][] ChargePrices,
        double[][] FactorS,
        double[][] FactorL,
        double[][] FactorChargeZ);

    private static TwoFactorSimulation SimulateTwoFactorPaths(
        PreparedInputs input,
        double alphaS,
        double alphaL,
        double wS,
        double wL,
        double rhoSL,
        int paths,
        long seed)
    {
        var n = input.Intervals.Length;
        var half = paths / 2;
        var disPrices = new double[n][];
        var chgPrices = new double[n][];
        var fS = new double[n][];
        var fL = new double[n][];
        var fChgZ = new double[n][];
        for (var t = 0; t < n; t++)
        {
            disPrices[t] = new double[paths];
            chgPrices[t] = new double[paths];
            fS[t] = new double[paths];
            fL[t] = new double[paths];
            fChgZ[t] = new double[paths];
        }

        // Normalize factor weights so scale-invariant combinations (e.g. wS=1e-6, wL=0) never underflow variance guards.
        var wSum = wS + wL;
        var wSn = wSum > 0.0 ? wS / wSum : 0.0;
        var wLn = wSum > 0.0 ? wL / wSum : 0.0;

        // Precompute exact bivariate OU transition matrices from t_{k-1} to t_k (with t_{-1} = 0).
        var decS = new double[n];
        var decL = new double[n];
        var l11 = new double[n];
        var l21 = new double[n];
        var l22 = new double[n];
        var stdS = new double[n];
        var stdL = new double[n];
        var scaleU = new double[n];
        var wDis = new double[n];
        var wChg = new double[n];
        var prevYr = 0.0;

        for (var t = 0; t < n; t++)
        {
            var yr = input.IntervalStartYears[t];
            var dt = Math.Max(0.0, yr - prevYr);
            prevYr = yr;

            decS[t] = alphaS > 1e-12 ? DeterministicBinary64.Exp(-alphaS * dt) : 1.0;
            decL[t] = alphaL > 1e-12 ? DeterministicBinary64.Exp(-alphaL * dt) : 1.0;
            var s11 = OuVariance(alphaS, dt);
            var s22 = OuVariance(alphaL, dt);
            var s12 = rhoSL * OuVariance(0.5 * (alphaS + alphaL), dt);
            l11[t] = Math.Sqrt(Math.Max(0.0, s11));
            l21[t] = l11[t] > 1e-15 ? s12 / l11[t] : 0.0;
            l22[t] = Math.Sqrt(Math.Max(0.0, s22 - l21[t] * l21[t]));

            var varS = OuVariance(alphaS, yr);
            var varL = OuVariance(alphaL, yr);
            stdS[t] = varS > 1e-18 ? Math.Sqrt(varS) : 0.0;
            stdL[t] = varL > 1e-18 ? Math.Sqrt(varL) : 0.0;

            var varU = wSn * wSn * varS
                       + wLn * wLn * varL
                       + 2.0 * wSn * wLn * rhoSL * OuVariance(0.5 * (alphaS + alphaL), yr);
            scaleU[t] = varU > 1e-18 ? Math.Sqrt(varU) : 0.0;

            var sqrtT = yr > 0.0 ? Math.Sqrt(yr) : 0.0;
            wDis[t] = input.HasFloatingDischarge ? input.DischargeVols[t] * input.DischargeForwards[t] * sqrtT : 0.0;
            wChg[t] = input.HasFloatingCharge ? input.ChargeVols[t] * input.ChargeForwards[t] * sqrtT : 0.0;
        }

        var rng = new SplitMix64(unchecked((ulong)seed));
        var dual = input.DistinctFloatingCurves;

        for (var h = 0; h < half; h++)
        {
            var pPos = h;
            var pNeg = h + half;
            double xS = 0.0, xL = 0.0;
            double xS2 = 0.0, xL2 = 0.0;

            for (var t = 0; t < n; t++)
            {
                var (z1, z2) = NextNormalPair(ref rng);
                xS = decS[t] * xS + l11[t] * z1;
                xL = decL[t] * xL + l21[t] * z1 + l22[t] * z2;

                var su = scaleU[t];
                var uVal = wSn * xS + wLn * xL;
                var zFirst = su > 1e-15 ? uVal / su : 0.0;

                double zSecond;
                if (!dual)
                {
                    zSecond = zFirst;
                }
                else
                {
                    var (z3, z4) = NextNormalPair(ref rng);
                    xS2 = decS[t] * xS2 + l11[t] * z3;
                    xL2 = decL[t] * xL2 + l21[t] * z3 + l22[t] * z4;
                    var zOrth = su > 1e-15 ? (wSn * xS2 + wLn * xL2) / su : 0.0;
                    var rho = input.CrossCurveMonthCorrelations[t];
                    zSecond = rho * zFirst + Math.Sqrt(Math.Max(0.0, 1.0 - rho * rho)) * zOrth;
                }

                var zDis = input.DischargeCurveIndex[t] == 1 ? zSecond : zFirst;
                var zChg = input.ChargeCurveIndex[t] == 1 ? zSecond : zFirst;

                // Store exact antithetic pair (+Z and -Z -> exact zero sample mean => exact forward matching)
                // and unit-variance standardized factor regressors so OLS ridge is strictly weight-scale invariant.
                fS[t][pPos] = stdS[t] > 1e-15 ? xS / stdS[t] : 0.0;
                fS[t][pNeg] = -fS[t][pPos];
                fL[t][pPos] = stdL[t] > 1e-15 ? xL / stdL[t] : 0.0;
                fL[t][pNeg] = -fL[t][pPos];
                fChgZ[t][pPos] = zSecond;
                fChgZ[t][pNeg] = -zSecond;

                disPrices[t][pPos] = input.DischargeForwards[t] + wDis[t] * zDis;
                disPrices[t][pNeg] = input.DischargeForwards[t] - wDis[t] * zDis;
                chgPrices[t][pPos] = input.ChargeForwards[t] + wChg[t] * zChg;
                chgPrices[t][pNeg] = input.ChargeForwards[t] - wChg[t] * zChg;
            }
        }

        return new TwoFactorSimulation(disPrices, chgPrices, fS, fL, fChgZ);
    }

    // ---- Shared Transition, Degradation, Regression & Utility Helpers ----

    private readonly record struct ParsedDegradation(double Rate, int BasisKind)
    {
        public static ParsedDegradation Parse(BatteryDegradationPolicy policy)
        {
            if (policy.Mode != BatteryDegradationPolicy.LinearThroughput || policy.CostPerMwh is not { } costExact)
                return new ParsedDegradation(0.0, 0);
            var rate = ExactToDouble(costExact);
            if (rate <= 0.0) return new ParsedDegradation(0.0, 0);
            var kind = policy.Basis switch
            {
                BatteryDegradationPolicy.BasisGridThroughput => 1,
                BatteryDegradationPolicy.BasisDischargedEnergy => 2,
                BatteryDegradationPolicy.BasisFullCycleEquivalent => 3,
                _ => 0
            };
            return new ParsedDegradation(rate, kind);
        }

        public double Cost(double gridChargeMwh, double gridDischargeMwh, double etaCharge, double etaDischarge, double discountFactor)
        {
            if (BasisKind == 0) return 0.0;
            var qty = BasisKind switch
            {
                1 => gridChargeMwh + gridDischargeMwh,
                2 => gridDischargeMwh,
                3 => 0.5 * (gridChargeMwh * etaCharge + gridDischargeMwh / etaDischarge),
                _ => 0.0
            };
            return discountFactor * Rate * qty;
        }

        public (double ChargeUnit, double DischargeUnit) SplitPerInternalMwh(
            double etaCharge,
            double etaDischarge,
            double dfVarCharge,
            double dfVarDischarge) =>
            BasisKind switch
            {
                1 => (Rate * dfVarCharge / etaCharge, Rate * dfVarDischarge * etaDischarge),
                2 => (0.0, Rate * dfVarDischarge * etaDischarge),
                3 => (0.5 * Rate * dfVarCharge, 0.5 * Rate * dfVarDischarge),
                _ => (0.0, 0.0)
            };
    }

    private readonly record struct FeasibleTransition(
        int NextSoc,
        double QChg,
        double QDis,
        double NextTp,
        double VarFee,
        double DegCost,
        int U0,
        int U1,
        double W0,
        double W1);

    private static FeasibleTransition[][,][] BuildTransitionTable(
        PreparedInputs input,
        BatteryStateGraph graph,
        ParsedDegradation degradation)
    {
        var n = input.Intervals.Length;
        var sCount = graph.SocGrid.Length;
        var uCount = graph.ThroughputGrid.Length;
        var table = new FeasibleTransition[n][,][];
        var buf = new List<FeasibleTransition>(sCount);

        for (var t = 0; t < n; t++)
        {
            var tableT = new FeasibleTransition[sCount, uCount][];
            var maxChg = input.MaxChargeMwh[t];
            var maxDis = input.MaxDischargeMwh[t];
            var dfVar = input.ThroughputDiscounts[t];

            for (var s = 0; s < sCount; s++)
            {
                var eSoc = graph.SocGrid[s];
                for (var u = 0; u < uCount; u++)
                {
                    if (!graph.Reachable[t, s, u]) continue;
                    var tp = graph.ThroughputGrid[u];
                    buf.Clear();
                    for (var ns = 0; ns < sCount; ns++)
                    {
                        if (!TryTransition(eSoc, graph.SocGrid[ns], input.EtaCharge, input.EtaDischarge, maxChg, maxDis, tp, input.MaxThroughput, out var qChg, out var qDis, out var dTp))
                            continue;
                        var nextTp = tp + dTp;
                        LocateThroughputBracket(graph.ThroughputGrid, nextTp, out var u0, out var u1, out var w1);
                        if (!graph.Reachable[t + 1, ns, u0] || !graph.Reachable[t + 1, ns, u1]) continue;
                        var varFee = dfVar * input.VariableCost * (qChg + qDis);
                        var degCost = degradation.Cost(qChg, qDis, input.EtaCharge, input.EtaDischarge, dfVar);
                        buf.Add(new FeasibleTransition(ns, qChg, qDis, nextTp, varFee, degCost, u0, u1, 1.0 - w1, w1));
                    }
                    if (buf.Count > 0) tableT[s, u] = buf.ToArray();
                }
            }
            table[t] = tableT;
        }
        return table;
    }

    private static List<FeasibleTransition> CollectFeasibleTransitions(
        PreparedInputs input,
        BatteryStateGraph graph,
        ParsedDegradation degParsed,
        int t,
        double eSoc,
        double tp,
        double maxChg,
        double maxDis,
        double dfVar)
    {
        var sCount = graph.SocGrid.Length;
        var list = new List<FeasibleTransition>(sCount);
        for (var ns = 0; ns < sCount; ns++)
        {
            if (!TryTransition(eSoc, graph.SocGrid[ns], input.EtaCharge, input.EtaDischarge, maxChg, maxDis, tp, input.MaxThroughput, out var qChg, out var qDis, out var dTp))
                continue;
            var nextTp = tp + dTp;
            LocateThroughputBracket(graph.ThroughputGrid, nextTp, out var u0, out var u1, out var w1);
            if (!graph.Reachable[t + 1, ns, u0] || !graph.Reachable[t + 1, ns, u1]) continue;
            var varFee = dfVar * input.VariableCost * (qChg + qDis);
            var degCost = degParsed.Cost(qChg, qDis, input.EtaCharge, input.EtaDischarge, dfVar);
            list.Add(new FeasibleTransition(ns, qChg, qDis, nextTp, varFee, degCost, u0, u1, 1.0 - w1, w1));
        }
        return list;
    }

    internal static bool TryTransition(
        double currentSoc,
        double nextSoc,
        double etaCharge,
        double etaDischarge,
        double maxChargeMwh,
        double maxDischargeMwh,
        double currentThroughput,
        double? maxThroughput,
        out double gridChargeMwh,
        out double gridDischargeMwh,
        out double deltaThroughput)
    {
        var dSoc = nextSoc - currentSoc;
        if (Math.Abs(dSoc) <= Eps)
        {
            gridChargeMwh = 0.0;
            gridDischargeMwh = 0.0;
            deltaThroughput = 0.0;
            return true;
        }
        if (dSoc > 0.0)
        {
            var qChg = dSoc / etaCharge;
            if (qChg > maxChargeMwh + 1e-8)
            {
                gridChargeMwh = gridDischargeMwh = deltaThroughput = 0.0;
                return false;
            }
            if (maxThroughput is { } cap && currentThroughput + qChg > cap + 1e-8)
            {
                gridChargeMwh = gridDischargeMwh = deltaThroughput = 0.0;
                return false;
            }
            gridChargeMwh = qChg;
            gridDischargeMwh = 0.0;
            deltaThroughput = qChg;
            return true;
        }
        else
        {
            var qDis = (-dSoc) * etaDischarge;
            if (qDis > maxDischargeMwh + 1e-8)
            {
                gridChargeMwh = gridDischargeMwh = deltaThroughput = 0.0;
                return false;
            }
            if (maxThroughput is { } cap && currentThroughput + qDis > cap + 1e-8)
            {
                gridChargeMwh = gridDischargeMwh = deltaThroughput = 0.0;
                return false;
            }
            gridChargeMwh = 0.0;
            gridDischargeMwh = qDis;
            deltaThroughput = qDis;
            return true;
        }
    }

    private static void LocateThroughputBracket(double[] tpGrid, double value, out int u0, out int u1, out double w1)
    {
        var len = tpGrid.Length;
        if (len <= 1 || value <= tpGrid[0] + 1e-12)
        {
            u0 = 0; u1 = 0; w1 = 0.0;
            return;
        }
        if (value >= tpGrid[len - 1] - 1e-12)
        {
            u0 = len - 1; u1 = len - 1; w1 = 0.0;
            return;
        }
        var lo = 0;
        var hi = len - 1;
        while (hi - lo > 1)
        {
            var mid = (lo + hi) >> 1;
            if (tpGrid[mid] <= value) lo = mid; else hi = mid;
        }
        u0 = lo;
        u1 = hi;
        var denom = tpGrid[u1] - tpGrid[u0];
        w1 = denom > 1e-15 ? Math.Clamp((value - tpGrid[u0]) / denom, 0.0, 1.0) : 0.0;
        if (w1 <= Eps)
        {
            u1 = u0;
            w1 = 0.0;
        }
        else if (w1 >= 1.0 - Eps)
        {
            u0 = u1;
            w1 = 0.0;
        }
    }

    private static bool TryInterpolateNext(
        BatteryStateGraph graph,
        double[,] nextGrid,
        int nextT,
        int nextS,
        double nextTp,
        out double value,
        out int u0,
        out int u1,
        out double w1)
    {
        LocateThroughputBracket(graph.ThroughputGrid, nextTp, out u0, out u1, out w1);
        if (!graph.Reachable[nextT, nextS, u0] || !graph.Reachable[nextT, nextS, u1])
        {
            value = NegInf;
            return false;
        }
        var v0 = nextGrid[nextS, u0];
        var v1 = nextGrid[nextS, u1];
        if (v0 <= NegInf * 0.5 || v1 <= NegInf * 0.5)
        {
            value = NegInf;
            return false;
        }
        value = (1.0 - w1) * v0 + w1 * v1;
        return true;
    }

    private static void RequirePositiveFloatingForwards(PreparedInputs input)
    {
        for (var t = 0; t < input.Intervals.Length; t++)
        {
            if (input.HasFloatingDischarge && input.DischargeForwards[t] <= 0.0)
                throw new MarketDataException("battery_extrinsic_price",
                    $"Floating discharge power forward on {input.Intervals[t].Interval.OperatingDate:yyyy-MM-dd} H{input.Intervals[t].Interval.HourBeginning:D2} must be strictly positive under relative log-return volatility marks.");
            if (input.HasFloatingCharge && input.ChargeForwards[t] <= 0.0)
                throw new MarketDataException("battery_extrinsic_price",
                    $"Floating charge power forward on {input.Intervals[t].Interval.OperatingDate:yyyy-MM-dd} H{input.Intervals[t].Interval.HourBeginning:D2} must be strictly positive under relative log-return volatility marks.");
        }
    }

    private static SolverOutput BuildZeroVolOutput(
        PreparedInputs input,
        BatteryStateGraph graph,
        IntrinsicDpResult intrinsic,
        int epochs,
        int leadNodes,
        int maxMarketNodes,
        long evaluated,
        int pathCount,
        int basisOrder) =>
        new(
            intrinsic.OperatingPv,
            intrinsic.OperatingPv,
            intrinsic.DegradationCost,
            intrinsic.DegradationCost,
            intrinsic.TotalChargeMwh,
            intrinsic.TotalDischargeMwh,
            intrinsic.TotalThroughputMwh,
            intrinsic.ClosingSocMwh,
            intrinsic.ChargeMwh,
            intrinsic.DischargeMwh,
            intrinsic.OpeningSocMwh,
            intrinsic.ClosingSocMwhArray,
            intrinsic.CumulativeThroughputMwh,
            intrinsic.IntervalDegradationCost,
            [],
            new BatteryExtrinsicWork(
                input.Intervals.Length, graph.SocGrid.Length, graph.ThroughputGrid.Length,
                graph.PeakPhysicalStates, graph.TotalPhysicalStates,
                epochs, leadNodes, maxMarketNodes, evaluated, pathCount, basisOrder, 0));

    private static double OuVariance(double alpha, double dt)
    {
        if (dt <= 0.0) return 0.0;
        if (alpha <= 1e-12) return dt;
        var x = 2.0 * alpha * dt;
        return x < 1e-5
            ? dt * (1.0 - 0.5 * x + (x * x) / 6.0)
            : (1.0 - DeterministicBinary64.Exp(-x)) / (2.0 * alpha);
    }

    private static void BuildGaussianQuadrature(int nodes, double tailSigmas, out double[] z, out double[] w)
    {
        if (nodes <= 1)
        {
            z = [0.0];
            w = [1.0];
            return;
        }
        z = new double[nodes];
        w = new double[nodes];
        var step = (2.0 * tailSigmas) / nodes;
        double sumW = 0.0;
        for (var i = 0; i < nodes; i++)
        {
            var zi = -tailSigmas + (i + 0.5) * step;
            var wi = DeterministicBinary64.Exp(-0.5 * zi * zi);
            z[i] = zi;
            w[i] = wi;
            sumW += wi;
        }
        // Normalize weights symmetrically so E[Z] = 0 and Var(Z) = 1 exactly on the finite grid.
        double varZ = 0.0;
        for (var i = 0; i < nodes; i++)
        {
            w[i] /= sumW;
            varZ += w[i] * z[i] * z[i];
        }
        var invSd = varZ > 1e-15 ? 1.0 / Math.Sqrt(varZ) : 1.0;
        for (var i = 0; i < nodes; i++) z[i] *= invSd;
    }

    private static int BasisColumnCount(bool activeS, bool activeL, bool dualFloating, int order)
    {
        var dims = (activeS ? 1 : 0) + (activeL ? 1 : 0) + (dualFloating ? 1 : 0);
        return order == 1 ? 1 + dims : 1 + dims + (dims * (dims + 1)) / 2;
    }

    private static void FillBasisMatrix(double[][] feat, TwoFactorSimulation sim, int t, bool activeS, bool activeL, bool dualFloating, int order)
    {
        for (var p = 0; p < feat.Length; p++)
            FillBasisRow(feat[p], sim, t, p, activeS, activeL, dualFloating, order);
    }

    private static void FillBasisRow(double[] row, TwoFactorSimulation sim, int t, int p, bool activeS, bool activeL, bool dualFloating, int order)
    {
        var c = 0;
        row[c++] = 1.0;
        var v0 = 0.0; var v1 = 0.0; var v2 = 0.0;
        var d = 0;
        if (activeS) { var v = sim.FactorS[t][p]; row[c++] = v; if (d == 0) v0 = v; else if (d == 1) v1 = v; else v2 = v; d++; }
        if (activeL) { var v = sim.FactorL[t][p]; row[c++] = v; if (d == 0) v0 = v; else if (d == 1) v1 = v; else v2 = v; d++; }
        if (dualFloating) { var v = sim.FactorChargeZ[t][p]; row[c++] = v; if (d == 0) v0 = v; else if (d == 1) v1 = v; else v2 = v; d++; }
        if (order == 2)
        {
            if (d >= 1) row[c++] = v0 * v0;
            if (d >= 2) { row[c++] = v0 * v1; row[c++] = v1 * v1; }
            if (d >= 3) { row[c++] = v0 * v2; row[c++] = v1 * v2; row[c++] = v2 * v2; }
        }
    }

    private static double[,] ComputeGramMatrix(double[][] feat, int paths, int cols)
    {
        var g = new double[cols, cols];
        for (var p = 0; p < paths; p++)
        {
            var r = feat[p];
            for (var i = 0; i < cols; i++)
            {
                var ri = r[i];
                for (var j = i; j < cols; j++)
                    g[i, j] += ri * r[j];
            }
        }
        var ridge = 1e-6 * paths;
        for (var i = 0; i < cols; i++)
        {
            g[i, i] += i == 0 ? 1e-10 * paths : ridge;
            for (var j = i + 1; j < cols; j++) g[j, i] = g[i, j];
        }
        return g;
    }

    private static double[] FitRidgeOls(double[,] gramL, double[][] feat, double[] y, int paths, int cols)
    {
        var rhs = new double[cols];
        for (var p = 0; p < paths; p++)
        {
            var yp = y[p];
            var r = feat[p];
            for (var i = 0; i < cols; i++) rhs[i] += r[i] * yp;
        }
        return SolveCholeskyFactored(gramL, rhs, cols);
    }

    private static double[,] FactorCholesky(double[,] a, int n)
    {
        var l = new double[n, n];
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j <= i; j++)
            {
                var sum = a[i, j];
                for (var k = 0; k < j; k++) sum -= l[i, k] * l[j, k];
                if (i == j)
                {
                    if (sum <= 1e-14) sum = 1e-14;
                    l[i, j] = Math.Sqrt(sum);
                }
                else
                {
                    l[i, j] = sum / l[j, j];
                }
            }
        }
        return l;
    }

    private static double[] SolveCholeskyFactored(double[,] l, double[] b, int n)
    {
        var z = new double[n];
        for (var i = 0; i < n; i++)
        {
            var sum = b[i];
            for (var k = 0; k < i; k++) sum -= l[i, k] * z[k];
            z[i] = sum / l[i, i];
        }
        var x = new double[n];
        for (var i = n - 1; i >= 0; i--)
        {
            var sum = z[i];
            for (var k = i + 1; k < n; k++) sum -= l[k, i] * x[k];
            x[i] = sum / l[i, i];
        }
        return x;
    }

    private static double Dot(double[] a, double[] b)
    {
        var s = 0.0;
        for (var i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    private struct SplitMix64
    {
        private ulong state;
        public SplitMix64(ulong seed) => state = seed;
        public ulong NextU64()
        {
            state += 0x9E3779B97F4A7C15UL;
            var z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
        public double NextUnitOpen() => ((NextU64() >> 11) + 0.5) * (1.0 / (1UL << 53));
    }

    private static (double Z1, double Z2) NextNormalPair(ref SplitMix64 rng)
    {
        // Marsaglia polar method using DeterministicBinary64.Log (zero Math.Cos/Sin).
        while (true)
        {
            var u = 2.0 * rng.NextUnitOpen() - 1.0;
            var v = 2.0 * rng.NextUnitOpen() - 1.0;
            var s = u * u + v * v;
            if (s > 1e-30 && s < 1.0)
            {
                var factor = Math.Sqrt(-2.0 * DeterministicBinary64.Log(s) / s);
                return (u * factor, v * factor);
            }
        }
    }

    private static double[] DeduplicateSorted(List<double> sorted, double tol)
    {
        var result = new List<double>(sorted.Count);
        foreach (var v in sorted)
        {
            if (result.Count == 0 || v - result[^1] > tol)
                result.Add(v);
        }
        return [.. result];
    }

    private static int FindExactIndex(double[] sorted, double target)
    {
        var best = 0;
        var bestDiff = Math.Abs(sorted[0] - target);
        for (var i = 1; i < sorted.Length; i++)
        {
            var d = Math.Abs(sorted[i] - target);
            if (d < bestDiff) { bestDiff = d; best = i; }
        }
        return best;
    }

    internal static double ExactToDouble(ExactDecimal value) =>
        double.Parse(value.ToString(), CultureInfo.InvariantCulture);

    internal static ExactDecimal DoubleToExact(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) >= MaxRepresentableDouble)
            throw new MarketDataException("battery_extrinsic_numeric",
                "Extrinsic battery calculation produced a non-finite or out-of-range numeric result.");
        var rounded = Math.Round(value, 12, MidpointRounding.ToEven);
        if (Math.Abs(rounded) < 1e-12) rounded = 0.0;
        try
        {
            return ExactDecimal.Parse(rounded.ToString("0.############", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            throw new MarketDataException("battery_extrinsic_numeric",
                "Extrinsic battery numeric conversion exceeded exact decimal bounds.");
        }
    }
}
