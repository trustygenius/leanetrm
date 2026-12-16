using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Settlement;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReceivedDocumentReadRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    Guid? LegalEntityId = null,
    Guid? CounterpartyId = null,
    string? ServiceMonth = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReceivedDocumentRecordRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid LegalEntityId,
    [property: JsonRequired] Guid CounterpartyId,
    string? AgreementCode,
    string? ServiceMonth,
    [property: JsonRequired] string CounterpartyReference,
    [property: JsonRequired] string DocumentKind,
    [property: JsonRequired] string InvoiceDate,
    [property: JsonRequired] string DueDate,
    [property: JsonRequired] SettlementDocumentCurrency Currency,
    [property: JsonRequired] string InvoicedAmount,
    string? AttachmentDigest,
    [property: JsonRequired] string Evidence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReceivedDocumentMatchRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid ReceivedDocumentId,
    [property: JsonRequired] string Product,
    [property: JsonRequired] JsonElement Source,
    [property: JsonRequired] string InvoicedAmount,
    [property: JsonRequired] string InitialStatus,
    string? Reason,
    [property: JsonRequired] string Evidence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReceivedDocumentDisputeRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid ReceivedDocumentId,
    [property: JsonRequired] string Product,
    [property: JsonRequired] Guid MatchId,
    [property: JsonRequired] string Status,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] string Evidence,
    [property: JsonRequired] int ExpectedRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReceivedDocumentStatusRequest(
    [property: JsonRequired] Guid OperationId);

// Core P46 Phase E store for received counterparty/operator invoices, polymorphic product matching,
// and immutable dispute/resolution revisions (D607). Contains zero commodity switches.
public sealed class ReceivedDocumentStore(PreviewDatabase database)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly HashSet<string> ReservedMatchKeys = new(StringComparer.Ordinal)
    {
        "receivedDocumentId", "product", "invoicedAmount", "initialStatus", "reason", "evidence"
    };

    public static string Refusal(string code) => code switch
    {
        "received_document_input" => "Supply valid parties, counterparty reference, document kind, invoice/due dates, exact currency, non-zero amount and evidence.",
        "received_document_context" => "Retain a certified operation context before recording or matching received documents.",
        "received_document_currency" => "Choose a visible published currency revision.",
        "received_document_party" => "Choose a visible legal entity and counterparty.",
        "received_document_agreement" => "Choose a visible agreement matching the selected legal entity and counterparty.",
        "received_document_duplicate" => "A received document with this counterparty reference already exists with different details.",
        "received_document_unavailable" => "The selected received document is not visible in this context.",
        "received_document_limit" => "More than 500 received documents match. Narrow the entity, counterparty or service month filter.",
        "received_document_currency_mismatch" => "The matched native obligation currency revision does not match the received document currency.",
        "received_document_request_conflict" => "This operationId was already used for a different received-document command.",
        "received_match_input" => "Supply the received document, registered product adapter, native source keys, invoiced amount, status and review evidence.",
        "received_match_product" => "Choose a registered received-document product match adapter.",
        "received_match_source_unavailable" => "The selected native trade bill or settlement is not visible in this context.",
        "received_match_party_mismatch" => "The native obligation's legal entity and counterparty do not match the received document.",
        "received_match_scope_mismatch" => "The native obligation's agreement or service month does not match the received document scope.",
        "received_match_variance_review_required" => "Non-zero variance cannot be marked matched; record explicit variance_accepted or disputed with a reason.",
        "received_match_reason_required" => "Supply an explicit reason when accepting a variance or opening a dispute.",
        "received_match_duplicate" => "This native obligation is already matched on this received document with different terms.",
        "received_match_already_claimed" => "This native obligation is already actively matched on another received document.",
        "received_dispute_input" => "Supply the received document, product, match id, dispute status, reason, evidence and expected revision.",
        "received_dispute_match_unavailable" => "The selected match line is not visible on this received document.",
        "received_dispute_stale" => "Another dispute revision was recorded first. Refresh and review the latest revision.",
        "received_dispute_terminal" => "A rejected or superseded match line is terminal and cannot transition again.",
        "received_dispute_transition" => "Choose a valid dispute status transition.",
        _ => "Check the received document request."
    };

    public static bool Owns(string code) =>
        code.StartsWith("received_document_", StringComparison.Ordinal) ||
        code.StartsWith("received_match_", StringComparison.Ordinal) ||
        code.StartsWith("received_dispute_", StringComparison.Ordinal);

    public static bool Conflict(string code) => code is
        "received_document_duplicate" or
        "received_document_request_conflict" or
        "received_match_duplicate" or
        "received_match_already_claimed" or
        "received_dispute_stale";

    static void RequireWorking(FuturesReadRequest context)
    {
        if (context is not { KnowledgeMode: "current", ContextId: null })
            throw new MarketDataException("historical_read_only", "Return to working data before recording received invoices or disputes.");
    }

    static DateOnly? OptionalMonth(string? month)
    {
        if (string.IsNullOrWhiteSpace(month)) return null;
        var parsed = DateWorkspace.Date(month.Trim());
        if (parsed.Day != 1) throw new MarketDataException("received_document_input", "Service month must be the first day of the month.");
        return parsed;
    }

    public static string BuildMatchPayload(ReceivedDocumentMatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.OperationId == Guid.Empty || request.ReceivedDocumentId == Guid.Empty || string.IsNullOrWhiteSpace(request.Product))
            throw new MarketDataException("received_match_input", Refusal("received_match_input"));
        if (request.Source.ValueKind != JsonValueKind.Object)
            throw new MarketDataException("received_match_input", "Supply a JSON object in source identifying the native obligation.");
        if (!ReceivedDocumentPolicy.IsValidInitialStatus(request.InitialStatus))
            throw new MarketDataException("received_match_input", Refusal("received_match_input"));

        var merged = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["receivedDocumentId"] = request.ReceivedDocumentId,
            ["product"] = request.Product.Trim(),
            ["invoicedAmount"] = request.InvoicedAmount,
            ["initialStatus"] = request.InitialStatus,
            ["reason"] = request.Reason,
            ["evidence"] = request.Evidence
        };
        foreach (var prop in request.Source.EnumerateObject())
        {
            if (ReservedMatchKeys.Contains(prop.Name))
                throw new MarketDataException("received_match_input", $"Source payload cannot override reserved key '{prop.Name}'.");
            merged[prop.Name] = prop.Value;
        }
        return JsonSerializer.Serialize(merged, Json);
    }

    async Task<Guid> CaptureWriteContext(NpgsqlConnection c, InputFrame frame, CancellationToken ct)
    {
        var day = DateOnly.FromDateTime(frame.At.UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return (await new KnowledgeResolver(database.Manifest.CatalogId).Capture(c, new(day, null, "current"), ct)).Context.ContextId
            ?? throw new MarketDataException("received_document_context", Refusal("received_document_context"));
    }

    public async Task<object> Read(NpgsqlConnection c, InputFrame frame, ReceivedDocumentReadRequest request, CancellationToken ct)
    {
        var context = frame.ContextId ?? throw new MarketDataException("received_document_context", Refusal("received_document_context"));
        var month = OptionalMonth(request.ServiceMonth);
        var working = request.Context is { KnowledgeMode: "current", ContextId: null };
        object Optional(object? value) => value ?? DBNull.Value;
        var raw = await LifecycleNative.Read(c,
            "SELECT security.read_received_documents($1,$2,$3,$4::uuid,$5::uuid,$6::date,$7)::text", ct,
            database.Manifest.CatalogId, context, frame.At,
            Optional(request.LegalEntityId), Optional(request.CounterpartyId), Optional(month), working);
        return new
        {
            documents = raw.GetProperty("documents"),
            products = raw.GetProperty("products"),
            productLabels = raw.GetProperty("productLabels"),
            canRecord = raw.GetProperty("canRecord").GetBoolean(),
            canResolveDisputes = raw.GetProperty("canResolveDisputes").GetBoolean(),
            scope = "received_settlement_reconciliation_v1"
        };
    }

    public async Task<JsonElement> Record(NpgsqlConnection c, InputFrame frame, ReceivedDocumentRecordRequest request, CancellationToken ct)
    {
        RequireWorking(request.Context);
        if (request.OperationId == Guid.Empty) throw new MarketDataException("received_document_input", Refusal("received_document_input"));
        var invoiceDate = DateWorkspace.Date(request.InvoiceDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var dueDate = DateWorkspace.Date(request.DueDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var context = await CaptureWriteContext(c, frame, ct);
        var payload = JsonSerializer.Serialize(new
        {
            legalEntityId = request.LegalEntityId,
            counterpartyId = request.CounterpartyId,
            agreementCode = string.IsNullOrWhiteSpace(request.AgreementCode) ? null : request.AgreementCode.Trim(),
            serviceMonth = OptionalMonth(request.ServiceMonth)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            counterpartyReference = request.CounterpartyReference,
            documentKind = request.DocumentKind,
            invoiceDate,
            dueDate,
            currency = request.Currency,
            invoicedAmount = request.InvoicedAmount,
            attachmentDigest = string.IsNullOrWhiteSpace(request.AttachmentDigest) ? null : request.AttachmentDigest.Trim(),
            evidence = request.Evidence
        }, Json);
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.record_received_document($1,$2,$3::jsonb,$4,$5)::text",
            database.Manifest.CatalogId, request.OperationId, payload, frame.At, context);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> Match(NpgsqlConnection c, InputFrame frame, ReceivedDocumentMatchRequest request, CancellationToken ct)
    {
        RequireWorking(request.Context);
        var payload = BuildMatchPayload(request);
        var context = await CaptureWriteContext(c, frame, ct);
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.match_received_document($1,$2,$3::jsonb,$4,$5)::text",
            database.Manifest.CatalogId, request.OperationId, payload, frame.At, context);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> ResolveDispute(NpgsqlConnection c, InputFrame frame, ReceivedDocumentDisputeRequest request, CancellationToken ct)
    {
        RequireWorking(request.Context);
        if (request.OperationId == Guid.Empty) throw new MarketDataException("received_dispute_input", Refusal("received_dispute_input"));
        var context = await CaptureWriteContext(c, frame, ct);
        var payload = JsonSerializer.Serialize(new
        {
            receivedDocumentId = request.ReceivedDocumentId,
            product = request.Product,
            matchId = request.MatchId,
            status = request.Status,
            reason = request.Reason,
            evidence = request.Evidence,
            expectedRevision = request.ExpectedRevision
        }, Json);
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.resolve_received_dispute($1,$2,$3::jsonb,$4,$5)::text",
            database.Manifest.CatalogId, request.OperationId, payload, frame.At, context);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> Status(NpgsqlConnection c, Guid operationId, CancellationToken ct)
    {
        if (operationId == Guid.Empty) throw new MarketDataException("received_document_input", Refusal("received_document_input"));
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.received_document_command_status($1,$2)::text",
            database.Manifest.CatalogId, operationId);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }
}
