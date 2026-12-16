using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageOwnedReadRequest(
    [property:JsonRequired] FuturesReadRequest Context,
    [property:JsonRequired] Guid TradeId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageOwnedPreviewRequest(
    [property:JsonRequired] FuturesReadRequest Context,
    [property:JsonRequired] Guid TradeId,
    [property:JsonRequired] Guid ActualsId,
    [property:JsonRequired] string GasDay,
    [property:JsonRequired] Guid AccountId,
    Guid? LotId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageOwnedApplyRequest(
    [property:JsonRequired] FuturesReadRequest Context,
    [property:JsonRequired] Guid OperationId,
    [property:JsonRequired] Guid TradeId,
    [property:JsonRequired] Guid ActualsId,
    [property:JsonRequired] string GasDay,
    [property:JsonRequired] Guid AccountId,
    Guid? LotId,
    [property:JsonRequired] string Evidence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageOwnedStatusRequest(
    [property:JsonRequired] Guid OperationId);

/// <summary>
/// API store for D605 commercial gas storage working-gas title transfers to Owned Gas Holdings.
/// </summary>
public sealed class GasStorageOwnedBridgeStore(PreviewDatabase database)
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

    public Task<JsonElement?> Status(NpgsqlConnection c, Guid operationId, string? command, CancellationToken ct) =>
        operationId == Guid.Empty
            ? throw new MarketDataException("gas_storage_input", "Supply the transfer request operationId.")
            : Receipt<JsonElement?>(
                c,
                "SELECT security.gas_storage_owned_transfer_status($1,$2,$3::jsonb)::text",
                ct,
                Catalog,
                operationId,
                (object?)command ?? DBNull.Value);

    public async Task<object> Read(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        GasStorageOwnedReadRequest request,
        CancellationToken ct)
    {
        if (request is null || request.TradeId == Guid.Empty)
            throw new MarketDataException("gas_storage_input", "Select a commercial gas storage trade.");

        var raw = await Receipt<JsonElement?>(
            c,
            "SELECT security.read_gas_storage_owned_transfers($1,$2)::text",
            ct,
            Catalog,
            request.TradeId)
            ?? throw new MarketDataException("gas_storage_unavailable", GasStorageStore.Refusal("gas_storage_unavailable"));

        var instrumentId = raw.GetProperty("instrumentId").GetGuid();
        var transfersJson = raw.GetProperty("transfers");
        var transferByOrdinal = new Dictionary<int, JsonElement>();
        foreach (var t in transfersJson.EnumerateArray())
            transferByOrdinal[t.GetProperty("ordinal").GetInt32()] = t;

        var eligibleDays = new List<object>();
        if (await GasStoragePositions.Read(c, database.Manifest, [], [], ct, trades: [request.TradeId]) is [var position])
        {
            data = await GasStoragePortfolio.Terms(database, c, data, position, ct);
            var contract = GasStoragePortfolio.Contract(data, position);
            var heads = await GasStoragePortfolio.ReadActualsHeads(c, Catalog, [position.Binding], ct);
            if (heads.TryGetValue(position.Binding, out var actualsHead))
            {
                var record = actualsHead.ToDomainRecord(contract);
                for (var ordinal = 0; ordinal < record.Days.Length && ordinal < contract.Days.Length; ordinal++)
                {
                    var gasDay = contract.Days[ordinal].GasDay.OperatingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    if (transferByOrdinal.TryGetValue(ordinal, out var existing))
                    {
                        eligibleDays.Add(new
                        {
                            ordinal,
                            gasDay,
                            status = existing.GetProperty("reconciliationRequired").GetBoolean() ? "reconciliation_required" : "transferred",
                            direction = existing.GetProperty("direction").GetString(),
                            grossQuantity = existing.GetProperty("grossQuantity").GetString(),
                            netWorkingGasQuantity = existing.GetProperty("netQuantity").GetString(),
                            fuelShrinkageQuantity = existing.GetProperty("fuelQuantity").GetString(),
                            transferId = existing.GetProperty("transferId").GetString(),
                            accountCode = existing.GetProperty("accountCode").GetString(),
                            lotId = existing.GetProperty("lotId").GetString(),
                            reconciliationRequired = existing.GetProperty("reconciliationRequired").GetBoolean(),
                            refusalCode = (string?)null,
                            refusal = (string?)null
                        });
                        continue;
                    }

                    try
                    {
                        RequireCurrentSources(raw, ordinal);
                        var derived = GasStorageOwnedTransfer.DeriveDay(
                            contract.Entitlement,
                            contract.Opening,
                            contract.Terminal,
                            contract.Days,
                            record,
                            ordinal,
                            frame.At);
                        eligibleDays.Add(new
                        {
                            ordinal,
                            gasDay,
                            status = "ready",
                            direction = GasStorageOwnedTransfer.DirectionWire(derived.Direction),
                            grossQuantity = derived.GrossQuantity.Amount.ToString(),
                            netWorkingGasQuantity = derived.NetWorkingGasQuantity.Amount.ToString(),
                            fuelShrinkageQuantity = derived.FuelShrinkageQuantity.Amount.ToString(),
                            transferId = (string?)null,
                            accountCode = (string?)null,
                            lotId = (string?)null,
                            reconciliationRequired = false,
                            refusalCode = (string?)null,
                            refusal = (string?)null
                        });
                    }
                    catch (MarketDataException ex)
                    {
                        var status = ex.Code switch
                        {
                            "gas_storage_owned_idle_day" => "idle",
                            "gas_storage_statement" => "uncompleted",
                            "gas_storage_actuals_stale" => "reconciliation_required",
                            _ => "breached"
                        };
                        eligibleDays.Add(new
                        {
                            ordinal,
                            gasDay,
                            status,
                            direction = (string?)null,
                            grossQuantity = (string?)null,
                            netWorkingGasQuantity = (string?)null,
                            fuelShrinkageQuantity = (string?)null,
                            transferId = (string?)null,
                            accountCode = (string?)null,
                            lotId = (string?)null,
                            reconciliationRequired = ex.Code == "gas_storage_actuals_stale",
                            refusalCode = ex.Code,
                            refusal = ex.Message
                        });
                    }
                }
            }
        }

        return new
        {
            tradeId = request.TradeId,
            instrumentId,
            quantityCode = raw.GetProperty("quantityCode").GetString(),
            currencyCode = raw.GetProperty("currencyCode").GetString(),
            asOf = Instant(frame.At),
            latestActualsId = raw.GetProperty("latestActualsId").ValueKind == JsonValueKind.Null
                ? (Guid?)null
                : raw.GetProperty("latestActualsId").GetGuid(),
            latestActualsRevision = raw.GetProperty("latestActualsRevision").GetInt32(),
            compatibleAccounts = raw.GetProperty("compatibleAccounts"),
            transfers = transfersJson,
            eligibleDays
        };
    }

    private static void RequireCurrentSources(JsonElement raw, int ordinal)
    {
        var stale = raw.GetProperty("firstStaleOrdinal");
        if (stale.ValueKind == JsonValueKind.Number && stale.GetInt32() <= ordinal)
            throw new MarketDataException("gas_storage_actuals_stale", GasStorageStore.Refusal("gas_storage_actuals_stale"));
    }

    public async Task<object> Preview(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        GasStorageOwnedPreviewRequest request,
        CancellationToken ct)
    {
        if (request is null || request.TradeId == Guid.Empty || request.ActualsId == Guid.Empty || request.AccountId == Guid.Empty)
            throw new MarketDataException("gas_storage_input", "Supply tradeId, actualsId, gasDay and accountId.");

        var raw = await Receipt<JsonElement?>(
            c,
            "SELECT security.read_gas_storage_owned_transfers($1,$2)::text",
            ct,
            Catalog,
            request.TradeId)
            ?? throw new MarketDataException("gas_storage_unavailable", GasStorageStore.Refusal("gas_storage_unavailable"));

        if (raw.GetProperty("latestActualsId").ValueKind == JsonValueKind.Null ||
            raw.GetProperty("latestActualsId").GetGuid() != request.ActualsId)
        {
            throw new MarketDataException("gas_storage_actuals_stale", GasStorageStore.Refusal("gas_storage_actuals_stale"));
        }

        JsonElement? matchedAccount = null;
        foreach (var acct in raw.GetProperty("compatibleAccounts").EnumerateArray())
        {
            if (acct.GetProperty("accountId").GetGuid() == request.AccountId)
            {
                matchedAccount = acct;
                break;
            }
        }
        if (matchedAccount is not { } account)
            throw new MarketDataException("gas_storage_owned_account", GasStorageStore.Refusal("gas_storage_owned_account"));

        var position = await GasStoragePositions.Read(c, database.Manifest, [], [], ct, trades: [request.TradeId]) is [var pos]
            ? pos
            : throw new MarketDataException("gas_storage_unavailable", GasStorageStore.Refusal("gas_storage_unavailable"));
        data = await GasStoragePortfolio.Terms(database, c, data, position, ct);
        var contract = GasStoragePortfolio.Contract(data, position);
        var targetDay = DateWorkspace.Date(request.GasDay);
        var ordinal = -1;
        for (var i = 0; i < contract.Days.Length; i++)
        {
            if (contract.Days[i].GasDay.OperatingDate == targetDay)
            {
                ordinal = i;
                break;
            }
        }
        if (ordinal < 0)
            throw new MarketDataException("gas_storage_statement", GasStorageStore.Refusal("gas_storage_statement"));

        RequireCurrentSources(raw, ordinal);
        foreach (var tr in raw.GetProperty("transfers").EnumerateArray())
        {
            if (tr.GetProperty("ordinal").GetInt32() == ordinal)
                throw new MarketDataException("gas_storage_owned_already_transferred", GasStorageStore.Refusal("gas_storage_owned_already_transferred"));
        }

        var heads = await GasStoragePortfolio.ReadActualsHeads(c, Catalog, [position.Binding], ct);
        if (!heads.TryGetValue(position.Binding, out var actualsHead) || actualsHead.ActualsId != request.ActualsId)
            throw new MarketDataException("gas_storage_actuals_stale", GasStorageStore.Refusal("gas_storage_actuals_stale"));

        var derived = GasStorageOwnedTransfer.DeriveDay(
            contract.Entitlement,
            contract.Opening,
            contract.Terminal,
            contract.Days,
            actualsHead.ToDomainRecord(contract),
            ordinal,
            frame.At);

        string? lotAvailableBefore = null;
        string? lotAvailableAfter = null;
        if (derived.Direction == GasStorageOwnedTransferDirection.Injection)
        {
            if (request.LotId is not null)
                throw new MarketDataException("gas_storage_input", "Injections create a new working-gas lot and must omit lotId.");
        }
        else
        {
            if (request.LotId is not { } lotId || lotId == Guid.Empty)
                throw new MarketDataException("gas_storage_owned_lot", GasStorageStore.Refusal("gas_storage_owned_lot"));
            JsonElement? matchedLot = null;
            foreach (var lot in account.GetProperty("lots").EnumerateArray())
            {
                if (lot.GetProperty("lotId").GetGuid() == lotId)
                {
                    matchedLot = lot;
                    break;
                }
            }
            if (matchedLot is not { } chosenLot)
                throw new MarketDataException("gas_storage_owned_lot", GasStorageStore.Refusal("gas_storage_owned_lot"));
            var availableAt = DateTimeOffset.Parse(chosenLot.GetProperty("availableAt").GetString()!, CultureInfo.InvariantCulture);
            if (availableAt > frame.At)
                throw new MarketDataException("gas_storage_owned_lot", GasStorageStore.Refusal("gas_storage_owned_lot"));

            var availQty = new Quantity(ExactDecimal.Parse(chosenLot.GetProperty("availableQuantity").GetString()!), contract.Entitlement.Quantity);
            GasStorageOwnedTransfer.RequireWithdrawalLotCapacity(availQty, derived.GrossQuantity);
            lotAvailableBefore = availQty.Amount.ToString();
            lotAvailableAfter = ExactQuantity.FromQuantity(availQty)
                .Add(ExactQuantity.FromQuantity(derived.GrossQuantity).Scale(ExactDecimal.Parse("-1")))
                .ToQuantity().Amount.ToString();
        }

        return new
        {
            preview = true,
            tradeId = request.TradeId,
            instrumentId = position.Binding,
            actualsId = request.ActualsId,
            ordinal,
            gasDay = request.GasDay,
            accountId = request.AccountId,
            accountCode = account.GetProperty("code").GetString(),
            direction = GasStorageOwnedTransfer.DirectionWire(derived.Direction),
            quantityCode = position.Quantity.Code,
            grossQuantity = derived.GrossQuantity.Amount.ToString(),
            netWorkingGasQuantity = derived.NetWorkingGasQuantity.Amount.ToString(),
            fuelShrinkageQuantity = derived.FuelShrinkageQuantity.Amount.ToString(),
            lotId = request.LotId,
            lotAvailableBefore,
            lotAvailableAfter,
            asOf = Instant(frame.At)
        };
    }

    public async Task<string> PrepareApply(
        NpgsqlConnection c,
        PreviewData data,
        InputFrame frame,
        GasStorageOwnedApplyRequest request,
        CancellationToken ct)
    {
        RequireWorkingContext(request.Context);
        if (request.OperationId == Guid.Empty || request.TradeId == Guid.Empty ||
            request.ActualsId == Guid.Empty || request.AccountId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.Evidence))
        {
            throw new MarketDataException("gas_storage_input",
                "Supply operationId, tradeId, actualsId, gasDay, accountId and evidence.");
        }
        _ = DateWorkspace.Date(request.GasDay);

        var command = JsonSerializer.Serialize(new
        {
            request.OperationId,
            request.TradeId,
            request.ActualsId,
            request.GasDay,
            request.AccountId,
            request.LotId,
            effectiveAt = Instant(frame.At),
            request.Evidence
        }, Json);

        if (await Status(c, request.OperationId, command, ct) is not null)
            return command;

        // Defer older-actuals / already-transferred repeats to the native writer under advisory lock
        // so D238 same-fact idempotency can return changed=false cleanly.
        var position = await GasStoragePositions.Read(c, database.Manifest, [], [], ct, trades: [request.TradeId]) is [var pos]
            ? pos
            : throw new MarketDataException("gas_storage_unavailable", GasStorageStore.Refusal("gas_storage_unavailable"));
        var heads = await GasStoragePortfolio.ReadActualsHeads(c, Catalog, [position.Binding], ct);
        if (heads.TryGetValue(position.Binding, out var actualsHead) && actualsHead.ActualsId == request.ActualsId)
        {
            data = await GasStoragePortfolio.Terms(database, c, data, position, ct);
            var contract = GasStoragePortfolio.Contract(data, position);
            var targetDay = DateWorkspace.Date(request.GasDay);
            var ordinal = -1;
            for (var i = 0; i < contract.Days.Length; i++)
            {
                if (contract.Days[i].GasDay.OperatingDate == targetDay)
                {
                    ordinal = i;
                    break;
                }
            }
            if (ordinal < 0)
                throw new MarketDataException("gas_storage_statement", GasStorageStore.Refusal("gas_storage_statement"));
            _ = GasStorageOwnedTransfer.DeriveDay(
                contract.Entitlement,
                contract.Opening,
                contract.Terminal,
                contract.Days,
                actualsHead.ToDomainRecord(contract),
                ordinal,
                frame.At);
        }

        return command;
    }

    public async Task<JsonElement> SaveApply(NpgsqlConnection c, InputFrame frame, string command, CancellationToken ct)
    {
        var context = frame.ContextId ?? throw new PreviewDeniedException();
        _ = await new KnowledgeResolver(Catalog).Read(c, context, ct);
        await TradingContext.AdmitSource(database, c, context, frame.At, frame.BusinessDate, ct);
        return await Receipt<JsonElement?>(c,
            "SELECT security.apply_gas_storage_owned_transfer($1,$2::jsonb,$3)::text", ct, Catalog, command, context)
            ?? throw new MarketDataException("gas_storage_input", "Working-gas title transfer returned no outcome.");
    }
}
