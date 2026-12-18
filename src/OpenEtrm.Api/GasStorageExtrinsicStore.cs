using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageExtrinsicRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid TradeId,
    [property: JsonRequired] string Model,
    JsonElement? Parameters,
    bool IncludeGreeks = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageValuationPolicyRecordRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid TradeId,
    [property: JsonRequired] int ExpectedRevision,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] string Model,
    JsonElement? Parameters);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageValuationPolicyHistoryRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid TradeId,
    int Offset = 0,
    int Limit = 25);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageValuationPolicyStatusRequest(
    [property: JsonRequired] Guid OperationId);

public sealed record GasStorageValuationPolicyReceipt(
    Guid OperationId,
    Guid TradeId,
    Guid PolicyId,
    int Revision,
    string Model,
    bool Changed);

internal sealed record RetainedGasStorageValuationPolicy(
    Guid InstrumentId,
    Guid PolicyId,
    int Revision,
    string Model,
    JsonElement? Parameters,
    string Reason,
    DateTimeOffset EffectiveAt,
    int PublicationOrder)
{
    internal bool IsExtrinsic => Model != GasStorageExtrinsicPolicy.PlanValuation;

    internal object ToView() => new
    {
        policyId = PolicyId,
        revision = Revision,
        model = Model,
        parameters = Parameters,
        reason = Reason,
        effectiveAt = EffectiveAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
        publicationOrder = PublicationOrder
    };
}

/// <summary>
/// Authorized storage valuation-policy persistence, Slice 8A volatility binding resolution,
/// and interactive extrinsic valuation / Greeks adapter for commercial gas storage (D576).
/// </summary>
public sealed class GasStorageExtrinsicStore(PreviewDatabase database)
{
    public const string PolicyConvention = "gas_storage_valuation_policy_v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly AmountFormat Display = new(6, CashTieRule.ToEven, false, true);
    private static readonly AmountFormat GreekDisplay = new(6, CashTieRule.ToEven, false, true);
    private Guid Catalog => database.Manifest.CatalogId;

    internal static object ModelDescriptors() => new object[]
    {
        new
        {
            model = GasStorageExtrinsicPolicy.PlanValuation,
            kind = "plan",
            dayCount = (string?)null,
            numericalPolicy = (string?)null
        },
        new
        {
            model = GasStorageExtrinsicPolicy.OneFactorTrinomialDp,
            kind = "extrinsic",
            dayCount = GasStorageExtrinsicPolicy.DayCountActual365,
            numericalPolicy = GasStorageExtrinsicPolicy.OneFactorNumericalPolicy,
            maxMeanReversionRate = GasStorageOneFactorTrinomialParameters.MaxMeanReversionRate.ToString()
        },
        new
        {
            model = GasStorageExtrinsicPolicy.TwoFactorLsmcModel,
            kind = "extrinsic",
            dayCount = GasStorageExtrinsicPolicy.DayCountActual365,
            numericalPolicy = GasStorageExtrinsicPolicy.TwoFactorNumericalPolicy,
            minPaths = GasStorageTwoFactorLsmcParameters.MinPaths,
            maxPaths = GasStorageTwoFactorLsmcParameters.MaxPaths,
            basisOrders = new[] { 1, 2 },
            maxMeanReversionRate = GasStorageTwoFactorLsmcParameters.MaxMeanReversionRate.ToString(),
            maxFactorWeight = GasStorageTwoFactorLsmcParameters.MaxFactorWeight.ToString()
        },
        new
        {
            model = GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel,
            kind = "extrinsic",
            dayCount = GasStorageExtrinsicPolicy.DayCountActual365,
            numericalPolicy = GasStorageExtrinsicPolicy.CsoNumericalPolicy,
            spreadOptionModels = new[] { GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.SpreadOptionBachelier },
            correlationPolicies = new[] { GasStorageExtrinsicPolicy.CorrelationExponentialDecay, GasStorageExtrinsicPolicy.CorrelationExplicitMatrix },
            basketPairingPolicies = new[] { GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity },
            maxCorrelationDecayRate = GasStorageRollingIntrinsicCsoParameters.MaxCorrelationDecayRate.ToString()
        }
    };

    internal static GasStorageExtrinsicPolicy ParseExtrinsicPolicy(string model, JsonElement? parameters)
    {
        if (string.IsNullOrWhiteSpace(model) || model == GasStorageExtrinsicPolicy.PlanValuation)
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Select one of the three supported stochastic gas storage models explicitly.");
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Supply the exact typed parameters object for the selected stochastic storage model.");

        static void RequireExactKeys(JsonElement el, params string[] expected)
        {
            var actual = el.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            if (actual.Count != expected.Length || !expected.All(actual.Contains))
                throw new MarketDataException("gas_storage_extrinsic_policy",
                    "Supply only the exact required parameters for the selected stochastic storage model.");
        }

        static ExactDecimal ParseDecimalField(JsonElement el, string name, string errorCode = "gas_storage_extrinsic_policy")
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String)
                throw new MarketDataException(errorCode, $"Supply exact decimal parameter '{name}'.");
            try { return ExactDecimal.Parse(prop.GetString()!); }
            catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or MarketDataException)
            {
                throw new MarketDataException(errorCode, $"Parameter '{name}' must be an exact decimal number.");
            }
        }

        static string ParseStringField(JsonElement el, string name, string errorCode = "gas_storage_extrinsic_policy")
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.GetString()))
                throw new MarketDataException(errorCode, $"Supply parameter '{name}' explicitly.");
            return prop.GetString()!;
        }

        static int ParseIntField(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var v))
                throw new MarketDataException("gas_storage_extrinsic_policy", $"Supply integer parameter '{name}'.");
            return v;
        }

        static long ParseLongField(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt64(out var v))
                throw new MarketDataException("gas_storage_extrinsic_policy", $"Supply integer parameter '{name}'.");
            return v;
        }

        GasStorageExtrinsicPolicy policy;
        switch (model)
        {
            case GasStorageExtrinsicPolicy.OneFactorTrinomialDp:
            {
                RequireExactKeys(obj, "inventoryStep", "meanReversionRate");
                var step = ParseDecimalField(obj, "inventoryStep", "gas_storage_step");
                var alpha = ParseDecimalField(obj, "meanReversionRate");
                policy = GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new(step, alpha));
                break;
            }
            case GasStorageExtrinsicPolicy.TwoFactorLsmcModel:
            {
                RequireExactKeys(obj, "inventoryStep", "meanReversionRate", "shortFactorWeight", "longFactorWeight",
                    "shortLongCorrelation", "pathCount", "seed", "basisOrder");
                var step = ParseDecimalField(obj, "inventoryStep", "gas_storage_step");
                var alpha = ParseDecimalField(obj, "meanReversionRate");
                var wS = ParseDecimalField(obj, "shortFactorWeight");
                var wL = ParseDecimalField(obj, "longFactorWeight");
                var rho = ParseDecimalField(obj, "shortLongCorrelation");
                var paths = ParseIntField(obj, "pathCount");
                var seed = ParseLongField(obj, "seed");
                var basis = ParseIntField(obj, "basisOrder");
                policy = GasStorageExtrinsicPolicy.ForTwoFactorLsmc(new(step, alpha, wS, wL, rho, paths, seed, basis));
                break;
            }
            case GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel:
            {
                RequireExactKeys(obj, "inventoryStep", "spreadOptionModel", "correlationPolicy",
                    "correlationDecayRate", "pairCorrelations", "basketPairingPolicy");
                var step = ParseDecimalField(obj, "inventoryStep", "gas_storage_step");
                var spreadModel = ParseStringField(obj, "spreadOptionModel");
                var corrPolicy = ParseStringField(obj, "correlationPolicy");
                var basketPolicy = ParseStringField(obj, "basketPairingPolicy");
                ExactDecimal? decay = null;
                ImmutableArray<GasStorageMonthPairCorrelation>? pairs = null;
                if (obj.TryGetProperty("correlationDecayRate", out var decayEl) && decayEl.ValueKind != JsonValueKind.Null)
                    decay = ParseDecimalField(obj, "correlationDecayRate");
                if (obj.TryGetProperty("pairCorrelations", out var pairsEl) && pairsEl.ValueKind != JsonValueKind.Null)
                {
                    if (pairsEl.ValueKind != JsonValueKind.Array)
                        throw new MarketDataException("gas_storage_extrinsic_correlation", "pairCorrelations must be an array.");
                    var list = ImmutableArray.CreateBuilder<GasStorageMonthPairCorrelation>();
                    foreach (var item in pairsEl.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                            throw new MarketDataException("gas_storage_extrinsic_correlation", "Each correlation pair must be an object.");
                        RequireExactKeys(item, "firstMonth", "secondMonth", "correlation");
                        var m1 = ParseMonth(ParseStringField(item, "firstMonth", "gas_storage_extrinsic_correlation"));
                        var m2 = ParseMonth(ParseStringField(item, "secondMonth", "gas_storage_extrinsic_correlation"));
                        var corr = ParseDecimalField(item, "correlation", "gas_storage_extrinsic_correlation");
                        list.Add(new(m1, m2, corr));
                    }
                    pairs = list.ToImmutable();
                }
                policy = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new(step, spreadModel, corrPolicy, decay, pairs, basketPolicy));
                break;
            }
            default:
                throw new MarketDataException("gas_storage_extrinsic_policy",
                    "Select a supported stochastic gas storage model explicitly.");
        }

        policy.Validate();
        return policy;
    }

    internal static async Task<ImmutableDictionary<Guid, RetainedGasStorageValuationPolicy>> ReadActivePolicies(
        NpgsqlConnection connection,
        Guid catalog,
        IEnumerable<Guid> instrumentIds,
        CancellationToken ct)
    {
        var ids = instrumentIds.Distinct().Order().ToArray();
        if (ids.Length == 0)
            return ImmutableDictionary<Guid, RetainedGasStorageValuationPolicy>.Empty;

        var map = ImmutableDictionary.CreateBuilder<Guid, RetainedGasStorageValuationPolicy>();
        foreach (var chunk in ids.Chunk(512))
        {
            await using var cmd = ScheduleStore.Command(
                connection,
                "SELECT security.read_gas_storage_valuation_policies($1,$2::uuid[])::text",
                catalog, chunk);
            var json = (string)(await cmd.ExecuteScalarAsync(ct))!;
            var arr = JsonSerializer.Deserialize<JsonElement>(json);
            foreach (var row in arr.EnumerateArray())
            {
                var instId = row.Id("instrumentId");
                JsonElement? paramEl = row.TryGetProperty("parameters", out var p) && p.ValueKind != JsonValueKind.Null
                    ? p.Clone()
                    : null;
                map[instId] = new RetainedGasStorageValuationPolicy(
                    instId,
                    row.Id("policyId"),
                    row.GetProperty("revision").GetInt32(),
                    row.Text("model"),
                    paramEl,
                    row.Text("reason"),
                    row.Instant("effectiveAt"),
                    row.GetProperty("publicationOrder").GetInt32());
            }
        }
        return map.ToImmutable();
    }

    internal static async Task<(GasStorageExtrinsicMarks? Marks, ResolvedPortfolioVolatilityMarket Resolved)> ResolveMarks(
        NpgsqlConnection connection,
        Guid catalog,
        PreviewData data,
        InputFrame frame,
        MarketSnapshot snapshot,
        DateOnly businessDate,
        GasStorageContract contract,
        FuturesOptionValuationPolicy? optionPolicy,
        ImmutableDictionary<(Guid DefinitionRevisionId, VolSurfaceProductRef Product), WorkerBoundVolSurface>? workerVolSurfaces,
        ImmutableDictionary<(Guid DefinitionRevisionId, string CurveCode), WorkerCurveVolBinding>? workerCurveVolBindings,
        CancellationToken ct)
    {
        var volRequests = ImmutableArray.CreateBuilder<(string Curve, DateOnly Month)>();
        var crossCurve = false;
        foreach (var day in contract.Days)
        {
            var month = new DateOnly(day.GasDay.OperatingDate.Year, day.GasDay.OperatingDate.Month, 1);
            volRequests.Add((day.Injection.Curve.Code, month));
            volRequests.Add((day.Withdrawal.Curve.Code, month));
            if (day.Injection.Curve != day.Withdrawal.Curve) crossCurve = true;
        }
        var distinctVols = volRequests.ToImmutable().Distinct().ToImmutableArray();
        var resolved = await PortfolioVolatilityMarket.Resolve(
            connection, catalog, data, frame, snapshot, businessDate,
            distinctVols, crossCurve, optionPolicy, workerVolSurfaces, workerCurveVolBindings, ct);

        var revision = data.DefinitionRevision;
        var volMarks = ImmutableArray.CreateBuilder<GasStorageMonthlyVolatilityMark>();
        foreach (var (curve, month) in distinctVols.OrderBy(r => r.Curve, StringComparer.Ordinal).ThenBy(r => r.Month))
        {
            if (!resolved.Volatilities.TryGetValue((curve, month), out var input))
                return (null, resolved);
            volMarks.Add(new GasStorageMonthlyVolatilityMark(new CurveKey(revision, curve), month, input));
        }

        var corrMarks = ImmutableArray.CreateBuilder<GasStorageCrossCurveCorrelationMark>();
        if (crossCurve)
        {
            var requiredCross = contract.Days
                .Where(d => d.Injection.Curve != d.Withdrawal.Curve)
                .Select(d =>
                {
                    var (first, second) = PortfolioVolatilityMarket.CanonicalPair(d.Injection.Curve.Code, d.Withdrawal.Curve.Code);
                    return (First: first, Second: second, Month: new DateOnly(d.GasDay.OperatingDate.Year, d.GasDay.OperatingDate.Month, 1));
                })
                .Distinct()
                .OrderBy(p => p.First, StringComparer.Ordinal)
                .ThenBy(p => p.Second, StringComparer.Ordinal)
                .ThenBy(p => p.Month)
                .ToArray();
            foreach (var req in requiredCross)
            {
                if (!resolved.Correlations.TryGetValue(req, out var corr))
                    return (null, resolved);
                corrMarks.Add(new GasStorageCrossCurveCorrelationMark(
                    new CurveKey(revision, req.First), new CurveKey(revision, req.Second), req.Month, corr.Correlation, corr.MarkId));
            }
        }

        return (new GasStorageExtrinsicMarks(volMarks.ToImmutable(), corrMarks.ToImmutable(), ExerciseMarks.HeldLogReturn), resolved);
    }

    internal static object VolatilitySourcesView(
        GasStorageContract contract,
        ResolvedPortfolioVolatilityMarket resolved)
    {
        var bindingsByCurve = resolved.CurveVolBindings.ToDictionary(b => b.CurveCode, StringComparer.Ordinal);
        var curves = contract.Days
            .SelectMany(d => new[] { d.Injection.Curve.Code, d.Withdrawal.Curve.Code })
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var months = contract.Days
            .Select(d => new DateOnly(d.GasDay.OperatingDate.Year, d.GasDay.OperatingDate.Month, 1))
            .Distinct()
            .Order()
            .ToArray();
        return curves.Select(curve =>
        {
            bindingsByCurve.TryGetValue(curve, out var binding);
            var mode = binding?.SourceMode ?? CurveVolatilityTermStructures.DirectCurveMarksMode;
            return new
            {
                curve,
                sourceMode = mode,
                productCode = binding?.Product?.Code,
                monthlyVolatilities = months.Select(m => new
                {
                    month = m.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    volatility = resolved.Volatilities.TryGetValue((curve, m), out var v) ? v.Value : null,
                    sourceKind = resolved.Volatilities.TryGetValue((curve, m), out var v2) ? v2.SourceKind : null
                }).ToArray()
            };
        }).ToArray();
    }

    private static object DetailView(
        Guid tradeId,
        GasStoragePosition position,
        GasStorageContract contract,
        GasStorageExtrinsicPolicy policy,
        GasStorageExtrinsicValuationDetail detail,
        ResolvedPortfolioVolatilityMarket resolved,
        object? greeks = null,
        GasStorageRemainingTermResult? slice = null) => new
    {
        tradeId,
        model = detail.Model,
        dayCount = policy.DayCount,
        numericalPolicy = policy.NumericalPolicy,
        measure = GasStoragePositions.ExtrinsicMeasure,
        measureLabel = GasStoragePositions.ExtrinsicMeasureLabel,
        currency = position.Terms.Text("currency"),
        unit = position.Terms.Text("unit"),
        inTerm = slice?.Started ?? false,
        actualsId = slice?.AppliedActuals?.Id,
        actualsRevision = slice?.AppliedActuals?.Revision,
        completedDayCount = slice?.CompletedDayCount ?? 0,
        inProgressDayCount = slice?.InProgressDayCount ?? 0,
        firstForwardGasDay = slice is { Started: true, RemainingDays.Length: > 0 }
            ? slice.RemainingDays[0].GasDay.OperatingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null,
        reconciledOpeningInventory = slice is { Started: true }
            ? slice.RemainingOpening.Inventory.ToQuantity(Display).Amount.ToString()
            : null,
        reconciledOpeningInventoryExact = slice is { Started: true }
            ? slice.RemainingOpening.Inventory.ToExactString()
            : null,
        totalPresentValue = detail.TotalPresentValue.Format(Display),
        totalPresentValueExact = detail.TotalPresentValue.ToExactString(),
        intrinsicPresentValue = detail.IntrinsicPresentValue.Format(Display),
        intrinsicPresentValueExact = detail.IntrinsicPresentValue.ToExactString(),
        extrinsicValue = detail.ExtrinsicValue.Format(Display),
        extrinsicValueExact = detail.ExtrinsicValue.ToExactString(),
        capacityChargePresentValue = detail.CapacityChargePresentValue.Format(Display),
        operatingPresentValue = detail.OperatingPresentValue.Format(Display),
        intrinsicOperatingPresentValue = detail.IntrinsicOperatingPresentValue.Format(Display),
        volatilitySources = VolatilitySourcesView(contract, resolved),
        expectedDays = detail.ExpectedDays.Select(d => new
        {
            gasDay = d.GasDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            opening = d.ExpectedOpeningInventory.ToString(),
            closing = d.ExpectedClosingInventory.ToString(),
            injection = d.ExpectedInjection.ToString(),
            withdrawal = d.ExpectedWithdrawal.ToString(),
            forwardInjectionPrice = d.ForwardInjectionPrice.ToString(),
            forwardWithdrawalPrice = d.ForwardWithdrawalPrice.ToString(),
            injectionVolatility = d.InjectionVolatility.ToString(),
            withdrawalVolatility = d.WithdrawalVolatility.ToString()
        }).ToArray(),
        csoBasket = detail.CsoBasket.Select(leg => new
        {
            injectionMonth = leg.InjectionMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            withdrawalMonth = leg.WithdrawalMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            allocatedQuantity = leg.AllocatedQuantity.ToString(),
            injectionForward = leg.InjectionForward.ToString(),
            withdrawalForward = leg.WithdrawalForward.ToString(),
            injectionVolatility = leg.InjectionVolatility.ToString(),
            withdrawalVolatility = leg.WithdrawalVolatility.ToString(),
            correlation = leg.Correlation.ToString(),
            yearsToExpiry = leg.YearsToExpiry.ToString(),
            optionUnitValue = leg.OptionUnitValue.ToString(),
            intrinsicUnitValue = leg.IntrinsicUnitValue.ToString(),
            timeUnitValue = leg.TimeUnitValue.ToString(),
            extrinsicContribution = leg.ExtrinsicContribution.ToString()
        }).ToArray(),
        greeks,
        work = detail.Work
    };

    private async Task<(PreviewData Data, InputFrame Frame)> ResolvePositionSource(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        GasStoragePosition position,
        CancellationToken ct)
    {
        var key = new CatalogueSource(position.Definition, position.Reference.CatalogId, position.Reference.RevisionId);
        var source = await MarketInputSelection.Resolve(database, c, frame, key, [(data, frame)], false, ct);
        MarketInputSelection.Require(source, frame, key);
        return source;
    }

    /// <summary>Interactive extrinsic storage evaluation (side-by-side comparison and optional Greeks; mutates nothing).</summary>
    public async Task<object> EvaluateExtrinsic(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        GasStorageExtrinsicRequest request,
        CancellationToken ct)
    {
        if (request is null || request.TradeId == Guid.Empty)
            throw new MarketDataException("gas_storage_terms", "Select an exact booked gas storage trade.");
        var position = await GasStoragePositions.Read(c, database.Manifest, [], [], ct, trades: [request.TradeId]) is [var pos]
            ? pos
            : throw new MarketDataException("gas_storage_unavailable", "The storage contract is not available under the selected context.");
        var source = await ResolvePositionSource(c, data, frame, position, ct);
        var fullContract = GasStoragePortfolio.Contract(source.Data, position);
        RetainedGasStorageActualsHead? actualsHead = null;
        if (fullContract.Opening.At <= source.Frame.At)
        {
            var heads = await GasStoragePortfolio.ReadActualsHeads(c, Catalog, [position.Binding], ct);
            heads.TryGetValue(position.Binding, out actualsHead);
        }
        var slice = GasStoragePortfolio.SliceForValuation(fullContract, position, source.Frame.At, actualsHead);
        if (slice.Matured || !slice.HasForwardDays)
            throw new MarketDataException("gas_storage_matured", GasStorageStore.Refusal("gas_storage_matured"));
        var contract = GasStoragePortfolio.RemainingContract(fullContract, slice);
        var policy = GasStorageInTerm.ProjectPolicyForRemainingTerm(fullContract.Days, slice.RemainingDays, ParseExtrinsicPolicy(request.Model, request.Parameters));
        var contextId = source.Frame.ContextId
            ?? throw new MarketDataException("gas_storage_market_context", "Extrinsic storage valuation requires a certified knowledge context.");
        var context = PinnedContext.Exact((await new KnowledgeResolver(Catalog).Read(c, contextId, ct)).Context);
        var businessDate = PublishedSchedules.ContextDate(context);
        var snapshot = MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame), contextId, SchedulePreview.ParseAt(context.KnownAt));
        var (marks, resolved) = await ResolveMarks(c, Catalog, source.Data, source.Frame, snapshot, businessDate, contract, null, null, null, ct);
        if (marks is null)
            throw new MarketDataException("gas_storage_extrinsic_marks",
                "Extrinsic storage valuation requires monthly curve volatility marks (and cross-curve correlations when curves differ).");
        var instrument = GasStorageExtrinsicInstrument.Compose(
            position.Binding, contract.Entitlement, contract.Opening, contract.Terminal,
            contract.Quote, contract.Payment, contract.Charges, contract.Days, policy, marks, slice.UncompletedDays);

        var discounting = new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted);
        var deps = instrument.DependenciesAt(snapshot);
        var purpose = request.IncludeGreeks
            ? CustomCurves.MarketPreparation.ScenarioUniverse
            : CustomCurves.MarketPreparation.ValuationDependencies;
        var market = await CustomCurves.PrepareMarket(
            c, database, source.Data, source.Frame, snapshot, context,
            [instrument], deps, purpose, ct, activePrices: []);
        var detail = instrument.EvaluateDetail(market.Valuation, market.Bindings, market.Authority, discounting, ct);

        object? greeks = null;
        if (request.IncludeGreeks)
        {
            greeks = ComputeInteractiveGreeks(source.Data, market, position, contract, instrument, resolved, discounting, ct);
        }

        return DetailView(request.TradeId, position, contract, policy, detail, resolved, greeks, slice);
    }

    /// <summary>Evaluates active extrinsic valuation detail for GET /gas-storage/get when an extrinsic policy is active.</summary>
    internal async Task<object?> TryReadActiveExtrinsicView(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        GasStoragePosition position,
        RetainedGasStorageValuationPolicy active,
        CancellationToken ct)
    {
        if (!active.IsExtrinsic)
            return null;
        var source = await ResolvePositionSource(c, data, frame, position, ct);
        var contextId = source.Frame.ContextId
            ?? throw new MarketDataException("gas_storage_market_context", "Extrinsic storage valuation requires a certified knowledge context.");
        var fullContract = GasStoragePortfolio.Contract(source.Data, position);
        RetainedGasStorageActualsHead? actualsHead = null;
        if (fullContract.Opening.At <= source.Frame.At)
        {
            var heads = await GasStoragePortfolio.ReadActualsHeads(c, Catalog, [position.Binding], ct);
            heads.TryGetValue(position.Binding, out actualsHead);
        }
        var slice = GasStoragePortfolio.SliceForValuation(fullContract, position, source.Frame.At, actualsHead);
        if (slice.Matured || !slice.HasForwardDays)
            throw new MarketDataException("gas_storage_matured", GasStorageStore.Refusal("gas_storage_matured"));
        var contract = GasStoragePortfolio.RemainingContract(fullContract, slice);
        var policy = GasStorageInTerm.ProjectPolicyForRemainingTerm(fullContract.Days, slice.RemainingDays, ParseExtrinsicPolicy(active.Model, active.Parameters));
        var context = PinnedContext.Exact((await new KnowledgeResolver(Catalog).Read(c, contextId, ct)).Context);
        var businessDate = PublishedSchedules.ContextDate(context);
        var snapshot = MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame), contextId, SchedulePreview.ParseAt(context.KnownAt));
        var (marks, resolved) = await ResolveMarks(c, Catalog, source.Data, source.Frame, snapshot, businessDate, contract, null, null, null, ct);
        if (marks is null)
            throw new MarketDataException("gas_storage_extrinsic_marks",
                "Extrinsic storage valuation requires monthly curve volatility marks (and cross-curve correlations when curves differ).");
        var instrument = GasStorageExtrinsicInstrument.Compose(
            position.Binding, contract.Entitlement, contract.Opening, contract.Terminal,
            contract.Quote, contract.Payment, contract.Charges, contract.Days, policy, marks, slice.UncompletedDays);
        var discounting = new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted);
        var deps = instrument.DependenciesAt(snapshot);
        var market = await CustomCurves.PrepareMarket(
            c, database, source.Data, source.Frame, snapshot, context,
            [instrument], deps, CustomCurves.MarketPreparation.ValuationDependencies, ct, activePrices: []);
        var detail = instrument.EvaluateDetail(market.Valuation, market.Bindings, market.Authority, discounting, ct);
        return DetailView(position.Trade, position, contract, policy, detail, resolved, greeks: null, slice);
    }

    private static string GreekRefusalMessage(MarketDataException ex) => ex.Code switch
    {
        "scenario_volatility" => "The symmetric 1% volatility down-bump falls at or below zero; base valuation is shown without this sensitivity.",
        "gas_storage_extrinsic_price" => "The symmetric price down-bump crosses zero for a log-normal model; base valuation is shown without this sensitivity.",
        "vol_surface_wing_refused" => "The shocked forward crosses the fitted surface wing boundary; base valuation is shown without this sensitivity.",
        _ => GasStorageStore.Refusal(ex.Code)
    };

    private static object ComputeInteractiveGreeks(
        PreviewData data,
        CustomCurves.PreparedMarket market,
        GasStoragePosition position,
        GasStorageContract contract,
        GasStorageExtrinsicInstrument instrument,
        ResolvedPortfolioVolatilityMarket resolved,
        ISideDiscounting discounting,
        CancellationToken ct)
    {
        var setup = new ValuationSetup(
            ValuationMeasure.PresentValue,
            ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            discounting);
        var portfolio = ValuationPortfolio.FromTrades(
            [new Trade(position.Trade, position.Book.Id("id"), [new TradeInstrument(position.Binding, instrument, instrument.UnitQuantity)])],
            setup);
        var prepared = RiskEngine.PrepareConnected(market.Valuation, market.Bindings, [portfolio], market.Authority, ct);

        // 1. Curve parallel Delta & Gamma (0.01 absolute quote bump per distinct curve).
        // Select each curve's public shock coordinate (MarketQuote for variable quotes, ComputedOutput for built/derived curves).
        var quoteUnit = PriceUnit.FromQuote(contract.Quote);
        var priceBumpSize = ExactDecimal.Parse("0.01");
        var distinctCurves = contract.Days
            .SelectMany(d => new[] { d.Injection.Curve, d.Withdrawal.Curve })
            .Distinct()
            .OrderBy(k => k.Code, StringComparer.Ordinal)
            .ToArray();
        var priceBumps = distinctCurves
            .Select(curve =>
            {
                var curvePoints = market.Valuation.Scenario.Plan.Points.Values
                    .Where(p => p.Key.Curve == curve)
                    .ToArray();
                var coordinate = curvePoints.Length > 0 && curvePoints.All(p => CurveRiskAxes.Public(p, CurveShockCoordinate.MarketQuote))
                    ? CurveShockCoordinate.MarketQuote
                    : CurveShockCoordinate.ComputedOutput;
                return new ConnectedRiskBump(
                    coordinate,
                    new ParallelCurveTarget(curve),
                    quoteUnit,
                    priceBumpSize,
                    ConnectedRiskBump.Convention);
            })
            .ToImmutableArray();

        // 2. Parallel volatility bump & monthly bucket/slice vega bumps (0.01 absolute vol bump = 1% vol point).
        // Aggregate all curves mapped to any shared volatility target (e.g. cross-curve storage sharing one ATM option surface).
        var volBumpSize = ExactDecimal.Parse("0.01");
        var distinctMonths = contract.Days
            .Select(d => new DateOnly(d.GasDay.OperatingDate.Year, d.GasDay.OperatingDate.Month, 1))
            .Distinct()
            .Order()
            .ToArray();

        var parallelTargetCurves = new Dictionary<Guid, List<string>>();
        var parallelOrder = new List<Guid>();
        var bucketEntries = new List<(ConnectedVolatilityBump Bump, List<string> Curves, string Month, string? SliceLabel)>();
        var sliceIndex = new Dictionary<(Guid SurfaceId, SurfaceSliceKey Slice), int>();
        var bucketIndex = new Dictionary<(Guid SurfaceId, DateOnly Month), int>();

        foreach (var curve in distinctCurves)
        {
            if (resolved.Volatilities.TryGetValue((curve.Code, distinctMonths[0]), out var sampleVol) &&
                sampleVol.SurfaceId is { } surfaceId)
            {
                if (!parallelTargetCurves.TryGetValue(surfaceId, out var pCurves))
                {
                    pCurves = [];
                    parallelTargetCurves[surfaceId] = pCurves;
                    parallelOrder.Add(surfaceId);
                }
                if (!pCurves.Contains(curve.Code, StringComparer.Ordinal))
                    pCurves.Add(curve.Code);
            }

            foreach (var month in distinctMonths)
            {
                if (!resolved.Volatilities.TryGetValue((curve.Code, month), out var mv) ||
                    mv.SurfaceId is not { } mSurfaceId)
                    continue;
                var monthText = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                if (mv.SourceKind == VolatilityInput.SurfaceAtmForwardSource && mv.Transport?.Slice is { } slice)
                {
                    var key = (mSurfaceId, slice);
                    if (sliceIndex.TryGetValue(key, out var idx))
                    {
                        if (!bucketEntries[idx].Curves.Contains(curve.Code, StringComparer.Ordinal))
                            bucketEntries[idx].Curves.Add(curve.Code);
                    }
                    else
                    {
                        sliceIndex[key] = bucketEntries.Count;
                        bucketEntries.Add((
                            new ConnectedVolatilityBump(mSurfaceId, VolSurfaceShockDefault.Absolute, volBumpSize, ConnectedVolatilityBump.AbsoluteConvention) { Slice = slice },
                            [curve.Code], monthText, slice.UnderlyingCode));
                    }
                }
                else
                {
                    var key = (mSurfaceId, month);
                    if (bucketIndex.TryGetValue(key, out var idx))
                    {
                        if (!bucketEntries[idx].Curves.Contains(curve.Code, StringComparer.Ordinal))
                            bucketEntries[idx].Curves.Add(curve.Code);
                    }
                    else
                    {
                        bucketIndex[key] = bucketEntries.Count;
                        bucketEntries.Add((
                            new ConnectedVolatilityBump(mSurfaceId, VolSurfaceShockDefault.Absolute, volBumpSize, ConnectedVolatilityBump.AbsoluteConvention) { BucketMonth = month },
                            [curve.Code], monthText, null));
                    }
                }
            }
        }

        var parallelVolBumps = parallelOrder
            .Select(id => new ConnectedVolatilityBump(id, VolSurfaceShockDefault.Absolute, volBumpSize, ConnectedVolatilityBump.AbsoluteConvention))
            .ToImmutableArray();

        var curveGreeks = new List<object>();
        var parallelVegas = new List<object>();
        var monthlyVegas = new List<object>();
        var refusals = new List<object>();

        // Run parallel price + vol bumps together on the fast path; on any boundary refusal (e.g. vol <= 0.01 or forward <= 0.01),
        // isolate per-target so unaffected Greeks still return and base valuation is never aborted!
        try
        {
            var parallelRun = RiskEngine.CalculateExact(prepared, priceBumps, parallelVolBumps, RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings);
            var parallelGroup = parallelRun.Groups.Single();
            for (var i = 0; i < parallelGroup.Factors.Length; i++)
            {
                var vals = parallelGroup.Factors[i].Totals.Single().Values;
                curveGreeks.Add(new
                {
                    curve = distinctCurves[i].Code,
                    bumpSize = priceBumpSize.ToString(),
                    delta = vals.Delta.Value.Format(GreekDisplay),
                    gamma = vals.Gamma.Value.Format(GreekDisplay),
                    upPnl = vals.UpPnl.Format(GreekDisplay),
                    downPnl = vals.DownPnl.Format(GreekDisplay)
                });
            }
            for (var i = 0; i < parallelGroup.VolatilityFactors.Length; i++)
            {
                var affected = parallelTargetCurves[parallelOrder[i]];
                var vals = parallelGroup.VolatilityFactors[i].Totals.Single().Values;
                parallelVegas.Add(new
                {
                    curve = string.Join(" / ", affected),
                    curves = affected.ToArray(),
                    month = (string?)null,
                    underlyingCode = (string?)null,
                    bumpSize = volBumpSize.ToString(),
                    vega = vals.Sensitivity.Value.Format(GreekDisplay),
                    upPnl = vals.UpPnl.Format(GreekDisplay),
                    downPnl = vals.DownPnl.Format(GreekDisplay)
                });
            }
        }
        catch (MarketDataException)
        {
            for (var i = 0; i < priceBumps.Length; i++)
            {
                try
                {
                    var single = RiskEngine.CalculateExact(prepared, [priceBumps[i]], [], RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings);
                    var vals = single.Groups.Single().Factors[0].Totals.Single().Values;
                    curveGreeks.Add(new
                    {
                        curve = distinctCurves[i].Code,
                        bumpSize = priceBumpSize.ToString(),
                        delta = vals.Delta.Value.Format(GreekDisplay),
                        gamma = vals.Gamma.Value.Format(GreekDisplay),
                        upPnl = vals.UpPnl.Format(GreekDisplay),
                        downPnl = vals.DownPnl.Format(GreekDisplay)
                    });
                }
                catch (MarketDataException ex)
                {
                    refusals.Add(new { target = distinctCurves[i].Code, kind = "price", code = ex.Code, message = GreekRefusalMessage(ex) });
                }
            }
            for (var i = 0; i < parallelVolBumps.Length; i++)
            {
                var affected = parallelTargetCurves[parallelOrder[i]];
                try
                {
                    var single = RiskEngine.CalculateExact(prepared, [], [parallelVolBumps[i]], RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings);
                    var vals = single.Groups.Single().VolatilityFactors[0].Totals.Single().Values;
                    parallelVegas.Add(new
                    {
                        curve = string.Join(" / ", affected),
                        curves = affected.ToArray(),
                        month = (string?)null,
                        underlyingCode = (string?)null,
                        bumpSize = volBumpSize.ToString(),
                        vega = vals.Sensitivity.Value.Format(GreekDisplay),
                        upPnl = vals.UpPnl.Format(GreekDisplay),
                        downPnl = vals.DownPnl.Format(GreekDisplay)
                    });
                }
                catch (MarketDataException ex)
                {
                    refusals.Add(new { target = string.Join(" / ", affected), kind = "parallel_vega", code = ex.Code, message = GreekRefusalMessage(ex) });
                }
            }
        }

        if (bucketEntries.Count > 0)
        {
            var allBuckets = bucketEntries.Select(e => e.Bump).ToImmutableArray();
            try
            {
                var bucketRun = RiskEngine.CalculateExact(prepared, [], allBuckets, RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings);
                var bucketGroup = bucketRun.Groups.Single();
                for (var i = 0; i < bucketGroup.VolatilityFactors.Length; i++)
                {
                    var meta = bucketEntries[i];
                    var vals = bucketGroup.VolatilityFactors[i].Totals.Single().Values;
                    monthlyVegas.Add(new
                    {
                        curve = string.Join(" / ", meta.Curves),
                        curves = meta.Curves.ToArray(),
                        month = meta.Month,
                        underlyingCode = meta.SliceLabel,
                        bumpSize = volBumpSize.ToString(),
                        vega = vals.Sensitivity.Value.Format(GreekDisplay),
                        upPnl = vals.UpPnl.Format(GreekDisplay),
                        downPnl = vals.DownPnl.Format(GreekDisplay)
                    });
                }
            }
            catch (MarketDataException)
            {
                for (var i = 0; i < bucketEntries.Count; i++)
                {
                    var meta = bucketEntries[i];
                    try
                    {
                        var single = RiskEngine.CalculateExact(prepared, [], [meta.Bump], RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings);
                        var vals = single.Groups.Single().VolatilityFactors[0].Totals.Single().Values;
                        monthlyVegas.Add(new
                        {
                            curve = string.Join(" / ", meta.Curves),
                            curves = meta.Curves.ToArray(),
                            month = meta.Month,
                            underlyingCode = meta.SliceLabel,
                            bumpSize = volBumpSize.ToString(),
                            vega = vals.Sensitivity.Value.Format(GreekDisplay),
                            upPnl = vals.UpPnl.Format(GreekDisplay),
                            downPnl = vals.DownPnl.Format(GreekDisplay)
                        });
                    }
                    catch (MarketDataException ex)
                    {
                        refusals.Add(new { target = $"{string.Join(" / ", meta.Curves)} ({meta.Month})", kind = "monthly_vega", code = ex.Code, message = GreekRefusalMessage(ex) });
                    }
                }
            }
        }

        return new
        {
            priceBumpSize = priceBumpSize.ToString(),
            volatilityBumpSize = volBumpSize.ToString(),
            priceUnit = data.PriceUnit(distinctCurves[0].Code),
            currency = position.Terms.Text("currency"),
            curves = curveGreeks,
            parallelVegas,
            monthlyVegas,
            refusals
        };
    }

    private static string PolicyCommand(GasStorageValuationPolicyRecordRequest r) =>
        JsonSerializer.Serialize(new
        {
            r.OperationId,
            convention = PolicyConvention,
            r.TradeId,
            r.ExpectedRevision,
            r.Reason,
            r.Model,
            parameters = r.Parameters is { ValueKind: not JsonValueKind.Undefined } p ? (object)p : null
        }, Json);

    private static void RequireWriteContext(FuturesReadRequest context)
    {
        if (context is null || context.SnapshotId == Guid.Empty || context.Convention != GasStorageStore.Convention ||
            context.KnowledgeMode != "current" || context.ContextId is not null)
            throw new MarketDataException("historical_read_only", "Select the working financial snapshot under the gas storage convention.");
    }

    public async Task<GasStorageValuationPolicyReceipt?> PreparePolicy(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        GasStorageValuationPolicyRecordRequest request,
        CancellationToken ct)
    {
        RequireWriteContext(request.Context);
        if (request.OperationId == Guid.Empty || request.TradeId == Guid.Empty || string.IsNullOrWhiteSpace(request.Reason))
            throw new MarketDataException("gas_storage_input", "Supply the complete valuation policy command.");

        var cmdJson = PolicyCommand(request);
        await using (var replayCmd = ScheduleStore.Command(c, "SELECT security.gas_storage_valuation_policy_replay($1,$2::jsonb)::text", Catalog, cmdJson))
        {
            if (await replayCmd.ExecuteScalarAsync(ct) is string text)
                return JsonSerializer.Deserialize<GasStorageValuationPolicyReceipt>(text, Json);
        }

        var position = await GasStoragePositions.Read(c, database.Manifest, [], [], ct, trades: [request.TradeId]) is [var pos]
            ? pos
            : throw new MarketDataException("gas_storage_unavailable", "The storage contract is not available under the selected context.");
        var source = await ResolvePositionSource(c, data, frame, position, ct);
        var contract = GasStoragePortfolio.Contract(source.Data, position);
        if (contract.Opening.At <= source.Frame.At)
            throw new MarketDataException("gas_storage_started", "A started storage term needs recorded flows and inventory, which this profile does not own.");

        if (request.Model == GasStorageExtrinsicPolicy.PlanValuation)
        {
            if (request.Parameters is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined })
                throw new MarketDataException("gas_storage_extrinsic_policy",
                    "Deterministic plan valuation takes no stochastic parameters.");
        }
        else
        {
            var policy = ParseExtrinsicPolicy(request.Model, request.Parameters);
            // Validate step fuel-compatibility, terminal feasibility, and explicit CSO month pairs / PSD eagerly via Compose!
            _ = GasStorageExtrinsicInstrument.Compose(
                position.Binding, contract.Entitlement, contract.Opening, contract.Terminal,
                contract.Quote, contract.Payment, contract.Charges, contract.Days, policy, marks: null);
        }
        return null;
    }

    public async Task<GasStorageValuationPolicyReceipt> SavePolicy(
        NpgsqlConnection c,
        InputFrame frame,
        GasStorageValuationPolicyRecordRequest request,
        CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(
            c,
            "SELECT security.record_gas_storage_valuation_policy($1,$2::jsonb,$3)::text",
            Catalog, PolicyCommand(request), frame.At);
        var text = (string?)await cmd.ExecuteScalarAsync(ct);
        return text is not null
            ? JsonSerializer.Deserialize<GasStorageValuationPolicyReceipt>(text, Json)!
            : throw new MarketDataException("gas_storage_terms", "Recording the valuation policy returned no outcome.");
    }

    public async Task<JsonElement> PolicyHistory(
        NpgsqlConnection c,
        GasStorageValuationPolicyHistoryRequest request,
        CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(
            c,
            "SELECT security.gas_storage_valuation_policy_history($1,$2,$3,$4)::text",
            Catalog, request.TradeId, request.Offset, request.Limit);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement?> PolicyStatus(
        NpgsqlConnection c,
        GasStorageValuationPolicyStatusRequest request,
        CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(
            c,
            "SELECT security.gas_storage_valuation_policy_status($1,$2)::text",
            Catalog, request.OperationId);
        return await cmd.ExecuteScalarAsync(ct) is string text
            ? JsonSerializer.Deserialize<JsonElement>(text)
            : null;
    }

    private static DateOnly ParseMonth(string text)
    {
        if (!DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
            throw new MarketDataException("gas_storage_extrinsic_correlation", "Supply inter-month correlation months in yyyy-MM format.");
        return month;
    }
}
