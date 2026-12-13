using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using OpenEtrm.MarketData.Options;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Gas;

/// <summary>
/// Resolved market inputs for one extrinsic gas storage valuation under a single scenario.
/// Pricers construct this purely from PricingInputs (forwards and VolatilityInput values).
/// </summary>
internal sealed record GasStorageResolvedDayInputs(
    GasStorageContractDay ContractDay,
    DateOnly DeliveryMonth,
    LatticeDecimal YearsToStart,
    ExactDecimal InjectionForwardMarket,
    ExactDecimal WithdrawalForwardMarket,
    ExactDecimal InjectionFixedCost,
    ExactDecimal WithdrawalFixedCost,
    LatticeDecimal InjectionVolatility,
    LatticeDecimal WithdrawalVolatility,
    LatticeDecimal CrossCurveCorrelation,
    LatticeDecimal DiscountFactor);

internal sealed record GasStorageSolverOutput(
    ExactDecimal OperatingPresentValue,
    ExactDecimal IntrinsicOperatingPresentValue,
    ImmutableArray<GasStorageExpectedDay> ExpectedDays,
    ImmutableArray<GasStorageCsoBasketLeg> CsoBasket,
    GasStorageExtrinsicWork Work);

/// <summary>
/// Deterministic numerical solvers for D512 Increment 8 Slice 8B (D576):
/// 1) 1-Factor Mean-Reverting Trinomial Lattice DP (gas_storage_1f_trinomial_dp_v1)
/// 2) 2-Factor Schwartz-Smith Seeded Antithetic LSMC (gas_storage_2f_lsmc_v1)
/// 3) Rolling Intrinsic + Calendar Spread Option Basket (gas_storage_rolling_intrinsic_cso_v1)
/// </summary>
internal static class GasStorageExtrinsicSolvers
{
    public const long MaximumDpStates = 25_000_000;
    private const long DpScale = 1_000_000_000_000L; // 10^12 exact integer DP scale
    private static readonly BigInteger WorkingScale = ExactDecimal.WorkingScale; // 10^18
    private static readonly BigInteger WorkingPerDp = WorkingScale / DpScale; // 10^6
    private static readonly BigInteger LatticePerDp = BigInteger.Pow(10, LatticeDecimal.FractionDigits) / DpScale; // 10^18
    private static readonly LatticeDecimal Zero = LatticeDecimal.Parse("0");
    private static readonly LatticeDecimal Half = LatticeDecimal.Parse("0.5");
    private static readonly LatticeDecimal One = LatticeDecimal.Parse("1");
    private static readonly LatticeDecimal Two = LatticeDecimal.Parse("2");
    private static readonly LatticeDecimal Three = LatticeDecimal.Parse("3");
    private static readonly LatticeDecimal ReferenceDayYears = One / LatticeDecimal.Parse("365");
    private static readonly LatticeDecimal TicksPerYear = LatticeDecimal.Parse((365L * TimeSpan.TicksPerDay).ToString(CultureInfo.InvariantCulture));
    private static readonly Int128 UnreachableI128 = Int128.MinValue / 4;

    internal sealed record InventoryBand(int Start, int End, int MaxUp, int MaxDown);

    internal sealed record InventoryGrid(
        int Levels,
        int Origin,
        ExactQuantity[] Inventories,
        double[] InventoryDoubles,
        BigInteger InjectedPerStepScaled,
        BigInteger WithdrawnPerStepScaled,
        double InjectedPerStepDouble,
        double WithdrawnPerStepDouble,
        LatticeDecimal InjectedPerStepLattice,
        LatticeDecimal WithdrawnPerStepLattice,
        int[] Up,
        int[] Down,
        InventoryBand[] Bands,
        bool[] Terminal,
        bool[,] Reachable);

    internal static InventoryGrid BuildInventoryGrid(
        GasStorageEntitlement entitlement,
        GasStorageState opening,
        GasStorageTerminal terminal,
        ExactDecimal inventoryStep,
        int dayCount,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        GasStoragePlans.ValidateEntitlement(entitlement);
        var unit = entitlement.Quantity;
        if (opening is null || opening.Inventory is null || opening.Inventory.Specification != unit)
            throw GasStoragePlans.Error("gas_storage_opening", "Supply the opening inventory in the contract's quantity.");
        GasStoragePlans.RequireCapacity(entitlement, opening.Inventory);
        GasStoragePlans.ValidateTerminal(entitlement, terminal);
        if (inventoryStep.CompareTo(default) <= 0)
            throw GasStoragePlans.Error("gas_storage_step", "Supply a positive inventory step in the contract's quantity.");

        var step = inventoryStep.ScaledValue;
        var injected = BigInteger.DivRem(step * WorkingScale, WorkingScale - entitlement.InjectionFuel.ScaledValue, out var injRem);
        var withdrawn = BigInteger.DivRem(step * (WorkingScale - entitlement.WithdrawalFuel.ScaledValue), WorkingScale, out var wdrRem);
        if (injRem != 0 || wdrRem != 0)
            throw GasStoragePlans.Error("gas_storage_step",
                "Choose an inventory step whose delivered quantities are exact decimals under the contract's fuel fractions.");

        var start = new SignedRatio(opening.Inventory.NumeratorValue, opening.Inventory.DenominatorValue);
        SignedRatio Dec(ExactDecimal v) => new(v.ScaledValue, WorkingScale);
        var width = Dec(inventoryStep);
        static BigInteger Floor(SignedRatio value) =>
            BigInteger.Divide(value.Numerator - (value.Numerator.Sign < 0 ? value.Denominator - 1 : 0), value.Denominator);

        var above = Floor((Dec(entitlement.MaximumInventory.Amount) - start) * new SignedRatio(width.Denominator, width.Numerator));
        var below = Floor((start - Dec(entitlement.MinimumInventory.Amount)) * new SignedRatio(width.Denominator, width.Numerator));
        if (above + below + 1 > GasStoragePlanProposals.MaximumLevels)
            throw GasStoragePlans.Error("gas_storage_work", "The inventory step gives more lattice levels than supported; choose a larger step.");

        var levels = (int)(above + below) + 1;
        var origin = (int)below;
        var inventories = new ExactQuantity[levels];
        var invDoubles = new double[levels];
        var up = new int[levels];
        var down = new int[levels];
        var rawBandUp = new int[levels];
        var rawBandDown = new int[levels];
        var bandIndices = new int[levels];

        for (var l = 0; l < levels; l++)
        {
            ct.ThrowIfCancellationRequested();
            var level = start + width * new SignedRatio(l - origin, 1);
            inventories[l] = new ExactQuantity(level.Numerator, level.Denominator, unit);
            invDoubles[l] = DeterministicBinary64.FromRatio(level);
            var bandIdx = GasStoragePlans.Band(entitlement, inventories[l]);
            bandIndices[l] = bandIdx;
            var ratchet = entitlement.Ratchets[bandIdx];
            var maxUp = (int)BigInteger.Min(levels - 1, BigInteger.Divide(ratchet.MaximumDailyInjection.Amount.ScaledValue, injected));
            var maxDown = (int)BigInteger.Min(levels - 1, BigInteger.Divide(ratchet.MaximumDailyWithdrawal.Amount.ScaledValue, withdrawn));
            rawBandUp[l] = maxUp;
            rawBandDown[l] = maxDown;
            up[l] = Math.Min(levels - 1 - l, maxUp);
            down[l] = Math.Min(l, maxDown);
        }

        // Partition contiguous inventory levels by opening ratchet band (each band has constant MaxUp / MaxDown).
        var bands = new List<InventoryBand>();
        var bStart = 0;
        while (bStart < levels)
        {
            var bEnd = bStart;
            var bIdx = bandIndices[bStart];
            while (bEnd + 1 < levels && bandIndices[bEnd + 1] == bIdx) bEnd++;
            bands.Add(new InventoryBand(bStart, bEnd, rawBandUp[bStart], rawBandDown[bStart]));
            bStart = bEnd + 1;
        }

        var low = ExactQuantity.FromQuantity(terminal.MinimumInventory);
        var high = ExactQuantity.FromQuantity(terminal.MaximumInventory);
        var termMask = new bool[levels];
        for (var l = 0; l < levels; l++)
            termMask[l] = GasStoragePlans.Compare(inventories[l], low) >= 0 && GasStoragePlans.Compare(inventories[l], high) <= 0;

        // Exact O(D * L) forward + backward reachability over all days using difference & prefix-sum arrays.
        var fwdReach = new bool[dayCount + 1, levels];
        fwdReach[0, origin] = true;
        var diff = new int[levels + 1];
        for (var d = 0; d < dayCount; d++)
        {
            ct.ThrowIfCancellationRequested();
            Array.Clear(diff);
            for (var l = 0; l < levels; l++)
            {
                if (!fwdReach[d, l]) continue;
                diff[l - down[l]]++;
                diff[l + up[l] + 1]--;
            }
            var acc = 0;
            for (var nl = 0; nl < levels; nl++)
            {
                acc += diff[nl];
                if (acc > 0) fwdReach[d + 1, nl] = true;
            }
        }

        var bwdReach = new bool[dayCount + 1, levels];
        for (var l = 0; l < levels; l++) bwdReach[dayCount, l] = termMask[l];
        var bwdPrefix = new int[levels + 1];
        for (var d = dayCount - 1; d >= 0; d--)
        {
            ct.ThrowIfCancellationRequested();
            bwdPrefix[0] = 0;
            for (var nl = 0; nl < levels; nl++)
                bwdPrefix[nl + 1] = bwdPrefix[nl] + (bwdReach[d + 1, nl] ? 1 : 0);
            for (var l = 0; l < levels; l++)
            {
                if (bwdPrefix[l + up[l] + 1] - bwdPrefix[l - down[l]] > 0)
                    bwdReach[d, l] = true;
            }
        }

        var reachable = new bool[dayCount + 1, levels];
        for (var d = 0; d <= dayCount; d++)
            for (var l = 0; l < levels; l++)
                reachable[d, l] = fwdReach[d, l] && bwdReach[d, l];

        if (!reachable[0, origin])
            throw GasStoragePlans.Error("gas_storage_infeasible",
                "No plan on this inventory lattice ends inside the stated terminal inventory range within the contract's limits.");

        var injExact = ExactDecimal.FromScaled(injected);
        var wdrExact = ExactDecimal.FromScaled(withdrawn);
        return new InventoryGrid(
            levels,
            origin,
            inventories,
            invDoubles,
            injected,
            withdrawn,
            DeterministicBinary64.FromExact(injExact),
            DeterministicBinary64.FromExact(wdrExact),
            LatticeDecimal.From(injExact),
            LatticeDecimal.From(wdrExact),
            up,
            down,
            [.. bands],
            termMask,
            reachable);
    }

    internal static GasStorageProposal SolveIntrinsicBaseline(
        GasStorageEntitlement entitlement,
        GasStorageState opening,
        GasStorageTerminal terminal,
        ExactDecimal inventoryStep,
        ImmutableArray<GasStorageResolvedDayInputs> days,
        CancellationToken ct)
    {
        var dayPrices = days.Select(d =>
        {
            var df = d.DiscountFactor.ToExact();
            var injCost = (d.InjectionForwardMarket + d.InjectionFixedCost) * df;
            var wdrVal = (d.WithdrawalForwardMarket - d.WithdrawalFixedCost) * df;
            return new GasStorageDayPrice(d.ContractDay.GasDay, injCost, wdrVal);
        }).ToImmutableArray();
        return GasStoragePlanProposals.Propose(
            entitlement, opening, terminal, dayPrices,
            new Quantity(inventoryStep, entitlement.Quantity),
            GasStoragePlanProposals.RangeImplementation, ct);
    }

    private static ImmutableArray<GasStorageExpectedDay> IntrinsicExpectedDays(
        GasStorageProposal intrinsic,
        ImmutableArray<GasStorageResolvedDayInputs> days) =>
        intrinsic.Plan.Days.Select((d, idx) =>
        {
            var r = days[idx];
            return new GasStorageExpectedDay(
                d.Day.GasDay.OperatingDate,
                d.Opening.ToQuantity(new AmountFormat(6, CashTieRule.ToEven, false, true)).Amount,
                d.Closing.ToQuantity(new AmountFormat(6, CashTieRule.ToEven, false, true)).Amount,
                d.Day.Injection.Amount,
                d.Day.Withdrawal.Amount,
                r.InjectionForwardMarket,
                r.WithdrawalForwardMarket,
                r.InjectionVolatility.ToExact(),
                r.WithdrawalVolatility.ToExact());
        }).ToImmutableArray();

    internal static GasStorageSolverOutput Solve(
        GasStorageEntitlement entitlement,
        GasStorageState opening,
        GasStorageTerminal terminal,
        InventoryGrid grid,
        GasStorageExtrinsicPolicy policy,
        ImmutableArray<GasStorageResolvedDayInputs> days,
        DateTimeOffset calculationAt,
        bool includeDetail,
        CancellationToken ct)
    {
        policy.Validate();
        var allZeroVol = true;
        foreach (var d in days)
        {
            if (d.InjectionForwardMarket.CompareTo(default) <= 0 || d.WithdrawalForwardMarket.CompareTo(default) <= 0)
                throw new MarketDataException("gas_storage_extrinsic_price",
                    "Stochastic lognormal gas storage models require strictly positive forward market prices on every gas day.");
            if (d.InjectionVolatility.CompareTo(Zero) < 0 || d.WithdrawalVolatility.CompareTo(Zero) < 0)
                throw new MarketDataException("gas_storage_extrinsic_marks",
                    "Curve volatilities must be nonnegative.");
            if (d.InjectionVolatility != Zero || d.WithdrawalVolatility != Zero)
                allZeroVol = false;
        }

        // Enforce 1F DP cross-curve correlation policy before any zero-vol short-circuit.
        if (policy.Model == GasStorageExtrinsicPolicy.OneFactorTrinomialDp &&
            days.Any(d => d.ContractDay.Injection.Curve != d.ContractDay.Withdrawal.Curve && d.CrossCurveCorrelation != One))
        {
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "1-factor trinomial DP cannot represent imperfectly correlated injection and withdrawal curves; select 2-factor LSMC or Rolling Intrinsic + CSO.");
        }

        var needIntrinsic = includeDetail || allZeroVol || policy.Model == GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel;
        GasStorageProposal? intrinsic = null;
        ExactDecimal intrinsicOpPv = default;
        if (needIntrinsic)
        {
            intrinsic = SolveIntrinsicBaseline(entitlement, opening, terminal, policy.InventoryStep, days, ct);
            intrinsicOpPv = ExactDecimal.FromScaled(
                IntegerRounding.RoundQuotient(intrinsic.Objective.Numerator * WorkingScale, intrinsic.Objective.Denominator, MidpointRounding.ToEven));
        }

        // Exact zero-volatility collapse for stochastic DP / LSMC: zero extrinsic value and exact intrinsic schedule,
        // eliminating finite-precision rounding or regression tie-break noise at sigma = 0.
        if (allZeroVol && policy.Model != GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel)
        {
            var expectedDays = includeDetail ? IntrinsicExpectedDays(intrinsic!, days) : [];
            var paths = policy.Model == GasStorageExtrinsicPolicy.TwoFactorLsmcModel ? policy.TwoFactorLsmc!.PathCount : 0;
            return new GasStorageSolverOutput(
                intrinsicOpPv,
                intrinsicOpPv,
                expectedDays,
                [],
                new GasStorageExtrinsicWork(days.Length, grid.Levels, 0, 1, (long)days.Length * grid.Levels, paths, 0, 0));
        }

        return policy.Model switch
        {
            GasStorageExtrinsicPolicy.OneFactorTrinomialDp =>
                SolveOneFactorTrinomialDp(grid, policy.OneFactorTrinomial!, days, calculationAt, intrinsicOpPv, includeDetail, ct),
            GasStorageExtrinsicPolicy.TwoFactorLsmcModel =>
                SolveTwoFactorLsmc(grid, policy.TwoFactorLsmc!, days, calculationAt, intrinsicOpPv, includeDetail, ct),
            GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel =>
                SolveRollingIntrinsicCso(entitlement, opening, terminal, grid, policy.RollingIntrinsicCso!, days, intrinsic!, intrinsicOpPv, includeDetail, ct),
            _ => throw new MarketDataException("gas_storage_extrinsic_policy", "Select a supported stochastic gas storage model explicitly.")
        };
    }

    // =========================================================================
    // Model 1: 1-Factor Mean-Reverting Trinomial Lattice DP
    // =========================================================================
    private static readonly LatticeDecimal SubStepAlphaDtLimit = LatticeDecimal.Parse("0.02");
    private static readonly LatticeDecimal TailSigmaCap = LatticeDecimal.Parse("10");
    private static readonly LatticeDecimal MaxLogPriceArg = LatticeDecimal.Parse("48");

    private sealed record OuTransition(
        int ChildDown,
        int ChildMid,
        int ChildUp,
        LatticeDecimal Pd,
        LatticeDecimal Pm,
        LatticeDecimal Pu,
        long PdScaled,
        long PmScaled,
        long PuScaled);

    private static int SubStepCount(LatticeDecimal alpha, LatticeDecimal dt)
    {
        if (alpha == Zero) return 1;
        var ratio = alpha * dt / SubStepAlphaDtLimit;
        if (ratio.CompareTo(One) <= 0) return 1;
        var scale = BigInteger.Pow(10, LatticeDecimal.FractionDigits);
        var ceil = (ratio.ScaledInteger + scale - 1) / scale;
        return Math.Max(1, (int)BigInteger.Min(ceil, 32));
    }

    private static int CeilingToInt(LatticeDecimal value)
    {
        if (value.CompareTo(Zero) <= 0) return 0;
        var scale = BigInteger.Pow(10, LatticeDecimal.FractionDigits);
        var ceil = (value.ScaledInteger + scale - 1) / scale;
        return (int)BigInteger.Min(ceil, 10_000);
    }

    private static GasStorageSolverOutput SolveOneFactorTrinomialDp(
        InventoryGrid grid,
        GasStorageOneFactorTrinomialParameters parameters,
        ImmutableArray<GasStorageResolvedDayInputs> days,
        DateTimeOffset calculationAt,
        ExactDecimal intrinsicOpPv,
        bool includeDetail,
        CancellationToken ct)
    {
        var nDays = days.Length;
        var alpha = LatticeDecimal.From(parameters.MeanReversionRate);
        var zeroAlpha = alpha == Zero;

        var leadTicks = (days[0].ContractDay.GasDay.Start - calculationAt).Ticks;
        if (leadTicks <= 0)
            throw new MarketDataException("gas_storage_started", "A started storage term needs recorded flows and inventory, which this profile does not own.");

        // Sub-step 24h intervals when alpha * dt > 0.02 (e.g. alpha = 50 -> 7 sub-steps/day) so lattice stays rich (~60+ nodes).
        var baseSubSteps = SubStepCount(alpha, ReferenceDayYears);
        var dtRef = baseSubSteps == 1
            ? ReferenceDayYears
            : ReferenceDayYears / LatticeDecimal.Parse(baseSubSteps.ToString(CultureInfo.InvariantCulture));

        var fullLeadDays = (int)(leadTicks / TimeSpan.TicksPerDay);
        var remLeadTicks = leadTicks % TimeSpan.TicksPerDay;
        var stepDurations = new List<LatticeDecimal>((fullLeadDays + nDays) * baseSubSteps + 2);
        if (remLeadTicks > 0)
        {
            var remDt = LatticeDecimal.Parse(remLeadTicks.ToString(CultureInfo.InvariantCulture)) / TicksPerYear;
            var remSub = SubStepCount(alpha, remDt);
            var subDt = remSub == 1 ? remDt : remDt / LatticeDecimal.Parse(remSub.ToString(CultureInfo.InvariantCulture));
            for (var s = 0; s < remSub; s++) stepDurations.Add(subDt);
        }
        for (var i = 0; i < fullLeadDays; i++)
        {
            for (var s = 0; s < baseSubSteps; s++) stepDurations.Add(dtRef);
        }

        var dayStepIndex = new int[nDays];
        dayStepIndex[0] = stepDurations.Count;
        for (var d = 0; d < nDays - 1; d++)
        {
            var dtTicks = (days[d + 1].ContractDay.GasDay.Start - days[d].ContractDay.GasDay.Start).Ticks;
            var dayDt = LatticeDecimal.Parse(dtTicks.ToString(CultureInfo.InvariantCulture)) / TicksPerYear;
            var daySub = SubStepCount(alpha, dayDt);
            var subDt = daySub == 1 ? dayDt : dayDt / LatticeDecimal.Parse(daySub.ToString(CultureInfo.InvariantCulture));
            for (var s = 0; s < daySub; s++) stepDurations.Add(subDt);
            dayStepIndex[d + 1] = stepDurations.Count;
        }
        var totalSteps = stepDurations.Count;

        // Reference OU variance for dtRef; dy = sqrt(3 * V_ref) guarantees strictly nonnegative (pd, pm, pu) across 23/24/25h DST days.
        var vRef = zeroAlpha ? dtRef : (One - (Zero - Two * alpha * dtRef).Exp()) / (Two * alpha);
        var dy = (Three * vRef).Sqrt();
        var dySq = dy * dy;

        // Forward pass with exact +/-10-sigma reflecting outer boundary: eliminates unreachable 10^-23 tail nodes and Exp overflow.
        var minIdx = new int[totalSteps + 1];
        var maxIdx = new int[totalSteps + 1];
        var transitions = new OuTransition[totalSteps][];
        var nodeProbs = new LatticeDecimal[totalSteps + 1][];
        minIdx[0] = 0;
        maxIdx[0] = 0;
        nodeProbs[0] = [One];

        var cumulativeT = Zero;
        long totalLatticeNodes = 1;

        for (var step = 0; step < totalSteps; step++)
        {
            ct.ThrowIfCancellationRequested();
            var dt = stepDurations[step];
            cumulativeT += dt;
            var decay = zeroAlpha ? One : (Zero - alpha * dt).Exp();
            var vStep = zeroAlpha ? dt : (One - (Zero - Two * alpha * dt).Exp()) / (Two * alpha);
            var varExact = zeroAlpha ? cumulativeT : (One - (Zero - Two * alpha * cumulativeT).Exp()) / (Two * alpha);
            var sigmaIdx = varExact == Zero ? One : (varExact / dySq).Sqrt();
            var jCap = Math.Max(12, CeilingToInt(TailSigmaCap * sigmaIdx));

            var lo = minIdx[step];
            var hi = maxIdx[step];
            var width = hi - lo + 1;
            var stepTrans = new OuTransition[width];
            var nextLo = int.MaxValue;
            var nextHi = int.MinValue;

            for (var idx = 0; idx < width; idx++)
            {
                var j = lo + idx;
                var meanCoord = LatticeDecimal.Parse(j.ToString(CultureInfo.InvariantCulture)) * decay;
                var k = RoundHalfEvenToInt(meanCoord);
                var etaOverDy = meanCoord - LatticeDecimal.Parse(k.ToString(CultureInfo.InvariantCulture));
                var vOverDySq = vStep / dySq;
                var etaSq = etaOverDy * etaOverDy;
                var halfEta = etaOverDy * Half;
                var halfVarEta = (vOverDySq + etaSq) * Half;
                var pu = halfVarEta + halfEta;
                var pd = halfVarEta - halfEta;
                var pm = One - pu - pd;
                if (pu.CompareTo(Zero) < 0 || pd.CompareTo(Zero) < 0 || pm.CompareTo(Zero) < 0)
                    throw new MarketDataException("gas_storage_extrinsic_numeric",
                        "Trinomial OU transition probabilities became negative outside the supported step range.");

                var pdS = ScaleProb(pd);
                var puS = ScaleProb(pu);
                var pmS = DpScale - pdS - puS;

                var cDown = Math.Clamp(k - 1, -jCap, jCap);
                var cMid = Math.Clamp(k, -jCap, jCap);
                var cUp = Math.Clamp(k + 1, -jCap, jCap);
                stepTrans[idx] = new OuTransition(cDown, cMid, cUp, pd, pm, pu, pdS, pmS, puS);
                if (cDown < nextLo) nextLo = cDown;
                if (cUp > nextHi) nextHi = cUp;
            }

            transitions[step] = stepTrans;
            minIdx[step + 1] = nextLo;
            maxIdx[step + 1] = nextHi;
            var nextWidth = nextHi - nextLo + 1;
            totalLatticeNodes += nextWidth;
            if (totalLatticeNodes > MaximumDpStates)
                throw GasStoragePlans.Error("gas_storage_work",
                    "The 1-factor trinomial lattice exceeds its maximum node bound; use a shorter lead or term.");

            var nextProbs = new LatticeDecimal[nextWidth];
            var curProbs = nodeProbs[step];
            for (var idx = 0; idx < width; idx++)
            {
                var p = curProbs[idx];
                if (p == Zero) continue;
                var tr = stepTrans[idx];
                nextProbs[tr.ChildDown - nextLo] += p * tr.Pd;
                nextProbs[tr.ChildMid - nextLo] += p * tr.Pm;
                nextProbs[tr.ChildUp - nextLo] += p * tr.Pu;
            }
            nodeProbs[step + 1] = nextProbs;
        }

        // Exact decision-state count counted once per gas day.
        var maxPriceNodes = 1;
        long totalDecisionStates = 0;
        for (var d = 0; d < nDays; d++)
        {
            var s = dayStepIndex[d];
            var w = maxIdx[s] - minIdx[s] + 1;
            if (w > maxPriceNodes) maxPriceNodes = w;
            totalDecisionStates += (long)w * grid.Levels;
            if (totalDecisionStates > MaximumDpStates)
                throw GasStoragePlans.Error("gas_storage_work",
                    "The 1-factor trinomial lattice exceeds the maximum decision state bound; use a larger inventory step or shorter term.");
        }

        // Calibrate exact per-day martingale-normalized spot price multipliers S_d(j) = F_d * exp(g_d * y_j) / E[exp(g_d * Y_d)]
        // so E_tree[S_d] == F_d and Var_tree(ln S_d) == sigma_d^2 * T_d identically at every gas day d!
        var injStepCosts = new LatticeDecimal[nDays][];
        var wdrStepValues = new LatticeDecimal[nDays][];
        var maxScaledBound = BigInteger.Zero;

        for (var d = 0; d < nDays; d++)
        {
            ct.ThrowIfCancellationRequested();
            var stepIdx = dayStepIndex[d];
            var lo = minIdx[stepIdx];
            var hi = maxIdx[stepIdx];
            var width = hi - lo + 1;
            var probs = nodeProbs[stepIdx];
            var day = days[d];

            var yStart = LatticeDecimal.Parse(lo.ToString(CultureInfo.InvariantCulture)) * dy;
            var meanY = Zero;
            var y = yStart;
            for (var idx = 0; idx < width; idx++, y += dy)
                if (probs[idx] != Zero)
                    meanY += probs[idx] * y;
            var varY = Zero;
            y = yStart;
            for (var idx = 0; idx < width; idx++, y += dy)
                if (probs[idx] != Zero)
                {
                    var diff = y - meanY;
                    varY += probs[idx] * (diff * diff);
                }

            var gInj = day.InjectionVolatility == Zero || varY == Zero
                ? Zero
                : day.InjectionVolatility * (day.YearsToStart / varY).Sqrt();
            var gWdr = day.WithdrawalVolatility == Zero || varY == Zero
                ? Zero
                : day.WithdrawalVolatility * (day.YearsToStart / varY).Sqrt();

            var maxAbsY = LatticeDecimal.Parse(Math.Max(Math.Abs(lo), Math.Abs(hi)).ToString(CultureInfo.InvariantCulture)) * dy;
            if ((gInj * maxAbsY).CompareTo(MaxLogPriceArg) > 0 || (gWdr * maxAbsY).CompareTo(MaxLogPriceArg) > 0)
                throw new MarketDataException("gas_storage_extrinsic_numeric",
                    "Log-normal lattice spot price dispersion exceeds exact numerical range for this volatility and horizon.");

            static void FillExponentials(LatticeDecimal g, LatticeDecimal dyStep, int loIdx, int hiIdx, LatticeDecimal[] dest)
            {
                var len = hiIdx - loIdx + 1;
                if (g == Zero)
                {
                    Array.Fill(dest, One);
                    return;
                }
                var stepUp = (g * dyStep).Exp();
                var stepDown = One / stepUp;
                if (loIdx <= 0 && hiIdx >= 0)
                {
                    var zeroIdx = -loIdx;
                    dest[zeroIdx] = One;
                    for (var i = zeroIdx + 1; i < len; i++) dest[i] = dest[i - 1] * stepUp;
                    for (var i = zeroIdx - 1; i >= 0; i--) dest[i] = dest[i + 1] * stepDown;
                }
                else
                {
                    dest[0] = (g * LatticeDecimal.Parse(loIdx.ToString(CultureInfo.InvariantCulture)) * dyStep).Exp();
                    for (var i = 1; i < len; i++) dest[i] = dest[i - 1] * stepUp;
                }
            }

            var injRaw = new LatticeDecimal[width];
            FillExponentials(gInj, dy, lo, hi, injRaw);
            var injNorm = Zero;
            for (var idx = 0; idx < width; idx++)
                if (probs[idx] != Zero)
                    injNorm += probs[idx] * injRaw[idx];

            LatticeDecimal[] wdrRaw;
            LatticeDecimal wdrNorm;
            if (gInj == gWdr)
            {
                wdrRaw = injRaw;
                wdrNorm = injNorm;
            }
            else
            {
                wdrRaw = new LatticeDecimal[width];
                FillExponentials(gWdr, dy, lo, hi, wdrRaw);
                wdrNorm = Zero;
                for (var idx = 0; idx < width; idx++)
                    if (probs[idx] != Zero)
                        wdrNorm += probs[idx] * wdrRaw[idx];
            }
            if (injNorm.CompareTo(Zero) <= 0 || wdrNorm.CompareTo(Zero) <= 0)
                throw new MarketDataException("gas_storage_extrinsic_numeric", "Log-price martingale normalizer underflowed.");

            var fInj = LatticeDecimal.From(day.InjectionForwardMarket);
            var fWdr = LatticeDecimal.From(day.WithdrawalForwardMarket);
            var fixInj = LatticeDecimal.From(day.InjectionFixedCost);
            var fixWdr = LatticeDecimal.From(day.WithdrawalFixedCost);
            var df = day.DiscountFactor;

            var cArr = new LatticeDecimal[width];
            var wArr = new LatticeDecimal[width];

            for (var idx = 0; idx < width; idx++)
            {
                var sInj = fInj * (injRaw[idx] / injNorm);
                var sWdr = fWdr * (wdrRaw[idx] / wdrNorm);
                cArr[idx] = (sInj + fixInj) * grid.InjectedPerStepLattice * df;
                wArr[idx] = (sWdr - fixWdr) * grid.WithdrawnPerStepLattice * df;
                var mag = BigInteger.Max(BigInteger.Abs(cArr[idx].ScaledInteger), BigInteger.Abs(wArr[idx].ScaledInteger)) / LatticePerDp;
                if (mag > maxScaledBound) maxScaledBound = mag;
            }
            injStepCosts[d] = cArr;
            wdrStepValues[d] = wArr;
        }

        // Verify Int128 overflow headroom: max total accumulated PV * DpScale must stay well below Int128.MaxValue (1.7e38).
        var maxStepMove = Math.Max(1, Math.Max(grid.Up.Max(), grid.Down.Max()));
        var worstTotalScaled = maxScaledBound * maxStepMove * nDays;
        var useInt128 = worstTotalScaled < BigInteger.Pow(10, 23);

        var optimalMoves = includeDetail ? new int[nDays][] : null;
        ExactDecimal operatingPv;

        if (useInt128)
        {
            operatingPv = RunTrinomialBackwardInt128(
                grid, nDays, dayStepIndex, minIdx, maxIdx, transitions, nodeProbs, injStepCosts, wdrStepValues, optimalMoves, ct);
        }
        else
        {
            operatingPv = RunTrinomialBackwardLattice(
                grid, nDays, dayStepIndex, minIdx, maxIdx, transitions, nodeProbs, injStepCosts, wdrStepValues, optimalMoves, ct);
        }

        var expectedDays = includeDetail
            ? ComputeTrinomialExpectedPath(grid, days, dayStepIndex, minIdx, maxIdx, transitions, nodeProbs, optimalMoves!, ct)
            : [];

        return new GasStorageSolverOutput(
            operatingPv,
            intrinsicOpPv,
            expectedDays,
            [],
            new GasStorageExtrinsicWork(nDays, grid.Levels, totalSteps, maxPriceNodes, totalDecisionStates, 0, 0, 0));
    }

    private static Int128[] PropagateSubStepsBackwardInt128(
        Int128[] valuesAtEnd,
        int startStep,
        int endStep,
        int levels,
        bool[,] reachable,
        int nextDay,
        int[] minIdx,
        int[] maxIdx,
        OuTransition[][] transitions,
        CancellationToken ct)
    {
        var current = valuesAtEnd;
        for (var s = endStep - 1; s > startStep; s--)
        {
            ct.ThrowIfCancellationRequested();
            var width = maxIdx[s] - minIdx[s] + 1;
            var nextLo = minIdx[s + 1];
            var stepTrans = transitions[s];
            var rolled = new Int128[width * levels];
            for (var node = 0; node < width; node++)
            {
                var tr = stepTrans[node];
                var c0 = (tr.ChildDown - nextLo) * levels;
                var c1 = (tr.ChildMid - nextLo) * levels;
                var c2 = (tr.ChildUp - nextLo) * levels;
                var pd = (Int128)tr.PdScaled;
                var pm = (Int128)tr.PmScaled;
                var pu = (Int128)tr.PuScaled;
                var rowOff = node * levels;
                for (var l = 0; l < levels; l++)
                {
                    if (!reachable[nextDay, l]) { rolled[rowOff + l] = UnreachableI128; continue; }
                    rolled[rowOff + l] = RoundDivInt128(pd * current[c0 + l] + pm * current[c1 + l] + pu * current[c2 + l], DpScale);
                }
            }
            current = rolled;
        }
        return current;
    }

    private static LatticeDecimal?[] PropagateSubStepsBackwardLattice(
        LatticeDecimal?[] valuesAtEnd,
        int startStep,
        int endStep,
        int levels,
        bool[,] reachable,
        int nextDay,
        int[] minIdx,
        int[] maxIdx,
        OuTransition[][] transitions,
        CancellationToken ct)
    {
        var current = valuesAtEnd;
        for (var s = endStep - 1; s > startStep; s--)
        {
            ct.ThrowIfCancellationRequested();
            var width = maxIdx[s] - minIdx[s] + 1;
            var nextLo = minIdx[s + 1];
            var stepTrans = transitions[s];
            var rolled = new LatticeDecimal?[width * levels];
            for (var node = 0; node < width; node++)
            {
                var tr = stepTrans[node];
                var c0 = (tr.ChildDown - nextLo) * levels;
                var c1 = (tr.ChildMid - nextLo) * levels;
                var c2 = (tr.ChildUp - nextLo) * levels;
                var rowOff = node * levels;
                for (var l = 0; l < levels; l++)
                {
                    if (!reachable[nextDay, l]) { rolled[rowOff + l] = null; continue; }
                    rolled[rowOff + l] = tr.Pd * current[c0 + l]!.Value + tr.Pm * current[c1 + l]!.Value + tr.Pu * current[c2 + l]!.Value;
                }
            }
            current = rolled;
        }
        return current;
    }

    private static ExactDecimal RunTrinomialBackwardInt128(
        InventoryGrid grid,
        int nDays,
        int[] dayStepIndex,
        int[] minIdx,
        int[] maxIdx,
        OuTransition[][] transitions,
        LatticeDecimal[][] nodeProbs,
        LatticeDecimal[][] injStepCosts,
        LatticeDecimal[][] wdrStepValues,
        int[][]? optimalMoves,
        CancellationToken ct)
    {
        var levels = grid.Levels;
        var lastStep = dayStepIndex[nDays - 1];
        var lastWidth = maxIdx[lastStep] - minIdx[lastStep] + 1;
        var nextValues = new Int128[lastWidth * levels];
        var cont = new Int128[levels];
        var injScore = new Int128[levels];
        var wdrScore = new Int128[levels];
        var deque = new int[levels];

        for (var d = nDays - 1; d >= 0; d--)
        {
            ct.ThrowIfCancellationRequested();
            var stepIdx = dayStepIndex[d];
            var width = maxIdx[stepIdx] - minIdx[stepIdx] + 1;
            var curValues = new Int128[width * levels];
            var dayMoves = optimalMoves is not null ? (optimalMoves[d] = new int[width * levels]) : null;
            var isLast = d == nDays - 1;

            var afterStepValues = nextValues;
            if (!isLast && dayStepIndex[d + 1] > stepIdx + 1)
            {
                afterStepValues = PropagateSubStepsBackwardInt128(
                    nextValues, stepIdx, dayStepIndex[d + 1], levels, grid.Reachable, d + 1, minIdx, maxIdx, transitions, ct);
            }

            var nextLo = isLast ? 0 : minIdx[stepIdx + 1];
            var stepTrans = isLast ? null : transitions[stepIdx];
            var injArr = injStepCosts[d];
            var wdrArr = wdrStepValues[d];

            for (var node = 0; node < width; node++)
            {
                if ((node & 31) == 0) ct.ThrowIfCancellationRequested();
                if (isLast)
                {
                    for (var l = 0; l < levels; l++)
                        cont[l] = grid.Terminal[l] ? Int128.Zero : UnreachableI128;
                }
                else
                {
                    var tr = stepTrans![node];
                    var c0 = (tr.ChildDown - nextLo) * levels;
                    var c1 = (tr.ChildMid - nextLo) * levels;
                    var c2 = (tr.ChildUp - nextLo) * levels;
                    var pd = (Int128)tr.PdScaled;
                    var pm = (Int128)tr.PmScaled;
                    var pu = (Int128)tr.PuScaled;
                    for (var l = 0; l < levels; l++)
                    {
                        if (!grid.Reachable[d + 1, l]) { cont[l] = UnreachableI128; continue; }
                        var weighted = pd * afterStepValues[c0 + l] + pm * afterStepValues[c1 + l] + pu * afterStepValues[c2 + l];
                        cont[l] = RoundDivInt128(weighted, DpScale);
                    }
                }

                var injCost = ScaleToDpInt128(injArr[node]);
                var wdrVal = ScaleToDpInt128(wdrArr[node]);
                for (var l = 0; l < levels; l++)
                {
                    if (cont[l] == UnreachableI128)
                    {
                        injScore[l] = UnreachableI128;
                        wdrScore[l] = UnreachableI128;
                    }
                    else
                    {
                        injScore[l] = cont[l] - injCost * l;
                        wdrScore[l] = cont[l] - wdrVal * l;
                    }
                }

                var rowOff = node * levels;
                for (var l = 0; l < levels; l++)
                {
                    curValues[rowOff + l] = cont[l];
                    if (dayMoves is not null) dayMoves[rowOff + l] = 0;
                }

                // O(L) exact per-band monotonic deque maximization over injections and withdrawals!
                foreach (var band in grid.Bands)
                {
                    if (band.MaxUp > 0)
                    {
                        int head = 0, tail = 0, nextPush = band.Start + 1;
                        for (var l = band.Start; l <= band.End; l++)
                        {
                            var right = Math.Min(levels - 1, l + band.MaxUp);
                            while (nextPush <= right)
                            {
                                var sc = injScore[nextPush];
                                if (sc != UnreachableI128)
                                {
                                    while (tail > head && injScore[deque[tail - 1]] < sc) tail--;
                                    deque[tail++] = nextPush;
                                }
                                nextPush++;
                            }
                            while (head < tail && deque[head] < l + 1) head++;
                            if (head < tail && grid.Reachable[d, l])
                            {
                                var target = deque[head];
                                var cand = injScore[target] + injCost * l;
                                var best = curValues[rowOff + l];
                                if (best == UnreachableI128 || cand > best)
                                {
                                    curValues[rowOff + l] = cand;
                                    if (dayMoves is not null) dayMoves[rowOff + l] = target - l;
                                }
                            }
                        }
                    }

                    if (band.MaxDown > 0)
                    {
                        int head = 0, tail = 0, nextPush = Math.Max(0, band.Start - band.MaxDown);
                        for (var l = band.Start; l <= band.End; l++)
                        {
                            var left = Math.Max(0, l - band.MaxDown);
                            var right = l - 1;
                            while (nextPush <= right)
                            {
                                var sc = wdrScore[nextPush];
                                if (sc != UnreachableI128)
                                {
                                    while (tail > head && wdrScore[deque[tail - 1]] <= sc) tail--;
                                    deque[tail++] = nextPush;
                                }
                                nextPush++;
                            }
                            while (head < tail && deque[head] < left) head++;
                            if (head < tail && grid.Reachable[d, l])
                            {
                                var target = deque[head];
                                var cand = wdrScore[target] + wdrVal * l;
                                var best = curValues[rowOff + l];
                                var curMove = dayMoves is not null ? dayMoves[rowOff + l] : 0;
                                var move = target - l; // negative
                                if (best == UnreachableI128 || cand > best ||
                                    (dayMoves is not null && cand == best && (Math.Abs(move) < Math.Abs(curMove) || (Math.Abs(move) == Math.Abs(curMove) && move < curMove))))
                                {
                                    curValues[rowOff + l] = cand;
                                    if (dayMoves is not null) dayMoves[rowOff + l] = move;
                                }
                            }
                        }
                    }
                }
            }
            nextValues = curValues;
        }

        var rootStep = dayStepIndex[0];
        var rootProbs = nodeProbs[rootStep];
        var rootValue = Zero;
        for (var node = 0; node < rootProbs.Length; node++)
        {
            var p = rootProbs[node];
            if (p == Zero) continue;
            var vScaled = (BigInteger)nextValues[node * levels + grid.Origin];
            rootValue += p * LatticeDecimal.FromScaledInteger(vScaled * LatticePerDp);
        }
        return rootValue.ToExact();
    }

    private static ExactDecimal RunTrinomialBackwardLattice(
        InventoryGrid grid,
        int nDays,
        int[] dayStepIndex,
        int[] minIdx,
        int[] maxIdx,
        OuTransition[][] transitions,
        LatticeDecimal[][] nodeProbs,
        LatticeDecimal[][] injStepCosts,
        LatticeDecimal[][] wdrStepValues,
        int[][]? optimalMoves,
        CancellationToken ct)
    {
        var levels = grid.Levels;
        var lastStep = dayStepIndex[nDays - 1];
        var lastWidth = maxIdx[lastStep] - minIdx[lastStep] + 1;
        var nextValues = new LatticeDecimal?[lastWidth * levels];
        var cont = new LatticeDecimal?[levels];
        var injScore = new LatticeDecimal?[levels];
        var wdrScore = new LatticeDecimal?[levels];
        var deque = new int[levels];

        for (var d = nDays - 1; d >= 0; d--)
        {
            ct.ThrowIfCancellationRequested();
            var stepIdx = dayStepIndex[d];
            var width = maxIdx[stepIdx] - minIdx[stepIdx] + 1;
            var curValues = new LatticeDecimal?[width * levels];
            var dayMoves = optimalMoves is not null ? (optimalMoves[d] = new int[width * levels]) : null;
            var isLast = d == nDays - 1;

            var afterStepValues = nextValues;
            if (!isLast && dayStepIndex[d + 1] > stepIdx + 1)
            {
                afterStepValues = PropagateSubStepsBackwardLattice(
                    nextValues, stepIdx, dayStepIndex[d + 1], levels, grid.Reachable, d + 1, minIdx, maxIdx, transitions, ct);
            }

            var nextLo = isLast ? 0 : minIdx[stepIdx + 1];
            var stepTrans = isLast ? null : transitions[stepIdx];
            var injArr = injStepCosts[d];
            var wdrArr = wdrStepValues[d];

            for (var node = 0; node < width; node++)
            {
                ct.ThrowIfCancellationRequested();
                if (isLast)
                {
                    for (var l = 0; l < levels; l++)
                        cont[l] = grid.Terminal[l] ? Zero : null;
                }
                else
                {
                    var tr = stepTrans![node];
                    var c0 = (tr.ChildDown - nextLo) * levels;
                    var c1 = (tr.ChildMid - nextLo) * levels;
                    var c2 = (tr.ChildUp - nextLo) * levels;
                    for (var l = 0; l < levels; l++)
                    {
                        if (!grid.Reachable[d + 1, l]) { cont[l] = null; continue; }
                        cont[l] = tr.Pd * afterStepValues[c0 + l]!.Value + tr.Pm * afterStepValues[c1 + l]!.Value + tr.Pu * afterStepValues[c2 + l]!.Value;
                    }
                }

                var injCost = injArr[node];
                var wdrVal = wdrArr[node];
                for (var l = 0; l < levels; l++)
                {
                    if (cont[l] is not { } cv) { injScore[l] = null; wdrScore[l] = null; continue; }
                    var ld = LatticeDecimal.Parse(l.ToString(CultureInfo.InvariantCulture));
                    injScore[l] = cv - injCost * ld;
                    wdrScore[l] = cv - wdrVal * ld;
                }

                var rowOff = node * levels;
                for (var l = 0; l < levels; l++)
                {
                    curValues[rowOff + l] = cont[l];
                    if (dayMoves is not null) dayMoves[rowOff + l] = 0;
                }

                foreach (var band in grid.Bands)
                {
                    if (band.MaxUp > 0)
                    {
                        int head = 0, tail = 0, nextPush = band.Start + 1;
                        for (var l = band.Start; l <= band.End; l++)
                        {
                            var right = Math.Min(levels - 1, l + band.MaxUp);
                            while (nextPush <= right)
                            {
                                if (injScore[nextPush] is { } sc)
                                {
                                    while (tail > head && injScore[deque[tail - 1]]!.Value.CompareTo(sc) < 0) tail--;
                                    deque[tail++] = nextPush;
                                }
                                nextPush++;
                            }
                            while (head < tail && deque[head] < l + 1) head++;
                            if (head < tail && grid.Reachable[d, l])
                            {
                                var target = deque[head];
                                var cand = injScore[target]!.Value + injCost * LatticeDecimal.Parse(l.ToString(CultureInfo.InvariantCulture));
                                if (curValues[rowOff + l] is not { } best || cand.CompareTo(best) > 0)
                                {
                                    curValues[rowOff + l] = cand;
                                    if (dayMoves is not null) dayMoves[rowOff + l] = target - l;
                                }
                            }
                        }
                    }

                    if (band.MaxDown > 0)
                    {
                        int head = 0, tail = 0, nextPush = Math.Max(0, band.Start - band.MaxDown);
                        for (var l = band.Start; l <= band.End; l++)
                        {
                            var left = Math.Max(0, l - band.MaxDown);
                            var right = l - 1;
                            while (nextPush <= right)
                            {
                                if (wdrScore[nextPush] is { } sc)
                                {
                                    while (tail > head && wdrScore[deque[tail - 1]]!.Value.CompareTo(sc) <= 0) tail--;
                                    deque[tail++] = nextPush;
                                }
                                nextPush++;
                            }
                            while (head < tail && deque[head] < left) head++;
                            if (head < tail && grid.Reachable[d, l])
                            {
                                var target = deque[head];
                                var cand = wdrScore[target]!.Value + wdrVal * LatticeDecimal.Parse(l.ToString(CultureInfo.InvariantCulture));
                                var curMove = dayMoves is not null ? dayMoves[rowOff + l] : 0;
                                var move = target - l;
                                var cmp = curValues[rowOff + l] is { } best ? cand.CompareTo(best) : 1;
                                if (cmp > 0 || (dayMoves is not null && cmp == 0 && (Math.Abs(move) < Math.Abs(curMove) || (Math.Abs(move) == Math.Abs(curMove) && move < curMove))))
                                {
                                    curValues[rowOff + l] = cand;
                                    if (dayMoves is not null) dayMoves[rowOff + l] = move;
                                }
                            }
                        }
                    }
                }
            }
            nextValues = curValues;
        }

        var rootStep = dayStepIndex[0];
        var rootProbs = nodeProbs[rootStep];
        var rootValue = Zero;
        for (var node = 0; node < rootProbs.Length; node++)
            if (rootProbs[node] != Zero)
                rootValue += rootProbs[node] * nextValues[node * levels + grid.Origin]!.Value;
        return rootValue.ToExact();
    }

    private static ImmutableArray<GasStorageExpectedDay> ComputeTrinomialExpectedPath(
        InventoryGrid grid,
        ImmutableArray<GasStorageResolvedDayInputs> days,
        int[] dayStepIndex,
        int[] minIdx,
        int[] maxIdx,
        OuTransition[][] transitions,
        LatticeDecimal[][] nodeProbs,
        int[][] optimalMoves,
        CancellationToken ct)
    {
        var nDays = days.Length;
        var levels = grid.Levels;
        var rootStep = dayStepIndex[0];
        var startWidth = maxIdx[rootStep] - minIdx[rootStep] + 1;
        var stateProb = new double[startWidth * levels];
        var initProbs = nodeProbs[rootStep];
        for (var node = 0; node < startWidth; node++)
            stateProb[node * levels + grid.Origin] = DeterministicBinary64.FromExact(initProbs[node].ToExact());

        var result = ImmutableArray.CreateBuilder<GasStorageExpectedDay>(nDays);
        for (var d = 0; d < nDays; d++)
        {
            ct.ThrowIfCancellationRequested();
            var stepIdx = dayStepIndex[d];
            var width = maxIdx[stepIdx] - minIdx[stepIdx] + 1;
            var dayMoves = optimalMoves[d];
            double expOpen = 0, expClose = 0, expInj = 0, expWdr = 0;
            var isLast = d == nDays - 1;
            var postDecisionProb = isLast ? null : new double[width * levels];

            for (var node = 0; node < width; node++)
            {
                var rowOff = node * levels;
                for (var l = 0; l < levels; l++)
                {
                    var prob = stateProb[rowOff + l];
                    if (prob <= 0.0) continue;
                    var move = dayMoves[rowOff + l];
                    var nl = l + move;
                    expOpen += prob * grid.InventoryDoubles[l];
                    expClose += prob * grid.InventoryDoubles[nl];
                    if (move > 0) expInj += prob * (move * grid.InjectedPerStepDouble);
                    else if (move < 0) expWdr += prob * (-move * grid.WithdrawnPerStepDouble);
                    if (!isLast) postDecisionProb![rowOff + nl] += prob;
                }
            }

            var day = days[d];
            result.Add(new GasStorageExpectedDay(
                day.ContractDay.GasDay.OperatingDate,
                DoubleToExact(expOpen, 6),
                DoubleToExact(expClose, 6),
                DoubleToExact(expInj, 6),
                DoubleToExact(expWdr, 6),
                day.InjectionForwardMarket,
                day.WithdrawalForwardMarket,
                day.InjectionVolatility.ToExact(),
                day.WithdrawalVolatility.ToExact()));

            if (!isLast)
            {
                var curProb = postDecisionProb!;
                var nextDayStep = dayStepIndex[d + 1];
                for (var s = stepIdx; s < nextDayStep; s++)
                {
                    var sWidth = maxIdx[s] - minIdx[s] + 1;
                    var nWidth = maxIdx[s + 1] - minIdx[s + 1] + 1;
                    var nextLo = minIdx[s + 1];
                    var stepTrans = transitions[s];
                    var nextProb = new double[nWidth * levels];
                    for (var node = 0; node < sWidth; node++)
                    {
                        var rowOff = node * levels;
                        var tr = stepTrans[node];
                        var c0 = (tr.ChildDown - nextLo) * levels;
                        var c1 = (tr.ChildMid - nextLo) * levels;
                        var c2 = (tr.ChildUp - nextLo) * levels;
                        var pd = tr.PdScaled / (double)DpScale;
                        var pm = tr.PmScaled / (double)DpScale;
                        var pu = tr.PuScaled / (double)DpScale;
                        for (var l = 0; l < levels; l++)
                        {
                            var prob = curProb[rowOff + l];
                            if (prob <= 0.0) continue;
                            nextProb[c0 + l] += prob * pd;
                            nextProb[c1 + l] += prob * pm;
                            nextProb[c2 + l] += prob * pu;
                        }
                    }
                    curProb = nextProb;
                }
                stateProb = curProb;
            }
        }
        return result.MoveToImmutable();
    }

    // =========================================================================
    // Model 2: 2-Factor Schwartz-Smith Seeded Antithetic LSMC
    // =========================================================================
    private sealed record SimulatedPaths(
        double[][] ChiInj,
        double[][] XiInj,
        double[][]? UWithdraw,
        double[][] InjStepCost,
        double[][] WdrStepValue);

    private static double OneMinusExpOverX(double x) =>
        Math.Abs(x) < 1e-4
            ? 1.0 - x * (0.5 - x * (1.0 / 6.0 - x / 24.0))
            : (1.0 - DeterministicBinary64.Exp(-x)) / x;

    private static int ActiveBasisDimension(int basisOrder, bool useS, bool useL, bool crossCurve)
    {
        var k = (useS ? 1 : 0) + (useL ? 1 : 0) + (crossCurve ? 1 : 0);
        return basisOrder == 1 ? 1 + k : 1 + k + k * (k + 1) / 2;
    }

    private static GasStorageSolverOutput SolveTwoFactorLsmc(
        InventoryGrid grid,
        GasStorageTwoFactorLsmcParameters parameters,
        ImmutableArray<GasStorageResolvedDayInputs> days,
        DateTimeOffset calculationAt,
        ExactDecimal intrinsicOpPv,
        bool includeDetail,
        CancellationToken ct)
    {
        var nDays = days.Length;
        var levels = grid.Levels;
        var paths = parameters.PathCount;
        var workStates = (long)nDays * paths * levels;
        if (workStates > 150_000_000L)
            throw GasStoragePlans.Error("gas_storage_work",
                "The 2-factor LSMC workload (days x paths x levels) exceeds its supported bound; reduce paths or increase inventory step.");

        var alpha = DeterministicBinary64.FromExact(parameters.MeanReversionRate);
        var rawWS = DeterministicBinary64.FromExact(parameters.ShortFactorWeight);
        var rawWL = DeterministicBinary64.FromExact(parameters.LongFactorWeight);
        var wSum = rawWS + rawWL;
        var wS = rawWS / wSum;
        var wL = rawWL / wSum;
        var useS = wS > 0.0;
        var useL = wL > 0.0;
        var rho = DeterministicBinary64.FromExact(parameters.ShortLongCorrelation);
        var crossCurve = days.Any(d => d.ContractDay.Injection.Curve != d.ContractDay.Withdrawal.Curve);

        // Precompute exact time increments: lead time (days[0].Start - calculationAt) + daily steps.
        var dtSteps = new double[nDays];
        var tYears = new double[nDays];
        var ticksPerYr = 365.0 * TimeSpan.TicksPerDay;
        for (var d = 0; d < nDays; d++)
        {
            tYears[d] = (days[d].ContractDay.GasDay.Start - calculationAt).Ticks / ticksPerYr;
            dtSteps[d] = d == 0
                ? tYears[0]
                : (days[d].ContractDay.GasDay.Start - days[d - 1].ContractDay.GasDay.Start).Ticks / ticksPerYr;
        }

        var train = SimulateTwoFactorPaths(
            "OpenETRM GasStorage LSMC train v1", unchecked((ulong)parameters.Seed),
            paths, nDays, dtSteps, tYears, alpha, wS, wL, rho, crossCurve, grid, days, ct);
        var eval = SimulateTwoFactorPaths(
            "OpenETRM GasStorage LSMC eval v1", unchecked((ulong)parameters.Seed),
            paths, nDays, dtSteps, tYears, alpha, wS, wL, rho, crossCurve, grid, days, ct);

        // Phase 1: Backward Boogert-de Jong LSMC regression on training paths using active-factor basis + pivoted Householder QR.
        var basisDim = ActiveBasisDimension(parameters.BasisOrder, useS, useL, crossCurve);
        var betas = new double[nDays][];
        var dayNorms = new (double M1, double S1, double M2, double S2, double M3, double S3)[nDays];

        var realizedNext = new double[paths * levels];
        var realizedCurr = new double[paths * levels];
        var phiTrain = new double[paths * basisDim];
        var contHat = new double[levels];
        var injScore = new double[levels];
        var wdrScore = new double[levels];
        var deque = new int[levels];
        var bestMoveBuf = new int[levels];
        var bestScoreBuf = new double[levels];

        for (var d = nDays - 1; d >= 0; d--)
        {
            ct.ThrowIfCancellationRequested();
            var isLast = d == nDays - 1;
            var chi = train.ChiInj[d];
            var xi = train.XiInj[d];
            var uw = crossCurve ? train.UWithdraw![d] : null;
            var injArr = train.InjStepCost[d];
            var wdrArr = train.WdrStepValue[d];

            double[]? dayBeta = null;
            if (!isLast)
            {
                dayNorms[d] = StandardizeAndBuildBasis(chi, xi, uw, paths, parameters.BasisOrder, useS, useL, crossCurve, basisDim, phiTrain);
                dayBeta = new double[levels * basisDim];
                SolveMultipleHouseholderQr(phiTrain, realizedNext, dayBeta, paths, basisDim, levels, l => grid.Reachable[d + 1, l]);
                betas[d] = dayBeta;
            }

            for (var p = 0; p < paths; p++)
            {
                if ((p & 63) == 0) ct.ThrowIfCancellationRequested();
                var pOff = p * levels;
                if (isLast)
                {
                    for (var l = 0; l < levels; l++)
                        contHat[l] = grid.Terminal[l] ? 0.0 : double.NegativeInfinity;
                }
                else
                {
                    var pPhi = p * basisDim;
                    for (var l = 0; l < levels; l++)
                    {
                        if (!grid.Reachable[d + 1, l]) { contHat[l] = double.NegativeInfinity; continue; }
                        var bOff = l * basisDim;
                        var pred = 0.0;
                        for (var k = 0; k < basisDim; k++) pred += dayBeta![bOff + k] * phiTrain[pPhi + k];
                        contHat[l] = pred;
                    }
                }

                var injCost = injArr[p];
                var wdrVal = wdrArr[p];
                for (var l = 0; l < levels; l++)
                {
                    var ch = contHat[l];
                    if (double.IsNegativeInfinity(ch)) { injScore[l] = double.NegativeInfinity; wdrScore[l] = double.NegativeInfinity; }
                    else { injScore[l] = ch - injCost * l; wdrScore[l] = ch - wdrVal * l; }
                }

                for (var l = 0; l < levels; l++) { bestScoreBuf[l] = contHat[l]; bestMoveBuf[l] = 0; }
                MaximizeMovesDouble(grid, d, injCost, wdrVal, injScore, wdrScore, deque, bestScoreBuf, bestMoveBuf);

                for (var l = 0; l < levels; l++)
                {
                    if (!grid.Reachable[d, l]) { realizedCurr[pOff + l] = double.NegativeInfinity; continue; }
                    var m = bestMoveBuf[l];
                    var cf = m > 0 ? -injCost * m : m < 0 ? wdrVal * (-m) : 0.0;
                    var contRealized = isLast ? 0.0 : realizedNext[pOff + l + m];
                    realizedCurr[pOff + l] = cf + contRealized;
                }
            }
            (realizedNext, realizedCurr) = (realizedCurr, realizedNext);
        }

        // Phase 2: Unbiased out-of-sample forward pass on independent evaluation paths using trained regression betas!
        var curLevel = new int[paths];
        Array.Fill(curLevel, grid.Origin);
        var pathPvs = new double[paths];
        var expectedDays = includeDetail ? ImmutableArray.CreateBuilder<GasStorageExpectedDay>(nDays) : null;
        var evalPhi = new double[basisDim];

        for (var d = 0; d < nDays; d++)
        {
            ct.ThrowIfCancellationRequested();
            var isLast = d == nDays - 1;
            var chi = eval.ChiInj[d];
            var xi = eval.XiInj[d];
            var uw = crossCurve ? eval.UWithdraw![d] : null;
            var injArr = eval.InjStepCost[d];
            var wdrArr = eval.WdrStepValue[d];
            var dayBeta = isLast ? null : betas[d];
            var norm = isLast ? default : dayNorms[d];

            double sumOpen = 0, sumClose = 0, sumInj = 0, sumWdr = 0;

            for (var p = 0; p < paths; p++)
            {
                var l = curLevel[p];
                var lo = l - grid.Down[l];
                var hi = l + grid.Up[l];
                if (!isLast)
                {
                    var x1 = useS && norm.S1 > 0 ? (chi[p] - norm.M1) / norm.S1 : 0.0;
                    var x2 = useL && norm.S2 > 0 ? (xi[p] - norm.M2) / norm.S2 : 0.0;
                    var x3 = crossCurve && norm.S3 > 0 ? (uw![p] - norm.M3) / norm.S3 : 0.0;
                    FillSingleBasis(x1, x2, x3, parameters.BasisOrder, useS, useL, crossCurve, evalPhi);
                }

                var injCost = injArr[p];
                var wdrVal = wdrArr[p];
                var bestVal = double.NegativeInfinity;
                var bestMove = 0;
                for (var nl = lo; nl <= hi; nl++)
                {
                    if (!(isLast ? grid.Terminal[nl] : grid.Reachable[d + 1, nl])) continue;
                    var m = nl - l;
                    var cf = m > 0 ? -injCost * m : m < 0 ? wdrVal * (-m) : 0.0;
                    var pred = 0.0;
                    if (!isLast)
                    {
                        var bOff = nl * basisDim;
                        for (var k = 0; k < basisDim; k++) pred += dayBeta![bOff + k] * evalPhi[k];
                    }
                    var total = cf + pred;
                    if (total > bestVal ||
                        (total == bestVal && (Math.Abs(m) < Math.Abs(bestMove) || (Math.Abs(m) == Math.Abs(bestMove) && m < bestMove))))
                    {
                        bestVal = total;
                        bestMove = m;
                    }
                }

                var nextL = l + bestMove;
                var realizedCf = bestMove > 0 ? -injCost * bestMove : bestMove < 0 ? wdrVal * (-bestMove) : 0.0;
                pathPvs[p] += realizedCf;
                curLevel[p] = nextL;
                if (expectedDays is not null)
                {
                    sumOpen += grid.InventoryDoubles[l];
                    sumClose += grid.InventoryDoubles[nextL];
                    if (bestMove > 0) sumInj += bestMove * grid.InjectedPerStepDouble;
                    else if (bestMove < 0) sumWdr += (-bestMove) * grid.WithdrawnPerStepDouble;
                }
            }

            if (expectedDays is not null)
            {
                var day = days[d];
                expectedDays.Add(new GasStorageExpectedDay(
                    day.ContractDay.GasDay.OperatingDate,
                    DoubleToExact(sumOpen / paths, 6),
                    DoubleToExact(sumClose / paths, 6),
                    DoubleToExact(sumInj / paths, 6),
                    DoubleToExact(sumWdr / paths, 6),
                    day.InjectionForwardMarket,
                    day.WithdrawalForwardMarket,
                    day.InjectionVolatility.ToExact(),
                    day.WithdrawalVolatility.ToExact()));
            }
        }

        var meanPv = DeterministicBinary64.CanonicalSum(pathPvs) / paths;
        return new GasStorageSolverOutput(
            DoubleToExact(meanPv, 12),
            intrinsicOpPv,
            expectedDays is not null ? expectedDays.MoveToImmutable() : [],
            [],
            new GasStorageExtrinsicWork(nDays, grid.Levels, nDays, 0, workStates, paths, 0, 0));
    }

    private static SimulatedPaths SimulateTwoFactorPaths(
        string domainTag,
        ulong seed,
        int paths,
        int nDays,
        double[] dtSteps,
        double[] tYears,
        double alpha,
        double wS,
        double wL,
        double rho,
        bool crossCurve,
        InventoryGrid grid,
        ImmutableArray<GasStorageResolvedDayInputs> days,
        CancellationToken ct)
    {
        var halfPaths = paths / 2;
        var chiInj = new double[nDays][];
        var xiInj = new double[nDays][];
        var uWithdraw = crossCurve ? new double[nDays][] : null;
        var injStepCost = new double[nDays][];
        var wdrStepValue = new double[nDays][];

        var curChiInj = new double[paths];
        var curXiInj = new double[paths];
        var curChiWdr = crossCurve ? new double[paths] : null;
        var curXiWdr = crossCurve ? new double[paths] : null;

        var uBufInj = new double[paths];
        var uBufWdr = crossCurve ? new double[paths] : null;
        var expInj = new double[paths];
        var expWdr = crossCurve ? new double[paths] : null;
        var tagBytes = Encoding.ASCII.GetBytes(domainTag);

        for (var d = 0; d < nDays; d++)
        {
            ct.ThrowIfCancellationRequested();
            var dt = dtSteps[d];
            var decay = alpha == 0.0 ? 1.0 : DeterministicBinary64.Exp(-alpha * dt);
            var vChi = dt * OneMinusExpOverX(2.0 * alpha * dt);
            var vXi = dt;
            var cov = rho * dt * OneMinusExpOverX(alpha * dt);
            var sChi = Math.Sqrt(Math.Max(0.0, vChi));
            var c12 = sChi > 0.0 ? cov / sChi : 0.0;
            var sXiCond = Math.Sqrt(Math.Max(0.0, vXi - c12 * c12));

            var day = days[d];
            var crossRho = crossCurve ? DeterministicBinary64.FromExact(day.CrossCurveCorrelation.ToExact()) : 1.0;
            var crossOrth = Math.Sqrt(Math.Max(0.0, 1.0 - crossRho * crossRho));

            var chiRow = chiInj[d] = new double[paths];
            var xiRow = xiInj[d] = new double[paths];
            var uwRow = crossCurve ? (uWithdraw![d] = new double[paths]) : null;

            for (var hp = 0; hp < halfPaths; hp++)
            {
                var (z1, z2) = PolarNormal(tagBytes, seed, hp, d * 2);
                double z3 = 0.0, z4 = 0.0;
                if (crossCurve) (z3, z4) = PolarNormal(tagBytes, seed, hp, d * 2 + 1);

                for (var sgnIdx = 0; sgnIdx < 2; sgnIdx++)
                {
                    var p = hp * 2 + sgnIdx;
                    var s = sgnIdx == 0 ? 1.0 : -1.0;
                    var n1 = s * z1;
                    var n2 = s * z2;

                    var nextChi = decay * curChiInj[p] + sChi * n1;
                    var nextXi = curXiInj[p] + c12 * n1 + sXiCond * n2;
                    curChiInj[p] = nextChi;
                    curXiInj[p] = nextXi;
                    chiRow[p] = nextChi;
                    xiRow[p] = nextXi;
                    uBufInj[p] = wS * nextChi + wL * nextXi;

                    if (crossCurve)
                    {
                        var m1 = crossRho * n1 + crossOrth * (s * z3);
                        var m2 = crossRho * n2 + crossOrth * (s * z4);
                        var nextChiW = decay * curChiWdr![p] + sChi * m1;
                        var nextXiW = curXiWdr![p] + c12 * m1 + sXiCond * m2;
                        curChiWdr[p] = nextChiW;
                        curXiWdr[p] = nextXiW;
                        var uw = wS * nextChiW + wL * nextXiW;
                        uwRow![p] = uw;
                        uBufWdr![p] = uw;
                    }
                }
            }

            // Exact analytical variance of U_d = w_S * chi(T_d) + w_L * xi(T_d) using Taylor-stable OneMinusExpOverX!
            var t = tYears[d];
            var varChiT = t * OneMinusExpOverX(2.0 * alpha * t);
            var covT = rho * t * OneMinusExpOverX(alpha * t);
            var varU = wS * wS * varChiT + wL * wL * t + 2.0 * wS * wL * covT;
            if (varU <= 1e-18 * Math.Max(t, 1e-12))
                throw new MarketDataException("gas_storage_extrinsic_policy",
                    "The 2-factor composite variance became degenerate at a gas day.");

            var sigInj = DeterministicBinary64.FromExact(day.InjectionVolatility.ToExact());
            var sigWdr = DeterministicBinary64.FromExact(day.WithdrawalVolatility.ToExact());
            var gInj = sigInj * Math.Sqrt(t / varU);
            var gWdr = sigWdr * Math.Sqrt(t / varU);

            var fInj = DeterministicBinary64.FromExact(day.InjectionForwardMarket);
            var fWdr = DeterministicBinary64.FromExact(day.WithdrawalForwardMarket);
            var fixInj = DeterministicBinary64.FromExact(day.InjectionFixedCost);
            var fixWdr = DeterministicBinary64.FromExact(day.WithdrawalFixedCost);
            var df = DeterministicBinary64.FromExact(day.DiscountFactor.ToExact());

            for (var p = 0; p < paths; p++)
                expInj[p] = gInj == 0.0 ? 1.0 : DeterministicBinary64.Exp(gInj * uBufInj[p]);
            var meanExpInj = DeterministicBinary64.CanonicalSum(expInj) / paths;

            double meanExpWdr;
            var sameStream = !crossCurve && gInj == gWdr;
            if (sameStream)
            {
                meanExpWdr = meanExpInj;
            }
            else
            {
                var uSrc = crossCurve ? uBufWdr! : uBufInj;
                var eDst = crossCurve ? expWdr! : (expWdr ??= new double[paths]);
                for (var p = 0; p < paths; p++)
                    eDst[p] = gWdr == 0.0 ? 1.0 : DeterministicBinary64.Exp(gWdr * uSrc[p]);
                meanExpWdr = DeterministicBinary64.CanonicalSum(eDst) / paths;
            }

            var cRow = injStepCost[d] = new double[paths];
            var wRow = wdrStepValue[d] = new double[paths];
            var wExpArr = sameStream ? expInj : expWdr!;
            for (var p = 0; p < paths; p++)
            {
                var sInj = fInj * (expInj[p] / meanExpInj);
                var sWdr = fWdr * (wExpArr[p] / meanExpWdr);
                cRow[p] = (sInj + fixInj) * grid.InjectedPerStepDouble * df;
                wRow[p] = (sWdr - fixWdr) * grid.WithdrawnPerStepDouble * df;
            }
        }

        return new SimulatedPaths(chiInj, xiInj, uWithdraw, injStepCost, wdrStepValue);
    }

    private static (double M1, double S1, double M2, double S2, double M3, double S3) StandardizeAndBuildBasis(
        double[] chi, double[] xi, double[]? uw, int paths, int basisOrder,
        bool useS, bool useL, bool crossCurve, int basisDim, double[] phi)
    {
        static (double Mean, double Std) Stats(double[] arr, int n)
        {
            var m = DeterministicBinary64.CanonicalSum(arr) / n;
            var sq = new double[n];
            for (var i = 0; i < n; i++) { var dv = arr[i] - m; sq[i] = dv * dv; }
            var v = DeterministicBinary64.CanonicalSum(sq) / n;
            return (m, v > 1e-24 ? Math.Sqrt(v) : 0.0);
        }

        var (m1, s1) = useS ? Stats(chi, paths) : (0.0, 0.0);
        var (m2, s2) = useL ? Stats(xi, paths) : (0.0, 0.0);
        var (m3, s3) = crossCurve && uw is not null ? Stats(uw, paths) : (0.0, 0.0);
        var row = new double[basisDim];
        for (var p = 0; p < paths; p++)
        {
            var x1 = useS && s1 > 0.0 ? (chi[p] - m1) / s1 : 0.0;
            var x2 = useL && s2 > 0.0 ? (xi[p] - m2) / s2 : 0.0;
            var x3 = crossCurve && s3 > 0.0 ? (uw![p] - m3) / s3 : 0.0;
            FillSingleBasis(x1, x2, x3, basisOrder, useS, useL, crossCurve, row);
            Array.Copy(row, 0, phi, p * basisDim, basisDim);
        }
        return (m1, s1, m2, s2, m3, s3);
    }

    private static void FillSingleBasis(
        double x1, double x2, double x3, int basisOrder,
        bool useS, bool useL, bool crossCurve, double[] dst)
    {
        Span<double> vars = stackalloc double[3];
        var k = 0;
        if (useS) vars[k++] = x1;
        if (useL) vars[k++] = x2;
        if (crossCurve) vars[k++] = x3;

        var idx = 0;
        dst[idx++] = 1.0;
        for (var i = 0; i < k; i++) dst[idx++] = vars[i];
        if (basisOrder == 2)
        {
            for (var i = 0; i < k; i++)
                for (var j = i; j < k; j++)
                    dst[idx++] = vars[i] * vars[j];
        }
    }

    // Rank-revealing column-pivoted Householder QR directly on Phi (never squares condition numbers via Phi^T Phi;
    // keeps intercept column 0 anchored and pivots remaining columns by residual 2-norm).
    private static void SolveMultipleHouseholderQr(
        double[] phiRowMajor,
        double[] realizedNext,
        double[] betas,
        int paths,
        int dim,
        int levels,
        Func<int, bool> activeLevel)
    {
        var cols = new double[dim][];
        var perm = new int[dim];
        for (var c = 0; c < dim; c++)
        {
            perm[c] = c;
            var col = new double[paths];
            for (var p = 0; p < paths; p++) col[p] = phiRowMajor[p * dim + c];
            cols[c] = col;
        }

        var rMat = new double[dim * dim];
        var houseV = new double[dim][];
        var houseBeta = new double[dim];
        var maxDiag = 0.0;
        var rank = 0;

        for (var r = 0; r < dim; r++)
        {
            if (r > 0)
            {
                var bestCol = r;
                var bestNormSq = -1.0;
                for (var c = r; c < dim; c++)
                {
                    var col = cols[c];
                    var s = 0.0;
                    for (var p = r; p < paths; p++) s += col[p] * col[p];
                    if (s > bestNormSq) { bestNormSq = s; bestCol = c; }
                }
                if (bestCol != r)
                {
                    (cols[r], cols[bestCol]) = (cols[bestCol], cols[r]);
                    (perm[r], perm[bestCol]) = (perm[bestCol], perm[r]);
                    for (var prev = 0; prev < r; prev++)
                        (rMat[prev * dim + r], rMat[prev * dim + bestCol]) = (rMat[prev * dim + bestCol], rMat[prev * dim + r]);
                }
            }

            var pivotCol = cols[r];
            var normSq = 0.0;
            for (var p = r; p < paths; p++) normSq += pivotCol[p] * pivotCol[p];
            var norm = Math.Sqrt(normSq);
            if (r == 0) maxDiag = norm;
            if (norm <= Math.Max(maxDiag * 1e-10, 1e-12))
                break;

            var x0 = pivotCol[r];
            var sign = x0 >= 0.0 ? 1.0 : -1.0;
            var u0 = x0 + sign * norm;
            var diagR = -sign * norm;
            var beta = Math.Abs(u0) / norm;

            var vLen = paths - r;
            var v = new double[vLen];
            v[0] = 1.0;
            for (var i = 1; i < vLen; i++) v[i] = pivotCol[r + i] / u0;

            houseV[r] = v;
            houseBeta[r] = beta;
            rMat[r * dim + r] = diagR;

            for (var c = r + 1; c < dim; c++)
            {
                var col = cols[c];
                var dot = col[r];
                for (var i = 1; i < vLen; i++) dot += v[i] * col[r + i];
                var scale = beta * dot;
                col[r] -= scale;
                for (var i = 1; i < vLen; i++) col[r + i] -= scale * v[i];
                rMat[r * dim + c] = col[r];
            }
            rank++;
        }

        var yBuf = new double[paths];
        var xPerm = new double[dim];
        for (var l = 0; l < levels; l++)
        {
            if (!activeLevel(l)) continue;
            for (var p = 0; p < paths; p++) yBuf[p] = realizedNext[p * levels + l];
            for (var r = 0; r < rank; r++)
            {
                var v = houseV[r];
                var vLen = paths - r;
                var dot = yBuf[r];
                for (var i = 1; i < vLen; i++) dot += v[i] * yBuf[r + i];
                var scale = houseBeta[r] * dot;
                yBuf[r] -= scale;
                for (var i = 1; i < vLen; i++) yBuf[r + i] -= scale * v[i];
            }
            Array.Clear(xPerm);
            for (var r = rank - 1; r >= 0; r--)
            {
                var s = yBuf[r];
                for (var c = r + 1; c < rank; c++) s -= rMat[r * dim + c] * xPerm[c];
                xPerm[r] = s / rMat[r * dim + r];
            }
            var bOff = l * dim;
            for (var r = 0; r < rank; r++) betas[bOff + perm[r]] = xPerm[r];
            for (var r = rank; r < dim; r++) betas[bOff + perm[r]] = 0.0;
        }
    }

    private static void MaximizeMovesDouble(
        InventoryGrid grid, int day, double injCost, double wdrVal,
        double[] injScore, double[] wdrScore, int[] deque, double[] bestScore, int[] bestMove)
    {
        var levels = grid.Levels;
        foreach (var band in grid.Bands)
        {
            if (band.MaxUp > 0)
            {
                int head = 0, tail = 0, nextPush = band.Start + 1;
                for (var l = band.Start; l <= band.End; l++)
                {
                    var right = Math.Min(levels - 1, l + band.MaxUp);
                    while (nextPush <= right)
                    {
                        var sc = injScore[nextPush];
                        if (!double.IsNegativeInfinity(sc))
                        {
                            while (tail > head && injScore[deque[tail - 1]] < sc) tail--;
                            deque[tail++] = nextPush;
                        }
                        nextPush++;
                    }
                    while (head < tail && deque[head] < l + 1) head++;
                    if (head < tail && grid.Reachable[day, l])
                    {
                        var target = deque[head];
                        var cand = injScore[target] + injCost * l;
                        if (cand > bestScore[l]) { bestScore[l] = cand; bestMove[l] = target - l; }
                    }
                }
            }

            if (band.MaxDown > 0)
            {
                int head = 0, tail = 0, nextPush = Math.Max(0, band.Start - band.MaxDown);
                for (var l = band.Start; l <= band.End; l++)
                {
                    var left = Math.Max(0, l - band.MaxDown);
                    var right = l - 1;
                    while (nextPush <= right)
                    {
                        var sc = wdrScore[nextPush];
                        if (!double.IsNegativeInfinity(sc))
                        {
                            while (tail > head && wdrScore[deque[tail - 1]] <= sc) tail--;
                            deque[tail++] = nextPush;
                        }
                        nextPush++;
                    }
                    while (head < tail && deque[head] < left) head++;
                    if (head < tail && grid.Reachable[day, l])
                    {
                        var target = deque[head];
                        var cand = wdrScore[target] + wdrVal * l;
                        var move = target - l;
                        if (cand > bestScore[l] ||
                            (cand == bestScore[l] && (Math.Abs(move) < Math.Abs(bestMove[l]) || (Math.Abs(move) == Math.Abs(bestMove[l]) && move < bestMove[l]))))
                        {
                            bestScore[l] = cand;
                            bestMove[l] = move;
                        }
                    }
                }
            }
        }
    }

    // Cross-platform bit-identical counter-based SHA-256 polar normal generator (matches MonteCarloRisk.cs design).
    private static (double X, double Y) PolarNormal(byte[] tag, ulong seed, int pathIndex, int stepPair)
    {
        Span<byte> input = stackalloc byte[tag.Length + 20];
        tag.CopyTo(input);
        var offset = tag.Length;
        BinaryPrimitives.WriteUInt64LittleEndian(input[offset..], seed);
        BinaryPrimitives.WriteInt32LittleEndian(input[(offset + 8)..], pathIndex);
        BinaryPrimitives.WriteInt32LittleEndian(input[(offset + 12)..], stepPair);
        Span<byte> hash = stackalloc byte[32];
        for (var attempt = 0; attempt < 128; attempt++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(input[(offset + 16)..], attempt);
            SHA256.HashData(input, hash);
            var x = 2.0 * ((BinaryPrimitives.ReadUInt64LittleEndian(hash) >> 12) + 0.5) / 4503599627370496.0 - 1.0;
            var y = 2.0 * ((BinaryPrimitives.ReadUInt64LittleEndian(hash[8..]) >> 12) + 0.5) / 4503599627370496.0 - 1.0;
            var radius = x * x + y * y;
            if (radius <= 0.0 || radius >= 1.0) continue;
            var scale = Math.Sqrt(-2.0 * DeterministicBinary64.Log(radius) / radius);
            return (x * scale, y * scale);
        }
        throw new MarketDataException("gas_storage_extrinsic_numeric", "Bounded polar normal generator did not converge.");
    }

    // =========================================================================
    // Model 3: Rolling Intrinsic + Calendar Spread Option Basket
    // =========================================================================
    private sealed record MonthBucketSummary(
        DateOnly Month,
        int StartDayOrdinal,
        int DayCount,
        CurveKey InjCurve,
        CurveKey WdrCurve,
        LatticeDecimal YearsToStart,
        LatticeDecimal AvgInjForward,
        LatticeDecimal AvgWdrForward,
        LatticeDecimal AvgInjFixed,
        LatticeDecimal AvgWdrFixed,
        LatticeDecimal InjVol,
        LatticeDecimal WdrVol,
        LatticeDecimal CrossCurveCorr,
        LatticeDecimal DiscountFactor,
        LatticeDecimal MaxMonthlyInjCapacity,
        LatticeDecimal MaxMonthlyWdrCapacity);

    internal static void ValidateExplicitCorrelationMatrix(
        ImmutableArray<GasStorageContractDay> days,
        GasStorageRollingIntrinsicCsoParameters parameters)
    {
        if (parameters.CorrelationPolicy != GasStorageExtrinsicPolicy.CorrelationExplicitMatrix)
            return;
        var orderedMonths = days
            .Select(d => new DateOnly(d.GasDay.OperatingDate.Year, d.GasDay.OperatingDate.Month, 1))
            .Distinct()
            .Order()
            .ToImmutableArray();
        _ = BuildAndValidateExplicitCorrelationMatrix(orderedMonths, parameters.PairCorrelations!.Value);
    }

    private static LatticeDecimal[,] BuildAndValidateExplicitCorrelationMatrix(
        ImmutableArray<DateOnly> orderedMonths,
        ImmutableArray<GasStorageMonthPairCorrelation> pairs)
    {
        var mCount = orderedMonths.Length;
        var corrMatrix = new LatticeDecimal[mCount, mCount];
        for (var i = 0; i < mCount; i++) corrMatrix[i, i] = One;

        var pairMap = pairs.ToDictionary(p => (p.FirstMonth, p.SecondMonth), p => LatticeDecimal.From(p.Correlation));
        var expectedPairs = mCount * (mCount - 1) / 2;
        var monthSet = orderedMonths.ToHashSet();
        foreach (var p in pairs)
        {
            if (!monthSet.Contains(p.FirstMonth) || !monthSet.Contains(p.SecondMonth))
                throw new MarketDataException("gas_storage_extrinsic_correlation",
                    $"Explicit correlation pair ({p.FirstMonth:yyyy-MM}, {p.SecondMonth:yyyy-MM}) is outside the contract's delivery months.");
        }
        if (pairMap.Count != expectedPairs)
            throw new MarketDataException("gas_storage_extrinsic_correlation",
                $"Explicit inter-month correlation matrix must supply all {expectedPairs} ordered month pairs in the contract term.");
        for (var i = 0; i < mCount; i++)
        {
            for (var j = i + 1; j < mCount; j++)
            {
                if (!pairMap.TryGetValue((orderedMonths[i], orderedMonths[j]), out var rho))
                    throw new MarketDataException("gas_storage_extrinsic_correlation",
                        $"Missing explicit inter-month correlation for ({orderedMonths[i]:yyyy-MM}, {orderedMonths[j]:yyyy-MM}).");
                corrMatrix[i, j] = rho;
                corrMatrix[j, i] = rho;
            }
        }
        RequirePsdCorrelationMatrix(corrMatrix, mCount);
        return corrMatrix;
    }

    private static LatticeDecimal ExactQuantityToLattice(ExactQuantity quantity)
    {
        var scaled = IntegerRounding.RoundQuotient(
            quantity.NumeratorValue * BigInteger.Pow(10, LatticeDecimal.FractionDigits),
            quantity.DenominatorValue,
            MidpointRounding.ToEven);
        return LatticeDecimal.FromScaledInteger(scaled);
    }

    private static GasStorageSolverOutput SolveRollingIntrinsicCso(
        GasStorageEntitlement entitlement,
        GasStorageState opening,
        GasStorageTerminal terminal,
        InventoryGrid grid,
        GasStorageRollingIntrinsicCsoParameters parameters,
        ImmutableArray<GasStorageResolvedDayInputs> days,
        GasStorageProposal intrinsic,
        ExactDecimal intrinsicOpPv,
        bool includeDetail,
        CancellationToken ct)
    {
        var workingCapacity = LatticeDecimal.From(entitlement.MaximumInventory.Amount - entitlement.MinimumInventory.Amount);
        var injFuelKeep = One - LatticeDecimal.From(entitlement.InjectionFuel);
        var wdrFuelKeep = One - LatticeDecimal.From(entitlement.WithdrawalFuel);

        // Capacity-weighted average daily ratchet rates (purely from immutable entitlement -> smooth Greeks!).
        var weightedDailyInj = Zero;
        var weightedDailyWdr = Zero;
        foreach (var band in entitlement.Ratchets)
        {
            var bandWidth = LatticeDecimal.From(band.Upper.Amount - band.Lower.Amount);
            var weight = bandWidth / workingCapacity;
            weightedDailyInj += weight * LatticeDecimal.From(band.MaximumDailyInjection.Amount);
            weightedDailyWdr += weight * LatticeDecimal.From(band.MaximumDailyWithdrawal.Amount);
        }
        var dailyInjInvRate = weightedDailyInj * injFuelKeep;
        var dailyWdrInvRate = weightedDailyWdr / wdrFuelKeep;

        var grouped = days
            .Select((day, ord) => (Day: day, Ordinal: ord))
            .GroupBy(x => x.Day.DeliveryMonth)
            .OrderBy(g => g.Key)
            .ToArray();
        var months = new MonthBucketSummary[grouped.Length];
        for (var m = 0; m < grouped.Length; m++)
        {
            ct.ThrowIfCancellationRequested();
            var rows = grouped[m].ToArray();
            var first = rows[0].Day;
            for (var r = 1; r < rows.Length; r++)
            {
                var cur = rows[r].Day;
                if (cur.ContractDay.Injection.Curve != first.ContractDay.Injection.Curve ||
                    cur.ContractDay.Withdrawal.Curve != first.ContractDay.Withdrawal.Curve ||
                    cur.DiscountFactor != first.DiscountFactor ||
                    cur.InjectionVolatility != first.InjectionVolatility ||
                    cur.WithdrawalVolatility != first.WithdrawalVolatility ||
                    cur.CrossCurveCorrelation != first.CrossCurveCorrelation)
                {
                    throw new MarketDataException("gas_storage_extrinsic_policy",
                        $"Monthly CSO bucket {grouped[m].Key:yyyy-MM} requires uniform injection/withdrawal curves, volatilities, correlations and payment discounting across its gas days.");
                }
            }
            var count = LatticeDecimal.Parse(rows.Length.ToString(CultureInfo.InvariantCulture));
            var avgInjF = rows.Aggregate(Zero, (a, r) => a + LatticeDecimal.From(r.Day.InjectionForwardMarket)) / count;
            var avgWdrF = rows.Aggregate(Zero, (a, r) => a + LatticeDecimal.From(r.Day.WithdrawalForwardMarket)) / count;
            var avgInjFix = rows.Aggregate(Zero, (a, r) => a + LatticeDecimal.From(r.Day.InjectionFixedCost)) / count;
            var avgWdrFix = rows.Aggregate(Zero, (a, r) => a + LatticeDecimal.From(r.Day.WithdrawalFixedCost)) / count;
            var injCap = MinLattice(workingCapacity, count * dailyInjInvRate);
            var wdrCap = MinLattice(workingCapacity, count * dailyWdrInvRate);
            months[m] = new MonthBucketSummary(
                grouped[m].Key,
                rows[0].Ordinal,
                rows.Length,
                first.ContractDay.Injection.Curve,
                first.ContractDay.Withdrawal.Curve,
                first.YearsToStart,
                avgInjF,
                avgWdrF,
                avgInjFix,
                avgWdrFix,
                first.InjectionVolatility,
                first.WithdrawalVolatility,
                first.CrossCurveCorrelation,
                first.DiscountFactor,
                injCap,
                wdrCap);
        }

        // Validate and assemble symmetric inter-month correlation matrix R (M x M).
        var mCount = months.Length;
        LatticeDecimal[,] corrMatrix;
        if (parameters.CorrelationPolicy == GasStorageExtrinsicPolicy.CorrelationExponentialDecay)
        {
            corrMatrix = new LatticeDecimal[mCount, mCount];
            for (var i = 0; i < mCount; i++) corrMatrix[i, i] = One;
            var beta = LatticeDecimal.From(parameters.CorrelationDecayRate!.Value);
            for (var i = 0; i < mCount; i++)
            {
                for (var j = i + 1; j < mCount; j++)
                {
                    var dt = months[j].YearsToStart - months[i].YearsToStart;
                    var rho = beta == Zero ? One : (Zero - beta * dt).Exp();
                    corrMatrix[i, j] = rho;
                    corrMatrix[j, i] = rho;
                }
            }
        }
        else
        {
            corrMatrix = BuildAndValidateExplicitCorrelationMatrix(
                [.. months.Select(m => m.Month)],
                parameters.PairCorrelations!.Value);
        }

        // Compute the exact physical opening/terminal feasible inventory envelope [minInv[t], maxInv[t]]
        // at every month boundary t = 0..mCount via forward/backward monthly physical reachability,
        // so CSO never invents phantom optionality on forced-fill / forced-empty terms, supports both
        // inject-then-withdraw and withdraw-then-reinject cycling, and stays smooth wrt daily lattice step.
        var capMin = LatticeDecimal.From(entitlement.MinimumInventory.Amount);
        var capMax = LatticeDecimal.From(entitlement.MaximumInventory.Amount);
        var openInv = ExactQuantityToLattice(opening.Inventory);
        var termMin = LatticeDecimal.From(terminal.MinimumInventory.Amount);
        var termMax = LatticeDecimal.From(terminal.MaximumInventory.Amount);

        var fwdMin = new LatticeDecimal[mCount + 1];
        var fwdMax = new LatticeDecimal[mCount + 1];
        fwdMin[0] = openInv;
        fwdMax[0] = openInv;
        for (var m = 0; m < mCount; m++)
        {
            fwdMin[m + 1] = LatticeDecimal.Max(capMin, fwdMin[m] - months[m].MaxMonthlyWdrCapacity);
            fwdMax[m + 1] = MinLattice(capMax, fwdMax[m] + months[m].MaxMonthlyInjCapacity);
        }

        var bwdMin = new LatticeDecimal[mCount + 1];
        var bwdMax = new LatticeDecimal[mCount + 1];
        bwdMin[mCount] = termMin;
        bwdMax[mCount] = termMax;
        for (var m = mCount - 1; m >= 0; m--)
        {
            bwdMin[m] = LatticeDecimal.Max(capMin, bwdMin[m + 1] - months[m].MaxMonthlyInjCapacity);
            bwdMax[m] = MinLattice(capMax, bwdMax[m + 1] + months[m].MaxMonthlyWdrCapacity);
        }

        var minInv = new LatticeDecimal[mCount + 1];
        var maxInv = new LatticeDecimal[mCount + 1];
        for (var t = 0; t <= mCount; t++)
        {
            minInv[t] = LatticeDecimal.Max(fwdMin[t], bwdMin[t]);
            maxInv[t] = MinLattice(fwdMax[t], bwdMax[t]);
        }

        var remInj = new LatticeDecimal[mCount];
        var remWdr = new LatticeDecimal[mCount];
        var remDays = new LatticeDecimal[mCount];
        for (var m = 0; m < mCount; m++)
        {
            var maxNetInj = LatticeDecimal.Max(Zero, maxInv[m + 1] - minInv[m]);
            var maxNetWdr = LatticeDecimal.Max(Zero, maxInv[m] - minInv[m + 1]);
            remInj[m] = MinLattice(months[m].MaxMonthlyInjCapacity, maxNetInj);
            remWdr[m] = MinLattice(months[m].MaxMonthlyWdrCapacity, maxNetWdr);
            remDays[m] = LatticeDecimal.Parse(months[m].DayCount.ToString(CultureInfo.InvariantCulture));
        }
        var remSpace = new LatticeDecimal[Math.Max(0, mCount - 1)];
        for (var b = 0; b < remSpace.Length; b++)
            remSpace[b] = LatticeDecimal.Max(Zero, maxInv[b + 1] - minInv[b + 1]);

        LatticeDecimal PriceSpreadOption(
            MonthBucketSummary mInj,
            MonthBucketSummary mWdr,
            int injIdx,
            int wdrIdx,
            out LatticeDecimal intrUnit,
            out LatticeDecimal effRho,
            out LatticeDecimal years)
        {
            // Per-leg exact discounting (long leg discounted by withdrawal month df, short leg by injection month df).
            var longLeg = mWdr.DiscountFactor * wdrFuelKeep * mWdr.AvgWdrForward;
            var shortLeg = mInj.DiscountFactor * mInj.AvgInjForward / injFuelKeep;
            var strike = mInj.DiscountFactor * mInj.AvgInjFixed / injFuelKeep + mWdr.DiscountFactor * wdrFuelKeep * mWdr.AvgWdrFixed;
            var firstIdx = Math.Min(injIdx, wdrIdx);
            years = months[firstIdx].YearsToStart;
            // Apply cross-curve correlation strictly when injection month's curve differs from withdrawal month's curve.
            var pairCross = mInj.InjCurve != mWdr.WdrCurve;
            var crossRho = pairCross
                ? (mWdr.InjCurve != mWdr.WdrCurve ? mWdr.CrossCurveCorr : mInj.CrossCurveCorr)
                : One;
            effRho = corrMatrix[injIdx, wdrIdx] * crossRho;

            LatticeDecimal optUnit;
            if (parameters.SpreadOptionModel == GasStorageExtrinsicPolicy.SpreadOptionKirk)
            {
                if (strike.CompareTo(Zero) < 0)
                {
                    // Favorable locational adjustment makes strike < 0: shift |K| onto positive long leg so floor stays > 0.
                    var shiftedLong = longLeg - strike;
                    var shiftedLongVol = (longLeg / shiftedLong) * mWdr.WdrVol;
                    optUnit = KirkSpreadCall.UnitPrice(new SpreadCallInputs(
                        shiftedLong, shortLeg, Zero, shiftedLongVol, mInj.InjVol, effRho, years, One));
                }
                else
                {
                    optUnit = KirkSpreadCall.UnitPrice(new SpreadCallInputs(
                        longLeg, shortLeg, strike, mWdr.WdrVol, mInj.InjVol, effRho, years, One));
                }
            }
            else
            {
                // Bachelier normal spread option on already-discounted legs (Discount = 1).
                var nL = longLeg * mWdr.WdrVol;
                var nS = shortLeg * mInj.InjVol;
                var diff = nL - effRho * nS;
                var spreadVar = diff * diff + nS * nS * (One - effRho * effRho);
                var stdDev = (spreadVar * years).Sqrt();
                optUnit = LatticeDecimal.BachelierCallUnitPrice(longLeg - shortLeg - strike, stdDev);
            }

            intrUnit = LatticeDecimal.Max(longLeg - shortLeg - strike, Zero);
            return optUnit;
        }

        // Evaluate all physically eligible ordered pairs (inject-then-withdraw AND withdraw-then-reinject when opening/terminal allow).
        var candidates = new List<(int InjIdx, int WdrIdx, LatticeDecimal OptVal, LatticeDecimal IntrVal, LatticeDecimal TimeVal, LatticeDecimal EffRho, LatticeDecimal Years)>();
        for (var i = 0; i < mCount; i++)
        {
            for (var j = i + 1; j < mCount; j++)
            {
                ct.ThrowIfCancellationRequested();
                if (remInj[i].CompareTo(Zero) > 0 && remWdr[j].CompareTo(Zero) > 0)
                {
                    var opt = PriceSpreadOption(months[i], months[j], i, j, out var intr, out var effRho, out var yrs);
                    var timeVal = LatticeDecimal.Max(opt - intr, Zero);
                    candidates.Add((i, j, opt, intr, timeVal, effRho, yrs));
                }
                if (remWdr[i].CompareTo(Zero) > 0 && remInj[j].CompareTo(Zero) > 0)
                {
                    var opt = PriceSpreadOption(months[j], months[i], j, i, out var intr, out var effRho, out var yrs);
                    var timeVal = LatticeDecimal.Max(opt - intr, Zero);
                    candidates.Add((j, i, opt, intr, timeVal, effRho, yrs));
                }
            }
        }

        // Greedy capacity- and single-direction-day-conserving CSO basket allocation (monthly_greedy_capacity_v1).
        var ordered = candidates
            .OrderByDescending(c => c.TimeVal)
            .ThenBy(c => c.InjIdx)
            .ThenBy(c => c.WdrIdx)
            .ToArray();

        var basket = ImmutableArray.CreateBuilder<GasStorageCsoBasketLeg>();
        var totalExtrinsic = Zero;

        foreach (var c in ordered)
        {
            if (c.TimeVal.CompareTo(Zero) <= 0) continue;
            if (dailyInjInvRate.CompareTo(Zero) <= 0 || dailyWdrInvRate.CompareTo(Zero) <= 0) continue;

            var loIdx = Math.Min(c.InjIdx, c.WdrIdx);
            var hiIdx = Math.Max(c.InjIdx, c.WdrIdx);
            var spaceCap = workingCapacity;
            for (var t = loIdx; t < hiIdx; t++)
                if (remSpace[t].CompareTo(spaceCap) < 0) spaceCap = remSpace[t];

            var dayCapInj = remDays[c.InjIdx] * dailyInjInvRate;
            var dayCapWdr = remDays[c.WdrIdx] * dailyWdrInvRate;
            var alloc = MinLattice(
                MinLattice(MinLattice(remInj[c.InjIdx], remWdr[c.WdrIdx]), spaceCap),
                MinLattice(dayCapInj, dayCapWdr));
            if (alloc.CompareTo(Zero) <= 0) continue;

            remInj[c.InjIdx] -= alloc;
            remWdr[c.WdrIdx] -= alloc;
            remDays[c.InjIdx] = LatticeDecimal.Max(Zero, remDays[c.InjIdx] - alloc / dailyInjInvRate);
            remDays[c.WdrIdx] = LatticeDecimal.Max(Zero, remDays[c.WdrIdx] - alloc / dailyWdrInvRate);
            for (var t = loIdx; t < hiIdx; t++) remSpace[t] -= alloc;

            var contrib = alloc * c.TimeVal;
            totalExtrinsic += contrib;
            var mInj = months[c.InjIdx];
            var mWdr = months[c.WdrIdx];
            basket.Add(new GasStorageCsoBasketLeg(
                mInj.Month,
                mWdr.Month,
                alloc.ToExact(),
                mInj.AvgInjForward.ToExact(),
                mWdr.AvgWdrForward.ToExact(),
                mInj.InjVol.ToExact(),
                mWdr.WdrVol.ToExact(),
                c.EffRho.ToExact(),
                c.Years.ToExact(),
                c.OptVal.ToExact(),
                c.IntrVal.ToExact(),
                c.TimeVal.ToExact(),
                contrib.ToExact()));
        }

        var totalOperating = LatticeDecimal.From(intrinsicOpPv) + totalExtrinsic;
        var expectedDays = includeDetail ? IntrinsicExpectedDays(intrinsic, days) : [];

        return new GasStorageSolverOutput(
            totalOperating.ToExact(),
            intrinsicOpPv,
            expectedDays,
            basket.ToImmutable(),
            new GasStorageExtrinsicWork(days.Length, grid.Levels, 0, 0, (long)days.Length * grid.Levels, 0, candidates.Count, basket.Count));
    }

    private static void RequirePsdCorrelationMatrix(LatticeDecimal[,] matrix, int n)
    {
        if (n <= 1) return;
        var a = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
                a[i, j] = DeterministicBinary64.FromExact(matrix[i, j].ToExact());
        var L = new double[n, n];
        const double eps = -1e-10;
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j <= i; j++)
            {
                var sum = a[i, j];
                for (var k = 0; k < j; k++) sum -= L[i, k] * L[j, k];
                if (i == j)
                {
                    if (sum < eps)
                        throw new MarketDataException("gas_storage_extrinsic_correlation",
                            "The explicit inter-month correlation matrix is not positive semi-definite.");
                    L[i, j] = sum > 0.0 ? Math.Sqrt(sum) : 0.0;
                }
                else
                {
                    if (L[j, j] == 0.0)
                    {
                        if (Math.Abs(sum) > 1e-9)
                            throw new MarketDataException("gas_storage_extrinsic_correlation",
                                "The explicit inter-month correlation matrix is not positive semi-definite.");
                        L[i, j] = 0.0;
                    }
                    else
                    {
                        L[i, j] = sum / L[j, j];
                    }
                }
            }
        }
    }

    private static LatticeDecimal MinLattice(LatticeDecimal a, LatticeDecimal b) => a.CompareTo(b) <= 0 ? a : b;

    private static int RoundHalfEvenToInt(LatticeDecimal value)
    {
        var scale = BigInteger.Pow(10, LatticeDecimal.FractionDigits);
        var rounded = IntegerRounding.RoundQuotient(value.ScaledInteger, scale, MidpointRounding.ToEven);
        return (int)rounded;
    }

    private static long ScaleProb(LatticeDecimal prob)
    {
        var scaled = IntegerRounding.RoundQuotient(prob.ScaledInteger, LatticePerDp, MidpointRounding.ToEven);
        return (long)scaled;
    }

    private static Int128 ScaleToDpInt128(LatticeDecimal value)
    {
        var scaled = IntegerRounding.RoundQuotient(value.ScaledInteger, LatticePerDp, MidpointRounding.ToEven);
        return (Int128)scaled;
    }

    private static Int128 RoundDivInt128(Int128 numerator, long denominator)
    {
        var d = (Int128)denominator;
        var (q, r) = Int128.DivRem(numerator, d);
        var absR = r < 0 ? -r : r;
        var twiceR = absR + absR;
        if (twiceR > d || (twiceR == d && ((q & 1) != 0)))
            q += r > 0 ? 1 : -1;
        return q;
    }

    private static ExactDecimal DoubleToExact(double value, int maxPlaces)
    {
        DeterministicBinary64.RequireFinite(value, "gas storage extrinsic amount");
        if (value == 0.0) return default;
        var bits = BitConverter.DoubleToUInt64Bits(value);
        var exponent = (int)((bits >> 52) & 2047);
        var mantissa = new BigInteger(bits & 0xfffffffffffffUL);
        if (exponent != 0) mantissa += BigInteger.One << 52;
        var power = exponent == 0 ? -1074 : exponent - 1075;
        var targetScale = BigInteger.Pow(10, maxPlaces);
        var n = mantissa * targetScale;
        var denom = BigInteger.One;
        if (power >= 0) n <<= power; else denom <<= -power;
        var rounded = IntegerRounding.RoundQuotient(n, denom, MidpointRounding.ToEven);
        var working = rounded * (WorkingScale / targetScale);
        return ExactDecimal.FromScaled((bits >> 63) == 0 ? working : -working);
    }
}
