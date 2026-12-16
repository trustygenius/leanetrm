using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Settlement;

internal static class ReceivedDocumentApiChecks
{
    static void AssertThrows(Action action, string expectedCode)
    {
        try { action(); }
        catch (MarketDataException ex) when (ex.Code == expectedCode) { return; }
        throw new InvalidOperationException($"Expected MarketDataException({expectedCode}).");
    }

    public static void Run()
    {
        // 1. Verify error ownership and conflict classification.
        foreach (var code in new[] { "received_document_input", "received_match_variance_review_required", "received_dispute_terminal" })
            if (!ReceivedDocumentStore.Owns(code))
                throw new InvalidOperationException($"Expected ReceivedDocumentStore.Owns({code}) == true.");
        foreach (var code in new[] { "received_document_duplicate", "received_match_already_claimed", "received_dispute_stale" })
            if (!ReceivedDocumentStore.Conflict(code))
                throw new InvalidOperationException($"Expected ReceivedDocumentStore.Conflict({code}) == true.");

        // 2. Verify product-agnostic match payload builder merges source keys without allowing reserved overrides.
        var ctx = new FuturesReadRequest(Guid.NewGuid(), "physical_gas_fixed_quantity_v4", "current", null);
        var docId = Guid.NewGuid();
        var settleId = Guid.NewGuid();
        var req = new ReceivedDocumentMatchRequest(
            ctx, Guid.NewGuid(), docId, "product_alpha",
            JsonSerializer.SerializeToElement(new { settlementId = settleId }),
            "-520.00", ReceivedDocumentPolicy.StatusMatched, null, "Reviewed operator invoice PDF");
        var payload = JsonDocument.Parse(ReceivedDocumentStore.BuildMatchPayload(req)).RootElement;
        if (payload.GetProperty("receivedDocumentId").GetGuid() != docId ||
            payload.GetProperty("product").GetString() != "product_alpha" ||
            payload.GetProperty("settlementId").GetGuid() != settleId ||
            payload.GetProperty("invoicedAmount").GetString() != "-520.00")
            throw new InvalidOperationException($"Unexpected merged payload: {payload}");

        // Reject reserved key injection from source object.
        var badReq = req with { Source = JsonSerializer.SerializeToElement(new { product = "injected", settlementId = settleId }) };
        AssertThrows(() => ReceivedDocumentStore.BuildMatchPayload(badReq), "received_match_input");

        // Reject invalid initialStatus.
        var badStatus = req with { InitialStatus = "resolved_rejected" };
        AssertThrows(() => ReceivedDocumentStore.BuildMatchPayload(badStatus), "received_match_input");

        // Reject non-object source.
        var nonObject = req with { Source = JsonSerializer.SerializeToElement("not-an-object") };
        AssertThrows(() => ReceivedDocumentStore.BuildMatchPayload(nonObject), "received_match_input");

        Console.WriteLine("PASS D607 ReceivedDocumentStore API contract checks.");
    }
}
