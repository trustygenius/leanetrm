using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatteryExtrinsicRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid TradeId,
    [property: JsonRequired] string Model,
    JsonElement? Parameters,
    bool IncludeGreeks = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatteryValuationPolicyRecordRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid TradeId,
    [property: JsonRequired] int ExpectedRevision,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] string Model,
    JsonElement? Parameters);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatteryValuationPolicyHistoryRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid TradeId,
    int Offset = 0,
    int Limit = 25);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatteryValuationPolicyStatusRequest(
    [property: JsonRequired] Guid OperationId);

public sealed record BatteryValuationPolicyReceipt(
    Guid OperationId,
    Guid TradeId,
    Guid PolicyId,
    int Revision,
    string Model,
    bool Changed);

internal sealed record RetainedBatteryValuationPolicy(
    Guid InstrumentId,
    Guid PolicyId,
    int Revision,
    string Model,
    JsonElement? Parameters,
    string Reason,
    DateTimeOffset EffectiveAt,
    int PublicationOrder)
{
    internal bool IsExtrinsic => Model != BatteryExtrinsicPolicy.SuppliedPlan;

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

internal sealed record ResolvedBatteryContract(
    BatteryResource Resource,
    BatteryState OpeningState,
    ExactDecimal OpeningSocMwh,
    ExactDecimal OpeningThroughputMwh,
    BatteryTerminalConstraint Terminal,
    BatteryThroughputConstraint Throughput,
    ImmutableArray<BatteryDispatchInterval> SuppliedDispatch,
    QuantitySpecification RightQuantity,
    QuoteSpecification DischargeQuote,
    QuoteSpecification ChargeQuote,
    ExactDecimal VariableCostPerMwh,
    ImmutableArray<BatteryExtrinsicIntervalSpec> Intervals,
    ImmutableArray<BatteryFixedFeeItem> FixedFees,
    string CurrencyLabel,
    string DischargeUnitLabel,
    string ChargeUnitLabel);

/// <summary>
/// Authorized battery storage valuation-policy persistence, Slice 8A volatility and dual-curve
/// correlation binding resolution, and interactive extrinsic valuation / Greeks adapter
/// (D512 Increment 8 Slice 8D / D579).
/// </summary>
public sealed class BatteryExtrinsicStore(PreviewDatabase database)
{
    public const string PolicyConvention = "battery_valuation_policy_v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly AmountFormat Display = new(6, CashTieRule.ToEven, false, true);
    private static readonly AmountFormat GreekDisplay = new(6, CashTieRule.ToEven, false, true);
    private static readonly ExactDecimal One = ExactDecimal.Parse("1");
    private static readonly ExactDecimal MinusOne = ExactDecimal.Parse("-1");
    private Guid Catalog => database.Manifest.CatalogId;

    internal static string Refusal(string code) => code switch
    {
        "battery_extrinsic_input" => "Supply a complete battery valuation policy command with exact trade, revision, reason and typed parameters.",
        "battery_request_conflict" => "This request identity was already used for a different battery valuation policy command. Recover its outcome or send a new request.",
        "battery_policy_stale" => "The battery valuation policy changed since it was read. Reload the contract and record again.",
        "battery_policy_time" => "The effective time cannot precede the latest recorded battery valuation policy revision.",
        "battery_extrinsic_kind" => "Extrinsic battery storage valuation applies only to battery power operating rights.",
        "battery_extrinsic_policy" => "Select a supported stochastic battery valuation model and supply all required model and cycling degradation parameters explicitly.",
        "battery_extrinsic_correlation" => "1-factor arithmetic OU lattice DP requires identical charge and discharge curves or perfect cross-curve correlation (rho = 1). Select 2-factor LSMC or Rolling Intrinsic + Spread Basket for imperfectly correlated dual-curve contracts.",
        "battery_extrinsic_terms" => "Extrinsic battery valuation requires a booked battery operating right with at least one floating market power curve and coherent quote/payment terms.",
        "battery_extrinsic_marks" => "Extrinsic battery valuation requires monthly volatility marks (or certified ATM surface bindings) for every floating power curve, plus monthly cross-curve correlation marks when charge and discharge curves differ.",
        "battery_extrinsic_price" => "Stochastic battery models calibrated to relative log-return volatility marks require strictly positive forward power prices on every floating interval (1-factor arithmetic OU supports negative realized spot prices natively).",
        "battery_extrinsic_infeasible" => "No physically admissible state-of-charge trajectory on this grid satisfies the battery's opening state, power limits, efficiencies, throughput cap and terminal bounds.",
        "battery_extrinsic_work" => "The selected state-of-charge levels, throughput levels, path count or horizon exceeds the battery valuation work budget.",
        "battery_extrinsic_numeric" => "The stochastic battery solver exceeded its finite numerical range for the selected inputs.",
        "battery_quantity" => "A battery storage right is one exclusive right bound exactly once.",
        "operating_delivery_lifecycle" => "The battery horizon has started; extrinsic valuation applies only to unstarted horizons.",
        "operating_position_unavailable" => "The selected battery operating right is not available under the current context and physical permissions.",
        "operating_booking_denied" => "Current authority does not permit reading or recording this battery valuation policy.",
        _ => "The battery extrinsic valuation request could not be completed under the selected context."
    };

    internal static object ModelDescriptors() => new object[]
    {
        new
        {
            model = BatteryExtrinsicPolicy.SuppliedPlan,
            kind = "supplied_plan",
            dayCount = (string?)null,
            numericalPolicy = (string?)null
        },
        new
        {
            model = BatteryExtrinsicPolicy.OneFactorOuLatticeDp,
            kind = "extrinsic",
            dayCount = BatteryExtrinsicPolicy.DayCountActual365,
            numericalPolicy = BatteryExtrinsicPolicy.OneFactorOuNumericalPolicy,
            maxMeanReversionRate = BatteryOneFactorOuLatticeParameters.MaxMeanReversionRate.ToString(),
            minSocLevels = BatteryOneFactorOuLatticeParameters.MinSocLevels,
            maxSocLevels = BatteryOneFactorOuLatticeParameters.MaxSocLevels,
            minThroughputLevels = BatteryOneFactorOuLatticeParameters.MinThroughputLevels,
            maxThroughputLevels = BatteryOneFactorOuLatticeParameters.MaxThroughputLevels,
            degradationModes = new[] { BatteryDegradationPolicy.None, BatteryDegradationPolicy.LinearThroughput },
            degradationBases = new[]
            {
                BatteryDegradationPolicy.BasisGridThroughput,
                BatteryDegradationPolicy.BasisDischargedEnergy,
                BatteryDegradationPolicy.BasisFullCycleEquivalent
            },
            degradationValuationModes = new[]
            {
                BatteryDegradationPolicy.ValuationDeductFromPv,
                BatteryDegradationPolicy.ValuationDispatchHurdleOnly
            },
            maxDegradationCostPerMwh = BatteryDegradationPolicy.MaxCostPerMwh.ToString()
        },
        new
        {
            model = BatteryExtrinsicPolicy.TwoFactorLsmcModel,
            kind = "extrinsic",
            dayCount = BatteryExtrinsicPolicy.DayCountActual365,
            numericalPolicy = BatteryExtrinsicPolicy.TwoFactorLsmcNumericalPolicy,
            maxMeanReversionRate = BatteryTwoFactorLsmcParameters.MaxMeanReversionRate.ToString(),
            maxFactorWeight = BatteryTwoFactorLsmcParameters.MaxFactorWeight.ToString(),
            minSocLevels = BatteryTwoFactorLsmcParameters.MinSocLevels,
            maxSocLevels = BatteryTwoFactorLsmcParameters.MaxSocLevels,
            minThroughputLevels = BatteryTwoFactorLsmcParameters.MinThroughputLevels,
            maxThroughputLevels = BatteryTwoFactorLsmcParameters.MaxThroughputLevels,
            minPaths = BatteryTwoFactorLsmcParameters.MinPaths,
            maxPaths = BatteryTwoFactorLsmcParameters.MaxPaths,
            basisOrders = new[] { 1, 2 },
            degradationModes = new[] { BatteryDegradationPolicy.None, BatteryDegradationPolicy.LinearThroughput },
            degradationBases = new[]
            {
                BatteryDegradationPolicy.BasisGridThroughput,
                BatteryDegradationPolicy.BasisDischargedEnergy,
                BatteryDegradationPolicy.BasisFullCycleEquivalent
            },
            degradationValuationModes = new[]
            {
                BatteryDegradationPolicy.ValuationDeductFromPv,
                BatteryDegradationPolicy.ValuationDispatchHurdleOnly
            },
            maxDegradationCostPerMwh = BatteryDegradationPolicy.MaxCostPerMwh.ToString()
        },
        new
        {
            model = BatteryExtrinsicPolicy.RollingIntrinsicSpreadModel,
            kind = "extrinsic",
            dayCount = BatteryExtrinsicPolicy.DayCountActual365,
            numericalPolicy = BatteryExtrinsicPolicy.RollingIntrinsicNumericalPolicy,
            minSocLevels = BatteryRollingIntrinsicSpreadParameters.MinSocLevels,
            maxSocLevels = BatteryRollingIntrinsicSpreadParameters.MaxSocLevels,
            minThroughputLevels = BatteryRollingIntrinsicSpreadParameters.MinThroughputLevels,
            maxThroughputLevels = BatteryRollingIntrinsicSpreadParameters.MaxThroughputLevels,
            spreadOptionModels = new[]
            {
                BatteryRollingIntrinsicSpreadParameters.BachelierNormal,
                BatteryRollingIntrinsicSpreadParameters.KirkLognormal
            },
            maxCorrelationDecayPerHour = BatteryRollingIntrinsicSpreadParameters.MaxDecayPerHour.ToString(),
            basketPairingPolicies = new[] { BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope },
            degradationModes = new[] { BatteryDegradationPolicy.None, BatteryDegradationPolicy.LinearThroughput },
            degradationBases = new[]
            {
                BatteryDegradationPolicy.BasisGridThroughput,
                BatteryDegradationPolicy.BasisDischargedEnergy,
                BatteryDegradationPolicy.BasisFullCycleEquivalent
            },
            degradationValuationModes = new[]
            {
                BatteryDegradationPolicy.ValuationDeductFromPv,
                BatteryDegradationPolicy.ValuationDispatchHurdleOnly
            },
            maxDegradationCostPerMwh = BatteryDegradationPolicy.MaxCostPerMwh.ToString()
        }
    };

    internal static BatteryExtrinsicPolicy ParseExtrinsicPolicy(string model, JsonElement? parameters)
    {
        if (string.IsNullOrWhiteSpace(model) || model == BatteryExtrinsicPolicy.SuppliedPlan)
            throw new MarketDataException("battery_extrinsic_policy",
                "Select one of the three supported stochastic battery models explicitly.");
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            throw new MarketDataException("battery_extrinsic_policy",
                "Supply the exact typed parameters object for the selected stochastic battery model.");

        static void RequireExactKeys(JsonElement el, params string[] expected)
        {
            var actual = el.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            if (actual.Count != expected.Length || !expected.All(actual.Contains))
                throw new MarketDataException("battery_extrinsic_policy",
                    "Supply only the exact required parameters for the selected stochastic battery model.");
        }

        static ExactDecimal ParseDecimalField(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String)
                throw new MarketDataException("battery_extrinsic_policy", $"Supply exact decimal parameter '{name}'.");
            try { return ExactDecimal.Parse(prop.GetString()!); }
            catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or MarketDataException)
            {
                throw new MarketDataException("battery_extrinsic_policy", $"Parameter '{name}' must be an exact decimal number.");
            }
        }

        static string ParseStringField(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.GetString()))
                throw new MarketDataException("battery_extrinsic_policy", $"Supply explicit string parameter '{name}'.");
            return prop.GetString()!;
        }

        static int ParseIntField(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var v))
                throw new MarketDataException("battery_extrinsic_policy", $"Supply integer parameter '{name}'.");
            return v;
        }

        static long ParseLongField(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt64(out var v))
                throw new MarketDataException("battery_extrinsic_policy", $"Supply integer parameter '{name}'.");
            return v;
        }

        static BatteryDegradationPolicy ParseDegradation(JsonElement el)
        {
            if (!el.TryGetProperty("degradation", out var degEl) || degEl.ValueKind != JsonValueKind.Object)
                throw new MarketDataException("battery_extrinsic_policy", "Supply an explicit cycling degradation policy object.");
            var mode = ParseStringField(degEl, "mode");
            if (mode == BatteryDegradationPolicy.None)
            {
                RequireExactKeys(degEl, "mode");
                return BatteryDegradationPolicy.NoDegradation();
            }
            if (mode == BatteryDegradationPolicy.LinearThroughput)
            {
                RequireExactKeys(degEl, "mode", "costPerMwh", "basis", "valuationMode");
                return BatteryDegradationPolicy.Linear(
                    ParseDecimalField(degEl, "costPerMwh"),
                    ParseStringField(degEl, "basis"),
                    ParseStringField(degEl, "valuationMode"));
            }
            throw new MarketDataException("battery_extrinsic_policy",
                "Select an explicit battery cycling degradation policy (none_v1 or linear_throughput_v1).");
        }

        BatteryExtrinsicPolicy policy = model switch
        {
            BatteryExtrinsicPolicy.OneFactorOuLatticeDp => BuildOneFactor(obj),
            BatteryExtrinsicPolicy.TwoFactorLsmcModel => BuildTwoFactorLsmc(obj),
            BatteryExtrinsicPolicy.RollingIntrinsicSpreadModel => BuildRolling(obj),
            _ => throw new MarketDataException("battery_extrinsic_policy",
                "Select a supported stochastic battery valuation model explicitly.")
        };

        policy.Validate();
        return policy;

        static BatteryExtrinsicPolicy BuildOneFactor(JsonElement el)
        {
            RequireExactKeys(el, "meanReversionRate", "socLevels", "throughputLevels", "degradation");
            return BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(
                ParseDecimalField(el, "meanReversionRate"),
                ParseIntField(el, "socLevels"),
                ParseIntField(el, "throughputLevels"),
                ParseDegradation(el)));
        }

        static BatteryExtrinsicPolicy BuildTwoFactorLsmc(JsonElement el)
        {
            RequireExactKeys(el,
                "shortMeanReversionRate", "longMeanReversionRate",
                "shortFactorWeight", "longFactorWeight", "shortLongCorrelation",
                "socLevels", "throughputLevels", "pathCount", "seed", "basisOrder", "degradation");
            return BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(
                ParseDecimalField(el, "shortMeanReversionRate"),
                ParseDecimalField(el, "longMeanReversionRate"),
                ParseDecimalField(el, "shortFactorWeight"),
                ParseDecimalField(el, "longFactorWeight"),
                ParseDecimalField(el, "shortLongCorrelation"),
                ParseIntField(el, "socLevels"),
                ParseIntField(el, "throughputLevels"),
                ParseIntField(el, "pathCount"),
                ParseLongField(el, "seed"),
                ParseIntField(el, "basisOrder"),
                ParseDegradation(el)));
        }

        static BatteryExtrinsicPolicy BuildRolling(JsonElement el)
        {
            RequireExactKeys(el,
                "socLevels", "throughputLevels", "spreadOptionModel",
                "correlationDecayRatePerHour", "basketPairingPolicy", "degradation");
            return BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(
                ParseIntField(el, "socLevels"),
                ParseIntField(el, "throughputLevels"),
                ParseStringField(el, "spreadOptionModel"),
                ParseDecimalField(el, "correlationDecayRatePerHour"),
                ParseStringField(el, "basketPairingPolicy"),
                ParseDegradation(el)));
        }
    }

    internal static async Task<ImmutableDictionary<Guid, RetainedBatteryValuationPolicy>> ReadActivePolicies(
        NpgsqlConnection connection,
        Guid catalog,
        IEnumerable<Guid> instrumentIds,
        CancellationToken ct)
    {
        var ids = instrumentIds.Distinct().Order().ToArray();
        if (ids.Length == 0)
            return ImmutableDictionary<Guid, RetainedBatteryValuationPolicy>.Empty;

        var map = ImmutableDictionary.CreateBuilder<Guid, RetainedBatteryValuationPolicy>();
        foreach (var chunk in ids.Chunk(512))
        {
            await using var cmd = ScheduleStore.Command(
                connection,
                "SELECT security.read_battery_valuation_policies($1,$2::uuid[])::text",
                catalog, chunk);
            var json = (string)(await cmd.ExecuteScalarAsync(ct))!;
            var arr = JsonSerializer.Deserialize<JsonElement>(json);
            foreach (var row in arr.EnumerateArray())
            {
                var instId = row.Id("instrumentId");
                JsonElement? paramEl = row.TryGetProperty("parameters", out var p) && p.ValueKind != JsonValueKind.Null
                    ? p.Clone()
                    : null;
                map[instId] = new RetainedBatteryValuationPolicy(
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

    private static DateTimeOffset MonthlyPaymentAt(DeliveryInterval interval, PaymentRule rule)
    {
        var monthEnd = new DateOnly(interval.OperatingDate.Year, interval.OperatingDate.Month, 1).AddMonths(1).AddDays(-1);
        return new DateTimeOffset(monthEnd.AddDays(rule.Days!.Value).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
    }

    private static (CurveRequest? Curve, ExactDecimal? Fixed) ResolvePriceLeg(
        PreviewData data,
        InputFrame frame,
        StructuredPowerPriceInput price,
        QuoteSpecification quote,
        DeliveryInterval[] grid,
        string legLabel)
    {
        if (price.Mode == "fixed")
        {
            if (price.FixedPrice is not { } fp || price.CurveCode is not null || price.ContractId is not null)
                throw new MarketDataException("battery_extrinsic_terms",
                    $"Fixed {legLabel} leg requires an explicit fixed price and no curve reference.");
            return (null, ExactDecimal.Parse(fp));
        }
        if (price.Mode != "selected_contract_flat_v1" || price.FixedPrice is not null ||
            price.CurveCode is not { } curve || price.ContractId is not { } contract)
        {
            throw new MarketDataException("battery_extrinsic_terms",
                $"The {legLabel} leg must be either an admitted flat curve projection or an explicit fixed price.");
        }
        var requests = data.Requests(frame, curve);
        var selected = requests.Where(x => x.Contract.Id == contract).Take(2).ToArray();
        var definitions = data.Definitions["curves"].Where(x => x.Text("code") == curve).Take(2).ToArray();
        var contracts = data.ContractRows(contract).Take(2).ToArray();
        if (selected.Length != 1 || definitions.Length != 1 || definitions[0].Text("quote_code") != quote.Key.Code ||
            contracts.Length != 1 || contracts[0].DeliveryFrom > grid[0].OperatingDate || contracts[0].DeliveryTo <= grid[^1].OperatingDate)
        {
            throw new MarketDataException("battery_extrinsic_terms",
                $"The booked {legLabel} projection contract must be authorized and cover every operating date of the battery right.");
        }
        return (selected[0], null);
    }

    private sealed record BatteryFacilityEnvelope(
        StructuredPowerFacilityVersion Facility,
        bool HasLocation,
        string? LocationClockCode);

    internal static async Task<ResolvedBatteryContract> ResolveContract(
        NpgsqlConnection connection,
        Guid catalog,
        PreviewData data,
        InputFrame frame,
        OperatingPosition position,
        CancellationToken ct)
    {
        if (position.Physical.Text("kind") != "battery")
            throw new MarketDataException("battery_extrinsic_kind", Refusal("battery_extrinsic_kind"));
        if (data.DefinitionRevision.RevisionId != position.Definition || data.ReferenceRevision != position.Reference)
            throw new MarketDataException("operating_market_context", "Read the battery right with its own market definition and reference revision.");

        BatteryFacilityEnvelope envelope;
        await using (var facCmd = ScheduleStore.Command(connection, "SELECT security.read_battery_facility($1,$2)::text", catalog, position.Binding))
        {
            var facText = (string?)await facCmd.ExecuteScalarAsync(ct);
            envelope = facText is not null
                ? JsonSerializer.Deserialize<BatteryFacilityEnvelope>(facText, Json)!
                : throw new MarketDataException("operating_position_unavailable", Refusal("operating_position_unavailable"));
        }
        var facility = envelope.Facility;
        if (!envelope.HasLocation)
            throw new MarketDataException("structured_power_reference", "The retained facility location is not available in the pinned reference revision.");
        if (facility.Terms.Kind != "battery")
            throw new MarketDataException("battery_extrinsic_kind", Refusal("battery_extrinsic_kind"));

        var from = StructuredPowerPreview.Instant(facility.EffectiveFrom);
        var to = StructuredPowerPreview.Instant(facility.EffectiveTo);
        var resolved = StructuredPowerPreview.ResolveTerms(
            data, facility.Terms, from, to, locationVerified: true, verifiedLocationClock: envelope.LocationClockCode);

        var plan = position.Terms(frame.Id).Plan;
        if (plan.BatteryState is not { } state || plan.BatteryDispatch is not { Length: > 0 } dispatchInput)
            throw new MarketDataException("battery_extrinsic_terms", "The booked battery operating right requires complete battery state and dispatch intervals.");

        var grid = BuildGrid(resolved, plan.Grid, dispatchInput.Length);
        var openingState = new BatteryState(
            StructuredPowerPreview.Instant(state.At),
            ExactQuantity.FromQuantity(new Quantity(ExactDecimal.Parse(state.StoredMwh), resolved.Energy.Key)),
            ExactQuantity.FromQuantity(new Quantity(ExactDecimal.Parse(state.CumulativeGridThroughputMwh), resolved.Energy.Key)));
        var terminal = new BatteryTerminalConstraint(
            new Quantity(ExactDecimal.Parse(state.TerminalMinimumMwh), resolved.Energy.Key),
            new Quantity(ExactDecimal.Parse(state.TerminalMaximumMwh), resolved.Energy.Key));
        var suppliedDispatch = dispatchInput.Select((x, n) => new BatteryDispatchInterval(
            grid[n],
            new Quantity(ExactDecimal.Parse(x.ChargeMw), resolved.Power!.Key),
            new Quantity(ExactDecimal.Parse(x.DischargeMw), resolved.Power!.Key),
            ExactDecimal.Parse(x.AvailablePowerFraction),
            BatteryChargingOrigin.Grid)).ToImmutableArray();

        QuoteSpecification RequireQuote(string code, QuantitySpecification qty, ReferenceKey currency)
        {
            var matches = data.QuoteRows(code).Take(2).ToArray();
            if (matches.Length != 1 || matches[0].Key.Revision != data.ReferenceRevision ||
                matches[0].Kind != QuoteKind.Outright || matches[0].Currency != currency || matches[0].Quantity != qty.Key)
                throw new MarketDataException("battery_extrinsic_terms", "Booked battery quotes must be authorized outright quotes in one currency.");
            return matches[0];
        }

        QuantitySpecification RequireRight(string code)
        {
            QuantitySpecification qty;
            try
            {
                qty = StructuredPowerPreview.Quantity(data, code);
            }
            catch (MarketDataException)
            {
                throw new MarketDataException("battery_extrinsic_terms", "Booked battery right requires an exact compatible resource-right quantity.");
            }
            if (qty.Unit.Code != "resource_right" || qty.Commodity != resolved.Energy.Commodity)
                throw new MarketDataException("battery_extrinsic_terms", "Booked battery right requires an exact compatible resource-right quantity.");
            return qty;
        }

        QuoteSpecification dischargeQuote, chargeQuote;
        QuantitySpecification rightQuantity;
        ReferenceKey currency;
        (CurveRequest? Curve, ExactDecimal? Fixed) dischargeLeg, chargeLeg;
        ExactDecimal variableCostPerMwh = default;
        var fixedFees = ImmutableArray.CreateBuilder<BatteryFixedFeeItem>();
        PaymentRule? disPayRule = null, chgPayRule = null, tpPayRule = null;
        var disTiming = ValueTimingKind.UtcPaymentDay;
        var chgTiming = ValueTimingKind.UtcPaymentDay;
        var tpTiming = ValueTimingKind.UtcPaymentDay;

        if (plan.Valuation is { } val)
        {
            if (val.Discounting)
                throw new MarketDataException("battery_extrinsic_terms", "Booked battery valuation discounting requires a separately admitted currency-rate operation.");
            if (val.ChargingPrice is null)
                throw new MarketDataException("battery_extrinsic_terms", "Booked battery valuation requires an explicit charging price leg.");
            currency = new ReferenceKey(data.ReferenceRevision, val.CurrencyCode);
            rightQuantity = RequireRight(val.RightQuantityCode);
            dischargeQuote = RequireQuote(val.EnergyPrice.QuoteCode, resolved.Energy, currency);
            chargeQuote = RequireQuote(val.ChargingPrice.QuoteCode, resolved.Energy, currency);
            var payRule = StructuredPowerPreview.OperatingPayment(val.PaymentRule);
            disPayRule = payRule;
            chgPayRule = payRule;
            tpPayRule = payRule;
            dischargeLeg = ResolvePriceLeg(data, frame, val.EnergyPrice, dischargeQuote, grid, "discharge");
            chargeLeg = ResolvePriceLeg(data, frame, val.ChargingPrice, chargeQuote, grid, "charge");
            if (val.VariablePrice is { } varPx)
            {
                var parsedVar = ExactDecimal.Parse(varPx);
                if (parsedVar.CompareTo(default) < 0)
                    throw new MarketDataException("battery_extrinsic_terms", "Variable grid-throughput fee must be nonnegative.");
                variableCostPerMwh = dischargeQuote.Multiplier == One ? parsedVar : parsedVar * dischargeQuote.Multiplier;
            }
            if (val.AccessPrice is { } accPx && val.AccessQuoteCode is { } accQuoteCode)
            {
                var accQuote = RequireQuote(accQuoteCode, rightQuantity, currency);
                var parsedAcc = ExactDecimal.Parse(accPx);
                var accAmount = accQuote.Multiplier == One ? parsedAcc : parsedAcc * accQuote.Multiplier;
                fixedFees.Add(new BatteryFixedFeeItem(
                    "access_fee", MinusOne, accAmount, MonthlyPaymentAt(grid[0], payRule), ValueTimingKind.UtcPaymentDay));
            }
        }
        else if (plan.Composition is { } comp)
        {
            if (comp.Discounting)
                throw new MarketDataException("battery_extrinsic_terms", "Booked battery composition discounting requires a separately admitted currency-rate operation.");
            currency = new ReferenceKey(data.ReferenceRevision, comp.CurrencyCode);
            rightQuantity = RequireRight(comp.RightQuantityCode);

            StructuredPowerOperatingSideInput? disSide = null;
            StructuredPowerOperatingSideInput? chgSide = null;
            StructuredPowerOperatingSideInput? tpSide = null;

            foreach (var side in comp.Sides)
            {
                if (side.QuantitySource == "horizon_right")
                {
                    if (side.Price.Mode != "fixed" || side.Price.FixedPrice is not { } fp || side.PaymentRule is null)
                        throw new MarketDataException("battery_extrinsic_terms", "Horizon right fees in extrinsic battery storage must be fixed payment sides.");
                    var qSpec = RequireQuote(side.Price.QuoteCode, rightQuantity, currency);
                    var rule = StructuredPowerPreview.OperatingPayment(side.PaymentRule);
                    var amt = ExactDecimal.Parse(fp);
                    if (qSpec.Multiplier != One) amt *= qSpec.Multiplier;
                    fixedFees.Add(new BatteryFixedFeeItem(
                        side.Name, ExactDecimal.Parse(side.Coefficient), amt, MonthlyPaymentAt(grid[0], rule), ValueTimingKind.UtcPaymentDay));
                }
                else if (side.QuantitySource == "discharging_energy")
                {
                    if (disSide is not null || side.Coefficient != "1")
                        throw new MarketDataException("battery_extrinsic_terms", "Extrinsic battery storage requires exactly one long (+1) discharging energy side.");
                    disSide = side;
                }
                else if (side.QuantitySource == "charging_energy")
                {
                    if (chgSide is not null || side.Coefficient != "-1")
                        throw new MarketDataException("battery_extrinsic_terms", "Extrinsic battery storage requires exactly one short (-1) charging energy side.");
                    chgSide = side;
                }
                else if (side.QuantitySource == "grid_throughput" && side.Price.Mode == "fixed")
                {
                    if (tpSide is not null || side.Coefficient != "-1")
                        throw new MarketDataException("battery_extrinsic_terms", "Extrinsic battery storage supports at most one short (-1) fixed grid-throughput fee side.");
                    tpSide = side;
                }
                else
                {
                    throw new MarketDataException("battery_extrinsic_terms",
                        "This composed battery operating right contains side definitions outside the extrinsic battery storage contract shape.");
                }
            }

            if (disSide is null || chgSide is null)
                throw new MarketDataException("battery_extrinsic_terms",
                    "Extrinsic battery storage requires both a discharging energy side and a charging energy side.");

            dischargeQuote = RequireQuote(disSide.Price.QuoteCode, resolved.Energy, currency);
            chargeQuote = RequireQuote(chgSide.Price.QuoteCode, resolved.Energy, currency);
            dischargeLeg = ResolvePriceLeg(data, frame, disSide.Price, dischargeQuote, grid, "discharge");
            chargeLeg = ResolvePriceLeg(data, frame, chgSide.Price, chargeQuote, grid, "charge");

            if (disSide.Kind == "payment")
            {
                disPayRule = StructuredPowerPreview.OperatingPayment(disSide.PaymentRule!);
                disTiming = ValueTimingKind.UtcPaymentDay;
            }
            else disTiming = ValueTimingKind.Instant;

            if (chgSide.Kind == "payment")
            {
                chgPayRule = StructuredPowerPreview.OperatingPayment(chgSide.PaymentRule!);
                chgTiming = ValueTimingKind.UtcPaymentDay;
            }
            else chgTiming = ValueTimingKind.Instant;

            if (tpSide is not null)
            {
                if (tpSide.Kind == "payment")
                {
                    tpPayRule = StructuredPowerPreview.OperatingPayment(tpSide.PaymentRule!);
                    tpTiming = ValueTimingKind.UtcPaymentDay;
                }
                else tpTiming = ValueTimingKind.Instant;

                var varQuote = RequireQuote(tpSide.Price.QuoteCode, resolved.Energy, currency);
                var parsedVar = ExactDecimal.Parse(tpSide.Price.FixedPrice!);
                if (parsedVar.CompareTo(default) < 0)
                    throw new MarketDataException("battery_extrinsic_terms", "Variable grid-throughput fee must be nonnegative.");
                variableCostPerMwh = varQuote.Multiplier == One ? parsedVar : parsedVar * varQuote.Multiplier;
            }
            else
            {
                tpPayRule = disPayRule;
                tpTiming = disTiming;
            }
        }
        else
        {
            throw new MarketDataException("battery_extrinsic_terms", "The booked battery right carries no recognized valuation or composition block.");
        }

        if (dischargeLeg.Curve is null && chargeLeg.Curve is null)
            throw new MarketDataException("battery_extrinsic_terms", "Extrinsic battery valuation requires at least one floating market power curve.");

        var specs = ImmutableArray.CreateBuilder<BatteryExtrinsicIntervalSpec>(grid.Length);
        for (var i = 0; i < grid.Length; i++)
        {
            var interval = grid[i];
            var dPayAt = disPayRule is not null ? MonthlyPaymentAt(interval, disPayRule) : interval.End;
            var cPayAt = chgPayRule is not null ? MonthlyPaymentAt(interval, chgPayRule) : interval.End;
            var tPayAt = tpPayRule is not null ? MonthlyPaymentAt(interval, tpPayRule) : interval.End;
            specs.Add(new BatteryExtrinsicIntervalSpec(
                interval,
                suppliedDispatch[i].AvailableFraction,
                dischargeLeg.Curve,
                dischargeLeg.Fixed,
                chargeLeg.Curve,
                chargeLeg.Fixed,
                dPayAt,
                disTiming,
                cPayAt,
                chgTiming,
                tPayAt,
                tpTiming));
        }

        var currencyLabel = data.ReferenceRows("currencies", "code", currency.Code).SingleOrDefault().OptionalText("display_code")
            ?? currency.Code.ToUpperInvariant();
        var dischargeUnitLabel = data.UnitLabel(PriceUnit.FromQuote(dischargeQuote));
        var chargeUnitLabel = data.UnitLabel(PriceUnit.FromQuote(chargeQuote));

        return new ResolvedBatteryContract(
            resolved.Battery!,
            openingState,
            ExactDecimal.Parse(state.StoredMwh),
            ExactDecimal.Parse(state.CumulativeGridThroughputMwh),
            terminal,
            resolved.Throughput!,
            suppliedDispatch,
            rightQuantity,
            dischargeQuote,
            chargeQuote,
            variableCostPerMwh,
            specs.ToImmutable(),
            fixedFees.ToImmutable(),
            currencyLabel,
            dischargeUnitLabel,
            chargeUnitLabel);
    }

    private static DeliveryInterval[] BuildGrid(StructuredPowerResolvedTerms resolved, StructuredPowerGridInput input, int count)
    {
        if (input is null || count < 1 || count > StructuredPowerPreview.MaximumPreviewIntervals ||
            !DateOnly.TryParseExact(input.OperatingDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ||
            day.Year is < 2000 or > 2099 || input.FirstInterval < 1)
            throw new MarketDataException("battery_extrinsic_terms", "The booked battery right has an invalid native interval grid.");
        var first = PowerHours.Compile(day, day.AddDays(1), resolved.OperatingClock, TimeOfUse.All(resolved.CanonicalTerms.IntervalMinutes), [], resolved.CanonicalTerms.IntervalMinutes);
        if (input.FirstInterval > first.Length)
            throw new MarketDataException("battery_extrinsic_terms", "The selected first interval must exist on the native operating day.");
        var intervals = first.Skip(input.FirstInterval - 1).Select(x => x.Delivery).Take(count).ToList();
        while (intervals.Count < count)
        {
            day = day.AddDays(1);
            if (day.Year > 2099)
                throw new MarketDataException("battery_extrinsic_terms", "The native grid must remain within supported operating dates.");
            intervals.AddRange(PowerHours.Compile(day, day.AddDays(1), resolved.OperatingClock, TimeOfUse.All(resolved.CanonicalTerms.IntervalMinutes), [], resolved.CanonicalTerms.IntervalMinutes).Select(x => x.Delivery).Take(count - intervals.Count));
        }
        return [.. intervals];
    }

    internal static async Task<(BatteryExtrinsicMarks? Marks, ResolvedPortfolioVolatilityMarket Resolved)> ResolveMarks(
        NpgsqlConnection connection,
        Guid catalog,
        PreviewData data,
        InputFrame frame,
        MarketSnapshot snapshot,
        DateOnly businessDate,
        ResolvedBatteryContract contract,
        FuturesOptionValuationPolicy? optionPolicy,
        ImmutableDictionary<(Guid DefinitionRevisionId, VolSurfaceProductRef Product), WorkerBoundVolSurface>? workerVolSurfaces,
        ImmutableDictionary<(Guid DefinitionRevisionId, string CurveCode), WorkerCurveVolBinding>? workerCurveVolBindings,
        CancellationToken ct)
    {
        var volRequests = contract.Intervals
            .SelectMany(r =>
            {
                var month = new DateOnly(r.Interval.OperatingDate.Year, r.Interval.OperatingDate.Month, 1);
                var list = new List<(string Curve, DateOnly Month)>(2);
                if (r.DischargeCurve is { } dc) list.Add((dc.Curve.Code, month));
                if (r.ChargeCurve is { } cc) list.Add((cc.Curve.Code, month));
                return list;
            })
            .Distinct()
            .OrderBy(x => x.Curve, StringComparer.Ordinal)
            .ThenBy(x => x.Month)
            .ToImmutableArray();

        var distinctCurves = volRequests.Select(x => x.Curve).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var needsCorr = distinctCurves.Length > 1;

        var resolved = await PortfolioVolatilityMarket.Resolve(
            connection, catalog, data, frame, snapshot, businessDate,
            volRequests, includeCorrelations: needsCorr, optionPolicy, workerVolSurfaces, workerCurveVolBindings, ct);

        return (BuildExtrinsicMarks(data.DefinitionRevision, contract, resolved), resolved);
    }

    internal static BatteryExtrinsicMarks? BuildExtrinsicMarks(
        DefinitionRevision revision,
        ResolvedBatteryContract contract,
        ResolvedPortfolioVolatilityMarket resolved)
    {
        var volRequests = contract.Intervals
            .SelectMany(r =>
            {
                var month = new DateOnly(r.Interval.OperatingDate.Year, r.Interval.OperatingDate.Month, 1);
                var list = new List<(string Curve, DateOnly Month)>(2);
                if (r.DischargeCurve is { } dc) list.Add((dc.Curve.Code, month));
                if (r.ChargeCurve is { } cc) list.Add((cc.Curve.Code, month));
                return list;
            })
            .Distinct()
            .OrderBy(x => x.Curve, StringComparer.Ordinal)
            .ThenBy(x => x.Month)
            .ToArray();

        var volMarks = ImmutableArray.CreateBuilder<BatteryMonthlyVolatilityMark>(volRequests.Length);
        foreach (var (curve, month) in volRequests)
        {
            if (!resolved.Volatilities.TryGetValue((curve, month), out var input))
                return null;
            volMarks.Add(new BatteryMonthlyVolatilityMark(new CurveKey(revision, curve), month, input));
        }

        var distinctCurves = volRequests.Select(x => x.Curve).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var corrMarks = ImmutableArray.CreateBuilder<BatteryCrossCurveCorrelationMark>();
        if (distinctCurves.Length == 2)
        {
            var (first, second) = PortfolioVolatilityMarket.CanonicalPair(distinctCurves[0], distinctCurves[1]);
            var months = contract.Intervals
                .Select(r => new DateOnly(r.Interval.OperatingDate.Year, r.Interval.OperatingDate.Month, 1))
                .Distinct()
                .Order()
                .ToArray();
            foreach (var month in months)
            {
                if (!resolved.Correlations.TryGetValue((first, second, month), out var corr))
                    return null;
                corrMarks.Add(new BatteryCrossCurveCorrelationMark(
                    new CurveKey(revision, first), new CurveKey(revision, second), month, corr.Correlation, corr.MarkId));
            }
        }

        return new BatteryExtrinsicMarks(volMarks.ToImmutable(), corrMarks.ToImmutable(), ExerciseMarks.HeldLogReturn);
    }

    internal static object VolatilitySourcesView(
        ResolvedBatteryContract contract,
        ResolvedPortfolioVolatilityMarket resolved)
    {
        var bindingsByCurve = resolved.CurveVolBindings.ToDictionary(b => b.CurveCode, StringComparer.Ordinal);
        var disCurve = contract.Intervals[0].DischargeCurve?.Curve.Code;
        var chgCurve = contract.Intervals[0].ChargeCurve?.Curve.Code;
        var legs = new List<(string Role, string Curve)>(2);
        if (disCurve is not null && disCurve == chgCurve)
            legs.Add(("energy", disCurve));
        else
        {
            if (disCurve is not null) legs.Add(("discharge", disCurve));
            if (chgCurve is not null) legs.Add(("charge", chgCurve));
        }
        var months = contract.Intervals
            .Select(r => new DateOnly(r.Interval.OperatingDate.Year, r.Interval.OperatingDate.Month, 1))
            .Distinct()
            .Order()
            .ToArray();

        return legs.Select(leg =>
        {
            bindingsByCurve.TryGetValue(leg.Curve, out var binding);
            var mode = binding?.SourceMode ?? CurveVolatilityTermStructures.DirectCurveMarksMode;
            return new
            {
                role = leg.Role,
                curve = leg.Curve,
                sourceMode = mode,
                productCode = binding?.Product?.Code,
                monthlyVolatilities = months.Select(m => new
                {
                    month = m.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    volatility = resolved.Volatilities.TryGetValue((leg.Curve, m), out var v) ? v.Value : null,
                    sourceKind = resolved.Volatilities.TryGetValue((leg.Curve, m), out var v2) ? v2.SourceKind : null
                }).ToArray()
            };
        }).ToArray();
    }

    internal static object CorrelationSourcesView(
        ResolvedBatteryContract contract,
        ResolvedPortfolioVolatilityMarket resolved)
    {
        var distinctCurves = contract.Intervals
            .SelectMany(r => new[] { r.DischargeCurve?.Curve.Code, r.ChargeCurve?.Curve.Code })
            .Where(c => c is not null)
            .Select(c => c!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (distinctCurves.Length < 2)
            return Array.Empty<object>();

        var (first, second) = PortfolioVolatilityMarket.CanonicalPair(distinctCurves[0], distinctCurves[1]);
        var months = contract.Intervals
            .Select(r => new DateOnly(r.Interval.OperatingDate.Year, r.Interval.OperatingDate.Month, 1))
            .Distinct()
            .Order()
            .ToArray();

        return months.Select(m => new
        {
            firstCurve = first,
            secondCurve = second,
            month = m.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            correlation = resolved.Correlations.TryGetValue((first, second, m), out var c) ? c.Correlation : null
        }).ToArray();
    }

    private static object DegradationView(BatteryDegradationPolicy d) => d.Mode == BatteryDegradationPolicy.None
        ? new { mode = d.Mode, costPerMwh = (string?)null, basis = (string?)null, valuationMode = (string?)null }
        : new { mode = d.Mode, costPerMwh = d.CostPerMwh?.ToString(), basis = d.Basis, valuationMode = d.ValuationMode };

    private static object FacilitySummaryView(ResolvedBatteryContract contract) => new
    {
        maxChargeMw = contract.Resource.Limits.MaximumChargePower.Amount.ToString(),
        maxDischargeMw = contract.Resource.Limits.MaximumDischargePower.Amount.ToString(),
        minSocMwh = contract.Resource.Limits.MinimumStoredEnergy.Amount.ToString(),
        maxSocMwh = contract.Resource.Limits.MaximumStoredEnergy.Amount.ToString(),
        openingSocMwh = contract.OpeningSocMwh.ToString(),
        openingThroughputMwh = contract.OpeningThroughputMwh.ToString(),
        terminalMinSocMwh = contract.Terminal.MinimumStoredEnergy.Amount.ToString(),
        terminalMaxSocMwh = contract.Terminal.MaximumStoredEnergy.Amount.ToString(),
        chargeEfficiency = contract.Resource.Policy.ChargeEfficiency.ToString(),
        dischargeEfficiency = contract.Resource.Policy.DischargeEfficiency.ToString(),
        throughputPolicy = contract.Throughput.Policy == BatteryThroughputPolicy.GridChargePlusDischarge
            ? "grid_charge_plus_discharge"
            : "uncapped",
        maximumThroughputMwh = contract.Throughput.MaximumCumulative?.Amount.ToString(),
        intervalMinutes = contract.Resource.IntervalMinutes,
        dischargeCurve = contract.Intervals[0].DischargeCurve?.Curve.Code,
        chargeCurve = contract.Intervals[0].ChargeCurve?.Curve.Code,
        variableCostPerMwh = contract.VariableCostPerMwh.ToString()
    };

    private static object DetailView(
        Guid tradeId,
        ResolvedBatteryContract contract,
        BatteryExtrinsicPolicy policy,
        BatteryExtrinsicEvaluation detail,
        ResolvedPortfolioVolatilityMarket resolved,
        object? greeks = null,
        object? contextView = null) => new
    {
        tradeId,
        context = contextView,
        model = detail.Model,
        dayCount = policy.DayCount,
        numericalPolicy = policy.NumericalPolicy,
        measure = OperatingPositions.BatteryExtrinsicMeasure,
        measureLabel = OperatingPositions.BatteryExtrinsicMeasureLabel,
        currency = contract.CurrencyLabel,
        dischargeUnit = contract.DischargeUnitLabel,
        chargeUnit = contract.ChargeUnitLabel,
        degradation = DegradationView(policy.Degradation),
        facilitySummary = FacilitySummaryView(contract),
        totalPresentValue = detail.TotalPresentValue.Format(Display),
        totalPresentValueExact = detail.TotalPresentValue.ToExactString(),
        intrinsicPresentValue = detail.IntrinsicPresentValue.Format(Display),
        intrinsicPresentValueExact = detail.IntrinsicPresentValue.ToExactString(),
        extrinsicValue = detail.ExtrinsicValue.Format(Display),
        extrinsicValueExact = detail.ExtrinsicValue.ToExactString(),
        suppliedPlanPresentValue = detail.SuppliedPlanPresentValue.Format(Display),
        suppliedPlanPresentValueExact = detail.SuppliedPlanPresentValue.ToExactString(),
        accessFeePresentValue = detail.AccessFeePresentValue.Format(Display),
        accessFeePresentValueExact = detail.AccessFeePresentValue.ToExactString(),
        operatingPresentValue = detail.OperatingPresentValue.Format(Display),
        operatingPresentValueExact = detail.OperatingPresentValue.ToExactString(),
        intrinsicOperatingPresentValue = detail.IntrinsicOperatingPresentValue.Format(Display),
        intrinsicOperatingPresentValueExact = detail.IntrinsicOperatingPresentValue.ToExactString(),
        suppliedOperatingPresentValue = detail.SuppliedPlanPresentValue.Subtract(detail.AccessFeePresentValue).Format(Display),
        suppliedOperatingPresentValueExact = detail.SuppliedPlanPresentValue.Subtract(detail.AccessFeePresentValue).ToExactString(),
        expectedDegradationCost = detail.ExpectedDegradationCost.Format(Display),
        expectedDegradationCostExact = detail.ExpectedDegradationCost.ToExactString(),
        intrinsicDegradationCost = detail.IntrinsicDegradationCost.Format(Display),
        intrinsicDegradationCostExact = detail.IntrinsicDegradationCost.ToExactString(),
        expectedTotalChargeMwh = detail.ExpectedTotalChargeMwh.ToString(),
        expectedTotalDischargeMwh = detail.ExpectedTotalDischargeMwh.ToString(),
        expectedTotalThroughputMwh = detail.ExpectedTotalThroughputMwh.ToString(),
        expectedFullCycleEquivalents = detail.ExpectedFullCycleEquivalents.ToString(),
        expectedClosingSocMwh = detail.ExpectedClosingSocMwh.ToString(),
        volatilitySources = VolatilitySourcesView(contract, resolved),
        correlationSources = CorrelationSourcesView(contract, resolved),
        expectedIntervals = detail.ExpectedIntervals.Select(r => new
        {
            start = r.Interval.Start.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            end = r.Interval.End.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            operatingDate = r.Interval.OperatingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            hourBeginning = r.Interval.HourBeginning,
            minute = r.Interval.Minute,
            availableFraction = r.AvailableFraction.ToString(),
            expectedChargeMw = r.ExpectedChargeMw.ToString(),
            expectedDischargeMw = r.ExpectedDischargeMw.ToString(),
            expectedChargeMwh = r.ExpectedChargeMwh.ToString(),
            expectedDischargeMwh = r.ExpectedDischargeMwh.ToString(),
            expectedOpeningSocMwh = r.ExpectedOpeningSocMwh.ToString(),
            expectedClosingSocMwh = r.ExpectedClosingSocMwh.ToString(),
            expectedThroughputMwh = r.ExpectedThroughputMwh.ToString(),
            expectedDegradationCost = r.ExpectedDegradationCost.ToString(),
            forwardDischargePrice = r.ForwardDischargePrice.ToString(),
            forwardChargePrice = r.ForwardChargePrice.ToString(),
            dischargeVolatility = r.DischargeVolatility.ToString(),
            chargeVolatility = r.ChargeVolatility.ToString(),
            chargeDischargeCorrelation = r.ChargeDischargeCorrelation.ToString()
        }).ToArray(),
        spreadBasket = detail.SpreadBasket.Select(leg => new
        {
            chargeIntervalIndex = leg.ChargeIntervalIndex,
            chargeStart = leg.ChargeStart.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            dischargeIntervalIndex = leg.DischargeIntervalIndex,
            dischargeStart = leg.DischargeStart.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            isReverseCycle = leg.IsReverseCycle,
            internalEnergyMwh = leg.InternalEnergyMwh.ToString(),
            gridChargeMwh = leg.GridChargeMwh.ToString(),
            gridDischargeMwh = leg.GridDischargeMwh.ToString(),
            forwardDischargePrice = leg.ForwardDischargePrice.ToString(),
            forwardChargePrice = leg.ForwardChargePrice.ToString(),
            effectiveStrike = leg.EffectiveStrike.ToString(),
            pairCorrelation = leg.PairCorrelation.ToString(),
            yearsToExercise = leg.YearsToExercise.ToString(),
            intrinsicUnitValue = leg.IntrinsicUnitValue.ToString(),
            optionUnitValue = leg.OptionUnitValue.ToString(),
            extrinsicUnitValue = leg.ExtrinsicUnitValue.ToString(),
            extrinsicContribution = leg.ExtrinsicContribution.ToString()
        }).ToArray(),
        greeks,
        work = detail.Work
    };

    private async Task<(PreviewData Data, InputFrame Frame)> ResolvePositionSource(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        OperatingPosition position,
        CancellationToken ct)
    {
        var key = new CatalogueSource(position.Definition, position.Reference.CatalogId, position.Reference.RevisionId);
        var source = await MarketInputSelection.Resolve(database, c, frame, key, [(data, frame)], false, ct, referenceScope: ReferenceReadScope.AllVisible);
        MarketInputSelection.Require(source, frame, key);
        return source;
    }

    /// <summary>Interactive extrinsic battery valuation (side-by-side comparison and optional Greeks; mutates nothing).</summary>
    public async Task<object> EvaluateExtrinsic(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        BatteryExtrinsicRequest request,
        CancellationToken ct)
    {
        if (request is null || request.TradeId == Guid.Empty)
            throw new MarketDataException("battery_extrinsic_input", "Select an exact booked battery operating right.");
        var position = await OperatingPositions.Read(c, database.Manifest, [], [], ct, trade: request.TradeId) is [var pos]
            ? pos
            : throw new MarketDataException("operating_position_unavailable", Refusal("operating_position_unavailable"));
        var source = await ResolvePositionSource(c, data, frame, position, ct);
        var contract = await ResolveContract(c, Catalog, source.Data, source.Frame, position, ct);
        if (contract.OpeningState.At <= source.Frame.At)
            throw new MarketDataException("operating_delivery_lifecycle", Refusal("operating_delivery_lifecycle"));

        var policy = ParseExtrinsicPolicy(request.Model, request.Parameters);
        var contextId = source.Frame.ContextId
            ?? throw new MarketDataException("operating_market_context", "Extrinsic battery valuation requires a certified knowledge context.");
        var context = PinnedContext.Exact((await new KnowledgeResolver(Catalog).Read(c, contextId, ct)).Context);
        var businessDate = PublishedSchedules.ContextDate(context);
        var snapshot = MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame), contextId, SchedulePreview.ParseAt(context.KnownAt));
        var (marks, resolved) = await ResolveMarks(c, Catalog, source.Data, source.Frame, snapshot, businessDate, contract, null, null, null, ct);
        if (marks is null)
            throw new MarketDataException("battery_extrinsic_marks", Refusal("battery_extrinsic_marks"));

        var instrument = BatteryExtrinsicInstrument.Compose(
            position.Binding,
            contract.Resource,
            contract.OpeningState,
            contract.Terminal,
            contract.Throughput,
            contract.SuppliedDispatch,
            contract.RightQuantity,
            contract.DischargeQuote,
            contract.ChargeQuote,
            contract.VariableCostPerMwh,
            contract.Intervals,
            contract.FixedFees,
            policy,
            marks);

        var discounting = new ExplicitDiscounting(One, DiscountFactorSource.Undiscounted);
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
            greeks = ComputeInteractiveGreeks(market, position, contract, instrument, resolved, discounting, ct);
        }

        return DetailView(
            request.TradeId,
            contract,
            policy,
            detail,
            resolved,
            greeks,
            new { contextId = context.ContextId, effectiveOn = context.EffectiveOn, knownAt = context.KnownAt });
    }

    /// <summary>Evaluates active extrinsic valuation detail for POST /physical/power-trades/get when an extrinsic policy is active.</summary>
    internal async Task<object?> TryReadActiveExtrinsicView(
        NpgsqlConnection c,
        InputFrame frame,
        OperatingPosition position,
        RetainedBatteryValuationPolicy active,
        CancellationToken ct)
    {
        if (!active.IsExtrinsic || position.Physical.Text("kind") != "battery")
            return null;
        var key = new CatalogueSource(position.Definition, position.Reference.CatalogId, position.Reference.RevisionId);
        var source = await MarketInputSelection.Resolve(database, c, frame, key, [], false, ct, referenceScope: ReferenceReadScope.AllVisible);
        MarketInputSelection.Require(source, frame, key);
        var contextId = source.Frame.ContextId
            ?? throw new MarketDataException("operating_market_context", "Extrinsic battery valuation requires a certified knowledge context.");
        var contract = await ResolveContract(c, Catalog, source.Data, source.Frame, position, ct);
        if (contract.OpeningState.At <= source.Frame.At)
            throw new MarketDataException("operating_delivery_lifecycle", Refusal("operating_delivery_lifecycle"));
        var policy = ParseExtrinsicPolicy(active.Model, active.Parameters);
        var context = PinnedContext.Exact((await new KnowledgeResolver(Catalog).Read(c, contextId, ct)).Context);
        var businessDate = PublishedSchedules.ContextDate(context);
        var snapshot = MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame), contextId, SchedulePreview.ParseAt(context.KnownAt));
        var (marks, resolved) = await ResolveMarks(c, Catalog, source.Data, source.Frame, snapshot, businessDate, contract, null, null, null, ct);
        if (marks is null)
            throw new MarketDataException("battery_extrinsic_marks", Refusal("battery_extrinsic_marks"));

        var instrument = BatteryExtrinsicInstrument.Compose(
            position.Binding,
            contract.Resource,
            contract.OpeningState,
            contract.Terminal,
            contract.Throughput,
            contract.SuppliedDispatch,
            contract.RightQuantity,
            contract.DischargeQuote,
            contract.ChargeQuote,
            contract.VariableCostPerMwh,
            contract.Intervals,
            contract.FixedFees,
            policy,
            marks);
        var discounting = new ExplicitDiscounting(One, DiscountFactorSource.Undiscounted);
        var deps = instrument.DependenciesAt(snapshot);
        var market = await CustomCurves.PrepareMarket(
            c, database, source.Data, source.Frame, snapshot, context,
            [instrument], deps, CustomCurves.MarketPreparation.ValuationDependencies, ct, activePrices: []);
        var detail = instrument.EvaluateDetail(market.Valuation, market.Bindings, market.Authority, discounting, ct);
        return DetailView(position.Trade, contract, policy, detail, resolved, greeks: null);
    }

    private static string GreekRefusalMessage(MarketDataException ex) => ex.Code switch
    {
        "scenario_volatility" => "The symmetric 1% volatility down-bump falls at or below zero; base valuation is shown without this sensitivity.",
        "battery_extrinsic_price" => "The symmetric price down-bump crosses zero under relative volatility marks; base valuation is shown without this sensitivity.",
        "vol_surface_wing_refused" => "The shocked forward crosses the fitted surface wing boundary; base valuation is shown without this sensitivity.",
        _ => Refusal(ex.Code)
    };

    private static object ComputeInteractiveGreeks(
        CustomCurves.PreparedMarket market,
        OperatingPosition position,
        ResolvedBatteryContract contract,
        BatteryExtrinsicInstrument instrument,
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

        var disCurve = contract.Intervals[0].DischargeCurve?.Curve;
        var chgCurve = contract.Intervals[0].ChargeCurve?.Curve;
        var disUnit = PriceUnit.FromQuote(contract.DischargeQuote);
        var chgUnit = PriceUnit.FromQuote(contract.ChargeQuote);
        var bumpSize = ExactDecimal.Parse("0.50");

        ConnectedRiskBump MakePriceBump(CurveKey curve, PriceUnit unit)
        {
            var curvePoints = market.Valuation.Scenario.Plan.Points.Values
                .Where(p => p.Key.Curve == curve)
                .ToArray();
            var coordinate = curvePoints.Length > 0 && curvePoints.All(p => CurveRiskAxes.Public(p, CurveShockCoordinate.MarketQuote))
                ? CurveShockCoordinate.MarketQuote
                : CurveShockCoordinate.ComputedOutput;
            return new ConnectedRiskBump(coordinate, new ParallelCurveTarget(curve), unit, bumpSize, ConnectedRiskBump.Convention);
        }

        var legSpecs = new List<(string Role, CurveKey Curve, string UnitLabel, ExactDecimal BumpSize, ConnectedRiskBump Bump)>(2);
        if (disCurve is { } dc && chgCurve is { } cc && dc == cc)
        {
            legSpecs.Add(("energy", dc, contract.DischargeUnitLabel, bumpSize, MakePriceBump(dc, disUnit)));
        }
        else
        {
            if (disCurve is { } d2)
                legSpecs.Add(("discharge", d2, contract.DischargeUnitLabel, bumpSize, MakePriceBump(d2, disUnit)));
            if (chgCurve is { } c2)
                legSpecs.Add(("charge", c2, contract.ChargeUnitLabel, bumpSize, MakePriceBump(c2, chgUnit)));
        }
        var priceBumps = legSpecs.Select(x => x.Bump).ToImmutableArray();

        var volBumpSize = ExactDecimal.Parse("0.01");
        var distinctMonths = contract.Intervals
            .Select(r => new DateOnly(r.Interval.OperatingDate.Year, r.Interval.OperatingDate.Month, 1))
            .Distinct()
            .Order()
            .ToArray();

        var parallelTargetCurves = new Dictionary<Guid, List<string>>();
        var parallelOrder = new List<Guid>();
        var bucketEntries = new List<(ConnectedVolatilityBump Bump, List<string> Curves, string Month, string? SliceLabel)>();
        var sliceIndex = new Dictionary<(Guid SurfaceId, SurfaceSliceKey Slice), int>();
        var bucketIndex = new Dictionary<(Guid SurfaceId, DateOnly Month), int>();

        foreach (var leg in legSpecs)
        {
            if (resolved.Volatilities.TryGetValue((leg.Curve.Code, distinctMonths[0]), out var sampleVol) &&
                sampleVol.SurfaceId is { } surfaceId)
            {
                if (!parallelTargetCurves.TryGetValue(surfaceId, out var pCurves))
                {
                    pCurves = [];
                    parallelTargetCurves[surfaceId] = pCurves;
                    parallelOrder.Add(surfaceId);
                }
                if (!pCurves.Contains(leg.Curve.Code, StringComparer.Ordinal))
                    pCurves.Add(leg.Curve.Code);
            }

            foreach (var month in distinctMonths)
            {
                if (!resolved.Volatilities.TryGetValue((leg.Curve.Code, month), out var mv) ||
                    mv.SurfaceId is not { } mSurfaceId)
                    continue;
                var monthText = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                if (mv.SourceKind == VolatilityInput.SurfaceAtmForwardSource && mv.Transport?.Slice is { } slice)
                {
                    var key = (mSurfaceId, slice);
                    if (sliceIndex.TryGetValue(key, out var idx))
                    {
                        if (!bucketEntries[idx].Curves.Contains(leg.Curve.Code, StringComparer.Ordinal))
                            bucketEntries[idx].Curves.Add(leg.Curve.Code);
                    }
                    else
                    {
                        sliceIndex[key] = bucketEntries.Count;
                        bucketEntries.Add((
                            new ConnectedVolatilityBump(mSurfaceId, VolSurfaceShockDefault.Absolute, volBumpSize, ConnectedVolatilityBump.AbsoluteConvention) { Slice = slice },
                            [leg.Curve.Code], monthText, slice.UnderlyingCode));
                    }
                }
                else
                {
                    var key = (mSurfaceId, month);
                    if (bucketIndex.TryGetValue(key, out var idx))
                    {
                        if (!bucketEntries[idx].Curves.Contains(leg.Curve.Code, StringComparer.Ordinal))
                            bucketEntries[idx].Curves.Add(leg.Curve.Code);
                    }
                    else
                    {
                        bucketIndex[key] = bucketEntries.Count;
                        bucketEntries.Add((
                            new ConnectedVolatilityBump(mSurfaceId, VolSurfaceShockDefault.Absolute, volBumpSize, ConnectedVolatilityBump.AbsoluteConvention) { BucketMonth = month },
                            [leg.Curve.Code], monthText, null));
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

        var allVolBumps = ImmutableArray.CreateBuilder<ConnectedVolatilityBump>(parallelVolBumps.Length + bucketEntries.Count);
        allVolBumps.AddRange(parallelVolBumps);
        foreach (var entry in bucketEntries) allVolBumps.Add(entry.Bump);

        try
        {
            var combinedRun = RiskEngine.CalculateExact(prepared, priceBumps, allVolBumps.ToImmutable(), RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings);
            var group = combinedRun.Groups.Single();
            for (var i = 0; i < group.Factors.Length; i++)
            {
                var vals = group.Factors[i].Totals.Single().Values;
                curveGreeks.Add(new
                {
                    role = legSpecs[i].Role,
                    curve = legSpecs[i].Curve.Code,
                    priceUnit = legSpecs[i].UnitLabel,
                    bumpSize = legSpecs[i].BumpSize.ToString(),
                    delta = vals.Delta.Value.Format(GreekDisplay),
                    gamma = vals.Gamma.Value.Format(GreekDisplay),
                    upPnl = vals.UpPnl.Format(GreekDisplay),
                    downPnl = vals.DownPnl.Format(GreekDisplay)
                });
            }
            for (var i = 0; i < parallelVolBumps.Length; i++)
            {
                var affected = parallelTargetCurves[parallelOrder[i]];
                var vals = group.VolatilityFactors[i].Totals.Single().Values;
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
            for (var i = 0; i < bucketEntries.Count; i++)
            {
                var meta = bucketEntries[i];
                var vals = group.VolatilityFactors[parallelVolBumps.Length + i].Totals.Single().Values;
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
            for (var i = 0; i < legSpecs.Count; i++)
            {
                try
                {
                    var single = RiskEngine.CalculateExact(prepared, [legSpecs[i].Bump], [], RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings);
                    var vals = single.Groups.Single().Factors[0].Totals.Single().Values;
                    curveGreeks.Add(new
                    {
                        role = legSpecs[i].Role,
                        curve = legSpecs[i].Curve.Code,
                        priceUnit = legSpecs[i].UnitLabel,
                        bumpSize = legSpecs[i].BumpSize.ToString(),
                        delta = vals.Delta.Value.Format(GreekDisplay),
                        gamma = vals.Gamma.Value.Format(GreekDisplay),
                        upPnl = vals.UpPnl.Format(GreekDisplay),
                        downPnl = vals.DownPnl.Format(GreekDisplay)
                    });
                }
                catch (MarketDataException ex)
                {
                    refusals.Add(new { target = legSpecs[i].Curve.Code, curves = new[] { legSpecs[i].Curve.Code }, month = (string?)null, kind = "price", code = ex.Code, message = GreekRefusalMessage(ex) });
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
                    refusals.Add(new { target = string.Join(" / ", affected), curves = affected.ToArray(), month = (string?)null, kind = "parallel_vega", code = ex.Code, message = GreekRefusalMessage(ex) });
                }
            }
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
                    refusals.Add(new { target = $"{string.Join(" / ", meta.Curves)} ({meta.Month})", curves = meta.Curves.ToArray(), month = meta.Month, kind = "monthly_vega", code = ex.Code, message = GreekRefusalMessage(ex) });
                }
            }
        }

        return new
        {
            priceBumpSize = bumpSize.ToString(),
            volatilityBumpSize = volBumpSize.ToString(),
            dischargeUnit = contract.DischargeUnitLabel,
            chargeUnit = contract.ChargeUnitLabel,
            currency = contract.CurrencyLabel,
            curves = curveGreeks,
            parallelVegas,
            monthlyVegas,
            refusals
        };
    }

    private static string PolicyCommand(BatteryValuationPolicyRecordRequest r) =>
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
        if (context is null || context.SnapshotId == Guid.Empty || context.Convention != TradingBlotter.Convention ||
            context.KnowledgeMode != "current" || context.ContextId is not null)
            throw new MarketDataException("historical_read_only", "Select the working financial snapshot under the trading workspace convention.");
    }

    public async Task<BatteryValuationPolicyReceipt?> PreparePolicy(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        BatteryValuationPolicyRecordRequest request,
        CancellationToken ct)
    {
        RequireWriteContext(request.Context);
        if (request.OperationId == Guid.Empty || request.TradeId == Guid.Empty || string.IsNullOrWhiteSpace(request.Reason))
            throw new MarketDataException("battery_extrinsic_input", Refusal("battery_extrinsic_input"));

        var cmdJson = PolicyCommand(request);
        await using (var replayCmd = ScheduleStore.Command(c, "SELECT security.battery_valuation_policy_replay($1,$2::jsonb,$3)::text", Catalog, cmdJson, frame.At))
        {
            if (await replayCmd.ExecuteScalarAsync(ct) is string text)
                return JsonSerializer.Deserialize<BatteryValuationPolicyReceipt>(text, Json);
        }

        var position = await OperatingPositions.Read(c, database.Manifest, [], [], ct, trade: request.TradeId) is [var pos]
            ? pos
            : throw new MarketDataException("operating_position_unavailable", Refusal("operating_position_unavailable"));
        var source = await ResolvePositionSource(c, data, frame, position, ct);

        if (request.Model == BatteryExtrinsicPolicy.SuppliedPlan)
        {
            if (position.Physical.Text("kind") != "battery")
                throw new MarketDataException("battery_extrinsic_kind", Refusal("battery_extrinsic_kind"));
            if (TradingInstant.Parse(position.From, "operating_delivery_lifecycle") <= source.Frame.At)
                throw new MarketDataException("operating_delivery_lifecycle", Refusal("operating_delivery_lifecycle"));
            if (request.Parameters is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined })
                throw new MarketDataException("battery_extrinsic_policy",
                    "Supplied-plan valuation takes no stochastic parameters.");
            return null;
        }

        var contract = await ResolveContract(c, Catalog, source.Data, source.Frame, position, ct);
        if (contract.OpeningState.At <= source.Frame.At)
            throw new MarketDataException("operating_delivery_lifecycle", Refusal("operating_delivery_lifecycle"));
        var policy = ParseExtrinsicPolicy(request.Model, request.Parameters);
        // Validate floating curve legs, throughputLevels compatibility, physical SoC graph feasibility and work limits via Compose!
        _ = BatteryExtrinsicInstrument.Compose(
            position.Binding,
            contract.Resource,
            contract.OpeningState,
            contract.Terminal,
            contract.Throughput,
            contract.SuppliedDispatch,
            contract.RightQuantity,
            contract.DischargeQuote,
            contract.ChargeQuote,
            contract.VariableCostPerMwh,
            contract.Intervals,
            contract.FixedFees,
            policy,
            marks: null);
        return null;
    }

    public async Task<BatteryValuationPolicyReceipt> SavePolicy(
        NpgsqlConnection c,
        InputFrame frame,
        BatteryValuationPolicyRecordRequest request,
        CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(
            c,
            "SELECT security.record_battery_valuation_policy($1,$2::jsonb,$3)::text",
            Catalog, PolicyCommand(request), frame.At);
        var text = (string?)await cmd.ExecuteScalarAsync(ct);
        return text is not null
            ? JsonSerializer.Deserialize<BatteryValuationPolicyReceipt>(text, Json)!
            : throw new MarketDataException("battery_extrinsic_input", "Recording the battery valuation policy returned no outcome.");
    }

    public async Task<JsonElement> PolicyHistory(
        NpgsqlConnection c,
        BatteryValuationPolicyHistoryRequest request,
        CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(
            c,
            "SELECT security.battery_valuation_policy_history($1,$2,$3,$4)::text",
            Catalog, request.TradeId, request.Offset, request.Limit);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement?> PolicyStatus(
        NpgsqlConnection c,
        BatteryValuationPolicyStatusRequest request,
        CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(
            c,
            "SELECT security.battery_valuation_policy_status($1,$2)::text",
            Catalog, request.OperationId);
        return await cmd.ExecuteScalarAsync(ct) is string text
            ? JsonSerializer.Deserialize<JsonElement>(text)
            : null;
    }
}
