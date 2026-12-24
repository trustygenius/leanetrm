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
public sealed record ThermalScenarioPreviewRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid TradeId,
    [property: JsonRequired] ThermalScenarioInputs Inputs);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DarkSpreadPreviewRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] DarkSpreadTrade Trade);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalTollExtrinsicRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid TradeId,
    [property: JsonRequired] string Model,
    JsonElement? Parameters,
    bool IncludeGreeks = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalTollValuationPolicyRecordRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid TradeId,
    [property: JsonRequired] int ExpectedRevision,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] string Model,
    JsonElement? Parameters);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalTollValuationPolicyHistoryRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid TradeId,
    int Offset = 0,
    int Limit = 25);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalTollValuationPolicyStatusRequest(
    [property: JsonRequired] Guid OperationId);

public sealed record ThermalTollValuationPolicyReceipt(
    Guid OperationId,
    Guid TradeId,
    Guid PolicyId,
    int Revision,
    string Model,
    bool Changed);

internal sealed record RetainedThermalTollValuationPolicy(
    Guid InstrumentId,
    Guid PolicyId,
    int Revision,
    string Model,
    JsonElement? Parameters,
    string Reason,
    DateTimeOffset EffectiveAt,
    int PublicationOrder)
{
    internal bool IsExtrinsic => Model != ThermalTollExtrinsicPolicy.SuppliedPlan;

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

internal sealed record ResolvedThermalTollContract(
    ThermalTollTerms TollTerms,
    ThermalInitialState InitialState,
    ImmutableArray<ThermalDispatchInterval> SuppliedDispatch,
    QuantitySpecification RightQuantity,
    QuoteSpecification PowerQuote,
    QuoteSpecification FuelQuote,
    string FuelQuantityBasis,
    ExactDecimal VariableCostPerMwh,
    ImmutableArray<ThermalTollExtrinsicIntervalSpec> Intervals,
    ImmutableArray<ThermalTollFixedFeeItem> FixedFees,
    string CurrencyLabel,
    string PowerUnitLabel,
    string FuelUnitLabel);

/// <summary>
/// Authorized thermal power tolling valuation-policy persistence, Slice 8A volatility and correlation binding
/// resolution, and interactive extrinsic valuation / Greeks adapter (D512 Increment 8 Slice 8C / D577).
/// </summary>
public sealed class ThermalTollExtrinsicStore(PreviewDatabase database)
{
    public const string PolicyConvention = "thermal_toll_valuation_policy_v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly AmountFormat Display = new(6, CashTieRule.ToEven, false, true);
    private static readonly AmountFormat GreekDisplay = new(6, CashTieRule.ToEven, false, true);
    private static readonly ExactDecimal One = ExactDecimal.Parse("1");
    private static readonly ExactDecimal MinusOne = ExactDecimal.Parse("-1");
    private Guid Catalog => database.Manifest.CatalogId;

    internal static string Refusal(string code) => code switch
    {
        "thermal_toll_input" => "Supply a complete thermal tolling valuation policy command with exact trade, revision, reason and typed parameters.",
        "thermal_toll_request_conflict" => "This request identity was already used for a different valuation policy command. Recover its outcome or send a new request.",
        "thermal_toll_policy_stale" => "The valuation policy changed since it was read. Reload the contract and record again.",
        "thermal_toll_policy_time" => "The effective time cannot precede the latest recorded valuation policy revision.",
        "thermal_toll_extrinsic_kind" => "Extrinsic thermal tolling valuation applies only to thermal power operating rights.",
        "thermal_toll_extrinsic_policy" => "Select a supported stochastic thermal tolling model and supply all required parameters explicitly.",
        "thermal_toll_extrinsic_terms" => "Extrinsic thermal tolling requires a booked thermal operating right with one floating power leg and one floating fuel leg on distinct curves.",
        "thermal_toll_extrinsic_marks" => "Extrinsic thermal tolling requires monthly power and fuel volatility marks (or certified ATM surface bindings) and power-fuel correlation marks for every delivery month.",
        "thermal_toll_extrinsic_price" => "Stochastic thermal tolling models calibrated to relative log-return volatility marks require strictly positive forward power and fuel prices on every interval (negative spark spreads remain supported natively).",
        "thermal_toll_extrinsic_infeasible" => "No physically admissible schedule on this dispatch ladder satisfies the facility minimum up/down times, startup lead time, ramp limits, start cap and terminal obligations.",
        "thermal_toll_extrinsic_work" => "The selected dispatch levels, path count or horizon exceeds the thermal tolling valuation work budget. A short startup notice limits the lattice models to short horizons.",
        "thermal_toll_extrinsic_numeric" => "The stochastic thermal tolling solver exceeded its finite numerical range for the selected inputs.",
        "thermal_toll_quantity" => "A thermal tolling right is one exclusive right bound exactly once.",
        "operating_delivery_lifecycle" => "The thermal tolling horizon has started; extrinsic valuation applies only to unstarted horizons.",
        "operating_position_unavailable" => "The selected thermal operating right is not available under the current context and physical permissions.",
        "operating_booking_denied" => "Current authority does not permit reading or recording this thermal tolling valuation policy.",
        _ => "The thermal tolling extrinsic valuation request could not be completed under the selected context."
    };

    internal static object ModelDescriptors() => new object[]
    {
        new
        {
            model = ThermalTollExtrinsicPolicy.SuppliedPlan,
            kind = "supplied_plan",
            dayCount = (string?)null,
            numericalPolicy = (string?)null
        },
        new
        {
            model = ThermalTollExtrinsicPolicy.TwoFactorLatticeDp,
            kind = "extrinsic",
            dayCount = ThermalTollExtrinsicPolicy.DayCountActual365,
            numericalPolicy = ThermalTollExtrinsicPolicy.TwoFactorLatticeNumericalPolicy,
            maxMeanReversionRate = ThermalTollTwoFactorLatticeParameters.MaxMeanReversionRate.ToString(),
            minDispatchLevels = ThermalTollTwoFactorLatticeParameters.MinDispatchLevels,
            maxDispatchLevels = ThermalTollTwoFactorLatticeParameters.MaxDispatchLevels
        },
        new
        {
            model = ThermalTollExtrinsicPolicy.TwoFactorLsmcModel,
            kind = "extrinsic",
            dayCount = ThermalTollExtrinsicPolicy.DayCountActual365,
            numericalPolicy = ThermalTollExtrinsicPolicy.TwoFactorLsmcNumericalPolicy,
            maxMeanReversionRate = ThermalTollTwoFactorLsmcParameters.MaxMeanReversionRate.ToString(),
            minDispatchLevels = ThermalTollTwoFactorLsmcParameters.MinDispatchLevels,
            maxDispatchLevels = ThermalTollTwoFactorLsmcParameters.MaxDispatchLevels,
            minPaths = ThermalTollTwoFactorLsmcParameters.MinPaths,
            maxPaths = ThermalTollTwoFactorLsmcParameters.MaxPaths,
            basisOrders = new[] { 1, 2 }
        },
        new
        {
            model = ThermalTollExtrinsicPolicy.OneFactorSparkLatticeDp,
            kind = "extrinsic",
            dayCount = ThermalTollExtrinsicPolicy.DayCountActual365,
            numericalPolicy = ThermalTollExtrinsicPolicy.OneFactorSparkNumericalPolicy,
            maxMeanReversionRate = ThermalTollOneFactorSparkLatticeParameters.MaxMeanReversionRate.ToString(),
            minDispatchLevels = ThermalTollOneFactorSparkLatticeParameters.MinDispatchLevels,
            maxDispatchLevels = ThermalTollOneFactorSparkLatticeParameters.MaxDispatchLevels
        }
    };

    internal static ThermalTollExtrinsicPolicy ParseExtrinsicPolicy(string model, JsonElement? parameters)
    {
        if (string.IsNullOrWhiteSpace(model) || model == ThermalTollExtrinsicPolicy.SuppliedPlan)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                "Select one of the three supported stochastic thermal tolling models explicitly.");
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                "Supply the exact typed parameters object for the selected stochastic thermal tolling model.");

        static void RequireExactKeys(JsonElement el, params string[] expected)
        {
            var actual = el.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            if (actual.Count != expected.Length || !expected.All(actual.Contains))
                throw new MarketDataException("thermal_toll_extrinsic_policy",
                    "Supply only the exact required parameters for the selected stochastic thermal tolling model.");
        }

        static ExactDecimal ParseDecimalField(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String)
                throw new MarketDataException("thermal_toll_extrinsic_policy", $"Supply exact decimal parameter '{name}'.");
            try { return ExactDecimal.Parse(prop.GetString()!); }
            catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or MarketDataException)
            {
                throw new MarketDataException("thermal_toll_extrinsic_policy", $"Parameter '{name}' must be an exact decimal number.");
            }
        }

        static int ParseIntField(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var v))
                throw new MarketDataException("thermal_toll_extrinsic_policy", $"Supply integer parameter '{name}'.");
            return v;
        }

        static long ParseLongField(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt64(out var v))
                throw new MarketDataException("thermal_toll_extrinsic_policy", $"Supply integer parameter '{name}'.");
            return v;
        }

        ThermalTollExtrinsicPolicy policy = model switch
        {
            ThermalTollExtrinsicPolicy.OneFactorSparkLatticeDp => BuildOneFactor(obj),
            ThermalTollExtrinsicPolicy.TwoFactorLatticeDp => BuildTwoFactorLattice(obj),
            ThermalTollExtrinsicPolicy.TwoFactorLsmcModel => BuildTwoFactorLsmc(obj),
            _ => throw new MarketDataException("thermal_toll_extrinsic_policy",
                "Select a supported stochastic thermal tolling model explicitly.")
        };

        policy.Validate();
        return policy;

        static ThermalTollExtrinsicPolicy BuildOneFactor(JsonElement el)
        {
            RequireExactKeys(el, "meanReversionRate", "dispatchLevels");
            return ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(
                ParseDecimalField(el, "meanReversionRate"),
                ParseIntField(el, "dispatchLevels")));
        }

        static ThermalTollExtrinsicPolicy BuildTwoFactorLattice(JsonElement el)
        {
            RequireExactKeys(el, "powerMeanReversionRate", "fuelMeanReversionRate", "dispatchLevels");
            return ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(
                ParseDecimalField(el, "powerMeanReversionRate"),
                ParseDecimalField(el, "fuelMeanReversionRate"),
                ParseIntField(el, "dispatchLevels")));
        }

        static ThermalTollExtrinsicPolicy BuildTwoFactorLsmc(JsonElement el)
        {
            RequireExactKeys(el, "powerMeanReversionRate", "fuelMeanReversionRate", "dispatchLevels", "pathCount", "seed", "basisOrder");
            return ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(
                ParseDecimalField(el, "powerMeanReversionRate"),
                ParseDecimalField(el, "fuelMeanReversionRate"),
                ParseIntField(el, "dispatchLevels"),
                ParseIntField(el, "pathCount"),
                ParseLongField(el, "seed"),
                ParseIntField(el, "basisOrder")));
        }
    }

    internal static async Task<ImmutableDictionary<Guid, RetainedThermalTollValuationPolicy>> ReadActivePolicies(
        NpgsqlConnection connection,
        Guid catalog,
        IEnumerable<Guid> instrumentIds,
        CancellationToken ct)
    {
        var ids = instrumentIds.Distinct().Order().ToArray();
        if (ids.Length == 0)
            return ImmutableDictionary<Guid, RetainedThermalTollValuationPolicy>.Empty;

        var map = ImmutableDictionary.CreateBuilder<Guid, RetainedThermalTollValuationPolicy>();
        foreach (var chunk in ids.Chunk(512))
        {
            await using var cmd = ScheduleStore.Command(
                connection,
                "SELECT security.read_thermal_toll_valuation_policies($1,$2::uuid[])::text",
                catalog, chunk);
            var json = (string)(await cmd.ExecuteScalarAsync(ct))!;
            var arr = JsonSerializer.Deserialize<JsonElement>(json);
            foreach (var row in arr.EnumerateArray())
            {
                var instId = row.Id("instrumentId");
                JsonElement? paramEl = row.TryGetProperty("parameters", out var p) && p.ValueKind != JsonValueKind.Null
                    ? p.Clone()
                    : null;
                map[instId] = new RetainedThermalTollValuationPolicy(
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

    private static CurveRequest ResolveFlatCurveRequest(
        PreviewData data,
        InputFrame frame,
        StructuredPowerPriceInput price,
        QuoteSpecification quote,
        DeliveryInterval[] grid,
        string legLabel)
    {
        if (price.Mode != "selected_contract_flat_v1" || price.FixedPrice is not null ||
            price.CurveCode is not { } curve || price.ContractId is not { } contract)
        {
            throw new MarketDataException("thermal_toll_extrinsic_terms",
                $"Extrinsic thermal tolling requires a floating curve projection on the {legLabel} leg.");
        }
        var requests = data.Requests(frame, curve);
        var selected = requests.Where(x => x.Contract.Id == contract).Take(2).ToArray();
        var definitions = data.Definitions["curves"].Where(x => x.Text("code") == curve).Take(2).ToArray();
        var contracts = data.ContractRows(contract).Take(2).ToArray();
        if (selected.Length != 1 || definitions.Length != 1 || definitions[0].Text("quote_code") != quote.Key.Code ||
            contracts.Length != 1 || contracts[0].DeliveryFrom > grid[0].OperatingDate || contracts[0].DeliveryTo <= grid[^1].OperatingDate)
        {
            throw new MarketDataException("thermal_toll_extrinsic_terms",
                $"The booked {legLabel} projection contract must be authorized and cover every operating date of the thermal toll.");
        }
        return selected[0];
    }

    private static ImmutableArray<CurveRequest> ResolveFuelRequests(PreviewData data, InputFrame frame,
        StructuredPowerPriceInput price, QuoteSpecification quote, DeliveryInterval[] grid)
    {
        if (price.Mode == StructuredPowerPreview.GasDayProjection)
            return StructuredPowerPreview.GasDayFuelRequests(data, frame, price, quote, grid);

        var flat = ResolveFlatCurveRequest(data, frame, price, quote, grid, "fuel");
        return [.. Enumerable.Repeat(flat, grid.Length)];
    }

    private sealed record ThermalTollFacilityEnvelope(
        StructuredPowerFacilityVersion Facility,
        bool HasLocation,
        string? LocationClockCode);

    internal static async Task<ResolvedThermalTollContract> ResolveContract(
        NpgsqlConnection connection,
        Guid catalog,
        PreviewData data,
        InputFrame frame,
        OperatingPosition position,
        CancellationToken ct)
    {
        if (position.Physical.Text("kind") != "thermal")
            throw new MarketDataException("thermal_toll_extrinsic_kind", Refusal("thermal_toll_extrinsic_kind"));
        if (data.DefinitionRevision.RevisionId != position.Definition || data.ReferenceRevision != position.Reference)
            throw new MarketDataException("operating_market_context", "Read the thermal toll with its own market definition and reference revision.");

        ThermalTollFacilityEnvelope envelope;
        await using (var facCmd = ScheduleStore.Command(connection, "SELECT security.read_thermal_toll_facility($1,$2)::text", catalog, position.Binding))
        {
            var facText = (string?)await facCmd.ExecuteScalarAsync(ct);
            envelope = facText is not null
                ? JsonSerializer.Deserialize<ThermalTollFacilityEnvelope>(facText, Json)!
                : throw new MarketDataException("operating_position_unavailable", Refusal("operating_position_unavailable"));
        }
        if (!envelope.HasLocation)
            throw new MarketDataException("structured_power_reference", "The retained facility location is not available in the pinned reference revision.");
        return ResolveBookedPlan(data, frame, envelope.Facility, envelope.LocationClockCode, position.Terms(frame.Id).Plan);
    }

    internal static ResolvedThermalTollContract ResolveBookedPlan(PreviewData data, InputFrame frame,
        StructuredPowerFacilityVersion facility, string? locationClock, StructuredPowerPreviewRequest plan)
    {
        if (facility.Terms.Kind != "thermal")
            throw new MarketDataException("thermal_toll_extrinsic_kind", Refusal("thermal_toll_extrinsic_kind"));

        var from = StructuredPowerPreview.Instant(facility.EffectiveFrom);
        var to = StructuredPowerPreview.Instant(facility.EffectiveTo);
        var resolved = StructuredPowerPreview.ResolveTerms(
            data, facility.Terms, from, to, locationVerified: true, verifiedLocationClock: locationClock);

        if (plan.ThermalState is not { } state || plan.ThermalDispatch is not { Length: > 0 } dispatchInput)
            throw new MarketDataException("thermal_toll_extrinsic_terms", "The booked thermal operating right requires complete thermal state and dispatch intervals.");

        var grid = BuildGrid(resolved, plan.Grid, dispatchInput.Length);
        var terminal = state.TerminalPolicy == "require_minimum_times_satisfied"
            ? ThermalTerminalPolicy.RequireMinimumTimesSatisfied
            : throw new MarketDataException("thermal_toll_extrinsic_terms", "Extrinsic thermal tolling requires the strict minimum-times-satisfied terminal policy.");
        var guaranteedFuel = new ThermalFuelTerms(
            new QuantityFactor(ExactDecimal.Parse(state.GuaranteedHeatRate), resolved.Fuel!.Key, resolved.Energy.Key, QuantityFactor.Implementation),
            new Quantity(ExactDecimal.Parse(state.GuaranteedNoLoadFuelPerHour), resolved.Fuel.Key),
            new Quantity(ExactDecimal.Parse(state.GuaranteedStartupFuel), resolved.Fuel.Key));
        var tollTerms = new ThermalTollTerms(resolved.Thermal!, guaranteedFuel, terminal, state.NumericalPolicy);
        var openingCommitment = state.Commitment switch
        {
            "online" => ThermalCommitment.Online,
            "offline" => ThermalCommitment.Offline,
            _ => throw new MarketDataException("thermal_toll_extrinsic_terms", "Supply an explicit online or offline initial commitment state.")
        };
        var initialState = new ThermalInitialState(
            StructuredPowerPreview.Instant(state.At),
            openingCommitment,
            TimeSpan.FromMinutes(state.ElapsedMinutes),
            new Quantity(ExactDecimal.Parse(state.PreviousOutputMw), resolved.Power!.Key),
            state.StartsUsed);
        var suppliedDispatch = dispatchInput.Select((x, n) => new ThermalDispatchInterval(
            grid[n],
            x.Commitment == "online" ? ThermalCommitment.Online : ThermalCommitment.Offline,
            new Quantity(ExactDecimal.Parse(x.OutputMw), resolved.Power.Key),
            new Quantity(ExactDecimal.Parse(x.AvailableMw), resolved.Power.Key),
            x.StartupInstructionAt is { } at ? StructuredPowerPreview.Instant(at) : null)).ToImmutableArray();

        // Extract financial structure from either legacy Valuation or v2 Composition.
        QuoteSpecification RequireQuote(string code, QuantitySpecification qty, ReferenceKey currency)
        {
            var matches = data.QuoteRows(code).Take(2).ToArray();
            if (matches.Length != 1 || matches[0].Key.Revision != data.ReferenceRevision ||
                matches[0].Kind != QuoteKind.Outright || matches[0].Currency != currency || matches[0].Quantity != qty.Key)
                throw new MarketDataException("thermal_toll_extrinsic_terms", "Booked power and fuel quotes must be authorized outright quotes in one currency.");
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
                throw new MarketDataException("thermal_toll_extrinsic_terms", "Booked thermal toll requires an exact compatible resource-right quantity.");
            }
            if (qty.Unit.Code != "resource_right" || qty.Commodity != resolved.Energy.Commodity)
                throw new MarketDataException("thermal_toll_extrinsic_terms", "Booked thermal toll requires an exact compatible resource-right quantity.");
            return qty;
        }

        QuoteSpecification powerQuote, fuelQuote;
        QuantitySpecification rightQuantity;
        ReferenceKey currency;
        CurveRequest powerReq;
        ImmutableArray<CurveRequest> fuelRequests;
        string fuelBasis;
        ExactDecimal variableCostPerMwh = default;
        var fixedFees = ImmutableArray.CreateBuilder<ThermalTollFixedFeeItem>();
        PaymentRule? powerPayRule = null, fuelPayRule = null;
        var powerTiming = ValueTimingKind.UtcPaymentDay;
        var fuelTiming = ValueTimingKind.UtcPaymentDay;

        if (plan.Valuation is { } val)
        {
            if (val.Discounting)
                throw new MarketDataException("thermal_toll_extrinsic_terms", "Booked thermal valuation discounting requires a separately admitted currency-rate operation.");
            if (val.StartupPrice is not null || val.StartupQuoteCode is not null || val.StartupFeeBasis is not null)
                throw new MarketDataException("thermal_toll_extrinsic_terms", "Startup fees require an admitted start-count quote.");
            currency = new ReferenceKey(data.ReferenceRevision, val.CurrencyCode);
            rightQuantity = RequireRight(val.RightQuantityCode);
            powerQuote = RequireQuote(val.EnergyPrice.QuoteCode, resolved.Energy, currency);
            if (val.FuelPrice is null || val.FuelQuantityBasis is not ("guaranteed" or "consumption"))
                throw new MarketDataException("thermal_toll_extrinsic_terms", "Thermal tolling requires an explicit floating fuel leg and fuel quantity basis.");
            fuelQuote = RequireQuote(val.FuelPrice.QuoteCode, resolved.Fuel, currency);
            fuelBasis = val.FuelQuantityBasis;
            var payRule = StructuredPowerPreview.OperatingPayment(val.PaymentRule);
            powerPayRule = payRule;
            fuelPayRule = payRule;
            powerReq = ResolveFlatCurveRequest(data, frame, val.EnergyPrice, powerQuote, grid, "power");
            fuelRequests = ResolveFuelRequests(data, frame, val.FuelPrice, fuelQuote, grid);
            if (val.VariablePrice is { } varPx)
            {
                var parsedVar = ExactDecimal.Parse(varPx);
                if (parsedVar.CompareTo(default) < 0)
                    throw new MarketDataException("thermal_toll_extrinsic_terms", "Variable O&M fee must be nonnegative.");
                variableCostPerMwh = powerQuote.Multiplier == One ? parsedVar : parsedVar * powerQuote.Multiplier;
            }
            if (val.AccessPrice is { } accPx && val.AccessQuoteCode is { } accQuoteCode)
            {
                var accQuote = RequireQuote(accQuoteCode, rightQuantity, currency);
                var parsedAcc = ExactDecimal.Parse(accPx);
                var accAmount = accQuote.Multiplier == One ? parsedAcc : parsedAcc * accQuote.Multiplier;
                fixedFees.Add(new ThermalTollFixedFeeItem(
                    "access_fee", MinusOne, accAmount, MonthlyPaymentAt(grid[0], payRule), ValueTimingKind.UtcPaymentDay));
            }
        }
        else if (plan.Composition is { } comp)
        {
            if (comp.Discounting)
                throw new MarketDataException("thermal_toll_extrinsic_terms", "Booked thermal composition discounting requires a separately admitted currency-rate operation.");
            currency = new ReferenceKey(data.ReferenceRevision, comp.CurrencyCode);
            rightQuantity = RequireRight(comp.RightQuantityCode);

            StructuredPowerOperatingSideInput? powerSide = null;
            StructuredPowerOperatingSideInput? fuelSide = null;
            StructuredPowerOperatingSideInput? varSide = null;

            foreach (var side in comp.Sides)
            {
                if (side.QuantitySource == "horizon_right")
                {
                    if (side.Price.Mode != "fixed" || side.Price.FixedPrice is not { } fp || side.PaymentRule is null)
                        throw new MarketDataException("thermal_toll_extrinsic_terms", "Horizon right fees in extrinsic thermal tolling must be fixed payment sides.");
                    var qSpec = RequireQuote(side.Price.QuoteCode, rightQuantity, currency);
                    var rule = StructuredPowerPreview.OperatingPayment(side.PaymentRule);
                    var amt = ExactDecimal.Parse(fp);
                    if (qSpec.Multiplier != One) amt *= qSpec.Multiplier;
                    fixedFees.Add(new ThermalTollFixedFeeItem(
                        side.Name, ExactDecimal.Parse(side.Coefficient), amt, MonthlyPaymentAt(grid[0], rule), ValueTimingKind.UtcPaymentDay));
                }
                else if (side.QuantitySource == "energy_output" && side.Price.Mode == "selected_contract_flat_v1")
                {
                    if (powerSide is not null || side.Coefficient != "1")
                        throw new MarketDataException("thermal_toll_extrinsic_terms", "Extrinsic thermal tolling requires exactly one long (+1) floating power output side.");
                    powerSide = side;
                }
                else if (side.QuantitySource == "energy_output" && side.Price.Mode == "fixed")
                {
                    if (varSide is not null || side.Coefficient != "-1")
                        throw new MarketDataException("thermal_toll_extrinsic_terms", "Extrinsic thermal tolling supports at most one short (-1) fixed variable O&M fee side on energy output.");
                    varSide = side;
                }
                else if (side.QuantitySource is "guaranteed_fuel" or "consumption_fuel" &&
                    side.Price.Mode is "selected_contract_flat_v1" or StructuredPowerPreview.GasDayProjection)
                {
                    if (fuelSide is not null || side.Coefficient != "-1")
                        throw new MarketDataException("thermal_toll_extrinsic_terms", "Extrinsic thermal tolling requires exactly one short (-1) floating fuel input side.");
                    fuelSide = side;
                }
                else
                {
                    throw new MarketDataException("thermal_toll_extrinsic_terms",
                        "This composed thermal operating right contains side definitions outside the extrinsic thermal tolling contract shape.");
                }
            }

            if (powerSide is null || fuelSide is null)
                throw new MarketDataException("thermal_toll_extrinsic_terms",
                    "Extrinsic thermal tolling requires both a floating power output side and a floating fuel input side.");

            powerQuote = RequireQuote(powerSide.Price.QuoteCode, resolved.Energy, currency);
            fuelQuote = RequireQuote(fuelSide.Price.QuoteCode, resolved.Fuel, currency);
            fuelBasis = fuelSide.QuantitySource == "guaranteed_fuel" ? "guaranteed" : "consumption";
            powerReq = ResolveFlatCurveRequest(data, frame, powerSide.Price, powerQuote, grid, "power");
            fuelRequests = ResolveFuelRequests(data, frame, fuelSide.Price, fuelQuote, grid);
            if (powerSide.Kind == "payment")
            {
                powerPayRule = StructuredPowerPreview.OperatingPayment(powerSide.PaymentRule!);
                powerTiming = ValueTimingKind.UtcPaymentDay;
            }
            else
            {
                powerTiming = ValueTimingKind.Instant;
            }
            if (fuelSide.Kind == "payment")
            {
                fuelPayRule = StructuredPowerPreview.OperatingPayment(fuelSide.PaymentRule!);
                fuelTiming = ValueTimingKind.UtcPaymentDay;
            }
            else
            {
                fuelTiming = ValueTimingKind.Instant;
            }
            if (varSide is not null)
            {
                if (varSide.Kind != powerSide.Kind)
                    throw new MarketDataException("thermal_toll_extrinsic_terms",
                        "Variable O&M fee side timing must match the floating power output side.");
                if (varSide.Kind == "payment")
                {
                    if (varSide.PaymentRule is null || StructuredPowerPreview.OperatingPayment(varSide.PaymentRule) != powerPayRule)
                        throw new MarketDataException("thermal_toll_extrinsic_terms",
                            "Variable O&M fee side payment rule must match the floating power output side.");
                }
                var varQuote = RequireQuote(varSide.Price.QuoteCode, resolved.Energy, currency);
                var parsedVar = ExactDecimal.Parse(varSide.Price.FixedPrice!);
                if (parsedVar.CompareTo(default) < 0)
                    throw new MarketDataException("thermal_toll_extrinsic_terms", "Variable O&M fee must be nonnegative.");
                variableCostPerMwh = varQuote.Multiplier == One ? parsedVar : parsedVar * varQuote.Multiplier;
            }
        }
        else
        {
            throw new MarketDataException("thermal_toll_extrinsic_terms", "The booked thermal right carries no recognized valuation or composition block.");
        }

        if (powerReq.Curve == fuelRequests[0].Curve)
            throw new MarketDataException("thermal_toll_extrinsic_terms", "Extrinsic thermal tolling requires distinct power and fuel curves.");

        var specs = ImmutableArray.CreateBuilder<ThermalTollExtrinsicIntervalSpec>(grid.Length);
        for (var i = 0; i < grid.Length; i++)
        {
            var interval = grid[i];
            var pPayAt = powerPayRule is not null ? MonthlyPaymentAt(interval, powerPayRule) : interval.End;
            var fPayAt = fuelPayRule is not null ? MonthlyPaymentAt(interval, fuelPayRule) : interval.End;
            specs.Add(new ThermalTollExtrinsicIntervalSpec(
                interval,
                suppliedDispatch[i].Available,
                powerReq,
                fuelRequests[i],
                pPayAt,
                powerTiming,
                fPayAt,
                fuelTiming));
        }

        var currencyLabel = data.ReferenceRows("currencies", "code", currency.Code).SingleOrDefault().OptionalText("display_code")
            ?? currency.Code.ToUpperInvariant();
        var powerUnitLabel = data.UnitLabel(PriceUnit.FromQuote(powerQuote));
        var fuelUnitLabel = data.UnitLabel(PriceUnit.FromQuote(fuelQuote));

        return new ResolvedThermalTollContract(
            tollTerms,
            initialState,
            suppliedDispatch,
            rightQuantity,
            powerQuote,
            fuelQuote,
            fuelBasis,
            variableCostPerMwh,
            specs.MoveToImmutable(),
            fixedFees.ToImmutable(),
            currencyLabel,
            powerUnitLabel,
            fuelUnitLabel);
    }

    private static DeliveryInterval[] BuildGrid(StructuredPowerResolvedTerms resolved, StructuredPowerGridInput input, int count)
    {
        if (input is null || count < 1 || count > StructuredPowerPreview.MaximumPreviewIntervals ||
            !DateOnly.TryParseExact(input.OperatingDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ||
            day.Year is < 2000 or > 2099 || input.FirstInterval < 1)
            throw new MarketDataException("thermal_toll_extrinsic_terms", "The booked thermal right has an invalid native interval grid.");
        var first = PowerHours.Compile(day, day.AddDays(1), resolved.OperatingClock, TimeOfUse.All(resolved.CanonicalTerms.IntervalMinutes), [], resolved.CanonicalTerms.IntervalMinutes);
        if (input.FirstInterval > first.Length)
            throw new MarketDataException("thermal_toll_extrinsic_terms", "The selected first interval must exist on the native operating day.");
        var intervals = first.Skip(input.FirstInterval - 1).Select(x => x.Delivery).Take(count).ToList();
        while (intervals.Count < count)
        {
            day = day.AddDays(1);
            if (day.Year > 2099)
                throw new MarketDataException("thermal_toll_extrinsic_terms", "The native grid must remain within supported operating dates.");
            intervals.AddRange(PowerHours.Compile(day, day.AddDays(1), resolved.OperatingClock, TimeOfUse.All(resolved.CanonicalTerms.IntervalMinutes), [], resolved.CanonicalTerms.IntervalMinutes).Select(x => x.Delivery).Take(count - intervals.Count));
        }
        return [.. intervals];
    }

    internal static async Task<(ThermalTollExtrinsicMarks? Marks, ResolvedPortfolioVolatilityMarket Resolved)> ResolveMarks(
        NpgsqlConnection connection,
        Guid catalog,
        PreviewData data,
        InputFrame frame,
        MarketSnapshot snapshot,
        DateOnly businessDate,
        ResolvedThermalTollContract contract,
        FuturesOptionValuationPolicy? optionPolicy,
        ImmutableDictionary<(Guid DefinitionRevisionId, VolSurfaceProductRef Product), WorkerBoundVolSurface>? workerVolSurfaces,
        ImmutableDictionary<(Guid DefinitionRevisionId, string CurveCode), WorkerCurveVolBinding>? workerCurveVolBindings,
        CancellationToken ct)
    {
        var volRequests = contract.Intervals
            .SelectMany(r =>
            {
                var month = new DateOnly(r.Interval.OperatingDate.Year, r.Interval.OperatingDate.Month, 1);
                return new[] { (Curve: r.Power.Curve.Code, Month: month), (Curve: r.Fuel.Curve.Code, Month: month) };
            })
            .Distinct()
            .OrderBy(x => x.Curve, StringComparer.Ordinal)
            .ThenBy(x => x.Month)
            .ToImmutableArray();

        var resolved = await PortfolioVolatilityMarket.Resolve(
            connection, catalog, data, frame, snapshot, businessDate,
            volRequests, includeCorrelations: true, optionPolicy, workerVolSurfaces, workerCurveVolBindings, ct);

        var revision = data.DefinitionRevision;
        var volMarks = ImmutableArray.CreateBuilder<ThermalTollMonthlyVolatilityMark>(volRequests.Length);
        foreach (var (curve, month) in volRequests)
        {
            if (!resolved.Volatilities.TryGetValue((curve, month), out var input))
                return (null, resolved);
            volMarks.Add(new ThermalTollMonthlyVolatilityMark(new CurveKey(revision, curve), month, input));
        }

        var corrRequests = contract.Intervals
            .Select(r =>
            {
                var (first, second) = PortfolioVolatilityMarket.CanonicalPair(r.Power.Curve.Code, r.Fuel.Curve.Code);
                return (First: first, Second: second, Month: new DateOnly(r.Interval.OperatingDate.Year, r.Interval.OperatingDate.Month, 1));
            })
            .Distinct()
            .OrderBy(p => p.First, StringComparer.Ordinal)
            .ThenBy(p => p.Second, StringComparer.Ordinal)
            .ThenBy(p => p.Month)
            .ToArray();

        var corrMarks = ImmutableArray.CreateBuilder<ThermalTollCrossCurveCorrelationMark>(corrRequests.Length);
        foreach (var req in corrRequests)
        {
            if (!resolved.Correlations.TryGetValue(req, out var corr))
                return (null, resolved);
            corrMarks.Add(new ThermalTollCrossCurveCorrelationMark(
                new CurveKey(revision, req.First), new CurveKey(revision, req.Second), req.Month, corr.Correlation, corr.MarkId));
        }

        return (new ThermalTollExtrinsicMarks(volMarks.MoveToImmutable(), corrMarks.MoveToImmutable(), ExerciseMarks.HeldLogReturn), resolved);
    }

    internal static object VolatilitySourcesView(
        ResolvedThermalTollContract contract,
        ResolvedPortfolioVolatilityMarket resolved)
    {
        var bindingsByCurve = resolved.CurveVolBindings.ToDictionary(b => b.CurveCode, StringComparer.Ordinal);
        var powerCurve = contract.Intervals[0].Power.Curve.Code;
        var fuelCurve = contract.Intervals[0].Fuel.Curve.Code;
        var legs = new[] { (Role: "power", Curve: powerCurve), (Role: "fuel", Curve: fuelCurve) };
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
        ResolvedThermalTollContract contract,
        ResolvedPortfolioVolatilityMarket resolved)
    {
        var pairs = contract.Intervals
            .Select(r =>
            {
                var (first, second) = PortfolioVolatilityMarket.CanonicalPair(r.Power.Curve.Code, r.Fuel.Curve.Code);
                return (First: first, Second: second, Month: new DateOnly(r.Interval.OperatingDate.Year, r.Interval.OperatingDate.Month, 1));
            })
            .Distinct()
            .OrderBy(p => p.Month)
            .ThenBy(p => p.First, StringComparer.Ordinal)
            .ThenBy(p => p.Second, StringComparer.Ordinal)
            .ToArray();

        return pairs.Select(p => new
        {
            firstCurve = p.First,
            secondCurve = p.Second,
            month = p.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            correlation = resolved.Correlations.TryGetValue(p, out var c) ? c.Correlation : null
        }).ToArray();
    }

    private static object DetailView(
        Guid tradeId,
        ResolvedThermalTollContract contract,
        ThermalTollExtrinsicPolicy policy,
        ThermalTollExtrinsicValuationDetail detail,
        ResolvedPortfolioVolatilityMarket resolved,
        object? greeks = null,
        object? contextView = null) => new
    {
        tradeId,
        context = contextView,
        model = detail.Model,
        dayCount = policy.DayCount,
        numericalPolicy = policy.NumericalPolicy,
        measure = OperatingPositions.ExtrinsicMeasure,
        measureLabel = OperatingPositions.ExtrinsicMeasureLabel,
        currency = contract.CurrencyLabel,
        powerUnit = contract.PowerUnitLabel,
        fuelUnit = contract.FuelUnitLabel,
        fuelQuantityBasis = contract.FuelQuantityBasis,
        heatRate = (contract.FuelQuantityBasis == "guaranteed"
            ? contract.TollTerms.GuaranteedFuel.IncrementalHeatRate.Value
            : contract.TollTerms.ConsumptionFuel.IncrementalHeatRate.Value).ToString(),
        variableCostPerMwh = contract.VariableCostPerMwh.ToString(),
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
        expectedTotalEnergyMwh = detail.ExpectedTotalEnergyMwh.ToString(),
        expectedTotalFuel = detail.ExpectedTotalFuel.ToString(),
        expectedTotalStarts = detail.ExpectedTotalStarts.ToString(),
        volatilitySources = VolatilitySourcesView(contract, resolved),
        correlationSources = CorrelationSourcesView(contract, resolved),
        expectedIntervals = detail.ExpectedIntervals.Select(r => new
        {
            start = r.Interval.Start.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            end = r.Interval.End.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            operatingDate = r.Interval.OperatingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            hourBeginning = r.Interval.HourBeginning,
            minute = r.Interval.Minute,
            expectedOutputMw = r.ExpectedOutputMw.ToString(),
            expectedEnergyMwh = r.ExpectedEnergyMwh.ToString(),
            expectedFuel = r.ExpectedFuel.ToString(),
            expectedOnlineProbability = r.ExpectedOnlineProbability.ToString(),
            expectedStartProbability = r.ExpectedStartProbability.ToString(),
            availableMw = r.AvailableMw.ToString(),
            forwardPowerPrice = r.ForwardPowerPrice.ToString(),
            forwardFuelPrice = r.ForwardFuelPrice.ToString(),
            forwardSparkSpread = r.ForwardSparkSpread.ToString(),
            powerVolatility = r.PowerVolatility.ToString(),
            fuelVolatility = r.FuelVolatility.ToString(),
            powerFuelCorrelation = r.PowerFuelCorrelation.ToString()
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

    private async Task<(OperatingPosition Position, (PreviewData Data, InputFrame Frame) Source,
        ResolvedThermalTollContract Contract)> ResolvePreview(NpgsqlConnection c, PreviewData data,
        InputFrame frame, Guid tradeId, CancellationToken ct)
    {
        if (tradeId == Guid.Empty)
            throw new MarketDataException("thermal_toll_input", "Select an exact booked thermal operating right.");
        var position = await OperatingPositions.Read(c, database.Manifest, [], [], ct, trade: tradeId) is [var pos]
            ? pos
            : throw new MarketDataException("operating_position_unavailable", Refusal("operating_position_unavailable"));
        var source = await ResolvePositionSource(c, data, frame, position, ct);
        var contract = await ResolveContract(c, Catalog, source.Data, source.Frame, position, ct);
        if (contract.InitialState.At <= source.Frame.At)
            throw new MarketDataException("operating_delivery_lifecycle", Refusal("operating_delivery_lifecycle"));

        return (position, source, contract);
    }

    /// <summary>Operating value on supplied price scenarios with binding startup notice.</summary>
    public async Task<object> PreviewScenarios(NpgsqlConnection c, PreviewData data, InputFrame frame,
        ThermalScenarioPreviewRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (_, source, contract) = await ResolvePreview(c, data, frame, request.TradeId, ct);
        if (source.Frame.ContextId is not { } contextId)
            throw new MarketDataException("operating_market_context", "Select a certified knowledge context.");
        var result = ThermalScenarioToll.Price(contract.TollTerms, contract.InitialState, contract.SuppliedDispatch,
            contract.Intervals, contract.FuelQuantityBasis, contract.VariableCostPerMwh, request.Inputs, ct);
        return new
        {
            request.TradeId, contextId, contract.CurrencyLabel, contract.FuelUnitLabel, contract.FuelQuantityBasis,
            operatingOnly = true, result
        };
    }

    /// <summary>Interactive extrinsic thermal tolling evaluation (side-by-side comparison and optional Greeks; mutates nothing).</summary>
    public async Task<object> EvaluateExtrinsic(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        ThermalTollExtrinsicRequest request,
        CancellationToken ct)
    {
        if (request is null)
            throw new MarketDataException("thermal_toll_input", "Select an exact booked thermal operating right.");
        var (position, source, contract) = await ResolvePreview(c, data, frame, request.TradeId, ct);
        var policy = ParseExtrinsicPolicy(request.Model, request.Parameters);
        var contextId = source.Frame.ContextId
            ?? throw new MarketDataException("operating_market_context", "Extrinsic thermal tolling valuation requires a certified knowledge context.");
        var context = PinnedContext.Exact((await new KnowledgeResolver(Catalog).Read(c, contextId, ct)).Context);
        var businessDate = PublishedSchedules.ContextDate(context);
        var snapshot = MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame), contextId, SchedulePreview.ParseAt(context.KnownAt));
        var (marks, resolved) = await ResolveMarks(c, Catalog, source.Data, source.Frame, snapshot, businessDate, contract, null, null, null, ct);
        if (marks is null)
            throw new MarketDataException("thermal_toll_extrinsic_marks", Refusal("thermal_toll_extrinsic_marks"));

        var instrument = ThermalTollExtrinsicInstrument.Compose(
            position.Binding,
            contract.TollTerms,
            contract.InitialState,
            contract.SuppliedDispatch,
            contract.RightQuantity,
            contract.PowerQuote,
            contract.FuelQuote,
            contract.FuelQuantityBasis,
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
        // Omit calculationContext so retained-context Blotter reads (where frame.Source == null) succeed with includeGreeks: true.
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
        RetainedThermalTollValuationPolicy active,
        CancellationToken ct)
    {
        if (!active.IsExtrinsic || position.Physical.Text("kind") != "thermal")
            return null;
        var key = new CatalogueSource(position.Definition, position.Reference.CatalogId, position.Reference.RevisionId);
        var source = await MarketInputSelection.Resolve(database, c, frame, key, [], false, ct, referenceScope: ReferenceReadScope.AllVisible);
        MarketInputSelection.Require(source, frame, key);
        var contextId = source.Frame.ContextId
            ?? throw new MarketDataException("operating_market_context", "Extrinsic thermal tolling valuation requires a certified knowledge context.");
        var contract = await ResolveContract(c, Catalog, source.Data, source.Frame, position, ct);
        if (contract.InitialState.At <= source.Frame.At)
            throw new MarketDataException("operating_delivery_lifecycle", Refusal("operating_delivery_lifecycle"));
        var policy = ParseExtrinsicPolicy(active.Model, active.Parameters);
        var context = PinnedContext.Exact((await new KnowledgeResolver(Catalog).Read(c, contextId, ct)).Context);
        var businessDate = PublishedSchedules.ContextDate(context);
        var snapshot = MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame), contextId, SchedulePreview.ParseAt(context.KnownAt));
        var (marks, resolved) = await ResolveMarks(c, Catalog, source.Data, source.Frame, snapshot, businessDate, contract, null, null, null, ct);
        if (marks is null)
            throw new MarketDataException("thermal_toll_extrinsic_marks", Refusal("thermal_toll_extrinsic_marks"));

        var instrument = ThermalTollExtrinsicInstrument.Compose(
            position.Binding,
            contract.TollTerms,
            contract.InitialState,
            contract.SuppliedDispatch,
            contract.RightQuantity,
            contract.PowerQuote,
            contract.FuelQuote,
            contract.FuelQuantityBasis,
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
        "thermal_toll_extrinsic_price" => "The symmetric price down-bump crosses zero under relative volatility marks; base valuation is shown without this sensitivity.",
        "vol_surface_wing_refused" => "The shocked forward crosses the fitted surface wing boundary; base valuation is shown without this sensitivity.",
        _ => Refusal(ex.Code)
    };

    private static object ComputeInteractiveGreeks(
        CustomCurves.PreparedMarket market,
        OperatingPosition position,
        ResolvedThermalTollContract contract,
        ThermalTollExtrinsicInstrument instrument,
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

        var powerCurve = contract.Intervals[0].Power.Curve;
        var fuelCurve = contract.Intervals[0].Fuel.Curve;
        var powerUnit = PriceUnit.FromQuote(contract.PowerQuote);
        var fuelUnit = PriceUnit.FromQuote(contract.FuelQuote);
        var powerBumpSize = ExactDecimal.Parse("0.50");
        var fuelBumpSize = ExactDecimal.Parse("0.05");

        ConnectedRiskBump MakePriceBump(CurveKey curve, PriceUnit unit, ExactDecimal bumpSize)
        {
            var curvePoints = market.Valuation.Scenario.Plan.Points.Values
                .Where(p => p.Key.Curve == curve)
                .ToArray();
            var coordinate = curvePoints.Length > 0 && curvePoints.All(p => CurveRiskAxes.Public(p, CurveShockCoordinate.MarketQuote))
                ? CurveShockCoordinate.MarketQuote
                : CurveShockCoordinate.ComputedOutput;
            return new ConnectedRiskBump(coordinate, new ParallelCurveTarget(curve), unit, bumpSize, ConnectedRiskBump.Convention);
        }

        var legSpecs = new[]
        {
            (Role: "power", Curve: powerCurve, UnitLabel: contract.PowerUnitLabel, BumpSize: powerBumpSize, Bump: MakePriceBump(powerCurve, powerUnit, powerBumpSize)),
            (Role: "fuel", Curve: fuelCurve, UnitLabel: contract.FuelUnitLabel, BumpSize: fuelBumpSize, Bump: MakePriceBump(fuelCurve, fuelUnit, fuelBumpSize))
        };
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
            var combinedRun = RiskEngine.CalculateExact(prepared, priceBumps, allVolBumps.MoveToImmutable(), RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings);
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
            for (var i = 0; i < legSpecs.Length; i++)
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
                    refusals.Add(new { target = legSpecs[i].Curve.Code, kind = "price", code = ex.Code, message = GreekRefusalMessage(ex) });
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

        return new
        {
            powerBumpSize = powerBumpSize.ToString(),
            fuelBumpSize = fuelBumpSize.ToString(),
            volatilityBumpSize = volBumpSize.ToString(),
            powerUnit = contract.PowerUnitLabel,
            fuelUnit = contract.FuelUnitLabel,
            currency = contract.CurrencyLabel,
            curves = curveGreeks,
            parallelVegas,
            monthlyVegas,
            refusals
        };
    }

    private static string PolicyCommand(ThermalTollValuationPolicyRecordRequest r) =>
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

    public async Task<ThermalTollValuationPolicyReceipt?> PreparePolicy(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        ThermalTollValuationPolicyRecordRequest request,
        CancellationToken ct)
    {
        RequireWriteContext(request.Context);
        if (request.OperationId == Guid.Empty || request.TradeId == Guid.Empty || string.IsNullOrWhiteSpace(request.Reason))
            throw new MarketDataException("thermal_toll_input", Refusal("thermal_toll_input"));

        var cmdJson = PolicyCommand(request);
        await using (var replayCmd = ScheduleStore.Command(c, "SELECT security.thermal_toll_valuation_policy_replay($1,$2::jsonb,$3)::text", Catalog, cmdJson, frame.At))
        {
            if (await replayCmd.ExecuteScalarAsync(ct) is string text)
                return JsonSerializer.Deserialize<ThermalTollValuationPolicyReceipt>(text, Json);
        }

        var position = await OperatingPositions.Read(c, database.Manifest, [], [], ct, trade: request.TradeId) is [var pos]
            ? pos
            : throw new MarketDataException("operating_position_unavailable", Refusal("operating_position_unavailable"));
        var source = await ResolvePositionSource(c, data, frame, position, ct);

        if (request.Model == ThermalTollExtrinsicPolicy.SuppliedPlan)
        {
            if (position.Physical.Text("kind") != "thermal")
                throw new MarketDataException("thermal_toll_extrinsic_kind", Refusal("thermal_toll_extrinsic_kind"));
            if (TradingInstant.Parse(position.From, "operating_delivery_lifecycle") <= source.Frame.At)
                throw new MarketDataException("operating_delivery_lifecycle", Refusal("operating_delivery_lifecycle"));
            if (request.Parameters is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined })
                throw new MarketDataException("thermal_toll_extrinsic_policy",
                    "Supplied-plan valuation takes no stochastic parameters.");
            return null;
        }

        var contract = await ResolveContract(c, Catalog, source.Data, source.Frame, position, ct);
        if (contract.InitialState.At <= source.Frame.At)
            throw new MarketDataException("operating_delivery_lifecycle", Refusal("operating_delivery_lifecycle"));
        var policy = ParseExtrinsicPolicy(request.Model, request.Parameters);
        // Validate floating curve legs, physical state graph feasibility, and work limits eagerly via Compose!
        _ = ThermalTollExtrinsicInstrument.Compose(
            position.Binding,
            contract.TollTerms,
            contract.InitialState,
            contract.SuppliedDispatch,
            contract.RightQuantity,
            contract.PowerQuote,
            contract.FuelQuote,
            contract.FuelQuantityBasis,
            contract.VariableCostPerMwh,
            contract.Intervals,
            contract.FixedFees,
            policy,
            marks: null);
        return null;
    }

    public async Task<ThermalTollValuationPolicyReceipt> SavePolicy(
        NpgsqlConnection c,
        InputFrame frame,
        ThermalTollValuationPolicyRecordRequest request,
        CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(
            c,
            "SELECT security.record_thermal_toll_valuation_policy($1,$2::jsonb,$3)::text",
            Catalog, PolicyCommand(request), frame.At);
        var text = (string?)await cmd.ExecuteScalarAsync(ct);
        return text is not null
            ? JsonSerializer.Deserialize<ThermalTollValuationPolicyReceipt>(text, Json)!
            : throw new MarketDataException("thermal_toll_input", "Recording the thermal toll valuation policy returned no outcome.");
    }

    public async Task<JsonElement> PolicyHistory(
        NpgsqlConnection c,
        ThermalTollValuationPolicyHistoryRequest request,
        CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(
            c,
            "SELECT security.thermal_toll_valuation_policy_history($1,$2,$3,$4)::text",
            Catalog, request.TradeId, request.Offset, request.Limit);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement?> PolicyStatus(
        NpgsqlConnection c,
        ThermalTollValuationPolicyStatusRequest request,
        CancellationToken ct)
    {
        await using var cmd = ScheduleStore.Command(
            c,
            "SELECT security.thermal_toll_valuation_policy_status($1,$2)::text",
            Catalog, request.OperationId);
        return await cmd.ExecuteScalarAsync(ct) is string text
            ? JsonSerializer.Deserialize<JsonElement>(text)
            : null;
    }
}
