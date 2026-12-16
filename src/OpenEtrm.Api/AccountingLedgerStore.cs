using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountingLedgerReadRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    Guid? BookId = null,
    string? PeriodMonth = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountingAccountSpec(
    [property: JsonRequired] string AccountCode,
    [property: JsonRequired] string AccountName,
    [property: JsonRequired] string AccountRole,
    [property: JsonRequired] string NormalSide);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountingReferenceSpec(
    [property: JsonRequired] Guid CatalogId,
    [property: JsonRequired] Guid RevisionId,
    [property: JsonRequired] string Code);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountingRegisterBookRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid BookId,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Name,
    [property: JsonRequired] Guid LegalEntityId,
    [property: JsonRequired] Guid TradingBookId,
    [property: JsonRequired] AccountingReferenceSpec Currency,
    [property: JsonRequired] AccountingReferenceSpec Clock,
    [property: JsonRequired] AccountingAccountSpec[] Accounts);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountingProposePolicyRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid BookId,
    [property: JsonRequired] int ExpectedRevision,
    [property: JsonRequired] string InventoryCostingMethod,
    [property: JsonRequired] string StorageCapacityFeePolicy,
    [property: JsonRequired] string InjectionFeePolicy,
    [property: JsonRequired] string WithdrawalFeePolicy,
    [property: JsonRequired] string FuelShrinkagePolicy,
    [property: JsonRequired] string AccrualReversalPolicy,
    [property: JsonRequired] string RoundingPolicy,
    [property: JsonRequired] string Evidence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountingApprovePolicyRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid PolicyId,
    [property: JsonRequired] string Evidence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountingPeriodStateRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid BookId,
    [property: JsonRequired] string PeriodMonth,
    [property: JsonRequired] string State,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] int ExpectedRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountingCommandStatusRequest(
    [property: JsonRequired] Guid OperationId);

// Core D608 accounting ledger store: book registration over core accounting.books,
// dual-control policy revisions, fiscal period open/close transitions, balanced journals
// and trial balance reads. Contains zero product-module references.
public sealed class AccountingLedgerStore(PreviewDatabase database)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Refusal(string code) => code switch
    {
        "accounting_denied" => "Current authority does not permit this accounting operation.",
        "accounting_input" => "Supply valid book, policy, period, currency, clock and chart-of-accounts inputs.",
        "accounting_context" => "Retain a certified operation context before reading or posting accounting entries.",
        "accounting_currency_invalid" => "Choose a sealed visible published currency revision.",
        "accounting_clock_invalid" => "Choose a sealed published clock capture.",
        "accounting_scope_unavailable" => "Choose a visible legal entity and trading book.",
        "accounting_book_unavailable" => "The selected accounting book is not visible in this context.",
        "accounting_book_conflict" => "An accounting book with this ID or code already exists with different parameters.",
        "accounting_policy_invalid" => "Choose supported explicit accounting policy elections (zero silent defaults).",
        "accounting_policy_required" => "Approve an explicit accounting policy for this book before posting.",
        "accounting_policy_unavailable" => "The selected accounting policy revision is not visible in this context.",
        "accounting_policy_stale" => "Another policy revision was recorded first. Refresh and review the latest revision.",
        "accounting_policy_conflict" => "This policy revision was already approved with different details.",
        "accounting_approval" => "Policy approval requires a different enabled accountable human with ApproveLedgerPolicy and an active proposer.",
        "accounting_period_closed" => "The target accounting fiscal period is not open for posting.",
        "accounting_period_stale" => "Another fiscal period transition or later journal entry conflicts with this request. Refresh and retry.",
        "accounting_period_transition" => "The fiscal period is already in the requested state.",
        "accounting_account_mapping_missing" => "Every required posting account role must be mapped in the book's chart of accounts.",
        "accounting_journal_unbalanced" => "Posted journal batches must contain at least two positive lines with debits equal to credits.",
        "accounting_request_conflict" => "This operationId was already used for a different accounting command.",
        "accounting_currency_mismatch" => "Monetary inputs must match the exact accounting book currency revision.",
        _ => "Check the accounting request."
    };

    public static bool Owns(string code) => code is
        "accounting_denied" or
        "accounting_input" or
        "accounting_context" or
        "accounting_currency_invalid" or
        "accounting_clock_invalid" or
        "accounting_scope_unavailable" or
        "accounting_book_unavailable" or
        "accounting_book_conflict" or
        "accounting_policy_invalid" or
        "accounting_policy_required" or
        "accounting_policy_unavailable" or
        "accounting_policy_stale" or
        "accounting_policy_conflict" or
        "accounting_approval" or
        "accounting_period_closed" or
        "accounting_period_stale" or
        "accounting_period_transition" or
        "accounting_account_mapping_missing" or
        "accounting_journal_unbalanced" or
        "accounting_request_conflict" or
        "accounting_currency_mismatch";

    public static bool Conflict(string code) => code is
        "accounting_book_conflict" or
        "accounting_policy_stale" or
        "accounting_policy_conflict" or
        "accounting_period_stale" or
        "accounting_request_conflict";

    public static void RequireWorking(FuturesReadRequest context)
    {
        if (context is not { KnowledgeMode: "current", ContextId: null })
            throw new MarketDataException("historical_read_only", "Return to working data before posting accounting changes.");
    }

    public static DateOnly RequireMonth(string month, string errCode = "accounting_input")
    {
        var parsed = DateWorkspace.Date(month.Trim());
        if (parsed.Day != 1) throw new MarketDataException(errCode, "Period month must be the first day of the month.");
        return parsed;
    }

    public static async Task<Guid> CaptureWriteContext(PreviewDatabase database, NpgsqlConnection c, InputFrame frame, CancellationToken ct)
    {
        var day = DateOnly.FromDateTime(frame.At.UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return (await new KnowledgeResolver(database.Manifest.CatalogId).Capture(c, new(day, null, "current"), ct)).Context.ContextId
            ?? throw new MarketDataException("accounting_context", Refusal("accounting_context"));
    }

    public async Task<object> Read(NpgsqlConnection c, InputFrame frame, AccountingLedgerReadRequest request, bool working, CancellationToken ct)
    {
        var context = frame.ContextId ?? throw new MarketDataException("accounting_context", Refusal("accounting_context"));
        DateOnly? month = string.IsNullOrWhiteSpace(request.PeriodMonth) ? null : RequireMonth(request.PeriodMonth);
        object Optional(object? value) => value ?? DBNull.Value;
        var raw = await LifecycleNative.Read(c,
            "SELECT security.read_accounting_ledger($1,$2,$3,$4::uuid,$5::date,$6)::text", ct,
            database.Manifest.CatalogId, context, frame.At, Optional(request.BookId), Optional(month), working);
        return new
        {
            books = raw.GetProperty("books"),
            journalBatches = raw.GetProperty("journalBatches"),
            trialBalance = raw.GetProperty("trialBalance"),
            canProposePolicy = raw.GetProperty("canProposePolicy").GetBoolean(),
            canApprovePolicy = raw.GetProperty("canApprovePolicy").GetBoolean(),
            canPost = raw.GetProperty("canPost").GetBoolean(),
            canClosePeriods = raw.GetProperty("canClosePeriods").GetBoolean(),
            scope = "book_subledger_accounting_v1"
        };
    }

    public async Task<JsonElement> RegisterBook(NpgsqlConnection c, InputFrame frame, AccountingRegisterBookRequest request, CancellationToken ct)
    {
        RequireWorking(request.Context);
        var context = await CaptureWriteContext(database, c, frame, ct);
        var payload = JsonSerializer.Serialize(new
        {
            bookId = request.BookId,
            code = request.Code,
            name = request.Name,
            legalEntityId = request.LegalEntityId,
            tradingBookId = request.TradingBookId,
            currency = request.Currency,
            clock = request.Clock,
            accounts = request.Accounts
        }, Json);
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.register_accounting_book($1,$2,$3::jsonb,$4,$5)::text",
            database.Manifest.CatalogId, request.OperationId, payload, frame.At, context);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> ProposePolicy(NpgsqlConnection c, InputFrame frame, AccountingProposePolicyRequest request, CancellationToken ct)
    {
        RequireWorking(request.Context);
        var context = await CaptureWriteContext(database, c, frame, ct);
        var payload = JsonSerializer.Serialize(new
        {
            bookId = request.BookId,
            expectedRevision = request.ExpectedRevision,
            inventoryCostingMethod = request.InventoryCostingMethod,
            storageCapacityFeePolicy = request.StorageCapacityFeePolicy,
            injectionFeePolicy = request.InjectionFeePolicy,
            withdrawalFeePolicy = request.WithdrawalFeePolicy,
            fuelShrinkagePolicy = request.FuelShrinkagePolicy,
            accrualReversalPolicy = request.AccrualReversalPolicy,
            roundingPolicy = request.RoundingPolicy,
            evidence = request.Evidence
        }, Json);
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.propose_accounting_book_policy($1,$2,$3::jsonb,$4,$5)::text",
            database.Manifest.CatalogId, request.OperationId, payload, frame.At, context);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> ApprovePolicy(NpgsqlConnection c, InputFrame frame, AccountingApprovePolicyRequest request, CancellationToken ct)
    {
        RequireWorking(request.Context);
        var context = await CaptureWriteContext(database, c, frame, ct);
        var payload = JsonSerializer.Serialize(new { policyId = request.PolicyId, evidence = request.Evidence }, Json);
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.approve_accounting_book_policy($1,$2,$3::jsonb,$4,$5)::text",
            database.Manifest.CatalogId, request.OperationId, payload, frame.At, context);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> SetPeriodState(NpgsqlConnection c, InputFrame frame, AccountingPeriodStateRequest request, CancellationToken ct)
    {
        RequireWorking(request.Context);
        var periodMonth = RequireMonth(request.PeriodMonth).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var context = await CaptureWriteContext(database, c, frame, ct);
        var payload = JsonSerializer.Serialize(new
        {
            bookId = request.BookId,
            periodMonth,
            state = request.State,
            reason = request.Reason,
            expectedRevision = request.ExpectedRevision
        }, Json);
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.set_accounting_period_state($1,$2,$3::jsonb,$4,$5)::text",
            database.Manifest.CatalogId, request.OperationId, payload, frame.At, context);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> Status(NpgsqlConnection c, Guid operationId, CancellationToken ct)
    {
        if (operationId == Guid.Empty) throw new MarketDataException("accounting_input", Refusal("accounting_input"));
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.accounting_command_status($1,$2)::text",
            database.Manifest.CatalogId, operationId);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }
}
