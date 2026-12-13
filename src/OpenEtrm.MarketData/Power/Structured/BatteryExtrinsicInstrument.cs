using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;

namespace OpenEtrm.MarketData.Power.Structured;

[EconomicDefinition("battery_resource_identity_v1")]
public sealed record BatteryResourceIdentity(
    [property: IdentityField] DefinitionRevision Definitions,
    [property: IdentityField] string Code,
    [property: IdentityField] ReferenceKey Location,
    [property: IdentityField] ReferenceKey Clock,
    [property: IdentityField] int IntervalMinutes,
    [property: IdentityField] ReferenceKey PowerSpec,
    [property: IdentityField] ReferenceKey EnergySpec,
    [property: IdentityField] Quantity MaximumChargePower,
    [property: IdentityField] Quantity MaximumDischargePower,
    [property: IdentityField] Quantity MinimumStoredEnergy,
    [property: IdentityField] Quantity MaximumStoredEnergy,
    [property: IdentityField] ExactDecimal ChargeEfficiency,
    [property: IdentityField] ExactDecimal DischargeEfficiency,
    [property: IdentityField] int MeterBoundary,
    [property: IdentityField] int LossPolicy,
    [property: IdentityField] int CapacityPolicy,
    [property: IdentityField] int SimultaneousOperation);

[EconomicDefinition("battery_opening_state_identity_v1")]
public sealed record BatteryOpeningStateIdentity(
    [property: IdentityField] DateTimeOffset At,
    [property: IdentityField] string StoredEnergyNumerator,
    [property: IdentityField] string StoredEnergyDenominator,
    [property: IdentityField] ReferenceKey StoredEnergySpec,
    [property: IdentityField] string ThroughputNumerator,
    [property: IdentityField] string ThroughputDenominator,
    [property: IdentityField] ReferenceKey ThroughputSpec);

[EconomicDefinition("battery_terminal_identity_v1")]
public sealed record BatteryTerminalIdentity(
    [property: IdentityField] Quantity MinimumStoredEnergy,
    [property: IdentityField] Quantity MaximumStoredEnergy);

[EconomicDefinition("battery_throughput_identity_v1")]
public sealed record BatteryThroughputIdentity(
    [property: IdentityField] int Policy,
    [property: IdentityField] Quantity? MaximumCumulative);

[EconomicDefinition("battery_interval_identity_v1")]
public sealed record BatteryIntervalIdentity(
    [property: IdentityField] DateTimeOffset Start,
    [property: IdentityField] DateTimeOffset End,
    [property: IdentityField] DateOnly OperatingDate,
    [property: IdentityField] int HourBeginning,
    [property: IdentityField] int Minute,
    [property: IdentityField] int Occurrence,
    [property: IdentityField] ExactDecimal AvailableFraction,
    [property: IdentityField] CurveRequest? DischargeCurve,
    [property: IdentityField] ExactDecimal? FixedDischargePrice,
    [property: IdentityField] CurveRequest? ChargeCurve,
    [property: IdentityField] ExactDecimal? FixedChargePrice,
    [property: IdentityField] DateTimeOffset DischargePaymentAt,
    [property: IdentityField] int DischargePaymentTiming,
    [property: IdentityField] DateTimeOffset ChargePaymentAt,
    [property: IdentityField] int ChargePaymentTiming,
    [property: IdentityField] DateTimeOffset ThroughputPaymentAt,
    [property: IdentityField] int ThroughputPaymentTiming);

[EconomicDefinition("battery_supplied_dispatch_identity_v1")]
public sealed record BatterySuppliedDispatchIdentity(
    [property: IdentityField] DateTimeOffset Start,
    [property: IdentityField] Quantity ChargePower,
    [property: IdentityField] Quantity DischargePower,
    [property: IdentityField] ExactDecimal AvailableFraction,
    [property: IdentityField] int ChargingOrigin);

[EconomicDefinition("battery_fixed_fee_identity_v1")]
public sealed record BatteryFixedFeeIdentity(
    [property: IdentityField] string Name,
    [property: IdentityField] ExactDecimal Coefficient,
    [property: IdentityField] ExactDecimal Amount,
    [property: IdentityField] DateTimeOffset PaymentAt,
    [property: IdentityField] int Timing);

/// <summary>
/// Concrete ValueSide owning fixed whole-horizon right fees (such as an access fee)
/// attached to an extrinsic battery energy storage contract (D417 / D579).
/// Declares and consumes every payment discount factor explicitly through PricingInputs.Discounts.
/// </summary>
[EconomicDefinition("battery_access_fee_side_v1")]
public sealed record BatteryAccessFeeSide : ValueSide
{
    public const string ModelVersion = "battery_access_fee_side_pv_v1";
    private static readonly ExactDecimal UnitMultiplier = ExactDecimal.Parse("1");

    public ImmutableArray<BatteryFixedFeeItem> Fees { get; }
    [IdentityField] public ReferenceKey FeeCurrency => Currency;
    [IdentityField] public ReferenceKey RightQuantityKey { get; }
    [IdentityField]
    public ImmutableArray<BatteryFixedFeeIdentity> FeeIdentities =>
        [.. Fees.Select(f => new BatteryFixedFeeIdentity(f.Name, f.Coefficient, f.Amount, f.PaymentAt, (int)f.Timing))];

    internal BatteryAccessFeeSide(
        Guid id,
        ReferenceKey currency,
        ReferenceKey rightQuantityKey,
        ImmutableArray<BatteryFixedFeeItem> fees)
        : base(
            id,
            currency,
            new Quantity(UnitMultiplier, rightQuantityKey),
            ModelVersion,
            BuildTerms(id, currency, fees))
    {
        if (fees.IsDefaultOrEmpty || fees.Any(f => f is null || string.IsNullOrWhiteSpace(f.Name) ||
            (f.Coefficient != UnitMultiplier && f.Coefficient != ExactDecimal.Parse("-1")) ||
            !Enum.IsDefined(f.Timing) ||
            !TradingInstant.IsSupported(f.PaymentAt)))
            throw new MarketDataException("battery_extrinsic_terms",
                "Fixed battery horizon fees require explicit names, signs (+1 or -1), payment timing and UTC payment instants.");
        RightQuantityKey = rightQuantityKey;
        Fees = fees;
    }

    private static ImmutableArray<ValueSideTerm> BuildTerms(
        Guid id,
        ReferenceKey currency,
        ImmutableArray<BatteryFixedFeeItem> fees) =>
        fees.IsDefaultOrEmpty
            ? []
            : [.. fees.Select((f, ordinal) => new ValueSideTerm(
                ordinal,
                ComponentKind.Payment,
                null,
                null,
                f.PaymentAt,
                new SidePaymentKey(id, ordinal, f.PaymentAt, currency) { Timing = f.Timing },
                null))];

    internal SidePaymentKey FeePayment(int ordinal) =>
        new(Id, ordinal, Fees[ordinal].PaymentAt, Currency) { Timing = Fees[ordinal].Timing };

    internal ImmutableArray<DiscountInput> DeclareDiscounts(ISideDiscounting provider) =>
        [.. Fees.Select((_, ordinal) => new DiscountInput(FeePayment(ordinal), provider))];

    protected override ImmutableArray<ScheduleRowValue> Evaluate(SideValuationContext context, IReadOnlyList<ScheduleRow> rows)
    {
        var keys = Fees.Select((_, ordinal) => FeePayment(ordinal)).ToImmutableArray();
        var factors = context.Inputs.Discounts(keys);
        if (factors.IsDefault || factors.Length != Fees.Length)
            throw new MarketDataException("side_payment_factors", "Battery access-fee Side requires exact declared discount factors.");

        var values = ImmutableArray.CreateBuilder<ScheduleRowValue>(Fees.Length);
        for (var i = 0; i < Fees.Length; i++)
        {
            var factor = factors[i];
            if (factor is null || factor.Payment != keys[i])
                throw new MarketDataException("side_payment_factors", "Battery access-fee Side requires exact declared discount factors.");
            var signedAmount = Fees[i].Amount * Fees[i].Coefficient;
            var undiscounted = ExactMoney.FromMoney(new Money(signedAmount, Currency));
            var pv = undiscounted.Scale(factor.DiscountFactor);
            values.Add(Value(rows[i], undiscounted, pv, Fees[i].PaymentAt, discount: factor));
        }
        return values.MoveToImmutable();
    }
}

/// <summary>
/// Concrete ValueSide owning stochastic battery storage dispatch optimization over SoC bounds,
/// asymmetric charge/discharge efficiencies, power availability, terminal SoC bounds, cumulative
/// grid-throughput budgets, and explicit cycling degradation (D417 / D512 Increment 8 Slice 8D / D579).
/// Consumes forwards, volatilities, and discounts exclusively through PricingInputs.
/// </summary>
[EconomicDefinition("battery_extrinsic_side_v1")]
public sealed record BatteryExtrinsicSide : ValueSide
{
    public const string ModelVersion = "battery_extrinsic_side_pv_v1";
    private static readonly ExactDecimal UnitMultiplier = ExactDecimal.Parse("1");
    private const double TicksPerYearDouble = 365.0 * TimeSpan.TicksPerDay;

    public BatteryResource Resource { get; }
    public BatteryState OpeningState { get; }
    public BatteryTerminalConstraint Terminal { get; }
    public BatteryThroughputConstraint Throughput { get; }
    public ImmutableArray<BatteryDispatchInterval> SuppliedDispatch { get; }
    public QuantitySpecification RightQuantity { get; }
    [IdentityField] public QuoteSpecification DischargeQuote { get; }
    [IdentityField] public QuoteSpecification ChargeQuote { get; }
    [IdentityField] public ExactDecimal VariableCostPerMwh { get; }
    public ImmutableArray<BatteryExtrinsicIntervalSpec> Intervals { get; }
    [IdentityField] public BatteryExtrinsicPolicy Policy { get; }
    [IdentityField] public ReferenceKey RightQuantityKey => RightQuantity.Key;
    [IdentityField] public BatteryResourceIdentity ResourceIdentity => new(
        Resource.Definitions, Resource.Code, Resource.Location, Resource.Clock, Resource.IntervalMinutes,
        Resource.Power.Key, Resource.Energy.Key,
        Resource.Limits.MaximumChargePower, Resource.Limits.MaximumDischargePower,
        Resource.Limits.MinimumStoredEnergy, Resource.Limits.MaximumStoredEnergy,
        Resource.Policy.ChargeEfficiency, Resource.Policy.DischargeEfficiency,
        (int)Resource.Policy.Boundary, (int)Resource.Policy.Losses,
        (int)Resource.Policy.Capacity, (int)Resource.Policy.SimultaneousOperation);
    [IdentityField] public BatteryOpeningStateIdentity OpeningStateIdentity => new(
        OpeningState.At,
        OpeningState.StoredEnergy.NumeratorValue.ToString(CultureInfo.InvariantCulture),
        OpeningState.StoredEnergy.DenominatorValue.ToString(CultureInfo.InvariantCulture),
        OpeningState.StoredEnergy.Specification,
        OpeningState.CumulativeGridThroughput.NumeratorValue.ToString(CultureInfo.InvariantCulture),
        OpeningState.CumulativeGridThroughput.DenominatorValue.ToString(CultureInfo.InvariantCulture),
        OpeningState.CumulativeGridThroughput.Specification);
    [IdentityField] public BatteryTerminalIdentity TerminalIdentity => new(
        Terminal.MinimumStoredEnergy, Terminal.MaximumStoredEnergy);
    [IdentityField] public BatteryThroughputIdentity ThroughputIdentity => new(
        (int)Throughput.Policy, Throughput.MaximumCumulative);
    [IdentityField] public ImmutableArray<BatteryIntervalIdentity> IntervalIdentities =>
        [.. Intervals.Select(r => new BatteryIntervalIdentity(
            r.Interval.Start, r.Interval.End, r.Interval.OperatingDate, r.Interval.HourBeginning, r.Interval.Minute, r.Interval.Occurrence,
            r.AvailableFraction, r.DischargeCurve, r.FixedDischargePrice, r.ChargeCurve, r.FixedChargePrice,
            r.DischargePaymentAt, (int)r.DischargePaymentTiming,
            r.ChargePaymentAt, (int)r.ChargePaymentTiming,
            r.ThroughputPaymentAt, (int)r.ThroughputPaymentTiming))];
    [IdentityField] public ImmutableArray<BatterySuppliedDispatchIdentity> SuppliedDispatchIdentities =>
        [.. SuppliedDispatch.Select(d => new BatterySuppliedDispatchIdentity(
            d.Interval.Start, d.ChargePower, d.DischargePower, d.AvailableFraction, (int)d.ChargingOrigin))];
    public BatteryExtrinsicMarks? Marks { get; }
    public override DefinitionIdentity? PricingBindingIdentity => Marks is null ? null : DefinitionIdentity.For(Marks);

    private readonly BatteryPlanResult suppliedEvaluation;
    private readonly BatteryExtrinsicSolvers.BatteryStateGraph cachedGraph;
    private readonly ImmutableDictionary<(CurveKey Curve, DateOnly Month), VolatilityInput>? vols;
    private readonly ImmutableDictionary<(CurveKey First, CurveKey Second, DateOnly Month), LatticeDecimal>? corrs;
    private readonly ImmutableArray<(DateTimeOffset PaymentAt, ValueTimingKind Timing)> paymentSlots;
    private readonly ImmutableDictionary<(DateTimeOffset PaymentAt, ValueTimingKind Timing), int> paymentIndex;
    private readonly bool hasFloatingDischarge;
    private readonly bool hasFloatingCharge;
    private readonly bool distinctFloatingCurves;
    private readonly CurveKey primaryFloatingCurve;
    private readonly CurveKey? secondaryFloatingCurve;

    public override ImmutableArray<CurveRequest> Dependencies =>
        [.. Intervals.SelectMany(r =>
            new[] { r.DischargeCurve, r.ChargeCurve }.Where(c => c is not null).Select(c => c!.Value)).Distinct()];

    private static ImmutableArray<ValueSideTerm> SafeBaseTerms(ImmutableArray<BatteryExtrinsicIntervalSpec> intervals)
    {
        if (intervals.IsDefaultOrEmpty || intervals[0] is null || intervals[^1] is null ||
            intervals[0].Interval is null || intervals[^1].Interval is null)
            return [];
        var firstReq = intervals[0].DischargeCurve ?? intervals[0].ChargeCurve;
        return [new ValueSideTerm(0, ComponentKind.Holding, intervals[0].Interval.Start, intervals[^1].Interval.End, intervals[^1].Interval.End, null, firstReq)];
    }

    internal BatteryExtrinsicSide(
        Guid id,
        BatteryResource resource,
        BatteryState openingState,
        BatteryTerminalConstraint terminal,
        BatteryThroughputConstraint throughput,
        ImmutableArray<BatteryDispatchInterval> suppliedDispatch,
        QuantitySpecification rightQuantity,
        QuoteSpecification dischargeQuote,
        QuoteSpecification chargeQuote,
        ExactDecimal variableCostPerMwh,
        ImmutableArray<BatteryExtrinsicIntervalSpec> intervals,
        BatteryExtrinsicPolicy policy,
        BatteryExtrinsicMarks? marks)
        : base(
            id,
            (dischargeQuote ?? throw new MarketDataException("battery_extrinsic_terms", "Supply explicit discharge and charge outright quotes.")).Currency,
            new Quantity(UnitMultiplier, (rightQuantity ?? throw new MarketDataException("battery_extrinsic_terms", "Supply the exclusive resource-right quantity.")).Key),
            ModelVersion,
            SafeBaseTerms(intervals))
    {
        if (resource is null || openingState is null || terminal is null || throughput is null ||
            chargeQuote is null || policy is null ||
            suppliedDispatch.IsDefaultOrEmpty || intervals.IsDefaultOrEmpty || suppliedDispatch.Length != intervals.Length ||
            intervals.Any(r => r is null || r.Interval is null ||
                (r.DischargeCurve is null) == (r.FixedDischargePrice is null) ||
                (r.ChargeCurve is null) == (r.FixedChargePrice is null) ||
                (r.DischargeCurve is { } dc && (dc == default || string.IsNullOrWhiteSpace(dc.Curve.Code))) ||
                (r.ChargeCurve is { } cc && (cc == default || string.IsNullOrWhiteSpace(cc.Curve.Code))) ||
                !Enum.IsDefined(r.DischargePaymentTiming) ||
                !Enum.IsDefined(r.ChargePaymentTiming) ||
                !Enum.IsDefined(r.ThroughputPaymentTiming) ||
                !TradingInstant.IsSupported(r.DischargePaymentAt) ||
                !TradingInstant.IsSupported(r.ChargePaymentAt) ||
                !TradingInstant.IsSupported(r.ThroughputPaymentAt)))
            throw new MarketDataException("battery_extrinsic_terms",
                "Extrinsic battery valuation requires complete facility terms, opening/terminal/throughput constraints, coherent interval pricing legs and explicit payment instants.");

        if (rightQuantity.Unit.Code != "resource_right" || rightQuantity.Commodity != resource.Energy.Commodity)
            throw new MarketDataException("battery_extrinsic_terms",
                "The exclusive operating-right quantity must use the battery's electricity commodity and the resource_right unit.");

        if (dischargeQuote.Kind != QuoteKind.Outright || chargeQuote.Kind != QuoteKind.Outright ||
            dischargeQuote.Currency != chargeQuote.Currency ||
            dischargeQuote.Quantity != resource.Energy.Key || chargeQuote.Quantity != resource.Energy.Key ||
            dischargeQuote.Multiplier.CompareTo(default) <= 0 || chargeQuote.Multiplier.CompareTo(default) <= 0)
            throw new MarketDataException("battery_extrinsic_terms",
                "Discharge and charge quotes must be positive-multiplier outright quotes in one currency and the battery's MWh energy unit.");

        if (variableCostPerMwh.CompareTo(default) < 0)
            throw new MarketDataException("battery_extrinsic_terms",
                "Variable grid-throughput cost per MWh must be nonnegative.");

        policy.Validate();

        // Validate supplied dispatch and resource feasibility using the canonical BatteryOperatingPlans evaluator.
        suppliedEvaluation = BatteryOperatingPlans.Evaluate(
            resource, openingState, terminal, throughput, suppliedDispatch, BatteryOperatingPlans.Implementation);

        for (var i = 0; i < intervals.Length; i++)
        {
            if (intervals[i].Interval != suppliedDispatch[i].Interval ||
                intervals[i].AvailableFraction != suppliedDispatch[i].AvailableFraction)
                throw new MarketDataException("battery_extrinsic_terms",
                    "Extrinsic interval specs must align identically with the booked battery interval grid and availability.");
        }

        // Enforce consistent floating/fixed leg mode across intervals.
        var floatD = intervals.Select(r => r.HasFloatingDischarge).Distinct().ToArray();
        var floatC = intervals.Select(r => r.HasFloatingCharge).Distinct().ToArray();
        if (floatD.Length != 1 || floatC.Length != 1)
            throw new MarketDataException("battery_extrinsic_terms",
                "Each battery leg must be consistently floating or fixed across its operating horizon.");
        hasFloatingDischarge = floatD[0];
        hasFloatingCharge = floatC[0];
        if (!hasFloatingDischarge && !hasFloatingCharge)
            throw new MarketDataException("battery_extrinsic_terms",
                "Extrinsic battery valuation requires at least one floating market power curve.");

        var floatingCurves = intervals
            .SelectMany(r => new[] { r.DischargeCurve?.Curve, r.ChargeCurve?.Curve })
            .Where(c => c is not null)
            .Select(c => c!.Value)
            .Distinct()
            .OrderBy(c => c.Code, StringComparer.Ordinal)
            .ToArray();
        if (floatingCurves.Length > 2)
            throw new MarketDataException("battery_extrinsic_terms",
                "Extrinsic battery valuation supports at most two distinct floating power curves across the operating horizon.");
        distinctFloatingCurves = floatingCurves.Length == 2;
        primaryFloatingCurve = floatingCurves[0];
        secondaryFloatingCurve = floatingCurves.Length == 2 ? floatingCurves[1] : null;

        // Pre-validate marks if supplied.
        ImmutableDictionary<(CurveKey, DateOnly), VolatilityInput>? volMap = null;
        ImmutableDictionary<(CurveKey, CurveKey, DateOnly), LatticeDecimal>? corrMap = null;
        if (marks is not null)
        {
            marks.Validate();
            volMap = marks.Volatilities.ToImmutableDictionary(v => (v.Curve, v.Month), v => v.Volatility);
            corrMap = marks.Correlations.IsDefault
                ? ImmutableDictionary<(CurveKey, CurveKey, DateOnly), LatticeDecimal>.Empty
                : marks.Correlations.ToImmutableDictionary(
                    c => (c.FirstCurve, c.SecondCurve, c.Month),
                    c => LatticeDecimal.Parse(c.Correlation));

            var seenMonths = new HashSet<DateOnly>();
            foreach (var r in intervals)
            {
                var month = new DateOnly(r.Interval.OperatingDate.Year, r.Interval.OperatingDate.Month, 1);
                if (r.DischargeCurve is { } dc && !volMap.ContainsKey((dc.Curve, month)))
                    throw new MarketDataException("battery_extrinsic_marks",
                        $"Missing monthly volatility mark for discharge curve '{dc.Curve.Code}' in {month:yyyy-MM}.");
                if (r.ChargeCurve is { } cc && !volMap.ContainsKey((cc.Curve, month)))
                    throw new MarketDataException("battery_extrinsic_marks",
                        $"Missing monthly volatility mark for charge curve '{cc.Curve.Code}' in {month:yyyy-MM}.");
                if (distinctFloatingCurves && seenMonths.Add(month))
                {
                    var (first, second) = CanonicalPair(primaryFloatingCurve, secondaryFloatingCurve!.Value);
                    if (!corrMap.ContainsKey((first, second, month)))
                        throw new MarketDataException("battery_extrinsic_marks",
                            $"Missing cross-curve correlation mark for '{first.Code}'/'{second.Code}' in {month:yyyy-MM}.");
                }
            }
        }

        // Collect unique payment discount slots.
        var slotSet = new SortedSet<(DateTimeOffset PaymentAt, ValueTimingKind Timing)>(
            Comparer<(DateTimeOffset PaymentAt, ValueTimingKind Timing)>.Create((a, b) =>
            {
                var c = a.PaymentAt.CompareTo(b.PaymentAt);
                return c != 0 ? c : ((int)a.Timing).CompareTo((int)b.Timing);
            }));
        foreach (var r in intervals)
        {
            slotSet.Add((r.DischargePaymentAt, r.DischargePaymentTiming));
            slotSet.Add((r.ChargePaymentAt, r.ChargePaymentTiming));
            slotSet.Add((r.ThroughputPaymentAt, r.ThroughputPaymentTiming));
        }
        paymentSlots = [.. slotSet];
        paymentIndex = paymentSlots.Select((s, idx) => (s, idx)).ToImmutableDictionary(x => x.s, x => x.idx);

        Resource = resource;
        OpeningState = openingState;
        Terminal = terminal;
        Throughput = throughput;
        SuppliedDispatch = suppliedDispatch;
        RightQuantity = rightQuantity;
        DischargeQuote = dischargeQuote;
        ChargeQuote = chargeQuote;
        VariableCostPerMwh = variableCostPerMwh;
        Intervals = intervals;
        Policy = policy;
        Marks = marks;
        vols = volMap;
        corrs = corrMap;

        // Pre-build deterministic physical (SoC, throughput) state graph once at composition time.
        var skeleton = BuildSkeletonInputs(resource, openingState, terminal, throughput, intervals, variableCostPerMwh,
            hasFloatingDischarge, hasFloatingCharge, distinctFloatingCurves);
        cachedGraph = BatteryExtrinsicSolvers.BuildStateGraph(skeleton, policy.SocLevels, policy.ThroughputLevels);
    }

    private static BatteryExtrinsicSolvers.PreparedInputs BuildSkeletonInputs(
        BatteryResource resource,
        BatteryState opening,
        BatteryTerminalConstraint terminal,
        BatteryThroughputConstraint throughput,
        ImmutableArray<BatteryExtrinsicIntervalSpec> intervals,
        ExactDecimal variableCost,
        bool hasFloatD,
        bool hasFloatC,
        bool distinctFloat)
    {
        var n = intervals.Length;
        var hours = new double[n];
        var maxChg = new double[n];
        var maxDis = new double[n];
        var avails = new double[n];
        var maxChgMw = BatteryExtrinsicSolvers.ExactToDouble(resource.Limits.MaximumChargePower.Amount);
        var maxDisMw = BatteryExtrinsicSolvers.ExactToDouble(resource.Limits.MaximumDischargePower.Amount);

        for (var t = 0; t < n; t++)
        {
            var h = (double)(intervals[t].Interval.End - intervals[t].Interval.Start).Ticks / TimeSpan.TicksPerHour;
            var av = BatteryExtrinsicSolvers.ExactToDouble(intervals[t].AvailableFraction);
            hours[t] = h;
            avails[t] = av;
            maxChg[t] = maxChgMw * av * h;
            maxDis[t] = maxDisMw * av * h;
        }

        return new BatteryExtrinsicSolvers.PreparedInputs(
            resource, opening, terminal, throughput, intervals, variableCost,
            new double[n], new double[n], new double[n], new double[n], new double[n],
            new int[n], new int[n], new double[n],
            new double[n], new double[n], new double[n], new double[n],
            hours, maxChg, maxDis, avails,
            hasFloatD, hasFloatC, distinctFloat,
            BatteryExtrinsicSolvers.ExactToDouble(resource.Policy.ChargeEfficiency),
            BatteryExtrinsicSolvers.ExactToDouble(resource.Policy.DischargeEfficiency),
            BatteryExtrinsicSolvers.ExactToDouble(resource.Limits.MinimumStoredEnergy.Amount),
            BatteryExtrinsicSolvers.ExactToDouble(resource.Limits.MaximumStoredEnergy.Amount),
            ExactQuantityToDouble(opening.StoredEnergy),
            BatteryExtrinsicSolvers.ExactToDouble(terminal.MinimumStoredEnergy.Amount),
            BatteryExtrinsicSolvers.ExactToDouble(terminal.MaximumStoredEnergy.Amount),
            ExactQuantityToDouble(opening.CumulativeGridThroughput),
            throughput.MaximumCumulative is { } cap ? BatteryExtrinsicSolvers.ExactToDouble(cap.Amount) : null,
            BatteryExtrinsicSolvers.ExactToDouble(variableCost));
    }

    internal SidePaymentKey PaymentSlotKey(int ordinal) =>
        new(Id, ordinal, paymentSlots[ordinal].PaymentAt, Currency) { Timing = paymentSlots[ordinal].Timing };

    internal DateTimeOffset EarliestEventBoundary(BatteryAccessFeeSide? feeSide)
    {
        var earliest = Intervals[0].Interval.Start;
        foreach (var (paymentAt, timing) in paymentSlots)
        {
            var boundary = timing == ValueTimingKind.UtcPaymentDay
                ? PaymentDatePolicy.OverdueBoundary(paymentAt)
                : paymentAt;
            if (boundary < earliest) earliest = boundary;
        }
        if (feeSide is not null)
        {
            foreach (var fee in feeSide.Fees)
            {
                var boundary = fee.Timing == ValueTimingKind.UtcPaymentDay
                    ? PaymentDatePolicy.OverdueBoundary(fee.PaymentAt)
                    : fee.PaymentAt;
                if (boundary < earliest) earliest = boundary;
            }
        }
        return earliest;
    }

    internal UnitPricingContract Declare(UnitValuationContext context, Guid instrumentId, BatteryAccessFeeSide? feeSide)
    {
        if (context is null)
            throw new MarketDataException("operating_market_context", "Supply a valid unit valuation context.");
        if (context.IsLifecycleProjection)
            throw new MarketDataException("operating_delivery_lifecycle",
                "A started complete operating right requires a separately qualified operational lifecycle.");
        if (vols is null || corrs is null)
            throw new MarketDataException("battery_extrinsic_marks",
                "Extrinsic battery valuation requires explicit monthly curve volatility marks (and cross-curve correlation marks for dual-curve contracts).");

        var earliestBoundary = EarliestEventBoundary(feeSide);
        if (OpeningState.At <= context.CalculationAt || earliestBoundary <= context.CalculationAt)
            throw new MarketDataException("operating_delivery_lifecycle",
                "A started complete operating right requires a separately qualified operational lifecycle.");

        var provider = context.PaymentDiscounting(instrumentId);
        var discountInputs = ImmutableArray.CreateBuilder<DiscountInput>(paymentSlots.Length + (feeSide?.Fees.Length ?? 0));
        for (var i = 0; i < paymentSlots.Length; i++)
            discountInputs.Add(new DiscountInput(PaymentSlotKey(i), provider));
        if (feeSide is not null)
            discountInputs.AddRange(feeSide.DeclareDiscounts(provider));

        var volInputs = ImmutableArray.CreateBuilder<VolatilityInput>();
        var seen = new HashSet<Guid>();
        foreach (var r in Intervals)
        {
            var month = new DateOnly(r.Interval.OperatingDate.Year, r.Interval.OperatingDate.Month, 1);
            if (r.DischargeCurve is { } dc && vols.TryGetValue((dc.Curve, month), out var dv) && seen.Add(dv.Id))
                volInputs.Add(dv);
            if (r.ChargeCurve is { } cc && vols.TryGetValue((cc.Curve, month), out var cv) && seen.Add(cv.Id))
                volInputs.Add(cv);
        }

        return new UnitPricingContract(
            instrumentId,
            BatteryExtrinsicInstrument.ModelVersion,
            Dependencies,
            RightQuantity.Key,
            Currency)
        {
            Time = ValuationTimeDependency.Between(context.CalculationAt, earliestBoundary),
            DiscountInputs = discountInputs.ToImmutable(),
            Volatility = volInputs.ToImmutable()
        };
    }

    internal sealed record OperatingSolveResult(
        ExactDecimal OperatingPresentValue,
        ExactDecimal IntrinsicOperatingPresentValue,
        ExactDecimal SuppliedPlanOperatingPresentValue,
        ExactDecimal ExpectedDegradationCost,
        ExactDecimal IntrinsicDegradationCost,
        ExactDecimal ExpectedTotalChargeMwh,
        ExactDecimal ExpectedTotalDischargeMwh,
        ExactDecimal ExpectedTotalThroughputMwh,
        ExactDecimal ExpectedFullCycleEquivalents,
        ExactDecimal ExpectedClosingSocMwh,
        ImmutableArray<BatteryExpectedInterval> ExpectedIntervals,
        ImmutableArray<BatterySpreadBasketLeg> SpreadBasket,
        BatteryExtrinsicWork Work);

    internal OperatingSolveResult SolveOperating(SideValuationContext context, BatteryAccessFeeSide? feeSide, bool includeDetail)
    {
        if (context is null)
            throw new MarketDataException("operating_market_context", "Supply a valid side valuation context.");
        if (context.UnitEvaluation.IsLifecycleProjection || context.BindingState is not null)
            throw new MarketDataException("operating_delivery_lifecycle",
                "A started complete operating right requires a separately qualified operational lifecycle.");

        var valuationAt = context.UnitEvaluation.CalculationAt;
        var earliestBoundary = EarliestEventBoundary(feeSide);
        if (OpeningState.At <= valuationAt || earliestBoundary <= valuationAt)
            throw new MarketDataException("operating_delivery_lifecycle",
                "A started complete operating right requires a separately qualified operational lifecycle.");

        if (vols is null || corrs is null)
            throw new MarketDataException("battery_extrinsic_marks",
                "Extrinsic battery valuation requires explicit monthly curve volatility marks (and cross-curve correlation marks for dual-curve contracts).");

        // Resolve discount factors for all payment slots via PricingInputs.Discounts.
        var slotKeys = Enumerable.Range(0, paymentSlots.Length).Select(PaymentSlotKey).ToImmutableArray();
        var discountResults = context.Inputs.Discounts(slotKeys);
        if (discountResults.IsDefault || discountResults.Length != slotKeys.Length)
            throw new MarketDataException("side_payment_factors", "Extrinsic battery Side requires exact declared discount factors.");
        var slotDf = new double[slotKeys.Length];
        for (var i = 0; i < slotKeys.Length; i++)
        {
            if (discountResults[i] is null || discountResults[i].Payment != slotKeys[i])
                throw new MarketDataException("side_payment_factors", "Extrinsic battery Side requires exact declared discount factors.");
            slotDf[i] = BatteryExtrinsicSolvers.ExactToDouble(discountResults[i].DiscountFactor);
        }

        // Resolve floating curve prices via PricingInputs.ExactPrice and verify quote units.
        var dischargeUnit = PriceUnit.FromQuote(DischargeQuote);
        var chargeUnit = PriceUnit.FromQuote(ChargeQuote);
        var resolvedPrices = new Dictionary<CurveRequest, (ExactDecimal Value, PriceUnit Unit)>();
        foreach (var req in Dependencies)
        {
            var px = context.Inputs.ExactPrice(req).ToUnitPriceExact();
            resolvedPrices[req] = (px.Value, px.Unit);
        }

        var n = Intervals.Length;
        var disFwds = new double[n];
        var chgFwds = new double[n];
        var disVols = new double[n];
        var chgVols = new double[n];
        var pairCorrs = new double[n];
        var disCurveIdx = new int[n];
        var chgCurveIdx = new int[n];
        var crossMonthCorrs = new double[n];
        var disDfs = new double[n];
        var chgDfs = new double[n];
        var tpDfs = new double[n];
        var startYears = new double[n];
        var hours = new double[n];
        var maxChg = new double[n];
        var maxDis = new double[n];
        var avails = new double[n];

        var maxChgMw = BatteryExtrinsicSolvers.ExactToDouble(Resource.Limits.MaximumChargePower.Amount);
        var maxDisMw = BatteryExtrinsicSolvers.ExactToDouble(Resource.Limits.MaximumDischargePower.Amount);
        var disMult = DischargeQuote.Multiplier;
        var chgMult = ChargeQuote.Multiplier;
        var varCostDouble = BatteryExtrinsicSolvers.ExactToDouble(VariableCostPerMwh);

        double suppliedOperatingPv = 0.0;

        for (var t = 0; t < n; t++)
        {
            var spec = Intervals[t];
            var month = new DateOnly(spec.Interval.OperatingDate.Year, spec.Interval.OperatingDate.Month, 1);

            ExactDecimal rawDisPrice;
            if (spec.DischargeCurve is { } dc)
            {
                var (val, unit) = resolvedPrices[dc];
                if (unit != dischargeUnit)
                    throw new MarketDataException("battery_extrinsic_terms",
                        "Forward discharge price must be in the battery's exact discharge quote unit.");
                rawDisPrice = val;
                disCurveIdx[t] = dc.Curve == primaryFloatingCurve ? 0 : 1;
            }
            else
            {
                rawDisPrice = spec.FixedDischargePrice!.Value;
                disCurveIdx[t] = -1;
            }

            ExactDecimal rawChgPrice;
            if (spec.ChargeCurve is { } cc)
            {
                var (val, unit) = resolvedPrices[cc];
                if (unit != chargeUnit)
                    throw new MarketDataException("battery_extrinsic_terms",
                        "Forward charge price must be in the battery's exact charge quote unit.");
                rawChgPrice = val;
                chgCurveIdx[t] = cc.Curve == primaryFloatingCurve ? 0 : 1;
            }
            else
            {
                rawChgPrice = spec.FixedChargePrice!.Value;
                chgCurveIdx[t] = -1;
            }

            disFwds[t] = BatteryExtrinsicSolvers.ExactToDouble(Scale(rawDisPrice, disMult));
            chgFwds[t] = BatteryExtrinsicSolvers.ExactToDouble(Scale(rawChgPrice, chgMult));

            if (spec.DischargeCurve is { } dCurve)
            {
                var volInput = vols[(dCurve.Curve, month)];
                var shocked = context.Inputs.Volatility(volInput.Id);
                var sigma = double.Parse(shocked.Format(30, MidpointRounding.ToEven), CultureInfo.InvariantCulture);
                if (sigma < 0.0 || !double.IsFinite(sigma))
                    throw new MarketDataException("battery_extrinsic_marks",
                        $"Resolved volatility for '{dCurve.Curve.Code}' in {month:yyyy-MM} must be finite and nonnegative.");
                disVols[t] = sigma;
            }
            if (spec.ChargeCurve is { } cCurve)
            {
                var volInput = vols[(cCurve.Curve, month)];
                var shocked = context.Inputs.Volatility(volInput.Id);
                var sigma = double.Parse(shocked.Format(30, MidpointRounding.ToEven), CultureInfo.InvariantCulture);
                if (sigma < 0.0 || !double.IsFinite(sigma))
                    throw new MarketDataException("battery_extrinsic_marks",
                        $"Resolved volatility for '{cCurve.Curve.Code}' in {month:yyyy-MM} must be finite and nonnegative.");
                chgVols[t] = sigma;
            }

            if (distinctFloatingCurves)
            {
                var (first, second) = CanonicalPair(primaryFloatingCurve, secondaryFloatingCurve!.Value);
                crossMonthCorrs[t] = BatteryExtrinsicSolvers.ExactToDouble(corrs[(first, second, month)].ToExact());
            }
            else
            {
                crossMonthCorrs[t] = 1.0;
            }

            if (spec.DischargeCurve is { } d2 && spec.ChargeCurve is { } c2)
            {
                pairCorrs[t] = d2.Curve == c2.Curve ? 1.0 : crossMonthCorrs[t];
            }
            else
            {
                pairCorrs[t] = 1.0;
            }

            disDfs[t] = slotDf[paymentIndex[(spec.DischargePaymentAt, spec.DischargePaymentTiming)]];
            chgDfs[t] = slotDf[paymentIndex[(spec.ChargePaymentAt, spec.ChargePaymentTiming)]];
            tpDfs[t] = slotDf[paymentIndex[(spec.ThroughputPaymentAt, spec.ThroughputPaymentTiming)]];

            var leadTicks = (spec.Interval.Start - valuationAt).Ticks;
            startYears[t] = leadTicks > 0 ? leadTicks / TicksPerYearDouble : 0.0;
            var h = (double)(spec.Interval.End - spec.Interval.Start).Ticks / TimeSpan.TicksPerHour;
            var av = BatteryExtrinsicSolvers.ExactToDouble(spec.AvailableFraction);
            hours[t] = h;
            avails[t] = av;
            maxChg[t] = maxChgMw * av * h;
            maxDis[t] = maxDisMw * av * h;

            // Supplied plan operating PV (pure contractual cash flows of the booked static plan).
            var supRow = suppliedEvaluation.Intervals[t];
            var supChg = ExactQuantityToDouble(supRow.GridChargeEnergy);
            var supDis = ExactQuantityToDouble(supRow.GridDischargeEnergy);
            suppliedOperatingPv += disDfs[t] * disFwds[t] * supDis
                                   - chgDfs[t] * chgFwds[t] * supChg
                                   - tpDfs[t] * varCostDouble * (supChg + supDis);
        }

        var etaC = BatteryExtrinsicSolvers.ExactToDouble(Resource.Policy.ChargeEfficiency);
        var etaD = BatteryExtrinsicSolvers.ExactToDouble(Resource.Policy.DischargeEfficiency);
        var minSoc = BatteryExtrinsicSolvers.ExactToDouble(Resource.Limits.MinimumStoredEnergy.Amount);
        var maxSoc = BatteryExtrinsicSolvers.ExactToDouble(Resource.Limits.MaximumStoredEnergy.Amount);
        var openSoc = ExactQuantityToDouble(OpeningState.StoredEnergy);
        var termMin = BatteryExtrinsicSolvers.ExactToDouble(Terminal.MinimumStoredEnergy.Amount);
        var termMax = BatteryExtrinsicSolvers.ExactToDouble(Terminal.MaximumStoredEnergy.Amount);
        var openTp = ExactQuantityToDouble(OpeningState.CumulativeGridThroughput);
        double? maxTp = Throughput.MaximumCumulative is { } cap
            ? BatteryExtrinsicSolvers.ExactToDouble(cap.Amount)
            : null;

        var prepared = new BatteryExtrinsicSolvers.PreparedInputs(
            Resource, OpeningState, Terminal, Throughput, Intervals, VariableCostPerMwh,
            disFwds, chgFwds, disVols, chgVols, pairCorrs,
            disCurveIdx, chgCurveIdx, crossMonthCorrs,
            disDfs, chgDfs, tpDfs, startYears, hours, maxChg, maxDis, avails,
            hasFloatingDischarge, hasFloatingCharge, distinctFloatingCurves,
            etaC, etaD, minSoc, maxSoc, openSoc, termMin, termMax, openTp, maxTp, varCostDouble);

        var solved = BatteryExtrinsicSolvers.Solve(prepared, cachedGraph, Policy, context.UnitEvaluation.Cancellation);

        var usableCapacity = maxSoc - minSoc;
        var internalCycled = 0.5 * (solved.ExpectedTotalChargeMwh * etaC + solved.ExpectedTotalDischargeMwh / etaD);
        var fce = usableCapacity > 1e-9 ? internalCycled / usableCapacity : 0.0;

        ImmutableArray<BatteryExpectedInterval> expectedIntervals = [];
        if (includeDetail)
        {
            var b = ImmutableArray.CreateBuilder<BatteryExpectedInterval>(n);
            for (var t = 0; t < n; t++)
            {
                var h = hours[t];
                b.Add(new BatteryExpectedInterval(
                    Intervals[t].Interval,
                    Intervals[t].AvailableFraction,
                    BatteryExtrinsicSolvers.DoubleToExact(h > 1e-12 ? solved.ExpectedChargeMwh[t] / h : 0.0),
                    BatteryExtrinsicSolvers.DoubleToExact(h > 1e-12 ? solved.ExpectedDischargeMwh[t] / h : 0.0),
                    BatteryExtrinsicSolvers.DoubleToExact(solved.ExpectedChargeMwh[t]),
                    BatteryExtrinsicSolvers.DoubleToExact(solved.ExpectedDischargeMwh[t]),
                    BatteryExtrinsicSolvers.DoubleToExact(solved.ExpectedOpeningSocMwh[t]),
                    BatteryExtrinsicSolvers.DoubleToExact(solved.ExpectedClosingSocMwhArray[t]),
                    BatteryExtrinsicSolvers.DoubleToExact(solved.ExpectedThroughputMwh[t]),
                    BatteryExtrinsicSolvers.DoubleToExact(solved.ExpectedIntervalDegradation[t]),
                    BatteryExtrinsicSolvers.DoubleToExact(disFwds[t]),
                    BatteryExtrinsicSolvers.DoubleToExact(chgFwds[t]),
                    BatteryExtrinsicSolvers.DoubleToExact(disVols[t]),
                    BatteryExtrinsicSolvers.DoubleToExact(chgVols[t]),
                    BatteryExtrinsicSolvers.DoubleToExact(pairCorrs[t])));
            }
            expectedIntervals = b.MoveToImmutable();
        }

        return new OperatingSolveResult(
            BatteryExtrinsicSolvers.DoubleToExact(solved.OperatingPv),
            BatteryExtrinsicSolvers.DoubleToExact(solved.IntrinsicOperatingPv),
            BatteryExtrinsicSolvers.DoubleToExact(suppliedOperatingPv),
            BatteryExtrinsicSolvers.DoubleToExact(solved.ExpectedDegradationCost),
            BatteryExtrinsicSolvers.DoubleToExact(solved.IntrinsicDegradationCost),
            BatteryExtrinsicSolvers.DoubleToExact(solved.ExpectedTotalChargeMwh),
            BatteryExtrinsicSolvers.DoubleToExact(solved.ExpectedTotalDischargeMwh),
            BatteryExtrinsicSolvers.DoubleToExact(solved.ExpectedTotalThroughputMwh),
            BatteryExtrinsicSolvers.DoubleToExact(fce),
            BatteryExtrinsicSolvers.DoubleToExact(solved.ExpectedClosingSocMwh),
            expectedIntervals,
            solved.SpreadBasket,
            solved.Work);
    }

    protected override ImmutableArray<ScheduleRowValue> Evaluate(SideValuationContext context, IReadOnlyList<ScheduleRow> rows)
    {
        var output = SolveOperating(context, feeSide: null, includeDetail: false);
        var amount = ExactMoney.FromMoney(new Money(output.OperatingPresentValue, Currency));
        return [Value(rows[0], amount, amount, Intervals[^1].Interval.End)];
    }

    internal static (CurveKey First, CurveKey Second) CanonicalPair(CurveKey a, CurveKey b) =>
        BatteryExtrinsicMarks.CompareCurveKeys(a, b) <= 0 ? (a, b) : (b, a);

    private static ExactDecimal Scale(ExactDecimal value, ExactDecimal multiplier) =>
        multiplier == UnitMultiplier ? value : value * multiplier;

    private static double ExactQuantityToDouble(ExactQuantity q) =>
        DeterministicBinary64.FromRatio(q.Ratio);
}

/// <summary>
/// Held battery energy storage operating right valued under an explicit versioned stochastic
/// extrinsic model (D512 Increment 8 Slice 8D / D579). Composes concrete ValueSides (D417):
/// - Side 0 (+1): BatteryExtrinsicSide (stochastic charge/discharge/SoC/throughput/degradation optimization)
/// - Side 1 (+1, optional): BatteryAccessFeeSide (fixed whole-horizon access fees discounted identically)
/// </summary>
[EconomicDefinition("battery_extrinsic_instrument_v1")]
public sealed record BatteryExtrinsicInstrument : SidedInstrument
{
    public const string ModelVersion = "battery_extrinsic_pv_v1";

    public BatteryExtrinsicSide ExtrinsicSide => (BatteryExtrinsicSide)Sides[0].Side;
    public BatteryAccessFeeSide? AccessFeeSide => Sides.Length > 1 ? (BatteryAccessFeeSide)Sides[1].Side : null;
    public BatteryExtrinsicPolicy Policy => ExtrinsicSide.Policy;
    [IdentityField] public override ReferenceKey Currency => ExtrinsicSide.Currency;
    [IdentityField] public override Quantity UnitQuantity => ExtrinsicSide.UnitQuantity;
    public override DefinitionIdentity? PricingBindingIdentity => ExtrinsicSide.PricingBindingIdentity;
    public override bool SupportsQuantityScaling => false;
    public override bool SupportsFixedUnitBinding => true;
    internal override bool SupportsSettlement => false;

    private BatteryExtrinsicInstrument(Guid id, ImmutableArray<SideMembership> sides)
        : base(id, sides) { }

    public static BatteryExtrinsicInstrument Compose(
        Guid id,
        BatteryResource resource,
        BatteryState openingState,
        BatteryTerminalConstraint terminal,
        BatteryThroughputConstraint throughput,
        ImmutableArray<BatteryDispatchInterval> suppliedDispatch,
        QuantitySpecification rightQuantity,
        QuoteSpecification dischargeQuote,
        QuoteSpecification chargeQuote,
        ExactDecimal variableCostPerMwh,
        ImmutableArray<BatteryExtrinsicIntervalSpec> intervals,
        ImmutableArray<BatteryFixedFeeItem> fixedFees,
        BatteryExtrinsicPolicy policy,
        BatteryExtrinsicMarks? marks)
    {
        if (resource is null || openingState is null || terminal is null || throughput is null ||
            rightQuantity is null || dischargeQuote is null || chargeQuote is null ||
            policy is null || intervals.IsDefaultOrEmpty || fixedFees.IsDefault)
            throw new MarketDataException("battery_extrinsic_terms",
                "Supply complete battery facility terms, opening/terminal/throughput constraints, intervals, fixed fee list and explicit stochastic policy.");

        var extrinsicSide = new BatteryExtrinsicSide(
            OperationIdentity.For("battery_extrinsic_side_v1", id, 0),
            resource, openingState, terminal, throughput, suppliedDispatch, rightQuantity,
            dischargeQuote, chargeQuote, variableCostPerMwh, intervals, policy, marks);

        var one = ExactDecimal.Parse("1");
        if (fixedFees.IsEmpty)
            return new BatteryExtrinsicInstrument(id, [new(extrinsicSide, one)]);

        var feeSide = new BatteryAccessFeeSide(
            OperationIdentity.For("battery_extrinsic_side_v1", id, 1),
            dischargeQuote.Currency, rightQuantity.Key, fixedFees);
        return new BatteryExtrinsicInstrument(id, [new(extrinsicSide, one), new(feeSide, one)]);
    }

    public override UnitPricingContract Declare(UnitValuationContext context)
    {
        if (context is null || context.Measure != ValuationMeasure.PresentValue)
            throw new MarketDataException("valuation_measure", "Extrinsic battery storage implements present value only.");
        return ExtrinsicSide.Declare(context, Id, AccessFeeSide);
    }

    internal override UnitPricingContract DeclareScope(UnitValuationContext context, bool lifecycle)
    {
        if (lifecycle)
            throw new MarketDataException("operating_delivery_lifecycle", "Extrinsic battery storage has no projected lifecycle valuation.");
        return Declare(context);
    }

    public override void ValidateBinding(Quantity quantity, DeliveryCoverage? coverage)
    {
        if (quantity != UnitQuantity)
            throw new MarketDataException("battery_quantity", "A battery storage right is one exclusive right, bound exactly once.");
        base.ValidateBinding(quantity, coverage);
    }

    public override void ValidateValuationState(IBindingValuationState? state)
    {
        if (state is not null)
            throw new MarketDataException("settlement_scope", "Extrinsic battery storage has no external settlement-state interpretation.");
    }

    protected internal override void RequireBeforeValuation(SideValuationContext context)
    {
        if (context is null)
            throw new MarketDataException("operating_market_context", "Supply a valid side valuation context.");
        var earliestBoundary = ExtrinsicSide.EarliestEventBoundary(AccessFeeSide);
        if (ExtrinsicSide.OpeningState.At <= context.Snapshot.ValuationAt ||
            ExtrinsicSide.OpeningState.At <= context.UnitEvaluation.CalculationAt ||
            earliestBoundary <= context.Snapshot.ValuationAt ||
            earliestBoundary <= context.UnitEvaluation.CalculationAt)
            throw new MarketDataException("operating_delivery_lifecycle",
                "A started complete operating right requires a separately qualified operational lifecycle.");
    }

    public BatteryExtrinsicEvaluation EvaluateDetail(
        CurveBuild build,
        ISideDiscounting discounting,
        CancellationToken ct = default)
    {
        if (build is null)
            throw new MarketDataException("operating_market_context", "Supply the built market and explicit discounting provider.");
        return EvaluateDetail(build.Connected, build.PricingBindings, build, discounting, ct);
    }

    public BatteryExtrinsicEvaluation EvaluateDetail(
        ConnectedValuation valuation,
        ImmutableDictionary<CurveRequest, CurvePointKey> bindings,
        CurveBuild authority,
        ISideDiscounting discounting,
        CancellationToken ct = default)
    {
        if (valuation is null || bindings is null || authority is null || discounting is null)
            throw new MarketDataException("operating_market_context", "Supply the connected market, pricing bindings, authority and explicit discounting provider.");
        var snapshot = valuation.Snapshot;
        var setup = new ValuationSetup(
            ValuationMeasure.PresentValue,
            ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            discounting);
        var declCtx = new UnitValuationContext(snapshot, setup);
        var declaration = Declare(declCtx);
        var market = valuation.Market(bindings, authority, ct);
        market.RequireInputs([declaration]);
        var inputs = new PricingInputs(market, declaration, ct);
        var context = market.Context(discounting, declaration.Dependencies, ct, inputs)
            .WithUnitEvaluation(market.CalculationAt, false, ValuationMeasure.PresentValue, ct);
        return EvaluateDetail(context);
    }

    public BatteryExtrinsicEvaluation EvaluateDetail(SideValuationContext context)
    {
        if (context is null)
            throw new MarketDataException("operating_market_context", "Supply a valid side valuation context.");
        RequireBeforeValuation(context);
        var operating = ExtrinsicSide.SolveOperating(context, AccessFeeSide, includeDetail: true);
        var accessFeePv = AccessFeeSide is not null
            ? AccessFeeSide.PV(context).PresentValue
            : ExactMoney.FromMoney(new Money(default, Currency));
        var opPv = ExactMoney.FromMoney(new Money(operating.OperatingPresentValue, Currency));
        var intrOpPv = ExactMoney.FromMoney(new Money(operating.IntrinsicOperatingPresentValue, Currency));
        var suppliedOpPv = ExactMoney.FromMoney(new Money(operating.SuppliedPlanOperatingPresentValue, Currency));
        var totalPv = opPv.Add(accessFeePv);
        var intrPv = intrOpPv.Add(accessFeePv);
        var suppliedPv = suppliedOpPv.Add(accessFeePv);
        var extrinsic = totalPv.Subtract(intrPv);

        return new BatteryExtrinsicEvaluation(
            Policy.Model,
            Policy.DayCount,
            Policy.NumericalPolicy,
            totalPv,
            intrPv,
            extrinsic,
            suppliedPv,
            accessFeePv,
            opPv,
            intrOpPv,
            ExactMoney.FromMoney(new Money(operating.ExpectedDegradationCost, Currency)),
            ExactMoney.FromMoney(new Money(operating.IntrinsicDegradationCost, Currency)),
            operating.ExpectedTotalChargeMwh,
            operating.ExpectedTotalDischargeMwh,
            operating.ExpectedTotalThroughputMwh,
            operating.ExpectedFullCycleEquivalents,
            operating.ExpectedClosingSocMwh,
            operating.ExpectedIntervals,
            operating.SpreadBasket,
            operating.Work);
    }
}
