using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.Api.Connectors;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Connectors;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SyntheticExecutionImportRequest(
    [property: JsonRequired] Guid RequestId,
    [property: JsonRequired] Guid SnapshotId,
    [property: JsonRequired] string Venue,
    [property: JsonRequired] DateOnly TradeDate,
    [property: JsonRequired] string RevisionMode);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ImportRetainedExecutionsRequest(
    [property: JsonRequired] Guid RequestId,
    [property: JsonRequired] string Format,
    string? ProviderCode,
    [property: JsonRequired] string FileName,
    [property: JsonRequired] string RawPayload);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ExchangeAccountMappingSaveRequest(
    [property: JsonRequired] Guid RequestId,
    [property: JsonRequired] Guid SnapshotId,
    [property: JsonRequired] int ExpectedRevision,
    [property: JsonRequired] string ProviderCode,
    [property: JsonRequired] string ExchangeCode,
    [property: JsonRequired] string ClearingHouseCode,
    [property: JsonRequired] string ClearingFirmCode,
    [property: JsonRequired] string AccountCode,
    [property: JsonRequired] Guid BookId,
    [property: JsonRequired] Guid LegalEntityId,
    [property: JsonRequired] int LegalEntityRevision,
    [property: JsonRequired] Guid CounterpartyId,
    [property: JsonRequired] int CounterpartyRevision,
    [property: JsonRequired] Guid ClearingBrokerId,
    [property: JsonRequired] int ClearingBrokerRevision,
    Guid? ExecutingBrokerId,
    int? ExecutingBrokerRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BookExchangeExecutionRequest(
    [property: JsonRequired] Guid RequestId,
    [property: JsonRequired] Guid SnapshotId,
    [property: JsonRequired] Guid StagedExecutionId,
    [property: JsonRequired] Guid AccountMappingId,
    [property: JsonRequired] Guid DefinitionRevisionId,
    [property: JsonRequired] string CurveCode,
    [property: JsonRequired] Guid ContractId,
    string? Memo);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AmendExchangeExecutionRequest(
    [property: JsonRequired] Guid RequestId,
    [property: JsonRequired] Guid SnapshotId,
    [property: JsonRequired] Guid StagedExecutionId,
    [property: JsonRequired] Guid AccountMappingId,
    [property: JsonRequired] Guid DefinitionRevisionId,
    [property: JsonRequired] string CurveCode,
    [property: JsonRequired] Guid ContractId,
    [property: JsonRequired] string Reason,
    string? Memo):ITradeChangeRequest
{
    Guid? ITradeChangeRequest.ChangeOperation=>RequestId;
    Guid ITradeChangeRequest.ChangeSnapshot=>SnapshotId;
}

public sealed record ExchangeAccountMappingView(
    Guid Id,
    string ProviderCode,
    string ExchangeCode,
    string ClearingHouseCode,
    string ClearingFirmCode,
    string AccountCode,
    int Revision,
    Guid BookId,
    string BookName,
    string PortfolioName,
    Guid LegalEntityId,
    int LegalEntityRevision,
    string LegalEntityCode,
    string LegalEntityName,
    Guid CounterpartyId,
    int CounterpartyRevision,
    string CounterpartyCode,
    string CounterpartyName,
    Guid ClearingBrokerId,
    int ClearingBrokerRevision,
    string ClearingBrokerCode,
    string ClearingBrokerName,
    Guid? ExecutingBrokerId,
    int? ExecutingBrokerRevision,
    string? ExecutingBrokerCode,
    string? ExecutingBrokerName,
    int PublicationOrder);

public sealed record ExchangeExecutionBookingView(
    Guid Id,
    Guid AccountMappingId,
    Guid TradeId,
    int TradeRevision,
    Guid BookId,
    string BookName,
    Guid DefinitionRevisionId,
    string CurveCode,
    Guid ContractId,
    string SignedLots,
    string ExecutionPrice,
    int PublicationOrder);

public sealed record ExchangeExecutionAmendmentView(
    Guid Id,
    string Outcome,
    Guid TradeId,
    int TradeRevision,
    Guid BookId,
    string BookName,
    string SignedLots,
    string ExecutionPrice,
    string Reason,
    int PublicationOrder);

public sealed record ExchangeStagedExecutionView(
    Guid Id,
    Guid BatchId,
    string ProvenanceKind,
    string ConnectorId,
    string ProviderCode,
    string ExchangeCode,
    string ClearingHouseCode,
    string ExecutionId,
    int RevisionNumber,
    string? SupersedesExecutionId,
    int HighestVisibleRevision,
    string TradeDate,
    string ExecutedAtUtc,
    string InstrumentKind,
    string ProductCode,
    string ContractCode,
    string MaturityPeriod,
    string? OptionRight,
    string? StrikePrice,
    string Side,
    string QuantityLots,
    string ExecutionPrice,
    string CurrencyCode,
    string PriceUnitCode,
    string QuoteMultiplier,
    string? PositionEffect,
    string AccountCode,
    string ClearingFirmCode,
    string? ExecutingBrokerCode,
    string? CounterpartyCode,
    string Status,
    string DocumentSha256,
    string DedupKey,
    string EconomicPayloadSha256,
    int PublicationOrder,
    bool StreamBooked,
    ExchangeExecutionBookingView? Booking,
    ImmutableArray<Guid> MatchingAccountMappingIds,
    string? FollowUp = null,
    ExchangeExecutionAmendmentView? Amendment = null,
    string? PriceUnitLabel = null);

public sealed record ExchangeBookChoice(Guid Id, string Name, Guid PortfolioId, string Portfolio);

public sealed record ExchangePartyChoice(Guid Id, int Revision, string Code, string Name);

public sealed record ExchangeFuturesContractChoice(
    Guid DefinitionRevisionId,
    string CurveCode,
    Guid ContractId,
    string FuturesSeriesCode,
    string ProductCode,
    string ExchangeCode,
    string DeliveryFrom,
    string DeliveryTo,
    string CurrencyCode,
    string CurrencyDisplayCode,
    string UnitCode,
    string UnitSymbol,
    string QuoteMultiplier,
    string ClearingIncrement,
    string TradingTick,
    string Label);

public sealed record ExchangeBookingDirectoryView(
    ImmutableArray<ExchangeBookChoice> Books,
    ImmutableArray<ExchangePartyChoice> LegalEntities,
    ImmutableArray<ExchangePartyChoice> Counterparties,
    ImmutableArray<ExchangeFuturesContractChoice> FuturesContracts);

internal sealed partial class ExchangeIntakeStore
{
    private async Task<RawExchangeStpState> ReadRawStpState(
        NpgsqlConnection connection, DateTimeOffset asOf, int? workingCeiling, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection,
            "SELECT market_data.read_exchange_stp($1,$2,$3)::text",
            database.Manifest.CatalogId, asOf, workingCeiling is { } c ? c : DBNull.Value);
        var payload = (string)(await command.ExecuteScalarAsync(ct))!;
        return JsonSerializer.Deserialize<RawExchangeStpState>(payload, Json)
            ?? throw new MarketDataException("exchange_intake_read", "Unable to read exchange STP state.");
    }

    private ExchangeBookingDirectoryView? BuildBookingDirectory(
        RawExchangeStpState stp, PreviewData data, InputFrame frame)
    {
        if (!stp.CanReadTrades) return null;
        var futuresContracts = BuildFuturesContractChoices(data, frame);
        return new(stp.Books, stp.LegalEntities, stp.Counterparties, futuresContracts);
    }

    private ImmutableArray<ExchangeFuturesContractChoice> BuildFuturesContractChoices(PreviewData data, InputFrame frame)
    {
        var currencyDisplayByCode = data.References["currencies"].ToDictionary(
            c => c.Text("code"),
            c => c.TryGetProperty("display_code", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : c.Text("code").ToUpperInvariant(),
            StringComparer.Ordinal);
        var qtyUnitByCode = data.References["quantity_specifications"].ToDictionary(
            q => q.Text("code"), q => q.Text("unit_code"), StringComparer.Ordinal);
        var unitSymbolByCode = data.References["units"].ToDictionary(
            u => u.Text("code"),
            u => u.TryGetProperty("symbol", out var sym) && sym.ValueKind == JsonValueKind.String ? sym.GetString()! : u.Text("code"),
            StringComparer.Ordinal);

        var choices = ImmutableArray.CreateBuilder<ExchangeFuturesContractChoice>();
        var seen = new HashSet<(string Curve, Guid ContractId)>();
        foreach (var member in data.Definitions["curve_members"])
        {
            var curveCode = member.Text("curve_code");
            var contractId = member.Id("contract_id");
            if (!seen.Add((curveCode, contractId))) continue;
            if (!data.ContractRows(contractId).Any(c => c.Kind == ContractKind.Future)) continue;

            FuturesMarketBinding binding;
            try
            {
                binding = FuturesStore.Binding(data, curveCode, contractId, contractId, database.Manifest.FuturesConvention);
            }
            catch (MarketDataException)
            {
                continue;
            }
            if (ContractEligibility.At(binding.TradingWindow, frame.At) != EligibilityState.Eligible) continue;

            var series = data.ReferenceRows("futures_series", "code", binding.Series.Key.Code).Single();
            var product = data.ReferenceRows("futures_products", "code", series.Text("product_code")).Single();
            var currDisplay = currencyDisplayByCode.TryGetValue(binding.Quote.Currency.Code, out var dc)
                ? dc : binding.Quote.Currency.Code.ToUpperInvariant();
            var unitCode = qtyUnitByCode.TryGetValue(binding.Quote.Quantity.Code, out var uc)
                ? uc : binding.Quote.Quantity.Code;
            var unitSymbol = unitSymbolByCode.TryGetValue(unitCode, out var us) ? us : unitCode;
            var delFrom = binding.Contract.DeliveryFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var delTo = binding.Contract.DeliveryTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var label = $"{product.Text("name")} · {binding.Series.Key.Code} ({curveCode} · {delFrom}..{delTo} · {currDisplay}/{unitSymbol} · tick {binding.Quote.TradingTick})";
            choices.Add(new(
                data.DefinitionRevision.RevisionId,
                curveCode,
                contractId,
                binding.Series.Key.Code,
                product.Text("code"),
                product.Text("exchange_code"),
                delFrom,
                delTo,
                binding.Quote.Currency.Code,
                currDisplay,
                unitCode,
                unitSymbol,
                binding.Quote.Multiplier.ToString(),
                binding.Quote.ClearingIncrement.ToString(),
                binding.Quote.TradingTick.ToString(),
                label));
        }

        return [.. choices
            .OrderBy(c => c.CurveCode, StringComparer.Ordinal)
            .ThenBy(c => c.DeliveryFrom, StringComparer.Ordinal)
            .ThenBy(c => c.FuturesSeriesCode, StringComparer.Ordinal)];
    }

    internal async Task<JsonElement> SaveAccountMapping(
        NpgsqlConnection connection, ExchangeAccountMappingSaveRequest request, CancellationToken ct)
    {
        if (request is null || request.RequestId == Guid.Empty || request.ExpectedRevision < 0 ||
            !IsIntakeCode(request.ProviderCode) || !IsIntakeCode(request.ExchangeCode) ||
            !IsIntakeCode(request.ClearingHouseCode) || !IsIntakeCode(request.ClearingFirmCode) ||
            !IsIntakeCode(request.AccountCode) ||
            request.BookId == Guid.Empty ||
            request.LegalEntityId == Guid.Empty || request.LegalEntityRevision <= 0 ||
            request.CounterpartyId == Guid.Empty || request.CounterpartyRevision <= 0 ||
            request.ClearingBrokerId == Guid.Empty || request.ClearingBrokerRevision <= 0 ||
            (request.ExecutingBrokerId is null) != (request.ExecutingBrokerRevision is null) ||
            request.ExecutingBrokerId == Guid.Empty || request.ExecutingBrokerRevision is <= 0)
        {
            throw new MarketDataException("exchange_account_mapping_input", Refusal("exchange_account_mapping_input"));
        }

        var body = JsonSerializer.Serialize(new
        {
            expectedRevision = request.ExpectedRevision,
            providerCode = request.ProviderCode,
            exchangeCode = request.ExchangeCode,
            clearingHouseCode = request.ClearingHouseCode,
            clearingFirmCode = request.ClearingFirmCode,
            accountCode = request.AccountCode,
            bookId = request.BookId,
            legalEntityId = request.LegalEntityId,
            legalEntityRevision = request.LegalEntityRevision,
            counterpartyId = request.CounterpartyId,
            counterpartyRevision = request.CounterpartyRevision,
            clearingBrokerId = request.ClearingBrokerId,
            clearingBrokerRevision = request.ClearingBrokerRevision,
            executingBrokerId = request.ExecutingBrokerId,
            executingBrokerRevision = request.ExecutingBrokerRevision
        }, Json);

        await using var command = ScheduleStore.Command(connection,
            "SELECT market_data.save_exchange_account_mapping($1,$2,$3::jsonb)::text",
            database.Manifest.CatalogId, request.RequestId, body);
        using var doc = JsonDocument.Parse((string)(await command.ExecuteScalarAsync(ct))!);
        return doc.RootElement.Clone();
    }

    internal async Task<JsonElement> ImportSyntheticExecutions(
        NpgsqlConnection connection, SyntheticExecutionImportRequest request, CancellationToken ct)
    {
        RequireSyntheticMode();
        if (request is null || request.RequestId == Guid.Empty || !IsIntakeDate(request.TradeDate))
            throw new MarketDataException("exchange_intake_input", "Supply a valid request ID, venue (CME, ICE or BROKER), trade date (1970-01-01 to 2100-12-31) and revision mode.");

        var fromUtc = new DateTimeOffset(request.TradeDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        var throughUtc = new DateTimeOffset(request.TradeDate.ToDateTime(new TimeOnly(23, 59, 59), DateTimeKind.Utc));

        TradeCaptureBatch batch;
        if (string.Equals(request.Venue, "CME", StringComparison.Ordinal))
        {
            var mode = request.RevisionMode switch
            {
                "Initial" => SyntheticCmeStpMode.Initial,
                "Amendment" => SyntheticCmeStpMode.Amendment,
                "Combined" => SyntheticCmeStpMode.Combined,
                "CloseOut" => SyntheticCmeStpMode.CloseOut,
                "Cancellation" => SyntheticCmeStpMode.Cancellation,
                _ => throw new MarketDataException("exchange_intake_input", "Synthetic CME STP mode must be Initial, Amendment, Combined, CloseOut or Cancellation.")
            };
            var settings = new ExchangeApiConnectionSettings("http://127.0.0.1/synthetic/cme-stp", "synthetic-preview", "synthetic-secret", true, 1024 * 1024);
            using var http = new HttpClient(new SyntheticCmeStpProxyHandler(mode));
            var adapter = new CmeStpTradeCaptureAdapter(http, settings);
            batch = await ExchangeConnectors.FetchExecutionsAsync(
                adapter, new(request.RequestId, "NYMEX", "ACCT-01", fromUtc, throughUtc, null, 100), ct);
        }
        else if (string.Equals(request.Venue, "ICE", StringComparison.Ordinal))
        {
            if (!string.Equals(request.RevisionMode, "Initial", StringComparison.Ordinal))
                throw new MarketDataException("exchange_intake_input", "Synthetic ICE STP mode must be Initial.");
            var settings = new ExchangeApiConnectionSettings("http://127.0.0.1/synthetic/ice-stp", "synthetic-preview", "synthetic-secret", true, 1024 * 1024);
            using var http = new HttpClient(new SyntheticIceTradeCaptureProxyHandler());
            var adapter = new IceTradeCaptureAdapter(http, settings);
            batch = await ExchangeConnectors.FetchExecutionsAsync(
                adapter, new(request.RequestId, "IFED", "ACCT-ICE-01", fromUtc, throughUtc, null, 100), ct);
        }
        else if (string.Equals(request.Venue, "BROKER", StringComparison.Ordinal))
        {
            if (!string.Equals(request.RevisionMode, "Initial", StringComparison.Ordinal))
                throw new MarketDataException("exchange_intake_input", "Synthetic Broker drop-copy mode must be Initial.");
            var settings = new ExchangeApiConnectionSettings("http://127.0.0.1/synthetic/broker-stp", "synthetic-preview", "synthetic-secret", true, 1024 * 1024);
            using var http = new HttpClient(new SyntheticBrokerDropCopyProxyHandler());
            var adapter = new BrokerDropCopyTradeCaptureAdapter(http, settings, "SYNTH_BROKER");
            batch = await ExchangeConnectors.FetchExecutionsAsync(
                adapter, new(request.RequestId, "SYNTH_EEX", "ACCT-EU-01", fromUtc, throughUtc, null, 100), ct);
        }
        else
        {
            throw new MarketDataException("exchange_intake_input", "Synthetic STP execution intake supports venue CME, ICE or BROKER.");
        }

        return await PersistExecutionBatch(connection, request.RequestId, batch, ct);
    }

    internal async Task<JsonElement> ImportRetainedExecutions(
        NpgsqlConnection connection, ImportRetainedExecutionsRequest request, CancellationToken ct)
    {
        if (request is null || request.RequestId == Guid.Empty)
            throw new MarketDataException("exchange_intake_input", "Supply a valid requestId, format (CmeFixml, IceFix44 or BrokerDropCopyJson), fileName and rawPayload.");

        TradeCaptureBatch batch = request.Format switch
        {
            "CmeFixml" => string.IsNullOrWhiteSpace(request.ProviderCode) || string.Equals(request.ProviderCode, "CME", StringComparison.Ordinal)
                ? CmeStpTradeCaptureAdapter.ParseRetainedDocument(request.RequestId, request.FileName, request.RawPayload)
                : throw new MarketDataException("exchange_intake_input", "CmeFixml retained files must use providerCode 'CME' or omit providerCode."),
            "IceFix44" => string.IsNullOrWhiteSpace(request.ProviderCode) || string.Equals(request.ProviderCode, "ICE", StringComparison.Ordinal)
                ? IceTradeCaptureAdapter.ParseRetainedDocument(request.RequestId, request.FileName, request.RawPayload)
                : throw new MarketDataException("exchange_intake_input", "IceFix44 retained files must use providerCode 'ICE' or omit providerCode."),
            "BrokerDropCopyJson" => !string.IsNullOrWhiteSpace(request.ProviderCode) && IsIntakeCode(request.ProviderCode) && request.ProviderCode.Length <= 44
                ? BrokerDropCopyTradeCaptureAdapter.ParseRetainedDocument(request.RequestId, request.ProviderCode, request.FileName, request.RawPayload)
                : throw new MarketDataException("exchange_intake_input", "BrokerDropCopyJson retained files require an explicit providerCode (1-44 characters without '/')."),
            _ => throw new MarketDataException("exchange_intake_input", "Unsupported STP file format. Select CmeFixml, IceFix44 or BrokerDropCopyJson.")
        };

        return await PersistExecutionBatch(connection, request.RequestId, batch, ct);
    }

    private async Task<JsonElement> PersistExecutionBatch(
        NpgsqlConnection connection, Guid requestId, TradeCaptureBatch batch, CancellationToken ct)
    {
        if (!IsIntakeCode(batch.Receipt.ConnectorId) || !IsIntakeCode(batch.Receipt.ProviderCode))
            throw new MarketDataException("connector_response", "Execution batch connectorId and providerCode must be 1-64 intake code characters.");
        foreach (var e in batch.Executions)
        {
            if (!IsIntakeCode(e.ProviderCode) || !IsIntakeCode(e.ExchangeCode) || !IsIntakeCode(e.ClearingHouseCode) ||
                !IsIntakeCode(e.ClearingFirmCode) || !IsIntakeCode(e.AccountCode) || !IsIntakeCode(e.ProductCode) ||
                !IsIntakeCode(e.ContractCode) || !IsIntakeCode(e.PriceUnitCode) ||
                e.ExecutionId.Length is < 1 or > 128 || !IsIntakeDate(e.TradeDate) || e.RevisionNumber is < 1 or > 10000)
                throw new MarketDataException("connector_response", "Staged execution row violates intake code (1-64 chars without '/'), date (1970-2100) or revision (1-10000) bounds.");
        }
        var body = JsonSerializer.Serialize(new
        {
            receipt = SerializeReceipt(batch.Receipt),
            executions = batch.Executions.Select(e => new
            {
                providerCode = e.ProviderCode,
                exchangeCode = e.ExchangeCode,
                clearingHouseCode = e.ClearingHouseCode,
                executionId = e.ExecutionId,
                revisionNumber = e.RevisionNumber,
                supersedesExecutionId = e.SupersedesExecutionId,
                tradeDate = e.TradeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                executedAtUtc = ConnectorValidation.FormatUtc(e.ExecutedAtUtc),
                instrumentKind = e.InstrumentKind.ToString(),
                productCode = e.ProductCode,
                contractCode = e.ContractCode,
                maturityPeriod = e.MaturityPeriod,
                optionRight = e.OptionRight?.ToString(),
                strikePrice = e.StrikePrice?.ToString(),
                side = e.Side.ToString(),
                quantityLots = e.QuantityLots.ToString(),
                executionPrice = e.ExecutionPrice.ToString(),
                currencyCode = e.CurrencyCode,
                priceUnitCode = e.PriceUnitCode,
                quoteMultiplier = e.QuoteMultiplier.ToString(),
                positionEffect = e.PositionEffect?.ToString(),
                accountCode = e.AccountCode,
                clearingFirmCode = e.ClearingFirmCode,
                executingBrokerCode = e.ExecutingBrokerCode,
                counterpartyCode = e.CounterpartyCode,
                status = e.Status.ToString(),
                documentSha256 = e.DocumentSha256,
                dedupKey = e.DeterministicDeduplicationKey,
                economicPayloadSha256 = e.EconomicPayloadSha256
            })
        }, Json);

        await using var command = ScheduleStore.Command(connection,
            "SELECT market_data.record_exchange_execution_batch($1,$2,$3::jsonb)::text",
            database.Manifest.CatalogId, requestId, body);
        using var doc = JsonDocument.Parse((string)(await command.ExecuteScalarAsync(ct))!);
        return doc.RootElement.Clone();
    }

    internal async Task<JsonElement?> ReplayExecutionBooking(
        NpgsqlConnection connection, BookExchangeExecutionRequest request, CancellationToken ct)
    {
        var memoNorm = ValidateBookExecutionRequest(request);
        var body = JsonSerializer.Serialize(new
        {
            stagedExecutionId = request.StagedExecutionId,
            accountMappingId = request.AccountMappingId,
            definitionRevisionId = request.DefinitionRevisionId,
            curveCode = request.CurveCode,
            contractId = request.ContractId,
            memo = memoNorm
        }, Json);

        await using var command = ScheduleStore.Command(connection,
            "SELECT market_data.replay_exchange_execution_booking($1,$2,$3::jsonb)::text",
            database.Manifest.CatalogId, request.RequestId, body);
        var scalar = await command.ExecuteScalarAsync(ct);
        if (scalar is null or DBNull) return null;
        using var doc = JsonDocument.Parse((string)scalar);
        return doc.RootElement.Clone();
    }

    internal async Task<JsonElement> BookExecution(
        NpgsqlConnection connection, PinnedContext pin, BookExchangeExecutionRequest request, CancellationToken ct)
    {
        var memoNorm = ValidateBookExecutionRequest(request);
        var prepBody = JsonSerializer.Serialize(new
        {
            stagedExecutionId = request.StagedExecutionId,
            accountMappingId = request.AccountMappingId,
            definitionRevisionId = request.DefinitionRevisionId,
            curveCode = request.CurveCode,
            contractId = request.ContractId,
            memo = memoNorm
        }, Json);

        await using var prepCommand = ScheduleStore.Command(connection,
            "SELECT market_data.prepare_exchange_execution_booking($1,$2,$3::jsonb)::text",
            database.Manifest.CatalogId, request.RequestId, prepBody);
        using var prepDoc = JsonDocument.Parse((string)(await prepCommand.ExecuteScalarAsync(ct))!);
        var prepRoot = prepDoc.RootElement;
        if (prepRoot.GetProperty("replayed").GetBoolean())
            return prepRoot.GetProperty("outcome").Clone();

        var frame = pin.RequireFrame();
        var terms = await MarketInputSelection.ReadTerms(database, connection, request.DefinitionRevisionId, ct);

        var effectiveMemo = memoNorm ??
            $"STP {prepRoot.GetProperty("providerCode").GetString()}/{prepRoot.GetProperty("exchangeCode").GetString()} {prepRoot.GetProperty("executionId").GetString()} rev {prepRoot.GetProperty("revisionNumber").GetInt32()} ({prepRoot.GetProperty("clearingFirmCode").GetString()}/{prepRoot.GetProperty("accountCode").GetString()})";

        Guid? execBrokerId = prepRoot.TryGetProperty("executingBrokerId", out var ebIdEl) && ebIdEl.ValueKind == JsonValueKind.String
            ? ebIdEl.GetGuid() : null;
        int? execBrokerRev = prepRoot.TryGetProperty("executingBrokerRevision", out var ebRevEl) && ebRevEl.ValueKind == JsonValueKind.Number
            ? ebRevEl.GetInt32() : null;
        string? posEffect = prepRoot.TryGetProperty("positionEffect", out var peEl) && peEl.ValueKind == JsonValueKind.String
            ? peEl.GetString() : null;

        var futuresBookReq = new FuturesBookRequest(
            OperationId: request.RequestId,
            SnapshotId: request.SnapshotId,
            BookId: prepRoot.GetProperty("bookId").GetGuid(),
            Curve: request.CurveCode,
            ContractId: request.ContractId,
            Lots: prepRoot.GetProperty("signedLots").GetString(),
            ExecutionPrice: prepRoot.GetProperty("executionPrice").GetString(),
            ExecutedAt: null,
            Convention: database.Manifest.FuturesConvention,
            KnowledgeMode: "current",
            TraderId: null,
            TraderRevision: null,
            Memo: effectiveMemo,
            TradeDate: null,
            LegalEntityId: prepRoot.GetProperty("legalEntityId").GetGuid(),
            LegalEntityRevision: prepRoot.GetProperty("legalEntityRevision").GetInt32(),
            CounterpartyId: prepRoot.GetProperty("counterpartyId").GetGuid(),
            CounterpartyRevision: prepRoot.GetProperty("counterpartyRevision").GetInt32(),
            ClearingBrokerId: prepRoot.GetProperty("clearingBrokerId").GetGuid(),
            ClearingBrokerRevision: prepRoot.GetProperty("clearingBrokerRevision").GetInt32(),
            ExecutingBrokerId: execBrokerId,
            ExecutingBrokerRevision: execBrokerRev,
            PositionEffect: posEffect,
            DefinitionRevisionId: request.DefinitionRevisionId);

        var booked = await futuresStore.Book(connection, terms, frame, futuresBookReq, ct);
        var tradeId = booked.Id("tradeId");

        var completeBody = JsonSerializer.Serialize(new
        {
            stagedExecutionId = request.StagedExecutionId,
            accountMappingId = request.AccountMappingId,
            definitionRevisionId = request.DefinitionRevisionId,
            curveCode = request.CurveCode,
            contractId = request.ContractId,
            tradeId,
            tradeRevision = 1,
            memo = memoNorm
        }, Json);

        await using var completeCommand = ScheduleStore.Command(connection,
            "SELECT market_data.complete_exchange_execution_booking($1,$2,$3::jsonb)::text",
            database.Manifest.CatalogId, request.RequestId, completeBody);
        using var completeDoc = JsonDocument.Parse((string)(await completeCommand.ExecuteScalarAsync(ct))!);
        return completeDoc.RootElement.Clone();
    }

    internal async Task<JsonElement?> ReplayExecutionAmendment(
        NpgsqlConnection connection, AmendExchangeExecutionRequest request, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection,
            "SELECT market_data.replay_exchange_execution_amendment($1,$2,$3::jsonb)::text",
            database.Manifest.CatalogId, request.RequestId, AmendmentBody(request));
        var scalar = await command.ExecuteScalarAsync(ct);
        if (scalar is null or DBNull) return null;
        using var doc = JsonDocument.Parse((string)scalar);
        return doc.RootElement.Clone();
    }

    // Applies a later exchange revision of a booked stream to its trade through the native amendment, or records that
    // it changes nothing, in the request's transaction. The database plans and verifies; this only sequences.
    internal async Task<JsonElement> AmendExecution(
        NpgsqlConnection connection, PinnedContext pin, AmendExchangeExecutionRequest request, CancellationToken ct)
    {
        var body = AmendmentBody(request);
        await using var prepare = ScheduleStore.Command(connection,
            "SELECT market_data.prepare_exchange_execution_amendment($1,$2,$3::jsonb)::text",
            database.Manifest.CatalogId, request.RequestId, body);
        using var planDoc = JsonDocument.Parse((string)(await prepare.ExecuteScalarAsync(ct))!);
        var plan = planDoc.RootElement;
        if (plan.GetProperty("replayed").GetBoolean())
            return plan.GetProperty("outcome").Clone();

        var revision = plan.GetProperty("baseRevision").GetInt32();
        if (!plan.GetProperty("unchanged").GetBoolean())
        {
            var frame = pin.RequireFrame();
            var terms = await MarketInputSelection.ReadTerms(database, connection, request.DefinitionRevisionId, ct);
            await futuresStore.Amend(connection, terms, frame, new FuturesAmendRequest(
                OperationId: request.RequestId,
                SnapshotId: request.SnapshotId,
                TradeId: plan.Id("tradeId"),
                ExpectedRevision: revision,
                BookId: plan.Id("bookId"),
                Curve: request.CurveCode,
                ContractId: request.ContractId,
                Lots: plan.Text("signedLots"),
                ExecutionPrice: plan.Text("executionPrice"),
                ExecutedAt: null,
                EffectiveAt: frame.At.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                Reason: request.Reason.Trim(),
                Convention: database.Manifest.FuturesConvention,
                AmendmentConvention: FuturesStore.AmendmentConvention,
                KnowledgeMode: "current",
                Memo: plan.Text("memo"),
                LegalEntityId: plan.Id("legalEntityId"),
                LegalEntityRevision: plan.GetProperty("legalEntityRevision").GetInt32(),
                CounterpartyId: plan.Id("counterpartyId"),
                CounterpartyRevision: plan.GetProperty("counterpartyRevision").GetInt32(),
                ClearingBrokerId: plan.Id("clearingBrokerId"),
                ClearingBrokerRevision: plan.GetProperty("clearingBrokerRevision").GetInt32(),
                ExecutingBrokerId: plan.OptionalId("executingBrokerId"),
                ExecutingBrokerRevision: plan.TryGetProperty("executingBrokerRevision", out var executing) && executing.ValueKind == JsonValueKind.Number ? executing.GetInt32() : null,
                PositionEffect: plan.OptionalText("positionEffect"),
                DefinitionRevisionId: request.DefinitionRevisionId), ct);
            revision++;
        }

        var completion = JsonNode.Parse(body)!.AsObject();
        completion["tradeRevision"] = revision;
        await using var complete = ScheduleStore.Command(connection,
            "SELECT market_data.complete_exchange_execution_amendment($1,$2,$3::jsonb)::text",
            database.Manifest.CatalogId, request.RequestId, completion.ToJsonString());
        using var outcome = JsonDocument.Parse((string)(await complete.ExecuteScalarAsync(ct))!);
        return outcome.RootElement.Clone();
    }

    private static string AmendmentBody(AmendExchangeExecutionRequest request)
    {
        if (request is null || request.RequestId == Guid.Empty || request.StagedExecutionId == Guid.Empty ||
            request.AccountMappingId == Guid.Empty || request.DefinitionRevisionId == Guid.Empty ||
            request.ContractId == Guid.Empty || !IsSourceCode(request.CurveCode))
        {
            throw new MarketDataException("exchange_amend_input", Refusal("exchange_amend_input"));
        }
        return JsonSerializer.Serialize(new
        {
            stagedExecutionId = request.StagedExecutionId,
            accountMappingId = request.AccountMappingId,
            definitionRevisionId = request.DefinitionRevisionId,
            curveCode = request.CurveCode,
            contractId = request.ContractId,
            reason = request.Reason?.Trim(),
            memo = request.Memo
        }, Json);
    }

    private static string? ValidateBookExecutionRequest(BookExchangeExecutionRequest request)
    {
        if (request is null || request.RequestId == Guid.Empty || request.StagedExecutionId == Guid.Empty ||
            request.AccountMappingId == Guid.Empty || request.DefinitionRevisionId == Guid.Empty ||
            request.ContractId == Guid.Empty || !IsSourceCode(request.CurveCode))
        {
            throw new MarketDataException("exchange_book_input", Refusal("exchange_book_input"));
        }
        var memoNorm = string.IsNullOrWhiteSpace(request.Memo) ? null : request.Memo.Trim();
        if (memoNorm is not null && memoNorm.Length > 4000)
            throw new MarketDataException("exchange_book_input", "Trade memo is limited to 4000 characters.");
        return memoNorm;
    }

    private static string AccountKey(ExchangeAccountMappingView m) =>
        $"{m.ProviderCode}|{m.ExchangeCode}|{m.ClearingHouseCode}|{m.ClearingFirmCode}|{m.AccountCode}";

    private static string AccountKey(ExchangeStagedExecutionView e) =>
        $"{e.ProviderCode}|{e.ExchangeCode}|{e.ClearingHouseCode}|{e.ClearingFirmCode}|{e.AccountCode}";

    private sealed record RawExchangeStpCounts(int ExecutionCount, int BookedExecutionCount, int AccountMappingCount, int FollowUpCount);

    private sealed record RawExchangeStpState(
        bool CanReadStp,
        bool CanReadTrades,
        bool CanBookTrades,
        RawExchangeStpCounts? Counts,
        ImmutableArray<ExchangeAccountMappingView> AccountMappings,
        ImmutableArray<ExchangeStagedExecutionView> Executions,
        ImmutableArray<ExchangeBookChoice> Books,
        ImmutableArray<ExchangePartyChoice> LegalEntities,
        ImmutableArray<ExchangePartyChoice> Counterparties);
}
