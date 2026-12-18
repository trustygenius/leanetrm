using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageFacilityAllocationReadRequest(
    [property:JsonRequired] FuturesReadRequest Context,
    [property:JsonRequired] Guid FacilityId,
    string? ActivityBusinessKey = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageFacilityAllocationItemInput(
    [property:JsonRequired] Guid TradeId,
    [property:JsonRequired] string GasDay,
    [property:JsonRequired] string Quantity);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageFacilityAllocationRecordRequest(
    [property:JsonRequired] FuturesReadRequest Context,
    [property:JsonRequired] Guid OperationId,
    [property:JsonRequired] Guid FacilityId,
    [property:JsonRequired] Guid ActivityId,
    [property:JsonRequired] int ExpectedRevision,
    [property:JsonRequired] string Evidence,
    [property:JsonRequired] ImmutableArray<GasStorageFacilityAllocationItemInput> Allocations);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageFacilityAllocationStatusRequest(
    [property:JsonRequired] Guid OperationId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageTradeFacilityAllocationRequest(
    [property:JsonRequired] FuturesReadRequest Context,
    [property:JsonRequired] Guid TradeId);

/// <summary>
/// API store for D604 physical storage facility activity allocations across commercial storage contracts
/// and own-trade statement draft projection.
/// </summary>
public sealed class GasStorageFacilityAllocationStore(PreviewDatabase database)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private Guid Catalog => database.Manifest.CatalogId;

    private static string Instant(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    private static async Task<T?> Receipt<T>(NpgsqlConnection c, string sql, CancellationToken ct, params object[] values)
    {
        await using var query = ScheduleStore.Command(c, sql, values);
        return await query.ExecuteScalarAsync(ct) is string text ? JsonSerializer.Deserialize<T>(text, Json) : default;
    }

    private static void RequireWorkingContext(FuturesReadRequest context)
    {
        if (context is null || context.SnapshotId == Guid.Empty ||
            context.Convention != GasStorageStore.Convention ||
            context.KnowledgeMode != "current" || context.ContextId is not null)
        {
            throw new MarketDataException("historical_read_only",
                "Select the working financial snapshot under the gas storage convention.");
        }
    }

    public async Task<object> ReadFacility(
        NpgsqlConnection c,
        GasStorageFacilityAllocationReadRequest request,
        CancellationToken ct)
    {
        if (request is null || request.FacilityId == Guid.Empty)
            throw new MarketDataException("gas_storage_input", "Select a physical storage facility.");
        return await Receipt<JsonElement?>(
            c,
            "SELECT security.read_gas_storage_facility_allocations($1,$2,$3::text)::text",
            ct,
            Catalog,
            request.FacilityId,
            string.IsNullOrWhiteSpace(request.ActivityBusinessKey) ? DBNull.Value : request.ActivityBusinessKey.Trim())
            ?? throw new MarketDataException("gas_storage_facility_activity", GasStorageStore.Refusal("gas_storage_facility_activity"));
    }

    public Task<JsonElement?> Status(NpgsqlConnection c, Guid operationId, string? command, CancellationToken ct) =>
        operationId == Guid.Empty
            ? throw new MarketDataException("gas_storage_input", "Supply the allocation request operationId.")
            : Receipt<JsonElement?>(
                c,
                "SELECT security.gas_storage_facility_allocation_status($1,$2,$3::jsonb)::text",
                ct,
                Catalog,
                operationId,
                (object?)command ?? DBNull.Value);

    public async Task<string> PrepareRecord(
        NpgsqlConnection c,
        InputFrame frame,
        GasStorageFacilityAllocationRecordRequest request,
        CancellationToken ct)
    {
        RequireWorkingContext(request.Context);
        if (request.OperationId == Guid.Empty || request.FacilityId == Guid.Empty || request.ActivityId == Guid.Empty ||
            request.ExpectedRevision < 0 || string.IsNullOrWhiteSpace(request.Evidence) ||
            request.Allocations.IsDefault)
        {
            throw new MarketDataException("gas_storage_input",
                "Supply operationId, facilityId, activityId, expectedRevision, evidence and allocations.");
        }

        var command = JsonSerializer.Serialize(new
        {
            request.OperationId,
            request.FacilityId,
            request.ActivityId,
            request.ExpectedRevision,
            effectiveAt = Instant(frame.At),
            request.Evidence,
            allocations = request.Allocations.Select(a => new { a.TradeId, a.GasDay, a.Quantity }).ToArray()
        }, Json);

        if (await Status(c, request.OperationId, command, ct) is not null)
            return command;

        var seen = new HashSet<(Guid TradeId, DateOnly Day)>();
        foreach (var item in request.Allocations)
        {
            if (item is null || item.TradeId == Guid.Empty)
                throw new MarketDataException("gas_storage_input", "Every allocation item must identify a commercial storage trade.");
            var day = DateWorkspace.Date(item.GasDay);
            ExactDecimal qty;
            try { qty = ExactDecimal.Parse(item.Quantity); }
            catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or MarketDataException)
            {
                throw new MarketDataException("gas_storage_input", "Supply exact positive decimal allocation quantities.");
            }
            if (qty.CompareTo(default) <= 0)
                throw new MarketDataException("gas_storage_input", "Allocation quantities must be strictly positive.");
            if (!seen.Add((item.TradeId, day)))
                throw new MarketDataException("gas_storage_input", "Duplicate trade and gas day in facility allocation command.");
        }

        return command;
    }

    public async Task<JsonElement> SaveRecord(NpgsqlConnection c, string command, CancellationToken ct) =>
        await Receipt<JsonElement?>(
            c,
            "SELECT security.record_gas_storage_facility_allocations($1,$2::jsonb)::text",
            ct,
            Catalog,
            command)
            ?? throw new MarketDataException("gas_storage_input", "Storage facility allocation returned no outcome.");

    /// <summary>
    /// Reads only this commercial storage trade's own allocated facility slices (no pool totals or other counterparties)
    /// and computes an optional completed-day volumetric statement draft with exact provenance.
    /// </summary>
    public async Task<object> ReadTrade(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        GasStorageTradeFacilityAllocationRequest request,
        CancellationToken ct)
    {
        if (request is null || request.TradeId == Guid.Empty)
            throw new MarketDataException("gas_storage_input", "Select a commercial gas storage trade.");

        var raw = await Receipt<JsonElement?>(
            c,
            "SELECT security.read_trade_storage_facility_allocations($1,$2)::text",
            ct,
            Catalog,
            request.TradeId)
            ?? throw new MarketDataException("gas_storage_unavailable", GasStorageStore.Refusal("gas_storage_unavailable"));

        var linked = raw.GetProperty("linked").GetBoolean();
        var facilityId = raw.GetProperty("facilityId").ValueKind == JsonValueKind.Null
            ? (Guid?)null
            : raw.GetProperty("facilityId").GetGuid();
        var instrumentId = raw.GetProperty("instrumentId").GetGuid();
        var allocationsJson = raw.GetProperty("allocations");

        object? statementDraft = null;
        string? draftRefusalCode = null;
        string? draftRefusal = null;
        string? openingInventory = null;
        string? quantityCode = null;

        if (linked && allocationsJson.GetArrayLength() > 0 &&
            await GasStoragePositions.Read(c, database.Manifest, [], [], ct, trades: [request.TradeId]) is [var position])
        {
            data = await GasStoragePortfolio.Terms(database, c, data, position, ct);
            var contract = GasStoragePortfolio.Contract(data, position);
            var unit = contract.Entitlement.Quantity;
            openingInventory = contract.Opening.Inventory.ToExactString();
            quantityCode = position.Quantity.Code;

            var slices = ImmutableArray.CreateBuilder<GasStorageFacilityAllocatedSlice>(allocationsJson.GetArrayLength());
            foreach (var elem in allocationsJson.EnumerateArray())
            {
                slices.Add(new GasStorageFacilityAllocatedSlice(
                    elem.GetProperty("planId").GetGuid(),
                    elem.GetProperty("planRevision").GetInt32(),
                    elem.GetProperty("activityId").GetGuid(),
                    elem.GetProperty("activityBusinessKey").GetString()!,
                    elem.GetProperty("ordinal").GetInt32(),
                    DateWorkspace.Date(elem.GetProperty("gasDay").GetString()!),
                    GasStorageFacilityAllocation.ParseDirection(elem.GetProperty("direction").GetString()),
                    new Quantity(ExactDecimal.Parse(elem.GetProperty("quantity").GetString()!), unit),
                    elem.GetProperty("reconciliationRequired").GetBoolean()));
            }

            try
            {
                var draft = GasStorageFacilityAllocation.DeriveStatementDraft(
                    contract.Entitlement,
                    contract.Opening.Inventory,
                    contract.Days,
                    frame.At,
                    slices.MoveToImmutable());

                if (!draft.IsEmpty)
                {
                    statementDraft = new
                    {
                        opening = openingInventory,
                        quantity = quantityCode,
                        hasReconciliationRequired = draft.Any(d => d.HasReconciliationRequired),
                        hasExactDecimalClosings = draft.All(d => d.ExactDecimalClosing is not null),
                        days = draft.Select(d => new
                        {
                            ordinal = d.GasDayOrdinal,
                            gasDay = d.GasDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            injection = d.Injection.Amount.ToString(),
                            withdrawal = d.Withdrawal.Amount.ToString(),
                            calculatedClosing = d.CalculatedClosing.ToExactString(),
                            closing = d.ExactDecimalClosing,
                            facilityAllocationPlanIds = d.FacilityAllocationPlanIds,
                            hasReconciliationRequired = d.HasReconciliationRequired
                        }).ToArray()
                    };
                }
            }
            catch (MarketDataException ex)
            {
                draftRefusalCode = ex.Code;
                draftRefusal = ex.Message;
            }
        }

        return new
        {
            tradeId = request.TradeId,
            instrumentId,
            facilityId,
            linked,
            asOf = Instant(frame.At),
            allocations = allocationsJson,
            statementDraft,
            draftRefusalCode,
            draftRefusal
        };
    }
}
