using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.CustomCurves;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Calculation;
using OpenEtrm.Shared.Numerics;
using OpenEtrm.Shared.Temporal;

internal static class CurvesAndGraphOptimizationChecks
{
    public static int Run()
    {
        var count = 0;
        void Check(string name, Action action)
        {
            action();
            count++;
            Console.WriteLine("PASS curves/graph opt: " + name);
        }

        Check("ManifestId streaming SHA-256 matches legacy JsonSerializer byte-for-byte across all expression kinds, Unicode/apostrophe escaping, and PointDate", CheckManifestIdByteParityAllExpressions);
        Check("ConnectedScenario.Id streaming SHA-256 matches legacy JsonSerializer byte-for-byte across base, shifts, clock, and all volatility shift modes", CheckScenarioIdByteParity);
        Check("CurveModel.Compile CurvePointKey, ConnectedIdentity, and StreamingSha256Json re-entrancy/exception cleanup match legacy JsonSerializer byte-for-byte", CheckCurvePointKeyAndIdentityByteParity);
        Check("ConnectedCurvePlan caches TargetIndex across ConnectedScenario.Base calls and preserves Prepare/EvaluateNode/ValidateNode refusals", CheckTargetIndexReuseAndValidationGuards);
        Check("100-node x 12-month synthetic FTR portfolio compile/prepare/risk matches closed-form oracle and Books/Holdings parity", CheckFtr100Node12MonthOracleAndParity);
        Check("multi-bump parallel vs sequential RiskEngine.CalculateExact is bit-for-bit identical across FTRs, options/vol bumps, nested layers, mid-run cancellation, mismatched-token OCE, and first-exception ordering", CheckParallelVsSequentialBitIdentityAndFailureOrdering);
        return count;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Equal<T>(T actual, T expected, string label) where T : notnull
    {
        if (!actual.Equals(expected))
            throw new Exception($"{label}: expected {expected}; got {actual}.");
    }

    private static void Reject(string code, Action action, string label)
    {
        try { action(); }
        catch (MarketDataException e) when (e.Code == code) { return; }
        throw new Exception($"{label}: expected MarketDataException({code}).");
    }

    private sealed class DictResolver(HashSet<CurveKey> visible, Dictionary<LogicalCurveKey, CurveKey>? logicals = null) : ICurveBindingResolver
    {
        public CurveKey Resolve(LogicalCurveKey key, ResolvedCalculationContext context) =>
            logicals is not null && logicals.TryGetValue(key, out var curve)
                ? curve
                : throw new MarketDataException("curve_binding", "Unmapped logical curve.");
        public void RequireVisible(CurveKey key, ResolvedCalculationContext context)
        {
            if (!visible.Contains(key)) throw new MarketDataException("definition_pin", "Invisible curve.");
        }
    }

    // Independent legacy reference oracle reproducing the pre-streaming anonymous-object + JsonSerializer.SerializeToUtf8Bytes ManifestId exactly.
    private static byte[] LegacyManifestJson(ConnectedCurvePlan plan, ImmutableArray<CurvePointKey> roots)
    {
        object Unit(PriceUnit unit) => new { unit.Currency, unit.Quantity, Multiplier = unit.Multiplier.ToString() };
        object Source(ConnectedSource source) => new
        {
            source.Request,
            source.Input,
            source.Sample,
            SeriesDefinition = source.Series,
            source.Observation.Key,
            source.Observation.Series,
            source.Observation.Source,
            source.Observation.Role,
            source.Observation.State,
            source.Observation.ObservedAt,
            Value = source.Observation.Value.ToString(),
            Quote = new
            {
                source.Quote.Key,
                source.Quote.Kind,
                source.Quote.Currency,
                source.Quote.Quantity,
                Multiplier = source.Quote.Multiplier.ToString(),
                TradingTick = source.Quote.TradingTick.ToString(),
                ClearingIncrement = source.Quote.ClearingIncrement.ToString(),
                Minimum = source.Quote.Minimum.ToString(),
                Maximum = source.Quote.Maximum.ToString()
            }
        };
        object Reference(ConnectedCurveReference reference) => reference switch
        {
            ExactCurveReference exact => new { Kind = "exact", exact.Curve },
            LogicalCurveReference logical => new { Kind = "logical", logical.Curve },
            _ => throw new InvalidOperationException()
        };
        object PointReference(CurvePointReference point) => new { Curve = Reference(point.Curve), point.PointId };
        object Terms(ImmutableArray<ConnectedWeightedTerm> terms) => terms.Select(t => new { Point = PointReference(t.Point), Weight = t.Weight!.Value.ToString() }).ToArray();
        object Expression(ConnectedCurveExpression expression) => expression switch
        {
            ConnectedSource source => Source(source),
            ConnectedBuiltCurve built => ConnectedIdentity.Evidence(built),
            ConnectedRecipeProjection projection => new
            {
                Value = PointReference(projection.Value),
                projection.Position,
                projection.Declaration.ManifestId,
                projection.Declaration.Identity,
                Declaration = projection.Declaration.PlanEvidence
            },
            ConnectedWeightedSum sum => new { Terms = Terms(sum.Terms) },
            ConnectedWeightedMean mean => new { Terms = Terms(mean.Terms) },
            ConnectedMean mean => new { Points = mean.Points.Select(PointReference).ToArray(), mean.Convention },
            ConnectedRollingMean rolling => new { Source = Reference(rolling.Source), rolling.Universe, rolling.Mode, rolling.First, rolling.Count, rolling.DeliveryDate, rolling.Convention },
            ConnectedScheduledMean scheduled => new
            {
                Schedule = new
                {
                    scheduled.Schedule.CatalogId,
                    scheduled.Schedule.ScheduleId,
                    scheduled.Schedule.Version,
                    scheduled.Schedule.Engine,
                    scheduled.Schedule.KnownFrom,
                    scheduled.Schedule.Context,
                    Dates = new { scheduled.Schedule.Dates.From, scheduled.Schedule.Dates.To, Values = scheduled.Schedule.Dates.Dates.ToArray() }
                },
                Points = scheduled.Points.OrderBy(p => p.Date).Select(p => new { p.Date, Point = PointReference(p.Point) }).ToArray(),
                scheduled.Convention
            },
            _ => throw new InvalidOperationException()
        };
        object PointEvidence(ConnectedCurvePoint p)
        {
            var original = new
            {
                p.Key,
                p.DeliveryFrom,
                p.DeliveryTo,
                Unit = Unit(p.Unit),
                p.Contract,
                Operator = p.Expression.GetType().Name,
                Declaration = Expression(p.Expression),
                Node = plan.IndexOf(p.Key)
            };
            if (p.PointDate is null) return original;
            var node = JsonSerializer.SerializeToNode(original)!.AsObject();
            if (p.PointDate is { } date) node["PointDate"] = JsonSerializer.SerializeToNode(date);
            return node;
        }
        var one = ExactDecimal.Parse("1");
        var orderedPoints = plan.Points.Values
            .OrderBy(p => p.Key.Curve.Revision.CatalogId).ThenBy(p => p.Key.Curve.Revision.RevisionId)
            .ThenBy(p => p.Key.Curve.Code, StringComparer.Ordinal).ThenBy(p => p.Key.PointId).ToArray();
        // Reconstruct node table from plan via reflection-free graph structure? No: use plan's exact compiled nodes!
        var nodesByIndex = new object[plan.DependencyPlan.NodeCount];
        foreach (var p in orderedPoints)
        {
            var idx = plan.IndexOf(p.Key);
            if (nodesByIndex[idx] is not null) continue;
            var deps = plan.DependencyPlan.Dependencies(idx);
            // Match exact node weights/divisor for each expression kind
            ConnectedSource? src = p.Expression as ConnectedSource;
            ImmutableArray<int> rawDeps;
            ImmutableArray<ExactDecimal> weights;
            ExactDecimal divisor;
            switch (p.Expression)
            {
                case ConnectedSource:
                    rawDeps = []; weights = []; divisor = one; break;
                case ConnectedBuiltCurve built:
                    CurvePointKey ResolveRef(CurvePointReference r) => new(((ExactCurveReference)r.Curve).Curve, r.PointId);
                    rawDeps = [plan.IndexOf(ResolveRef(built.Base)), plan.IndexOf(ResolveRef(built.Spread))];
                    weights = [one, one]; divisor = one; break;
                case ConnectedRecipeProjection proj:
                    rawDeps = [plan.IndexOf(new(((ExactCurveReference)proj.Value.Curve).Curve, proj.Value.PointId))];
                    weights = [one]; divisor = one; break;
                case ConnectedWeightedSum sum:
                    rawDeps = [.. sum.Terms.Select(t => ResolveNode(plan, t.Point))];
                    weights = [.. sum.Terms.Select(t => t.Weight!.Value)]; divisor = one; break;
                case ConnectedWeightedMean wmean:
                    rawDeps = [.. wmean.Terms.Select(t => ResolveNode(plan, t.Point))];
                    weights = [.. wmean.Terms.Select(t => t.Weight!.Value)];
                    divisor = weights.Aggregate(default(ExactDecimal), (a, b) => a + b); break;
                case ConnectedMean mean:
                    rawDeps = [.. mean.Points.Select(pt => ResolveNode(plan, pt))];
                    weights = [.. Enumerable.Repeat(one, rawDeps.Length)];
                    divisor = ExactDecimal.Parse(rawDeps.Length.ToString(CultureInfo.InvariantCulture)); break;
                case ConnectedRollingMean rolling:
                    var sel = RecipeEngine.ResolveContracts([.. rolling.Universe.Select(u => u.Contract)], rolling.Mode, rolling.First, rolling.Count, plan.Context.ValuationAt, rolling.DeliveryDate);
                    var map = rolling.Universe.ToDictionary(u => u.Contract.Contract.Key);
                    var curve = ResolveCurve(plan, rolling.Source);
                    rawDeps = [.. sel.Select(c => plan.IndexOf(new(curve, map[c.Contract.Key].PointId)))];
                    weights = [.. Enumerable.Repeat(one, rawDeps.Length)];
                    divisor = ExactDecimal.Parse(rawDeps.Length.ToString(CultureInfo.InvariantCulture)); break;
                case ConnectedScheduledMean sched:
                    var dated = sched.Points.ToDictionary(pt => pt.Date);
                    rawDeps = [.. sched.Schedule.Dates.Dates.Select(d => ResolveNode(plan, dated[d].Point))];
                    weights = [.. Enumerable.Repeat(one, rawDeps.Length)];
                    divisor = ExactDecimal.Parse(rawDeps.Length.ToString(CultureInfo.InvariantCulture)); break;
                default:
                    throw new InvalidOperationException();
            }
            nodesByIndex[idx] = new
            {
                Source = src is not null ? Source(src) : null,
                Dependencies = rawDeps,
                Weights = weights.Select(w => w.ToString()).ToArray(),
                Divisor = divisor.ToString()
            };
        }
        var evidence = new
        {
            plan.NumericalPolicy,
            plan.Context,
            Roots = roots.OrderBy(p => p.Curve.Revision.CatalogId).ThenBy(p => p.Curve.Revision.RevisionId)
                .ThenBy(p => p.Curve.Code, StringComparer.Ordinal).ThenBy(p => p.PointId).ToArray(),
            Points = orderedPoints.Select(PointEvidence).ToArray(),
            Nodes = nodesByIndex
        };
        return JsonSerializer.SerializeToUtf8Bytes(evidence);
    }

    private static CurveKey ResolveCurve(ConnectedCurvePlan plan, ConnectedCurveReference reference) => reference switch
    {
        ExactCurveReference exact => exact.Curve,
        LogicalCurveReference logical => plan.Points.Keys.Select(k => k.Curve).First(c => c.Revision.CatalogId == logical.Curve.CatalogId && c.Code == logical.Curve.Code),
        _ => throw new InvalidOperationException()
    };

    private static int ResolveNode(ConnectedCurvePlan plan, CurvePointReference reference) =>
        plan.IndexOf(new(ResolveCurve(plan, reference.Curve), reference.PointId));

    private static string LegacyBaseScenarioId(ConnectedCurvePlan plan, string? volatilityDynamics)
    {
        var dynamics = VolSurfaceDynamics.ValidateOptional(volatilityDynamics);
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            dynamics == VolSurfaceDynamics.StickyMoneynessModel
                ? (object)new { version = "valuation_input_scenario_v2", plan = plan.ManifestId, context = plan.Context, policy = ConnectedCurves.NumericalPolicy, volatilityDynamics = dynamics }
                : new { version = "valuation_input_scenario_v2", plan = plan.ManifestId, context = plan.Context, policy = ConnectedCurves.NumericalPolicy })));
    }

    private static string LegacyLayerScenarioId(string parentId, ClockChange? clock, ImmutableArray<VolatilityShift> vol, ImmutableArray<ResolvedCurveShift> ordered)
    {
        static object DigestVol(VolatilityShift v)
        {
            if (v.BucketMonth is { } bm)
                return new { v.InputId, size = v.Size.ToString(), v.Convention, v.ParallelSurface, bucketMonth = bm.ToString("yyyy-MM", CultureInfo.InvariantCulture) };
            if (v.Slice is null && v.ModelParameter is null)
                return v.ParallelSurface
                    ? new { v.InputId, size = v.Size.ToString(), v.Convention, v.ParallelSurface }
                    : new { v.InputId, size = v.Size.ToString(), v.Convention };
            var normSlice = v.Slice is null ? null : new SurfaceSliceKey(v.Slice.ExpiryAt.ToUniversalTime(), v.Slice.UnderlyingCode);
            if (normSlice is not null && v.ModelParameter is not null)
                return new { v.InputId, size = v.Size.ToString(), v.Convention, v.ParallelSurface, slice = normSlice, modelParameter = v.ModelParameter };
            if (normSlice is not null)
                return new { v.InputId, size = v.Size.ToString(), v.Convention, v.ParallelSurface, slice = normSlice };
            return new { v.InputId, size = v.Size.ToString(), v.Convention, v.ParallelSurface, modelParameter = v.ModelParameter };
        }
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = "valuation_input_scenario_v2",
            parent = parentId,
            clock,
            volatility = vol.Select(DigestVol),
            prices = ordered.Select(s => new
            {
                s.Coordinate,
                s.Point,
                size = s.Size.ToString(),
                currency = s.Unit.Currency,
                quantity = s.Unit.Quantity,
                multiplier = s.Unit.Multiplier.ToString(),
                s.Input,
                s.Observation
            })
        })));
    }

    private static void CheckManifestIdByteParityAllExpressions()
    {
        // Use Fixture (includes CurveRule.Add, CurveRule.ScaleAdd with numeric series multiplier, futures & forwards)
        // plus custom curves covering ALL 8 expression kinds, PointDate != null, special chars <&+>, fractional ticks, LogicalCurveReference, DeliveryInterval, and FreezeObservation!
        var f = new Fixture();
        var model = f.Model();
        var current = f.Snapshot();
        var fractionalAt = new DateTimeOffset(2040, 12, 18, 13, 45, 30, TimeSpan.Zero).AddTicks(1234560);
        var snapFrac = current with
        {
            ValuationAt = fractionalAt,
            MarketCutoff = fractionalAt,
            Selections = [.. current.Selections.Select(s => s with { Observation = s.Observation with { ObservedAt = fractionalAt } })]
        };
        var ctx = new ResolvedCalculationContext(Guid.Parse("11111111-2222-3333-4444-555555555555"), "manifest-parity+check<1>&2", fractionalAt, fractionalAt, fractionalAt, fractionalAt);

        // 1. Native CurveModel.Compile with Add + ScaleAdd (numeric MultiplierInput) + Direct sources + FreezeObservation
        var reqLocal = new CurveRequest(f.C("local_power"), f.K(5));
        var reqHub = new CurveRequest(f.C("hub_power"), f.K(4));
        var reqFut = new CurveRequest(f.C("future"), f.K(1));
        var exported = model.Compile(snapFrac, [reqLocal, reqHub], false, ctx);
        var exportedFrozen = model.Compile(snapFrac, [reqFut], false, ctx, freezeObservation: true);
        var mergedNative = ConnectedCurves.MergeDefinitions(exported.Definitions.Concat(exportedFrozen.Definitions));

        // 2. Also build a ScaleAdd with constant multiplier (MultiplierInput == null) + special-char/Unicode/apostrophe curve code + DeliveryInterval source!
        var rev = f.Revision;
        var refRev = f.Reference;
        var specialCurve = new CurveKey(rev, "HUB+A&B<1>\"Q\"'€é\U0001F4A1");
        var intFrom = new DateOnly(2041, 2, 1);
        var intTo = new DateOnly(2041, 2, 2);
        var intStart = new DateTimeOffset(2041, 2, 1, 6, 0, 0, TimeSpan.Zero);
        var intEnd = new DateTimeOffset(2041, 2, 1, 7, 0, 0, TimeSpan.Zero);
        var intContract = new MarketContract(new(rev, Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001")),
            ContractKind.Forward, intFrom, intTo, intEnd, null, new DeliveryInterval(intStart, intEnd, intFrom, 0, 0, 1));
        var intSeriesKey = new SeriesKey(rev, Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001"));
        var powerOutQuote = f.Quotes.Single(q => q.Key == f.R("power_out"));
        var powerUnit = PriceUnit.FromQuote(powerOutQuote);
        var intObs = new MarketObservation(new(rev.CatalogId, Guid.Parse("cccccccc-0000-0000-0000-000000000001")),
            intSeriesKey, f.R("source"), ObservationRole.TraderMark, PublicationState.Final, fractionalAt, ExactDecimal.Parse("55.25"));
        var intSeries = new MarketSeries(intSeriesKey, intContract.Key, powerOutQuote.Key, null);
        var intSource = new ConnectedSource(new(specialCurve, intContract.Key), new(intSeriesKey, InputUse.Variable), intObs, powerOutQuote, intSeries); // Sample == null!
        var intPointKey = new CurvePointKey(specialCurve, Guid.Parse("dddddddd-0000-0000-0000-000000000001"));
        var intPoint = new ConnectedCurvePoint(intPointKey, intFrom, intTo, powerUnit, intSource, intContract);

        // Two extra direct sources for rolling mean (increasing delivery & expiry) + scheduled mean
        var rollCurve = new CurveKey(rev, "roll_src");
        var rc1 = new MarketContract(new(rev, Guid.Parse("aaaaaaaa-0000-0000-0000-000000000011")), ContractKind.Forward, new(2041, 3, 1), new(2041, 4, 1), new(2041, 3, 25, 0, 0, 0, TimeSpan.Zero), null);
        var rc2 = new MarketContract(new(rev, Guid.Parse("aaaaaaaa-0000-0000-0000-000000000012")), ContractKind.Forward, new(2041, 4, 1), new(2041, 5, 1), new(2041, 4, 25, 0, 0, 0, TimeSpan.Zero), null);
        var rs1Key = new SeriesKey(rev, Guid.Parse("bbbbbbbb-0000-0000-0000-000000000011"));
        var rs2Key = new SeriesKey(rev, Guid.Parse("bbbbbbbb-0000-0000-0000-000000000012"));
        var rp1Key = new CurvePointKey(rollCurve, Guid.Parse("dddddddd-0000-0000-0000-000000000011"));
        var rp2Key = new CurvePointKey(rollCurve, Guid.Parse("dddddddd-0000-0000-0000-000000000012"));
        var rp1 = new ConnectedCurvePoint(rp1Key, rc1.DeliveryFrom, rc1.DeliveryTo, powerUnit,
            new ConnectedSource(new(rollCurve, rc1.Key), new(rs1Key, InputUse.Variable),
                new(new(rev.CatalogId, Guid.Parse("cccccccc-0000-0000-0000-000000000011")), rs1Key, f.R("source"), ObservationRole.TraderMark, PublicationState.Final, fractionalAt, ExactDecimal.Parse("41.5")),
                powerOutQuote, new(rs1Key, rc1.Key, powerOutQuote.Key, null)), rc1);
        var rp2 = new ConnectedCurvePoint(rp2Key, rc2.DeliveryFrom, rc2.DeliveryTo, powerUnit,
            new ConnectedSource(new(rollCurve, rc2.Key), new(rs2Key, InputUse.Variable),
                new(new(rev.CatalogId, Guid.Parse("cccccccc-0000-0000-0000-000000000012")), rs2Key, f.R("source"), ObservationRole.TraderMark, PublicationState.Final, fractionalAt, ExactDecimal.Parse("43.75")),
                powerOutQuote, new(rs2Key, rc2.Key, powerOutQuote.Key, null)), rc2);

        // Derived expressions curve covering WeightedSum, WeightedMean, Mean, RollingMean, ScheduledMean, AND PointDate != null!
        var derivedCurve = new CurveKey(rev, "derived_all");
        var logicalRoll = new LogicalCurveKey(rev.CatalogId, "roll_src");
        var logicalRef = new LogicalCurveReference(logicalRoll);

        var pWsumKey = new CurvePointKey(derivedCurve, Guid.Parse("eeeeeeee-0000-0000-0000-000000000001"));
        var pWsum = new ConnectedCurvePoint(pWsumKey, new(2041, 3, 1), new(2041, 4, 1), powerUnit,
            new ConnectedWeightedSum([
                new(CurvePointReference.Exact(exported.Points[(reqLocal, InputUse.Variable)]), ExactDecimal.Parse("0.6")),
                new(new CurvePointReference(logicalRef, rp1Key.PointId), ExactDecimal.Parse("-0.4"))
            ]));

        var pWmeanKey = new CurvePointKey(derivedCurve, Guid.Parse("eeeeeeee-0000-0000-0000-000000000002"));
        var pWmean = new ConnectedCurvePoint(pWmeanKey, default, default, powerUnit,
            new ConnectedWeightedMean([
                new(CurvePointReference.Exact(exported.Points[(reqHub, InputUse.Variable)]), ExactDecimal.Parse("3")),
                new(CurvePointReference.Exact(intPointKey), ExactDecimal.Parse("1"))
            ]))
        { PointDate = new DateOnly(2041, 2, 15) }; // Exercises PointDate != null!

        var pMeanKey = new CurvePointKey(derivedCurve, Guid.Parse("eeeeeeee-0000-0000-0000-000000000003"));
        var pMean = new ConnectedCurvePoint(pMeanKey, new(2041, 3, 1), new(2041, 5, 1), powerUnit,
            new ConnectedMean([CurvePointReference.Exact(rp1Key), CurvePointReference.Exact(rp2Key)], ConnectedCurves.UniformMean));

        var pRollKey = new CurvePointKey(derivedCurve, Guid.Parse("eeeeeeee-0000-0000-0000-000000000004"));
        var pRoll = new ConnectedCurvePoint(pRollKey, new(2041, 3, 1), new(2041, 5, 1), powerUnit,
            new ConnectedRollingMean(logicalRef, [
                new(new RecipeContract(rc1, fractionalAt.AddDays(-10)), rp1Key.PointId),
                new(new RecipeContract(rc2, fractionalAt.AddDays(-10)), rp2Key.PointId)
            ], "positions", 1, 2, new(2041, 3, 1), ConnectedCurves.UniformMean));

        var schedDates = DateSet.Create(new(2041, 3, 1), new(2041, 3, 5), [new(2041, 3, 1), new(2041, 3, 3)]);
        var sched = new ResolvedCurveSchedule(rev.CatalogId, Guid.Parse("ffffffff-0000-0000-0000-000000000001"), 2,
            ConnectedCurves.ManagedDateSet, fractionalAt.AddDays(-1), ctx, schedDates);
        var pSchedKey = new CurvePointKey(derivedCurve, Guid.Parse("eeeeeeee-0000-0000-0000-000000000005"));
        // Intentionally provide ScheduledMean.Points out of date order to verify sorting parity!
        var pSched = new ConnectedCurvePoint(pSchedKey, new(2041, 3, 1), new(2041, 3, 5), powerUnit,
            new ConnectedScheduledMean(sched, [
                new(new(2041, 3, 3), CurvePointReference.Exact(rp2Key)),
                new(new(2041, 3, 1), CurvePointReference.Exact(rp1Key))
            ], ConnectedCurves.UniformMean));

        // 3. ConnectedRecipeProjection via real RecipeEngine.Connect
        RecipeNode RNode(string id, string kind, (string, string)[]? parameters = null, (string, string)[]? ports = null) => new(id, kind,
            (parameters ?? []).ToImmutableDictionary(p => p.Item1, p => p.Item2),
            (ports ?? []).ToImmutableDictionary(p => p.Item1, p => p.Item2));
        var recScheduleId = Guid.Parse("99999999-0000-0000-0000-000000000055");
        var recDef = new RecipeDefinition("rec_parity", "Synthetic '€é\U0001F4A1' recipe parity", [
            RNode("source", "source", [("curve", "local_power")]),
            RNode("select", "select", [("mode", "positions"), ("first", "1"), ("count", "1"), ("binding", "each_sample")], [("source", "source")]),
            RNode("dates", "dates", [("mode", "schedule"), ("schedule", recScheduleId.ToString("D") + ":1"), ("first", "2"), ("count", "1")]),
            RNode("sample", "sample", ports: [("selection", "select"), ("dates", "dates")]),
            RNode("out", "output", ports: [("values", "sample")])
        ], "out");
        var recDate = DateOnly.FromDateTime(fractionalAt.UtcDateTime);
        var recInputs = new RecipeInputs(recDate, fractionalAt,
            ImmutableDictionary<string, RecipeSource>.Empty.Add("source", new(reqLocal.Curve, powerUnit,
                [new(f.Contracts.Single(c => c.Key == reqLocal.Contract), fractionalAt.AddYears(-1))])),
            ImmutableDictionary<string, ImmutableArray<DateOnly>>.Empty.Add("dates", [recDate]));
        var recIdentity = new ConnectedRecipeIdentity(rev.CatalogId, Guid.Parse("99999999-0000-0000-0000-000000000001"), 1, RecipeEngine.Version);
        var recOccurrences = Enumerable.Range(0, 3).Select(i => recDate.AddMonths(i - 2))
            .Select(d => new MonthlyOccurrence(new(d.Year, d.Month, 1), d, d)).ToImmutableArray();
        var recSchedPin = new ConnectedRecipeSchedulePin("dates", recIdentity.CatalogId, recScheduleId, 1, "date_schedule_v1",
            ctx.KnownAt.AddDays(-1), 1, "absolute_index", 0, 2, 1, recOccurrences, null);
        var recGraph = RecipeEngine.Connect(recDef, recInputs, recIdentity,
            [new ConnectedRecipeSample(reqLocal.Curve, recDate, reqLocal.Contract, model, snapFrac, false)], ctx,
            references: new([], [recSchedPin]));
        // Also wrap ConnectedRecipeProjection with PointDate != null to verify RecipeProjection + PointDate + Unicode escaping parity!
        var recOutKey = recGraph.Outputs.Single().Point;
        var recOutProj = (ConnectedRecipeProjection)recGraph.Definitions.SelectMany(d => d.Points).Single(p => p.Key == recOutKey).Expression;
        var recDatedKey = new CurvePointKey(recGraph.Curve, Guid.Parse("99999999-0000-0000-0000-000000000002"));
        var recDatedPoint = new ConnectedCurvePoint(recDatedKey, default, default, powerUnit, recOutProj)
        { PointDate = new DateOnly(2041, 4, 15) };

        // 4. Constant-multiplier ScaleAdd (MultiplierInput == null) built curve
        var constSpec = new ValueSpecification(f.R("const_mult"), NumericKind.Dimensionless, null, null, ExactDecimal.Parse("0"), ExactDecimal.Parse("100"));
        var constBuiltCurve = new CurveKey(rev, "const_scale_add");
        var constBuiltKey = new CurvePointKey(constBuiltCurve, Guid.Parse("eeeeeeee-0000-0000-0000-000000000099"));
        var constSample = new ConnectedSourceSample(snapFrac.Id, fractionalAt, fractionalAt, snapFrac.SelectionPolicy, InputUse.Variable, false);
        var constBuiltPoint = new ConnectedCurvePoint(constBuiltKey, rc1.DeliveryFrom, rc1.DeliveryTo, powerUnit,
            new ConnectedBuiltCurve(CurveRule.ScaleAdd, CurvePointReference.Exact(rp1Key), CurvePointReference.Exact(rp2Key),
                new NumericValue(ExactDecimal.Parse("2.5"), constSpec), null, powerOutQuote, constSample, CurveModel.NumericalPolicy));

        var pSchedDatedKey = new CurvePointKey(derivedCurve, Guid.Parse("eeeeeeee-0000-0000-0000-000000000006"));
        var pSchedDated = new ConnectedCurvePoint(pSchedDatedKey, default, default, powerUnit,
            new ConnectedScheduledMean(sched, [
                new(new(2041, 3, 3), CurvePointReference.Exact(rp2Key)),
                new(new(2041, 3, 1), CurvePointReference.Exact(rp1Key))
            ], ConnectedCurves.UniformMean))
        { PointDate = new DateOnly(2041, 3, 10) };

        var allDefs = ConnectedCurves.MergeDefinitions(
            mergedNative
            .Concat(recGraph.Definitions)
            .Concat([
                new ConnectedCurveDefinition(recGraph.Curve, [recDatedPoint]),
                new ConnectedCurveDefinition(specialCurve, [intPoint]),
                new ConnectedCurveDefinition(rollCurve, [rp1, rp2]),
                new ConnectedCurveDefinition(constBuiltCurve, [constBuiltPoint]),
                new ConnectedCurveDefinition(derivedCurve, [pWsum, pWmean, pMean, pRoll, pSched, pSchedDated])
            ]));

        var roots = ImmutableArray.Create(
            pWsumKey, pWmeanKey, pMeanKey, pRollKey, pSchedKey, pSchedDatedKey, constBuiltKey,
            exportedFrozen.Points[(reqFut, InputUse.Variable)],
            recOutKey, recDatedKey);

        var visible = allDefs.Select(d => d.Key).ToHashSet();
        var resolver = new DictResolver(visible, new Dictionary<LogicalCurveKey, CurveKey> { [logicalRoll] = rollCurve });
        var plan = ConnectedCurves.Compile(allDefs, roots, ctx, resolver);

        var expectedJson = LegacyManifestJson(plan, roots);
        var expectedManifest = Convert.ToHexStringLower(SHA256.HashData(expectedJson));
        if (plan.ManifestId != expectedManifest)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
                ConnectedCurvePlan.WriteManifest(w, plan, ConnectedCurvePlan.SortRoots(roots));
            var actualJson = ms.ToArray();
            var expStr = System.Text.Encoding.UTF8.GetString(expectedJson);
            var actStr = System.Text.Encoding.UTF8.GetString(actualJson);
            int diff = 0;
            while (diff < expStr.Length && diff < actStr.Length && expStr[diff] == actStr[diff]) diff++;
            int lo = Math.Max(0, diff - 80);
            throw new Exception($"Manifest JSON mismatch at char {diff} (exp len={expStr.Length}, act len={actStr.Length}):\nEXP: {expStr.Substring(lo, Math.Min(200, expStr.Length - lo))}\nACT: {actStr.Substring(lo, Math.Min(200, actStr.Length - lo))}");
        }
        Equal(plan.ManifestId, expectedManifest, "ManifestId across all 8 expression kinds + PointDate + special chars + fractional ticks");
    }

    private static void CheckScenarioIdByteParity()
    {
        var f = new Fixture();
        var model = f.Model();
        var snapshot = f.Snapshot();
        var ctx = new ResolvedCalculationContext(Guid.Parse("12121212-3434-5656-7878-909090909090"), "scen-parity", snapshot.ValuationAt, snapshot.ValuationAt, snapshot.ValuationAt, snapshot.MarketCutoff);
        var reqLocal = new CurveRequest(f.C("local_power"), f.K(5));
        var exported = model.Compile(snapshot, [reqLocal], false, ctx);
        var root = exported.Points[(reqLocal, InputUse.Variable)];
        var plan = ConnectedCurves.Compile(exported.Definitions, [root], ctx, new DictResolver(exported.Definitions.Select(d => d.Key).ToHashSet()));

        // Base scenarios: null, sticky_strike_v1 (must match null byte-for-byte!), sticky_moneyness_model_v1
        var baseNull = ConnectedScenario.Base(plan);
        var baseStrike = ConnectedScenario.Base(plan, volatilityDynamics: VolSurfaceDynamics.StickyStrike);
        var baseSticky = ConnectedScenario.Base(plan, volatilityDynamics: VolSurfaceDynamics.StickyMoneynessModel);

        Equal(baseNull.Id, LegacyBaseScenarioId(plan, null), "base null scenario Id");
        Equal(baseStrike.Id, LegacyBaseScenarioId(plan, VolSurfaceDynamics.StickyStrike), "base sticky_strike_v1 scenario Id");
        Equal(baseNull.Id, baseStrike.Id, "pre-0473 null vs sticky_strike_v1 invariance");
        Equal(baseSticky.Id, LegacyBaseScenarioId(plan, VolSurfaceDynamics.StickyMoneynessModel), "base sticky_moneyness_model_v1 scenario Id");
        Require(baseNull.Id != baseSticky.Id, "sticky_moneyness_model_v1 must alter base scenario Id");

        // Curve shifts: single MarketQuote, multi-curve MarketQuote, ComputedOutput (Input == null, Observation == null)
        var gasQuote = f.Quotes.Single(q => q.Key == f.R("gas_out"));
        var gasBasisQuote = f.Quotes.Single(q => q.Key == f.R("gas_basis"));
        var powerQuote = f.Quotes.Single(q => q.Key == f.R("power_out"));
        var shift1 = new CurveShift(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(f.C("future"), f.K(1)), PriceUnit.FromQuote(gasQuote), ExactDecimal.Parse("0.25"), CurveShift.ParentAdditive);
        var shift2 = new CurveShift(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(f.C("bridge_basis"), f.K(2)), PriceUnit.FromQuote(gasBasisQuote), ExactDecimal.Parse("-0.05"), CurveShift.ParentAdditive);
        var shiftOut = new CurveShift(CurveShockCoordinate.ComputedOutput, new ParallelCurveTarget(f.C("local_power")), PriceUnit.FromQuote(powerQuote), ExactDecimal.Parse("1.5"), CurveShift.ParentAdditive);

        var s1 = baseNull.WithShifts([shift1]);
        Equal(s1.Id, LegacyLayerScenarioId(baseNull.Id, null, [], s1.Shifts), "single MarketQuote shift scenario Id");
        var sMulti = baseNull.WithShifts([shift2, shift1]);
        Equal(sMulti.Id, LegacyLayerScenarioId(baseNull.Id, null, [], sMulti.Shifts), "multi MarketQuote shift scenario Id");
        var sOut = baseNull.WithShifts([shiftOut]);
        Equal(sOut.Id, LegacyLayerScenarioId(baseNull.Id, null, [], sOut.Shifts), "ComputedOutput shift scenario Id");

        // Clock shifts: plain ClockChange (Calendar == null) AND CalendarClockRoll (Calendar != null)
        var plainClock = new ClockChange(snapshot.ValuationAt.AddDays(1), ClockChange.FrozenInputs);
        var sClock = baseNull.WithClock(plainClock);
        Equal(sClock.Id, LegacyLayerScenarioId(baseNull.Id, plainClock, [], []), "plain ClockChange scenario Id");

        var powerClock = PowerClock.Capture(TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));
        var calClock = ClockChange.NextCalendarDay(snapshot.ValuationAt, powerClock);
        var sCalClock = baseNull.WithClock(calClock);
        Equal(sCalClock.Id, LegacyLayerScenarioId(baseNull.Id, calClock, [], []), "CalendarClockRoll ClockChange scenario Id");

        // All VolatilityShift modes (direct pre-0470, parallel abs, parallel rel, slice with non-UTC offset, model param, slice+model param, bucket month, combined unsorted!)
        var surfId = Guid.Parse("77777777-1111-2222-3333-444444444444");
        var directId = Guid.Parse("88888888-1111-2222-3333-444444444444");
        var nonUtcSlice = new SurfaceSliceKey(new DateTimeOffset(2041, 6, 15, 14, 0, 0, TimeSpan.FromHours(-4)), "ng_n41+'€é\U0001F4A1'");

        VolatilityShift[] volCases =
        [
            new(directId, ExactDecimal.Parse("0.01"), VolatilityShift.ParentAdditive),
            new(surfId, ExactDecimal.Parse("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true },
            new(surfId, ExactDecimal.Parse("0.05"), VolatilityShift.ParentMultiplicative) { ParallelSurface = true },
            new(surfId, ExactDecimal.Parse("0.015"), VolatilityShift.ParentAdditive) { ParallelSurface = true, Slice = nonUtcSlice },
            new(surfId, ExactDecimal.Parse("0.02"), VolatilityShift.ModelParameterAdditive) { ParallelSurface = true, ModelParameter = "b" },
            new(surfId, ExactDecimal.Parse("-0.03"), VolatilityShift.ModelParameterAdditive) { ParallelSurface = true, Slice = nonUtcSlice, ModelParameter = "c" },
            new(surfId, ExactDecimal.Parse("0.025"), VolatilityShift.ParentAdditive) { ParallelSurface = true, BucketMonth = new DateOnly(2041, 3, 1) }
        ];
        foreach (var v in volCases)
        {
            var sv = baseNull.WithLayer([], null, [v]);
            Equal(sv.Id, LegacyLayerScenarioId(baseNull.Id, null, sv.VolatilityShifts, []), $"vol shift {v.Convention}/{v.ParallelSurface}/{v.Slice is not null}/{v.ModelParameter}/{v.BucketMonth}");
        }

        // Combined curve + calendar clock + multiple unsorted volatility shifts on a child layer
        var combined = s1.WithLayer([shift2, shiftOut], calClock, [volCases[6], volCases[5], volCases[0], volCases[4]]);
        Equal(combined.Id, LegacyLayerScenarioId(s1.Id, calClock, combined.VolatilityShifts, combined.Shifts), "combined unsorted multi-axis layer scenario Id");

        // Allocation budget check: single-shift WithShifts (streaming Scenario.Id + compact sparse GraphSession.WithOffset)
        var warm = baseNull.WithShifts([shift1]);
        _ = warm.Price(root);
        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var measured = baseNull.WithShifts([shift1]);
        var allocAfter = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        Equal(measured.Id, warm.Id, "repeated single-shift scenario Id");
        Require(allocAfter < 4_000, $"Single-shift WithShifts allocated {allocAfter} bytes (expected < 4000 with streaming SHA-256 + compact sparse GraphSession).");
    }

    private static void CheckCurvePointKeyAndIdentityByteParity()
    {
        var f = new Fixture();
        var rev = f.Revision;
        var specialCode = "HUB+X&Y<2>'€é\U0001F4A1";
        var curveWithSpecial = f.Direct(specialCode, f.K(5), f.R("power_out"), SettlementKind.Index);
        var model = f.Model(curves: f.Curves.Add(curveWithSpecial));
        var fractionalAt = new DateTimeOffset(2040, 12, 18, 12, 34, 56, TimeSpan.Zero).AddTicks(7654320);
        var baseSnap = f.Snapshot();
        var extraSel = f.Select(5, QuoteKind.Outright, "power_out", "29.1");
        var snap = baseSnap with
        {
            ValuationAt = fractionalAt,
            MarketCutoff = fractionalAt,
            Selections = [.. baseSnap.Selections.Add(extraSel).Select(s => s with { Observation = s.Observation with { ObservedAt = fractionalAt } })]
        };
        var ctx = new ResolvedCalculationContext(Guid.NewGuid(), "point-id-parity", fractionalAt, fractionalAt, fractionalAt, fractionalAt);

        var reqs = ImmutableArray.Create(
            new CurveRequest(f.C("local_power"), f.K(5)),
            new CurveRequest(f.C(specialCode), f.K(5)));
        var liveExport = model.Compile(snap, reqs, false, ctx);
        var frozenObsExport = model.Compile(snap, [new(f.C("future"), f.K(1))], false, ctx, freezeObservation: true);
        var histAt = fractionalAt.AddDays(-1);
        var histSnap = snap with
        {
            ValuationAt = histAt,
            MarketCutoff = histAt,
            Selections = [.. snap.Selections.Select(s => s with { Observation = s.Observation with { ObservedAt = histAt } })]
        };
        var histExport = model.Compile(histSnap, reqs, true, ctx);

        void VerifyExport(ConnectedCurveExport export, MarketSnapshot s, bool freezeHistorical, bool freezeObservation, string tag)
        {
            foreach (var ((req, use), pointKey) in export.Points)
            {
                var sample = new ConnectedSourceSample(s.Id, s.ValuationAt, s.MarketCutoff, s.SelectionPolicy, use, freezeHistorical) { FreezeObservation = freezeObservation };
                var legacyJson = JsonSerializer.SerializeToUtf8Bytes(new { Version = "connected_curve_build_v1", request = req, Use = use, Sample = sample });
                var legacyId = new Guid(SHA256.HashData(legacyJson).AsSpan(0, 16));
                Equal(pointKey.PointId, legacyId, $"{tag} point id for {req.Curve.Code}/{use}");
            }
        }
        VerifyExport(liveExport, snap, false, false, "live");
        VerifyExport(frozenObsExport, snap, false, true, "freezeObservation");
        VerifyExport(histExport, histSnap, true, false, "freezeHistorical");

        // Independent JsonSerializer.SerializeToUtf8Bytes oracle for ConnectedIdentity.Digest and ConnectedIdentity.Id on every exported point (Direct & Built)
        var legacyOpts = new JsonSerializerOptions();
        legacyOpts.Converters.Add(new LegacyDecimalConverter());
        legacyOpts.Converters.Add(new LegacyExpressionConverter());
        legacyOpts.Converters.Add(new LegacyReferenceConverter());
        legacyOpts.Converters.Add(new LegacyDeclarationConverter());
        foreach (var def in liveExport.Definitions)
            foreach (var pt in def.Points)
            {
                var expectedBytes = JsonSerializer.SerializeToUtf8Bytes(pt, legacyOpts);
                var expectedHash = SHA256.HashData(expectedBytes);
                Equal(ConnectedIdentity.Digest(pt), Convert.ToHexStringLower(expectedHash), $"ConnectedIdentity.Digest oracle for {pt.Key.Curve.Code}");
                Equal(ConnectedIdentity.Id(pt), new Guid(expectedHash.AsSpan(0, 16)), $"ConnectedIdentity.Id oracle for {pt.Key.Curve.Code}");
            }

        // StreamingSha256Json re-entrancy (nested HashHex + HashGuid inside HashHex) & exception cleanup (mid-write abort + oversized > 64 KiB buffer discard)
        var expectedInnerHex = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { inner = "'€é\U0001F4A1'" })));
        var expectedInnerGuid = new Guid(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { g = 42 })).AsSpan(0, 16));
        string capturedInnerHex = "";
        Guid capturedInnerGuid = Guid.Empty;
        var nestedOuterHex = StreamingSha256Json.HashHex(0, (w, _) =>
        {
            w.WriteStartObject();
            capturedInnerHex = StreamingSha256Json.HashHex("'€é\U0001F4A1'", static (iw, text) =>
            {
                iw.WriteStartObject();
                iw.WriteString("inner"u8, text);
                iw.WriteEndObject();
            });
            capturedInnerGuid = StreamingSha256Json.HashGuid(42, static (iw, num) =>
            {
                iw.WriteStartObject();
                iw.WriteNumber("g"u8, num);
                iw.WriteEndObject();
            });
            w.WriteString("h"u8, capturedInnerHex);
            w.WriteString("id"u8, capturedInnerGuid);
            w.WriteEndObject();
        });
        Equal(capturedInnerHex, expectedInnerHex, "reentrant inner HashHex");
        Equal(capturedInnerGuid, expectedInnerGuid, "reentrant inner HashGuid");
        var expectedOuterHex = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { h = expectedInnerHex, id = expectedInnerGuid })));
        Equal(nestedOuterHex, expectedOuterHex, "reentrant outer HashHex");

        // Exception mid-write (including buffer growth > 4096 bytes) must discard dirty hasher and leave subsequent calls clean
        var threwAbort = false;
        try
        {
            _ = StreamingSha256Json.HashHex(new string('x', 8192), static (w, big) =>
            {
                w.WriteStartObject();
                w.WriteString("partial"u8, big);
                w.Flush();
                throw new InvalidOperationException("synthetic hash abort");
            });
        }
        catch (InvalidOperationException) { threwAbort = true; }
        Require(threwAbort, "StreamingSha256Json must propagate callback exception.");

        var afterAbortHex = StreamingSha256Json.HashHex("clean", static (w, v) => { w.WriteStartObject(); w.WriteString("ok"u8, v); w.WriteEndObject(); });
        var expectedCleanHex = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { ok = "clean" })));
        Equal(afterAbortHex, expectedCleanHex, "StreamingSha256Json clean state after mid-write exception");

        // Oversized payload (> 65536 bytes) exercises MaxRetainedBufferSize discard cleanly
        var hugeStr = new string('Z', 70_000);
        var hugeHex = StreamingSha256Json.HashHex(hugeStr, static (w, v) => { w.WriteStartObject(); w.WriteString("big"u8, v); w.WriteEndObject(); });
        Equal(hugeHex, Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { big = hugeStr }))), "StreamingSha256Json > 64 KiB payload parity");
        var postHugeHex = StreamingSha256Json.HashHex("clean", static (w, v) => { w.WriteStartObject(); w.WriteString("ok"u8, v); w.WriteEndObject(); });
        Equal(postHugeHex, expectedCleanHex, "StreamingSha256Json clean state after oversized buffer discard");
    }

    private sealed class LegacyDecimalConverter : JsonConverter<ExactDecimal>
    {
        public override ExactDecimal Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, ExactDecimal value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }
    private sealed class LegacyExpressionConverter : JsonConverter<ConnectedCurveExpression>
    {
        public override ConnectedCurveExpression Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, ConnectedCurveExpression value, JsonSerializerOptions options)
        { writer.WriteStartObject(); writer.WriteString("Operator", value.GetType().Name); writer.WritePropertyName("Declaration"); JsonSerializer.Serialize(writer, value, value.GetType(), options); writer.WriteEndObject(); }
    }
    private sealed class LegacyReferenceConverter : JsonConverter<ConnectedCurveReference>
    {
        public override ConnectedCurveReference Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, ConnectedCurveReference value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value, value.GetType(), options);
    }
    private sealed class LegacyDeclarationConverter : JsonConverter<ConnectedRecipeDeclaration>
    {
        public override ConnectedRecipeDeclaration Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, ConnectedRecipeDeclaration value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value.Canonical, options);
    }

    private static void CheckTargetIndexReuseAndValidationGuards()
    {
        var f = new Fixture();
        var model = f.Model();
        var snapshot = f.Snapshot();
        var ctx = new ResolvedCalculationContext(Guid.NewGuid(), "target-reuse", snapshot.ValuationAt, snapshot.ValuationAt, snapshot.ValuationAt, snapshot.MarketCutoff);
        var reqLocal = new CurveRequest(f.C("local_power"), f.K(5));
        var exported = model.Compile(snapshot, [reqLocal], false, ctx);
        var plan = ConnectedCurves.Compile(exported.Definitions, [exported.Points[(reqLocal, InputUse.Variable)]], ctx,
            new DictResolver(exported.Definitions.Select(d => d.Key).ToHashSet()));

        // 1. TargetIndex MUST be cached on ConnectedCurvePlan and reused across ConnectedScenario.Base calls!
        var base1 = ConnectedScenario.Base(plan);
        var base2 = ConnectedScenario.Base(plan);
        Require(ReferenceEquals(base1.Targets, base2.Targets), "ConnectedScenario.Base must reuse cached TargetIndex on ConnectedCurvePlan.");

        // 2. ConnectedValuation.Prepare with empty sourceSnapshots preserves EVERY validation guard
        var preparedVal = ConnectedValuation.Prepare(base1, snapshot);
        Require(preparedVal.SourceSnapshots.IsEmpty, "Prepared valuation retains empty SourceSnapshots.");

        // MarketCutoff > ValuationAt must still be rejected when sourceSnapshots is empty
        var badCutoffSnap = snapshot with { MarketCutoff = snapshot.ValuationAt.AddMinutes(1) };
        Reject("instrument_context", () => ConnectedValuation.Prepare(base1, badCutoffSnap), "MarketCutoff > ValuationAt");

        // Wrong snapshot ID for sample must still be rejected when sourceSnapshots is empty
        var wrongIdSnap = snapshot with { Id = Guid.NewGuid() };
        Reject("instrument_context", () => ConnectedValuation.Prepare(base1, wrongIdSnap), "mismatched sample SnapshotId");

        // Mutated observation value must still be rejected when sourceSnapshots is empty
        var mutatedObsSnap = snapshot with
        {
            Selections = snapshot.Selections.SetItem(0, snapshot.Selections[0] with
            {
                Observation = snapshot.Selections[0].Observation with { Value = ExactDecimal.Parse("99") }
            })
        };
        Reject("instrument_context", () => ConnectedValuation.Prepare(base1, mutatedObsSnap), "mismatched observation value");

        // Non-empty sourceSnapshots conflict guard still fires
        var conflictingSource = snapshot with { MarketCutoff = snapshot.MarketCutoff.AddMinutes(-1) };
        Reject("instrument_context", () => ConnectedValuation.Prepare(base1, snapshot, [conflictingSource]), "conflicting partial snapshot coordinates");

        // 3. EvaluateNode / ValidateNode precision_loss and price_domain refusals remain intact
        var powerQuote = f.Quotes.Single(q => q.Key == f.R("power_out"));
        var hugeShift = new CurveShift(CurveShockCoordinate.ComputedOutput, new ParallelCurveTarget(f.C("local_power")),
            PriceUnit.FromQuote(powerQuote), ExactDecimal.Parse("100000"), CurveShift.ParentAdditive);
        var shiftedOut = base1.WithShifts([hugeShift]);
        Reject("price_domain", () => shiftedOut.Price(exported.Points[(reqLocal, InputUse.Variable)]), "ValidateNode price_domain refusal");

        // Non-terminating rational (1/3) fed into a ConnectedBuiltCurve must raise precision_loss!
        var unit = PriceUnit.FromQuote(powerQuote);
        var srcKey = exported.Points[(reqLocal, InputUse.Variable)];
        var pMeanCurve = new CurveKey(f.Revision, "third_mean");
        var pMeanKey = new CurvePointKey(pMeanCurve, Guid.NewGuid());
        var p1 = exported.Points[(new CurveRequest(f.C("future"), f.K(1)), InputUse.Variable)];
        // Build 3 direct power sources (1, 1, 2) whose mean is 4/3 (non-terminating!), then feed into ConnectedBuiltCurve!
        var rev = f.Revision;
        var kA = new ContractKey(rev, Guid.NewGuid()); var kB = new ContractKey(rev, Guid.NewGuid()); var kC = new ContractKey(rev, Guid.NewGuid());
        var mcA = new MarketContract(kA, ContractKind.Forward, new(2041, 1, 1), new(2041, 2, 1), new(2040, 12, 28, 0, 0, 0, TimeSpan.Zero), null);
        var mcB = new MarketContract(kB, ContractKind.Forward, new(2041, 1, 1), new(2041, 2, 1), new(2040, 12, 28, 0, 0, 0, TimeSpan.Zero), null);
        var mcC = new MarketContract(kC, ContractKind.Forward, new(2041, 1, 1), new(2041, 2, 1), new(2040, 12, 28, 0, 0, 0, TimeSpan.Zero), null);
        ConnectedCurvePoint MakeDirect(CurveKey ck, MarketContract mc, string val)
        {
            var sk = new SeriesKey(rev, Guid.NewGuid());
            var obs = new MarketObservation(new(rev.CatalogId, Guid.NewGuid()), sk, f.R("source"), ObservationRole.TraderMark, PublicationState.Final, snapshot.ValuationAt, ExactDecimal.Parse(val));
            return new(new(ck, Guid.NewGuid()), mc.DeliveryFrom, mc.DeliveryTo, unit,
                new ConnectedSource(new(ck, mc.Key), new(sk, InputUse.Variable), obs, powerQuote, new(sk, mc.Key, powerQuote.Key, null)), mc);
        }
        var dCurve = new CurveKey(rev, "thirds_src");
        var dA = MakeDirect(dCurve, mcA, "1"); var dB = MakeDirect(dCurve, mcB, "1"); var dC = MakeDirect(dCurve, mcC, "2");
        var thirdMeanPt = new ConnectedCurvePoint(pMeanKey, mcA.DeliveryFrom, mcA.DeliveryTo, unit,
            new ConnectedMean([CurvePointReference.Exact(dA.Key), CurvePointReference.Exact(dB.Key), CurvePointReference.Exact(dC.Key)], ConnectedCurves.UniformMean));
        var builtFromThirdCurve = new CurveKey(rev, "built_from_third");
        var builtFromThirdKey = new CurvePointKey(builtFromThirdCurve, Guid.NewGuid());
        var sample = new ConnectedSourceSample(snapshot.Id, snapshot.ValuationAt, snapshot.MarketCutoff, snapshot.SelectionPolicy, InputUse.Variable, false);
        var builtFromThird = new ConnectedCurvePoint(builtFromThirdKey, mcA.DeliveryFrom, mcA.DeliveryTo, unit,
            new ConnectedBuiltCurve(CurveRule.Add, CurvePointReference.Exact(pMeanKey), CurvePointReference.Exact(dA.Key), null, null, powerQuote, sample, CurveModel.NumericalPolicy));
        var thirdDefs = ImmutableArray.Create(
            new ConnectedCurveDefinition(dCurve, [dA, dB, dC]),
            new ConnectedCurveDefinition(pMeanCurve, [thirdMeanPt]),
            new ConnectedCurveDefinition(builtFromThirdCurve, [builtFromThird]));
        var thirdPlan = ConnectedCurves.Compile(thirdDefs, [builtFromThirdKey], ctx, new DictResolver(thirdDefs.Select(d => d.Key).ToHashSet()));
        Reject("precision_loss", () => thirdPlan.Evaluate(builtFromThirdKey), "ConnectedBuiltCurve non-terminating input must raise precision_loss");
    }

    private sealed class SyntheticFtrFixture
    {
        public required PreparedConnectedPortfolioRisk Prepared { get; init; }
        public required ImmutableArray<ConnectedRiskBump> Bumps { get; init; }
        public required Dictionary<(Guid Book, int Node, int Month), ExactDecimal> NetExposure { get; init; }
        public required Dictionary<Guid, ReferenceKey> BookCurrency { get; init; }
        public required ReferenceKey Usd { get; init; }
        public required ReferenceKey Eur { get; init; }
        public required CurveKey HubUsdCurve { get; init; }
        public required ContractKey[] HubUsdContracts { get; init; }
        public required CurveKey[] BasisCurves { get; init; }
        public required ContractKey[][] BasisContracts { get; init; }
        public required QuoteSpecification UsdOutQuote { get; init; }
        public required QuoteSpecification UsdBasQuote { get; init; }
        public required QuoteSpecification EurBasQuote { get; init; }
        public required int HubIndex { get; init; }
        public required int[] BumpedNodeIndices { get; init; }

        public static SyntheticFtrFixture Build(int nodeCount = 100, int months = 12, int tradeCount = 600)
        {
            Guid Id(int n) => new Guid(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 9);
            var rev = new DefinitionRevision(Id(1), Id(2));
            var refRev = new ReferenceRevision(Id(3), Id(4));
            ReferenceKey R(string c) => new(refRev, c);
            CurveKey C(string c) => new(rev, c);
            var one = ExactDecimal.Parse("1");
            var negOne = ExactDecimal.Parse("-1");
            var at = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);

            var usd = R("USD");
            var eur = R("EUR");
            var qty = new QuantitySpecification(R("MWh"), R("power"), R("energy"), R("MWh"), R("energy"));
            var usdOut = new QuoteSpecification(R("usd_out"), QuoteKind.Outright, usd, qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));
            var usdBas = new QuoteSpecification(R("usd_bas"), QuoteKind.Basis, usd, qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));
            var eurOut = new QuoteSpecification(R("eur_out"), QuoteKind.Outright, eur, qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));
            var eurBas = new QuoteSpecification(R("eur_bas"), QuoteKind.Basis, eur, qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));

            var contracts = new List<MarketContract>();
            var series = new List<MarketSeries>();
            var curves = new List<Curve>();
            var selections = new List<SelectedObservation>();

            int nextId = 1000;
            var hubUsdCks = new ContractKey[months];
            var hubUsdMcs = new MarketContract[months];
            var hubUsdSeries = new SeriesKey[months];
            var hubEurCks = new ContractKey[months];
            var hubEurMcs = new MarketContract[months];
            var hubEurSeries = new SeriesKey[months];

            for (int m = 0; m < months; m++)
            {
                var from = new DateOnly(2026, 2, 1).AddMonths(m);
                var to = from.AddMonths(1);
                var exp = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

                var uck = new ContractKey(rev, Id(nextId++));
                var umc = new MarketContract(uck, ContractKind.Forward, from, to, exp, null);
                hubUsdCks[m] = uck; hubUsdMcs[m] = umc; contracts.Add(umc);
                var usk = new SeriesKey(rev, Id(nextId++)); hubUsdSeries[m] = usk;
                series.Add(new MarketSeries(usk, uck, usdOut.Key, null));
                selections.Add(new SelectedObservation(new InputKey(usk, InputUse.Variable),
                    new MarketObservation(new(rev.CatalogId, Id(nextId++)), usk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse((42 + m).ToString(CultureInfo.InvariantCulture)))));

                var eck = new ContractKey(rev, Id(nextId++));
                var emc = new MarketContract(eck, ContractKind.Forward, from, to, exp, null);
                hubEurCks[m] = eck; hubEurMcs[m] = emc; contracts.Add(emc);
                var esk = new SeriesKey(rev, Id(nextId++)); hubEurSeries[m] = esk;
                series.Add(new MarketSeries(esk, eck, eurOut.Key, null));
                selections.Add(new SelectedObservation(new InputKey(esk, InputUse.Variable),
                    new MarketObservation(new(rev.CatalogId, Id(nextId++)), esk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse((55 + m).ToString(CultureInfo.InvariantCulture)))));
            }

            var hubUsd = new Curve(C("hub_usd"), usdOut.Key, R("hub_usd"), R("peak"), new(SettlementKind.Index, R("idx_hub_usd"), null),
                CurveRule.Direct, [.. hubUsdCks], [], ObservationRole.TraderMark, R("src"), null);
            var hubEur = new Curve(C("hub_eur"), eurOut.Key, R("hub_eur"), R("peak"), new(SettlementKind.Index, R("idx_hub_eur"), null),
                CurveRule.Direct, [.. hubEurCks], [], ObservationRole.TraderMark, R("src"), null);
            curves.Add(hubUsd); curves.Add(hubEur);

            // Nodes 1..79 in USD, nodes 80..nodeCount-1 in EUR!
            int eurStart = Math.Max(2, (nodeCount * 4) / 5);
            var nodeCurves = new CurveKey[nodeCount];
            var basisCurves = new CurveKey[nodeCount];
            var nodeOutCks = new ContractKey[nodeCount][];
            var nodeBasCks = new ContractKey[nodeCount][];
            var nodeOutMcs = new MarketContract[nodeCount][];
            var nodeFixSeries = new SeriesKey[nodeCount][];
            nodeCurves[0] = hubUsd.Key; nodeOutCks[0] = hubUsdCks; nodeOutMcs[0] = hubUsdMcs; nodeFixSeries[0] = hubUsdSeries;

            var rng = new Random(20261206);
            for (int p = 1; p < nodeCount; p++)
            {
                bool isEur = p >= eurStart;
                var oq = isEur ? eurOut : usdOut;
                var bq = isEur ? eurBas : usdBas;
                var hubKey = isEur ? hubEur.Key : hubUsd.Key;
                var hubCks = isEur ? hubEurCks : hubUsdCks;

                var bCks = new ContractKey[months];
                var oCks = new ContractKey[months];
                var oMcs = new MarketContract[months];
                var fSks = new SeriesKey[months];
                var hMaps = new ConstituentMapping[months];
                var bMaps = new ConstituentMapping[months];
                for (int m = 0; m < months; m++)
                {
                    var from = new DateOnly(2026, 2, 1).AddMonths(m);
                    var to = from.AddMonths(1);
                    var exp = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
                    var bck = new ContractKey(rev, Id(nextId++));
                    var ock = new ContractKey(rev, Id(nextId++));
                    var omc = new MarketContract(ock, ContractKind.Forward, from, to, exp, null);
                    bCks[m] = bck; oCks[m] = ock; oMcs[m] = omc;
                    contracts.Add(new MarketContract(bck, ContractKind.Forward, from, to, exp, null));
                    contracts.Add(omc);
                    var bsk = new SeriesKey(rev, Id(nextId++));
                    var osk = new SeriesKey(rev, Id(nextId++));
                    fSks[m] = osk;
                    series.Add(new MarketSeries(bsk, bck, bq.Key, null));
                    series.Add(new MarketSeries(osk, ock, oq.Key, null));
                    var bVal = Math.Round((rng.NextDouble() - 0.5) * 14.0, 2);
                    selections.Add(new SelectedObservation(new InputKey(bsk, InputUse.Variable),
                        new MarketObservation(new(rev.CatalogId, Id(nextId++)), bsk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse(bVal.ToString("0.00", CultureInfo.InvariantCulture)))));
                    hMaps[m] = new ConstituentMapping(ock, hubCks[m]);
                    bMaps[m] = new ConstituentMapping(ock, bck);
                }
                var bk = C($"b_{p}");
                var nk = C($"n_{p}");
                basisCurves[p] = bk; nodeCurves[p] = nk;
                nodeBasCks[p] = bCks; nodeOutCks[p] = oCks; nodeOutMcs[p] = oMcs; nodeFixSeries[p] = fSks;
                curves.Add(new Curve(bk, bq.Key, R($"loc_{p}"), R("peak"), new(SettlementKind.Index, R($"idx_b_{p}"), null),
                    CurveRule.Direct, [.. bCks], [], ObservationRole.TraderMark, R("src"), null));
                curves.Add(new Curve(nk, oq.Key, R($"loc_{p}"), R("peak"), new(SettlementKind.Index, R($"idx_{p}"), null),
                    CurveRule.Add, [.. oCks], [new(InputSlot.Base, hubKey, SourceExpiryRule.RequireLive, [.. hMaps]), new(InputSlot.Spread, bk, SourceExpiryRule.RequireLive, [.. bMaps])], null, null, null));
            }

            var model = new CurveModel(rev, refRev, [qty], [usdOut, usdBas, eurOut, eurBas], contracts, curves, [], [], series);
            var snapshot = new MarketSnapshot(Id(99), rev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [.. selections]);
            var cal = new CalendarDefinition(R("cal"), new(2026, 1, 1), new(2028, 1, 1), 0, [], CalendarDefinition.Implementation);
            var calPolicy = SideCalendarPolicy.UseOne(cal, true, true, true);

            var sides = new FloatingSide[nodeCount, months];
            for (int p = 1; p < nodeCount; p++)
            {
                var oq = p >= eurStart ? eurOut : usdOut;
                for (int m = 0; m < months; m++)
                {
                    var mc = nodeOutMcs[p][m];
                    var idx = R($"idx_{p}");
                    var fix = new IndexFixing(idx, oq.Key, mc.DeliveryFrom, mc.DeliveryTo, mc.Expiry, nodeFixSeries[p][m], R("src"), IndexFixing.SupportedImplementation);
                    var proj = new SwapProjection(new CurveRequest(nodeCurves[p], mc.Key), mc);
                    sides[p, m] = new FloatingSide(Id(nextId++), PriceSettlementSelection.CurveTarget(idx), oq, new Quantity(one, qty.Key),
                        mc.DeliveryFrom, mc.DeliveryTo, [fix], mc.Expiry.AddDays(15), FloatingAveraging.MonthlyIndexPrice, [proj], FloatingSide.IndexedImplementation, calPolicy);
                }
            }

            var instruments = new List<Instrument>();
            var positions = new List<RiskPosition>();
            var reqSet = new HashSet<CurveRequest>();
            var seen = new Dictionary<(int Sink, int Src, int M), Instrument>();
            var netExposure = new Dictionary<(Guid Book, int Node, int Month), ExactDecimal>();
            var bookCurrency = new Dictionary<Guid, ReferenceKey>();

            void AddSpread(Guid bookId, int sink, int src, int m, int qtyVal)
            {
                var ccy = sink >= eurStart ? eur : usd;
                bookCurrency[bookId] = ccy;
                if (!seen.TryGetValue((sink, src, m), out var inst))
                {
                    inst = new FinancialSwapInstrument(Id(nextId++), [
                        new SideMembership(sides[sink, m], one),
                        new SideMembership(sides[src, m], negOne)
                    ], FinancialSwapInstrument.Implementation, discounting: false);
                    seen[(sink, src, m)] = inst;
                    instruments.Add(inst);
                    reqSet.Add(new CurveRequest(nodeCurves[sink], nodeOutCks[sink][m]));
                    reqSet.Add(new CurveRequest(nodeCurves[src], nodeOutCks[src][m]));
                }
                var q = ExactDecimal.Parse(qtyVal.ToString(CultureInfo.InvariantCulture));
                positions.Add(new RiskPosition(Id(nextId++), Id(nextId++), bookId, inst.Id,
                    new Quantity(q, qty.Key), new UnitMoney(new Money(default, ccy), qty.Key), new Money(default, ccy)));
                netExposure[(bookId, sink, m)] = netExposure.GetValueOrDefault((bookId, sink, m)) + q;
                netExposure[(bookId, src, m)] = netExposure.GetValueOrDefault((bookId, src, m)) - q;
            }

            var usdBooks = new[] { Id(500), Id(501), Id(502), Id(503) };
            var eurBooks = new[] { Id(510), Id(511) };

            for (int t = 0; t < tradeCount; t++)
            {
                int m = t % months;
                bool isEur = t % 5 == 0;
                int lo = isEur ? eurStart : 1;
                int hi = isEur ? nodeCount : eurStart;
                int sink = lo + rng.Next(hi - lo);
                int src = lo + rng.Next(hi - lo);
                if (src == sink) src = sink == lo ? lo + 1 : lo;
                var book = isEur ? eurBooks[t % eurBooks.Length] : usdBooks[t % usdBooks.Length];
                AddSpread(book, sink, src, m, (t % 3 == 0 ? -1 : 1) * (5 + (t % 25)));
            }

            // Ensure bumped nodes all have explicit positions in month 0!
            int[] bumpedNodes = [1, 2, 3, 5, 7, 11, 13, 17, 19, 23, eurStart, eurStart + 1];
            for (int i = 0; i < bumpedNodes.Length; i++)
            {
                int p = bumpedNodes[i];
                bool isEur = p >= eurStart;
                int peer = isEur ? (p == eurStart ? eurStart + 2 : eurStart) : (p == 1 ? 2 : 1);
                AddSpread(isEur ? eurBooks[0] : usdBooks[i % usdBooks.Length], p, peer, 0, 10 + i);
            }

            var requests = reqSet.ToImmutableArray();
            var ctx = new ResolvedCalculationContext(Id(100), "ftr-100x12-opt", at, at, at, at);
            var exported = model.Compile(snapshot, requests, false, ctx);
            var roots = requests.Select(r => exported.Points[(r, InputUse.Variable)]).ToImmutableArray();
            var plan = ConnectedCurves.Compile(exported.Definitions, roots, ctx, new DictResolver(exported.Definitions.Select(d => d.Key).ToHashSet()));
            var baseScenario = ConnectedScenario.Base(plan);
            var connVal = ConnectedValuation.Prepare(baseScenario, snapshot);
            var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted));
            var portfolio = new ValuationPortfolio([.. instruments], [.. positions], setup);
            var bindings = requests.ToImmutableDictionary(r => r, r => exported.Points[(r, InputUse.Variable)]);
            var authority = model.Build(snapshot, []);
            var prepared = RiskEngine.PrepareConnected(connVal, bindings, [portfolio], authority);

            // 14 bumps total (>= 8 threshold!): 12 nodal basis bumps (USD + EUR) + 2 hub bumps
            var bumpList = ImmutableArray.CreateBuilder<ConnectedRiskBump>();
            foreach (var p in bumpedNodes)
            {
                var bq = p >= eurStart ? eurBas : usdBas;
                bumpList.Add(new ConnectedRiskBump(CurveShockCoordinate.MarketQuote,
                    new ContractCurveTarget(basisCurves[p], nodeBasCks[p][0]), PriceUnit.FromQuote(bq), ExactDecimal.Parse("0.50"), ConnectedRiskBump.Convention));
            }
            bumpList.Add(new ConnectedRiskBump(CurveShockCoordinate.MarketQuote,
                new ContractCurveTarget(hubUsd.Key, hubUsdCks[0]), PriceUnit.FromQuote(usdOut), ExactDecimal.Parse("1.00"), ConnectedRiskBump.Convention));
            bumpList.Add(new ConnectedRiskBump(CurveShockCoordinate.MarketQuote,
                new ContractCurveTarget(hubEur.Key, hubEurCks[0]), PriceUnit.FromQuote(eurOut), ExactDecimal.Parse("1.00"), ConnectedRiskBump.Convention));

            return new SyntheticFtrFixture
            {
                Prepared = prepared,
                Bumps = bumpList.ToImmutable(),
                NetExposure = netExposure,
                BookCurrency = bookCurrency,
                Usd = usd,
                Eur = eur,
                HubUsdCurve = hubUsd.Key,
                HubUsdContracts = hubUsdCks,
                BasisCurves = basisCurves,
                BasisContracts = nodeBasCks,
                UsdOutQuote = usdOut,
                UsdBasQuote = usdBas,
                EurBasQuote = eurBas,
                HubIndex = 0,
                BumpedNodeIndices = bumpedNodes
            };
        }
    }

    private static void AssertRunsBitIdentical(ConnectedGroupedRiskRun seq, ConnectedGroupedRiskRun par, string context)
    {
        Equal(par.SnapshotId, seq.SnapshotId, $"{context}.SnapshotId");
        Equal(par.Work, seq.Work, $"{context}.Work");
        Equal(par.GraphWork, seq.GraphWork, $"{context}.GraphWork");
        Equal(par.Groups.Length, seq.Groups.Length, $"{context}.Groups.Length");
        for (int g = 0; g < seq.Groups.Length; g++)
        {
            var sg = seq.Groups[g];
            var pg = par.Groups[g];
            Equal(pg.Detail, sg.Detail, $"{context}.G[{g}].Detail");
            Equal(pg.Work, sg.Work, $"{context}.G[{g}].Work");
            Require(pg.BaseValues.SequenceEqual(sg.BaseValues), $"{context}.G[{g}].BaseValues mismatch");
            Require(pg.BasePositions.SequenceEqual(sg.BasePositions), $"{context}.G[{g}].BasePositions mismatch");
            Equal(pg.Factors.Length, sg.Factors.Length, $"{context}.G[{g}].Factors.Length");
            for (int f = 0; f < sg.Factors.Length; f++)
            {
                var sf = sg.Factors[f];
                var pf = pg.Factors[f];
                Equal(pf.Bump, sf.Bump, $"{context}.G[{g}].F[{f}].Bump");
                Equal(pf.UpScenario.Id, sf.UpScenario.Id, $"{context}.G[{g}].F[{f}].UpScenario.Id");
                Equal(pf.DownScenario.Id, sf.DownScenario.Id, $"{context}.G[{g}].F[{f}].DownScenario.Id");
                Equal(pf.UpWork, sf.UpWork, $"{context}.G[{g}].F[{f}].UpWork");
                Equal(pf.DownWork, sf.DownWork, $"{context}.G[{g}].F[{f}].DownWork");
                Require(pf.Totals.SequenceEqual(sf.Totals), $"{context}.G[{g}].F[{f}].Totals mismatch");
                Require(pf.Positions.SequenceEqual(sf.Positions), $"{context}.G[{g}].F[{f}].Positions mismatch");
            }
            Equal(pg.VolatilityFactors.Length, sg.VolatilityFactors.Length, $"{context}.G[{g}].VolFactors.Length");
            for (int vf = 0; vf < sg.VolatilityFactors.Length; vf++)
            {
                var sv = sg.VolatilityFactors[vf];
                var pv = pg.VolatilityFactors[vf];
                Equal(pv.Bump, sv.Bump, $"{context}.G[{g}].VF[{vf}].Bump");
                Equal(pv.UpScenario.Id, sv.UpScenario.Id, $"{context}.G[{g}].VF[{vf}].UpScenario.Id");
                Equal(pv.DownScenario.Id, sv.DownScenario.Id, $"{context}.G[{g}].VF[{vf}].DownScenario.Id");
                Equal(pv.UpWork, sv.UpWork, $"{context}.G[{g}].VF[{vf}].UpWork");
                Equal(pv.DownWork, sv.DownWork, $"{context}.G[{g}].VF[{vf}].DownWork");
                Require(pv.Totals.SequenceEqual(sv.Totals), $"{context}.G[{g}].VF[{vf}].Totals mismatch");
                Require(pv.Positions.SequenceEqual(sv.Positions), $"{context}.G[{g}].VF[{vf}].Positions mismatch");
            }
        }
    }

    private static void CheckFtr100Node12MonthOracleAndParity()
    {
        var ftr = SyntheticFtrFixture.Build(nodeCount: 100, months: 12, tradeCount: 600);
        var booksRun = RiskEngine.CalculateExact(ftr.Prepared, ftr.Bumps, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var holdingsRun = RiskEngine.CalculateExact(ftr.Prepared, ftr.Bumps, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);

        var bg = booksRun.Groups.Single();
        var hg = holdingsRun.Groups.Single();
        Require(bg.BaseValues.SequenceEqual(hg.BaseValues), "100x12 FTR Books vs Holdings BaseValues mismatch");

        // Verify analytical closed-form oracle on every single nodal basis bump and hub bump
        for (int i = 0; i < ftr.BumpedNodeIndices.Length; i++)
        {
            int node = ftr.BumpedNodeIndices[i];
            Require(bg.Factors[i].Totals.SequenceEqual(hg.Factors[i].Totals), $"100x12 FTR factor {i} Books vs Holdings totals mismatch");
            Equal(bg.Factors[i].UpWork.UnitPricerCalls, hg.Factors[i].UpWork.UnitPricerCalls, $"100x12 FTR factor {i} UpPricerCalls");
            Equal(bg.Factors[i].DownWork.UnitPricerCalls, hg.Factors[i].DownWork.UnitPricerCalls, $"100x12 FTR factor {i} DownPricerCalls");
            foreach (var total in bg.Factors[i].Totals)
            {
                var ccy = total.Values.Base.Currency;
                var expectedDelta = ftr.NetExposure.GetValueOrDefault((total.BookId, node, 0));
                Equal(total.Values.Delta.Value, ExactMoney.FromMoney(new Money(expectedDelta, ccy)), $"FTR node {node} book {total.BookId} delta");
                Equal(total.Values.Gamma.Value, ExactMoney.Zero(ccy), $"FTR node {node} book {total.BookId} gamma");
            }
        }
        // Hub bumps cancel identically across all nodal spreads
        for (int h = ftr.BumpedNodeIndices.Length; h < ftr.Bumps.Length; h++)
        {
            foreach (var total in bg.Factors[h].Totals)
            {
                var ccy = total.Values.Base.Currency;
                Equal(total.Values.Delta.Value, ExactMoney.Zero(ccy), $"FTR hub factor {h} delta");
                Equal(total.Values.Gamma.Value, ExactMoney.Zero(ccy), $"FTR hub factor {h} gamma");
            }
        }
    }

    private static void CheckParallelVsSequentialBitIdentityAndFailureOrdering()
    {
        var ftr = SyntheticFtrFixture.Build(nodeCount: 100, months: 12, tradeCount: 600);

        // 1. Direct single-thread vs multi-thread (maxDegreeOfParallelism: 1 vs 4) on Books & Holdings
        var seqBooks = RiskEngine.CalculateExactCore(ftr.Prepared, ftr.Bumps, [], RiskEngine.ExactNumericalPolicy, default, RiskDetail.Books, maxDegreeOfParallelism: 1);
        var parBooks = RiskEngine.CalculateExactCore(ftr.Prepared, ftr.Bumps, [], RiskEngine.ExactNumericalPolicy, default, RiskDetail.Books, maxDegreeOfParallelism: 4);
        AssertRunsBitIdentical(seqBooks, parBooks, "FTR-Books");

        var seqHoldings = RiskEngine.CalculateExactCore(ftr.Prepared, ftr.Bumps, [], RiskEngine.ExactNumericalPolicy, default, RiskDetail.Holdings, maxDegreeOfParallelism: 1);
        var parHoldings = RiskEngine.CalculateExactCore(ftr.Prepared, ftr.Bumps, [], RiskEngine.ExactNumericalPolicy, default, RiskDetail.Holdings, maxDegreeOfParallelism: 4);
        AssertRunsBitIdentical(seqHoldings, parHoldings, "FTR-Holdings");

        // 2. Nested stressed parent (Depth == 1) so parent.ReusedReads is exercised across parallel bumps!
        var stressShift = new CurveShift(CurveShockCoordinate.MarketQuote,
            new ContractCurveTarget(ftr.HubUsdCurve, ftr.HubUsdContracts[0]), PriceUnit.FromQuote(ftr.UsdOutQuote),
            ExactDecimal.Parse("2.00"), CurveShift.ParentAdditive);
        var stressedSeq = RiskEngine.WithShifts(ftr.Prepared, [stressShift]);
        var stressedPar = RiskEngine.WithShifts(ftr.Prepared, [stressShift]);
        var seqStressed = RiskEngine.CalculateExactCore(stressedSeq, ftr.Bumps, [], RiskEngine.ExactNumericalPolicy, default, RiskDetail.Books, maxDegreeOfParallelism: 1);
        var parStressed = RiskEngine.CalculateExactCore(stressedPar, ftr.Bumps, [], RiskEngine.ExactNumericalPolicy, default, RiskDetail.Books, maxDegreeOfParallelism: 4);
        AssertRunsBitIdentical(seqStressed, parStressed, "FTR-StressedParent");

        // 3. Mixed curve + volatility bumps (>= 8 total) on surface-bound options under sticky_moneyness_model_v1!
        var (optPrepared, optCurveBumps, optVolBumps) = BuildStickyMoneynessOptionPortfolio();
        Require(optCurveBumps.Length + optVolBumps.Length >= 8, "Option fixture must supply >= 8 total bumps.");
        var seqOptBooks = RiskEngine.CalculateExactCore(optPrepared, optCurveBumps, optVolBumps, RiskEngine.ExactNumericalPolicy, default, RiskDetail.Books, maxDegreeOfParallelism: 1);
        var parOptBooks = RiskEngine.CalculateExactCore(optPrepared, optCurveBumps, optVolBumps, RiskEngine.ExactNumericalPolicy, default, RiskDetail.Books, maxDegreeOfParallelism: 4);
        AssertRunsBitIdentical(seqOptBooks, parOptBooks, "Options-StickyMoneyness-Books");

        var seqOptHoldings = RiskEngine.CalculateExactCore(optPrepared, optCurveBumps, optVolBumps, RiskEngine.ExactNumericalPolicy, default, RiskDetail.Holdings, maxDegreeOfParallelism: 1);
        var parOptHoldings = RiskEngine.CalculateExactCore(optPrepared, optCurveBumps, optVolBumps, RiskEngine.ExactNumericalPolicy, default, RiskDetail.Holdings, maxDegreeOfParallelism: 4);
        AssertRunsBitIdentical(seqOptHoldings, parOptHoldings, "Options-StickyMoneyness-Holdings");

        // 3b. L1 check: single CurveShift resolving to > 1 point (ParallelCurveTarget across all 12 hub months)
        var parallelHubShift = new CurveShift(CurveShockCoordinate.MarketQuote, new ParallelCurveTarget(ftr.HubUsdCurve),
            PriceUnit.FromQuote(ftr.UsdOutQuote), ExactDecimal.Parse("0.50"), CurveShift.ParentAdditive);
        var sParHub = ftr.Prepared.Scenario.WithShifts([parallelHubShift]);
        Equal(sParHub.Shifts.Length, 12, "single ParallelCurveTarget shift resolves all 12 hub contracts");
        Equal(sParHub.Id, LegacyLayerScenarioId(ftr.Prepared.Scenario.Id, null, [], sParHub.Shifts), "single multi-point ParallelCurveTarget Scenario.Id parity");

        // 4. Cancellation propagation under parallelism:
        //    (a) Pre-cancelled token
        using (var preCts = new CancellationTokenSource())
        {
            preCts.Cancel();
            var preCancelled = false;
            try { _ = RiskEngine.CalculateExactCore(ftr.Prepared, ftr.Bumps, [], RiskEngine.ExactNumericalPolicy, preCts.Token, RiskDetail.Books, maxDegreeOfParallelism: 4); }
            catch (OperationCanceledException) { preCancelled = true; }
            Require(preCancelled, "Pre-cancelled parallel CalculateExactCore must throw OperationCanceledException.");
        }
        //    (b) Mid-run cancellation INSIDE Parallel.For (normal cancellation AND M2 mismatched/default-token OCE)
        CheckMidRunParallelCancellation(throwMismatchedOce: false);
        CheckMidRunParallelCancellation(throwMismatchedOce: true);

        // 5. Deterministic first-exception ordering: bump 2 violates price_domain, bump 6 violates unit_mismatch!
        // Across repeated parallel trials, bump 2's price_domain MUST ALWAYS be thrown first, matching sequential!
        var badBumps = ftr.Bumps.ToBuilder();
        badBumps[2] = badBumps[2] with { Size = ExactDecimal.Parse("50000") }; // exceeds [-10000, 10000] -> price_domain
        badBumps[6] = badBumps[6] with { Unit = PriceUnit.FromQuote(ftr.EurBasQuote) }; // USD curve with EUR unit -> unit_mismatch
        var badArray = badBumps.ToImmutable();

        Reject("price_domain", () => RiskEngine.CalculateExactCore(ftr.Prepared, badArray, [], RiskEngine.ExactNumericalPolicy, default, RiskDetail.Books, maxDegreeOfParallelism: 1), "seq first-exception");
        for (int trial = 0; trial < 8; trial++)
            Reject("price_domain", () => RiskEngine.CalculateExactCore(ftr.Prepared, badArray, [], RiskEngine.ExactNumericalPolicy, default, RiskDetail.Books, maxDegreeOfParallelism: 4), $"parallel first-exception trial {trial}");
    }

    private static void CheckMidRunParallelCancellation(bool throwMismatchedOce)
    {
        Guid Id(int n) => new Guid(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 17);
        var rev = new DefinitionRevision(Id(1), Id(2));
        var refRev = new ReferenceRevision(Id(3), Id(4));
        ReferenceKey R(string c) => new(refRev, c);
        CurveKey C(string c) => new(rev, c);
        var one = ExactDecimal.Parse("1");
        var at = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);
        var usd = R("USD");
        var qty = new QuantitySpecification(R("MWh"), R("power"), R("energy"), R("MWh"), R("energy"));
        var outQ = new QuoteSpecification(R("usd_out"), QuoteKind.Outright, usd, qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));
        var cal = new CalendarDefinition(R("cal"), new(2026, 1, 1), new(2028, 1, 1), 0, [], CalendarDefinition.Implementation);
        var calPolicy = SideCalendarPolicy.UseOne(cal, true, true, true);

        const int count = 12;
        var contracts = new List<MarketContract>();
        var series = new List<MarketSeries>();
        var curves = new List<Curve>();
        var selections = new List<SelectedObservation>();
        var instruments = new List<Instrument>();
        var positions = new List<RiskPosition>();
        var requests = new List<CurveRequest>();
        var bumps = ImmutableArray.CreateBuilder<ConnectedRiskBump>();
        int seq = 100;
        var negOne = ExactDecimal.Parse("-1");
        var sides = new FloatingSide[count];
        for (int i = 0; i < count; i++)
        {
            var from = new DateOnly(2026, 2, 1);
            var to = from.AddMonths(1);
            var exp = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            var ck = new ContractKey(rev, Id(seq++));
            var mc = new MarketContract(ck, ContractKind.Forward, from, to, exp, null);
            var sk = new SeriesKey(rev, Id(seq++));
            var curveKey = C($"cancel_c_{i}");
            var idxKey = R($"cancel_idx_{i}");
            contracts.Add(mc);
            series.Add(new MarketSeries(sk, ck, outQ.Key, null));
            curves.Add(new Curve(curveKey, outQ.Key, R($"loc_{i}"), R("peak"), new(SettlementKind.Index, idxKey, null),
                CurveRule.Direct, [ck], [], ObservationRole.TraderMark, R("src"), null));
            selections.Add(new SelectedObservation(new InputKey(sk, InputUse.Variable),
                new MarketObservation(new(rev.CatalogId, Id(seq++)), sk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse("50"))));
            var req = new CurveRequest(curveKey, ck);
            requests.Add(req);
            var fix = new IndexFixing(idxKey, outQ.Key, from, to, exp, sk, R("src"), IndexFixing.SupportedImplementation);
            sides[i] = new FloatingSide(Id(seq++), PriceSettlementSelection.CurveTarget(idxKey), outQ, new Quantity(one, qty.Key),
                from, to, [fix], exp.AddDays(15), FloatingAveraging.MonthlyIndexPrice, [new SwapProjection(req, mc)], FloatingSide.IndexedImplementation, calPolicy);
            bumps.Add(new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(curveKey, ck),
                PriceUnit.FromQuote(outQ), ExactDecimal.Parse("0.50"), ConnectedRiskBump.Convention));
        }
        for (int i = 0; i < count; i++)
        {
            var inst = new FinancialSwapInstrument(Id(seq++),
                [new SideMembership(sides[i], one), new SideMembership(sides[(i + 1) % count], negOne)],
                FinancialSwapInstrument.Implementation, discounting: true);
            instruments.Add(inst);
            positions.Add(new RiskPosition(Id(seq++), Id(seq++), Id(900), inst.Id,
                new Quantity(ExactDecimal.Parse("10"), qty.Key), new UnitMoney(new Money(default, usd), qty.Key), new Money(default, usd)));
        }

        using var cts = new CancellationTokenSource();
        var model = new CurveModel(rev, refRev, [qty], [outQ], contracts, curves, [], [], series);
        var snapshot = new MarketSnapshot(Id(99), rev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [.. selections]);
        var ctx = new ResolvedCalculationContext(Id(98), "midrun-cancel-test", at, at, at, at);
        var reqArr = requests.ToImmutableArray();
        var exported = model.Compile(snapshot, reqArr, false, ctx);
        var roots = reqArr.Select(r => exported.Points[(r, InputUse.Variable)]).ToImmutableArray();
        var plan = ConnectedCurves.Compile(exported.Definitions, roots, ctx, new DictResolver(exported.Definitions.Select(d => d.Key).ToHashSet()));
        var connVal = ConnectedValuation.Prepare(ConnectedScenario.Base(plan), snapshot);
        // Bases evaluates all `count` instruments sequentially before Parallel.For starts;
        // triggering on call `count + 1` guarantees cancellation fires strictly inside Parallel.For.
        var triggerDiscounting = new CountingMidRunCancelingDiscounting(ExactDecimal.Parse("0.98"), cts, triggerOnCall: count + 1, throwMismatchedOce);
        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, triggerDiscounting);
        var portfolio = new ValuationPortfolio([.. instruments], [.. positions], setup);
        var bindings = reqArr.ToImmutableDictionary(r => r, r => exported.Points[(r, InputUse.Variable)]);
        var prepared = RiskEngine.PrepareConnected(connVal, bindings, [portfolio], model.Build(snapshot, []));
        triggerDiscounting.ResetAndArm();

        OperationCanceledException? caught = null;
        try
        {
            _ = RiskEngine.CalculateExactCore(prepared, bumps.ToImmutable(), [], RiskEngine.ExactNumericalPolicy, cts.Token, RiskDetail.Books, maxDegreeOfParallelism: 4);
        }
        catch (AggregateException agg)
        {
            throw new Exception($"Mid-run parallel cancellation (mismatchedOce={throwMismatchedOce}) was wrapped in AggregateException: {agg}");
        }
        catch (OperationCanceledException oce)
        {
            caught = oce;
        }
        Require(caught is not null, $"Mid-run parallel cancellation (mismatchedOce={throwMismatchedOce}) must throw OperationCanceledException.");
        Require(cts.IsCancellationRequested, "CancellationTokenSource must have been triggered mid-run inside Parallel.For.");
        Require(triggerDiscounting.ObservedCalls >= count + 1, $"Expected cancellation strictly after Bases ({count} calls); observed {triggerDiscounting.ObservedCalls} calls.");
        if (throwMismatchedOce)
            Require(caught!.CancellationToken == cts.Token, "M2: Mismatched-token inner OCE must re-throw with the caller's CancellationToken.");
    }

    private sealed class CountingMidRunCancelingDiscounting(ExactDecimal factor, CancellationTokenSource cts, int triggerOnCall, bool throwMismatchedOce) : ISideDiscounting
    {
        private int armed;
        private int calls;
        public int ObservedCalls => Volatile.Read(ref calls);
        public void ResetAndArm() { Volatile.Write(ref calls, 0); Volatile.Write(ref armed, 1); }
        public ImmutableArray<SidePaymentFactor> Resolve(ImmutableArray<SidePaymentKey> payments, MarketSnapshot snapshot)
        {
            if (Volatile.Read(ref armed) != 0)
            {
                var n = Interlocked.Increment(ref calls);
                if (n >= triggerOnCall)
                {
                    cts.Cancel();
                    if (throwMismatchedOce) throw new OperationCanceledException("synthetic inner OCE with CancellationToken.None");
                    cts.Token.ThrowIfCancellationRequested();
                }
            }
            return [.. payments.Select(k => new SidePaymentFactor(k, factor, snapshot, DiscountFactorSource.Explicit))];
        }
    }

    private static (PreparedConnectedPortfolioRisk Prepared, ImmutableArray<ConnectedRiskBump> CurveBumps, ImmutableArray<ConnectedVolatilityBump> VolBumps) BuildStickyMoneynessOptionPortfolio()
    {
        var at = new DateTimeOffset(2026, 6, 1, 18, 30, 0, TimeSpan.Zero);
        var s1Exp = new DateTimeOffset(2026, 9, 1, 18, 30, 0, TimeSpan.Zero);
        var s2Exp = new DateTimeOffset(2026, 11, 1, 18, 30, 0, TimeSpan.Zero);
        var slice1 = new SurfaceSliceKey(s1Exp, "ng_v26");
        var slice2 = new SurfaceSliceKey(s2Exp, "ng_x26");
        var defRev = new DefinitionRevision(Guid.Parse("31000000-0000-0000-0000-000000000001"), Guid.Parse("32000000-0000-0000-0000-000000000001"));
        var refRev = new ReferenceRevision(Guid.Parse("31000000-0000-0000-0000-000000000001"), Guid.Parse("33000000-0000-0000-0000-000000000001"));
        ReferenceKey R(string c) => new(refRev, c);
        ExactDecimal D(string s) => ExactDecimal.Parse(s);
        LatticeDecimal L(string s) => LatticeDecimal.Parse(s);

        var usd = R("usd"); var mmbtu = R("mmbtu"); var lot = R("lot"); var prod = R("on");
        var qty = new QuantitySpecification(mmbtu, R("gas"), R("energy"), mmbtu, R("energy"));
        var lotQty = new QuantitySpecification(lot, R("gas"), R("energy"), lot, R("count"));
        var quote = new QuoteSpecification(R("usd_mmbtu"), QuoteKind.Outright, usd, mmbtu, D("1"), D("0.001"), D("0.001"), D("0.001"), D("1000"));
        var optQuote = new QuoteSpecification(R("on_quote"), QuoteKind.Outright, usd, mmbtu, D("1"), D("0.0001"), D("0.0001"), D("0.0001"), D("1000"));
        var pUnit = PriceUnit.FromQuote(quote);

        var f1Spec = new FuturesSeriesSpecification(R("ng_v26"), mmbtu, usd, D("1"), D("0.001"), R("hub"), R("flat"), new(2026, 10, 1), new(2026, 11, 1), s1Exp.AddDays(25), lot, D("10000"), LotBasis.FixedTotal, at.AddMonths(-6), "physical");
        var f2Spec = new FuturesSeriesSpecification(R("ng_x26"), mmbtu, usd, D("1"), D("0.001"), R("hub"), R("flat"), new(2026, 11, 1), new(2026, 12, 1), s2Exp.AddDays(25), lot, D("10000"), LotBasis.FixedTotal, at.AddMonths(-6), "physical");
        var f1Ck = new ContractKey(defRev, Guid.Parse("34000000-0000-0000-0000-000000000001"));
        var f2Ck = new ContractKey(defRev, Guid.Parse("34000000-0000-0000-0000-000000000002"));
        var f1Mc = new MarketContract(f1Ck, ContractKind.Future, f1Spec.DeliveryFrom, f1Spec.DeliveryTo, f1Spec.LastTradingAt, f1Spec.Key);
        var f2Mc = new MarketContract(f2Ck, ContractKind.Future, f2Spec.DeliveryFrom, f2Spec.DeliveryTo, f2Spec.LastTradingAt, f2Spec.Key);
        var f1Sk = new SeriesKey(defRev, Guid.Parse("35000000-0000-0000-0000-000000000001"));
        var f2Sk = new SeriesKey(defRev, Guid.Parse("35000000-0000-0000-0000-000000000002"));
        var futCurveKey = new CurveKey(defRev, "ng_fut");
        var optCurveKey = new CurveKey(defRev, "ng_opt");

        var contracts = new List<MarketContract> { f1Mc, f2Mc };
        var series = new List<MarketSeries> { new(f1Sk, f1Ck, quote.Key, null), new(f2Sk, f2Ck, quote.Key, null) };
        var selections = new List<SelectedObservation>
        {
            new(new(f1Sk, InputUse.Variable), new(new(defRev.CatalogId, Guid.Parse("36000000-0000-0000-0000-000000000001")), f1Sk, R("src"), ObservationRole.DailySettlement, PublicationState.Final, at, D("4.000"))),
            new(new(f2Sk, InputUse.Variable), new(new(defRev.CatalogId, Guid.Parse("36000000-0000-0000-0000-000000000002")), f2Sk, R("src"), ObservationRole.DailySettlement, PublicationState.Final, at, D("4.500")))
        };

        var surfaceId = Guid.Parse("37000000-0000-0000-0000-000000000001");
        var p1 = new SmileParameters(L("0.40"), L("-0.10"), L("0.30"));
        var p2 = new SmileParameters(L("0.44"), L("-0.08"), L("0.25"));
        var black76 = OptionNumericalPolicies.Require(OptionNumericalPolicies.Black76);
        var volModel = VolModels.Require(VolModels.QuadraticLogMoneyness);
        var discount = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);

        var optContracts = new List<ContractKey>();
        var options = new List<FuturesOptionInstrument>();
        int idx = 10;
        foreach (var (slice, futSpec, futVal, smile, strikes) in new[]
        {
            (slice1, f1Spec, L("4.000"), p1, new[] { "3.500", "3.750", "4.000", "4.250", "4.500" }),
            (slice2, f2Spec, L("4.500"), p2, new[] { "4.000", "4.250", "4.500", "4.750", "5.000" })
        })
        {
            foreach (var strikeStr in strikes)
            {
                idx++;
                var strike = D(strikeStr);
                var right = LatticeDecimal.From(strike).CompareTo(futVal) < 0 ? OptionRight.Put : OptionRight.Call;
                var kLog = (LatticeDecimal.From(strike) / futVal).Ln();
                var targetVol = volModel.Evaluate(smile, kLog) + L("0.002");
                var terms = new FuturesOptionTerms(right, strike, slice.ExpiryAt, FuturesOptionTerms.European, "exercise_into_future");
                var rawPrice = FuturesOptionModels.UnitPrice(terms, futVal, targetVol, L("1"), at, black76, CancellationToken.None).ToExact();
                var settle = ExactDecimal.FromScaled((rawPrice.ScaledValue / 100_000_000_000_000L) * 100_000_000_000_000L);
                if (settle.CompareTo(D("0.001")) < 0) settle = D("0.001");

                var optSeriesKey = R($"opt_{slice.UnderlyingCode}_{idx}");
                var optSpec = new FuturesOptionSeriesSpecification(optSeriesKey, prod, futSpec.Key, terms, D("10000"), usd, lot, D("0.0001"),
                    "synthetic_auto_exercise_v1", false, null, FuturesOptionInstrument.PremiumPaidUpFront);
                var inst = new FuturesOptionInstrument(optSpec);
                options.Add(inst);

                var optCk = new ContractKey(defRev, new Guid(idx, 0, 0, 0, 0, 0, 0, 0, 0, 0, 31));
                var optSk = new SeriesKey(defRev, new Guid(idx, 0, 0, 0, 0, 0, 0, 0, 0, 0, 32));
                var obsId = new Guid(idx, 0, 0, 0, 0, 0, 0, 0, 0, 0, 33);
                contracts.Add(new MarketContract(optCk, ContractKind.FutureOption, futSpec.DeliveryFrom, futSpec.DeliveryTo, slice.ExpiryAt, optSeriesKey));
                optContracts.Add(optCk);
                series.Add(new MarketSeries(optSk, optCk, optQuote.Key, null));
                selections.Add(new SelectedObservation(new(optSk, InputUse.Variable),
                    new(new(defRev.CatalogId, obsId), optSk, R("src"), ObservationRole.DailySettlement, PublicationState.Final, at, settle)));
            }
        }

        var futCurve = new Curve(futCurveKey, quote.Key, R("hub"), R("flat"), new(SettlementKind.FutureSeries, null, null), CurveRule.Direct, [f1Ck, f2Ck], [], ObservationRole.DailySettlement, R("src"), null);
        var optCurve = new Curve(optCurveKey, optQuote.Key, R("hub"), R("flat"), new(SettlementKind.FutureSeries, null, null), CurveRule.Direct, [.. optContracts], [], ObservationRole.DailySettlement, R("src"), null);
        var model = new CurveModel(defRev, refRev, [qty, lotQty], [quote, optQuote], contracts, [futCurve, optCurve], [f1Spec, f2Spec], [], series);
        var snapshot = new MarketSnapshot(Guid.Parse("39000000-0000-0000-0000-000000000001"), defRev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [.. selections])
            .WithKnowledge(Guid.Parse("39000000-0000-0000-0000-000000000009"), at);
        var reqArr = options.SelectMany(o =>
        {
            var (u, s) = FuturesOptionPricing.Requests(model, o.Series, FuturesOptionPricing.DailySettlement);
            return new[] { u, s };
        }).Distinct().ToImmutableArray();
        var basis = model.Build(snapshot, reqArr);
        var heldIv = options.ToImmutableDictionary(o => o.Id,
            o => FuturesOptionPricing.Prepare(o, basis, snapshot, discount, FuturesOptionPricing.DailySettlement, black76, true, CancellationToken.None));
        var builtValues = basis.Values.ToDictionary(v => v.Request);
        var obsIds = options.SelectMany(o =>
        {
            var b = heldIv[o.Id];
            return builtValues[b.Underlying].Lineage.Select(x => x.Id).Concat(builtValues[b.Settlement].Lineage.Select(x => x.Id));
        }).ToImmutableHashSet();
        var expiries = options.GroupBy(o => (o.Series.Terms.ExpiryAt, o.Series.UnderlyingSeries.Code)).Select(g =>
        {
            var b = heldIv[g.First().Id];
            return new SurfaceExpiryInput(g.Key.ExpiryAt, g.Key.Code, b.BaseFutures) { DiscountToExpiry = b.DiscountToExpiry };
        }).ToImmutableArray();
        var surfSeries = options.Select(o =>
        {
            var b = heldIv[o.Id];
            return new SurfaceSeries(o.Series.Key.Code, o.Series.Terms.Right, o.Series.Terms.Strike, o.Series.Terms.ExpiryAt,
                o.Series.UnderlyingSeries.Code, b.BaseSettlement.ToExact(), FuturesOptionPricing.SolvedMode, b.Calibration.AnchorVolatility!.Value);
        }).ToImmutableArray();
        var surfResult = VolSurfaces.Build(volModel, expiries, surfSeries, D("0.25")) with
        {
            PlotInputs = new SurfacePlotInputs("USD/MMBtu", black76.Id, "log_moneyness", "exact"),
        };
        var anchorRef = new VolSurfaceAnchorRef(Guid.Parse("37000000-0000-0000-0000-000000000010"),
            Guid.Parse("37000000-0000-0000-0000-000000000011"), 1, surfaceId);
        var boundSurface = new BoundVolSurface(anchorRef, prod.Code, volModel.Id, black76.Id, at, surfResult, obsIds, false)
        {
            TransportWingRule = VolTransportWingRules.ModelContinuation,
        };
        var optionBindings = options.ToImmutableDictionary(o => o.Id,
            o => FuturesOptionPricing.PrepareFromSurface(o, basis, snapshot, discount, FuturesOptionPricing.DailySettlement, black76, true, boundSurface, CancellationToken.None));

        var bookId = Guid.Parse("38000000-0000-0000-0000-000000000001");
        var trades = options.Select((opt, n) => new Trade(
            new Guid(n + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 41),
            bookId,
            [new TradeInstrument(new Guid(n + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 42), opt, new Quantity(D("10"), lot))])).ToImmutableArray();
        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, discount)
        {
            OptionBindings = optionBindings
        };
        var portfolio = ValuationPortfolio.FromTrades(trades, setup);
        var baseScenario = ConnectedScenario.Base(basis.Graph.Plan, volatilityDynamics: VolSurfaceDynamics.StickyMoneynessModel);
        var connVal = ConnectedValuation.Prepare(baseScenario, snapshot);
        var prepared = RiskEngine.PrepareConnected(connVal, basis.PricingBindings, [portfolio], basis);

        var curveBumps = ImmutableArray.Create(
            new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(futCurveKey, f1Ck), pUnit, D("0.05"), ConnectedRiskBump.Convention),
            new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(futCurveKey, f2Ck), pUnit, D("0.05"), ConnectedRiskBump.Convention));

        var volBumps = ImmutableArray.Create(
            new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention),
            new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention) { Slice = slice1 },
            new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention) { Slice = slice2 },
            new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Relative, D("0.05"), ConnectedVolatilityBump.RelativeConvention),
            new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.03"), ConnectedVolatilityBump.ModelParameterConvention) { ModelId = VolModels.QuadraticLogMoneyness, ModelParameter = "b" },
            new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.05"), ConnectedVolatilityBump.ModelParameterConvention) { ModelId = VolModels.QuadraticLogMoneyness, ModelParameter = "c" },
            new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.03"), ConnectedVolatilityBump.ModelParameterConvention) { Slice = slice1, ModelId = VolModels.QuadraticLogMoneyness, ModelParameter = "b" },
            new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.05"), ConnectedVolatilityBump.ModelParameterConvention) { Slice = slice2, ModelId = VolModels.QuadraticLogMoneyness, ModelParameter = "c" });

        return (prepared, curveBumps, volBumps);
    }
}
