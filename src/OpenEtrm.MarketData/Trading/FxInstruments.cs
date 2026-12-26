using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Trading;

public static class FxValuationPolicy
{
    /// <summary>
    /// Discounts each currency leg in its own currency discount curve and translates the
    /// non-valuation currency leg PV into <c>ValuationCurrency</c> at spot FX:
    ///   PV_quote = N_base * (S_0 * DF_base(T) - K * DF_quote(T)).
    /// </summary>
    public const string TwoCurveSpotPv = "fx_two_curve_spot_pv_v1";

    /// <summary>
    /// Values each non-valuation leg at the observed forward FX rate F(T) for its value date
    /// and discounts in <c>ValuationCurrency</c>:
    ///   PV_quote = N_base * (F(T) - K) * DF_quote(T).
    /// </summary>
    public const string ObservedForwardPv = "fx_observed_forward_pv_v1";

    public static void Validate(string? policy)
    {
        if (policy is not (TwoCurveSpotPv or ObservedForwardPv))
            throw new MarketDataException("fx_valuation_policy",
                "Select an explicit FX valuation policy ('fx_two_curve_spot_pv_v1' or 'fx_observed_forward_pv_v1').");
    }
}

internal static class FxInstrumentHelpers
{
    internal static void ValidatePairAndValuation(
        ReferenceKey baseCurrency,
        ReferenceKey quoteCurrency,
        ReferenceKey valuationCurrency,
        string valuationPolicy)
    {
        Money.RequireKey(baseCurrency);
        Money.RequireKey(quoteCurrency);
        Money.RequireKey(valuationCurrency);
        FxValuationPolicy.Validate(valuationPolicy);
        if (baseCurrency.Revision != quoteCurrency.Revision || baseCurrency.Revision != valuationCurrency.Revision)
            throw new MarketDataException("fx_instrument_definition", "FX instrument currencies must share one exact reference revision.");
        if (baseCurrency == quoteCurrency || string.Equals(baseCurrency.Code, quoteCurrency.Code, StringComparison.OrdinalIgnoreCase))
            throw new MarketDataException("fx_instrument_definition", "An FX instrument requires two distinct currencies.");
        if (valuationCurrency != baseCurrency && valuationCurrency != quoteCurrency)
            throw new MarketDataException("fx_instrument_definition", "FX valuation currency must be either the base currency or the quote currency.");
    }

    internal static ExactRatio PositiveRateRatio(ExactDecimal rate, string message)
    {
        if (rate.CompareTo(default) <= 0)
            throw new MarketDataException("fx_instrument_definition", message);
        return new(rate.ScaledValue, ExactDecimal.WorkingScale);
    }

    internal static FxRateInput BuildFxInput(
        FxValuationBinding binding,
        ReferenceKey fromCurrency,
        ReferenceKey toCurrency,
        string valuationPolicy,
        DateOnly valueDate)
    {
        var legs = binding.RequirePath(fromCurrency, toCurrency);
        var kind = valuationPolicy == FxValuationPolicy.TwoCurveSpotPv ? FxRateKind.Spot : FxRateKind.Forward;
        var input = new FxRateInput(
            binding.Table.TableId,
            binding.Table.Revision,
            binding.Table.Code,
            fromCurrency,
            toCurrency,
            kind,
            kind == FxRateKind.Forward ? valueDate : null,
            legs);
        input.Validate();
        return input;
    }

    internal static (ExactMoney ValuationAmount, SignedRatio? FxFactor) TranslateLeg(
        SideContribution native,
        ReferenceKey valuationCurrency,
        string valuationPolicy,
        bool discounting,
        SideValuationContext context,
        FxRateInput fxInput,
        SidePaymentKey valuationCurrencyPaymentKey)
    {
        if (native.Contribution.Currency == valuationCurrency)
            return (native.Contribution, null);
        var fxRate = context.Inputs.FxRate(fxInput);
        var translated = FxReportingNumerics.Multiply(native.Contribution.Ratio, fxRate);
        if (valuationPolicy == FxValuationPolicy.ObservedForwardPv && discounting)
        {
            var factors = context.Inputs.Discounts([valuationCurrencyPaymentKey]);
            if (factors.IsDefault || factors.Length != 1 || factors[0] is null || factors[0].Payment != valuationCurrencyPaymentKey)
                throw new MarketDataException("fx_discount_missing", "Observed-forward FX valuation requires the valuation currency discount factor.");
            var df = new SignedRatio(factors[0].DiscountFactor.ScaledValue, ExactDecimal.WorkingScale);
            translated = FxReportingNumerics.Multiply(translated, df);
        }
        return (ExactMoney.FromRatio(translated, valuationCurrency), fxRate);
    }
}

/// <summary>
/// Scalable cross-currency FX Forward instrument composed of two independent
/// <see cref="CurrencyCashSide"/> memberships:
///   Slot 0: +1 BaseCurrency on ValueDate
///   Slot 1: -ForwardRate QuoteCurrency on ValueDate
/// Signed trade quantity in BaseCurrency (+Buy Base / Sell Quote; -Sell Base / Buy Quote).
/// </summary>
[EconomicDefinition("fx_forward_instrument_v1")]
public sealed record FxForwardInstrument : SidedInstrument
{
    public const string ModelVersion = "fx_forward_unit_pv_v1";

    [IdentityField] public ReferenceKey BaseCurrency { get; }
    [IdentityField] public ReferenceKey QuoteCurrency { get; }
    [IdentityField] public ReferenceKey ValuationCurrency { get; }
    [IdentityField] public string ValuationPolicy { get; }
    [IdentityField] public DateOnly ValueDate { get; }
    [IdentityField] public ExactDecimal ForwardRate { get; }
    [IdentityField] public bool Discounting { get; }

    public override ReferenceKey Currency => ValuationCurrency;
    public override Quantity UnitQuantity => new(ExactDecimal.Parse("1"), BaseCurrency);
    public override bool SupportsQuantityScaling => true;
    internal override bool SupportsSettlement => false;
    protected internal override bool AllowsCrossCurrencySides => true;

    public CurrencyCashSide BaseSide => (CurrencyCashSide)Sides[0].Side;
    public CurrencyCashSide QuoteSide => (CurrencyCashSide)Sides[1].Side;
    private CurrencyCashSide ValuationSide => ValuationCurrency == BaseCurrency ? BaseSide : QuoteSide;
    private ReferenceKey NonValuationCurrency => ValuationCurrency == BaseCurrency ? QuoteCurrency : BaseCurrency;

    public FxForwardInstrument(
        Guid id,
        ReferenceKey baseCurrency,
        ReferenceKey quoteCurrency,
        ReferenceKey valuationCurrency,
        string valuationPolicy,
        DateOnly valueDate,
        ExactDecimal forwardRate,
        bool discounting)
        : base(id, BuildSides(baseCurrency, quoteCurrency, valuationCurrency, valuationPolicy, valueDate, forwardRate, discounting))
    {
        FxInstrumentHelpers.ValidatePairAndValuation(baseCurrency, quoteCurrency, valuationCurrency, valuationPolicy);
        if (valueDate.Year is < 1901 or > 2199)
            throw new MarketDataException("fx_instrument_definition", "An FX forward requires a valid contractual value date.");
        _ = FxInstrumentHelpers.PositiveRateRatio(forwardRate, "An FX forward requires a strictly positive contractual forward rate.");
        BaseCurrency = baseCurrency;
        QuoteCurrency = quoteCurrency;
        ValuationCurrency = valuationCurrency;
        ValuationPolicy = valuationPolicy;
        ValueDate = valueDate;
        ForwardRate = forwardRate;
        Discounting = discounting;
    }

    public static Guid CanonicalId(
        Guid catalogId,
        ReferenceKey baseCurrency,
        ReferenceKey quoteCurrency,
        ReferenceKey valuationCurrency,
        string valuationPolicy,
        DateOnly valueDate,
        ExactDecimal forwardRate,
        bool discounting)
    {
        if (catalogId == Guid.Empty)
            throw new MarketDataException("fx_instrument_definition", "An FX forward requires an exact catalog identity.");
        FxInstrumentHelpers.ValidatePairAndValuation(baseCurrency, quoteCurrency, valuationCurrency, valuationPolicy);
        var rateRatio = FxInstrumentHelpers.PositiveRateRatio(forwardRate, "An FX forward requires a strictly positive contractual forward rate.");
        return ContractIdentity.FromCanonical(
            $"fx_forward_instrument_v1:{catalogId:D}:{baseCurrency.Revision.CatalogId:D}:{baseCurrency.Revision.RevisionId:D}:{baseCurrency.Code}:{quoteCurrency.Code}:{valuationCurrency.Code}:{valuationPolicy}:{valueDate:yyyy-MM-dd}:{rateRatio.Numerator.ToString(CultureInfo.InvariantCulture)}/{rateRatio.Denominator.ToString(CultureInfo.InvariantCulture)}:{(discounting ? "disc" : "undisc")}");
    }

    private static ImmutableArray<SideMembership> BuildSides(
        ReferenceKey baseCurrency,
        ReferenceKey quoteCurrency,
        ReferenceKey valuationCurrency,
        string valuationPolicy,
        DateOnly valueDate,
        ExactDecimal forwardRate,
        bool discounting)
    {
        FxInstrumentHelpers.ValidatePairAndValuation(baseCurrency, quoteCurrency, valuationCurrency, valuationPolicy);
        var rateRatio = FxInstrumentHelpers.PositiveRateRatio(forwardRate, "An FX forward requires a strictly positive contractual forward rate.");
        var baseNativeDisc = discounting && (valuationPolicy == FxValuationPolicy.TwoCurveSpotPv || valuationCurrency == baseCurrency);
        var quoteNativeDisc = discounting && (valuationPolicy == FxValuationPolicy.TwoCurveSpotPv || valuationCurrency == quoteCurrency);
        var baseSide = new CurrencyCashSide(baseCurrency, valueDate, baseNativeDisc);
        var quoteSide = new CurrencyCashSide(quoteCurrency, valueDate, quoteNativeDisc);
        return
        [
            new(baseSide, ExactDecimal.Parse("1")),
            new(quoteSide, ExactDecimal.Parse("-1"), rateRatio)
        ];
    }

    public override void ValidateBinding(Quantity quantity, DeliveryCoverage? coverage)
    {
        base.ValidateBinding(quantity, coverage);
        if (quantity.Specification != BaseCurrency || quantity.Amount == default)
            throw new MarketDataException("fx_trade_quantity", "Hold an FX forward as a nonzero signed quantity of its base currency.");
    }

    public override UnitPricingContract Declare(UnitValuationContext context)
    {
        BaseSide.RequireUndue(context.CalculationAt);
        var fxBinding = context.FxValuation(Id);
        var fxInput = FxInstrumentHelpers.BuildFxInput(fxBinding, NonValuationCurrency, ValuationCurrency, ValuationPolicy, ValueDate);
        var discounts = ImmutableArray.CreateBuilder<DiscountInput>();
        if (Discounting)
        {
            var provider = context.PaymentDiscounting(Id);
            if (BaseSide.NativeDiscounted) discounts.Add(new(BaseSide.Payment, provider));
            if (QuoteSide.NativeDiscounted) discounts.Add(new(QuoteSide.Payment, provider));
        }
        return new(Id, $"{ModelVersion}/{ValuationPolicy}", [], UnitQuantity.Specification, Currency)
        {
            ValueBasis = Discounting ? ValuationValueBasis.CurrentPresentValue : ValuationValueBasis.Unqualified,
            Time = ValuationTimeDependency.Between(context.CalculationAt, PaymentDatePolicy.OverdueBoundary(BaseSide.PaymentAt)),
            DiscountInputs = discounts.ToImmutable(),
            FxInputs = [fxInput]
        };
    }

    protected internal override (ExactMoney ValuationAmount, SignedRatio? FxFactor) TranslateContribution(
        int slot, SideContribution native, SideValuationContext context)
    {
        if (native.Contribution.Currency == ValuationCurrency)
            return (native.Contribution, null);
        var fxInput = context.Inputs.FxInputs.Single(f => f.FromCurrency == NonValuationCurrency && f.ToCurrency == ValuationCurrency);
        return FxInstrumentHelpers.TranslateLeg(native, ValuationCurrency, ValuationPolicy, Discounting, context, fxInput, ValuationSide.Payment);
    }

    public override ExactMoney Value(UnitValuationContext context)
    {
        if (context.Measure != ValuationMeasure.PresentValue)
            throw new MarketDataException("valuation_measure", "FX forward implements present value only.");
        var sideContext = context.SideContext();
        var result = PV(sideContext);
        context.RecordEntries(result);
        return result.PresentValue;
    }
}

/// <summary>
/// Scalable cross-currency FX Swap instrument composed of four independent
/// <see cref="CurrencyCashSide"/> memberships (Near exchange + opposite Far exchange):
///   Slot 0: +1 BaseCurrency on NearValueDate
///   Slot 1: -NearRate QuoteCurrency on NearValueDate
///   Slot 2: -FarBaseRatio BaseCurrency on FarValueDate
///   Slot 3: +(FarBaseRatio * FarRate) QuoteCurrency on FarValueDate
/// Signed trade quantity in BaseCurrency (+Buy/Sell Near, Sell/Buy Far; -Sell/Buy Near, Buy/Sell Far).
/// </summary>
[EconomicDefinition("fx_swap_instrument_v1")]
public sealed record FxSwapInstrument : SidedInstrument
{
    public const string ModelVersion = "fx_swap_unit_pv_v1";

    [IdentityField] public ReferenceKey BaseCurrency { get; }
    [IdentityField] public ReferenceKey QuoteCurrency { get; }
    [IdentityField] public ReferenceKey ValuationCurrency { get; }
    [IdentityField] public string ValuationPolicy { get; }
    [IdentityField] public DateOnly NearValueDate { get; }
    [IdentityField] public ExactDecimal NearRate { get; }
    [IdentityField] public DateOnly FarValueDate { get; }
    [IdentityField] public ExactDecimal FarRate { get; }
    [IdentityField] public ExactRatio FarBaseRatio { get; }
    [IdentityField] public bool Discounting { get; }

    public override ReferenceKey Currency => ValuationCurrency;
    public override Quantity UnitQuantity => new(ExactDecimal.Parse("1"), BaseCurrency);
    public override bool SupportsQuantityScaling => true;
    internal override bool SupportsSettlement => false;
    protected internal override bool AllowsCrossCurrencySides => true;

    public CurrencyCashSide NearBaseSide => (CurrencyCashSide)Sides[0].Side;
    public CurrencyCashSide NearQuoteSide => (CurrencyCashSide)Sides[1].Side;
    public CurrencyCashSide FarBaseSide => (CurrencyCashSide)Sides[2].Side;
    public CurrencyCashSide FarQuoteSide => (CurrencyCashSide)Sides[3].Side;
    private CurrencyCashSide NearValuationSide => ValuationCurrency == BaseCurrency ? NearBaseSide : NearQuoteSide;
    private CurrencyCashSide FarValuationSide => ValuationCurrency == BaseCurrency ? FarBaseSide : FarQuoteSide;
    private ReferenceKey NonValuationCurrency => ValuationCurrency == BaseCurrency ? QuoteCurrency : BaseCurrency;

    public FxSwapInstrument(
        Guid id,
        ReferenceKey baseCurrency,
        ReferenceKey quoteCurrency,
        ReferenceKey valuationCurrency,
        string valuationPolicy,
        DateOnly nearValueDate,
        ExactDecimal nearRate,
        DateOnly farValueDate,
        ExactDecimal farRate,
        ExactRatio farBaseRatio,
        bool discounting)
        : base(id, BuildSides(baseCurrency, quoteCurrency, valuationCurrency, valuationPolicy, nearValueDate, nearRate, farValueDate, farRate, farBaseRatio, discounting))
    {
        FxInstrumentHelpers.ValidatePairAndValuation(baseCurrency, quoteCurrency, valuationCurrency, valuationPolicy);
        ValidateSwapDatesAndRates(nearValueDate, nearRate, farValueDate, farRate, farBaseRatio);
        BaseCurrency = baseCurrency;
        QuoteCurrency = quoteCurrency;
        ValuationCurrency = valuationCurrency;
        ValuationPolicy = valuationPolicy;
        NearValueDate = nearValueDate;
        NearRate = nearRate;
        FarValueDate = farValueDate;
        FarRate = farRate;
        FarBaseRatio = farBaseRatio;
        Discounting = discounting;
    }

    public static Guid CanonicalId(
        Guid catalogId,
        ReferenceKey baseCurrency,
        ReferenceKey quoteCurrency,
        ReferenceKey valuationCurrency,
        string valuationPolicy,
        DateOnly nearValueDate,
        ExactDecimal nearRate,
        DateOnly farValueDate,
        ExactDecimal farRate,
        ExactRatio farBaseRatio,
        bool discounting)
    {
        if (catalogId == Guid.Empty)
            throw new MarketDataException("fx_instrument_definition", "An FX swap requires an exact catalog identity.");
        FxInstrumentHelpers.ValidatePairAndValuation(baseCurrency, quoteCurrency, valuationCurrency, valuationPolicy);
        ValidateSwapDatesAndRates(nearValueDate, nearRate, farValueDate, farRate, farBaseRatio);
        var nearRatio = FxInstrumentHelpers.PositiveRateRatio(nearRate, "An FX swap requires a strictly positive near rate.");
        var farRatio = FxInstrumentHelpers.PositiveRateRatio(farRate, "An FX swap requires a strictly positive far rate.");
        return ContractIdentity.FromCanonical(
            $"fx_swap_instrument_v1:{catalogId:D}:{baseCurrency.Revision.CatalogId:D}:{baseCurrency.Revision.RevisionId:D}:{baseCurrency.Code}:{quoteCurrency.Code}:{valuationCurrency.Code}:{valuationPolicy}:{nearValueDate:yyyy-MM-dd}:{nearRatio.Numerator.ToString(CultureInfo.InvariantCulture)}/{nearRatio.Denominator.ToString(CultureInfo.InvariantCulture)}:{farValueDate:yyyy-MM-dd}:{farRatio.Numerator.ToString(CultureInfo.InvariantCulture)}/{farRatio.Denominator.ToString(CultureInfo.InvariantCulture)}:{farBaseRatio.Numerator.ToString(CultureInfo.InvariantCulture)}/{farBaseRatio.Denominator.ToString(CultureInfo.InvariantCulture)}:{(discounting ? "disc" : "undisc")}");
    }

    private static void ValidateSwapDatesAndRates(
        DateOnly nearValueDate, ExactDecimal nearRate, DateOnly farValueDate, ExactDecimal farRate, ExactRatio farBaseRatio)
    {
        if (nearValueDate.Year is < 1901 or > 2199 || farValueDate.Year is < 1901 or > 2199 || nearValueDate >= farValueDate)
            throw new MarketDataException("fx_instrument_definition", "An FX swap requires nearValueDate strictly earlier than farValueDate.");
        _ = FxInstrumentHelpers.PositiveRateRatio(nearRate, "An FX swap requires a strictly positive near rate.");
        _ = FxInstrumentHelpers.PositiveRateRatio(farRate, "An FX swap requires a strictly positive far rate.");
        if (farBaseRatio is null || farBaseRatio.Numerator <= 0 || farBaseRatio.Denominator <= 0)
            throw new MarketDataException("fx_instrument_definition", "An FX swap requires a strictly positive far-to-near base notional ratio.");
    }

    private static ImmutableArray<SideMembership> BuildSides(
        ReferenceKey baseCurrency,
        ReferenceKey quoteCurrency,
        ReferenceKey valuationCurrency,
        string valuationPolicy,
        DateOnly nearValueDate,
        ExactDecimal nearRate,
        DateOnly farValueDate,
        ExactDecimal farRate,
        ExactRatio farBaseRatio,
        bool discounting)
    {
        FxInstrumentHelpers.ValidatePairAndValuation(baseCurrency, quoteCurrency, valuationCurrency, valuationPolicy);
        ValidateSwapDatesAndRates(nearValueDate, nearRate, farValueDate, farRate, farBaseRatio);
        var nearQuoteRatio = FxInstrumentHelpers.PositiveRateRatio(nearRate, "An FX swap requires a strictly positive near rate.");
        var farQuoteRatio = farBaseRatio.Times(FxInstrumentHelpers.PositiveRateRatio(farRate, "An FX swap requires a strictly positive far rate."));
        var baseNativeDisc = discounting && (valuationPolicy == FxValuationPolicy.TwoCurveSpotPv || valuationCurrency == baseCurrency);
        var quoteNativeDisc = discounting && (valuationPolicy == FxValuationPolicy.TwoCurveSpotPv || valuationCurrency == quoteCurrency);
        var nearBase = new CurrencyCashSide(baseCurrency, nearValueDate, baseNativeDisc);
        var nearQuote = new CurrencyCashSide(quoteCurrency, nearValueDate, quoteNativeDisc);
        var farBase = new CurrencyCashSide(baseCurrency, farValueDate, baseNativeDisc);
        var farQuote = new CurrencyCashSide(quoteCurrency, farValueDate, quoteNativeDisc);
        return
        [
            new(nearBase, ExactDecimal.Parse("1")),
            new(nearQuote, ExactDecimal.Parse("-1"), nearQuoteRatio),
            new(farBase, ExactDecimal.Parse("-1"), farBaseRatio),
            new(farQuote, ExactDecimal.Parse("1"), farQuoteRatio)
        ];
    }

    public override void ValidateBinding(Quantity quantity, DeliveryCoverage? coverage)
    {
        base.ValidateBinding(quantity, coverage);
        if (quantity.Specification != BaseCurrency || quantity.Amount == default)
            throw new MarketDataException("fx_trade_quantity", "Hold an FX swap as a nonzero signed quantity of its near base currency.");
    }

    public override UnitPricingContract Declare(UnitValuationContext context)
    {
        NearBaseSide.RequireUndue(context.CalculationAt);
        FarBaseSide.RequireUndue(context.CalculationAt);
        var fxBinding = context.FxValuation(Id);
        ImmutableArray<FxRateInput> fxInputs = ValuationPolicy == FxValuationPolicy.TwoCurveSpotPv
            ? [FxInstrumentHelpers.BuildFxInput(fxBinding, NonValuationCurrency, ValuationCurrency, ValuationPolicy, NearValueDate)]
            : [
                FxInstrumentHelpers.BuildFxInput(fxBinding, NonValuationCurrency, ValuationCurrency, ValuationPolicy, NearValueDate),
                FxInstrumentHelpers.BuildFxInput(fxBinding, NonValuationCurrency, ValuationCurrency, ValuationPolicy, FarValueDate)
              ];
        var discounts = ImmutableArray.CreateBuilder<DiscountInput>();
        if (Discounting)
        {
            var provider = context.PaymentDiscounting(Id);
            if (NearBaseSide.NativeDiscounted) discounts.Add(new(NearBaseSide.Payment, provider));
            if (NearQuoteSide.NativeDiscounted) discounts.Add(new(NearQuoteSide.Payment, provider));
            if (FarBaseSide.NativeDiscounted) discounts.Add(new(FarBaseSide.Payment, provider));
            if (FarQuoteSide.NativeDiscounted) discounts.Add(new(FarQuoteSide.Payment, provider));
        }
        return new(Id, $"{ModelVersion}/{ValuationPolicy}", [], UnitQuantity.Specification, Currency)
        {
            ValueBasis = Discounting ? ValuationValueBasis.CurrentPresentValue : ValuationValueBasis.Unqualified,
            Time = ValuationTimeDependency.Between(context.CalculationAt, PaymentDatePolicy.OverdueBoundary(NearBaseSide.PaymentAt)),
            DiscountInputs = discounts.ToImmutable(),
            FxInputs = fxInputs
        };
    }

    protected internal override (ExactMoney ValuationAmount, SignedRatio? FxFactor) TranslateContribution(
        int slot, SideContribution native, SideValuationContext context)
    {
        if (native.Contribution.Currency == ValuationCurrency)
            return (native.Contribution, null);
        var isNear = slot is 0 or 1;
        var legDate = isNear ? NearValueDate : FarValueDate;
        var fxInput = ValuationPolicy == FxValuationPolicy.TwoCurveSpotPv
            ? context.Inputs.FxInputs.Single(f => f.RateKind == FxRateKind.Spot && f.FromCurrency == NonValuationCurrency && f.ToCurrency == ValuationCurrency)
            : context.Inputs.FxInputs.Single(f => f.RateKind == FxRateKind.Forward && f.ValueDate == legDate && f.FromCurrency == NonValuationCurrency && f.ToCurrency == ValuationCurrency);
        var valPayment = isNear ? NearValuationSide.Payment : FarValuationSide.Payment;
        return FxInstrumentHelpers.TranslateLeg(native, ValuationCurrency, ValuationPolicy, Discounting, context, fxInput, valPayment);
    }

    public override ExactMoney Value(UnitValuationContext context)
    {
        if (context.Measure != ValuationMeasure.PresentValue)
            throw new MarketDataException("valuation_measure", "FX swap implements present value only.");
        var sideContext = context.SideContext();
        var result = PV(sideContext);
        context.RecordEntries(result);
        return result.PresentValue;
    }
}
