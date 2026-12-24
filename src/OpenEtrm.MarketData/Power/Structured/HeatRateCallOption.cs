using System.Collections.Immutable;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;

namespace OpenEtrm.MarketData.Power.Structured;

// One delivery day of the strip. The holder decides at ExerciseAt whether that
// day's energy is worth power − heat rate × fuel − strike; cash follows at PaymentAt.
// The bucket names the volatility and correlation marks the day is valued with.
[EconomicDefinition("heat_rate_call_exercise_v1")]
public sealed record HeatRateCallExercise(
    [property: IdentityField] DateOnly DeliveryDay, [property: IdentityField] DateTimeOffset ExerciseAt,
    [property: IdentityField] DateTimeOffset PaymentAt, [property: IdentityField] ExactDecimal EnergyPerUnit,
    [property: IdentityField] CurveRequest Power, [property: IdentityField] CurveRequest Fuel,
    [property: IdentityField] Guid MarkBucket);

// A cash-settled toll written as a strip of daily calls on the spark spread.
// Capacity is the external quantity; each exercise states its own energy per unit of it.
[EconomicDefinition("heat_rate_call_terms_v1")]
public sealed record HeatRateCallTerms(
    [property: IdentityField] ReferenceKey Capacity, [property: IdentityField] QuoteSpecification PowerQuote,
    [property: IdentityField] QuoteSpecification FuelQuote, [property: IdentityField] QuantityFactor HeatRate,
    [property: IdentityField] UnitPrice Strike, [property: IdentityField] string ExerciseStyle,
    [property: IdentityField] string Model, [property: IdentityField] string DayCount,
    [property: IdentityField] ImmutableArray<HeatRateCallExercise> Exercises)
{
    public const string DailyAutomaticCash = "daily_automatic_cash_exercise_v1";
    public const string HourlyAutomaticCash = "hourly_automatic_cash_exercise_v1";
    public const string ActualOver365 = OptionNumericalPolicies.ActualOver365FixedInstant;
    public const int MaximumExercises = 3_660;

    internal HeatRateCallTerms Require()
    {
        if (PowerQuote is null || FuelQuote is null || HeatRate is null || Strike is null || Exercises.IsDefaultOrEmpty ||
            Exercises.Length > MaximumExercises || string.IsNullOrWhiteSpace(Capacity.Code) ||
            PowerQuote.Kind != QuoteKind.Outright || FuelQuote.Kind != QuoteKind.Outright ||
            PowerQuote.Currency != FuelQuote.Currency || PowerQuote.Multiplier.CompareTo(default) <= 0 || FuelQuote.Multiplier.CompareTo(default) <= 0 ||
            HeatRate.NumeratorQuantity != FuelQuote.Quantity || HeatRate.DenominatorQuantity != PowerQuote.Quantity ||
            Strike.Unit != PriceUnit.FromQuote(PowerQuote) || Strike.Value.CompareTo(default) < 0 ||
            ExerciseStyle is not (DailyAutomaticCash or HourlyAutomaticCash) || Model != KirkSpreadCall.Implementation || DayCount != ActualOver365 ||
            Exercises.Any(e => e is null || e.EnergyPerUnit.CompareTo(default) <= 0 || e.MarkBucket == Guid.Empty ||
                !TradingInstant.IsSupported(e.ExerciseAt) || !TradingInstant.IsSupported(e.PaymentAt) || e.PaymentAt < e.ExerciseAt) ||
            Exercises.Zip(Exercises.Skip(1)).Any(p => p.Second.ExerciseAt < p.First.ExerciseAt || p.Second.DeliveryDay <= p.First.DeliveryDay))
            throw new MarketDataException("heat_rate_call_terms",
                "A heat-rate call strip needs outright power and fuel quotes in one currency, a heat rate from fuel to power, " +
                "a nonnegative strike in the power price unit, the installed exercise, model and day-count laws, and delivery days " +
                "in order, each with positive energy, a mark bucket and payment at or after exercise.");
        return this;
    }
}

// Annualized log-return volatilities of the two forwards and their correlation for
// one bucket of delivery days. They are trader marks held through price scenarios.
public sealed record SpreadCallMark(Guid Bucket, VolatilityInput PowerVolatility, VolatilityInput FuelVolatility, string Correlation);

[EconomicDefinition("heat_rate_call_marks_v1")]
public sealed record HeatRateCallMarks(ImmutableArray<SpreadCallMark> Buckets, [property: IdentityField] string Convention)
{
    public const string HeldLogReturn = "spread_marks_log_return_held_v1";
    public const string CurveMarksLogReturn = ExerciseMarks.HeldLogReturn;
    [IdentityField] public ImmutableArray<string> Canonical => [..Buckets.Select(b =>
        $"{b.Bucket:D}|{b.PowerVolatility.Id:D}|{b.PowerVolatility.Value}|{b.FuelVolatility.Id:D}|{b.FuelVolatility.Value}|{b.Correlation}")];

    internal ImmutableDictionary<Guid, SpreadCallMark> Require(HeatRateCallTerms terms)
    {
        var used = terms.Exercises.Select(e => e.MarkBucket).ToHashSet();
        if (Convention is not (HeldLogReturn or CurveMarksLogReturn) || Buckets.IsDefaultOrEmpty ||
            Buckets.Any(b => b is null || b.PowerVolatility is null || b.FuelVolatility is null || !Valid(b.Correlation)) ||
            !Buckets.Select(b => b.Bucket).ToHashSet().SetEquals(used) || Buckets.Length != used.Count ||
            Buckets.SelectMany(b => new[] { b.PowerVolatility.Id, b.FuelVolatility.Id }).Distinct().Count() != 2 * Buckets.Length)
            throw new MarketDataException("heat_rate_call_marks",
                "Supply one mark for exactly each bucket the strip uses: distinct exact power and fuel volatilities and a " +
                "correlation from -1 to 1 under the installed held log-return convention.");
        return Buckets.ToImmutableDictionary(b => b.Bucket);
    }
    private static bool Valid(string? correlation)
    {
        if (correlation is null) return false;
        try
        {
            var value = LatticeDecimal.Parse(correlation);
            return value.CompareTo(LatticeDecimal.Parse("1")) <= 0 && value.CompareTo(LatticeDecimal.Parse("-1")) >= 0;
        }
        catch (MarketDataException) { return false; }
    }
}

[EconomicDefinition("heat_rate_call_side_v1")]
public sealed record HeatRateCallSide : ValueSide
{
    public const string Role = "heat_rate_call_strip";
    private static readonly ExactDecimal UnitMultiplier = ExactDecimal.Parse("1");
    private static readonly LatticeDecimal One = LatticeDecimal.Parse("1"),
        TicksPerYear = LatticeDecimal.Parse((365 * TimeSpan.TicksPerDay).ToString(System.Globalization.CultureInfo.InvariantCulture));
    [IdentityField] public HeatRateCallTerms CallTerms { get; }
    public HeatRateCallMarks? Marks { get; }
    private readonly ImmutableDictionary<Guid, SpreadCallMark>? marks;
    public override DefinitionIdentity? PricingBindingIdentity => Marks is null ? null : DefinitionIdentity.For(Marks);
    public override ImmutableArray<CurveRequest> Dependencies =>
        [..CallTerms.Exercises.SelectMany(e => new[] { e.Power, e.Fuel }).Distinct()];

    internal HeatRateCallSide(Guid instrument, HeatRateCallTerms terms, HeatRateCallMarks? marks)
        : base(OperationIdentity.For("heat_rate_call_side_v1", instrument),
            (terms ?? throw new MarketDataException("heat_rate_call_terms", "Supply the strip's terms.")).Require().PowerQuote.Currency,
            new(ExactDecimal.Parse("1"), terms.Capacity), HeatRateCallInstrument.ModelVersion,
            [..terms.Exercises.Select((e, n) => new ValueSideTerm(n, ComponentKind.Holding, null, null, e.ExerciseAt, null, e.Power))])
    {
        CallTerms = terms; Marks = marks; this.marks = marks?.Require(terms);
    }

    private SidePaymentKey Payment(int ordinal) =>
        new(Id, ordinal, CallTerms.Exercises[ordinal].PaymentAt, Currency) { Timing = ValueTimingKind.Instant };

    // The forward strip only values live daily options. The trade binding owns
    // determinations and cash, independent of the shared unit instrument.
    private ImmutableDictionary<Guid, SpreadCallMark> RequireLive(DateTimeOffset at, bool lifecycle)
    {
        if (CallTerms.ExerciseStyle == HeatRateCallTerms.HourlyAutomaticCash)
            throw new MarketDataException("heat_rate_call_exercise", "Hourly calls require interval prices. A block forward cannot value them.");
        if (marks is null)
            throw new MarketDataException("heat_rate_call_marks", "The strip is unpriced until its volatility and correlation marks are selected.");
        if (lifecycle)
            throw new MarketDataException("heat_rate_call_exercise", "The strip has no projected lifecycle valuation.");
        if (CallTerms.Exercises[0].ExerciseAt <= at)
            throw new MarketDataException("heat_rate_call_exercise",
                "A delivery day at or past its exercise needs its recorded exercise determination; the date alone supplies no value.");
        return marks;
    }

    internal UnitPricingContract Declare(UnitValuationContext context, Guid instrument)
    {
        var selected = RequireLive(context.CalculationAt, context.IsLifecycleProjection);
        var provider = context.PaymentDiscounting(instrument);
        return new(instrument, HeatRateCallInstrument.ModelVersion, Dependencies, CallTerms.Capacity, Currency)
        {
            Time = ValuationTimeDependency.Between(context.CalculationAt, CallTerms.Exercises[0].ExerciseAt),
            DiscountInputs = [..CallTerms.Exercises.Select((_, n) => new DiscountInput(Payment(n), provider))],
            Volatility = [..Marks!.Buckets.SelectMany(b => new[] { b.PowerVolatility, b.FuelVolatility })]
        };
    }

    protected override ImmutableArray<ScheduleRowValue> Evaluate(SideValuationContext context, IReadOnlyList<ScheduleRow> rows)
    {
        var scope = context.UnitEvaluation; var selected = RequireLive(scope.CalculationAt, scope.IsLifecycleProjection);
        if (context.BindingState is not null)
            throw new MarketDataException("settlement_scope", "The option strip has no external settlement-state interpretation.");
        var inputs = context.Inputs;
        var factors = inputs.Discounts([..CallTerms.Exercises.Select((_, n) => Payment(n))]);
        var heatRate = LatticeDecimal.From(CallTerms.HeatRate.Value);
        var strike = ScaleByMultiplier(CallTerms.Strike.Value, CallTerms.PowerQuote.Multiplier);
        var values = ImmutableArray.CreateBuilder<ScheduleRowValue>(rows.Count);
        for (var n = 0; n < rows.Count; n++)
        {
            scope.Cancellation.ThrowIfCancellationRequested();
            var exercise = CallTerms.Exercises[n]; var mark = selected[exercise.MarkBucket];
            var years = LatticeDecimal.Parse((exercise.ExerciseAt - scope.CalculationAt).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)) / TicksPerYear;
            // The forward premium is rounded once, half-even, to the working scale before energy is applied.
            var premium = KirkSpreadCall.PowerUnitPrice(new(Price(inputs, exercise.Power, CallTerms.PowerQuote),
                Price(inputs, exercise.Fuel, CallTerms.FuelQuote) * heatRate, strike, Volatility(inputs, mark.PowerVolatility),
                Volatility(inputs, mark.FuelVolatility), LatticeDecimal.Parse(mark.Correlation), years, One)).ToExact();
            var amount = ExactMoney.FromMoney(new Money(premium, Currency)).Scale(exercise.EnergyPerUnit);
            if (factors[n] is null || factors[n].Payment != Payment(n))
                throw new MarketDataException("side_payment_factors", "Every exercise needs its exact declared payment factor.");
            values.Add(Value(rows[n], amount, amount.Scale(factors[n].DiscountFactor), exercise.PaymentAt, discount: factors[n]));
        }
        return values.MoveToImmutable();
    }

    private static LatticeDecimal ScaleByMultiplier(ExactDecimal value, ExactDecimal multiplier) =>
        multiplier == UnitMultiplier ? LatticeDecimal.From(value) : LatticeDecimal.From(value) * LatticeDecimal.From(multiplier);

    private static LatticeDecimal Price(PricingInputs inputs, CurveRequest request, QuoteSpecification quote)
    {
        var price = inputs.ExactPrice(request).ToUnitPriceExact();
        if (price.Unit != PriceUnit.FromQuote(quote))
            throw new MarketDataException("heat_rate_call_terms", "A forward price must be in its contractual quote unit.");
        return ScaleByMultiplier(price.Value, quote.Multiplier);
    }
    private static LatticeDecimal Volatility(PricingInputs inputs, VolatilityInput input) =>
        LatticeDecimal.Parse(inputs.Volatility(input.Id).Format(30, MidpointRounding.ToEven));

    private readonly record struct Binary64ExerciseSpec(
        DateTimeOffset ExerciseAt,
        double EnergyPerUnit,
        CurveRequest Power,
        CurveRequest Fuel,
        VolatilityInput PowerVol,
        VolatilityInput FuelVol,
        double Correlation,
        DiscountInput DiscountInput);

    internal Func<PreparedValuationEnvironment, CancellationToken, double> CompileBinary64(
        UnitPricingContract contract,
        PreparedValuationEnvironment baseMarket)
    {
        contract.Time.Require(baseMarket.LifecycleAt, baseMarket.CalculationAt);
        var selected = RequireLive(baseMarket.CalculationAt, baseMarket.IsLifecycleProjection);
        var declaredDeps = contract.Dependencies.ToHashSet();
        if (contract.DiscountInputs.Length != CallTerms.Exercises.Length)
            throw new MarketDataException("side_payment_factors", "Every exercise needs its exact declared payment factor.");

        var powerUnit = PriceUnit.FromQuote(CallTerms.PowerQuote);
        var fuelUnit = PriceUnit.FromQuote(CallTerms.FuelQuote);
        var heatRate = DeterministicBinary64.FromExact(CallTerms.HeatRate.Value);
        var powerMultiplier = DeterministicBinary64.FromExact(powerUnit.Multiplier);
        var fuelMultiplier = DeterministicBinary64.FromExact(fuelUnit.Multiplier);
        var strike = DeterministicBinary64.FromExact(CallTerms.Strike.Value) * powerMultiplier;
        var ticksPerYear = 365.0 * TimeSpan.TicksPerDay;

        var exercises = new Binary64ExerciseSpec[CallTerms.Exercises.Length];
        for (var n = 0; n < exercises.Length; n++)
        {
            var ex = CallTerms.Exercises[n];
            if (!declaredDeps.Contains(ex.Power) || !declaredDeps.Contains(ex.Fuel))
                throw new MarketDataException("risk_dependency", "Heat-rate call exercises require declared power and fuel curve dependencies.");
            var expectedPayment = Payment(n);
            if (contract.DiscountInputs[n].Payment != expectedPayment)
                throw new MarketDataException("side_payment_factors", "Every exercise needs its exact declared payment factor.");
            var mark = selected[ex.MarkBucket];
            var corr = DeterministicBinary64.RequireFinite(
                double.Parse(mark.Correlation, System.Globalization.CultureInfo.InvariantCulture), "HRCO correlation");
            exercises[n] = new(
                ex.ExerciseAt,
                DeterministicBinary64.FromExact(ex.EnergyPerUnit),
                ex.Power,
                ex.Fuel,
                mark.PowerVolatility,
                mark.FuelVolatility,
                corr,
                contract.DiscountInputs[n]);
        }

        return (market, ct) =>
        {
            contract.Time.Require(market.LifecycleAt, market.CalculationAt);
            _ = RequireLive(market.CalculationAt, market.IsLifecycleProjection);
            var rowValues = new double[exercises.Length];
            for (var n = 0; n < exercises.Length; n++)
            {
                ct.ThrowIfCancellationRequested();
                var ex = exercises[n];
                // Match exact-mode ToUnitPriceExact() so non-terminating rational curve values fail consistently with precision_loss.
                var pPrice = market.Price(ex.Power, ct).ToUnitPriceExact();
                var fPrice = market.Price(ex.Fuel, ct).ToUnitPriceExact();
                if (pPrice.Unit != powerUnit || fPrice.Unit != fuelUnit)
                    throw new MarketDataException("heat_rate_call_terms", "A forward price must be in its contractual quote unit.");
                var years = (ex.ExerciseAt - market.CalculationAt).Ticks / ticksPerYear;
                var pVol = DeterministicBinary64.FromRatio(market.Volatility(ex.PowerVol));
                var fVol = DeterministicBinary64.FromRatio(market.Volatility(ex.FuelVol));
                var discount = DeterministicBinary64.FromExact(market.Discount(ex.DiscountInput).DiscountFactor);
                // RequireLive excludes expiry, so only zero volatility on both legs permits nonpositive power.
                var prem = DeterministicBinary64.KirkSpreadCallPrice(
                    DeterministicBinary64.FromExact(pPrice.Value) * powerMultiplier,
                    DeterministicBinary64.FromExact(fPrice.Value) * fuelMultiplier * heatRate,
                    strike,
                    pVol,
                    fVol,
                    ex.Correlation,
                    years,
                    1.0, allowNonPositiveLong: pVol == 0.0 && fVol == 0.0);
                rowValues[n] = DeterministicBinary64.RequireFinite(prem * ex.EnergyPerUnit * discount, "HRCO exercise PV");
            }
            return DeterministicBinary64.CanonicalSum(rowValues);
        };
    }
}

[EconomicDefinition("heat_rate_call_instrument_v1")]
public sealed record HeatRateCallInstrument : SidedInstrument, IBinary64CompilableInstrument
{
    public const string ModelVersion = "heat_rate_call_daily_strip_kirk_side_pv_v1";
    public HeatRateCallSide CallSide => (HeatRateCallSide)Sides[0].Side;
    public HeatRateCallTerms Terms => CallSide.CallTerms;
    public override ReferenceKey Currency => CallSide.Currency;
    public override Quantity UnitQuantity => CallSide.UnitQuantity;
    public override DefinitionIdentity? PricingBindingIdentity => CallSide.PricingBindingIdentity;
    internal override bool SupportsSettlement => false;

    public HeatRateCallInstrument(Guid id, HeatRateCallTerms terms, HeatRateCallMarks? marks)
        : base(id, [new(new HeatRateCallSide(id, terms, marks), ExactDecimal.Parse("1"))]) { }

    public override UnitPricingContract Declare(UnitValuationContext context)
    {
        if (context is null || context.Measure != ValuationMeasure.PresentValue)
            throw new MarketDataException("valuation_measure", "A heat-rate call strip implements present value only.");
        return CallSide.Declare(context, Id);
    }
    public override void ValidateValuationState(IBindingValuationState? state)
    {
        if (state is not null)
            throw new MarketDataException("settlement_scope", "The option strip has no external settlement-state interpretation.");
    }
    internal override UnitPricingContract DeclareScope(UnitValuationContext context, bool lifecycle) => Declare(context);
    internal Func<PreparedValuationEnvironment, CancellationToken, double> CompileBinary64(
        UnitPricingContract contract,
        PreparedValuationEnvironment baseMarket) => CallSide.CompileBinary64(contract, baseMarket);
    Func<PreparedValuationEnvironment, CancellationToken, double> IBinary64CompilableInstrument.CompileBinary64(
        UnitPricingContract contract,
        UnitValuationContext unitContext,
        PreparedValuationEnvironment baseMarket) => CompileBinary64(contract, baseMarket);
}
