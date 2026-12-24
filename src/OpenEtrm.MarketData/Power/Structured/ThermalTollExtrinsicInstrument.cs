using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;

namespace OpenEtrm.MarketData.Power.Structured;

[EconomicDefinition("thermal_toll_fuel_terms_identity_v1")]
public sealed record ThermalTollFuelTermsIdentity(
    [property: IdentityField] ExactDecimal IncrementalHeatRate,
    [property: IdentityField] ReferenceKey NumeratorQuantity,
    [property: IdentityField] ReferenceKey DenominatorQuantity,
    [property: IdentityField] Quantity NoLoadFuelPerHour,
    [property: IdentityField] Quantity StartupFuel);

[EconomicDefinition("thermal_toll_terms_identity_v1")]
public sealed record ThermalTollTermsIdentity(
    [property: IdentityField] DefinitionRevision ResourceRevision,
    [property: IdentityField] string ResourceCode,
    [property: IdentityField] DateTimeOffset ResourceFrom,
    [property: IdentityField] DateTimeOffset EffectiveTo,
    [property: IdentityField] ReferenceKey Clock,
    [property: IdentityField] int IntervalMinutes,
    [property: IdentityField] ReferenceKey PowerSpec,
    [property: IdentityField] ReferenceKey EnergySpec,
    [property: IdentityField] ReferenceKey FuelSpec,
    [property: IdentityField] Quantity MinimumOutput,
    [property: IdentityField] Quantity MaximumOutput,
    [property: IdentityField] ExactDecimal RampUpMwPerHour,
    [property: IdentityField] ExactDecimal RampDownMwPerHour,
    [property: IdentityField] Quantity StartupMaximumOutput,
    [property: IdentityField] Quantity ShutdownMaximumOutput,
    [property: IdentityField] string MinimumUpTicks,
    [property: IdentityField] string MinimumDownTicks,
    [property: IdentityField] string StartupLeadTicks,
    [property: IdentityField] int MaximumStarts,
    [property: IdentityField] ThermalTollFuelTermsIdentity GuaranteedFuel,
    [property: IdentityField] ThermalTollFuelTermsIdentity ConsumptionFuel,
    [property: IdentityField] int TerminalPolicy,
    [property: IdentityField] string Implementation,
    [property: IdentityField] string NumericalPolicy);

[EconomicDefinition("thermal_toll_initial_identity_v1")]
public sealed record ThermalTollInitialStateIdentity(
    [property: IdentityField] DateTimeOffset At,
    [property: IdentityField] int Commitment,
    [property: IdentityField] string ElapsedTicks,
    [property: IdentityField] Quantity PreviousOutput,
    [property: IdentityField] int StartsUsed);

[EconomicDefinition("thermal_toll_interval_identity_v1")]
public sealed record ThermalTollIntervalIdentity(
    [property: IdentityField] DateTimeOffset Start,
    [property: IdentityField] DateTimeOffset End,
    [property: IdentityField] DateOnly OperatingDate,
    [property: IdentityField] int HourBeginning,
    [property: IdentityField] int Minute,
    [property: IdentityField] int Occurrence,
    [property: IdentityField] Quantity Available,
    [property: IdentityField] CurveRequest Power,
    [property: IdentityField] CurveRequest Fuel,
    [property: IdentityField] DateTimeOffset PowerPaymentAt,
    [property: IdentityField] int PowerPaymentTiming,
    [property: IdentityField] DateTimeOffset FuelPaymentAt,
    [property: IdentityField] int FuelPaymentTiming);

[EconomicDefinition("thermal_toll_fixed_fee_identity_v1")]
public sealed record ThermalTollFixedFeeIdentity(
    [property: IdentityField] string Name,
    [property: IdentityField] ExactDecimal Coefficient,
    [property: IdentityField] ExactDecimal Amount,
    [property: IdentityField] DateTimeOffset PaymentAt,
    [property: IdentityField] int Timing);

[EconomicDefinition("thermal_toll_supplied_dispatch_identity_v1")]
public sealed record ThermalTollSuppliedDispatchIdentity(
    [property: IdentityField] DateTimeOffset Start,
    [property: IdentityField] int Commitment,
    [property: IdentityField] Quantity Output,
    [property: IdentityField] DateTimeOffset? StartupInstructionAt);

/// <summary>
/// Concrete ValueSide owning fixed access and monthly capacity payments
/// attached to an extrinsic thermal power tolling contract (D417 / D577).
/// Declares and consumes every payment discount factor explicitly through PricingInputs.Discounts.
/// </summary>
[EconomicDefinition("thermal_toll_access_fee_side_v1")]
public sealed record ThermalTollAccessFeeSide : ValueSide
{
    public const string ModelVersion = "thermal_toll_access_fee_side_pv_v1";
    private static readonly ExactDecimal UnitMultiplier = ExactDecimal.Parse("1");

    public ImmutableArray<ThermalTollFixedFeeItem> Fees { get; }
    [IdentityField] public ReferenceKey FeeCurrency => Currency;
    [IdentityField] public ReferenceKey RightQuantityKey { get; }
    [IdentityField]
    public ImmutableArray<ThermalTollFixedFeeIdentity> FeeIdentities =>
        [.. Fees.Select(f => new ThermalTollFixedFeeIdentity(f.Name, f.Coefficient, f.Amount, f.PaymentAt, (int)f.Timing))];

    internal ThermalTollAccessFeeSide(
        Guid id,
        ReferenceKey currency,
        ReferenceKey rightQuantityKey,
        ImmutableArray<ThermalTollFixedFeeItem> fees)
        : base(
            id,
            currency,
            new Quantity(UnitMultiplier, rightQuantityKey),
            ModelVersion,
            BuildTerms(id, currency, fees))
    {
        if (fees.IsDefaultOrEmpty || fees.Any(f => f is null || string.IsNullOrWhiteSpace(f.Name) ||
            (f.Coefficient != UnitMultiplier && f.Coefficient != ExactDecimal.Parse("-1")) ||
            !TradingInstant.IsSupported(f.PaymentAt)))
            throw new MarketDataException("thermal_toll_extrinsic_terms",
                "Fixed thermal tolling horizon fees require explicit names, signs (+1 or -1) and UTC payment instants.");
        RightQuantityKey = rightQuantityKey;
        Fees = fees;
    }

    private static ImmutableArray<ValueSideTerm> BuildTerms(
        Guid id,
        ReferenceKey currency,
        ImmutableArray<ThermalTollFixedFeeItem> fees) =>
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
            throw new MarketDataException("side_payment_factors", "Thermal tolling access-fee Side requires exact declared discount factors.");

        var values = ImmutableArray.CreateBuilder<ScheduleRowValue>(Fees.Length);
        for (var i = 0; i < Fees.Length; i++)
        {
            var factor = factors[i];
            if (factor is null || factor.Payment != keys[i])
                throw new MarketDataException("side_payment_factors", "Thermal tolling access-fee Side requires exact declared discount factors.");
            var signedAmount = Fees[i].Amount * Fees[i].Coefficient;
            var undiscounted = ExactMoney.FromMoney(new Money(signedAmount, Currency));
            var pv = undiscounted.Scale(factor.DiscountFactor);
            values.Add(Value(rows[i], undiscounted, pv, Fees[i].PaymentAt, discount: factor));
        }
        return values.MoveToImmutable();
    }
}

/// <summary>
/// Concrete ValueSide owning the stochastic operating dispatch optimization of a thermal power toll
/// across unit-commitment, min up/down time, startup lead time, ramp rate, availability, and start-limit
/// constraints (D417 / D512 Increment 8 Slice 8C / D577).
/// Consumes forwards, volatilities, and discounts exclusively through PricingInputs.
/// </summary>
[EconomicDefinition("thermal_toll_extrinsic_side_v1")]
public sealed record ThermalTollExtrinsicSide : ValueSide
{
    public const string ModelVersion = "thermal_toll_extrinsic_side_pv_v1";
    private static readonly ExactDecimal UnitMultiplier = ExactDecimal.Parse("1");
    private const double TicksPerYearDouble = 365.0 * TimeSpan.TicksPerDay;

    public ThermalTollTerms TollTerms { get; }
    public ThermalInitialState InitialState { get; }
    public ImmutableArray<ThermalDispatchInterval> SuppliedDispatch { get; }
    public QuantitySpecification RightQuantity { get; }
    [IdentityField] public QuoteSpecification PowerQuote { get; }
    [IdentityField] public QuoteSpecification FuelQuote { get; }
    [IdentityField] public string FuelQuantityBasis { get; }
    [IdentityField] public ExactDecimal VariableCostPerMwh { get; }
    public ImmutableArray<ThermalTollExtrinsicIntervalSpec> Intervals { get; }
    [IdentityField] public ThermalTollExtrinsicPolicy Policy { get; }
    [IdentityField] public ReferenceKey RightQuantityKey => RightQuantity.Key;
    [IdentityField] public ThermalTollTermsIdentity TollTermsIdentity => new(
        TollTerms.Resource.Asset.Revision, TollTerms.Resource.Asset.Code, TollTerms.Resource.From, TollTerms.EffectiveTo, TollTerms.Clock,
        TollTerms.IntervalMinutes, TollTerms.Power.Key, TollTerms.Energy.Key, TollTerms.Fuel.Key,
        TollTerms.MinimumOutput, TollTerms.MaximumOutput, TollTerms.RampUpMwPerHour, TollTerms.RampDownMwPerHour,
        TollTerms.StartupMaximumOutput, TollTerms.ShutdownMaximumOutput,
        TollTerms.MinimumUpTime.Ticks.ToString(CultureInfo.InvariantCulture),
        TollTerms.MinimumDownTime.Ticks.ToString(CultureInfo.InvariantCulture),
        TollTerms.StartupLeadTime.Ticks.ToString(CultureInfo.InvariantCulture),
        TollTerms.MaximumStarts,
        FuelIdentity(TollTerms.GuaranteedFuel), FuelIdentity(TollTerms.ConsumptionFuel),
        (int)TollTerms.TerminalPolicy, TollTerms.Implementation, TollTerms.NumericalPolicy);
    [IdentityField] public ThermalTollInitialStateIdentity InitialStateIdentity => new(
        InitialState.At, (int)InitialState.Commitment, InitialState.ElapsedInState.Ticks.ToString(CultureInfo.InvariantCulture),
        InitialState.PreviousOutput, InitialState.StartsUsed);
    [IdentityField] public ImmutableArray<ThermalTollIntervalIdentity> IntervalIdentities =>
        [.. Intervals.Select(r => new ThermalTollIntervalIdentity(
            r.Interval.Start, r.Interval.End, r.Interval.OperatingDate, r.Interval.HourBeginning, r.Interval.Minute, r.Interval.Occurrence,
            r.Available, r.Power, r.Fuel, r.PowerPaymentAt, (int)r.PowerPaymentTiming, r.FuelPaymentAt, (int)r.FuelPaymentTiming))];
    [IdentityField] public ImmutableArray<ThermalTollSuppliedDispatchIdentity> SuppliedDispatchIdentities =>
        [.. SuppliedDispatch.Select(d => new ThermalTollSuppliedDispatchIdentity(
            d.Interval.Start, (int)d.Commitment, d.Output, d.StartupInstructionAt))];
    public ThermalTollExtrinsicMarks? Marks { get; }
    public override DefinitionIdentity? PricingBindingIdentity => Marks is null ? null : DefinitionIdentity.For(Marks);

    private readonly ThermalFuelTerms activeFuelTerms;
    private readonly ThermalTollResult suppliedEvaluation;
    private readonly ThermalTollExtrinsicSolvers.ThermalStateGraph cachedGraph;
    private readonly ImmutableDictionary<(CurveKey Curve, DateOnly Month), VolatilityInput>? vols;
    private readonly ImmutableDictionary<(CurveKey First, CurveKey Second, DateOnly Month), LatticeDecimal>? corrs;
    private readonly ImmutableArray<(DateTimeOffset PaymentAt, ValueTimingKind Timing)> paymentSlots;
    private readonly ImmutableDictionary<(DateTimeOffset PaymentAt, ValueTimingKind Timing), int> paymentIndex;

    public override ImmutableArray<CurveRequest> Dependencies =>
        [.. Intervals.SelectMany(r => new[] { r.Power, r.Fuel }).Distinct()];

    private static ThermalTollFuelTermsIdentity FuelIdentity(ThermalFuelTerms f) =>
        new(f.IncrementalHeatRate.Value, f.IncrementalHeatRate.NumeratorQuantity, f.IncrementalHeatRate.DenominatorQuantity,
            f.NoLoadFuelPerHour, f.StartupFuel);

    private static ImmutableArray<ValueSideTerm> SafeBaseTerms(ImmutableArray<ThermalTollExtrinsicIntervalSpec> intervals)
    {
        if (intervals.IsDefaultOrEmpty || intervals[0] is null || intervals[^1] is null ||
            intervals[0].Interval is null || intervals[^1].Interval is null)
            return [];
        return [new ValueSideTerm(0, ComponentKind.Holding, intervals[0].Interval.Start, intervals[^1].Interval.End, intervals[^1].Interval.End, null, intervals[0].Power)];
    }

    internal ThermalTollExtrinsicSide(
        Guid id,
        ThermalTollTerms tollTerms,
        ThermalInitialState initialState,
        ImmutableArray<ThermalDispatchInterval> suppliedDispatch,
        QuantitySpecification rightQuantity,
        QuoteSpecification powerQuote,
        QuoteSpecification fuelQuote,
        string fuelQuantityBasis,
        ExactDecimal variableCostPerMwh,
        ImmutableArray<ThermalTollExtrinsicIntervalSpec> intervals,
        ThermalTollExtrinsicPolicy policy,
        ThermalTollExtrinsicMarks? marks)
        : base(
            id,
            (powerQuote ?? throw new MarketDataException("thermal_toll_extrinsic_terms", "Supply explicit power and fuel outright quotes.")).Currency,
            new Quantity(UnitMultiplier, (rightQuantity ?? throw new MarketDataException("thermal_toll_extrinsic_terms", "Supply the exclusive resource-right quantity.")).Key),
            ModelVersion,
            SafeBaseTerms(intervals))
    {
        if (tollTerms is null || initialState is null || fuelQuote is null || policy is null ||
            suppliedDispatch.IsDefaultOrEmpty || intervals.IsDefaultOrEmpty || suppliedDispatch.Length != intervals.Length ||
            intervals.Any(r => r is null || r.Interval is null || r.Available is null || r.Power == default || r.Fuel == default ||
                !TradingInstant.IsSupported(r.PowerPaymentAt) || !TradingInstant.IsSupported(r.FuelPaymentAt)))
            throw new MarketDataException("thermal_toll_extrinsic_terms",
                "Supply complete thermal facility terms, initial state, supplied dispatch, power/fuel quotes, intervals and stochastic policy.");

        if (powerQuote.Kind != QuoteKind.Outright || fuelQuote.Kind != QuoteKind.Outright ||
            powerQuote.Currency != fuelQuote.Currency ||
            powerQuote.Quantity != tollTerms.Energy.Key || fuelQuote.Quantity != tollTerms.Fuel.Key ||
            powerQuote.Multiplier.CompareTo(default) <= 0 || fuelQuote.Multiplier.CompareTo(default) <= 0 ||
            rightQuantity.Unit.Code != "resource_right" || rightQuantity.Commodity != tollTerms.Energy.Commodity)
            throw new MarketDataException("thermal_toll_extrinsic_terms",
                "Extrinsic thermal tolling requires outright power and fuel quotes in one currency matching the facility energy and fuel specifications.");

        if (fuelQuantityBasis is not ("guaranteed" or "consumption"))
            throw new MarketDataException("thermal_toll_extrinsic_terms",
                "Select an explicit fuel quantity basis ('guaranteed' or 'consumption').");

        if (variableCostPerMwh.CompareTo(default) < 0)
            throw new MarketDataException("thermal_toll_extrinsic_terms",
                "Variable O&M cost per MWh must be nonnegative.");

        // Validate full thermal grid and initial state through ThermalToll.Evaluate (exact physical parity).
        suppliedEvaluation = ThermalToll.Evaluate(tollTerms, initialState, suppliedDispatch);
        for (var i = 0; i < intervals.Length; i++)
        {
            if (intervals[i].Interval != suppliedDispatch[i].Interval ||
                intervals[i].Available != suppliedDispatch[i].Available)
                throw new MarketDataException("thermal_toll_extrinsic_terms",
                    "Extrinsic intervals and availability must match the booked thermal facility grid exactly.");
            if (intervals[i].Power.Curve == intervals[i].Fuel.Curve)
                throw new MarketDataException("thermal_toll_extrinsic_terms",
                    "Thermal tolling requires distinct power and fuel projection curves.");
        }

        policy.Validate();
        activeFuelTerms = fuelQuantityBasis == "guaranteed" ? tollTerms.GuaranteedFuel : tollTerms.ConsumptionFuel;
        cachedGraph = ThermalTollExtrinsicSolvers.BuildStateGraph(
            tollTerms, initialState, intervals, activeFuelTerms, policy.DispatchLevels, CancellationToken.None);

        var slots = intervals
            .SelectMany(r => new[] { (r.PowerPaymentAt, r.PowerPaymentTiming), (r.FuelPaymentAt, r.FuelPaymentTiming) })
            .Distinct()
            .OrderBy(x => x.Item1)
            .ThenBy(x => x.Item2)
            .ToImmutableArray();
        paymentSlots = slots;
        paymentIndex = slots.Select((slot, idx) => (slot, idx)).ToImmutableDictionary(x => x.slot, x => x.idx);

        TollTerms = tollTerms;
        InitialState = initialState;
        SuppliedDispatch = suppliedDispatch;
        RightQuantity = rightQuantity;
        PowerQuote = powerQuote;
        FuelQuote = fuelQuote;
        FuelQuantityBasis = fuelQuantityBasis;
        VariableCostPerMwh = variableCostPerMwh;
        Intervals = intervals;
        Policy = policy;
        Marks = marks;
        if (marks is not null)
        {
            (vols, corrs) = marks.Require(intervals);
        }
    }

    private SidePaymentKey SlotPayment(int ordinal)
    {
        var (at, timing) = paymentSlots[ordinal];
        return new SidePaymentKey(Id, ordinal, at, Currency) { Timing = timing };
    }

    private (ImmutableDictionary<(CurveKey Curve, DateOnly Month), VolatilityInput> Vols,
        ImmutableDictionary<(CurveKey First, CurveKey Second, DateOnly Month), LatticeDecimal> Corrs)
        RequireLive(DateTimeOffset at, bool lifecycle)
    {
        if (lifecycle)
            throw new MarketDataException("operating_delivery_lifecycle", "Extrinsic thermal tolling has no projected lifecycle valuation.");
        if (InitialState.At <= at)
            throw new MarketDataException("operating_delivery_lifecycle", "A started complete operating right requires a separately qualified operational lifecycle.");
        if (vols is null || corrs is null)
            throw new MarketDataException("thermal_toll_extrinsic_marks",
                "Extrinsic thermal tolling requires monthly power and fuel curve volatility marks and power-fuel correlation marks.");
        return (vols, corrs);
    }

    internal DateTimeOffset EarliestEventBoundary(ThermalTollAccessFeeSide? feeSide)
    {
        var earliest = Intervals[0].Interval.Start;
        for (var n = 0; n < paymentSlots.Length; n++)
        {
            var (payAt, timing) = paymentSlots[n];
            var boundary = timing == ValueTimingKind.UtcPaymentDay
                ? PaymentDatePolicy.OverdueBoundary(payAt)
                : payAt;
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

    internal UnitPricingContract Declare(UnitValuationContext context, Guid instrument, ThermalTollAccessFeeSide? feeSide)
    {
        var (boundVols, _) = RequireLive(context.CalculationAt, context.IsLifecycleProjection);
        var earliestBoundary = EarliestEventBoundary(feeSide);
        if (earliestBoundary <= context.CalculationAt)
            throw new MarketDataException("operating_delivery_lifecycle",
                "A thermal tolling right with a past payment or fee event requires a separately qualified operational lifecycle.");
        var provider = context.PaymentDiscounting(instrument);
        var distinctVols = boundVols.Values.ToImmutableArray();
        var discounts = ImmutableArray.CreateBuilder<DiscountInput>(paymentSlots.Length + (feeSide?.Fees.Length ?? 0));
        for (var n = 0; n < paymentSlots.Length; n++)
            discounts.Add(new DiscountInput(SlotPayment(n), provider));
        if (feeSide is not null)
            discounts.AddRange(feeSide.DeclareDiscounts(provider));

        return new UnitPricingContract(instrument, ThermalTollExtrinsicInstrument.ModelVersion, Dependencies, RightQuantity.Key, Currency)
        {
            Time = ValuationTimeDependency.Between(context.CalculationAt, earliestBoundary),
            DiscountInputs = discounts.MoveToImmutable(),
            Volatility = distinctVols
        };
    }

    internal ThermalTollSolverOutput SolveOperating(SideValuationContext context, bool includeDetail)
    {
        var scope = context.UnitEvaluation;
        var (boundVols, boundCorrs) = RequireLive(scope.CalculationAt, scope.IsLifecycleProjection);
        if (EarliestEventBoundary(null) <= scope.CalculationAt)
            throw new MarketDataException("operating_delivery_lifecycle",
                "A thermal tolling right with a past payment or fee event requires a separately qualified operational lifecycle.");
        if (context.BindingState is not null)
            throw new MarketDataException("settlement_scope", "Extrinsic thermal tolling has no external settlement-state interpretation.");

        var inputs = context.Inputs;
        var factors = inputs.Discounts([.. paymentSlots.Select((_, n) => SlotPayment(n))]);
        if (factors.IsDefault || factors.Length != paymentSlots.Length)
            throw new MarketDataException("side_payment_factors", "Extrinsic thermal tolling requires exact declared payment-period discount factors.");

        var powerUnit = PriceUnit.FromQuote(PowerQuote);
        var fuelUnit = PriceUnit.FromQuote(FuelQuote);
        var resolved = ImmutableArray.CreateBuilder<ThermalTollResolvedIntervalInputs>(Intervals.Length);

        for (var i = 0; i < Intervals.Length; i++)
        {
            scope.Cancellation.ThrowIfCancellationRequested();
            var row = Intervals[i];
            var month = new DateOnly(row.Interval.OperatingDate.Year, row.Interval.OperatingDate.Month, 1);
            var years = (row.Interval.Start - scope.CalculationAt).Ticks / TicksPerYearDouble;

            var powerPx = inputs.ExactPrice(row.Power).ToUnitPriceExact();
            var fuelPx = inputs.ExactPrice(row.Fuel).ToUnitPriceExact();
            if (powerPx.Unit != powerUnit || fuelPx.Unit != fuelUnit)
                throw new MarketDataException("thermal_toll_extrinsic_terms",
                    "Forward power and fuel prices must be in the thermal toll's exact quote units.");

            var pScaled = Scale(powerPx.Value, PowerQuote.Multiplier);
            var fScaled = Scale(fuelPx.Value, FuelQuote.Multiplier);

            var pVolInput = boundVols[(row.Power.Curve, month)];
            var fVolInput = boundVols[(row.Fuel.Curve, month)];
            var pVol = LatticeDecimal.Parse(inputs.Volatility(pVolInput.Id).Format(30, MidpointRounding.ToEven));
            var fVol = LatticeDecimal.Parse(inputs.Volatility(fVolInput.Id).Format(30, MidpointRounding.ToEven));

            var (first, second) = ThermalTollExtrinsicMarks.CanonicalPair(row.Power.Curve, row.Fuel.Curve);
            var rho = boundCorrs[(first, second, month)];

            var pIdx = paymentIndex[(row.PowerPaymentAt, row.PowerPaymentTiming)];
            var fIdx = paymentIndex[(row.FuelPaymentAt, row.FuelPaymentTiming)];
            var pFactor = factors[pIdx];
            var fFactor = factors[fIdx];
            if (pFactor is null || pFactor.Payment != SlotPayment(pIdx) || fFactor is null || fFactor.Payment != SlotPayment(fIdx))
                throw new MarketDataException("side_payment_factors", "Extrinsic thermal tolling requires exact declared payment-period discount factors.");

            resolved.Add(new ThermalTollResolvedIntervalInputs(
                row,
                month,
                years,
                pScaled,
                fScaled,
                VariableCostPerMwh,
                pVol,
                fVol,
                rho,
                LatticeDecimal.From(pFactor.DiscountFactor),
                LatticeDecimal.From(fFactor.DiscountFactor)));
        }

        return ThermalTollExtrinsicSolvers.Solve(
            cachedGraph,
            activeFuelTerms,
            suppliedEvaluation,
            FuelQuantityBasis,
            Policy,
            resolved.MoveToImmutable(),
            includeDetail,
            scope.Cancellation);
    }

    protected override ImmutableArray<ScheduleRowValue> Evaluate(SideValuationContext context, IReadOnlyList<ScheduleRow> rows)
    {
        var output = SolveOperating(context, includeDetail: false);
        var amount = ExactMoney.FromMoney(new Money(output.OperatingPresentValue, Currency));
        return [Value(rows[0], amount, amount, Intervals[^1].Interval.End)];
    }

    private static ExactDecimal Scale(ExactDecimal value, ExactDecimal multiplier) =>
        multiplier == UnitMultiplier ? value : value * multiplier;
}

/// <summary>
/// Thermal power toll valued under an explicit stochastic model (D577). Both the operating
/// right and optional fixed payments are defined for the holder. The writer reverses both
/// memberships without changing dispatch, fuel consumption or startup obligations.
/// </summary>
[EconomicDefinition("thermal_toll_extrinsic_instrument_v1")]
public sealed record ThermalTollExtrinsicInstrument : SidedInstrument
{
    public const string ModelVersion = "thermal_toll_extrinsic_pv_v1";

    public ThermalTollExtrinsicSide ExtrinsicSide => (ThermalTollExtrinsicSide)Sides[0].Side;
    public ThermalTollAccessFeeSide? AccessFeeSide => Sides.Length > 1 ? (ThermalTollAccessFeeSide)Sides[1].Side : null;
    public ThermalTollPerspective Perspective => Sides[0].Coefficient.Sign > 0
        ? ThermalTollPerspective.Holder : ThermalTollPerspective.Writer;
    public ThermalTollExtrinsicPolicy Policy => ExtrinsicSide.Policy;
    [IdentityField] public override ReferenceKey Currency => ExtrinsicSide.Currency;
    [IdentityField] public override Quantity UnitQuantity => ExtrinsicSide.UnitQuantity;
    public override DefinitionIdentity? PricingBindingIdentity => ExtrinsicSide.PricingBindingIdentity;
    public override bool SupportsQuantityScaling => false;
    public override bool SupportsFixedUnitBinding => true;
    internal override bool SupportsSettlement => false;

    private ThermalTollExtrinsicInstrument(Guid id, ImmutableArray<SideMembership> sides)
        : base(id, sides) { }

    /// <summary>Compose a held right with its existing explicit fixed payment schedule.</summary>
    public static ThermalTollExtrinsicInstrument Compose(
        Guid id,
        ThermalTollTerms tollTerms,
        ThermalInitialState initialState,
        ImmutableArray<ThermalDispatchInterval> suppliedDispatch,
        QuantitySpecification rightQuantity,
        QuoteSpecification powerQuote,
        QuoteSpecification fuelQuote,
        string fuelQuantityBasis,
        ExactDecimal variableCostPerMwh,
        ImmutableArray<ThermalTollExtrinsicIntervalSpec> intervals,
        ImmutableArray<ThermalTollFixedFeeItem> fixedFees,
        ThermalTollExtrinsicPolicy policy,
        ThermalTollExtrinsicMarks? marks) =>
        Compose(id, tollTerms, initialState, suppliedDispatch, rightQuantity, powerQuote, fuelQuote, fuelQuantityBasis,
            variableCostPerMwh, intervals, fixedFees, policy, marks, ThermalTollPerspective.Holder, null);

    public static ThermalTollExtrinsicInstrument Compose(
        Guid id,
        ThermalTollTerms tollTerms,
        ThermalInitialState initialState,
        ImmutableArray<ThermalDispatchInterval> suppliedDispatch,
        QuantitySpecification rightQuantity,
        QuoteSpecification powerQuote,
        QuoteSpecification fuelQuote,
        string fuelQuantityBasis,
        ExactDecimal variableCostPerMwh,
        ImmutableArray<ThermalTollExtrinsicIntervalSpec> intervals,
        ImmutableArray<ThermalTollFixedFeeItem> fixedFees,
        ThermalTollExtrinsicPolicy policy,
        ThermalTollExtrinsicMarks? marks,
        ThermalTollPerspective perspective,
        ThermalTollMonthlyCapacityFee? monthlyCapacityFee)
    {
        if (tollTerms is null || initialState is null || rightQuantity is null || powerQuote is null || fuelQuote is null ||
            policy is null || intervals.IsDefaultOrEmpty || fixedFees.IsDefault)
            throw new MarketDataException("thermal_toll_extrinsic_terms",
                "Supply complete thermal tolling terms, intervals, fixed fee list and explicit stochastic policy.");

        var direction = perspective switch
        {
            ThermalTollPerspective.Holder => ExactDecimal.Parse("1"),
            ThermalTollPerspective.Writer => ExactDecimal.Parse("-1"),
            _ => throw new MarketDataException("thermal_toll_extrinsic_terms", "Select the holder or writer of the toll.")
        };
        var extrinsicSide = new ThermalTollExtrinsicSide(
            OperationIdentity.For("thermal_toll_extrinsic_side_v1", id, 0),
            tollTerms, initialState, suppliedDispatch, rightQuantity, powerQuote, fuelQuote,
            fuelQuantityBasis, variableCostPerMwh, intervals, policy, marks);

        if (monthlyCapacityFee is not null)
            fixedFees = fixedFees.AddRange(monthlyCapacityFee.Payments(intervals.Select(i => i.Interval), powerQuote.Currency));
        if (fixedFees.IsEmpty)
            return new ThermalTollExtrinsicInstrument(id, [new(extrinsicSide, direction)]);

        var feeSide = new ThermalTollAccessFeeSide(
            OperationIdentity.For("thermal_toll_extrinsic_side_v1", id, 1),
            powerQuote.Currency, rightQuantity.Key, fixedFees);
        return new ThermalTollExtrinsicInstrument(id, [new(extrinsicSide, direction), new(feeSide, direction)]);
    }

    public override UnitPricingContract Declare(UnitValuationContext context)
    {
        if (context is null || context.Measure != ValuationMeasure.PresentValue)
            throw new MarketDataException("valuation_measure", "Extrinsic thermal tolling implements present value only.");
        return ExtrinsicSide.Declare(context, Id, AccessFeeSide);
    }

    internal override UnitPricingContract DeclareScope(UnitValuationContext context, bool lifecycle)
    {
        if (lifecycle)
            throw new MarketDataException("operating_delivery_lifecycle", "Extrinsic thermal tolling has no projected lifecycle valuation.");
        return Declare(context);
    }

    public override void ValidateBinding(Quantity quantity, DeliveryCoverage? coverage)
    {
        if (quantity != UnitQuantity)
            throw new MarketDataException("thermal_toll_quantity", "A thermal tolling right is one exclusive right, bound exactly once.");
        base.ValidateBinding(quantity, coverage);
    }

    public override void ValidateValuationState(IBindingValuationState? state)
    {
        if (state is not null)
            throw new MarketDataException("settlement_scope", "Extrinsic thermal tolling has no external settlement-state interpretation.");
    }

    protected internal override void RequireBeforeValuation(SideValuationContext context)
    {
        if (context is null)
            throw new MarketDataException("operating_market_context", "Supply a valid side valuation context.");
        var earliestBoundary = ExtrinsicSide.EarliestEventBoundary(AccessFeeSide);
        if (ExtrinsicSide.InitialState.At <= context.Snapshot.ValuationAt ||
            ExtrinsicSide.InitialState.At <= context.UnitEvaluation.CalculationAt ||
            earliestBoundary <= context.Snapshot.ValuationAt ||
            earliestBoundary <= context.UnitEvaluation.CalculationAt)
            throw new MarketDataException("operating_delivery_lifecycle",
                "A started complete operating right requires a separately qualified operational lifecycle.");
    }

    public ThermalTollExtrinsicValuationDetail EvaluateDetail(
        CurveBuild build,
        ISideDiscounting discounting,
        CancellationToken ct = default)
    {
        if (build is null)
            throw new MarketDataException("operating_market_context", "Supply the built market and explicit discounting provider.");
        return EvaluateDetail(build.Connected, build.PricingBindings, build, discounting, ct);
    }

    public ThermalTollExtrinsicValuationDetail EvaluateDetail(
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

    public ThermalTollExtrinsicValuationDetail EvaluateDetail(SideValuationContext context)
    {
        if (context is null)
            throw new MarketDataException("operating_market_context", "Supply a valid side valuation context.");
        RequireBeforeValuation(context);
        var operating = ExtrinsicSide.SolveOperating(context, includeDetail: true);
        ExactMoney OperatingContribution(ExactDecimal value) =>
            ExactMoney.FromMoney(new Money(value, Currency)).Scale(Sides[0].Coefficient);
        var accessFeePv = AccessFeeSide is not null
            ? AccessFeeSide.PV(context).PresentValue.Scale(Sides[1].Coefficient)
            : ExactMoney.Zero(Currency);
        var opPv = OperatingContribution(operating.OperatingPresentValue);
        var intrOpPv = OperatingContribution(operating.IntrinsicOperatingPresentValue);
        var suppliedOpPv = OperatingContribution(operating.SuppliedPlanOperatingPresentValue);
        var totalPv = opPv.Add(accessFeePv);
        var intrPv = intrOpPv.Add(accessFeePv);
        var suppliedPv = suppliedOpPv.Add(accessFeePv);
        var extrinsic = totalPv.Subtract(intrPv);

        return new ThermalTollExtrinsicValuationDetail(
            Policy.Model,
            totalPv,
            intrPv,
            extrinsic,
            suppliedPv,
            accessFeePv,
            opPv,
            intrOpPv,
            operating.ExpectedTotalEnergyMwh,
            operating.ExpectedTotalFuel,
            operating.ExpectedTotalStarts,
            operating.ExpectedIntervals,
            operating.Work);
    }
}
