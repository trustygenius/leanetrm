using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasWacogReadRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    Guid? BookId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasWacogRegisterPoolRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid BookId,
    [property: JsonRequired] Guid OwnedAccountId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasWacogEventRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid PoolId,
    [property: JsonRequired] string EventKind,
    [property: JsonRequired] string PeriodMonth,
    Guid? TransferId,
    Guid? LotId,
    [property: JsonRequired] string CommodityCost,
    [property: JsonRequired] string InboundTransportCost,
    [property: JsonRequired] string InjectionFeeCost,
    [property: JsonRequired] int ExpectedOrdinal,
    [property: JsonRequired] string Evidence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageFeeAccrualRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid BookId,
    [property: JsonRequired] Guid SettlementId,
    [property: JsonRequired] string PeriodMonth,
    [property: JsonRequired] string Evidence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageFeeClearingRequest(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid AccrualId,
    [property: JsonRequired] Guid ReceivedMatchId,
    [property: JsonRequired] string PeriodMonth,
    [property: JsonRequired] string Evidence);

// Gas module D608 store for book-scoped WACOG inventory cost pools over Owned Gas Holdings
// and month-end storage service-fee accrual & matched operator-invoice AP clearing.
public sealed class GasWacogAccountingStore(PreviewDatabase database)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Refusal(string code) => code switch
    {
        "accounting_accrual_input" => "Supply valid book, settlement, match, period month and evidence for the accrual operation.",
        "accounting_accrual_duplicate" => "This monthly settlement has already been accrued in this accounting book with different details.",
        "accounting_accrual_already_cleared" => "This storage fee accrual has already been cleared to AP.",
        "accounting_match_not_approved" => "The operator invoice match must be matched or variance_accepted before clearing an accrual.",
        "accounting_source_unavailable" => "The selected native settlement, accrual or matched invoice line is not visible in this context.",
        "accounting_scope_mismatch" => "The native source's legal entity, trading book or currency does not match this accounting book.",
        "wacog_input" => "Supply valid WACOG pool, event kind, period month, native source, costs, expected ordinal and evidence.",
        "wacog_account_incompatible" => "Choose a visible owned_inventory account matching this accounting book's entity, trading book and currency.",
        "wacog_pool_conflict" => "A WACOG cost pool already exists for this accounting book and owned inventory account.",
        "wacog_pool_unavailable" => "The selected WACOG cost pool is not visible in this context.",
        "wacog_stale" => "Another WACOG event or out-of-order physical transfer conflicts with this request. Refresh the pool and review the latest ordinal.",
        "wacog_source_unavailable" => "The selected owned working-gas lot or storage transfer is not visible or requires reconciliation in this context.",
        "wacog_source_already_costed" => "This owned working-gas lot or storage transfer has already been costed in this pool.",
        "wacog_insufficient_inventory" => "Withdrawal quantity exceeds available working-gas inventory or remaining cost pool.",
        "wacog_rounding_zero_relief" => "Partial withdrawal cost relief rounds to zero minor units.",
        _ => "Check the gas WACOG or storage accrual accounting request."
    };

    public static bool Owns(string code) =>
        code.StartsWith("wacog_", StringComparison.Ordinal) ||
        code is "accounting_accrual_input" or
            "accounting_accrual_duplicate" or
            "accounting_accrual_already_cleared" or
            "accounting_match_not_approved" or
            "accounting_source_unavailable" or
            "accounting_scope_mismatch";

    public static bool Conflict(string code) => code is
        "accounting_accrual_duplicate" or
        "accounting_accrual_already_cleared" or
        "wacog_pool_conflict" or
        "wacog_stale" or
        "wacog_source_already_costed";

    public async Task<object> Read(NpgsqlConnection c, InputFrame frame, GasWacogReadRequest request, bool working, CancellationToken ct)
    {
        var context = frame.ContextId ?? throw new MarketDataException("accounting_context", AccountingLedgerStore.Refusal("accounting_context"));
        object Optional(object? value) => value ?? DBNull.Value;
        var raw = await LifecycleNative.Read(c,
            "SELECT security.read_gas_wacog_accounting($1,$2,$3,$4::uuid,$5)::text", ct,
            database.Manifest.CatalogId, context, frame.At, Optional(request.BookId), working);
        return new
        {
            pools = raw.GetProperty("pools"),
            accruals = raw.GetProperty("accruals"),
            canPost = raw.GetProperty("canPost").GetBoolean(),
            scope = "gas_wacog_and_storage_accruals_v1"
        };
    }

    public async Task<JsonElement> RegisterPool(NpgsqlConnection c, InputFrame frame, GasWacogRegisterPoolRequest request, CancellationToken ct)
    {
        AccountingLedgerStore.RequireWorking(request.Context);
        var context = await AccountingLedgerStore.CaptureWriteContext(database, c, frame, ct);
        var payload = JsonSerializer.Serialize(new { bookId = request.BookId, ownedAccountId = request.OwnedAccountId }, Json);
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.register_gas_wacog_pool($1,$2,$3::jsonb,$4,$5)::text",
            database.Manifest.CatalogId, request.OperationId, payload, frame.At, context);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> RecordEvent(NpgsqlConnection c, InputFrame frame, GasWacogEventRequest request, CancellationToken ct)
    {
        AccountingLedgerStore.RequireWorking(request.Context);
        var periodMonth = AccountingLedgerStore.RequireMonth(request.PeriodMonth, "wacog_input").ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var context = await AccountingLedgerStore.CaptureWriteContext(database, c, frame, ct);
        var payload = JsonSerializer.Serialize(new
        {
            poolId = request.PoolId,
            eventKind = request.EventKind,
            periodMonth,
            transferId = request.TransferId,
            lotId = request.LotId,
            commodityCost = request.CommodityCost,
            inboundTransportCost = request.InboundTransportCost,
            injectionFeeCost = request.InjectionFeeCost,
            expectedOrdinal = request.ExpectedOrdinal,
            evidence = request.Evidence
        }, Json);
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.record_gas_wacog_event($1,$2,$3::jsonb,$4,$5)::text",
            database.Manifest.CatalogId, request.OperationId, payload, frame.At, context);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> RecordStorageFeeAccrual(NpgsqlConnection c, InputFrame frame, GasStorageFeeAccrualRequest request, CancellationToken ct)
    {
        AccountingLedgerStore.RequireWorking(request.Context);
        var periodMonth = AccountingLedgerStore.RequireMonth(request.PeriodMonth, "accounting_accrual_input").ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var context = await AccountingLedgerStore.CaptureWriteContext(database, c, frame, ct);
        var payload = JsonSerializer.Serialize(new
        {
            bookId = request.BookId,
            settlementId = request.SettlementId,
            periodMonth,
            evidence = request.Evidence
        }, Json);
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.record_gas_storage_fee_accrual($1,$2,$3::jsonb,$4,$5)::text",
            database.Manifest.CatalogId, request.OperationId, payload, frame.At, context);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> ClearStorageFeeAccrual(NpgsqlConnection c, InputFrame frame, GasStorageFeeClearingRequest request, CancellationToken ct)
    {
        AccountingLedgerStore.RequireWorking(request.Context);
        var periodMonth = AccountingLedgerStore.RequireMonth(request.PeriodMonth, "accounting_accrual_input").ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var context = await AccountingLedgerStore.CaptureWriteContext(database, c, frame, ct);
        var payload = JsonSerializer.Serialize(new
        {
            accrualId = request.AccrualId,
            receivedMatchId = request.ReceivedMatchId,
            periodMonth,
            evidence = request.Evidence
        }, Json);
        await using var cmd = ScheduleStore.Command(c,
            "SELECT security.clear_gas_storage_fee_accrual($1,$2,$3::jsonb,$4,$5)::text",
            database.Manifest.CatalogId, request.OperationId, payload, frame.At, context);
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }
}
