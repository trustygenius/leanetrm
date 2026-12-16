using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Settlement;
using OpenEtrm.Shared.Numerics;

internal static class ReceivedDocumentMatchingChecks
{
    static readonly ReferenceKey Usd = new(new(Guid.Parse("10000000-0000-0000-0000-000000000001"), Guid.Parse("20000000-0000-0000-0000-000000000001")), "usd");
    static readonly ReferenceKey UsdRev2 = new(new(Guid.Parse("10000000-0000-0000-0000-000000000001"), Guid.Parse("20000000-0000-0000-0000-000000000002")), "usd");

    static Money Amt(string value, ReferenceKey? currency = null) => new(ExactDecimal.Parse(value), currency ?? Usd);

    static void AssertThrows(Action action, string expectedCode)
    {
        try { action(); }
        catch (MarketDataException ex) when (ex.Code == expectedCode) { return; }
        throw new InvalidOperationException($"Expected MarketDataException({expectedCode}).");
    }

    public static void Run()
    {
        var entity = Guid.NewGuid();
        var vendor = Guid.NewGuid();

        // 1. Service vendor invoice WITHOUT an agreement (no fictitious gas agreement required) — exact match.
        var headerExact = new ReceivedDocumentHeader(
            Guid.NewGuid(), entity, vendor, null, new DateOnly(2026, 2, 1),
            "OP-INV-2026-02-001", ReceivedDocumentPolicy.KindInvoice,
            new DateOnly(2026, 3, 5), new DateOnly(2026, 3, 25),
            Amt("-520.00"), null, "Operator monthly fee statement PDF");

        var exactMatch = new ReceivedMatchLineFact(
            Guid.NewGuid(), "product_alpha", Guid.NewGuid(), -1, "Storage settlement rev 1",
            Amt("-520.00"), Amt("-520.00"), ReceivedDocumentPolicy.StatusMatched, null, []);

        var assessedExact = ReceivedDocumentMatching.Assess(headerExact, [exactMatch]);
        if (assessedExact.State != ReceivedDocumentPolicy.StateMatched ||
            assessedExact.MatchedInvoicedTotal.Amount != ExactDecimal.Parse("-520.00") ||
            assessedExact.ExpectedTotal.Amount != ExactDecimal.Parse("-520.00") ||
            assessedExact.TotalVariance.Amount.CompareTo(default) != 0 ||
            assessedExact.UnallocatedAmount.Amount.CompareTo(default) != 0 ||
            !assessedExact.Refusals.IsEmpty)
            throw new InvalidOperationException($"Unexpected exact match assessment: {assessedExact}");

        // 2. Zero-tolerance refusal: non-zero variance CANNOT be silently marked 'matched'.
        AssertThrows(
            () => ReceivedDocumentMatching.ValidateMatchProposal(Amt("-520.00"), Amt("-545.00"), ReceivedDocumentPolicy.StatusMatched, null),
            "received_match_variance_review_required");
        AssertThrows(
            () => ReceivedDocumentMatching.ValidateMatchProposal(Amt("-520.00"), Amt("-545.00"), ReceivedDocumentPolicy.StatusDisputed, "   "),
            "received_match_reason_required");

        // 3. Overbilled operator invoice (-545 vs expected -520 => variance -25): disputed then resolved variance_accepted.
        var headerOver = headerExact with { Id = Guid.NewGuid(), CounterpartyReference = "OP-INV-2026-02-002", InvoicedAmount = Amt("-545.00") };
        var disputedLine = new ReceivedMatchLineFact(
            Guid.NewGuid(), "product_alpha", Guid.NewGuid(), -1, "Storage settlement rev 1",
            Amt("-520.00"), Amt("-545.00"), ReceivedDocumentPolicy.StatusDisputed,
            "Operator billed extra compression surcharge not in contract", []);
        var assessedDisputed = ReceivedDocumentMatching.Assess(headerOver, [disputedLine]);
        if (assessedDisputed.State != ReceivedDocumentPolicy.StateDisputed ||
            assessedDisputed.TotalVariance.Amount != ExactDecimal.Parse("-25.00") ||
            assessedDisputed.UnallocatedAmount.Amount.CompareTo(default) != 0)
            throw new InvalidOperationException($"Unexpected disputed assessment: {assessedDisputed}");

        var resolutionId = Guid.NewGuid();
        var resolvedLine = disputedLine with
        {
            Disputes =
            [
                new ReceivedDisputeRevision(
                    resolutionId, 1, null, ReceivedDocumentPolicy.StatusVarianceAccepted,
                    "Verified FERC tariff surcharge amendment effective Feb 2026",
                    "Signed tariff notice #44", new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero))
            ]
        };
        var assessedResolved = ReceivedDocumentMatching.Assess(headerOver, [resolvedLine]);
        if (assessedResolved.State != ReceivedDocumentPolicy.StateVarianceAccepted ||
            assessedResolved.Matches[0].CurrentStatus != ReceivedDocumentPolicy.StatusVarianceAccepted ||
            assessedResolved.TotalVariance.Amount != ExactDecimal.Parse("-25.00"))
            throw new InvalidOperationException($"Unexpected resolved variance assessment: {assessedResolved}");

        // 4. Dispute rejection releases the claim from active totals (document becomes unmatched).
        var rejectedLine = disputedLine with
        {
            Disputes =
            [
                new ReceivedDisputeRevision(
                    Guid.NewGuid(), 1, null, ReceivedDocumentPolicy.StatusResolvedRejected,
                    "Operator acknowledged billing error and will reissue invoice",
                    "Operator credit email 2026-03-11", new DateTimeOffset(2026, 3, 11, 12, 0, 0, TimeSpan.Zero))
            ]
        };
        var assessedRejected = ReceivedDocumentMatching.Assess(headerOver, [rejectedLine]);
        if (assessedRejected.State != ReceivedDocumentPolicy.StateUnmatched ||
            assessedRejected.Matches[0].Active ||
            assessedRejected.MatchedInvoicedTotal.Amount.CompareTo(default) != 0 ||
            assessedRejected.UnallocatedAmount.Amount != ExactDecimal.Parse("-545.00"))
            throw new InvalidOperationException($"Unexpected rejected assessment: {assessedRejected}");

        // Terminal status cannot transition again.
        AssertThrows(
            () => ReceivedDocumentMatching.ValidateDisputeTransition(
                ReceivedDocumentPolicy.StatusResolvedRejected, ReceivedDocumentPolicy.StatusDisputed, "Reopen", "Note"),
            "received_dispute_terminal");

        // 5. Cross-product & dual-direction net statement matching (same bill id with +1 receive & -1 pay, plus another product).
        var dualBillId = Guid.NewGuid();
        var headerNet = new ReceivedDocumentHeader(
            Guid.NewGuid(), entity, vendor, "OMN-AG-01", new DateOnly(2026, 2, 1),
            "CP-NET-2026-02", ReceivedDocumentPolicy.KindNetStatement,
            new DateOnly(2026, 3, 5), new DateOnly(2026, 3, 25),
            Amt("-120.00"), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Counterparty net statement");
        var netAssessment = ReceivedDocumentMatching.Assess(headerNet,
        [
            new ReceivedMatchLineFact(Guid.NewGuid(), "product_alpha", dualBillId, 1, "Bill receive", Amt("420.00"), Amt("420.00"), ReceivedDocumentPolicy.StatusMatched, null, []),
            new ReceivedMatchLineFact(Guid.NewGuid(), "product_alpha", dualBillId, -1, "Bill pay", Amt("-20.00"), Amt("-20.00"), ReceivedDocumentPolicy.StatusMatched, null, []),
            new ReceivedMatchLineFact(Guid.NewGuid(), "product_beta", Guid.NewGuid(), -1, "Line B", Amt("-520.00"), Amt("-520.00"), ReceivedDocumentPolicy.StatusMatched, null, [])
        ]);
        if (netAssessment.State != ReceivedDocumentPolicy.StateMatched ||
            netAssessment.Matches.Length != 3 ||
            netAssessment.MatchedInvoicedTotal.Amount != ExactDecimal.Parse("-120.00") ||
            netAssessment.UnallocatedAmount.Amount.CompareTo(default) != 0)
            throw new InvalidOperationException($"Unexpected cross-product net assessment: {netAssessment}");

        // 6. Currency revision mismatch and over-allocation refusals.
        var badCurrency = ReceivedDocumentMatching.Assess(headerExact,
        [
            new ReceivedMatchLineFact(Guid.NewGuid(), "product_alpha", Guid.NewGuid(), -1, "Wrong rev", Amt("-520.00", UsdRev2), Amt("-520.00", UsdRev2), ReceivedDocumentPolicy.StatusMatched, null, [])
        ]);
        if (!badCurrency.Refusals.Contains("received_document_currency_mismatch"))
            throw new InvalidOperationException("Expected currency revision mismatch refusal.");

        var overallocated = ReceivedDocumentMatching.Assess(headerExact,
        [
            new ReceivedMatchLineFact(Guid.NewGuid(), "product_alpha", Guid.NewGuid(), -1, "Too large", Amt("-600.00"), Amt("-600.00"), ReceivedDocumentPolicy.StatusMatched, null, [])
        ]);
        if (overallocated.State != ReceivedDocumentPolicy.StateOverallocated ||
            !overallocated.Refusals.Contains("received_document_overallocated"))
            throw new InvalidOperationException("Expected overallocated state.");

        // 7. Partial matching leaves explicit unallocated balance.
        var partial = ReceivedDocumentMatching.Assess(headerExact,
        [
            new ReceivedMatchLineFact(Guid.NewGuid(), "product_alpha", Guid.NewGuid(), -1, "Part 1", Amt("-300.00"), Amt("-300.00"), ReceivedDocumentPolicy.StatusMatched, null, [])
        ]);
        if (partial.State != ReceivedDocumentPolicy.StatePartiallyMatched ||
            partial.UnallocatedAmount.Amount != ExactDecimal.Parse("-220.00"))
            throw new InvalidOperationException($"Unexpected partial match: {partial}");

        // 8. Invalid header dates / zero amount / invalid digest refuse.
        AssertThrows(
            () => ReceivedDocumentMatching.ValidateHeader(headerExact with { DueDate = new DateOnly(2026, 3, 1) }),
            "received_document_input");
        AssertThrows(
            () => ReceivedDocumentMatching.ValidateHeader(headerExact with { InvoicedAmount = Amt("0") }),
            "received_document_input");
        AssertThrows(
            () => ReceivedDocumentMatching.ValidateHeader(headerExact with { AttachmentDigest = "not-a-sha256" }),
            "received_document_input");

        Console.WriteLine("PASS D607 received document matching domain checks: exact, zero-tolerance variance, disputes, rejection release, cross-product net, currency revision, overallocation and partial matching.");
    }
}
