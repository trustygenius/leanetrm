using System.Collections.Immutable;
using System.Numerics;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;
using static OpenEtrm.MarketData.Crude.CrudePhysicalCashRules;

namespace OpenEtrm.MarketData.Crude;

public enum CrudeAcquisitionEvidenceKind { AcceptedReceiptTerms = 1, NativeInvoice }
public enum CrudeParcelChargeCategory { InboundFreight = 1, OutboundFreight, Handling, Demurrage, Financing, Tax, Other }
public enum CrudeParcelFreightStatus { Estimated = 1, Actual }
public enum CrudeParcelFreightCoverageKind { Missing = 1, NoFreightElected, SelectedClaims }
public enum CrudeParcelCostCompleteness { Incomplete = 1, Complete }
public enum CrudeParcelCostMissingReason { MissingAcquisitionEvidence = 1, MissingFreightCoverage }
public enum CrudeParcelCostComponentKind { Acquisition = 1, InboundFreight }
public enum CrudeParcelCostBridgeKind { InitialCoverageAdoption = 1, ComponentRevision }

public sealed record CrudeParcelCostPolicy(
    Guid PolicyId,
    int Version,
    string ProfileCode,
    ReferenceKey Currency,
    CrudeCashRounding Rounding,
    QuantitySpecification QuantitySpecification,
    int MaxLifetimeClaims,
    int MaxAcceptedFreightRevisions);

public sealed record CrudeParcelCostScope(
    Guid ParcelId,
    Guid FulfillmentPlanId,
    Guid ReceiptId,
    Guid PurchaseTradeId,
    int PurchaseTradeRevision,
    Guid PurchaseInstrumentId,
    Guid LegalEntityId,
    int LegalEntityRevision,
    Guid AccountingBookId,
    int AccountingBookCoverageRevision,
    Guid TradingBookId,
    Quantity Quantity);

public sealed record CrudeRawSqlAcquisitionInvoice(
    Guid InvoiceId,
    Guid ReceiptId,
    Guid PurchaseTradeId,
    int PurchaseTradeRevision,
    Guid PurchaseInstrumentId,
    int Slot,
    int PurchaseDirection,
    int ConsiderationDirection,
    int InvoiceDirection,
    ExactDecimal FixedUnitPrice,
    ExactDecimal QuoteMultiplier,
    Quantity Quantity,
    ExactDecimal RawAmountMagnitude,
    ReferenceKey Currency,
    CrudeCashRounding Rounding,
    bool Active,
    DateTimeOffset EffectiveAt,
    string GoodsOnlyNonOverlapEvidence);

public sealed record CrudeSignedManagedAcquisitionInvoice(
    Guid InvoiceId,
    Guid ReceiptId,
    Guid PurchaseTradeId,
    int PurchaseTradeRevision,
    Guid PurchaseInstrumentId,
    int Slot,
    int PurchaseDirection,
    int ConsiderationDirection,
    ExactDecimal FixedUnitPrice,
    ExactDecimal QuoteMultiplier,
    Quantity Quantity,
    Money SignedAmount,
    CrudeCashRounding Rounding,
    bool Active,
    DateTimeOffset EffectiveAt,
    string GoodsOnlyNonOverlapEvidence);

public sealed record CrudePreInvoiceReceiptEvidence(
    Guid ReceiptId,
    Guid PurchaseTradeId,
    int PurchaseTradeRevision,
    Guid PurchaseInstrumentId,
    int PurchaseDirection,
    int ConsiderationDirection,
    ExactDecimal FixedUnitPrice,
    ExactDecimal QuoteMultiplier,
    Quantity Quantity,
    ReferenceKey Currency,
    CrudeCashRounding Rounding,
    DateTimeOffset EffectiveAt,
    string GoodsOnlyNonOverlapEvidence);

public sealed record CrudeParcelAcquisitionEvidence(
    CrudeAcquisitionEvidenceKind EvidenceKind,
    Guid SourceId,
    Guid ReceiptId,
    Guid PurchaseTradeId,
    int PurchaseTradeRevision,
    Guid PurchaseInstrumentId,
    Quantity Quantity,
    Money SignedCash,
    Money AdmittedCost,
    DateTimeOffset EffectiveAt,
    string GoodsOnlyNonOverlapEvidence);

public sealed record CrudeParcelFreightClaim(
    Guid ClaimId,
    string ClaimKey,
    Guid SupplierId,
    int SupplierRevision,
    CrudeParcelChargeCategory Category,
    string ServiceCoverage,
    string NonOverlapEvidence,
    bool IsIncurred,
    CrudeParcelFreightStatus Status,
    Guid RevisionId,
    int Revision,
    Guid? PreviousRevisionId,
    string? ExternalDocumentId,
    string? ExternalLineKey,
    Money TotalAmount,
    DateTimeOffset EffectiveAt,
    string Evidence);

public sealed record CrudeParcelFreightCoverage(
    CrudeParcelFreightCoverageKind Kind,
    ImmutableArray<CrudeParcelFreightClaim> Claims,
    string? NoFreightEvidence)
{
    public static CrudeParcelFreightCoverage Missing { get; } =
        new(CrudeParcelFreightCoverageKind.Missing, [], null);

    public static CrudeParcelFreightCoverage NoFreightElected(string evidence) =>
        new(CrudeParcelFreightCoverageKind.NoFreightElected, [], evidence);

    public static CrudeParcelFreightCoverage Selected(ImmutableArray<CrudeParcelFreightClaim> claims) =>
        new(CrudeParcelFreightCoverageKind.SelectedClaims, claims, null);
}

public sealed record CrudeParcelCostReservation(
    Guid ReservationId,
    Guid SaleTradeId,
    int SaleTradeRevision,
    Quantity RemainingQuantity);

public sealed record CrudeParcelCostDispatch(
    int Ordinal,
    Guid DispatchId,
    Guid ReservationId,
    Guid SaleTradeId,
    int SaleTradeRevision,
    Quantity Quantity,
    DateTimeOffset DispatchedAt,
    bool TitleTransferred);

public sealed record CrudeParcelCostComponentAllocation(
    Guid ComponentId,
    CrudeParcelCostComponentKind Kind,
    string Label,
    bool IsEstimated,
    Guid SourceRevisionId,
    Money TotalAmount,
    ImmutableArray<Money> DispatchAmounts,
    Money RemainingStockAmount);

public sealed record CrudeParcelDispatchCostAssignment(
    int Ordinal,
    Guid DispatchId,
    Guid ReservationId,
    Guid SaleTradeId,
    int SaleTradeRevision,
    Quantity Quantity,
    Money? TotalAssignedCost);

public sealed record CrudeParcelSaleContribution(
    Guid SaleTradeId,
    int SaleTradeRevision,
    Quantity DispatchedQuantity,
    Money? AssignedCost,
    bool ParcelContributionOnly);

public sealed record CrudeParcelCompleteTotals(
    Money TotalAdmittedCost,
    Money TotalDispatchedCost,
    Money RemainingStockCost);

public sealed record CrudeParcelCostAssessment(
    string EngineVersion,
    string AllocationImplementation,
    CrudeParcelCostPolicy Policy,
    CrudeParcelCostScope Scope,
    CrudeParcelCostCompleteness Completeness,
    ImmutableArray<CrudeParcelCostMissingReason> MissingReasons,
    bool HasEstimates,
    Quantity ParcelQuantity,
    Quantity DispatchedQuantity,
    Quantity OwnedRemainingQuantity,
    Quantity ReservedQuantity,
    Quantity AvailableQuantity,
    CrudeParcelAcquisitionEvidence? Acquisition,
    CrudeParcelFreightCoverage FreightCoverage,
    ImmutableArray<CrudeParcelCostComponentAllocation> Components,
    ImmutableArray<CrudeParcelDispatchCostAssignment> DispatchAssignments,
    ImmutableArray<CrudeParcelSaleContribution> SaleContributions,
    CrudeParcelCompleteTotals? CompleteTotals);

public sealed record CrudeParcelDispatchDelta(
    int Ordinal,
    Guid DispatchId,
    Guid SaleTradeId,
    int SaleTradeRevision,
    Money Delta);

public sealed record CrudeParcelCostBridge(
    CrudeParcelCostBridgeKind Kind,
    Guid? ComponentId,
    Guid? PriorRevisionId,
    Guid? NextRevisionId,
    bool StatusChanged,
    bool SourceRevisionChanged,
    Money TotalCostDelta,
    ImmutableArray<CrudeParcelDispatchDelta> DispatchDeltas,
    Money StockDelta);

// Operational specific-identification landed-cost engine for one unsplit owned crude parcel.
// Pure managed domain logic: no persistence, HTTP, marks, averages or hidden current context.
public static class CrudeParcelCostLedger
{
    public const string EngineVersion = "crude_parcel_cost_v1";
    public const string AllocationImplementation = "crude_parcel_component_cumulative_v1";
    public const string SyntheticProfileCode = "synthetic_physical_historical_cost_v1";
    public const int DefaultMaxLifetimeClaims = 100;
    public const int DefaultMaxAcceptedFreightRevisions = 10000;

    public static CrudeParcelAcquisitionEvidence AdmitRawSqlAcquisitionInvoice(
        CrudeParcelCostPolicy policy, CrudeParcelCostScope scope, CrudeRawSqlAcquisitionInvoice invoice)
    {
        RequirePolicyAndScope(policy, scope);
        if (invoice is null || invoice.InvoiceId == Guid.Empty || !invoice.Active ||
            invoice.Slot != 1 || invoice.PurchaseDirection != 1 || invoice.ConsiderationDirection != -1 ||
            invoice.InvoiceDirection != -1 || invoice.FixedUnitPrice.CompareTo(default) <= 0 ||
            invoice.QuoteMultiplier != ExactDecimal.Parse("1") || invoice.RawAmountMagnitude.CompareTo(default) < 0 ||
            invoice.ReceiptId != scope.ReceiptId || invoice.PurchaseTradeId != scope.PurchaseTradeId ||
            invoice.PurchaseTradeRevision != scope.PurchaseTradeRevision ||
            invoice.PurchaseInstrumentId != scope.PurchaseInstrumentId)
            throw Error("crude_parcel_cost_acquisition", "Acquisition invoice requires active slot-1 fixed-price purchase consideration with nonnegative SQL magnitude and pay direction.");
        RequireCurrency(invoice.Currency, policy.Currency);
        RequireSameRounding(invoice.Rounding, policy.Rounding);
        RequireFullQuantity(invoice.Quantity, scope.Quantity, "crude_parcel_cost_acquisition");
        RequireTime(invoice.EffectiveAt, "crude_parcel_cost_acquisition");
        RequireNonOverlap(invoice.GoodsOnlyNonOverlapEvidence);
        var rawMoney = new Money(invoice.RawAmountMagnitude, invoice.Currency);
        RequireMinorUnitPrecision(rawMoney, policy.Rounding);
        var signedCash = new Money(invoice.RawAmountMagnitude * ExactDecimal.Parse("-1"), invoice.Currency);
        return ValidateAcquisitionAmount(
            CrudeAcquisitionEvidenceKind.NativeInvoice, invoice.InvoiceId, scope,
            invoice.FixedUnitPrice, invoice.QuoteMultiplier, signedCash, policy.Rounding,
            invoice.EffectiveAt, invoice.GoodsOnlyNonOverlapEvidence);
    }

    public static CrudeParcelAcquisitionEvidence AdmitManagedSignedAcquisitionInvoice(
        CrudeParcelCostPolicy policy, CrudeParcelCostScope scope, CrudeSignedManagedAcquisitionInvoice invoice)
    {
        RequirePolicyAndScope(policy, scope);
        if (invoice is null || invoice.InvoiceId == Guid.Empty || !invoice.Active ||
            invoice.Slot != 1 || invoice.PurchaseDirection != 1 || invoice.ConsiderationDirection != -1 ||
            invoice.FixedUnitPrice.CompareTo(default) <= 0 || invoice.QuoteMultiplier != ExactDecimal.Parse("1") ||
            invoice.SignedAmount is null || invoice.SignedAmount.Amount.CompareTo(default) > 0 ||
            invoice.ReceiptId != scope.ReceiptId || invoice.PurchaseTradeId != scope.PurchaseTradeId ||
            invoice.PurchaseTradeRevision != scope.PurchaseTradeRevision ||
            invoice.PurchaseInstrumentId != scope.PurchaseInstrumentId)
            throw Error("crude_parcel_cost_acquisition", "Managed signed acquisition cash requires active slot-1 fixed-price purchase consideration with nonpositive signed cash.");
        RequireCurrency(invoice.SignedAmount.Currency, policy.Currency);
        RequireSameRounding(invoice.Rounding, policy.Rounding);
        RequireFullQuantity(invoice.Quantity, scope.Quantity, "crude_parcel_cost_acquisition");
        RequireTime(invoice.EffectiveAt, "crude_parcel_cost_acquisition");
        RequireNonOverlap(invoice.GoodsOnlyNonOverlapEvidence);
        RequireMinorUnitPrecision(invoice.SignedAmount, policy.Rounding);
        // Managed cash is already signed; do not multiply by direction a second time.
        return ValidateAcquisitionAmount(
            CrudeAcquisitionEvidenceKind.NativeInvoice, invoice.InvoiceId, scope,
            invoice.FixedUnitPrice, invoice.QuoteMultiplier, invoice.SignedAmount, policy.Rounding,
            invoice.EffectiveAt, invoice.GoodsOnlyNonOverlapEvidence);
    }

    public static CrudeParcelAcquisitionEvidence AdmitPreInvoiceReceiptAcquisition(
        CrudeParcelCostPolicy policy, CrudeParcelCostScope scope, CrudePreInvoiceReceiptEvidence receipt)
    {
        RequirePolicyAndScope(policy, scope);
        if (receipt is null || receipt.PurchaseDirection != 1 || receipt.ConsiderationDirection != -1 ||
            receipt.FixedUnitPrice.CompareTo(default) <= 0 || receipt.QuoteMultiplier != ExactDecimal.Parse("1") ||
            receipt.ReceiptId != scope.ReceiptId || receipt.PurchaseTradeId != scope.PurchaseTradeId ||
            receipt.PurchaseTradeRevision != scope.PurchaseTradeRevision ||
            receipt.PurchaseInstrumentId != scope.PurchaseInstrumentId)
            throw Error("crude_parcel_cost_acquisition", "Pre-invoice acquisition requires full fixed-price purchase receipt terms with positive price and unit quote multiplier.");
        RequireCurrency(receipt.Currency, policy.Currency);
        RequireSameRounding(receipt.Rounding, policy.Rounding);
        RequireFullQuantity(receipt.Quantity, scope.Quantity, "crude_parcel_cost_acquisition");
        RequireTime(receipt.EffectiveAt, "crude_parcel_cost_acquisition");
        RequireNonOverlap(receipt.GoodsOnlyNonOverlapEvidence);
        var expectedSigned = ComputeExpectedSignedCash(
            receipt.FixedUnitPrice, receipt.QuoteMultiplier, scope.Quantity, receipt.Currency, policy.Rounding);
        return ValidateAcquisitionAmount(
            CrudeAcquisitionEvidenceKind.AcceptedReceiptTerms, receipt.ReceiptId, scope,
            receipt.FixedUnitPrice, receipt.QuoteMultiplier, expectedSigned, policy.Rounding,
            receipt.EffectiveAt, receipt.GoodsOnlyNonOverlapEvidence);
    }

    public static CrudeParcelAcquisitionEvidence ConfirmAcquisitionInvoice(
        CrudeParcelCostPolicy policy,
        CrudeParcelCostScope scope,
        CrudeParcelAcquisitionEvidence priorReceiptEvidence,
        CrudeParcelAcquisitionEvidence invoiceEvidence)
    {
        RequirePolicyAndScope(policy, scope);
        if (priorReceiptEvidence is null || invoiceEvidence is null ||
            priorReceiptEvidence.EvidenceKind != CrudeAcquisitionEvidenceKind.AcceptedReceiptTerms ||
            invoiceEvidence.EvidenceKind != CrudeAcquisitionEvidenceKind.NativeInvoice)
            throw Error("crude_parcel_cost_acquisition_mismatch", "Invoice confirmation requires existing receipt-term evidence and a valid active native invoice.");
        ValidateAdmittedAcquisition(policy, scope, priorReceiptEvidence);
        ValidateAdmittedAcquisition(policy, scope, invoiceEvidence);
        if (invoiceEvidence.EffectiveAt < priorReceiptEvidence.EffectiveAt)
            throw Error("crude_parcel_cost_backdated", "Confirming acquisition invoice cannot precede the receipt evidence effective instant.");
        if (priorReceiptEvidence.AdmittedCost != invoiceEvidence.AdmittedCost ||
            priorReceiptEvidence.SignedCash != invoiceEvidence.SignedCash)
            throw Error("crude_parcel_cost_acquisition_mismatch", "Confirming acquisition invoice must match the exact receipt coverage, currency and total.");
        return invoiceEvidence;
    }

    public static CrudeParcelCostAssessment Assess(
        CrudeParcelCostPolicy policy,
        CrudeParcelCostScope scope,
        CrudeParcelAcquisitionEvidence? acquisition,
        CrudeParcelFreightCoverage freightCoverage,
        ImmutableArray<CrudeParcelCostReservation> reservations,
        ImmutableArray<CrudeParcelCostDispatch> dispatches,
        int? lifetimeClaimCount = null,
        int? acceptedRevisionCount = null)
    {
        RequirePolicyAndScope(policy, scope);
        if (freightCoverage is null || !Enum.IsDefined(freightCoverage.Kind))
            throw Error("crude_parcel_cost_input", "Supply explicit freight coverage state (missing, no-freight election or selected claims).");
        if (reservations.IsDefault || dispatches.IsDefault)
            throw Error("crude_parcel_cost_input", "Supply explicit reservation and dispatch collections.");

        var (dispatchedQty, reservedQty, ownedRemainingQty, availableQty) = ValidateQuantities(policy, scope, reservations, dispatches);

        var missing = ImmutableArray.CreateBuilder<CrudeParcelCostMissingReason>();
        if (acquisition is null)
        {
            missing.Add(CrudeParcelCostMissingReason.MissingAcquisitionEvidence);
        }
        else
        {
            ValidateAdmittedAcquisition(policy, scope, acquisition);
        }

        var claims = ValidateFreightCoverage(policy, scope, freightCoverage, lifetimeClaimCount, acceptedRevisionCount);
        if (freightCoverage.Kind == CrudeParcelFreightCoverageKind.Missing)
            missing.Add(CrudeParcelCostMissingReason.MissingFreightCoverage);

        var components = ImmutableArray.CreateBuilder<CrudeParcelCostComponentAllocation>();
        if (acquisition is not null)
        {
            components.Add(AllocateComponent(
                policy, scope.Quantity, dispatches,
                acquisition.ReceiptId, CrudeParcelCostComponentKind.Acquisition, "Acquisition",
                false, acquisition.SourceId, acquisition.AdmittedCost));
        }

        foreach (var claim in claims)
        {
            components.Add(AllocateComponent(
                policy, scope.Quantity, dispatches,
                claim.ClaimId, CrudeParcelCostComponentKind.InboundFreight, claim.ClaimKey,
                claim.Status == CrudeParcelFreightStatus.Estimated, claim.RevisionId, claim.TotalAmount));
        }

        var componentList = components.ToImmutable();
        var complete = missing.Count == 0;
        var hasEstimates = claims.Any(c => c.Status == CrudeParcelFreightStatus.Estimated);

        var assignments = ImmutableArray.CreateBuilder<CrudeParcelDispatchCostAssignment>(dispatches.Length);
        var totalDispatchedMinor = BigInteger.Zero;
        for (var i = 0; i < dispatches.Length; i++)
        {
            Money? totalForDispatch = null;
            if (complete)
            {
                var sum = BigInteger.Zero;
                foreach (var comp in componentList)
                    sum += ToMinorUnits(comp.DispatchAmounts[i], policy.Rounding);
                totalDispatchedMinor += sum;
                totalForDispatch = FromMinorUnits(sum, policy.Currency, policy.Rounding);
            }
            var d = dispatches[i];
            assignments.Add(new(d.Ordinal, d.DispatchId, d.ReservationId, d.SaleTradeId, d.SaleTradeRevision, d.Quantity, totalForDispatch));
        }

        var assignmentList = assignments.ToImmutable();
        var saleContributions = assignmentList
            .GroupBy(a => (a.SaleTradeId, a.SaleTradeRevision))
            .OrderBy(g => g.Key.SaleTradeId)
            .ThenBy(g => g.Key.SaleTradeRevision)
            .Select(g => new CrudeParcelSaleContribution(
                g.Key.SaleTradeId,
                g.Key.SaleTradeRevision,
                new Quantity(Sum(g.Select(x => x.Quantity.Amount)), scope.Quantity.Specification),
                complete
                    ? FromMinorUnits(
                        g.Aggregate(BigInteger.Zero, (acc, x) => acc + ToMinorUnits(x.TotalAssignedCost!, policy.Rounding)),
                        policy.Currency,
                        policy.Rounding)
                    : null,
                true))
            .ToImmutableArray();

        CrudeParcelCompleteTotals? totals = null;
        if (complete)
        {
            var totalAdmittedMinor = componentList.Aggregate(BigInteger.Zero, (acc, c) => acc + ToMinorUnits(c.TotalAmount, policy.Rounding));
            var remainingStockMinor = componentList.Aggregate(BigInteger.Zero, (acc, c) => acc + ToMinorUnits(c.RemainingStockAmount, policy.Rounding));
            if (totalDispatchedMinor + remainingStockMinor != totalAdmittedMinor)
                throw Error("crude_parcel_cost_conservation", "Allocated dispatch and remaining stock costs must conserve admitted totals exactly.");
            totals = new(
                FromMinorUnits(totalAdmittedMinor, policy.Currency, policy.Rounding),
                FromMinorUnits(totalDispatchedMinor, policy.Currency, policy.Rounding),
                FromMinorUnits(remainingStockMinor, policy.Currency, policy.Rounding));
        }

        return new(
            EngineVersion,
            AllocationImplementation,
            policy,
            scope,
            complete ? CrudeParcelCostCompleteness.Complete : CrudeParcelCostCompleteness.Incomplete,
            missing.ToImmutable(),
            hasEstimates,
            scope.Quantity,
            dispatchedQty,
            ownedRemainingQty,
            reservedQty,
            availableQty,
            acquisition,
            freightCoverage,
            componentList,
            assignmentList,
            saleContributions,
            totals);
    }

    public static CrudeParcelCostBridge BridgeComponentRevision(
        CrudeParcelCostPolicy policy,
        CrudeParcelCostAssessment prior,
        CrudeParcelCostAssessment next,
        Guid claimId)
    {
        RequirePolicyAndScope(policy, prior?.Scope!);
        if (prior is null || next is null || claimId == Guid.Empty)
            throw Error("crude_parcel_cost_input", "Supply prior and replacement cost assessments and the revised freight claim identity.");
        RequireMatchingManifest(policy, prior, next);
        if (prior.Acquisition != next.Acquisition ||
            prior.FreightCoverage.Kind != CrudeParcelFreightCoverageKind.SelectedClaims ||
            next.FreightCoverage.Kind != CrudeParcelFreightCoverageKind.SelectedClaims ||
            prior.FreightCoverage.Claims.Length != next.FreightCoverage.Claims.Length)
            throw Error("crude_parcel_cost_manifest_mismatch", "Component revision bridge requires unchanged acquisition and pinned freight claim set.");

        var priorClaim = prior.FreightCoverage.Claims.SingleOrDefault(c => c.ClaimId == claimId)
            ?? throw Error("crude_parcel_cost_manifest_mismatch", "Prior assessment does not contain the revised freight claim.");
        var nextClaim = next.FreightCoverage.Claims.SingleOrDefault(c => c.ClaimId == claimId)
            ?? throw Error("crude_parcel_cost_manifest_mismatch", "Replacement assessment does not contain the revised freight claim.");

        var nextByClaimId = next.FreightCoverage.Claims.ToDictionary(c => c.ClaimId);
        foreach (var other in prior.FreightCoverage.Claims)
        {
            if (other.ClaimId == claimId) continue;
            if (!nextByClaimId.TryGetValue(other.ClaimId, out var nextOther) || nextOther != other)
                throw Error("crude_parcel_cost_manifest_mismatch", "Component revision bridge cannot add, remove or alter unrelated freight claims.");
        }

        if (nextClaim.Revision != priorClaim.Revision + 1 ||
            nextClaim.PreviousRevisionId != priorClaim.RevisionId ||
            nextClaim.RevisionId == priorClaim.RevisionId)
            throw Error("crude_parcel_cost_manifest_mismatch", "Freight revision requires a distinct revision identity linked to its exact predecessor.");
        if (nextClaim.SupplierId != priorClaim.SupplierId ||
            !string.Equals(nextClaim.ClaimKey.Trim(), priorClaim.ClaimKey.Trim(), StringComparison.OrdinalIgnoreCase))
            throw Error("crude_parcel_cost_manifest_mismatch", "Freight revision cannot rekey a claim or switch its stable supplier identity.");
        if (priorClaim.Status == CrudeParcelFreightStatus.Actual && nextClaim.Status == CrudeParcelFreightStatus.Estimated)
            throw Error("crude_parcel_cost_status_regression", "An actual freight claim cannot regress to estimated status.");
        if (nextClaim.EffectiveAt < priorClaim.EffectiveAt)
            throw Error("crude_parcel_cost_backdated", "A freight revision cannot precede its predecessor's effective instant.");
        if (priorClaim.Status == CrudeParcelFreightStatus.Actual &&
            nextClaim.Status == CrudeParcelFreightStatus.Actual &&
            nextClaim.TotalAmount != priorClaim.TotalAmount &&
            string.Equals(priorClaim.ExternalDocumentId!.Trim(), nextClaim.ExternalDocumentId!.Trim(), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(priorClaim.ExternalLineKey!.Trim(), nextClaim.ExternalLineKey!.Trim(), StringComparison.OrdinalIgnoreCase))
            throw Error("crude_parcel_cost_duplicate_document_line", "Correcting an actual freight total requires a distinct supplier document or line identity.");

        var priorComp = prior.Components.Single(c => c.ComponentId == claimId);
        var nextComp = next.Components.Single(c => c.ComponentId == claimId);

        var deltas = ImmutableArray.CreateBuilder<CrudeParcelDispatchDelta>(next.DispatchAssignments.Length);
        var dispatchDeltaMinor = BigInteger.Zero;
        for (var i = 0; i < next.DispatchAssignments.Length; i++)
        {
            var d = next.DispatchAssignments[i];
            var diff = ToMinorUnits(nextComp.DispatchAmounts[i], policy.Rounding) - ToMinorUnits(priorComp.DispatchAmounts[i], policy.Rounding);
            dispatchDeltaMinor += diff;
            deltas.Add(new(d.Ordinal, d.DispatchId, d.SaleTradeId, d.SaleTradeRevision, FromMinorUnits(diff, policy.Currency, policy.Rounding)));
        }

        var stockDeltaMinor = ToMinorUnits(nextComp.RemainingStockAmount, policy.Rounding) - ToMinorUnits(priorComp.RemainingStockAmount, policy.Rounding);
        var totalDeltaMinor = ToMinorUnits(nextComp.TotalAmount, policy.Rounding) - ToMinorUnits(priorComp.TotalAmount, policy.Rounding);
        if (dispatchDeltaMinor + stockDeltaMinor != totalDeltaMinor)
            throw Error("crude_parcel_cost_conservation", "Component revision deltas must conserve total replacement difference.");

        return new(
            CrudeParcelCostBridgeKind.ComponentRevision,
            claimId,
            priorClaim.RevisionId,
            nextClaim.RevisionId,
            priorClaim.Status != nextClaim.Status,
            priorClaim.RevisionId != nextClaim.RevisionId,
            FromMinorUnits(totalDeltaMinor, policy.Currency, policy.Rounding),
            deltas.ToImmutable(),
            FromMinorUnits(stockDeltaMinor, policy.Currency, policy.Rounding));
    }

    public static CrudeParcelCostBridge BridgeInitialAdoption(
        CrudeParcelCostPolicy policy,
        CrudeParcelCostAssessment priorIncomplete,
        CrudeParcelCostAssessment nextComplete)
    {
        RequirePolicyAndScope(policy, priorIncomplete?.Scope!);
        if (priorIncomplete is null || nextComplete is null)
            throw Error("crude_parcel_cost_input", "Supply prior incomplete and initial complete assessments.");
        RequireMatchingManifest(policy, priorIncomplete, nextComplete);
        if (priorIncomplete.Completeness != CrudeParcelCostCompleteness.Incomplete ||
            nextComplete.Completeness != CrudeParcelCostCompleteness.Complete ||
            nextComplete.CompleteTotals is null)
            throw Error("crude_parcel_cost_manifest_mismatch", "Initial adoption bridge requires moving from incomplete coverage to complete admitted coverage.");

        var nextByComp = nextComplete.Components.ToDictionary(c => c.ComponentId);
        foreach (var pc in priorIncomplete.Components)
        {
            if (!nextByComp.TryGetValue(pc.ComponentId, out var nc) ||
                nc.Kind != pc.Kind ||
                nc.SourceRevisionId != pc.SourceRevisionId ||
                nc.TotalAmount != pc.TotalAmount)
                throw Error("crude_parcel_cost_manifest_mismatch", "Initial adoption bridge must preserve all previously adopted components unchanged.");
        }

        var priorByComp = priorIncomplete.Components.ToDictionary(c => c.ComponentId);
        var deltas = ImmutableArray.CreateBuilder<CrudeParcelDispatchDelta>(nextComplete.DispatchAssignments.Length);
        var dispatchSum = BigInteger.Zero;
        for (var i = 0; i < nextComplete.DispatchAssignments.Length; i++)
        {
            var d = nextComplete.DispatchAssignments[i];
            var added = BigInteger.Zero;
            foreach (var comp in nextComplete.Components)
            {
                var prev = priorByComp.TryGetValue(comp.ComponentId, out var pc)
                    ? ToMinorUnits(pc.DispatchAmounts[i], policy.Rounding)
                    : BigInteger.Zero;
                added += ToMinorUnits(comp.DispatchAmounts[i], policy.Rounding) - prev;
            }
            dispatchSum += added;
            deltas.Add(new(d.Ordinal, d.DispatchId, d.SaleTradeId, d.SaleTradeRevision, FromMinorUnits(added, policy.Currency, policy.Rounding)));
        }

        var stockSum = BigInteger.Zero;
        var totalSum = BigInteger.Zero;
        foreach (var comp in nextComplete.Components)
        {
            var prevStock = priorByComp.TryGetValue(comp.ComponentId, out var pc)
                ? ToMinorUnits(pc.RemainingStockAmount, policy.Rounding)
                : BigInteger.Zero;
            var prevTotal = priorByComp.TryGetValue(comp.ComponentId, out var pc2)
                ? ToMinorUnits(pc2.TotalAmount, policy.Rounding)
                : BigInteger.Zero;
            stockSum += ToMinorUnits(comp.RemainingStockAmount, policy.Rounding) - prevStock;
            totalSum += ToMinorUnits(comp.TotalAmount, policy.Rounding) - prevTotal;
        }
        if (dispatchSum + stockSum != totalSum)
            throw Error("crude_parcel_cost_conservation", "Initial adoption amounts must conserve admitted component totals.");

        return new(
            CrudeParcelCostBridgeKind.InitialCoverageAdoption,
            null,
            null,
            null,
            false,
            true,
            FromMinorUnits(totalSum, policy.Currency, policy.Rounding),
            deltas.ToImmutable(),
            FromMinorUnits(stockSum, policy.Currency, policy.Rounding));
    }

    public static void VerifySubmittedDetermination(
        CrudeParcelCostPolicy policy,
        CrudeParcelCostAssessment expected,
        ImmutableArray<CrudeParcelDispatchCostAssignment> submittedDispatches,
        Money submittedRemainingStock,
        ImmutableArray<CrudeParcelCostComponentAllocation>? submittedComponents = null)
    {
        RequirePolicyAndScope(policy, expected?.Scope!);
        if (expected is null || expected.Policy != policy ||
            expected.Completeness != CrudeParcelCostCompleteness.Complete ||
            expected.CompleteTotals is null || submittedDispatches.IsDefault || submittedRemainingStock is null)
            throw Error("crude_parcel_cost_tampered", "Complete cost determination verification requires exact dispatch and stock amounts.");
        if (submittedDispatches.Length != expected.DispatchAssignments.Length ||
            submittedRemainingStock != expected.CompleteTotals.RemainingStockCost)
            throw Error("crude_parcel_cost_tampered", "Submitted determination differs from the exact source-derived cost allocation.");
        for (var i = 0; i < expected.DispatchAssignments.Length; i++)
        {
            var e = expected.DispatchAssignments[i];
            var s = submittedDispatches[i];
            if (s is null || s.Ordinal != e.Ordinal || s.DispatchId != e.DispatchId || s.ReservationId != e.ReservationId ||
                s.SaleTradeId != e.SaleTradeId || s.SaleTradeRevision != e.SaleTradeRevision ||
                s.Quantity != e.Quantity || s.TotalAssignedCost != e.TotalAssignedCost)
                throw Error("crude_parcel_cost_tampered", "Submitted dispatch cost assignment differs from the exact source-derived allocation.");
        }
        if (submittedComponents is { } comps)
        {
            if (comps.IsDefault || comps.Length != expected.Components.Length)
                throw Error("crude_parcel_cost_tampered", "Submitted component cost allocations differ from the exact source-derived components.");
            for (var c = 0; c < expected.Components.Length; c++)
            {
                var ec = expected.Components[c];
                var sc = comps[c];
                if (sc is null || sc.ComponentId != ec.ComponentId || sc.Kind != ec.Kind ||
                    sc.SourceRevisionId != ec.SourceRevisionId || sc.TotalAmount != ec.TotalAmount ||
                    sc.RemainingStockAmount != ec.RemainingStockAmount ||
                    sc.DispatchAmounts.IsDefault || sc.DispatchAmounts.Length != ec.DispatchAmounts.Length)
                    throw Error("crude_parcel_cost_tampered", "Submitted component allocation differs from the exact source-derived calculation.");
                for (var i = 0; i < ec.DispatchAmounts.Length; i++)
                {
                    if (sc.DispatchAmounts[i] != ec.DispatchAmounts[i])
                        throw Error("crude_parcel_cost_tampered", "Submitted per-component dispatch allocation differs from the exact source-derived calculation.");
                }
            }
        }
    }

    private static CrudeParcelCostComponentAllocation AllocateComponent(
        CrudeParcelCostPolicy policy,
        Quantity parcelQuantity,
        ImmutableArray<CrudeParcelCostDispatch> dispatches,
        Guid componentId,
        CrudeParcelCostComponentKind kind,
        string label,
        bool isEstimated,
        Guid sourceRevisionId,
        Money totalAmount)
    {
        var totalMinor = ToMinorUnits(totalAmount, policy.Rounding);
        var parcelScaled = parcelQuantity.Amount.ScaledValue;
        var dispatchAmounts = ImmutableArray.CreateBuilder<Money>(dispatches.Length);
        var cumScaled = BigInteger.Zero;
        var prevCumMinor = BigInteger.Zero;

        foreach (var dispatch in dispatches)
        {
            cumScaled += dispatch.Quantity.Amount.ScaledValue;
            var nextCumMinor = IntegerRounding.RoundQuotient(totalMinor * cumScaled, parcelScaled, MidpointRounding.ToEven);
            dispatchAmounts.Add(FromMinorUnits(nextCumMinor - prevCumMinor, policy.Currency, policy.Rounding));
            prevCumMinor = nextCumMinor;
        }

        var remaining = FromMinorUnits(totalMinor - prevCumMinor, policy.Currency, policy.Rounding);
        return new(componentId, kind, label, isEstimated, sourceRevisionId, totalAmount, dispatchAmounts.ToImmutable(), remaining);
    }

    private static (Quantity Dispatched, Quantity Reserved, Quantity OwnedRemaining, Quantity Available) ValidateQuantities(
        CrudeParcelCostPolicy policy,
        CrudeParcelCostScope scope,
        ImmutableArray<CrudeParcelCostReservation> reservations,
        ImmutableArray<CrudeParcelCostDispatch> dispatches)
    {
        var specKey = scope.Quantity.Specification;
        var seenRes = new HashSet<Guid>();
        var resSales = new Dictionary<Guid, (Guid SaleTradeId, int SaleTradeRevision)>();
        var reservedTotal = default(ExactDecimal);
        foreach (var r in reservations)
        {
            if (r is null || r.ReservationId == Guid.Empty || !seenRes.Add(r.ReservationId) ||
                r.SaleTradeId == Guid.Empty || r.SaleTradeRevision < 1 || r.SaleTradeId == scope.PurchaseTradeId)
                throw Error("crude_parcel_cost_quantities", "Reservations require distinct durable identities and exact compatible sales.");
            RequireQuantity(r.RemainingQuantity, specKey, "crude_parcel_cost_quantities");
            resSales[r.ReservationId] = (r.SaleTradeId, r.SaleTradeRevision);
            reservedTotal += r.RemainingQuantity.Amount;
        }

        var seenDisp = new HashSet<Guid>();
        var dispatchedTotal = default(ExactDecimal);
        for (var i = 0; i < dispatches.Length; i++)
        {
            var d = dispatches[i];
            if (d is null || d.Ordinal != i + 1 || d.DispatchId == Guid.Empty || !seenDisp.Add(d.DispatchId) ||
                d.ReservationId == Guid.Empty || d.SaleTradeId == Guid.Empty || d.SaleTradeRevision < 1 ||
                d.SaleTradeId == scope.PurchaseTradeId || !d.TitleTransferred)
                throw Error("crude_parcel_cost_quantities", "Dispatches require contiguous allocation ordinals, distinct native identities and confirmed outward title.");
            if (resSales.TryGetValue(d.ReservationId, out var boundSale) && boundSale != (d.SaleTradeId, d.SaleTradeRevision))
                throw Error("crude_parcel_cost_quantities", "Dispatches sharing a reservation identity must match the exact sale trade and revision.");
            resSales[d.ReservationId] = (d.SaleTradeId, d.SaleTradeRevision);
            RequireQuantity(d.Quantity, specKey, "crude_parcel_cost_quantities");
            RequireTime(d.DispatchedAt, "crude_parcel_cost_quantities");
            dispatchedTotal += d.Quantity.Amount;
        }

        if (dispatchedTotal.CompareTo(scope.Quantity.Amount) > 0)
            throw Error("crude_parcel_cost_quantities", "Total dispatched quantity cannot exceed parcel quantity.");
        var ownedRemaining = scope.Quantity.Amount - dispatchedTotal;
        if (reservedTotal.CompareTo(ownedRemaining) > 0)
            throw Error("crude_parcel_cost_quantities", "Remaining undispatched reservations cannot exceed remaining owned parcel stock.");
        var available = ownedRemaining - reservedTotal;
        return (new(dispatchedTotal, specKey), new(reservedTotal, specKey), new(ownedRemaining, specKey), new(available, specKey));
    }

    private static ImmutableArray<CrudeParcelFreightClaim> ValidateFreightCoverage(
        CrudeParcelCostPolicy policy,
        CrudeParcelCostScope scope,
        CrudeParcelFreightCoverage coverage,
        int? lifetimeClaimCount,
        int? acceptedRevisionCount)
    {
        if (lifetimeClaimCount is { } lc && (lc < 0 || lc > policy.MaxLifetimeClaims))
            throw Error("crude_parcel_cost_claim_limit", $"Freight claims exceed the selected lifetime limit of {policy.MaxLifetimeClaims} per parcel.");
        if (acceptedRevisionCount is { } rc && (rc < 0 || rc > policy.MaxAcceptedFreightRevisions))
            throw Error("crude_parcel_cost_revision_limit", $"Accepted freight revisions exceed the selected lifetime limit of {policy.MaxAcceptedFreightRevisions} per parcel.");

        if (coverage.Kind == CrudeParcelFreightCoverageKind.Missing)
        {
            if (!coverage.Claims.IsDefaultOrEmpty || coverage.NoFreightEvidence is not null)
                throw Error("crude_parcel_cost_input", "Missing freight coverage cannot carry claims or a no-freight election.");
            return [];
        }

        if (coverage.Kind == CrudeParcelFreightCoverageKind.NoFreightElected)
        {
            if (!coverage.Claims.IsDefaultOrEmpty || string.IsNullOrWhiteSpace(coverage.NoFreightEvidence))
                throw Error("crude_parcel_cost_input", "An explicit no-freight election requires evidence and zero freight claims.");
            return [];
        }

        if (coverage.Claims.IsDefaultOrEmpty)
            throw Error("crude_parcel_cost_input", "Selected freight coverage requires at least one pinned claim line; use an explicit no-freight election otherwise.");

        var effectiveClaims = lifetimeClaimCount ?? coverage.Claims.Length;
        if (effectiveClaims < coverage.Claims.Length || effectiveClaims > policy.MaxLifetimeClaims)
            throw Error("crude_parcel_cost_claim_limit", $"Freight claims exceed the selected lifetime limit of {policy.MaxLifetimeClaims} per parcel.");

        var seenClaimIds = new HashSet<Guid>();
        var seenRevisionIds = new HashSet<Guid>();
        var seenClaimKeys = new HashSet<(Guid, string)>();
        var seenDocLines = new HashSet<(Guid, string, string)>();
        long minRevisions = 0;

        foreach (var claim in coverage.Claims)
        {
            if (claim is null || claim.ClaimId == Guid.Empty || claim.ClaimId == scope.ReceiptId ||
                claim.RevisionId == Guid.Empty ||
                claim.SupplierId == Guid.Empty || claim.SupplierRevision < 1 ||
                string.IsNullOrWhiteSpace(claim.ClaimKey) || string.IsNullOrWhiteSpace(claim.ServiceCoverage) ||
                string.IsNullOrWhiteSpace(claim.Evidence) || !Enum.IsDefined(claim.Status) ||
                !Enum.IsDefined(claim.Category) || claim.Revision < 1 ||
                (claim.Revision == 1 ? claim.PreviousRevisionId is not null : claim.PreviousRevisionId is null || claim.PreviousRevisionId == Guid.Empty || claim.PreviousRevisionId == claim.RevisionId) ||
                claim.TotalAmount is null)
                throw Error("crude_parcel_cost_freight", "Freight claim requires stable identity, exact supplier revision, incurred evidence and valid revision lineage.");
            minRevisions = checked(minRevisions + claim.Revision);
            if (claim.Category != CrudeParcelChargeCategory.InboundFreight)
                throw Error("crude_parcel_cost_unsupported_charge", "Only separately borne incurred inbound freight is supported in this first profile.");
            if (!claim.IsIncurred)
                throw Error("crude_parcel_cost_unperformed_freight", "Unperformed forecast freight cannot be admitted as incurred cost.");
            RequireNonOverlap(claim.NonOverlapEvidence);
            RequireCurrency(claim.TotalAmount.Currency, policy.Currency);
            if (claim.TotalAmount.Amount.CompareTo(default) < 0)
                throw Error("crude_parcel_cost_negative_total", "Negative total freight cost is unsupported in this first profile.");
            RequireMinorUnitPrecision(claim.TotalAmount, policy.Rounding);
            RequireTime(claim.EffectiveAt, "crude_parcel_cost_freight");

            if (!seenClaimIds.Add(claim.ClaimId) || !seenRevisionIds.Add(claim.RevisionId) ||
                !seenClaimKeys.Add((claim.SupplierId, claim.ClaimKey.Trim().ToUpperInvariant())))
                throw Error("crude_parcel_cost_freight", "Freight claim identities, revision identities and supplier claim keys must be distinct.");

            if (claim.Status == CrudeParcelFreightStatus.Actual)
            {
                if (string.IsNullOrWhiteSpace(claim.ExternalDocumentId) || string.IsNullOrWhiteSpace(claim.ExternalLineKey))
                    throw Error("crude_parcel_cost_freight", "Actual freight evidence requires exact supplier document and line identities.");
                // Duplicate detection uses stable supplier ID across counterparty revisions.
                var docKey = (claim.SupplierId, claim.ExternalDocumentId.Trim().ToUpperInvariant(), claim.ExternalLineKey.Trim().ToUpperInvariant());
                if (!seenDocLines.Add(docKey))
                    throw Error("crude_parcel_cost_duplicate_document_line", "An actual supplier freight document line cannot be reused across claims or revisions.");
            }
        }

        long effectiveRevisions = acceptedRevisionCount ?? minRevisions;
        if (effectiveRevisions < minRevisions || effectiveRevisions > policy.MaxAcceptedFreightRevisions)
            throw Error("crude_parcel_cost_revision_limit", $"Accepted freight revisions exceed the selected lifetime limit of {policy.MaxAcceptedFreightRevisions} per parcel.");

        return coverage.Claims;
    }

    private static CrudeParcelAcquisitionEvidence ValidateAcquisitionAmount(
        CrudeAcquisitionEvidenceKind kind,
        Guid sourceId,
        CrudeParcelCostScope scope,
        ExactDecimal fixedUnitPrice,
        ExactDecimal quoteMultiplier,
        Money signedCash,
        CrudeCashRounding rounding,
        DateTimeOffset effectiveAt,
        string nonOverlap)
    {
        var expectedSigned = ComputeExpectedSignedCash(fixedUnitPrice, quoteMultiplier, scope.Quantity, signedCash.Currency, rounding);
        if (signedCash != expectedSigned || signedCash.Amount.CompareTo(default) > 0)
            throw Error("crude_parcel_cost_acquisition", "Acquisition amount must equal the exact cumulative rounded fixed-price consideration.");
        var admittedCost = new Money(default(ExactDecimal) - signedCash.Amount, signedCash.Currency);
        return new(kind, sourceId, scope.ReceiptId, scope.PurchaseTradeId, scope.PurchaseTradeRevision,
            scope.PurchaseInstrumentId, scope.Quantity, signedCash, admittedCost, effectiveAt, nonOverlap);
    }

    private static Money ComputeExpectedSignedCash(
        ExactDecimal fixedUnitPrice,
        ExactDecimal quoteMultiplier,
        Quantity quantity,
        ReferenceKey currency,
        CrudeCashRounding rounding)
    {
        var unit = new PriceUnit(currency, quantity.Specification, quoteMultiplier);
        var allocated = CrudeReceiptCash.AllocateInvoice(
            new UnitPrice(fixedUnitPrice, unit), ExactDecimal.Parse("-1"),
            new Quantity(default, quantity.Specification), quantity, rounding);
        return allocated.Amount;
    }

    private static void ValidateAdmittedAcquisition(
        CrudeParcelCostPolicy policy, CrudeParcelCostScope scope, CrudeParcelAcquisitionEvidence acquisition)
    {
        if (!Enum.IsDefined(acquisition.EvidenceKind) ||
            acquisition.SourceId == Guid.Empty ||
            (acquisition.EvidenceKind == CrudeAcquisitionEvidenceKind.AcceptedReceiptTerms && acquisition.SourceId != scope.ReceiptId) ||
            acquisition.ReceiptId != scope.ReceiptId ||
            acquisition.PurchaseTradeId != scope.PurchaseTradeId ||
            acquisition.PurchaseTradeRevision != scope.PurchaseTradeRevision ||
            acquisition.PurchaseInstrumentId != scope.PurchaseInstrumentId ||
            acquisition.Quantity != scope.Quantity ||
            acquisition.SignedCash is null || acquisition.AdmittedCost is null)
            throw Error("crude_parcel_cost_acquisition", "Acquisition evidence must pin the enrolled receipt and purchase revision.");
        RequireCurrency(acquisition.SignedCash.Currency, policy.Currency);
        RequireCurrency(acquisition.AdmittedCost.Currency, policy.Currency);
        RequireMinorUnitPrecision(acquisition.SignedCash, policy.Rounding);
        RequireMinorUnitPrecision(acquisition.AdmittedCost, policy.Rounding);
        if (acquisition.SignedCash.Amount.CompareTo(default) > 0 ||
            acquisition.AdmittedCost.Amount != default(ExactDecimal) - acquisition.SignedCash.Amount)
            throw Error("crude_parcel_cost_acquisition", "Admitted acquisition cost must equal negated nonpositive signed cash.");
        RequireNonOverlap(acquisition.GoodsOnlyNonOverlapEvidence);
        RequireTime(acquisition.EffectiveAt, "crude_parcel_cost_acquisition");
    }

    private static void RequireMatchingManifest(
        CrudeParcelCostPolicy policy, CrudeParcelCostAssessment prior, CrudeParcelCostAssessment next)
    {
        if (prior.Policy != policy || next.Policy != policy || prior.Scope != next.Scope ||
            prior.DispatchAssignments.Length != next.DispatchAssignments.Length)
            throw Error("crude_parcel_cost_manifest_mismatch", "Cost bridge requires identical policy, parcel scope and complete current dispatch manifest.");
        for (var i = 0; i < prior.DispatchAssignments.Length; i++)
        {
            var a = prior.DispatchAssignments[i];
            var b = next.DispatchAssignments[i];
            if (a.Ordinal != b.Ordinal || a.DispatchId != b.DispatchId || a.ReservationId != b.ReservationId ||
                a.SaleTradeId != b.SaleTradeId || a.SaleTradeRevision != b.SaleTradeRevision || a.Quantity != b.Quantity)
                throw Error("crude_parcel_cost_manifest_mismatch", "Cost bridge cannot subtract statements across differing dispatch manifests.");
        }
    }

    private static void RequirePolicyAndScope(CrudeParcelCostPolicy policy, CrudeParcelCostScope scope)
    {
        if (policy is null || policy.PolicyId == Guid.Empty || policy.Version < 1 ||
            string.IsNullOrWhiteSpace(policy.ProfileCode) || policy.QuantitySpecification is null ||
            policy.MaxLifetimeClaims < 1 || policy.MaxAcceptedFreightRevisions < 1)
            throw Error("crude_parcel_cost_policy", "Select an explicit published parcel cost policy.");
        Money.RequireKey(policy.Currency);
        Money.RequireKey(policy.QuantitySpecification.Key);
        RequireRounding(policy.Rounding);
        if (policy.QuantitySpecification.Dimension.Code != "volume")
            throw Error("crude_parcel_cost_policy", "Parcel cost policy requires an exact standard-volume specification.");
        if (scope is null || scope.ParcelId == Guid.Empty || scope.FulfillmentPlanId == Guid.Empty ||
            scope.ReceiptId == Guid.Empty || scope.PurchaseTradeId == Guid.Empty || scope.PurchaseTradeRevision < 1 ||
            scope.PurchaseInstrumentId == Guid.Empty || scope.LegalEntityId == Guid.Empty || scope.LegalEntityRevision < 1 ||
            scope.AccountingBookId == Guid.Empty || scope.AccountingBookCoverageRevision < 1 || scope.TradingBookId == Guid.Empty)
            throw Error("crude_parcel_cost_scope", "Parcel cost scope requires exact pinned parcel, fulfillment, receipt, trade, entity and book identities.");
        RequireQuantity(scope.Quantity, policy.QuantitySpecification.Key, "crude_parcel_cost_scope");
    }

    private static void RequireCurrency(ReferenceKey actual, ReferenceKey expected)
    {
        Money.RequireKey(actual);
        if (actual != expected)
            throw Error("currency_mismatch", "All parcel cost sources must match the exact pinned policy currency revision.");
    }

    private static void RequireSameRounding(CrudeCashRounding actual, CrudeCashRounding expected)
    {
        RequireRounding(actual);
        if (actual != expected)
            throw Error("crude_cash_rounding", "Source rounding convention must match the selected parcel cost policy.");
    }

    private static void RequireFullQuantity(Quantity actual, Quantity expected, string code)
    {
        RequireQuantity(actual, expected.Specification, code);
        if (actual != expected)
            throw Error(code, "First-profile acquisition coverage must equal the whole enrolled parcel receipt quantity.");
    }

    private static void RequireNonOverlap(string? evidence)
    {
        if (string.IsNullOrWhiteSpace(evidence))
            throw Error("crude_parcel_cost_overlap", "Supply explicit evidence that acquisition and inbound freight coverages do not overlap.");
    }

    private static BigInteger MinorUnitStep(CrudeCashRounding rounding) =>
        BigInteger.Pow(10, 18 - rounding.DecimalPlaces);

    private static void RequireMinorUnitPrecision(Money amount, CrudeCashRounding rounding)
    {
        if (amount.Amount.ScaledValue % MinorUnitStep(rounding) != 0)
            throw Error("crude_parcel_cost_precision", "Admitted cost amounts must be exactly representable in currency minor units without re-rounding.");
    }

    private static BigInteger ToMinorUnits(Money amount, CrudeCashRounding rounding)
    {
        var step = MinorUnitStep(rounding);
        var minor = BigInteger.DivRem(amount.Amount.ScaledValue, step, out var rem);
        if (!rem.IsZero)
            throw Error("crude_parcel_cost_precision", "Amount is not exact in selected currency minor units.");
        return minor;
    }

    private static Money FromMinorUnits(BigInteger minorUnits, ReferenceKey currency, CrudeCashRounding rounding) =>
        new(ExactDecimal.FromScaled(minorUnits * MinorUnitStep(rounding)), currency);
}
