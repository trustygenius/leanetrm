using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;

namespace OpenEtrm.MarketData.Gas;

[EconomicDefinition("gas_storage_ratchet_identity_v1")]
public sealed record GasStorageExtrinsicRatchetIdentity(
    [property: IdentityField] Quantity Lower,
    [property: IdentityField] Quantity Upper,
    [property: IdentityField] Quantity MaximumDailyInjection,
    [property: IdentityField] Quantity MaximumDailyWithdrawal);

[EconomicDefinition("gas_storage_entitlement_identity_v1")]
public sealed record GasStorageExtrinsicEntitlementIdentity(
    [property: IdentityField] DefinitionRevision Definitions,
    [property: IdentityField] string Code,
    [property: IdentityField] ReferenceKey Quantity,
    [property: IdentityField] Quantity MinimumInventory,
    [property: IdentityField] Quantity MaximumInventory,
    [property: IdentityField] ImmutableArray<GasStorageExtrinsicRatchetIdentity> Ratchets,
    [property: IdentityField] ExactDecimal InjectionFuel,
    [property: IdentityField] ExactDecimal WithdrawalFuel,
    [property: IdentityField] string RatchetBasis,
    [property: IdentityField] string FlowPolicy,
    [property: IdentityField] string FuelBasis);

[EconomicDefinition("gas_storage_day_identity_v1")]
public sealed record GasStorageExtrinsicDayIdentity(
    [property: IdentityField] DateTimeOffset Start,
    [property: IdentityField] DateTimeOffset End,
    [property: IdentityField] DateOnly OperatingDate,
    [property: IdentityField] int HourBeginning,
    [property: IdentityField] int Minute,
    [property: IdentityField] int Occurrence,
    [property: IdentityField] DateOnly PaymentFrom,
    [property: IdentityField] DateOnly PaymentTo,
    [property: IdentityField] CurveRequest Injection,
    [property: IdentityField] CurveRequest Withdrawal,
    [property: IdentityField] ExactDecimal InjectionAdjustment,
    [property: IdentityField] ExactDecimal WithdrawalAdjustment);

[EconomicDefinition("gas_storage_capacity_period_v1")]
public sealed record GasStorageCapacityPeriod(
    [property: IdentityField] DateOnly PaymentFrom,
    [property: IdentityField] DateOnly PaymentTo,
    [property: IdentityField] DateTimeOffset PaymentAt);

/// <summary>
/// Concrete ValueSide owning the monthly contracted capacity charge of an extrinsic commercial gas storage contract.
/// Declares and evaluates every payment-period discount factor through PricingInputs.Discounts using ValueTimingKind.UtcPaymentDay
/// so Theta clock rolls and parallel rate risk stay 100% consistent with GasStorageExtrinsicSide (Finding #7).
/// </summary>
[EconomicDefinition("gas_storage_capacity_charge_side_v1")]
public sealed record GasStorageCapacityChargeSide : ValueSide
{
    public const string ModelVersion = "gas_storage_capacity_charge_side_pv_v1";
    private static readonly ExactDecimal UnitMultiplier = ExactDecimal.Parse("1");

    [IdentityField] public QuoteSpecification Quote { get; }
    [IdentityField] public PaymentRule Payment { get; }
    [IdentityField] public Quantity MaximumInventory { get; }
    [IdentityField] public UnitPrice MonthlyCapacityCharge { get; }
    [IdentityField] public ImmutableArray<GasStorageCapacityPeriod> Periods { get; }

    internal GasStorageCapacityChargeSide(
        Guid id,
        GasStorageEntitlement entitlement,
        QuoteSpecification quote,
        PaymentRule payment,
        UnitPrice monthlyCapacityCharge,
        ImmutableArray<GasStorageCapacityPeriod> periods)
        : base(
            id,
            (quote ?? throw new MarketDataException("gas_storage_terms", "Supply the contract's quote.")).Currency,
            new Quantity(UnitMultiplier, quote.Quantity),
            ModelVersion,
            BuildTerms(id, quote.Currency, periods))
    {
        if (entitlement is null || payment is null || monthlyCapacityCharge is null || periods.IsDefaultOrEmpty ||
            quote.Quantity != entitlement.Quantity)
            throw new MarketDataException("gas_storage_terms", "Supply the storage contract's entitlement, quote, payment rule, capacity charge and payment periods.");
        var quoteUnit = PriceUnit.FromQuote(quote);
        if (monthlyCapacityCharge.Unit != quoteUnit || monthlyCapacityCharge.Value.CompareTo(default) < 0)
            throw new MarketDataException("gas_storage_terms", "Monthly capacity charge must be nonnegative and in the contract's exact quote unit.");
        Quote = quote;
        Payment = payment;
        MaximumInventory = entitlement.MaximumInventory;
        MonthlyCapacityCharge = monthlyCapacityCharge;
        Periods = periods;
    }

    private static ImmutableArray<ValueSideTerm> BuildTerms(
        Guid id,
        ReferenceKey currency,
        ImmutableArray<GasStorageCapacityPeriod> periods) =>
        periods.IsDefaultOrEmpty
            ? []
            : [.. periods.Select((p, ordinal) => new ValueSideTerm(
                ordinal,
                ComponentKind.Payment,
                null,
                null,
                p.PaymentAt,
                new SidePaymentKey(id, ordinal, p.PaymentAt, currency) { Timing = ValueTimingKind.UtcPaymentDay },
                null))];

    internal SidePaymentKey PeriodPayment(int ordinal) =>
        new(Id, ordinal, Periods[ordinal].PaymentAt, Currency) { Timing = ValueTimingKind.UtcPaymentDay };

    internal ImmutableArray<DiscountInput> DeclareDiscounts(ISideDiscounting provider) =>
        [.. Periods.Select((_, ordinal) => new DiscountInput(PeriodPayment(ordinal), provider))];

    protected override ImmutableArray<ScheduleRowValue> Evaluate(SideValuationContext context, IReadOnlyList<ScheduleRow> rows)
    {
        var keys = Periods.Select((_, ordinal) => PeriodPayment(ordinal)).ToImmutableArray();
        var factors = context.Inputs.Discounts(keys);
        if (factors.IsDefault || factors.Length != Periods.Length)
            throw new MarketDataException("side_payment_factors", "Capacity charge Side requires exact declared payment-period discount factors.");

        var perMonthRaw = MaximumInventory.Amount * MonthlyCapacityCharge.Value;
        var perMonthAmount = Quote.Multiplier == UnitMultiplier ? perMonthRaw : perMonthRaw * Quote.Multiplier;
        var undiscounted = ExactMoney.FromMoney(new Money(perMonthAmount, Currency));

        var values = ImmutableArray.CreateBuilder<ScheduleRowValue>(Periods.Length);
        for (var i = 0; i < Periods.Length; i++)
        {
            var factor = factors[i];
            if (factor is null || factor.Payment != keys[i])
                throw new MarketDataException("side_payment_factors", "Capacity charge Side requires exact declared payment-period discount factors.");
            var pv = undiscounted.Scale(factor.DiscountFactor);
            values.Add(Value(rows[i], undiscounted, pv, Periods[i].PaymentAt, discount: factor));
        }
        return values.MoveToImmutable();
    }
}

/// <summary>
/// Concrete ValueSide owning the stochastic operating optimization of a commercial gas storage contract
/// (injections/withdrawals net of in-kind fuel and commodity charges under opening-band ratchets and terminal bounds).
/// Consumes forwards and curve/surface volatilities exclusively through PricingInputs (D417 / D512 Increment 8 Slice 8B / D576).
/// </summary>
[EconomicDefinition("gas_storage_extrinsic_side_v1")]
public sealed record GasStorageExtrinsicSide : ValueSide
{
    public const string ModelVersion = "gas_storage_extrinsic_side_pv_v1";
    private static readonly ExactDecimal UnitMultiplier = ExactDecimal.Parse("1");
    private static readonly LatticeDecimal One = LatticeDecimal.Parse("1");
    private static readonly LatticeDecimal TicksPerYear = LatticeDecimal.Parse((365L * TimeSpan.TicksPerDay).ToString(CultureInfo.InvariantCulture));

    public GasStorageEntitlement Entitlement { get; }
    public GasStorageState Opening { get; }
    public GasStorageTerminal Terminal { get; }
    [IdentityField] public QuoteSpecification Quote { get; }
    [IdentityField] public PaymentRule Payment { get; }
    public GasStorageCharges Charges { get; }
    public ImmutableArray<GasStorageContractDay> Days { get; }
    [IdentityField] public GasStorageExtrinsicPolicy Policy { get; }
    [IdentityField] public GasStorageExtrinsicEntitlementIdentity EntitlementIdentity => new(
        Entitlement.Definitions, Entitlement.Code, Entitlement.Quantity, Entitlement.MinimumInventory, Entitlement.MaximumInventory,
        [.. Entitlement.Ratchets.Select(r => new GasStorageExtrinsicRatchetIdentity(r.Lower, r.Upper, r.MaximumDailyInjection, r.MaximumDailyWithdrawal))],
        Entitlement.InjectionFuel, Entitlement.WithdrawalFuel, Entitlement.RatchetBasis, Entitlement.FlowPolicy, Entitlement.FuelBasis);
    [IdentityField] public DateTimeOffset OpeningAt => Opening.At;
    [IdentityField] public OpenEtrm.Shared.Numerics.SignedRatio OpeningInventoryRatio => Opening.Inventory.Ratio;
    [IdentityField] public ReferenceKey OpeningInventorySpec => Opening.Inventory.Specification;
    [IdentityField] public Quantity TerminalMinimum => Terminal.MinimumInventory;
    [IdentityField] public Quantity TerminalMaximum => Terminal.MaximumInventory;
    [IdentityField] public UnitPrice InjectionCharge => Charges.Injection;
    [IdentityField] public UnitPrice WithdrawalCharge => Charges.Withdrawal;
    [IdentityField] public UnitPrice MonthlyCapacityCharge => Charges.MonthlyCapacity;
    [IdentityField] public ImmutableArray<GasStorageExtrinsicDayIdentity> DayIdentities => [.. Days.Select(d => new GasStorageExtrinsicDayIdentity(
        d.GasDay.Start, d.GasDay.End, d.GasDay.OperatingDate, d.GasDay.HourBeginning, d.GasDay.Minute, d.GasDay.Occurrence,
        d.PaymentFrom, d.PaymentTo, d.Injection, d.Withdrawal, d.InjectionAdjustment, d.WithdrawalAdjustment))];
    public GasStorageExtrinsicMarks? Marks { get; }
    public override DefinitionIdentity? PricingBindingIdentity => Marks is null ? null : DefinitionIdentity.For(Marks);

    private readonly GasStorageExtrinsicSolvers.InventoryGrid cachedGrid;
    private readonly ImmutableDictionary<(CurveKey Curve, DateOnly Month), VolatilityInput>? vols;
    private readonly ImmutableDictionary<(CurveKey First, CurveKey Second, DateOnly Month), LatticeDecimal>? crossCorrs;
    private readonly ImmutableArray<GasStorageCapacityPeriod> paymentPeriods;
    private readonly ImmutableDictionary<(DateOnly From, DateOnly To), int> periodIndex;

    public override ImmutableArray<CurveRequest> Dependencies =>
        [.. Days.SelectMany(d => new[] { d.Injection, d.Withdrawal }).Distinct()];

    internal ImmutableArray<GasStorageCapacityPeriod> PaymentPeriods => paymentPeriods;

    private static ImmutableArray<ValueSideTerm> SafeBaseTerms(ImmutableArray<GasStorageContractDay> days)
    {
        if (days.IsDefaultOrEmpty || days[0] is null || days[^1] is null || days[0].GasDay is null || days[^1].GasDay is null)
            return [];
        return [new ValueSideTerm(0, ComponentKind.Holding, days[0].GasDay.Start, days[^1].GasDay.End, days[^1].GasDay.End, null, days[0].Withdrawal)];
    }

    internal static ImmutableArray<GasStorageCapacityPeriod> ExtractPaymentPeriods(
        PaymentRule payment,
        ImmutableArray<GasStorageContractDay> days)
    {
        var byFrom = new Dictionary<DateOnly, DateOnly>();
        foreach (var day in days)
        {
            if (day.PaymentFrom >= day.PaymentTo)
                throw new MarketDataException("gas_storage_terms", "Each gas day must carry a valid payment period (paymentFrom < paymentTo).");
            if (byFrom.TryGetValue(day.PaymentFrom, out var existingTo))
            {
                if (existingTo != day.PaymentTo)
                    throw new MarketDataException("gas_storage_terms", "Gas days sharing a payment-period start must share the same payment-period end.");
            }
            else
            {
                byFrom[day.PaymentFrom] = day.PaymentTo;
            }
        }
        return [.. byFrom
            .OrderBy(kv => kv.Key)
            .Select(kv => new GasStorageCapacityPeriod(kv.Key, kv.Value, GasStorageInstrument.PaymentAt(payment, kv.Key, kv.Value)))];
    }

    internal GasStorageExtrinsicSide(
        Guid id,
        GasStorageEntitlement entitlement,
        GasStorageState opening,
        GasStorageTerminal terminal,
        QuoteSpecification quote,
        PaymentRule payment,
        GasStorageCharges charges,
        ImmutableArray<GasStorageContractDay> days,
        GasStorageExtrinsicPolicy policy,
        GasStorageExtrinsicMarks? marks)
        : base(
            id,
            (quote ?? throw new MarketDataException("gas_storage_terms", "Supply the contract's quote.")).Currency,
            new Quantity(UnitMultiplier, quote.Quantity),
            ModelVersion,
            SafeBaseTerms(days))
    {
        if (entitlement is null || opening is null || terminal is null || payment is null || charges is null ||
            charges.Injection is null || charges.Withdrawal is null || charges.MonthlyCapacity is null ||
            policy is null || days.IsDefaultOrEmpty || quote.Quantity != entitlement.Quantity ||
            days.Any(d => d is null || d.GasDay is null || d.Injection == default || d.Withdrawal == default))
            throw new MarketDataException("gas_storage_terms",
                "Supply the storage contract's entitlement, opening state, terminal bounds, quote, charges, payment rule, gas days and explicit stochastic policy.");

        var quoteUnit = PriceUnit.FromQuote(quote);
        if (charges.Injection.Unit != quoteUnit || charges.Withdrawal.Unit != quoteUnit || charges.MonthlyCapacity.Unit != quoteUnit ||
            charges.Injection.Value.CompareTo(default) < 0 || charges.Withdrawal.Value.CompareTo(default) < 0 ||
            charges.MonthlyCapacity.Value.CompareTo(default) < 0)
            throw new MarketDataException("gas_storage_terms",
                "Storage injection, withdrawal and monthly capacity charges must be nonnegative and in the contract's exact quote unit.");

        var zero = new Quantity(default, entitlement.Quantity);
        GasStoragePlans.ValidateEntitlement(entitlement);
        GasStoragePlans.ValidateGrid([.. days.Select(d => new GasStorageDay(d.GasDay, zero, zero))]);
        if (opening.Inventory is null || opening.Inventory.Specification != entitlement.Quantity || opening.At != days[0].GasDay.Start)
            throw GasStoragePlans.Error("gas_storage_opening", "Supply the opening inventory at the first gas day's start in the contract's quantity.");
        GasStoragePlans.RequireCapacity(entitlement, opening.Inventory);
        GasStoragePlans.ValidateTerminal(entitlement, terminal);
        policy.Validate();

        // Validate fuel-compatible inventory step, terminal feasibility, and explicit CSO correlation matrix eagerly at composition time.
        cachedGrid = GasStorageExtrinsicSolvers.BuildInventoryGrid(entitlement, opening, terminal, policy.InventoryStep, days.Length, CancellationToken.None);
        if (policy.Model == GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel)
            GasStorageExtrinsicSolvers.ValidateExplicitCorrelationMatrix(days, policy.RollingIntrinsicCso!);

        paymentPeriods = ExtractPaymentPeriods(payment, days);
        periodIndex = paymentPeriods
            .Select((p, i) => ((p.PaymentFrom, p.PaymentTo), i))
            .ToImmutableDictionary(x => x.Item1, x => x.i);

        Entitlement = entitlement;
        Opening = opening;
        Terminal = terminal;
        Quote = quote;
        Payment = payment;
        Charges = charges;
        Days = days;
        Policy = policy;
        Marks = marks;
        if (marks is not null)
        {
            (vols, crossCorrs) = marks.Require(days);
            if (policy.Model == GasStorageExtrinsicPolicy.OneFactorTrinomialDp &&
                crossCorrs.Values.Any(rho => rho != One))
            {
                throw new MarketDataException("gas_storage_extrinsic_policy",
                    "1-factor trinomial DP cannot represent imperfectly correlated injection and withdrawal curves; select 2-factor LSMC or Rolling Intrinsic + CSO.");
            }
        }
    }

    private SidePaymentKey PeriodPayment(int ordinal) =>
        new(Id, ordinal, paymentPeriods[ordinal].PaymentAt, Currency) { Timing = ValueTimingKind.UtcPaymentDay };

    private (ImmutableDictionary<(CurveKey Curve, DateOnly Month), VolatilityInput> Vols,
        ImmutableDictionary<(CurveKey First, CurveKey Second, DateOnly Month), LatticeDecimal> CrossCorrs)
        RequireLive(DateTimeOffset at, bool lifecycle)
    {
        if (lifecycle)
            throw new MarketDataException("gas_storage_started", "Extrinsic storage has no projected lifecycle valuation.");
        if (Opening.At <= at)
            throw new MarketDataException("gas_storage_started", "A started storage term needs recorded flows and inventory, which this profile does not own.");
        if (vols is null || crossCorrs is null)
            throw new MarketDataException("gas_storage_extrinsic_marks",
                "Extrinsic storage valuation requires monthly curve volatility marks (and cross-curve correlations when curves differ).");
        return (vols, crossCorrs);
    }

    internal UnitPricingContract Declare(UnitValuationContext context, Guid instrument, GasStorageCapacityChargeSide capacitySide)
    {
        var (boundVols, _) = RequireLive(context.CalculationAt, context.IsLifecycleProjection);
        var provider = context.PaymentDiscounting(instrument);
        var distinctVols = boundVols.Values.ToImmutableArray();
        var capacityDiscounts = capacitySide.DeclareDiscounts(provider);
        var discounts = ImmutableArray.CreateBuilder<DiscountInput>(paymentPeriods.Length + capacityDiscounts.Length);
        for (var n = 0; n < paymentPeriods.Length; n++)
            discounts.Add(new DiscountInput(PeriodPayment(n), provider));
        discounts.AddRange(capacityDiscounts);
        return new UnitPricingContract(instrument, GasStorageExtrinsicInstrument.ModelVersion, Dependencies, Entitlement.Quantity, Currency)
        {
            Time = ValuationTimeDependency.Between(context.CalculationAt, Days[0].GasDay.Start),
            DiscountInputs = discounts.MoveToImmutable(),
            Volatility = distinctVols
        };
    }

    internal GasStorageSolverOutput SolveOperating(SideValuationContext context, bool includeDetail)
    {
        var scope = context.UnitEvaluation;
        var (boundVols, boundCorrs) = RequireLive(scope.CalculationAt, scope.IsLifecycleProjection);
        if (context.BindingState is not null)
            throw new MarketDataException("settlement_scope", "Commercial gas storage has no external settlement-state interpretation.");

        var inputs = context.Inputs;
        var factors = inputs.Discounts([.. paymentPeriods.Select((_, n) => PeriodPayment(n))]);
        if (factors.IsDefault || factors.Length != paymentPeriods.Length)
            throw new MarketDataException("side_payment_factors", "Extrinsic storage requires exact declared payment-period discount factors.");

        var quoteUnit = PriceUnit.FromQuote(Quote);
        var mult = Quote.Multiplier;
        var resolved = ImmutableArray.CreateBuilder<GasStorageResolvedDayInputs>(Days.Length);

        for (var i = 0; i < Days.Length; i++)
        {
            scope.Cancellation.ThrowIfCancellationRequested();
            var day = Days[i];
            var month = new DateOnly(day.GasDay.OperatingDate.Year, day.GasDay.OperatingDate.Month, 1);
            var years = LatticeDecimal.Parse((day.GasDay.Start - scope.CalculationAt).Ticks.ToString(CultureInfo.InvariantCulture)) / TicksPerYear;

            var injPx = inputs.ExactPrice(day.Injection).ToUnitPriceExact();
            var wdrPx = inputs.ExactPrice(day.Withdrawal).ToUnitPriceExact();
            if (injPx.Unit != quoteUnit || wdrPx.Unit != quoteUnit)
                throw new MarketDataException("gas_storage_terms", "Forward prices must be in the storage contract's exact quote unit.");

            var injMarket = Scale(injPx.Value, mult);
            var wdrMarket = Scale(wdrPx.Value, mult);
            // Fixed injection cost = (injection adjustment + injection charge) * mult.
            // Fixed withdrawal cost = (withdrawal charge - withdrawal adjustment) * mult (so net withdrawal = F_wdr - fixed = (F + adj - chg)*mult).
            var injFixed = Scale(day.InjectionAdjustment + Charges.Injection.Value, mult);
            var wdrFixed = Scale(Charges.Withdrawal.Value - day.WithdrawalAdjustment, mult);

            var injVolInput = boundVols[(day.Injection.Curve, month)];
            var wdrVolInput = boundVols[(day.Withdrawal.Curve, month)];
            var injVol = LatticeDecimal.Parse(inputs.Volatility(injVolInput.Id).Format(30, MidpointRounding.ToEven));
            var wdrVol = injVolInput.Id == wdrVolInput.Id
                ? injVol
                : LatticeDecimal.Parse(inputs.Volatility(wdrVolInput.Id).Format(30, MidpointRounding.ToEven));

            var crossRho = One;
            if (day.Injection.Curve != day.Withdrawal.Curve)
            {
                var (first, second) = GasStorageExtrinsicMarks.CanonicalPair(day.Injection.Curve, day.Withdrawal.Curve);
                crossRho = boundCorrs[(first, second, month)];
            }

            var pIdx = periodIndex[(day.PaymentFrom, day.PaymentTo)];
            var factor = factors[pIdx];
            if (factor is null || factor.Payment != PeriodPayment(pIdx))
                throw new MarketDataException("side_payment_factors", "Extrinsic storage requires exact payment-period discount factors.");
            var df = LatticeDecimal.From(factor.DiscountFactor);

            resolved.Add(new GasStorageResolvedDayInputs(
                day, month, years, injMarket, wdrMarket, injFixed, wdrFixed, injVol, wdrVol, crossRho, df));
        }

        return GasStorageExtrinsicSolvers.Solve(
            Entitlement, Opening, Terminal, cachedGrid, Policy, resolved.MoveToImmutable(),
            scope.CalculationAt, includeDetail, scope.Cancellation);
    }

    protected override ImmutableArray<ScheduleRowValue> Evaluate(SideValuationContext context, IReadOnlyList<ScheduleRow> rows)
    {
        var output = SolveOperating(context, includeDetail: false);
        var amount = ExactMoney.FromMoney(new Money(output.OperatingPresentValue, Currency));
        return [Value(rows[0], amount, amount, Days[^1].GasDay.End)];
    }

    private static ExactDecimal Scale(ExactDecimal value, ExactDecimal multiplier) =>
        multiplier == UnitMultiplier ? value : value * multiplier;
}

/// <summary>
/// Held commercial gas storage contract valued under an explicit versioned stochastic extrinsic model
/// (D512 Increment 8 Slice 8B / D576). Composes two concrete ValueSides (D417):
/// - Side 0 (+1): GasStorageExtrinsicSide (stochastic operating optimization over ratchets, fuel, and terminal bounds)
/// - Side 1 (-1): GasStorageCapacityChargeSide (monthly contracted capacity charge discounted identically via PricingInputs.Discounts)
/// </summary>
[EconomicDefinition("gas_storage_extrinsic_instrument_v1")]
public sealed record GasStorageExtrinsicInstrument : SidedInstrument
{
    public const string ModelVersion = "gas_storage_extrinsic_pv_v1";

    public GasStorageExtrinsicSide ExtrinsicSide => (GasStorageExtrinsicSide)Sides[0].Side;
    public GasStorageCapacityChargeSide CapacityChargeSide => (GasStorageCapacityChargeSide)Sides[1].Side;
    public GasStorageExtrinsicPolicy Policy => ExtrinsicSide.Policy;
    [IdentityField] public override ReferenceKey Currency => ExtrinsicSide.Currency;
    [IdentityField] public override Quantity UnitQuantity => ExtrinsicSide.UnitQuantity;
    public override DefinitionIdentity? PricingBindingIdentity => ExtrinsicSide.PricingBindingIdentity;
    public override bool SupportsQuantityScaling => false;
    public override bool SupportsFixedUnitBinding => true;
    internal override bool SupportsSettlement => false;

    private GasStorageExtrinsicInstrument(Guid id, ImmutableArray<SideMembership> sides)
        : base(id, sides) { }

    public static GasStorageExtrinsicInstrument Compose(
        Guid id,
        GasStorageEntitlement entitlement,
        GasStorageState opening,
        GasStorageTerminal terminal,
        QuoteSpecification quote,
        PaymentRule payment,
        GasStorageCharges charges,
        ImmutableArray<GasStorageContractDay> days,
        GasStorageExtrinsicPolicy policy,
        GasStorageExtrinsicMarks? marks,
        ImmutableArray<GasStorageContractDay>? capacityDays = null)
    {
        if (quote is null || charges is null || payment is null || entitlement is null || policy is null || days.IsDefaultOrEmpty)
            throw new MarketDataException("gas_storage_terms",
                "Supply the storage contract's entitlement, quote, charges, payment rule, gas days and explicit stochastic policy.");

        var extrinsicSide = new GasStorageExtrinsicSide(
            OperationIdentity.For("gas_storage_extrinsic_side_v1", id, 0),
            entitlement, opening, terminal, quote, payment, charges, days, policy, marks);
        var capacityPeriods = capacityDays is { IsDefaultOrEmpty: false } cd
            ? GasStorageExtrinsicSide.ExtractPaymentPeriods(payment, cd)
            : extrinsicSide.PaymentPeriods;
        var capacitySide = new GasStorageCapacityChargeSide(
            OperationIdentity.For("gas_storage_extrinsic_side_v1", id, 1),
            entitlement, quote, payment, charges.MonthlyCapacity, capacityPeriods);

        var one = ExactDecimal.Parse("1");
        var minus = ExactDecimal.Parse("-1");
        return new GasStorageExtrinsicInstrument(id, [new(extrinsicSide, one), new(capacitySide, minus)]);
    }

    public override UnitPricingContract Declare(UnitValuationContext context)
    {
        if (context is null || context.Measure != ValuationMeasure.PresentValue)
            throw new MarketDataException("valuation_measure", "Extrinsic gas storage implements present value only.");
        return ExtrinsicSide.Declare(context, Id, CapacityChargeSide);
    }

    internal override UnitPricingContract DeclareScope(UnitValuationContext context, bool lifecycle)
    {
        if (lifecycle)
            throw new MarketDataException("gas_storage_started", "Extrinsic storage has no projected lifecycle valuation.");
        return Declare(context);
    }

    public override void ValidateBinding(Quantity quantity, OpenEtrm.MarketData.Power.DeliveryCoverage? coverage)
    {
        if (quantity != UnitQuantity)
            throw new MarketDataException("gas_storage_quantity", "A storage contract is one exclusive right, bound exactly once.");
        base.ValidateBinding(quantity, coverage);
    }

    public override void ValidateValuationState(IBindingValuationState? state)
    {
        if (state is not null)
            throw new MarketDataException("settlement_scope", "Commercial gas storage has no external settlement-state interpretation.");
    }

    protected internal override void RequireBeforeValuation(SideValuationContext context)
    {
        if (context is null)
            throw new MarketDataException("gas_storage_market_context", "Supply a valid side valuation context.");
        if (ExtrinsicSide.Opening.At <= context.Snapshot.ValuationAt ||
            ExtrinsicSide.Opening.At <= context.UnitEvaluation.CalculationAt)
            throw new MarketDataException("gas_storage_started", "A started storage term needs recorded flows and inventory, which this profile does not own.");
    }

    /// <summary>
    /// Evaluates the full intrinsic/extrinsic/capacity breakdown, expected daily inventory/flow path,
    /// CSO replicating basket (when applicable), and work counters directly from a built curve market.
    /// </summary>
    public GasStorageExtrinsicValuationDetail EvaluateDetail(
        CurveBuild build,
        ISideDiscounting discounting,
        CancellationToken ct = default)
    {
        if (build is null)
            throw new MarketDataException("gas_storage_market_context", "Supply the built market and explicit discounting provider.");
        return EvaluateDetail(build.Connected, build.PricingBindings, build, discounting, ct);
    }

    public GasStorageExtrinsicValuationDetail EvaluateDetail(
        ConnectedValuation valuation,
        ImmutableDictionary<CurveRequest, CurvePointKey> bindings,
        CurveBuild authority,
        ISideDiscounting discounting,
        CancellationToken ct = default)
    {
        if (valuation is null || bindings is null || authority is null || discounting is null)
            throw new MarketDataException("gas_storage_market_context", "Supply the connected market, pricing bindings, authority and explicit discounting provider.");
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

    /// <summary>
    /// Evaluates the full intrinsic/extrinsic/capacity breakdown, expected daily inventory/flow path,
    /// CSO replicating basket (when applicable), and work counters using the exact same Sides as PV(context).
    /// </summary>
    public GasStorageExtrinsicValuationDetail EvaluateDetail(SideValuationContext context)
    {
        if (context is null)
            throw new MarketDataException("gas_storage_market_context", "Supply a valid side valuation context.");
        RequireBeforeValuation(context);
        var operating = ExtrinsicSide.SolveOperating(context, includeDetail: true);
        var capacityVal = CapacityChargeSide.PV(context).PresentValue; // positive cost before -1 membership sign
        var capacitySigned = capacityVal.Scale(ExactDecimal.Parse("-1"));
        var opPv = ExactMoney.FromMoney(new Money(operating.OperatingPresentValue, Currency));
        var intrOpPv = ExactMoney.FromMoney(new Money(operating.IntrinsicOperatingPresentValue, Currency));
        var totalPv = opPv.Add(capacitySigned);
        var intrPv = intrOpPv.Add(capacitySigned);
        var extrinsic = totalPv.Subtract(intrPv);

        return new GasStorageExtrinsicValuationDetail(
            Policy.Model,
            totalPv,
            intrPv,
            extrinsic,
            capacitySigned,
            opPv,
            intrOpPv,
            operating.ExpectedDays,
            operating.CsoBasket,
            operating.Work);
    }
}
