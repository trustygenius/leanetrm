using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Trading;

public abstract partial class SideScheduleSnapshot
{
    internal static ImmutableArray<SideScheduleSnapshot> FromSwapLifecycle(SidedInstrument instrument,
        SwapSettlementInputs inputs, SideValuationContext context,
        ImmutableArray<SwapSettlementInputs.EvaluatedLifecycleRow> evaluatedRows,
        ImmutableArray<SideScheduleIdentity> schedules, Func<DateOnly, DateTimeOffset> boundary,
        ImmutableArray<SwapDeterminationEvidence> evidence)
    {
        if (!context.IsBaseScenario || boundary is null || context.Snapshot.Knowledge is not {} knowledge)
            throw new MarketDataException("side_schedule_inspection", "Inspect base-scenario lifecycle schedules with a certified knowledge context.");
        if (schedules.IsDefault || instrument.Sides.Length != schedules.Length ||
            !instrument.Sides.Select(s => s.Side.Id).SequenceEqual(schedules.Select(s => s.SideId)))
            throw new MarketDataException("side_schedule_inspection", "Inspect the exact valued instrument's complete Side memberships and retained schedules.");
        var evidenceMap = new Dictionary<(int Membership, DateOnly From, DateOnly To), SwapDeterminationEvidence>();
        if (!evidence.IsDefault)
        {
            foreach (var item in evidence)
            {
                if (item is null || item.Prices.IsDefault || item.ExactAmount is null || item.RoundedAmount is null ||
                    item.ExactAmount.Currency != instrument.Currency || item.RoundedAmount.Currency != instrument.Currency)
                    throw new MarketDataException("side_schedule_inspection", "Supply valid frozen swap determination evidence.");
                var key = (item.MembershipOrdinal, item.DeliveryFrom, item.DeliveryTo);
                if (!evidenceMap.TryAdd(key, item))
                    throw new MarketDataException("side_schedule_inspection", "Supply at most one frozen determination evidence record per occurrence.");
                if (!evaluatedRows.Any(r => r.MembershipOrdinal == item.MembershipOrdinal &&
                    r.Plan.DeliveryFrom == item.DeliveryFrom && r.Plan.DeliveryTo == item.DeliveryTo && !r.Contributions.IsEmpty))
                    throw new MarketDataException("side_schedule_inspection", "Frozen determination evidence must belong to an exact determined occurrence.");
            }
        }
        var scale = inputs.Quantity.Amount;
        var scaleFactor = scale.Power(1);
        var scaleRatio = new SignedRatio(scaleFactor.Numerator, scaleFactor.Denominator);
        var at = context.Snapshot.ValuationAt;
        var zero = ExactMoney.Parse("0", instrument.Currency);
        var snapshots = ImmutableArray.CreateBuilder<SideScheduleSnapshot>(instrument.Sides.Length);
        for (var slot = 0; slot < instrument.Sides.Length; slot++)
        {
            var membership = instrument.Sides[slot];
            var quantityRatio = membership.QuantityRatio ?? ExactRatio.One;
            var coefficient = new SignedRatio(quantityRatio.Numerator, quantityRatio.Denominator) *
                new SignedRatio(membership.Coefficient.ScaledValue, ExactDecimal.WorkingScale);
            var signedScale = scaleRatio * coefficient;
            var toUnit = Invert(signedScale);
            var sideRows = evaluatedRows.Where(r => r.MembershipOrdinal == slot).ToArray();
            var inspected = ImmutableArray.CreateBuilder<InspectedSwapLifecycleRow>(sideRows.Length);
            foreach (var row in sideRows)
            {
                if (row.Contributions.IsEmpty)
                {
                    var cash = row.UndeterminedCash!;
                    var overdue = PaymentDatePolicy.IsOverdue(row.Plan.PaymentAt, at);
                    var cashState = !row.Final ? CashPaymentState.Projected :
                        row.ContractualAmount == zero ? CashPaymentState.NoAmountDue :
                        overdue ? CashPaymentState.Overdue : CashPaymentState.FixedUnpaid;
                    var unitPv = row.UndeterminedFactor is null ? cash.CashAmount : cash.CashAmount.Scale(row.UndeterminedFactor.DiscountFactor);
                    var unitRow = new ScheduleRowValue(cash, row.UndeterminedFactor, unitPv,
                        new CashPaymentBalance(null, zero, cash.CashAmount, cashState));
                    var displayRow = Scale(SideScheduleInspection.FromValue(unitRow, at, boundary), signedScale);
                    inspected.Add(new(row.Plan.Ordinal.ToString(CultureInfo.InvariantCulture), displayRow, unitRow, null, null, null, cashState));
                }
                else
                {
                    var occurrenceKey = (slot, row.Plan.DeliveryFrom, row.Plan.DeliveryTo);
                    var frozenEvidence = evidenceMap.GetValueOrDefault(occurrenceKey);
                    var frozenCash = ResolveFrozenCash(row, membership, inputs.Quantity, frozenEvidence);
                    var allSettled = row.Contributions.All(c => c.Outstanding.Numerator == "0");
                    var anyCash = row.Contributions.Any(c => c.Applied.Numerator != "0");
                    var overdue = row.Contributions.Any(c => c.Outstanding.Numerator != "0" &&
                        (c.Ordinal == 1 ? PaymentDatePolicy.IsOverdue(c.DueAt, at) : c.DueAt <= at));
                    var cashState = allSettled && row.ContractualAmount == zero && !anyCash ? CashPaymentState.NoAmountDue :
                        allSettled ? CashPaymentState.Paid :
                        overdue ? (anyCash ? CashPaymentState.PartPaidOverdue : CashPaymentState.Overdue) :
                        (anyCash ? CashPaymentState.PartPaid : CashPaymentState.FixedUnpaid);
                    var activeFactors = row.ContributionFactors.OfType<SidePaymentFactor>().ToArray();
                    var singleFactor = activeFactors.Length == 1 ? activeFactors[0] : null;
                    var prices = frozenCash is null ? [] : frozenCash.Prices.Select(p => p.ExactPrice).Distinct().ToArray();
                    var singlePrice = prices is [var p] ? p : null;
                    var start = boundary(row.Plan.DeliveryFrom);
                    var end = boundary(row.Plan.DeliveryTo);
                    var due = PaymentDatePolicy.IsDue(row.Plan.PaymentAt, at);
                    var heldQuantity = ExactNumberText.Format(new SignedRatio(row.Plan.AllocatedQuantity.NumeratorValue, row.Plan.AllocatedQuantity.DenominatorValue) * signedScale);
                    var displayRow = new ScheduleInspectionRow(
                        row.Plan.Ordinal.ToString(CultureInfo.InvariantCulture), "contribution", nameof(ComponentKind.Payment),
                        row.Plan.DeliveryFrom, row.Plan.DeliveryTo, start, end, null, null, row.Plan.PaymentAt,
                        heldQuantity, singlePrice?.ToExactString(), row.ContractualAmount.ToExactString(),
                        singleFactor?.DiscountFactor.ToString(), row.RemainingValue.ToExactString(),
                        "Contractual",
                        frozenCash is null ? [] : [..frozenCash.Prices.Select(x => x.State.ToString()).Distinct().Order(StringComparer.Ordinal)],
                        new ScheduleInspectionLifecycle(SideScheduleInspection.Delivery(start, end, at), due ? "Due" : "NotDue",
                            cashState.ToString(), null, ValueCoverage.UnpaidCashPresentValue.ToString(), null))
                    {
                        QuantityReferenceKind = ScheduleReferenceKinds.Quantity,
                        PaymentTiming = SideScheduleInspection.Timing(row.Plan.Key.Timing),
                        QuantitySpecification = row.Plan.AllocatedQuantity.Specification,
                        Currency = row.Plan.Currency,
                        PriceUnit = singlePrice?.Unit,
                        QuoteMultiplier = singlePrice?.Unit.Multiplier.ToString(),
                        Paid = row.Paid.ToExactString(),
                        Outstanding = row.Outstanding.ToExactString()
                    };
                    var exactHeld = frozenEvidence?.ExactAmount ?? (frozenCash is not null ? row.ContractualAmount : null);
                    inspected.Add(new(displayRow.Key, displayRow, null, row, frozenCash, exactHeld, cashState));
                }
            }
            snapshots.Add(new SwapLifecycleSnapshot(schedules[slot].SideId, context.Snapshot.Id, knowledge.ContextId,
                schedules[slot].Manifest, at, knowledge.KnownAt, scale, coefficient, toUnit, boundary, inspected.MoveToImmutable()));
        }
        return snapshots.MoveToImmutable();
    }

    private static SidePaymentCash? ResolveFrozenCash(SwapSettlementInputs.EvaluatedLifecycleRow row,
        SideMembership membership, Quantity bookedQuantity, SwapDeterminationEvidence? evidence)
    {
        if (evidence is not null)
        {
            if (evidence.Prices.Length != row.Plan.Prices.Length)
                throw new MarketDataException("side_schedule_inspection", "Frozen determination price evidence must match every contractual price term.");
            if (evidence.RoundedAmount != row.ContractualAmount)
                throw new MarketDataException("side_schedule_inspection", "Frozen determination rounded total must match the evaluated contractual amount.");
            if (evidence.Coefficient is {} frozenCoefficient && frozenCoefficient != membership.Coefficient)
                throw new MarketDataException("side_schedule_inspection", "Frozen determination direction must match the Side membership coefficient.");
            var resolved = ImmutableArray.CreateBuilder<ResolvedSchedulePrice>(row.Plan.Prices.Length);
            for (var i = 0; i < row.Plan.Prices.Length; i++)
            {
                var term = row.Plan.Prices[i];
                var item = evidence.Prices[i];
                if (item is null || item.Price is null || item.State is not (SchedulePriceState.Fixed or SchedulePriceState.Actual) ||
                    (term.FixedPrice is not null) != (item.State == SchedulePriceState.Fixed) ||
                    (item.Weight is {} w && w != term.Weight) ||
                    (item.TermIdentity is {} termId && termId != SwapDeterminationPriceTermIdentity.FromTerm(term)) ||
                    item.Price.Unit.Currency != row.Plan.Currency || item.Price.Unit.Quantity != row.Plan.UnitQuantity.Specification)
                    throw new MarketDataException("side_schedule_inspection", "Frozen determination price evidence requires final prices matching the contractual terms, unit and currency.");
                resolved.Add(new ResolvedSchedulePrice(term, item.Price, item.Lineage ?? ImmutableHashSet<ObservationKey>.Empty, item.State));
            }
            var ratio = membership.QuantityRatio ?? ExactRatio.One;
            var expectedQuantity = row.Plan.AllocatedQuantity.Scale(ratio).Scale(bookedQuantity.Amount);
            if (evidence.ResolvedQuantity is {} frozenQuantity && frozenQuantity != expectedQuantity)
                throw new MarketDataException("side_schedule_inspection", "Frozen determination quantity must match the contractual holding quantity.");
            var cash = new SidePaymentCash(row.Plan, resolved.MoveToImmutable());
            var heldExact = cash.CashAmount.Scale(ratio).Scale(membership.Coefficient).Scale(bookedQuantity.Amount);
            if (heldExact != evidence.ExactAmount)
                throw new MarketDataException("side_schedule_inspection", "Frozen determination price evidence does not reconcile to the retained exact amount.");
            return cash;
        }
        if (row.Plan.Prices.All(p => p.FixedPrice is not null))
        {
            var fixedPrices = row.Plan.Prices.Select(term => new ResolvedSchedulePrice(term,
                term.FixedPrice!.At(ResolveFixedPriceDate(term.FixedPrice, term.FixedPriceDate)),
                ImmutableHashSet<ObservationKey>.Empty, SchedulePriceState.Fixed)).ToImmutableArray();
            var cash = new SidePaymentCash(row.Plan, fixedPrices);
            var ratio = membership.QuantityRatio ?? ExactRatio.One;
            var heldExact = cash.CashAmount.Scale(ratio).Scale(membership.Coefficient).Scale(bookedQuantity.Amount);
            return heldExact == row.ContractualAmount ? cash : null;
        }
        return null;
    }

    internal static DateOnly ResolveFixedPriceDate(FixedPriceTerm fixedPrice, DateOnly? operatingDate) =>
        operatingDate ?? (fixedPrice is FlatPrice or RetainedFixedPrice
            ? DateOnly.MinValue
            : throw new MarketDataException("schedule_price", "A dated fixed price term requires its operating date."));

    private static SignedRatio Invert(SignedRatio scale) =>
        scale.Numerator.IsZero
            ? throw new MarketDataException("side_schedule_inspection", "Held Side scale must be non-zero.")
            : scale.Numerator.Sign < 0
                ? new SignedRatio(-scale.Denominator, -scale.Numerator)
                : new SignedRatio(scale.Denominator, scale.Numerator);

    private sealed record InspectedSwapLifecycleRow(string Key, ScheduleInspectionRow Row, ScheduleRowValue? UndeterminedRow,
        SwapSettlementInputs.EvaluatedLifecycleRow? DeterminedRow, SidePaymentCash? FrozenCash,
        ExactMoney? ExactHeldAmount, CashPaymentState CashState);

    private sealed class SwapLifecycleSnapshot(Guid sideId, Guid snapshotId, Guid contextId, string manifest,
        DateTimeOffset valuationAt, DateTimeOffset knownAt, ExactDecimal scale, SignedRatio coefficient, SignedRatio toUnit,
        Func<DateOnly, DateTimeOffset> boundary, ImmutableArray<InspectedSwapLifecycleRow> rows)
        : SideScheduleSnapshot(sideId, snapshotId, contextId, manifest, valuationAt, knownAt)
    {
        public override ScheduleInspectionPage Read(int offset, int limit, CancellationToken ct = default)
        {
            SideScheduleInspection.RequirePage(offset, limit);
            ct.ThrowIfCancellationRequested();
            return new(SideId.ToString(), Manifest, ValuationAt, KnownAt, offset, rows.Length,
                [..rows.Skip(offset).Take(limit).Select(r => { ct.ThrowIfCancellationRequested(); return r.Row; })]);
        }

        public override ScheduleCalculationPage Calculation(string key, int offset, int limit, CancellationToken ct = default)
        {
            SideScheduleInspection.RequirePage(offset, limit);
            ct.ThrowIfCancellationRequested();
            var matches = rows.Where(r => r.Key == key).ToArray();
            if (matches is not [var match])
                throw new MarketDataException("side_schedule_inspection", "Select one exact evaluated contribution.");
            var cells = match.UndeterminedRow is {} undetermined
                ? NativeCalculation(undetermined, ValuationAt, boundary, ScheduleReferenceKinds.Quantity, ct)
                : DeterminedCalculation(match, ct);
            return new(SideId.ToString(), Manifest, key, "unit_side_v1", scale.ToString(),
                coefficient.Numerator.ToString(CultureInfo.InvariantCulture),
                coefficient.Denominator.ToString(CultureInfo.InvariantCulture),
                offset, cells.Length, [..cells.Skip(offset).Take(limit)]);
        }

        private ImmutableArray<ScheduleCalculationRow> DeterminedCalculation(InspectedSwapLifecycleRow match, CancellationToken ct)
        {
            var row = match.DeterminedRow!;
            var inspected = match.Row;
            var currency = row.Plan.Currency;
            var zero = ExactMoney.Parse("0", currency);
            ExactMoney ToUnit(ExactMoney held) => ExactMoney.FromRatio(held.Ratio * toUnit, currency);
            ImmutableSortedDictionary<string, string> Terms(params (string Key, string? Value)[] values) =>
                values.Where(v => v.Value is not null).ToImmutableSortedDictionary(v => v.Key, v => v.Value!, StringComparer.Ordinal);
            ScheduleCalculationRow Cell(string key, string operation, string kind, string? value,
                ImmutableArray<ScheduleCalculationInput> inputs = default, DateTimeOffset? valueAt = null, bool usePlanPaymentDate = true, DateOnly? paymentDate = null) =>
                new(key, "native_evaluation", operation, kind, value, value is null ? "OutsideMeasure" : "Resolved",
                    inspected.DeliveryFrom, inspected.DeliveryTo, inspected.Start, inspected.End,
                    null, null, valueAt ?? row.Plan.PaymentAt,
                    kind == "quantity" ? row.Plan.AllocatedQuantity.Specification : null,
                    kind is "money" or "price" ? currency : null,
                    kind == "quantity" ? "Contractual" : null,
                    [], inputs.IsDefault ? [] : inputs, [], null, null, null, [])
                {
                    UnitReferenceKind = ScheduleReferenceKinds.Quantity,
                    PaymentDate = paymentDate ?? (usePlanPaymentDate ? PaymentDatePolicy.Date(row.Plan.PaymentAt) : null)
                };

            var result = ImmutableArray.CreateBuilder<ScheduleCalculationRow>();
            result.Add(Cell("quantity", "quantity", "quantity", row.Plan.AllocatedQuantity.ToExactString()));
            var latestInputs = ImmutableArray.CreateBuilder<ScheduleCalculationInput>();
            if (match.FrozenCash is {} frozenCash)
            {
                var applications = ImmutableArray.CreateBuilder<ScheduleCalculationInput>();
                for (var n = 0; n < frozenCash.Resets.Length; n++)
                {
                    ct.ThrowIfCancellationRequested();
                    var price = frozenCash.Resets[n].Price;
                    var lookup = price.Term.Lookup;
                    var observation = price.Term.ContractObservation;
                    var resetKey = $"reset:{n}";
                    var market = lookup?.ProjectionRequest ?? observation?.Market;
                    result.Add(Cell(resetKey, price.Term.FixedPrice is null ? "price_lookup" : "constant_price", "price", price.ExactPrice.ToExactString()) with
                    {
                        Unit = price.ExactPrice.Unit.Quantity,
                        Currency = price.ExactPrice.Unit.Currency,
                        QuoteMultiplier = price.ExactPrice.Unit.Multiplier.ToString(),
                        ObservationFrom = lookup?.Contract.DeliveryFrom ?? observation?.From,
                        ObservationTo = lookup?.Contract.DeliveryTo ?? observation?.To,
                        FixingAt = lookup?.Fixing?.FixingAt ?? observation?.FixingAt,
                        ContractFrom = lookup?.Contract.DeliveryFrom ?? observation?.Contract.DeliveryFrom,
                        ContractTo = lookup?.Contract.DeliveryTo ?? observation?.Contract.DeliveryTo,
                        PriceStates = [price.State.ToString()],
                        Lineage = [..price.Lineage.OrderBy(p => p.Id)],
                        Bindings = [
                            ..market is {} m ? new[] { new ScheduleDefinitionBinding(0, "market", "curve", null, m, null, null, null, null, null) } : [],
                            ..lookup?.CustomProjection is {} projection ? new[] { new ScheduleDefinitionBinding(0, "projection", "projection", null, null, null, projection.CurveId, projection.Version, projection.OutputNode, projection.Position, null, null, projection.CatalogId) } : []
                        ],
                        Parameters = Terms(
                            ("weight", price.Term.Weight.ToString()),
                            ("weightTotal", frozenCash.ObservationWeightTotal),
                            ("spread", price.Term.Spread?.Value.ToString()),
                            ("projectionSelection", lookup?.CustomProjection?.Selection),
                            ("projectionFrom", lookup?.ProjectionInterval?.From.ToString("yyyy-MM-dd")),
                            ("projectionTo", lookup?.ProjectionInterval?.To.ToString("yyyy-MM-dd")))
                    });
                }
                for (var n = 0; n < frozenCash.Applications.Length; n++)
                {
                    ct.ThrowIfCancellationRequested();
                    var application = frozenCash.Applications[n];
                    var appKey = $"application:{n}";
                    result.Add(Cell(appKey, "price_application", "money", application.CashContribution.ToExactString(),
                        [new("price", $"reset:{application.Application.PriceOrdinal}")]) with
                    {
                        DeliveryFrom = application.Application.TargetFrom,
                        DeliveryTo = application.Application.TargetTo,
                        Start = null,
                        End = null,
                        Parameters = Terms(
                            ("weight", application.Application.Weight.ToString()),
                            ("mapping", application.Application.MappingRule),
                            ("weightTotal", frozenCash.ObservationWeightTotal))
                    });
                    applications.Add(new("application", appKey));
                }
                result.Add(Cell("exact_amount", "exact_amount", "money", frozenCash.CashAmount.ToExactString(),
                    [new("quantity", "quantity"), ..applications]));
                latestInputs.Add(new("exact_amount", "exact_amount"));
                if (match.ExactHeldAmount is {} exactHeld)
                {
                    var rounding = row.ContractualAmount.Subtract(exactHeld);
                    if (rounding != zero)
                    {
                        result.Add(Cell("rounding", "rounding", "money", ToUnit(rounding).ToExactString(),
                            [new("exact_amount", "exact_amount")]));
                        latestInputs.Add(new("rounding", "rounding"));
                    }
                }
                if (row.Contributions.Length > 1)
                {
                    result.Add(Cell("rounded_total", "rounded_total", "money", ToUnit(row.ContractualAmount).ToExactString(),
                        latestInputs.ToImmutable()));
                }
            }
            var determinationInputs = ImmutableArray.CreateBuilder<ScheduleCalculationInput>(row.Contributions.Length);
            var priorDeterminationKeys = ImmutableArray.CreateBuilder<string>();
            for (var i = 0; i < row.Contributions.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var contribution = row.Contributions[i];
                var detKey = $"determination:{contribution.Ordinal}";
                ImmutableArray<ScheduleCalculationInput> inputsForDet;
                if (i == row.Contributions.Length - 1 && match.FrozenCash is not null)
                {
                    inputsForDet = row.Contributions.Length == 1
                        ? latestInputs.ToImmutable()
                        : [new("rounded_total", "rounded_total"), ..priorDeterminationKeys.Select(k => new ScheduleCalculationInput("prior_determination", k))];
                }
                else
                {
                    inputsForDet = [];
                }
                result.Add(Cell(detKey, "determination", "money", ToUnit(contribution.Amount).ToExactString(),
                    inputsForDet, contribution.DueAt, usePlanPaymentDate: false,
                    paymentDate: contribution.Ordinal == 1 ? PaymentDatePolicy.Date(contribution.DueAt) : null) with
                {
                    Parameters = Terms(
                        ("determination", contribution.Id.ToString()),
                        ("ordinal", contribution.Ordinal.ToString(CultureInfo.InvariantCulture)),
                        ("dueTiming", contribution.Ordinal == 1 ? "utc_payment_day" : "instant"),
                        ("due", contribution.Due(ValuationAt) ? "Due" : "NotDue"))
                });
                determinationInputs.Add(new("determination", detKey));
                priorDeterminationKeys.Add(detKey);
            }
            result.Add(Cell("amount", "amount", "money", ToUnit(row.ContractualAmount).ToExactString(), determinationInputs.MoveToImmutable()));
            if (row.Contributions.Length == 1)
            {
                result.Add(Cell("paid", "paid", "money", ToUnit(row.Paid).ToExactString()));
                result.Add(Cell("outstanding", "outstanding", "money", ToUnit(row.Outstanding).ToExactString(),
                    [new("amount", "amount"), new("paid", "paid")]) with
                {
                    Parameters = Terms(
                        ("determination", row.Contributions[0].Id.ToString()),
                        ("cashState", match.CashState.ToString()))
                });
                var pvInputs = ImmutableArray.CreateBuilder<ScheduleCalculationInput>(2);
                pvInputs.Add(new("outstanding", "outstanding"));
                if (row.ContributionFactors[0] is {} factor)
                {
                    var contribution = row.Contributions[0];
                    result.Add(Cell("discount", "discount", "factor", factor.DiscountFactor.ToString(),
                        valueAt: contribution.DueAt, usePlanPaymentDate: false,
                        paymentDate: contribution.Ordinal == 1 ? PaymentDatePolicy.Date(contribution.DueAt) : null) with
                    {
                        Parameters = Terms(("source", factor.Source.ToString()), ("model", factor.RateDefinition?.ToString()))
                    });
                    pvInputs.Add(new("discount", "discount"));
                }
                result.Add(Cell("pv", "pv", "money", ToUnit(row.RemainingValue).ToExactString(), pvInputs.ToImmutable()));
            }
            else
            {
                var paidInputs = ImmutableArray.CreateBuilder<ScheduleCalculationInput>(row.Contributions.Length);
                var pvInputs = ImmutableArray.CreateBuilder<ScheduleCalculationInput>(row.Contributions.Length);
                for (var i = 0; i < row.Contributions.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var contribution = row.Contributions[i];
                    var ordinal = contribution.Ordinal.ToString(CultureInfo.InvariantCulture);
                    var detKey = $"determination:{ordinal}";
                    var paidKey = $"paid:{ordinal}";
                    var outKey = $"outstanding:{ordinal}";
                    var pvKey = $"pv:{ordinal}";
                    var paymentDate = contribution.Ordinal == 1 ? PaymentDatePolicy.Date(contribution.DueAt) : (DateOnly?)null;
                    result.Add(Cell(paidKey, "paid", "money", ToUnit(contribution.Applied).ToExactString(),
                        valueAt: contribution.DueAt, usePlanPaymentDate: false, paymentDate: paymentDate) with
                    {
                        Parameters = Terms(("determination", contribution.Id.ToString()), ("ordinal", ordinal))
                    });
                    paidInputs.Add(new("paid", paidKey));
                    result.Add(Cell(outKey, "outstanding", "money", ToUnit(contribution.Outstanding).ToExactString(),
                        [new("determination", detKey), new("paid", paidKey)],
                        valueAt: contribution.DueAt, usePlanPaymentDate: false, paymentDate: paymentDate) with
                    {
                        Parameters = Terms(
                            ("determination", contribution.Id.ToString()),
                            ("ordinal", ordinal),
                            ("due", contribution.Due(ValuationAt) ? "Due" : "NotDue"))
                    });
                    if (row.ContributionFactors[i] is {} factor)
                    {
                        var discountKey = $"discount:{ordinal}";
                        result.Add(Cell(discountKey, "discount", "factor", factor.DiscountFactor.ToString(),
                            valueAt: contribution.DueAt, usePlanPaymentDate: false, paymentDate: paymentDate) with
                        {
                            Parameters = Terms(
                                ("determination", contribution.Id.ToString()),
                                ("source", factor.Source.ToString()),
                                ("model", factor.RateDefinition?.ToString()))
                        });
                        var contributionPv = contribution.Outstanding.Scale(factor.DiscountFactor);
                        result.Add(Cell(pvKey, "contribution_pv", "money", ToUnit(contributionPv).ToExactString(),
                            [new("outstanding", outKey), new("discount", discountKey)],
                            valueAt: contribution.DueAt, usePlanPaymentDate: false, paymentDate: paymentDate) with
                        {
                            Parameters = Terms(("determination", contribution.Id.ToString()), ("ordinal", ordinal))
                        });
                    }
                    else
                    {
                        result.Add(Cell(pvKey, "contribution_pv", "money", ToUnit(contribution.Outstanding).ToExactString(),
                            [new("outstanding", outKey)],
                            valueAt: contribution.DueAt, usePlanPaymentDate: false, paymentDate: paymentDate) with
                        {
                            Parameters = Terms(
                                ("determination", contribution.Id.ToString()),
                                ("ordinal", ordinal),
                                ("due", contribution.Due(ValuationAt) ? "Due" : "NotDue"))
                        });
                    }
                    pvInputs.Add(new("contribution_pv", pvKey));
                }
                result.Add(Cell("paid", "paid", "money", ToUnit(row.Paid).ToExactString(), paidInputs.MoveToImmutable()));
                result.Add(Cell("outstanding", "outstanding", "money", ToUnit(row.Outstanding).ToExactString(),
                    [new("amount", "amount"), new("paid", "paid")]) with
                {
                    Parameters = Terms(
                        ("determination", row.Contributions[^1].Id.ToString()),
                        ("cashState", match.CashState.ToString()))
                });
                result.Add(Cell("pv", "pv", "money", ToUnit(row.RemainingValue).ToExactString(), pvInputs.MoveToImmutable()));
            }
            return result.ToImmutable();
        }
    }
}
