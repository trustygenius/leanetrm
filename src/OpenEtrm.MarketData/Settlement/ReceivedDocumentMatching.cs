using System.Collections.Immutable;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Settlement;

// Shared P46 Phase E received counterparty/operator invoice matching and dispute contracts (D607).
// Product-agnostic: any product module supplies typed expected-obligation matches using exact native
// source identities and signed commercial amounts (negative = pay, positive = receive). Zero matching
// tolerances are invented: any non-zero variance must be explicitly accepted or disputed with a reason.
public static class ReceivedDocumentPolicy
{
    public const string KindInvoice = "invoice";
    public const string KindCreditNote = "credit_note";
    public const string KindNetStatement = "net_statement";

    public const string StatusMatched = "matched";
    public const string StatusVarianceAccepted = "variance_accepted";
    public const string StatusDisputed = "disputed";
    public const string StatusResolvedRejected = "resolved_rejected";
    public const string StatusResolvedSuperseded = "resolved_superseded";

    public const string StateUnmatched = "unmatched";
    public const string StateMatched = "matched";
    public const string StatePartiallyMatched = "partially_matched";
    public const string StateVarianceAccepted = "variance_accepted";
    public const string StateDisputed = "disputed";
    public const string StateOverallocated = "overallocated";

    public static bool IsValidKind(string? kind) => kind is KindInvoice or KindCreditNote or KindNetStatement;

    public static bool IsValidInitialStatus(string? status) =>
        status is StatusMatched or StatusVarianceAccepted or StatusDisputed;

    public static bool IsValidDisputeStatus(string? status) =>
        status is StatusDisputed or StatusVarianceAccepted or StatusResolvedRejected or StatusResolvedSuperseded;

    public static bool IsTerminalStatus(string? status) =>
        status is StatusResolvedRejected or StatusResolvedSuperseded;

    public static bool IsActiveStatus(string? status) => !IsTerminalStatus(status);
}

public sealed record ReceivedDocumentHeader(
    Guid Id,
    Guid LegalEntityId,
    Guid CounterpartyId,
    string? AgreementCode,
    DateOnly? ServiceMonth,
    string CounterpartyReference,
    string DocumentKind,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    Money InvoicedAmount,
    string? AttachmentDigest,
    string Evidence);

public sealed record ReceivedDisputeRevision(
    Guid Id,
    int Revision,
    Guid? PreviousId,
    string Status,
    string Reason,
    string Evidence,
    DateTimeOffset EffectiveAt);

public sealed record ReceivedMatchLineFact(
    Guid MatchId,
    string Product,
    Guid SourceId,
    int Direction,
    string SourceLabel,
    Money ExpectedAmount,
    Money InvoicedAmount,
    string InitialStatus,
    string? Reason,
    ImmutableArray<ReceivedDisputeRevision> Disputes);

public sealed record AssessedReceivedMatchLine(
    Guid MatchId,
    string Product,
    Guid SourceId,
    int Direction,
    string SourceLabel,
    Money ExpectedAmount,
    Money InvoicedAmount,
    Money Variance,
    string InitialStatus,
    string CurrentStatus,
    bool Active,
    string? Reason,
    ImmutableArray<ReceivedDisputeRevision> Disputes);

public sealed record ReceivedDocumentAssessment(
    ReceivedDocumentHeader Header,
    ImmutableArray<AssessedReceivedMatchLine> Matches,
    Money MatchedInvoicedTotal,
    Money ExpectedTotal,
    Money TotalVariance,
    Money UnallocatedAmount,
    string State,
    ImmutableArray<string> Refusals);

public static class ReceivedDocumentMatching
{
    public static void ValidateHeader(ReceivedDocumentHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (header.Id == Guid.Empty || header.LegalEntityId == Guid.Empty || header.CounterpartyId == Guid.Empty)
            throw new MarketDataException("received_document_input", "Supply valid document, legal entity and counterparty identities.");
        if (!ReceivedDocumentPolicy.IsValidKind(header.DocumentKind))
            throw new MarketDataException("received_document_input", "Choose invoice, credit_note or net_statement.");
        if (string.IsNullOrWhiteSpace(header.CounterpartyReference) || header.CounterpartyReference.Trim().Length > 128)
            throw new MarketDataException("received_document_input", "Supply a counterparty reference between 1 and 128 characters.");
        if (header.DueDate < header.InvoiceDate)
            throw new MarketDataException("received_document_input", "Due date cannot precede invoice date.");
        if (header.ServiceMonth is { } month && month.Day != 1)
            throw new MarketDataException("received_document_input", "Service month must be the first day of the month.");
        if (header.InvoicedAmount.Amount.CompareTo(default) == 0)
            throw new MarketDataException("received_document_input", "Received document invoiced amount must be non-zero.");
        if (header.AttachmentDigest is { } digest)
        {
            var trimmed = digest.Trim();
            if (trimmed.Length != 64 || !trimmed.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                throw new MarketDataException("received_document_input", "Attachment digest must be a 64-character lowercase SHA-256 hex digest.");
        }
        if (string.IsNullOrWhiteSpace(header.Evidence) || header.Evidence.Trim().Length > 500)
            throw new MarketDataException("received_document_input", "Supply review evidence between 1 and 500 characters.");
    }

    public static Money ValidateMatchProposal(
        Money expectedAmount,
        Money invoicedAmount,
        string initialStatus,
        string? reason)
    {
        if (expectedAmount.Currency != invoicedAmount.Currency)
            throw new MarketDataException("received_document_currency_mismatch", "Matched expected and invoiced amounts must share the exact currency revision.");
        if (!ReceivedDocumentPolicy.IsValidInitialStatus(initialStatus))
            throw new MarketDataException("received_match_input", "Choose matched, variance_accepted or disputed.");
        var variance = invoicedAmount.Subtract(expectedAmount);
        // Zero silent tolerances: any non-zero variance requires explicit acceptance or dispute with a reason.
        if (variance.Amount.CompareTo(default) != 0 && initialStatus == ReceivedDocumentPolicy.StatusMatched)
            throw new MarketDataException("received_match_variance_review_required",
                "Non-zero variance cannot be marked matched; record explicit variance_accepted or disputed with a reason.");
        if (initialStatus != ReceivedDocumentPolicy.StatusMatched && string.IsNullOrWhiteSpace(reason))
            throw new MarketDataException("received_match_reason_required",
                "Supply an explicit reason when accepting a variance or opening a dispute.");
        if (reason is not null && reason.Trim().Length > 500)
            throw new MarketDataException("received_match_input", "Match reason must be 500 characters or fewer.");
        return variance;
    }

    public static void ValidateDisputeTransition(
        string currentStatus,
        string nextStatus,
        string? reason,
        string? evidence)
    {
        if (!ReceivedDocumentPolicy.IsValidDisputeStatus(nextStatus))
            throw new MarketDataException("received_dispute_input", "Choose a supported dispute status.");
        if (ReceivedDocumentPolicy.IsTerminalStatus(currentStatus))
            throw new MarketDataException("received_dispute_terminal", "A rejected or superseded match cannot transition again.");
        if (currentStatus == nextStatus)
            throw new MarketDataException("received_dispute_transition", "A dispute revision must change the match status.");
        if (currentStatus == ReceivedDocumentPolicy.StatusMatched && nextStatus != ReceivedDocumentPolicy.StatusDisputed)
            throw new MarketDataException("received_dispute_transition", "An exact match can only transition to disputed.");
        if (currentStatus == ReceivedDocumentPolicy.StatusVarianceAccepted && nextStatus != ReceivedDocumentPolicy.StatusDisputed)
            throw new MarketDataException("received_dispute_transition", "An accepted variance can only transition to disputed.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
            throw new MarketDataException("received_dispute_input", "Supply a dispute or resolution reason between 1 and 500 characters.");
        if (string.IsNullOrWhiteSpace(evidence) || evidence.Trim().Length > 500)
            throw new MarketDataException("received_dispute_input", "Supply dispute resolution evidence between 1 and 500 characters.");
    }

    public static ReceivedDocumentAssessment Assess(
        ReceivedDocumentHeader header,
        IEnumerable<ReceivedMatchLineFact> matchFacts)
    {
        ValidateHeader(header);
        var currency = header.InvoicedAmount.Currency;
        var zero = new Money(default, currency);
        var refusals = ImmutableArray.CreateBuilder<string>();
        var assessed = ImmutableArray.CreateBuilder<AssessedReceivedMatchLine>();
        var seenSources = new HashSet<(string Product, Guid SourceId, int Direction)>();

        foreach (var line in matchFacts.OrderBy(m => m.Product, StringComparer.Ordinal).ThenBy(m => m.SourceId).ThenBy(m => m.Direction).ThenBy(m => m.MatchId))
        {
            if (string.IsNullOrWhiteSpace(line.Product) || line.Direction is not (-1 or 1))
                throw new MarketDataException("received_match_input", "Each match line must name its product adapter and direction (-1 or 1).");
            if (line.ExpectedAmount.Currency != currency || line.InvoicedAmount.Currency != currency)
            {
                refusals.Add("received_document_currency_mismatch");
                continue;
            }
            if (!seenSources.Add((line.Product, line.SourceId, line.Direction)))
            {
                refusals.Add("received_match_duplicate_source");
                continue;
            }
            var variance = ValidateMatchProposal(line.ExpectedAmount, line.InvoicedAmount, line.InitialStatus, line.Reason);
            var orderedDisputes = line.Disputes.OrderBy(d => d.Revision).ToImmutableArray();
            var status = line.InitialStatus;
            Guid? expectedPrev = null;
            for (var i = 0; i < orderedDisputes.Length; i++)
            {
                var d = orderedDisputes[i];
                if (d.Revision != i + 1 || d.PreviousId != expectedPrev)
                    throw new MarketDataException("received_dispute_chain", "Dispute revisions must form a contiguous linear chain.");
                ValidateDisputeTransition(status, d.Status, d.Reason, d.Evidence);
                status = d.Status;
                expectedPrev = d.Id;
            }
            assessed.Add(new AssessedReceivedMatchLine(
                line.MatchId,
                line.Product,
                line.SourceId,
                line.Direction,
                line.SourceLabel,
                line.ExpectedAmount,
                line.InvoicedAmount,
                variance,
                line.InitialStatus,
                status,
                ReceivedDocumentPolicy.IsActiveStatus(status),
                line.Reason,
                orderedDisputes));
        }

        var lines = assessed.ToImmutable();
        var active = lines.Where(l => l.Active).ToImmutableArray();
        var matchedInvoiced = active.Aggregate(zero, (sum, l) => sum.Add(l.InvoicedAmount));
        var expectedTotal = active.Aggregate(zero, (sum, l) => sum.Add(l.ExpectedAmount));
        var totalVariance = matchedInvoiced.Subtract(expectedTotal);
        var unallocated = header.InvoicedAmount.Subtract(matchedInvoiced);

        var overallocated = false;
        if (!active.IsEmpty)
        {
            var headerSign = header.InvoicedAmount.Amount.CompareTo(default);
            var matchedSign = matchedInvoiced.Amount.CompareTo(default);
            if (headerSign < 0 && matchedInvoiced.Amount.CompareTo(header.InvoicedAmount.Amount) < 0)
                overallocated = true;
            else if (headerSign > 0 && matchedInvoiced.Amount.CompareTo(header.InvoicedAmount.Amount) > 0)
                overallocated = true;
            else if (header.DocumentKind != ReceivedDocumentPolicy.KindNetStatement && matchedSign != 0 && matchedSign != headerSign)
                overallocated = true;
        }
        if (overallocated) refusals.Add("received_document_overallocated");

        string state;
        if (active.IsEmpty)
            state = ReceivedDocumentPolicy.StateUnmatched;
        else if (overallocated)
            state = ReceivedDocumentPolicy.StateOverallocated;
        else if (active.Any(l => l.CurrentStatus == ReceivedDocumentPolicy.StatusDisputed))
            state = ReceivedDocumentPolicy.StateDisputed;
        else if (unallocated.Amount.CompareTo(default) != 0)
            state = ReceivedDocumentPolicy.StatePartiallyMatched;
        else if (active.Any(l => l.CurrentStatus == ReceivedDocumentPolicy.StatusVarianceAccepted))
            state = ReceivedDocumentPolicy.StateVarianceAccepted;
        else
            state = ReceivedDocumentPolicy.StateMatched;

        return new ReceivedDocumentAssessment(
            header,
            lines,
            matchedInvoiced,
            expectedTotal,
            totalVariance,
            unallocated,
            state,
            refusals.Distinct(StringComparer.Ordinal).ToImmutableArray());
    }
}
