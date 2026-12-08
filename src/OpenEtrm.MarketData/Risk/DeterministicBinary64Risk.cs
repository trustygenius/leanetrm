using System.Collections.Immutable;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Calculation;

namespace OpenEtrm.MarketData.Risk;

public sealed record Binary64BookCurrencyValue(Guid BookId, ReferenceKey Currency, double Value);

public sealed record Binary64RiskBookTotal(Guid BookId, ReferenceKey Currency, FiniteDifferenceDiagnostic Diagnostic);

public sealed record Binary64BookRiskFactor(
    ConnectedRiskBump Bump,
    ImmutableArray<Binary64RiskBookTotal> Totals,
    ConnectedScenarioReceipt UpScenario,
    ConnectedScenarioReceipt DownScenario,
    ConnectedScenarioWork UpWork,
    ConnectedScenarioWork DownWork,
    bool HasCancellationWarning);

public sealed record Binary64BookRiskRun(
    Guid SnapshotId,
    DeterministicBinary64Receipt Receipt,
    ImmutableArray<UnitPricingContract> Contracts,
    ImmutableArray<Binary64BookCurrencyValue> BaseValues,
    ImmutableArray<Binary64BookRiskFactor> Factors,
    ConnectedRiskWork Work,
    ConnectedScenario Scenario);

public sealed record Binary64GroupedRiskRun(
    Guid SnapshotId,
    DeterministicBinary64Receipt Receipt,
    ImmutableArray<Binary64BookRiskRun> Groups,
    ConnectedRiskWork Work,
    GraphWork GraphWork);

public static partial class RiskEngine
{
    // Compile-only structural & instrument validation for deterministic_binary64_v1 admission.
    // Verifies every portfolio setup, scope, and instrument supports deterministic_binary64_v1
    // without running EvaluateAllUnits/ReduceBooks or touching prepared.Scenario's GraphSession.
    public static void ValidateBinary64(
        PreparedConnectedPortfolioRisk prepared,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (prepared is null)
            throw Error("instrument_context", "Supply the exact prepared connected portfolio.");
        var portfolios = prepared.Portfolios;
        var contracts = prepared.Contracts;
        var baseMarket = prepared.Market;
        for (var g = 0; g < portfolios.Length; g++)
        {
            cancellation.ThrowIfCancellationRequested();
            _ = Binary64PortfolioPlan.Compile(portfolios[g], contracts[g], baseMarket);
        }
    }

    // Explicit opt-in deterministic_binary64_v1 portfolio risk repricing over the shared
    // ConnectedScenario graph. Delegates per-instrument compilation and validation to owning
    // instruments/sides (linear swaps/FTR obligations, European closed-form Black-76 options,
    // and Kirk heat-rate spread calls), reduces book P&L with canonical index-order pairwise
    // tree summation independent of thread count or input order, reports explicit finite-difference
    // cancellation diagnostics, and refuses unsupported policies or instruments without silent fallback.
    public static Binary64GroupedRiskRun CalculateBinary64(
        PreparedConnectedPortfolioRisk prepared,
        ImmutableArray<ConnectedRiskBump> bumps,
        string numericalPolicy,
        CancellationToken cancellation = default,
        int maxDegreeOfParallelism = 1)
    {
        cancellation.ThrowIfCancellationRequested();
        if (numericalPolicy != DeterministicBinary64.PolicyId)
            throw Error("unsupported_numerical_policy",
                $"Unsupported numerical policy '{numericalPolicy}'. Specify '{DeterministicBinary64.PolicyId}' explicitly for deterministic binary64 risk calculation.");
        if (maxDegreeOfParallelism < 1)
            throw Error("risk_policy", "Parallelism degree must be at least 1.");
        if (prepared is null)
            throw Error("instrument_context", "Supply the exact prepared connected portfolio.");
        if (bumps.IsDefault || bumps.Any(bump => bump is null || bump.Target is null || bump.Unit is null ||
                bump.Size.CompareTo(default) <= 0 || bump.ConventionId != ConnectedRiskBump.Convention))
            throw Error("risk_bump", "Supply explicit positive symmetric curve-coordinate bumps, or an explicit empty list for base valuation.");
        if (!bumps.IsEmpty)
            RequireStaticDerivatives(prepared.UnitContracts);

        var receipt = new DeterministicBinary64Receipt(
            DeterministicBinary64.PolicyId,
            DeterministicBinary64.ReductionPolicyId,
            DeterministicBinary64.TranscendentalPolicyId,
            DeterministicBinary64.CancellationWarningDigitsThreshold,
            maxDegreeOfParallelism);

        var portfolios = prepared.Portfolios;
        var contracts = prepared.Contracts;
        var baseMarket = prepared.Market;
        var compiledGroups = new Binary64PortfolioPlan[portfolios.Length];
        for (var g = 0; g < portfolios.Length; g++)
        {
            cancellation.ThrowIfCancellationRequested();
            compiledGroups[g] = Binary64PortfolioPlan.Compile(portfolios[g], contracts[g], baseMarket);
        }

        var baseUnits = new double[portfolios.Length][];
        var baseTotals = new double[portfolios.Length][];
        var baseBookValues = new ImmutableArray<Binary64BookCurrencyValue>[portfolios.Length];
        var calls = new int[portfolios.Length];
        var applications = new int[portfolios.Length];

        for (var g = 0; g < portfolios.Length; g++)
        {
            cancellation.ThrowIfCancellationRequested();
            var plan = compiledGroups[g];
            baseUnits[g] = plan.EvaluateAllUnits(baseMarket, maxDegreeOfParallelism, cancellation);
            calls[g] = plan.ScopeCount;
            (baseTotals[g], var apps) = plan.ReduceBooks(baseUnits[g], maxDegreeOfParallelism, cancellation);
            applications[g] = apps;
            var bookBuilder = ImmutableArray.CreateBuilder<Binary64BookCurrencyValue>(plan.BookTargets.Length);
            for (var b = 0; b < plan.BookTargets.Length; b++)
                bookBuilder.Add(new(plan.BookTargets[b].BookId, plan.BookTargets[b].Currency, baseTotals[g][b]));
            baseBookValues[g] = bookBuilder.MoveToImmutable();
        }

        var factorBuilders = new ImmutableArray<Binary64BookRiskFactor>.Builder[portfolios.Length];
        for (var g = 0; g < portfolios.Length; g++)
            factorBuilders[g] = ImmutableArray.CreateBuilder<Binary64BookRiskFactor>(bumps.Length);

        var graph = default(GraphWork);
        var groupUpCalls = new int[portfolios.Length];
        var groupDownCalls = new int[portfolios.Length];
        var groupUpBooks = new double[portfolios.Length][];
        var groupDownBooks = new double[portfolios.Length][];
        var groupBookAffected = new bool[portfolios.Length][];

        foreach (var bump in bumps)
        {
            cancellation.ThrowIfCancellationRequested();
            var shift = new CurveShift(bump.Coordinate, bump.Target, bump.Unit, bump.Size, CurveShift.ParentAdditive);
            var upScenario = prepared.Scenario.WithShifts([shift], cancellation);
            var downScenario = prepared.Scenario.WithShifts([shift with { Size = default(ExactDecimal) - bump.Size }], cancellation);
            var upMarket = ConnectedValuation.WithScenario(baseMarket, prepared.Valuation.WithScenario(upScenario),
                prepared.IntervalBasis?.BindConnected(prepared.Valuation.WithScenario(upScenario), prepared.Bindings, cancellation));
            var downMarket = ConnectedValuation.WithScenario(baseMarket, prepared.Valuation.WithScenario(downScenario),
                prepared.IntervalBasis?.BindConnected(prepared.Valuation.WithScenario(downScenario), prepared.Bindings, cancellation));
            upMarket.RequireChildInputs(baseMarket, contracts, prepared.ValidatedInputs);
            downMarket.RequireChildInputs(baseMarket, contracts, prepared.ValidatedInputs);

            // Evaluate all groups on upMarket and downMarket BEFORE sampling lazy GraphWork (H1).
            for (var g = 0; g < portfolios.Length; g++)
            {
                cancellation.ThrowIfCancellationRequested();
                var plan = compiledGroups[g];
                var (upUnits, upCalls, upScopes) = plan.EvaluateAffectedUnits(upMarket, baseMarket, baseUnits[g], maxDegreeOfParallelism, cancellation);
                var (downUnits, downCalls, downScopes) = plan.EvaluateAffectedUnits(downMarket, baseMarket, baseUnits[g], maxDegreeOfParallelism, cancellation);
                groupUpCalls[g] = upCalls;
                groupDownCalls[g] = downCalls;
                calls[g] += upCalls + downCalls;

                var (upBooks, upApps) = upCalls == 0 ? (baseTotals[g], 0) : plan.ReduceBooks(upUnits, maxDegreeOfParallelism, cancellation);
                var (downBooks, downApps) = downCalls == 0 ? (baseTotals[g], 0) : plan.ReduceBooks(downUnits, maxDegreeOfParallelism, cancellation);
                groupUpBooks[g] = upBooks;
                groupDownBooks[g] = downBooks;
                applications[g] += upApps + downApps;

                var affected = new bool[plan.BookTargets.Length];
                foreach (var s in upScopes)
                    foreach (var b in plan.BooksForScope(s))
                        affected[b] = true;
                foreach (var s in downScopes)
                    foreach (var b in plan.BooksForScope(s))
                        affected[b] = true;
                groupBookAffected[g] = affected;
            }

            var bumpSizeDouble = DeterministicBinary64.FromExact(bump.Size);
            var upGraph = upScenario.Work;
            var downGraph = downScenario.Work;
            graph = AddGraphWork(graph, AddGraphWork(upGraph, downGraph));
            var upReceipt = Receipt(upScenario);
            var downReceipt = Receipt(downScenario);

            for (var g = 0; g < portfolios.Length; g++)
            {
                var plan = compiledGroups[g];
                var totalsBuilder = ImmutableArray.CreateBuilder<Binary64RiskBookTotal>(plan.BookTargets.Length);
                var anyWarning = false;
                for (var b = 0; b < plan.BookTargets.Length; b++)
                {
                    var diag = DeterministicBinary64.FiniteDifferenceCheck(
                        baseTotals[g][b],
                        groupUpBooks[g][b],
                        groupDownBooks[g][b],
                        bumpSizeDouble,
                        inputsChanged: groupBookAffected[g][b]);
                    if (diag.CancellationWarning) anyWarning = true;
                    totalsBuilder.Add(new(plan.BookTargets[b].BookId, plan.BookTargets[b].Currency, diag));
                }

                factorBuilders[g].Add(new(
                    bump,
                    totalsBuilder.MoveToImmutable(),
                    upReceipt,
                    downReceipt,
                    new(upGraph, groupUpCalls[g], plan.ScopeCount - groupUpCalls[g]),
                    new(downGraph, groupDownCalls[g], plan.ScopeCount - groupDownCalls[g]),
                    anyWarning));
            }
        }

        var preparation = 0;
        for (var current = prepared.Scenario; current is not null; current = current.Parent)
        {
            graph = AddGraphWork(graph, current.Work);
            if (current.Parent is not null) preparation++;
        }
        var scenarioCount = 1 + 2 * bumps.Length;

        ConnectedRiskWork BuildWork(IEnumerable<int> selected)
        {
            var idxs = selected.ToArray();
            var groupContracts = idxs.SelectMany(n => contracts[n]).ToArray();
            return new(
                idxs.Sum(n => portfolios[n].Positions.Length),
                groupContracts.Length,
                groupContracts.SelectMany(c => c.Dependencies).Select(r => r.Contract).Distinct().Count(),
                scenarioCount,
                idxs.Sum(n => calls[n]),
                idxs.Sum(n => applications[n]),
                preparation)
            {
                UniqueInstruments = idxs.Sum(n => portfolios[n].Instruments.Length)
            };
        }

        var groups = portfolios.Select((_, g) => new Binary64BookRiskRun(
            prepared.Valuation.Snapshot.Id,
            receipt,
            contracts[g],
            baseBookValues[g],
            factorBuilders[g].MoveToImmutable(),
            BuildWork([g]),
            prepared.Scenario)).ToImmutableArray();

        cancellation.ThrowIfCancellationRequested();
        return new(
            prepared.Valuation.Snapshot.Id,
            receipt,
            groups,
            BuildWork(Enumerable.Range(0, portfolios.Length)),
            graph);
    }

    private sealed class Binary64PortfolioPlan
    {
        internal readonly record struct BookTarget(Guid BookId, ReferenceKey Currency, int[] ScopeIndices, double[] Quantities);

        private readonly Func<PreparedValuationEnvironment, CancellationToken, double>[] evaluators;
        private readonly ImmutableArray<UnitPricingContract> contracts;
        private readonly int[]? nodeScopeOffsets;
        private readonly int[]? nodeScopes;
        private readonly int[][] scopeToBooks;
        internal BookTarget[] BookTargets { get; }
        internal int ScopeCount => evaluators.Length;

        private Binary64PortfolioPlan(
            Func<PreparedValuationEnvironment, CancellationToken, double>[] evaluators,
            ImmutableArray<UnitPricingContract> contracts,
            BookTarget[] bookTargets,
            int[][] scopeToBooks,
            int[]? nodeScopeOffsets,
            int[]? nodeScopes)
        {
            this.evaluators = evaluators;
            this.contracts = contracts;
            BookTargets = bookTargets;
            this.scopeToBooks = scopeToBooks;
            this.nodeScopeOffsets = nodeScopeOffsets;
            this.nodeScopes = nodeScopes;
        }

        internal int[] BooksForScope(int scopeIndex) => scopeToBooks[scopeIndex];

        internal static Binary64PortfolioPlan Compile(
            ValuationPortfolio portfolio,
            ImmutableArray<UnitPricingContract> declarations,
            PreparedValuationEnvironment baseMarket)
        {
            if (declarations.Length != portfolio.Scopes.Length)
                throw Error("instrument_context", "Portfolio declarations must match every compiled unit valuation scope.");

            var setup = portfolio.Setup;
            if (setup.Measure != ValuationMeasure.PresentValue || !setup.BindingStates.IsEmpty ||
                setup.Interval is not null || !setup.OperatingQuantities.IsEmpty ||
                !setup.FuturesValueBindings.IsEmpty || !setup.PhysicalOptionValueBindings.IsEmpty ||
                !setup.CashOptionValueBindings.IsEmpty || !setup.BindingDiscounting.IsEmpty)
                throw Error("unsupported_numerical_policy",
                    $"Policy '{DeterministicBinary64.PolicyId}' supports clean present-value repricing only; lifecycle/execution/interval bindings require '{ExactNumericalPolicy}'.");

            var evaluators = new Func<PreparedValuationEnvironment, CancellationToken, double>[portfolio.Scopes.Length];
            var unitContext = new UnitValuationContext(baseMarket.Snapshot, setup, baseMarket);
            for (var s = 0; s < portfolio.Scopes.Length; s++)
            {
                var scope = portfolio.Scopes[s];
                var contract = declarations[s];
                if (contract.Id != scope.Instrument.Id)
                    throw Error("risk_contract", "Declaration ordering must match exact instrument identities.");
                if (scope.Coverage is not null || scope.BindingState is not null || scope.PricingBinding is not null)
                    throw Error("unsupported_numerical_policy",
                        $"Policy '{DeterministicBinary64.PolicyId}' does not support scoped coverage or binding state on instrument '{scope.Instrument.Id}'.");

                var scopedContext = unitContext.For(contract);
                evaluators[s] = scope.Instrument is IBinary64CompilableInstrument compilable
                    ? compilable.CompileBinary64(contract, scopedContext, baseMarket)
                    : throw Error("unsupported_numerical_policy",
                        $"Instrument '{scope.Instrument.GetType().Name}' ({scope.Instrument.Id}) is not supported under '{DeterministicBinary64.PolicyId}'. No silent fallback to exact rational valuation is permitted.");
            }

            // Build canonical BookTarget arrays in ValuationPortfolio's deterministic position order
            // (already sorted by Owner.Kind, Owner.Id, BindingId) and canonical book order
            // (sorted by BookId, Currency.Code ordinal).
            var bookBuckets = new Dictionary<(Guid BookId, ReferenceKey Currency), List<(int ScopeIndex, double Qty)>>();
            for (var p = 0; p < portfolio.Positions.Length; p++)
            {
                var pos = portfolio.Positions[p];
                var scopeIndex = portfolio.ScopeIndex(pos);
                var currency = declarations[scopeIndex].Currency;
                var key = (pos.BookId, currency);
                if (!bookBuckets.TryGetValue(key, out var list))
                    bookBuckets.Add(key, list = []);
                list.Add((scopeIndex, DeterministicBinary64.FromExact(pos.Quantity.Amount)));
            }
            var orderedTargets = bookBuckets
                .OrderBy(kv => kv.Key.BookId)
                .ThenBy(kv => kv.Key.Currency.Code, StringComparer.Ordinal)
                .Select(kv => new BookTarget(
                    kv.Key.BookId,
                    kv.Key.Currency,
                    kv.Value.Select(v => v.ScopeIndex).ToArray(),
                    kv.Value.Select(v => v.Qty).ToArray()))
                .ToArray();

            var perScopeBooks = new HashSet<int>[portfolio.Scopes.Length];
            for (var s = 0; s < perScopeBooks.Length; s++) perScopeBooks[s] = [];
            for (var b = 0; b < orderedTargets.Length; b++)
                foreach (var s in orderedTargets[b].ScopeIndices)
                    perScopeBooks[s].Add(b);
            var scopeToBooks = new int[portfolio.Scopes.Length][];
            for (var s = 0; s < scopeToBooks.Length; s++)
                scopeToBooks[s] = [.. perScopeBooks[s].Order()];

            // Compile lightweight inverted CSR node -> scope map for sparse shock dispatch.
            TryBuildNodeCsr(declarations, baseMarket, out var offsets, out var csrScopes);
            return new(evaluators, declarations, orderedTargets, scopeToBooks, offsets, csrScopes);
        }

        private static void TryBuildNodeCsr(
            ImmutableArray<UnitPricingContract> declarations,
            PreparedValuationEnvironment baseMarket,
            out int[]? offsets,
            out int[]? csrScopes)
        {
            offsets = null;
            csrScopes = null;
            var nodeCount = baseMarket.GraphNodeCount;
            if (nodeCount <= 0) return;
            var scopeCount = declarations.Length;
            var scopeNodes = new int[scopeCount][];
            var degrees = new int[nodeCount];
            var unique = new HashSet<int>();
            for (var s = 0; s < scopeCount; s++)
            {
                unique.Clear();
                foreach (var dep in declarations[s].Dependencies)
                {
                    if (!baseMarket.TryGetDependencyNode(dep, out var node) || (uint)node >= (uint)nodeCount) return;
                    unique.Add(node);
                }
                foreach (var vol in declarations[s].Volatility)
                {
                    if (vol.Transport is { Underlying: { } underlying })
                    {
                        if (!baseMarket.TryGetDependencyNode(underlying, out var uNode) || (uint)uNode >= (uint)nodeCount) return;
                        unique.Add(uNode);
                    }
                    else if (baseMarket.HasStickyMoneynessVolatility &&
                        vol.SourceKind != VolatilityInput.CurveTermStructureSource &&
                        vol.Transport?.CoordinateKind != SurfaceCoordinateKind.AtmForward)
                    {
                        return;
                    }
                }
                var arr = new int[unique.Count];
                var k = 0;
                foreach (var node in unique) { arr[k++] = node; degrees[node]++; }
                scopeNodes[s] = arr;
            }
            offsets = new int[nodeCount + 1];
            for (var n = 0; n < nodeCount; n++) offsets[n + 1] = offsets[n] + degrees[n];
            csrScopes = new int[offsets[nodeCount]];
            var cursor = new int[nodeCount];
            Array.Copy(offsets, cursor, nodeCount);
            for (var s = 0; s < scopeCount; s++)
                foreach (var node in scopeNodes[s])
                    csrScopes[cursor[node]++] = s;
        }

        internal double[] EvaluateAllUnits(PreparedValuationEnvironment market, int maxDegreeOfParallelism, CancellationToken ct)
        {
            var results = new double[evaluators.Length];
            DeterministicBinary64.RunParallelDeterministic(evaluators.Length, maxDegreeOfParallelism, ct, s =>
                results[s] = evaluators[s](market, ct));
            return results;
        }

        internal (double[] Units, int Calls, List<int> AffectedScopes) EvaluateAffectedUnits(
            PreparedValuationEnvironment scenarioMarket,
            PreparedValuationEnvironment baseMarket,
            double[] baseUnits,
            int maxDegreeOfParallelism,
            CancellationToken ct)
        {
            var candidateScopes = CollectAffectedScopes(scenarioMarket, baseMarket, ct);
            if (candidateScopes.Count == 0)
                return (baseUnits, 0, candidateScopes);

            var units = new double[baseUnits.Length];
            Array.Copy(baseUnits, units, baseUnits.Length);

            DeterministicBinary64.RunParallelDeterministic(candidateScopes.Count, maxDegreeOfParallelism, ct, i =>
            {
                var s = candidateScopes[i];
                units[s] = evaluators[s](scenarioMarket, ct);
            });
            return (units, candidateScopes.Count, candidateScopes);
        }

        private List<int> CollectAffectedScopes(
            PreparedValuationEnvironment scenarioMarket,
            PreparedValuationEnvironment baseMarket,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var affected = new List<int>();
            if (nodeScopeOffsets is not null && nodeScopes is not null &&
                scenarioMarket.CalculationAt == baseMarket.CalculationAt &&
                scenarioMarket.LifecycleAt == baseMarket.LifecycleAt)
            {
                var nodes = new List<int>();
                if (scenarioMarket.TryGetAffectedGraphNodes(baseMarket, nodes))
                {
                    var seen = new HashSet<int>();
                    foreach (var node in nodes)
                    {
                        ct.ThrowIfCancellationRequested();
                        var start = nodeScopeOffsets[node];
                        var end = nodeScopeOffsets[node + 1];
                        for (var i = start; i < end; i++)
                        {
                            var s = nodeScopes[i];
                            if (seen.Add(s)) affected.Add(s);
                        }
                    }
                    affected.Sort();
                    // Verify each candidate genuinely changed (same exact check as PVSparseBooks).
                    var confirmed = new List<int>(affected.Count);
                    foreach (var s in affected)
                    {
                        ct.ThrowIfCancellationRequested();
                        var c = contracts[s];
                        c.Time.Require(scenarioMarket.LifecycleAt, scenarioMarket.CalculationAt);
                        if (c.Volatility.Any(v => scenarioMarket.Volatility(v) != baseMarket.Volatility(v)) ||
                            !scenarioMarket.Unchanged(baseMarket, c.Dependencies, ct))
                            confirmed.Add(s);
                    }
                    return confirmed;
                }
            }

            for (var s = 0; s < evaluators.Length; s++)
            {
                ct.ThrowIfCancellationRequested();
                var c = contracts[s];
                c.Time.Require(scenarioMarket.LifecycleAt, scenarioMarket.CalculationAt);
                var changed = c.Time.Use != ValuationTimeDependency.TimeUse.Independent && scenarioMarket.CalculationAt != baseMarket.CalculationAt ||
                              c.Volatility.Any(v => scenarioMarket.Volatility(v) != baseMarket.Volatility(v)) ||
                              !scenarioMarket.Unchanged(baseMarket, c.Dependencies, ct);
                if (changed) affected.Add(s);
            }
            return affected;
        }

        internal (double[] Totals, int Applications) ReduceBooks(double[] unitValues, int maxDegreeOfParallelism, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var totals = new double[BookTargets.Length];
            var apps = 0;
            for (var b = 0; b < BookTargets.Length; b++)
            {
                ct.ThrowIfCancellationRequested();
                var target = BookTargets[b];
                var count = target.ScopeIndices.Length;
                apps += count;
                var contribs = new double[count];
                if (maxDegreeOfParallelism == 1 || count < 256)
                {
                    for (var i = 0; i < count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        contribs[i] = DeterministicBinary64.RequireFinite(unitValues[target.ScopeIndices[i]] * target.Quantities[i], "book position PV");
                    }
                }
                else
                {
                    DeterministicBinary64.RunParallelDeterministic(count, maxDegreeOfParallelism, ct, i =>
                        contribs[i] = DeterministicBinary64.RequireFinite(unitValues[target.ScopeIndices[i]] * target.Quantities[i], "book position PV"));
                }
                totals[b] = DeterministicBinary64.CanonicalSumParallel(contribs, maxDegreeOfParallelism, ct);
            }
            return (totals, apps);
        }
    }
}
