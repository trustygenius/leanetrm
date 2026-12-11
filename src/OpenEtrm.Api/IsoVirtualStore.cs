using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Iso.Virtuals;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.Api;

internal sealed class IsoVirtualStore(PreviewDatabase database)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Refusal(string code) => code switch
    {
        "iso_virtual_denied" => "You do not have authority for this ISO virtual operation in the current context.",
        "iso_virtual_unavailable" => "The requested ISO virtual position or its pinned reference revision is unavailable.",
        "iso_virtual_input" => "Check the ISO virtual booking or intake inputs and supply explicit values.",
        "iso_virtual_request_conflict" => "This request ID was already used with a different ISO virtual payload.",
        "iso_virtual_trade_conflict" => "A trade with this ID already exists.",
        "iso_virtual_trade_missing" => "The specified ISO virtual trade was not found.",
        "iso_virtual_market_missing" => "The selected ISO market contract or currency was not found in the sealed reference revision.",
        "iso_virtual_definition_missing" => "The selected sealed market-data definition revision was not found.",
        "iso_virtual_book_missing" => "The selected trading book was not found at the booking effective time.",
        "iso_virtual_account_missing" => "The selected ISO participant account was not found for this market.",
        "iso_virtual_node_missing" => "One or more selected ISO pricing nodes were not found for this market.",
        "iso_virtual_node_ambiguous" => "The pricing node code matches multiple network models; select a specific network model.",
        "iso_virtual_kind" => "Choose a supported ISO virtual product kind (INC, DEC, Up-To-Congestion, or ERCOT DAM PTP Obligation).",
        "iso_virtual_policy_mismatch" => "The selected settlement policy or pricing nodes do not match the ISO market and virtual product kind.",
        "iso_virtual_rt_basis_mismatch" => "The selected real-time source policy does not match the ISO market's virtual settlement basis.",
        "iso_virtual_valuation_policy" => "Choose an explicit virtual valuation policy (intraday RT forward mark or explicit DART spread mark).",
        "iso_virtual_payment" => "Supply an explicit UTC settlement payment instant.",
        "iso_virtual_date" => "Supply a valid operating date between 2000-01-01 and 2100-12-31.",
        "iso_virtual_slot" => "Hourly cleared virtual slots must match exact native operating-day hours with positive cleared MW.",
        "iso_virtual_curve" => "Every declared virtual valuation curve must reference a member in the sealed definition revision and match the chosen product kind, settlement policy, and valuation policy.",
        "iso_virtual_curve_unit" => "Every declared virtual valuation curve must match the ISO market energy price unit.",
        "iso_virtual_composition" => "Virtual Side composition failed canonical validation.",
        "iso_virtual_currency" => "The currency must match the selected ISO market contract currency.",
        "iso_virtual_intake" => "Check the CSV or JSON daily cleared virtual award file against the required columns.",
        "iso_virtual_intake_size" => "The virtual award intake payload exceeds the 1 MB or 10,000-row cap.",
        "iso_virtual_award_duplicate" => "The virtual award intake batch contains duplicate external award identifiers.",
        "iso_virtual_award_conflict" => "An external virtual award identifier already exists with conflicting cleared terms.",
        "iso_virtual_award_partial_overlap" => "An operating-day virtual strip already exists in an earlier staged batch; re-importing partial overlapping hours for the same strip is not allowed.",
        "iso_virtual_award_missing" => "The selected staged virtual award strip was not found.",
        "iso_virtual_award_already_booked" => "This staged virtual award strip has already been booked.",
        "iso_virtual_mapping_mismatch" => "The selected account-to-book mapping does not match the staged virtual strip's ISO account.",
        "iso_virtual_award_booking_mismatch" => "The booked virtual trade terms or hourly slots do not match the staged award strip.",
        "iso_virtual_award_same_xact" => "Linking a staged virtual strip requires booking within the same database transaction.",
        "iso_virtual_determination" => "Supply valid operating-day DART settlement determination totals matching the booked strip.",
        "iso_virtual_determination_conflict" => "A conflicting DART settlement determination already exists for this input digest.",
        "iso_virtual_rt_source_conflict" => "Hourly integrated RT LMP disagrees with subhourly 12x5m aggregated RT LMP for the same node and hour.",
        "iso_virtual_rt_source_ambiguous" => "Multiple visible real-time LMP sources match this pricing node and role; resolve the duplicate source before valuing.",
        "iso_virtual_scope" => "Specify a valid book, portfolio, or trade scope for ISO virtual positions.",
        "iso_virtual_metadata" => "ISO virtual position metadata could not be assembled completely.",
        "iso_virtual_historical" => "Return to working data to book ISO virtuals, stage awards, or record determinations.",
        "trade_limit_reached" => "This workspace has reached its 100,000-trade limit.",
        _ => "The ISO virtual operation could not be completed.",
    };

    internal static object BuildBookVirtualEnvelope(BookIsoVirtualRequest request) => new
    {
        snapshotId = request.SnapshotId,
        tradeId = request.TradeId,
        bookId = request.BookId,
        definitionRevisionId = request.DefinitionRevisionId,
        isoReferenceCatalogId = request.IsoReferenceCatalogId,
        isoReferenceRevisionId = request.IsoReferenceRevisionId,
        isoMarketCode = IsoFtrStore.NullIfBlank(request.IsoMarketCode),
        isoAccountId = request.IsoAccountId,
        operatingDate = IsoFtrStore.NullIfBlank(request.OperatingDate),
        virtualKind = IsoFtrStore.NullIfBlank(request.VirtualKind),
        sourceNodeId = request.SourceNodeId,
        sinkNodeId = request.SinkNodeId,
        settlementPolicy = IsoFtrStore.NullIfBlank(request.SettlementPolicy),
        rtSourcePolicy = IsoFtrStore.NullIfBlank(request.RtSourcePolicy),
        valuationPolicy = IsoFtrStore.NullIfBlank(request.ValuationPolicy),
        paymentAtUtc = IsoFtrStore.NullIfBlank(request.PaymentAtUtc),
        tradeDate = IsoFtrStore.NullIfBlank(request.TradeDate),
        legalEntityId = request.LegalEntityId,
        legalEntityRevision = request.LegalEntityRevision,
        counterpartyId = request.CounterpartyId,
        counterpartyRevision = request.CounterpartyRevision,
        quantityScale = IsoFtrStore.NullIfBlank(request.QuantityScale),
        externalStripId = IsoFtrStore.NullIfBlank(request.ExternalStripId),
        memo = IsoFtrStore.NullIfBlank(request.Memo),
        curves = SerializeCurvesInput(request.Curves),
        slots = request.Slots?.Select(s => s is null
            ? throw new MarketDataException("iso_virtual_input", "Hourly virtual slots cannot contain null entries.")
            : new
            {
                hourStartUtc = IsoFtrStore.NullIfBlank(s.HourStartUtc),
                hourEndUtc = IsoFtrStore.NullIfBlank(s.HourEndUtc),
                hourBeginning = s.HourBeginning,
                dstOccurrence = s.DstOccurrence,
                clearedMw = IsoFtrStore.NullIfBlank(s.ClearedMw),
                clearedDaPrice = IsoFtrStore.NullIfBlank(s.ClearedDaPrice),
                clearedDaSourcePrice = IsoFtrStore.NullIfBlank(s.ClearedDaSourcePrice),
                clearedDaSinkPrice = IsoFtrStore.NullIfBlank(s.ClearedDaSinkPrice),
            }).ToArray(),
    };

    internal static object BuildStageAwardsEnvelope(ImportIsoVirtualAwardsRequest request) => new
    {
        isoReferenceCatalogId = request.IsoReferenceCatalogId,
        isoReferenceRevisionId = request.IsoReferenceRevisionId,
        isoMarketCode = IsoFtrStore.NullIfBlank(request.IsoMarketCode)?.ToLowerInvariant(),
        provenanceKind = IsoFtrStore.NullIfBlank(request.ProvenanceKind),
        fileFormat = IsoFtrStore.NullIfBlank(request.FileFormat)?.ToLowerInvariant(),
        networkModelId = request.NetworkModelId,
        fileContent = request.FileContent ?? "",
    };

    internal static object BuildBookStagedBatchEnvelope(BookStagedIsoVirtualAwardsRequest request) => new
    {
        snapshotId = request.SnapshotId,
        definitionRevisionId = request.DefinitionRevisionId,
        tradeDate = IsoFtrStore.NullIfBlank(request.TradeDate),
        paymentAtUtc = IsoFtrStore.NullIfBlank(request.PaymentAtUtc),
        memo = IsoFtrStore.NullIfBlank(request.Memo),
        strips = request.Strips?.Select(s => s is null
            ? throw new MarketDataException("iso_virtual_input", "Selected staged strips cannot contain null entries.")
            : new
            {
                batchId = s.BatchId,
                stripKey = IsoFtrStore.NullIfBlank(s.StripKey),
                accountMappingId = s.AccountMappingId,
                curves = SerializeCurvesInput(s.Curves),
            }).ToArray(),
    };

    internal static object BuildRecordDeterminationEnvelope(RecordIsoVirtualDeterminationRequest request) => new
    {
        snapshotId = request.SnapshotId,
        tradeId = request.TradeId,
        determinedAtUtc = IsoFtrStore.NullIfBlank(request.DeterminedAtUtc),
    };

    public async Task<JsonElement?> CheckRequestReplay(
        NpgsqlConnection connection,
        string permission,
        Guid requestId,
        string expectedKind,
        object envelope,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT security.iso_virtual_check_request($1,$2,$3,$4,$5::jsonb)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(permission);
        cmd.Parameters.AddWithValue(requestId);
        cmd.Parameters.AddWithValue(expectedKind);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(envelope, Json));
        var raw = await cmd.ExecuteScalarAsync(ct);
        return raw is string text ? IsoFtrStore.ParseJson(text) : null;
    }

    public async Task<object> ReadOperatingHours(
        NpgsqlConnection connection,
        string isoMarketCode,
        string operatingDateText,
        Guid? refCatalogId,
        Guid? refRevisionId,
        CancellationToken ct)
    {
        var isoCode = isoMarketCode?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrWhiteSpace(isoCode))
            throw new MarketDataException("iso_virtual_market_missing", "Choose an ISO market.");
        var opDate = IsoFtrStore.ParseDate(operatingDateText, "iso_virtual_date");
        if (refCatalogId.HasValue != refRevisionId.HasValue)
            throw new MarketDataException("iso_virtual_input", "Supply both isoReferenceCatalogId and isoReferenceRevisionId, or leave both empty.");
        var topoStore = new IsoTopologyStore(database);
        Guid refCat, refRev;
        if (refCatalogId.HasValue && refRevisionId.HasValue)
        {
            refCat = refCatalogId.Value;
            refRev = refRevisionId.Value;
        }
        else
        {
            var topo = await topoStore.ReadTopology(connection, null, null, isoCode, null, null, "", 1, 0, ct);
            refCat = topo.GetProperty("referenceCatalogId").GetGuid();
            refRev = topo.GetProperty("referenceRevisionId").GetGuid();
        }
        var (contract, clock, _) = await topoStore.LoadContractAndCalendar(connection, refCat, refRev, isoCode, opDate, opDate.AddDays(1), ct);
        var intervals = contract.CompileDayAheadIntervals(opDate, opDate.AddDays(1), clock, TimeOfUse.All(60), []);

        return new
        {
            isoMarketCode = contract.Code,
            operatingDate = opDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            clockCode = contract.Clock.Code,
            currencyCode = contract.Currency.Code,
            lmpStructure = contract.LmpStructure == IsoLmpStructure.SingleSpp ? "single_spp" : "energy_congestion_loss",
            expectedRtSourcePolicy = IsoVirtualPolicies.Wire(IsoVirtualPolicies.ExpectedRtSourcePolicy(contract)),
            hourCount = intervals.Length,
            hours = intervals.Select((h, idx) => new
            {
                slotOrdinal = idx,
                hourStartUtc = h.Start.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                hourEndUtc = h.End.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                hourBeginning = h.HourBeginning,
                dstOccurrence = h.Occurrence,
            }).ToArray(),
        };
    }

    public async Task<JsonElement> BookVirtual(
        NpgsqlConnection connection,
        BookIsoVirtualRequest request,
        DateTimeOffset executedAt,
        CancellationToken ct)
    {
        IsoFtrStore.RequireGuid(request.RequestId, "iso_virtual_input", "Supply a valid requestId.");
        IsoFtrStore.RequireGuid(request.BookId, "iso_virtual_input", "Supply a valid bookId.");
        IsoFtrStore.RequireGuid(request.IsoAccountId, "iso_virtual_input", "Supply a valid isoAccountId.");
        IsoFtrStore.RequireGuid(request.SourceNodeId, "iso_virtual_node_missing", "Supply a valid sourceNodeId.");
        if (request.DefinitionRevisionId is not { } defRevId || defRevId == Guid.Empty)
            throw new MarketDataException("iso_virtual_definition_missing", "Supply an explicit sealed market-data definition revision.");
        if (request.Slots is null || request.Slots.Length is < 1 or > 25)
            throw new MarketDataException("iso_virtual_slot", "Supply 1 to 25 operating-day hourly cleared virtual slots.");

        var ftrStore = new IsoFtrStore(database);
        var (refCat, refRev) = ftrStore.ResolveWriteReference(request.IsoReferenceCatalogId, request.IsoReferenceRevisionId);
        var defRev = new DefinitionRevision(database.Manifest.CatalogId, defRevId);
        var isoCode = request.IsoMarketCode?.Trim().ToLowerInvariant() ?? "";
        var opDate = IsoFtrStore.ParseDate(request.OperatingDate, "iso_virtual_date");
        var tradeDate = IsoFtrStore.ParseDate(request.TradeDate, "iso_virtual_input");
        var payAt = ParseRequiredUtc(request.PaymentAtUtc, "iso_virtual_payment");
        var kind = IsoVirtualPolicies.ParseKind(request.VirtualKind);
        var settlePol = IsoVirtualPolicies.ParseSettlementPolicy(request.SettlementPolicy);
        var rtPol = IsoVirtualPolicies.ParseRtSourcePolicy(request.RtSourcePolicy);
        var valPol = IsoVirtualPolicies.ParseValuationPolicy(request.ValuationPolicy);
        var qScale = string.IsNullOrWhiteSpace(request.QuantityScale) ? ExactDecimal.Parse("1") : ExactDecimal.Parse(request.QuantityScale);
        if (qScale.CompareTo(default) <= 0)
            throw new MarketDataException("iso_virtual_input", "Quantity scale must be strictly positive.");

        var topoStore = new IsoTopologyStore(database);
        var (contract, clock, _) = await topoStore.LoadContractAndCalendar(connection, refCat, refRev, isoCode, opDate, opDate.AddDays(1), ct);
        IsoVirtualPolicies.ValidateContractAlignment(contract, kind, settlePol, rtPol, valPol);

        var isPath = IsoVirtualPolicies.IsPathKind(kind);
        if (isPath && (request.SinkNodeId is null || request.SinkNodeId == Guid.Empty || request.SinkNodeId == request.SourceNodeId))
            throw new MarketDataException("iso_virtual_policy_mismatch", "Path virtual awards require distinct source and sink pricing nodes.");
        if (!isPath && request.SinkNodeId is not null && request.SinkNodeId != Guid.Empty)
            throw new MarketDataException("iso_virtual_policy_mismatch", "Single-node INC/DEC virtual awards must not specify a sink pricing node.");

        var energyUnit = new PriceUnit(contract.Currency, contract.EnergyQuantity, ExactDecimal.Parse("1"));
        var rawSlots = ImmutableArray.CreateBuilder<IsoVirtualHourlySlot>(request.Slots.Length);
        foreach (var sl in request.Slots)
        {
            if (sl is null)
                throw new MarketDataException("iso_virtual_input", "Hourly virtual slots cannot contain null entries.");
            var hStart = ParseRequiredUtc(sl.HourStartUtc, "iso_virtual_slot");
            var hEnd = ParseRequiredUtc(sl.HourEndUtc, "iso_virtual_slot");
            var mw = ExactDecimal.Parse(sl.ClearedMw);
            var daPrice = new UnitPrice(ExactDecimal.Parse(sl.ClearedDaPrice), energyUnit);
            UnitPrice? daSrc = string.IsNullOrWhiteSpace(sl.ClearedDaSourcePrice) ? null : new UnitPrice(ExactDecimal.Parse(sl.ClearedDaSourcePrice), energyUnit);
            UnitPrice? daSink = string.IsNullOrWhiteSpace(sl.ClearedDaSinkPrice) ? null : new UnitPrice(ExactDecimal.Parse(sl.ClearedDaSinkPrice), energyUnit);
            rawSlots.Add(new IsoVirtualHourlySlot(hStart, hEnd, opDate, sl.HourBeginning, sl.DstOccurrence, mw, daPrice, daSrc, daSink));
        }

        var curves = BuildCurveSet(request.Curves, defRev, kind, valPol, settlePol);
        var proposedInstId = OperationIdentity.For("iso_virtual_instrument_v1", request.RequestId);

        var instrument = isPath
            ? IsoVirtualInstrument.CreatePath(
                proposedInstId, contract, clock, opDate, kind,
                request.SourceNodeId, request.SinkNodeId!.Value, settlePol, rtPol, valPol, payAt,
                rawSlots.ToImmutable(), curves, [])
            : IsoVirtualInstrument.CreateEnergy(
                proposedInstId, contract, clock, opDate, kind,
                request.SourceNodeId, settlePol, rtPol, valPol, payAt,
                rawSlots.ToImmutable(), curves, []);

        var daSide = instrument.DaAwardSide;
        var rtSide = instrument.RtFloatingSide;
        var daSideId = daSide.EconomicIdentity;
        var rtSideId = rtSide.EconomicIdentity;
        var instId = instrument.EconomicIdentity;
        var daCoeff = instrument.Sides[0].Coefficient.CompareTo(default) > 0 ? 1 : -1;
        var rtCoeff = instrument.Sides[1].Coefficient.CompareTo(default) > 0 ? 1 : -1;
        var rtKindWire = isPath ? "rt_path" : "rt_energy";
        var serializedCurves = SerializeCurves(curves);

        var serializedSlots = instrument.Slots.Select(s => new
        {
            hourStartUtc = s.HourStartUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            hourEndUtc = s.HourEndUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            hourBeginning = s.HourBeginning,
            dstOccurrence = s.Occurrence,
            clearedMw = s.ClearedMw.ToString(),
            clearedDaPrice = s.ClearedDaPrice.Value.ToString(),
            clearedDaSourcePrice = s.ClearedDaSourcePrice?.Value.ToString(),
            clearedDaSinkPrice = s.ClearedDaSinkPrice?.Value.ToString(),
        }).ToArray();

        var payload = new
        {
            commandEnvelope = BuildBookVirtualEnvelope(request),
            tradeId = request.TradeId,
            bookId = request.BookId,
            definitionRevisionId = defRevId,
            isoReferenceCatalogId = refCat,
            isoReferenceRevisionId = refRev,
            isoMarketCode = isoCode,
            isoAccountId = request.IsoAccountId,
            operatingDate = opDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            virtualKind = IsoVirtualPolicies.Wire(kind),
            sourceNodeId = request.SourceNodeId,
            sinkNodeId = isPath ? request.SinkNodeId : null,
            settlementPolicy = IsoVirtualPolicies.Wire(settlePol),
            rtSourcePolicy = IsoVirtualPolicies.Wire(rtPol),
            valuationPolicy = IsoVirtualPolicies.Wire(valPol),
            paymentAt = payAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
            currencyCode = contract.Currency.Code,
            quantityScale = qScale.ToString(),
            externalStripId = IsoFtrStore.NullIfBlank(request.ExternalStripId),
            tradeDate = tradeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            legalEntityId = request.LegalEntityId,
            legalEntityRevision = request.LegalEntityRevision,
            counterpartyId = request.CounterpartyId,
            counterpartyRevision = request.CounterpartyRevision,
            memo = IsoFtrStore.NullIfBlank(request.Memo),
            curves = serializedCurves,
            slots = serializedSlots,
            proposedInstrumentId = proposedInstId,
            instrumentEconomicVersion = instId.Version,
            instrumentEconomicCanonical = instId.Canonical,
            instrumentTerms = new
            {
                operatingDate = opDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                virtualKind = IsoVirtualPolicies.Wire(kind),
                settlementPolicy = IsoVirtualPolicies.Wire(settlePol),
                rtSourcePolicy = IsoVirtualPolicies.Wire(rtPol),
                valuationPolicy = IsoVirtualPolicies.Wire(valPol),
                curves = serializedCurves,
            },
            sides = new object[]
            {
                new
                {
                    sideKind = "da_award",
                    role = "da_award",
                    coefficient = daCoeff,
                    proposedSideId = daSide.Id,
                    economicVersion = daSideId.Version,
                    economicCanonical = daSideId.Canonical,
                    terms = new
                    {
                        operatingDate = opDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        virtualKind = IsoVirtualPolicies.Wire(kind),
                        slotCount = instrument.Slots.Length,
                        totalClearedMwh = instrument.TotalClearedMwh.ToString(),
                    },
                },
                new
                {
                    sideKind = rtKindWire,
                    role = rtKindWire,
                    coefficient = rtCoeff,
                    proposedSideId = rtSide.Id,
                    economicVersion = rtSideId.Version,
                    economicCanonical = rtSideId.Canonical,
                    terms = new
                    {
                        operatingDate = opDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        virtualKind = IsoVirtualPolicies.Wire(kind),
                        settlementPolicy = IsoVirtualPolicies.Wire(settlePol),
                        rtSourcePolicy = IsoVirtualPolicies.Wire(rtPol),
                        valuationPolicy = IsoVirtualPolicies.Wire(valPol),
                        curves = serializedCurves,
                    },
                },
            },
        };

        await using var cmd = new NpgsqlCommand("SELECT security.iso_virtual_book($1,$2,$3::jsonb,$4)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(request.RequestId);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(payload, Json));
        cmd.Parameters.AddWithValue(executedAt);
        return IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<object> ReadTrades(
        NpgsqlConnection connection,
        InputFrame? frame,
        string? isoMarketCode,
        string? operatingDateFilter,
        Guid? tradeId,
        CancellationToken ct)
    {
        var isoNorm = IsoFtrStore.NullIfBlank(isoMarketCode)?.ToLowerInvariant();
        DateOnly? opDateFilter = null;
        if (!string.IsNullOrWhiteSpace(operatingDateFilter))
            opDateFilter = IsoFtrStore.ParseDate(operatingDateFilter, "iso_virtual_date");

        var positions = await IsoVirtualPositions.Read(connection, database.Manifest, [], [], ct, trade: tradeId);
        var filtered = positions
            .Where(p => isoNorm is null || string.Equals(p.IsoMarketCode, isoNorm, StringComparison.Ordinal))
            .Where(p => opDateFilter is null || p.OperatingDate == opDateFilter.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .ToImmutableArray();

        ImmutableDictionary<(Guid TradeId, Guid BindingId), IsoVirtualValuationSummary>? batchVals = null;
        if (frame is not null && !filtered.IsEmpty)
        {
            try
            {
                batchVals = await IsoVirtualPortfolio.EvaluateDetails(connection, database, frame, filtered, ct);
            }
            catch (MarketDataException)
            {
                batchVals = null;
            }
        }

        var items = new List<object>(filtered.Length);
        foreach (var pos in filtered)
        {
            IsoVirtualValuationSummary? val = null;
            string? valError = null;
            if (batchVals is not null && batchVals.TryGetValue((pos.Trade, pos.Binding), out var hit))
            {
                val = hit;
            }
            else if (frame is not null)
            {
                try
                {
                    var one = await IsoVirtualPortfolio.EvaluateDetails(connection, database, frame, [pos], ct);
                    val = one[(pos.Trade, pos.Binding)];
                }
                catch (MarketDataException ex)
                {
                    valError = ex.Message;
                }
            }

            items.Add(new
            {
                tradeId = pos.Trade,
                bindingId = pos.Binding,
                instrumentId = pos.InstrumentId,
                tradeReference = TradingReference.Trade(pos.Head),
                instrumentReference = TradingReference.Instrument(pos.Head),
                bookId = pos.Book.Id("id"),
                bookName = pos.Book.Text("name"),
                isoMarketCode = pos.IsoMarketCode,
                isoMarketName = pos.IsoMarketName,
                isoAccountId = pos.Account.Id("id"),
                externalAccountId = pos.Account.Text("external_account_id"),
                operatingDate = pos.OperatingDate,
                virtualKind = pos.VirtualKind,
                sourceNodeId = pos.Instrument.Id("source_node_id"),
                sourceNodeCode = pos.SourceNodeCode,
                sinkNodeId = pos.Instrument.OptionalText("sink_node_id"),
                sinkNodeCode = pos.SinkNodeCode,
                settlementPolicy = pos.SettlementPolicy,
                rtSourcePolicy = pos.RtSourcePolicy,
                valuationPolicy = pos.ValuationPolicy,
                paymentAt = pos.PaymentAt,
                currencyCode = pos.Instrument.Text("currency_code"),
                currency = pos.Instrument.Text("currency"),
                slotCount = pos.SlotCount,
                quantityScale = pos.QuantityScale.ToString(),
                totalClearedMwh = pos.ScaledClearedMwh.ToString(),
                executedAt = pos.Head.Text("executed_at"),
                daClearedCash = val?.DaClearedCash.ToExactString(),
                rtFloatingValue = val?.RtFloatingValue.ToExactString(),
                realizedDartPnl = val?.RealizedDartPnl.ToExactString(),
                unrealizedDartPnl = val?.UnrealizedDartPnl.ToExactString(),
                netDartPnl = val?.NetDartPnl.ToExactString(),
                settledHours = val?.SettledHours,
                unsettledHours = val?.UnsettledHours,
                totalHours = val?.TotalHours ?? pos.SlotCount,
                valuationError = valError,
                determinationCount = pos.Determinations.GetArrayLength(),
            });
        }

        return new { trades = items };
    }

    public async Task<object> ReadTradeDetail(
        NpgsqlConnection connection,
        InputFrame? frame,
        Guid tradeId,
        CancellationToken ct)
    {
        var positions = await IsoVirtualPositions.Read(connection, database.Manifest, [], [], ct, trade: tradeId);
        if (positions.Length != 1)
            throw new MarketDataException("iso_virtual_trade_missing", "The requested ISO virtual trade was not found.");
        var pos = positions[0];

        IsoVirtualValuationSummary? summary = null;
        string? valError = null;
        if (frame is not null)
        {
            try
            {
                var evaluated = await IsoVirtualPortfolio.EvaluateDetails(connection, database, frame, [pos], ct);
                summary = evaluated[(pos.Trade, pos.Binding)];
            }
            catch (MarketDataException ex)
            {
                valError = ex.Message;
            }
        }

        var ccy = pos.Instrument.Text("currency");
        var hours = summary is not null
            ? summary.Hours.Select(h => new
            {
                hourStartUtc = h.HourStartUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                hourEndUtc = h.HourEndUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                operatingDate = h.OperatingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                hourBeginning = h.HourBeginning,
                dstOccurrence = h.Occurrence,
                clearedMw = h.ClearedMw.ToString(),
                clearedDaPrice = h.ClearedDaPrice.ToExactString(),
                rtPrice = (string?)h.RtPrice.ToExactString(),
                rtPriceSource = (string?)WireRtPriceSource(h.RtPriceSource),
                daCash = (string?)h.DaCash.ToExactString(),
                rtCash = (string?)h.RtCash.ToExactString(),
                dartPnl = (string?)h.DartPnl.ToExactString(),
                isSettled = h.IsSettled,
            }).ToArray()
            : pos.Slots.EnumerateArray().Select(sl => new
            {
                hourStartUtc = sl.Text("hour_start_utc"),
                hourEndUtc = sl.Text("hour_end_utc"),
                operatingDate = sl.Text("operating_date"),
                hourBeginning = sl.GetProperty("hour_beginning").GetInt32(),
                dstOccurrence = sl.GetProperty("dst_occurrence").GetInt32(),
                clearedMw = (ExactDecimal.Parse(sl.Text("cleared_mw")) * pos.QuantityScale).ToString(),
                clearedDaPrice = sl.Text("cleared_da_price"),
                rtPrice = (string?)null,
                rtPriceSource = (string?)null,
                daCash = (string?)null,
                rtCash = (string?)null,
                dartPnl = (string?)null,
                isSettled = false,
            }).ToArray();

        return new
        {
            head = pos.Head,
            book = pos.Book,
            instrument = pos.Instrument,
            members = pos.Members,
            slots = pos.Slots,
            account = pos.Account,
            determinations = pos.Determinations,
            hours,
            valuation = summary is null ? null : new
            {
                currency = ccy,
                daClearedCash = summary.DaClearedCash.ToExactString(),
                rtFloatingValue = summary.RtFloatingValue.ToExactString(),
                realizedDartPnl = summary.RealizedDartPnl.ToExactString(),
                unrealizedDartPnl = summary.UnrealizedDartPnl.ToExactString(),
                netDartPnl = summary.NetDartPnl.ToExactString(),
                settledHours = summary.SettledHours,
                unsettledHours = summary.UnsettledHours,
                totalHours = summary.TotalHours,
                totalClearedMwh = summary.TotalClearedMwh.ToString(),
            },
            valuationError = valError,
        };
    }

    public async Task<JsonElement> StageAwards(
        NpgsqlConnection connection,
        ImportIsoVirtualAwardsRequest request,
        CancellationToken ct)
    {
        IsoFtrStore.RequireGuid(request.RequestId, "iso_virtual_input", "Supply a valid requestId.");
        var isoCode = request.IsoMarketCode?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrWhiteSpace(isoCode))
            throw new MarketDataException("iso_virtual_market_missing", "Select an ISO market.");

        var ftrStore = new IsoFtrStore(database);
        var (refCat, refRev) = ftrStore.ResolveWriteReference(request.IsoReferenceCatalogId, request.IsoReferenceRevisionId);
        var topoStore = new IsoTopologyStore(database);
        // Load contract & clock across a broad neutral range; operating-date validation uses the clock rules directly
        var (contract, clock, _) = await topoStore.LoadContractAndCalendar(connection, refCat, refRev, isoCode, new DateOnly(2020, 1, 1), new DateOnly(2020, 1, 2), ct);

        var parsedBatch = IsoVirtualAwardIntake.ParseAndGroup(request.FileFormat, request.FileContent, contract, clock);

        var acctData = await ftrStore.ReadAccountsAndMappings(connection, isoCode, ct);
        var acctByExternal = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var a in acctData.GetProperty("accounts").EnumerateArray())
            acctByExternal[a.Text("externalAccountId")] = a.Id("id");

        var topo = await topoStore.ReadTopology(connection, refCat, refRev, isoCode, request.NetworkModelId, null, "", 200, 0, ct);
        var nodesByCode = new Dictionary<string, List<Guid>>(StringComparer.Ordinal);
        void CollectNodes(JsonElement page)
        {
            foreach (var n in page.GetProperty("rows").EnumerateArray())
            {
                var code = n.Text("nodeCode");
                if (!nodesByCode.TryGetValue(code, out var list)) nodesByCode[code] = list = [];
                list.Add(n.Id("id"));
            }
        }
        CollectNodes(topo.GetProperty("nodesPage"));
        var offset = 200;
        while (topo.GetProperty("nodesPage").GetProperty("hasMore").GetBoolean())
        {
            if (offset > 100_000)
                throw new MarketDataException("iso_virtual_input", "Specify a network model to narrow pricing node lookup before staging virtual awards.");
            topo = await topoStore.ReadTopology(connection, refCat, refRev, isoCode, request.NetworkModelId, null, "", 200, offset, ct);
            CollectNodes(topo.GetProperty("nodesPage"));
            offset += 200;
        }

        Guid ResolveNode(string code)
        {
            if (!nodesByCode.TryGetValue(code, out var matches) || matches.Count == 0)
                throw new MarketDataException("iso_virtual_node_missing", $"Pricing node '{code}' is not registered for ISO '{isoCode}'.");
            if (matches.Count > 1)
                throw new MarketDataException("iso_virtual_node_ambiguous", $"Pricing node '{code}' matches multiple network models; select a network model.");
            return matches[0];
        }

        var resolvedRows = new List<object>(parsedBatch.TotalRows);
        foreach (var strip in parsedBatch.Strips)
        {
            if (!acctByExternal.TryGetValue(strip.ExternalAccountId, out var acctId))
                throw new MarketDataException("iso_virtual_account_missing", $"ISO account '{strip.ExternalAccountId}' is not registered for ISO '{isoCode}'.");
            var srcId = ResolveNode(strip.SourceNodeCode);
            Guid? sinkId = strip.SinkNodeCode is null ? null : ResolveNode(strip.SinkNodeCode);
            foreach (var row in strip.Rows)
            {
                resolvedRows.Add(new
                {
                    stripKey = strip.StripKey,
                    isoAccountId = acctId,
                    externalAwardId = row.ExternalAwardId,
                    operatingDate = row.OperatingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    virtualKind = IsoVirtualPolicies.Wire(row.VirtualKind),
                    sourceNodeId = srcId,
                    sinkNodeId = sinkId,
                    hourStartUtc = row.HourStartUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    hourEndUtc = row.HourEndUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    hourBeginning = row.HourBeginning,
                    dstOccurrence = row.DstOccurrence,
                    clearedMw = row.ClearedMw.ToString(),
                    clearedDaPrice = row.ClearedDaPrice.ToString(),
                    clearedDaSourcePrice = row.ClearedDaSourcePrice?.ToString(),
                    clearedDaSinkPrice = row.ClearedDaSinkPrice?.ToString(),
                    settlementPolicy = IsoVirtualPolicies.Wire(row.SettlementPolicy),
                    rtSourcePolicy = IsoVirtualPolicies.Wire(row.RtSourcePolicy),
                    valuationPolicy = IsoVirtualPolicies.Wire(row.ValuationPolicy),
                    currencyCode = row.CurrencyCode,
                });
            }
        }

        await using var cmd = new NpgsqlCommand("SELECT security.iso_virtual_stage_awards($1,$2,$3::jsonb)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(request.RequestId);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(new
        {
            commandEnvelope = BuildStageAwardsEnvelope(request),
            isoReferenceCatalogId = refCat,
            isoReferenceRevisionId = refRev,
            isoMarketCode = isoCode,
            provenanceKind = request.ProvenanceKind,
            sourceFormat = request.FileFormat.Trim().ToLowerInvariant(),
            documentSha256 = parsedBatch.DocumentSha256,
            rows = resolvedRows,
        }, Json));
        return IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<object> ReadAwardBatches(
        NpgsqlConnection connection,
        string? isoMarketCode,
        string? operatingDateFilter,
        CancellationToken ct)
    {
        DateOnly? opDate = null;
        if (!string.IsNullOrWhiteSpace(operatingDateFilter))
            opDate = IsoFtrStore.ParseDate(operatingDateFilter, "iso_virtual_date");

        await using var cmd = new NpgsqlCommand("SELECT security.iso_virtual_read_award_batches($1,$2,$3,NULL)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue((object?)IsoFtrStore.NullIfBlank(isoMarketCode)?.ToLowerInvariant() ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)opDate ?? DBNull.Value);
        var raw = IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);

        var rows = raw.GetProperty("rows").EnumerateArray().ToArray();
        var strips = rows
            .GroupBy(r => (BatchId: r.Id("batchId"), StripKey: r.Text("stripKey")))
            .Select(g =>
            {
                var ordered = g.OrderBy(r => r.Text("hourStartUtc"), StringComparer.Ordinal).ToArray();
                var first = ordered[0];
                var totalMwh = ExactDecimal.Parse("0");
                foreach (var r in ordered) totalMwh += ExactDecimal.Parse(r.Text("clearedMw"));
                return new
                {
                    batchId = g.Key.BatchId,
                    stripKey = g.Key.StripKey,
                    isoMarketCode = first.Text("isoMarketCode"),
                    isoAccountId = first.Id("isoAccountId"),
                    externalAccountId = first.Text("externalAccountId"),
                    accountDisplayName = first.Text("accountDisplayName"),
                    operatingDate = first.Text("operatingDate"),
                    virtualKind = first.Text("virtualKind"),
                    sourceNodeId = first.Id("sourceNodeId"),
                    sourceNodeCode = first.Text("sourceNodeCode"),
                    sinkNodeId = first.OptionalText("sinkNodeId"),
                    sinkNodeCode = first.OptionalText("sinkNodeCode"),
                    settlementPolicy = first.Text("settlementPolicy"),
                    rtSourcePolicy = first.Text("rtSourcePolicy"),
                    valuationPolicy = first.Text("valuationPolicy"),
                    currencyCode = first.Text("currencyCode"),
                    slotCount = ordered.Length,
                    totalClearedMwh = totalMwh.ToString(),
                    bookedTradeId = first.OptionalText("bookedTradeId"),
                    bookedTradeReference = first.OptionalText("bookedTradeReference"),
                };
            })
            .OrderByDescending(s => s.operatingDate, StringComparer.Ordinal)
            .ThenBy(s => s.stripKey, StringComparer.Ordinal)
            .ToArray();

        return new
        {
            batches = raw.GetProperty("batches"),
            strips,
            rows = raw.GetProperty("rows"),
        };
    }

    public async Task<JsonElement> BookStagedAwards(
        NpgsqlConnection connection,
        BookStagedIsoVirtualAwardsRequest request,
        DateTimeOffset executedAt,
        CancellationToken ct)
    {
        IsoFtrStore.RequireGuid(request.RequestId, "iso_virtual_input", "Supply a valid requestId.");
        if (request.DefinitionRevisionId is not { } defRevId || defRevId == Guid.Empty)
            throw new MarketDataException("iso_virtual_definition_missing", "Supply an explicit sealed market-data definition revision.");
        if (request.Strips is null || request.Strips.Length is < 1 or > 200)
            throw new MarketDataException("iso_virtual_input", "Select 1 to 200 staged virtual strips to book.");
        var distinctKeys = new HashSet<(Guid, string)>();
        foreach (var s in request.Strips)
        {
            if (s is null || s.BatchId == Guid.Empty || string.IsNullOrWhiteSpace(s.StripKey) || s.AccountMappingId == Guid.Empty)
                throw new MarketDataException("iso_virtual_input", "Every selected staged strip requires batchId, stripKey, and accountMappingId.");
            if (!distinctKeys.Add((s.BatchId, s.StripKey.Trim())))
                throw new MarketDataException("iso_virtual_input", "Duplicate staged strip selection in bulk booking request.");
        }

        var envelope = BuildBookStagedBatchEnvelope(request);
        if (await CheckRequestReplay(connection, "BookTrade", request.RequestId, "book_staged_batch", envelope, ct) is { } replayed)
            return replayed;

        var ftrStore = new IsoFtrStore(database);
        var acctData = await ftrStore.ReadAccountsAndMappings(connection, null, ct);
        var mappingById = acctData.GetProperty("mappings").EnumerateArray().ToDictionary(m => m.Id("id"));
        var accountById = acctData.GetProperty("accounts").EnumerateArray().ToDictionary(a => a.Id("id"));

        var requestedBatchIds = request.Strips.Select(s => s.BatchId).Distinct().ToArray();
        await using var readCmd = new NpgsqlCommand("SELECT security.iso_virtual_read_award_batches($1,NULL,NULL,$2::uuid[])::text", connection);
        readCmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        readCmd.Parameters.AddWithValue(requestedBatchIds);
        var stagedRaw = IsoFtrStore.ParseJson((string)(await readCmd.ExecuteScalarAsync(ct))!);
        var rowsByStrip = stagedRaw.GetProperty("rows").EnumerateArray()
            .GroupBy(r => (BatchId: r.Id("batchId"), StripKey: r.Text("stripKey")))
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Text("hourStartUtc"), StringComparer.Ordinal).ToArray());

        var bookedResults = new List<object>(request.Strips.Length);
        for (var i = 0; i < request.Strips.Length; i++)
        {
            var sel = request.Strips[i];
            var key = (sel.BatchId, sel.StripKey.Trim());
            if (!rowsByStrip.TryGetValue(key, out var stripRows) || stripRows.Length == 0)
                throw new MarketDataException("iso_virtual_award_missing", $"Staged virtual strip '{sel.StripKey}' was not found.");
            if (!mappingById.TryGetValue(sel.AccountMappingId, out var mapping))
                throw new MarketDataException("iso_virtual_mapping_mismatch", "Selected account-to-book mapping was not found.");

            var first = stripRows[0];
            var acctId = first.Id("isoAccountId");
            if (mapping.Id("isoAccountId") != acctId)
                throw new MarketDataException("iso_virtual_mapping_mismatch", $"Staged strip '{sel.StripKey}' belongs to a different ISO account than the selected mapping.");
            if (!accountById.TryGetValue(acctId, out var acct))
                throw new MarketDataException("iso_virtual_account_missing", "Mapped ISO participant account was not found.");

            var bookReqId = OperationIdentity.For("iso_virtual_staged_book_v1", request.RequestId, i);
            var linkReqId = OperationIdentity.For("iso_virtual_staged_link_v1", request.RequestId, i);
            Guid? sinkNodeId = first.OptionalText("sinkNodeId") is { } sk && Guid.TryParse(sk, out var skGuid) ? skGuid : null;

            var slots = stripRows.Select(r => new IsoVirtualSlotInput(
                r.Text("hourStartUtc"),
                r.Text("hourEndUtc"),
                r.GetProperty("hourBeginning").GetInt32(),
                r.GetProperty("dstOccurrence").GetInt32(),
                r.Text("clearedMw"),
                r.Text("clearedDaPrice"),
                r.OptionalText("clearedDaSourcePrice"),
                r.OptionalText("clearedDaSinkPrice"))).ToArray();

            var bookReq = new BookIsoVirtualRequest(
                bookReqId,
                request.SnapshotId,
                null,
                mapping.Id("bookId"),
                defRevId,
                acct.Id("isoReferenceCatalogId"),
                acct.Id("isoReferenceRevisionId"),
                first.Text("isoMarketCode"),
                acctId,
                first.Text("operatingDate"),
                first.Text("virtualKind"),
                first.Id("sourceNodeId"),
                sinkNodeId,
                first.Text("settlementPolicy"),
                first.Text("rtSourcePolicy"),
                first.Text("valuationPolicy"),
                request.PaymentAtUtc,
                request.TradeDate,
                acct.Id("legalEntityId"),
                acct.GetProperty("legalEntityRevision").GetInt32(),
                mapping.Id("counterpartyId"),
                mapping.GetProperty("counterpartyRevision").GetInt32(),
                slots,
                sel.Curves,
                "1",
                BoundExternalStripId(sel.StripKey),
                request.Memo);

            var booked = await BookVirtual(connection, bookReq, executedAt, ct);
            var bookedTradeId = booked.Id("tradeId");

            await using var linkCmd = new NpgsqlCommand(
                "SELECT security.iso_virtual_book_staged_strip($1,$2,$3,$4,$5,$6)::text", connection);
            linkCmd.Parameters.AddWithValue(database.Manifest.CatalogId);
            linkCmd.Parameters.AddWithValue(linkReqId);
            linkCmd.Parameters.AddWithValue(sel.BatchId);
            linkCmd.Parameters.AddWithValue(sel.StripKey.Trim());
            linkCmd.Parameters.AddWithValue(sel.AccountMappingId);
            linkCmd.Parameters.AddWithValue(bookedTradeId);
            _ = await linkCmd.ExecuteScalarAsync(ct);

            bookedResults.Add(new
            {
                batchId = sel.BatchId,
                stripKey = sel.StripKey.Trim(),
                tradeId = bookedTradeId,
                bindingId = booked.Id("bindingId"),
                instrumentId = booked.Id("instrumentId"),
                instrumentReused = booked.GetProperty("instrumentReused").GetBoolean(),
                tradeReference = booked.Text("tradeReference"),
                instrumentReference = booked.Text("instrumentReference"),
                slotCount = booked.GetProperty("slotCount").GetInt32(),
                totalClearedMwh = booked.Text("totalClearedMwh"),
            });
        }

        var outcome = new
        {
            requestId = request.RequestId,
            bookedCount = bookedResults.Count,
            replayed = false,
            bookings = bookedResults,
        };

        await using var recCmd = new NpgsqlCommand(
            "SELECT security.iso_virtual_record_batch_receipt($1,$2,$3::jsonb,$4::jsonb)::text", connection);
        recCmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        recCmd.Parameters.AddWithValue(request.RequestId);
        recCmd.Parameters.AddWithValue(JsonSerializer.Serialize(envelope, Json));
        recCmd.Parameters.AddWithValue(JsonSerializer.Serialize(outcome, Json));
        return IsoFtrStore.ParseJson((string)(await recCmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<string> BuildDeterminationWritePayload(
        NpgsqlConnection connection,
        InputFrame frame,
        RecordIsoVirtualDeterminationRequest request,
        CancellationToken ct)
    {
        IsoFtrStore.RequireGuid(request.RequestId, "iso_virtual_input", "Supply a valid requestId.");
        IsoFtrStore.RequireGuid(request.TradeId, "iso_virtual_trade_missing", "Supply a valid tradeId.");

        var positions = await IsoVirtualPositions.Read(connection, database.Manifest, [], [], ct, trade: request.TradeId);
        if (positions.Length != 1)
            throw new MarketDataException("iso_virtual_trade_missing", "The requested ISO virtual trade was not found.");
        var pos = positions[0];

        var evaluated = await IsoVirtualPortfolio.EvaluateDetails(connection, database, frame, [pos], ct);
        var summary = evaluated[(pos.Trade, pos.Binding)];
        var determinedAt = string.IsNullOrWhiteSpace(request.DeterminedAtUtc)
            ? frame.At
            : ParseRequiredUtc(request.DeterminedAtUtc, "iso_virtual_determination");

        var receipt = IsoVirtualSettlementCalculator.BuildDetermination(summary.Instrument, summary.UnitBreakdown, determinedAt);
        var scale = pos.QuantityScale;
        var daCleared = receipt.DaClearedCash.Scale(scale);
        var rtSettled = receipt.RtSettledCash.Scale(scale);
        var realized = receipt.RealizedDartPnl.Scale(scale);
        var unrealized = receipt.UnrealizedDartPnl.Scale(scale);
        var net = receipt.NetDartPnl.Scale(scale);
        var totalMwh = receipt.TotalClearedMwh * scale;

        var payload = new
        {
            commandEnvelope = BuildRecordDeterminationEnvelope(request),
            tradeId = pos.Trade,
            bindingId = pos.Binding,
            daClearedNum = daCleared.Numerator,
            daClearedDen = daCleared.Denominator,
            rtSettledNum = rtSettled.Numerator,
            rtSettledDen = rtSettled.Denominator,
            realizedDartNum = realized.Numerator,
            realizedDartDen = realized.Denominator,
            unrealizedDartNum = unrealized.Numerator,
            unrealizedDartDen = unrealized.Denominator,
            netDartNum = net.Numerator,
            netDartDen = net.Denominator,
            settledHours = receipt.SettledHours,
            unsettledHours = receipt.UnsettledHours,
            totalHours = receipt.TotalHours,
            totalClearedMwh = totalMwh.ToString(),
            determinedAtUtc = determinedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
            inputSha256 = receipt.InputSha256,
        };
        return JsonSerializer.Serialize(payload, Json);
    }

    public async Task<JsonElement> WriteDetermination(
        NpgsqlConnection connection,
        Guid requestId,
        string payloadJson,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT security.iso_virtual_record_determination($1,$2,$3::jsonb)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(requestId);
        cmd.Parameters.AddWithValue(payloadJson);
        return IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> ReadDeterminations(
        NpgsqlConnection connection,
        string? isoMarketCode,
        Guid? tradeId,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT security.iso_virtual_read_determinations($1,$2,$3)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue((object?)IsoFtrStore.NullIfBlank(isoMarketCode)?.ToLowerInvariant() ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)tradeId ?? DBNull.Value);
        return IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    private static IsoVirtualCurveSet BuildCurveSet(
        IsoVirtualCurvesInput? input,
        DefinitionRevision defRev,
        IsoVirtualKind kind,
        IsoVirtualValuationPolicy valPol,
        IsoVirtualSettlementPolicy settlePol)
    {
        if (input is null) return IsoVirtualCurveSet.None;
        CurveRequest? ToReq(IsoVirtualCurveInput? c)
        {
            if (c is null) return null;
            var code = c.CurveCode?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(code) || c.ContractId == Guid.Empty)
                throw new MarketDataException("iso_virtual_curve", "Every specified virtual curve requires a curveCode and contractId.");
            return new CurveRequest(new CurveKey(defRev, code), new ContractKey(defRev, c.ContractId));
        }

        var isPath = IsoVirtualPolicies.IsPathKind(kind);
        if (!isPath && (input.RtSinkCurve is not null || input.RtSourceCurve is not null ||
                        input.RtSinkLossCurve is not null || input.RtSourceLossCurve is not null))
            throw new MarketDataException("iso_virtual_curve", "Single-node INC/DEC virtuals do not accept path sink/source or loss curves.");
        if (isPath && input.RtNodeCurve is not null)
            throw new MarketDataException("iso_virtual_curve", "Path virtuals (UTC / ERCOT DAM PTP) do not accept a single-node rtNodeCurve.");
        if ((input.RtSinkCurve is null) != (input.RtSourceCurve is null))
            throw new MarketDataException("iso_virtual_curve", "Supply both rtSinkCurve and rtSourceCurve together, or omit both.");
        if ((input.RtSinkLossCurve is null) != (input.RtSourceLossCurve is null))
            throw new MarketDataException("iso_virtual_curve", "Supply both rtSinkLossCurve and rtSourceLossCurve together, or omit both.");
        if ((input.RtSinkLossCurve is not null || input.RtSourceLossCurve is not null) &&
            settlePol != IsoVirtualSettlementPolicy.PjmUtcCongestionPlusLoss)
            throw new MarketDataException("iso_virtual_curve", "Marginal-loss curves are only valid under pjm_utc_congestion_plus_loss_v1.");
        if (input.DartSpreadCurve is not null && valPol != IsoVirtualValuationPolicy.ExplicitDartSpreadMark)
            throw new MarketDataException("iso_virtual_curve", "A DART spread curve is only valid under explicit_dart_spread_mark_v1.");
        if (valPol == IsoVirtualValuationPolicy.ExplicitDartSpreadMark &&
            (input.RtNodeCurve is not null || input.RtSinkCurve is not null || input.RtSourceCurve is not null ||
             input.RtSinkLossCurve is not null || input.RtSourceLossCurve is not null))
            throw new MarketDataException("iso_virtual_curve", "Explicit DART spread mark valuation does not accept separate RT outright node curves.");

        return new IsoVirtualCurveSet(
            ToReq(input.RtNodeCurve),
            ToReq(input.RtSinkCurve),
            ToReq(input.RtSourceCurve),
            ToReq(input.RtSinkLossCurve),
            ToReq(input.RtSourceLossCurve),
            ToReq(input.DartSpreadCurve));
    }

    private static object? SerializeCurvesInput(IsoVirtualCurvesInput? input) => input is null ? null : new
    {
        rtNodeCurve = input.RtNodeCurve is { } rn ? new { curveCode = IsoFtrStore.NullIfBlank(rn.CurveCode), contractId = rn.ContractId } : null,
        rtSinkCurve = input.RtSinkCurve is { } rk ? new { curveCode = IsoFtrStore.NullIfBlank(rk.CurveCode), contractId = rk.ContractId } : null,
        rtSourceCurve = input.RtSourceCurve is { } rs ? new { curveCode = IsoFtrStore.NullIfBlank(rs.CurveCode), contractId = rs.ContractId } : null,
        rtSinkLossCurve = input.RtSinkLossCurve is { } kl ? new { curveCode = IsoFtrStore.NullIfBlank(kl.CurveCode), contractId = kl.ContractId } : null,
        rtSourceLossCurve = input.RtSourceLossCurve is { } sl ? new { curveCode = IsoFtrStore.NullIfBlank(sl.CurveCode), contractId = sl.ContractId } : null,
        dartSpreadCurve = input.DartSpreadCurve is { } ds ? new { curveCode = IsoFtrStore.NullIfBlank(ds.CurveCode), contractId = ds.ContractId } : null,
    };

    private static object SerializeCurves(IsoVirtualCurveSet curves) => new
    {
        rtNodeCurve = curves.RtNodeCurve is { } rn ? new { curveCode = rn.Curve.Code, contractId = rn.Contract.Id } : null,
        rtSinkCurve = curves.RtSinkCurve is { } rk ? new { curveCode = rk.Curve.Code, contractId = rk.Contract.Id } : null,
        rtSourceCurve = curves.RtSourceCurve is { } rs ? new { curveCode = rs.Curve.Code, contractId = rs.Contract.Id } : null,
        rtSinkLossCurve = curves.RtSinkLossCurve is { } kl ? new { curveCode = kl.Curve.Code, contractId = kl.Contract.Id } : null,
        rtSourceLossCurve = curves.RtSourceLossCurve is { } sl ? new { curveCode = sl.Curve.Code, contractId = sl.Contract.Id } : null,
        dartSpreadCurve = curves.DartSpreadCurve is { } ds ? new { curveCode = ds.Curve.Code, contractId = ds.Contract.Id } : null,
    };

    private static string WireRtPriceSource(IsoVirtualRtPriceSource source) => source switch
    {
        IsoVirtualRtPriceSource.SettledActual => "settled_actual",
        IsoVirtualRtPriceSource.IntradayForwardMark => "intraday_forward_mark",
        IsoVirtualRtPriceSource.DartSpreadMark => "dart_spread_mark",
        _ => "settled_actual",
    };

    private static DateTimeOffset ParseRequiredUtc(string? text, string code)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new MarketDataException(code, $"Supply a valid UTC ISO-8601 timestamp with explicit offset ({code}).");
        var s = text.Trim();
        var hasOffset = s.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
            (s.Length >= 6 && (s[^6] is '+' or '-') && s[^3] == ':' &&
             char.IsDigit(s[^5]) && char.IsDigit(s[^4]) && char.IsDigit(s[^2]) && char.IsDigit(s[^1]));
        if (!hasOffset ||
            !DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            throw new MarketDataException(code, $"Supply a valid UTC ISO-8601 timestamp with explicit 'Z' or numeric offset ({code}).");
        var utc = dto.ToUniversalTime();
        if (!TradingInstant.IsSupported(utc))
            throw new MarketDataException(code, $"Timestamp is outside supported range ({code}).");
        return utc;
    }

    internal const int MaxExternalStripIdLength = 128;

    internal static string BoundExternalStripId(string stripKey)
    {
        var trimmed = (stripKey ?? "").Trim();
        if (trimmed.Length <= MaxExternalStripIdLength)
            return trimmed;
        const int hashLength = 16;
        var suffix = HasTrailingKeyHash(trimmed)
            ? trimmed[^hashLength..]
            : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(trimmed)))[..hashLength];
        var maxPrefixLength = MaxExternalStripIdLength - 1 - hashLength;
        var prefix = trimmed[..maxPrefixLength].TrimEnd().TrimEnd('|').TrimEnd();
        return string.IsNullOrEmpty(prefix) ? suffix : $"{prefix}|{suffix}";
    }

    private static bool HasTrailingKeyHash(string value)
    {
        const int suffixWidth = 17; // '|' + 16 lowercase hex chars
        if (value.Length < suffixWidth || value[^suffixWidth] != '|')
            return false;
        for (var i = value.Length - 16; i < value.Length; i++)
        {
            var c = value[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return false;
        }
        return true;
    }
}
