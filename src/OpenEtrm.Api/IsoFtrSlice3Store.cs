using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Connectors;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Iso.Ftr;
using OpenEtrm.MarketData.Margin;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.Api;

internal sealed class IsoFtrSlice3Store(PreviewDatabase database)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly SideCalendarPolicy NeutralCalendars = new(
        CalendarBinding.NotApplicable(),
        CalendarBinding.NotApplicable(),
        CalendarBinding.NotApplicable(),
        SideCalendarPolicy.Implementation);

    internal static object BuildBookOptionEnvelope(BookIsoFtrOptionRequest request) => new
    {
        snapshotId = request.SnapshotId,
        tradeId = request.TradeId,
        bookId = request.BookId,
        definitionRevisionId = request.DefinitionRevisionId,
        isoReferenceCatalogId = request.IsoReferenceCatalogId,
        isoReferenceRevisionId = request.IsoReferenceRevisionId,
        isoMarketCode = IsoFtrStore.NullIfBlank(request.IsoMarketCode),
        isoAccountId = request.IsoAccountId,
        sourceNodeId = request.SourceNodeId,
        sinkNodeId = request.SinkNodeId,
        touClassId = request.TouClassId,
        deliveryFrom = IsoFtrStore.NullIfBlank(request.DeliveryFrom),
        deliveryTo = IsoFtrStore.NullIfBlank(request.DeliveryTo),
        valuationPolicy = IsoFtrStore.NullIfBlank(request.ValuationPolicy),
        optionSettlementPolicy = IsoFtrStore.NullIfBlank(request.OptionSettlementPolicy),
        volatilityInputMode = IsoFtrStore.NullIfBlank(request.VolatilityInputMode),
        actualRuleVersion = IsoFtrStore.NullIfBlank(request.ActualRuleVersion),
        billingSchedulePolicy = IsoFtrStore.NullIfBlank(request.BillingSchedulePolicy),
        priceUnitBasis = IsoFtrStore.NullIfBlank(request.PriceUnitBasis),
        acquisitionPrice = IsoFtrStore.NullIfBlank(request.AcquisitionPrice),
        mwQuantity = IsoFtrStore.NullIfBlank(request.MwQuantity),
        acquisitionKind = IsoFtrStore.NullIfBlank(request.AcquisitionKind),
        entitlementSettlementBasis = IsoFtrStore.NullIfBlank(request.EntitlementSettlementBasis),
        auctionId = request.AuctionId,
        externalAwardId = IsoFtrStore.NullIfBlank(request.ExternalAwardId),
        tradeDate = IsoFtrStore.NullIfBlank(request.TradeDate),
        legalEntityId = request.LegalEntityId,
        legalEntityRevision = request.LegalEntityRevision,
        counterpartyId = request.CounterpartyId,
        counterpartyRevision = request.CounterpartyRevision,
        upfrontPaymentAtUtc = IsoFtrStore.NullIfBlank(request.UpfrontPaymentAtUtc),
        paymentLagDays = request.PaymentLagDays,
        periods = request.Periods?.Select(p => new
        {
            deliveryFrom = IsoFtrStore.NullIfBlank(p.DeliveryFrom),
            deliveryTo = IsoFtrStore.NullIfBlank(p.DeliveryTo),
            paymentAtUtc = IsoFtrStore.NullIfBlank(p.PaymentAtUtc),
            pathCurveCode = IsoFtrStore.NullIfBlank(p.PathCurveCode),
            pathContractId = p.PathContractId,
            sinkCurveCode = IsoFtrStore.NullIfBlank(p.SinkCurveCode),
            sinkContractId = p.SinkContractId,
            sourceCurveCode = IsoFtrStore.NullIfBlank(p.SourceCurveCode),
            sourceContractId = p.SourceContractId,
            pathSpreadNormalVol = IsoFtrStore.NullIfBlank(p.PathSpreadNormalVol),
            sinkNormalVol = IsoFtrStore.NullIfBlank(p.SinkNormalVol),
            sourceNormalVol = IsoFtrStore.NullIfBlank(p.SourceNormalVol),
            nodalCorrelation = IsoFtrStore.NullIfBlank(p.NodalCorrelation),
        }).ToArray(),
        memo = IsoFtrStore.NullIfBlank(request.Memo),
    };

    internal static object BuildAllocateArrEnvelope(AllocateIsoArrRequest request) => new
    {
        snapshotId = request.SnapshotId,
        tradeId = request.TradeId,
        bookId = request.BookId,
        definitionRevisionId = request.DefinitionRevisionId,
        isoReferenceCatalogId = request.IsoReferenceCatalogId,
        isoReferenceRevisionId = request.IsoReferenceRevisionId,
        isoMarketCode = IsoFtrStore.NullIfBlank(request.IsoMarketCode),
        isoAccountId = request.IsoAccountId,
        sourceNodeId = request.SourceNodeId,
        sinkNodeId = request.SinkNodeId,
        touClassId = request.TouClassId,
        stageCode = IsoFtrStore.NullIfBlank(request.StageCode),
        linkedAuctionId = request.LinkedAuctionId,
        deliveryFrom = IsoFtrStore.NullIfBlank(request.DeliveryFrom),
        deliveryTo = IsoFtrStore.NullIfBlank(request.DeliveryTo),
        allocatedMw = IsoFtrStore.NullIfBlank(request.AllocatedMw),
        tradeDate = IsoFtrStore.NullIfBlank(request.TradeDate),
        legalEntityId = request.LegalEntityId,
        legalEntityRevision = request.LegalEntityRevision,
        counterpartyId = request.CounterpartyId,
        counterpartyRevision = request.CounterpartyRevision,
        externalAllocationId = IsoFtrStore.NullIfBlank(request.ExternalAllocationId),
        paymentLagDays = request.PaymentLagDays,
        memo = IsoFtrStore.NullIfBlank(request.Memo),
    };

    internal static object BuildConvertArrEnvelope(ConvertIsoArrToFtrRequest request) => new
    {
        snapshotId = request.SnapshotId,
        arrTradeId = request.ArrTradeId,
        convertMw = IsoFtrStore.NullIfBlank(request.ConvertMw),
        valuationPolicy = IsoFtrStore.NullIfBlank(request.ValuationPolicy),
        billingSchedulePolicy = IsoFtrStore.NullIfBlank(request.BillingSchedulePolicy),
        priceUnitBasis = IsoFtrStore.NullIfBlank(request.PriceUnitBasis),
        tradeDate = IsoFtrStore.NullIfBlank(request.TradeDate),
        legalEntityId = request.LegalEntityId,
        legalEntityRevision = request.LegalEntityRevision,
        counterpartyId = request.CounterpartyId,
        counterpartyRevision = request.CounterpartyRevision,
        actualRuleVersion = IsoFtrStore.NullIfBlank(request.ActualRuleVersion),
        upfrontPaymentAtUtc = IsoFtrStore.NullIfBlank(request.UpfrontPaymentAtUtc),
        paymentLagDays = request.PaymentLagDays,
        periods = request.Periods?.Select(p => new
        {
            deliveryFrom = IsoFtrStore.NullIfBlank(p.DeliveryFrom),
            deliveryTo = IsoFtrStore.NullIfBlank(p.DeliveryTo),
            paymentAtUtc = IsoFtrStore.NullIfBlank(p.PaymentAtUtc),
            pathCurveCode = IsoFtrStore.NullIfBlank(p.PathCurveCode),
            pathContractId = p.PathContractId,
            sinkCurveCode = IsoFtrStore.NullIfBlank(p.SinkCurveCode),
            sinkContractId = p.SinkContractId,
            sourceCurveCode = IsoFtrStore.NullIfBlank(p.SourceCurveCode),
            sourceContractId = p.SourceContractId,
        }).ToArray(),
        memo = IsoFtrStore.NullIfBlank(request.Memo),
    };

    public async Task<JsonElement?> CheckRequestReplay(
        NpgsqlConnection connection,
        string permission,
        Guid requestId,
        string expectedKind,
        object envelope,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT security.iso_slice3_check_request($1,$2,$3,$4,$5::jsonb)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(permission);
        cmd.Parameters.AddWithValue(requestId);
        cmd.Parameters.AddWithValue(expectedKind);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(envelope, Json));
        var raw = await cmd.ExecuteScalarAsync(ct);
        return raw is string text ? IsoFtrStore.ParseJson(text) : null;
    }

    public async Task<JsonElement> BookOption(
        NpgsqlConnection connection,
        BookIsoFtrOptionRequest request,
        DateTimeOffset executedAt,
        CancellationToken ct)
    {
        IsoFtrStore.RequireGuid(request.RequestId, "iso_ftr_input", "Supply a valid requestId.");
        IsoFtrStore.RequireGuid(request.BookId, "iso_ftr_input", "Supply a valid bookId.");
        IsoFtrStore.RequireGuid(request.IsoAccountId, "iso_ftr_input", "Supply a valid isoAccountId.");
        IsoFtrStore.RequireGuid(request.SourceNodeId, "iso_ftr_path", "Supply a valid sourceNodeId.");
        IsoFtrStore.RequireGuid(request.SinkNodeId, "iso_ftr_path", "Supply a valid sinkNodeId.");
        IsoFtrStore.RequireGuid(request.TouClassId, "iso_ftr_input", "Supply a valid touClassId.");
        if (request.SourceNodeId == request.SinkNodeId)
            throw new MarketDataException("iso_ftr_path", "Option source and sink pricing nodes must be distinct.");
        if (request.DefinitionRevisionId is not { } defRevId || defRevId == Guid.Empty)
            throw new MarketDataException("iso_ftr_definition_missing", "Supply an explicit sealed market-data definition revision.");

        var ftrStore = new IsoFtrStore(database);
        var (refCat, refRev) = ftrStore.ResolveWriteReference(request.IsoReferenceCatalogId, request.IsoReferenceRevisionId);
        var defRev = new DefinitionRevision(database.Manifest.CatalogId, defRevId);
        var from = IsoFtrStore.ParseDate(request.DeliveryFrom, "iso_ftr_period");
        var to = IsoFtrStore.ParseDate(request.DeliveryTo, "iso_ftr_period");
        var tradeDate = IsoFtrStore.ParseDate(request.TradeDate, "iso_ftr_input");
        var isoCode = request.IsoMarketCode?.Trim().ToLowerInvariant() ?? "";
        var valPolicy = IsoFtrWire.ParseOptionValuationPolicy(request.ValuationPolicy);
        var settlePolicy = IsoFtrWire.ParseOptionSettlementPolicy(request.OptionSettlementPolicy);
        IsoFtrVolatilityInputMode? volMode = string.IsNullOrWhiteSpace(request.VolatilityInputMode)
            ? null
            : IsoFtrWire.ParseVolatilityInputMode(request.VolatilityInputMode);
        var billPolicy = IsoFtrWire.ParseBillingSchedulePolicy(request.BillingSchedulePolicy);
        var unitBasis = IsoAuctionMarkNormalizer.ParsePriceUnitBasis(request.PriceUnitBasis);
        var acqKind = IsoFtrWire.ParseAcquisitionKind(request.AcquisitionKind);
        IsoFtrEntitlementSettlementBasis? settleBasis = string.IsNullOrWhiteSpace(request.EntitlementSettlementBasis)
            ? null
            : IsoFtrWire.ParseSettlementBasis(request.EntitlementSettlementBasis);
        var mwQty = ExactDecimal.Parse(request.MwQuantity);
        var acqPrice = ExactDecimal.Parse(request.AcquisitionPrice);
        if (acqKind == IsoFtrAcquisitionKind.PrimaryAuction && acqPrice.CompareTo(default) < 0)
            throw new MarketDataException("iso_ftr_acquisition", "Primary ISO auction option acquisition price must be nonnegative.");

        var topoStore = new IsoTopologyStore(database);
        var (contract, clock, holidays) = await topoStore.LoadContractAndCalendar(connection, refCat, refRev, isoCode, from, to, ct);
        var (touClassCode, touMask) = await ftrStore.LoadTouClassMask(connection, refCat, refRev, isoCode, request.TouClassId, contract.DaSettlementMinutes, ct);
        var touGrid = IsoFtrTouGridTerm.From(clock, touMask, holidays);

        // Look up sink node settlementPointType directly by nodeIdFilter so ERCOT Hub/LZ vs RN policy bounds are verified identically in domain and SQL
        string? sinkSettlementPointType = null;
        if (isoCode == "ercot")
        {
            var topo = await topoStore.ReadTopology(
                connection, refCat, refRev, isoCode, null, null, "", 1, 0, ct,
                nodeIdFilter: request.SinkNodeId);
            foreach (var n in topo.GetProperty("nodesPage").GetProperty("rows").EnumerateArray())
            {
                if (n.Id("id") == request.SinkNodeId)
                {
                    sinkSettlementPointType = n.OptionalText("settlementPointType");
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(request.ActualRuleVersion))
            throw new MarketDataException("iso_ftr_actual_rule", "Supply an explicit interval actual release rule.");
        var actualRule = request.ActualRuleVersion.Trim() switch
        {
            IntervalActualRule.PjmDayAheadReplay => IsoFtrActualRuleTerm.PjmDayAheadReplay,
            IntervalActualRule.SupportedVersion => IsoFtrActualRuleTerm.IntervalEndDue,
            _ => throw new MarketDataException("iso_ftr_actual_rule", "Choose a supported interval actual rule.")
        };

        var needsLag = billPolicy is IsoFtrBillingSchedulePolicy.ProRataMonthlyInstallment or IsoFtrBillingSchedulePolicy.ProRataDailyInstallment
            || (valPolicy == IsoFtrOptionValuationPolicy.MarkToAuctionOption && request.Periods is not { Length: > 0 });
        if (request.PaymentLagDays is { } suppliedLag && suppliedLag is < 0 or > 90)
            throw new MarketDataException("iso_ftr_acquisition", "Settlement payment lag must be between 0 and 90 days.");
        if (needsLag && request.PaymentLagDays is null)
            throw new MarketDataException("iso_ftr_acquisition", "Supply an explicit settlement payment lag in days (0–90).");
        var lagDays = request.PaymentLagDays ?? 0;

        var optionPeriods = BuildOptionPeriods(valPolicy, volMode, defRev, from, to, lagDays, request.Periods);
        var totalPerMwUnitPrice = IsoFtrAcquisitionSide.ConvertToTotalPerMwPrice(
            contract, acqPrice, unitBasis, from, to, clock, touMask, holidays);
        var installments = IsoFtrStore.BuildInstallments(
            contract, billPolicy, from, to, clock, touMask, holidays, request.UpfrontPaymentAtUtc, lagDays);

        var optSide = new IsoPathCongestionOptionSide(
            OperationIdentity.For("iso_ftr_option_side_v1", request.RequestId),
            contract, request.SourceNodeId, request.SinkNodeId, sinkSettlementPointType,
            touClassCode, touGrid, clock, valPolicy, settlePolicy, volMode, actualRule, optionPeriods, NeutralCalendars);
        var acqSide = new IsoFtrAcquisitionSide(
            OperationIdentity.For("iso_ftr_option_acq_side_v1", request.RequestId),
            contract, billPolicy, unitBasis, totalPerMwUnitPrice, installments, NeutralCalendars, from, to);
        var instrument = IsoTransmissionRightInstrument.CreateOption(
            OperationIdentity.For("iso_ftr_option_instrument_v1", request.RequestId), optSide, acqSide);

        instrument.ValidateTradeTerms(mwQty, acqKind, settleBasis, null);
        var instIdentity = instrument.EconomicIdentity;
        var optSideId = optSide.EconomicIdentity;

        var optionSidePayload = new
        {
            sideKind = "path_congestion_option",
            role = "path_congestion_option",
            coefficient = 1,
            economicVersion = optSideId.Version,
            economicCanonical = optSideId.Canonical,
            terms = new
            {
                sourceNodeId = optSide.SourceNodeId,
                sinkNodeId = optSide.SinkNodeId,
                sinkSettlementPointType = optSide.SinkSettlementPointType,
                touClassCode = optSide.TouClassCode,
                valuationPolicy = IsoFtrWire.Wire(optSide.OptionValuationPolicy),
                optionSettlementPolicy = IsoFtrWire.Wire(optSide.OptionSettlementPolicy),
                volatilityInputMode = optSide.VolatilityInputMode is { } vm ? IsoFtrWire.Wire(vm) : null,
                touGrid = IsoFtrStore.SerializeTouGrid(optSide.TouGrid),
                actualRule = new { anchor = optSide.ActualRule.Anchor, offsetMinutes = optSide.ActualRule.OffsetMinutes, version = optSide.ActualRule.Version },
                periods = optSide.Periods.Select(p => new
                {
                    deliveryFrom = p.DeliveryFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    deliveryTo = p.DeliveryTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    paymentAtUtc = p.PaymentAt.ToString("O", CultureInfo.InvariantCulture),
                    pathCurveCode = p.PathForwardCurve?.Curve.Code,
                    pathContractId = p.PathForwardCurve?.Contract.Id,
                    sinkCurveCode = p.SinkForwardCurve?.Curve.Code,
                    sinkContractId = p.SinkForwardCurve?.Contract.Id,
                    sourceCurveCode = p.SourceForwardCurve?.Curve.Code,
                    sourceContractId = p.SourceForwardCurve?.Contract.Id,
                    pathSpreadNormalVol = p.PathSpreadNormalVol?.ToString(),
                    sinkNormalVol = p.SinkNormalVol?.ToString(),
                    sourceNormalVol = p.SourceNormalVol?.ToString(),
                    nodalCorrelation = p.NodalCorrelation?.ToString(),
                }).ToArray(),
            },
        };

        var payload = new
        {
            commandEnvelope = BuildBookOptionEnvelope(request),
            tradeId = request.TradeId,
            bookId = request.BookId,
            definitionRevisionId = defRevId,
            isoReferenceCatalogId = refCat,
            isoReferenceRevisionId = refRev,
            isoMarketCode = isoCode,
            isoAccountId = request.IsoAccountId,
            sourceNodeId = request.SourceNodeId,
            sinkNodeId = request.SinkNodeId,
            touClassId = request.TouClassId,
            touClassCode,
            deliveryFrom = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            deliveryTo = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            valuationPolicy = IsoFtrWire.Wire(valPolicy),
            optionSettlementPolicy = IsoFtrWire.Wire(settlePolicy),
            volatilityInputMode = volMode is { } v ? IsoFtrWire.Wire(v) : null,
            billingSchedulePolicy = IsoFtrWire.Wire(billPolicy),
            priceUnitBasis = IsoAuctionMarkNormalizer.Wire(unitBasis),
            acquisitionPrice = acqPrice.ToString(),
            totalPerMwPrice = totalPerMwUnitPrice.Value.ToString(),
            currencyCode = contract.Currency.Code,
            mwQuantity = mwQty.ToString(),
            acquisitionKind = IsoFtrWire.Wire(acqKind),
            entitlementSettlementBasis = settleBasis is null ? null : IsoFtrWire.Wire(settleBasis.Value),
            auctionId = request.AuctionId,
            externalAwardId = IsoFtrStore.NullIfBlank(request.ExternalAwardId),
            tradeDate = tradeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            legalEntityId = request.LegalEntityId,
            legalEntityRevision = request.LegalEntityRevision,
            counterpartyId = request.CounterpartyId,
            counterpartyRevision = request.CounterpartyRevision,
            memo = IsoFtrStore.NullIfBlank(request.Memo),
            instrumentEconomicVersion = instIdentity.Version,
            instrumentEconomicCanonical = instIdentity.Canonical,
            instrumentTerms = new
            {
                rightKind = "option",
                touClassCode,
                valuationPolicy = IsoFtrWire.Wire(valPolicy),
                optionSettlementPolicy = IsoFtrWire.Wire(settlePolicy),
                volatilityInputMode = volMode is { } vm2 ? IsoFtrWire.Wire(vm2) : null,
                billingSchedulePolicy = IsoFtrWire.Wire(billPolicy),
                priceUnitBasis = IsoAuctionMarkNormalizer.Wire(unitBasis),
            },
            sides = new object[] { optionSidePayload, IsoFtrStore.BuildAcqSidePayload(acqSide) },
        };

        await using var cmd = new NpgsqlCommand("SELECT security.iso_ftr_book_option($1,$2,$3::jsonb,$4)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(request.RequestId);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(payload, Json));
        cmd.Parameters.AddWithValue(executedAt.ToUniversalTime());
        return IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<object> ReadOptionTradeDetail(NpgsqlConnection connection, InputFrame? frame, Guid tradeId, CancellationToken ct)
    {
        var positions = await IsoFtrOptionPositions.Read(connection, database.Manifest, [], [], ct, trade: tradeId);
        if (positions.IsEmpty)
            throw new MarketDataException("iso_ftr_trade_missing", "The requested ISO FTR/CRR option trade was not found.");
        var pos = positions[0];
        object? valuation = null;
        string? valuationError = null;
        if (frame is not null)
        {
            try
            {
                var details = await IsoFtrSlice3Portfolio.EvaluateOptionDetails(connection, database, frame, [pos], ct);
                var s = details[(pos.Trade, pos.Binding)];
                valuation = new
                {
                    targetAllocationPv = s.TargetAllocationPv.ToExactString(),
                    acquisitionCostPv = s.AcquisitionCostPv.ToExactString(),
                    netPresentValue = s.NetPresentValue.ToExactString(),
                    deratingAdjustment = s.DeratingAdjustment.ToExactString(),
                    settledHours = s.SettledHours,
                    unsettledHours = s.UnsettledHours,
                    totalHours = s.TotalHours,
                };
            }
            catch (MarketDataException ex)
            {
                valuationError = ex.Message;
            }
        }
        return new
        {
            head = pos.Head,
            book = pos.Book,
            instrument = pos.Instrument,
            members = pos.Members,
            account = pos.Account,
            valuation,
            valuationError,
        };
    }

    public async Task<JsonElement> RecordBillingDeterminants(
        NpgsqlConnection connection,
        RecordIsoBillingDeterminantsRequest request,
        CancellationToken ct)
    {
        IsoFtrStore.RequireGuid(request.RequestId, "iso_ftr_input", "Supply a valid requestId.");
        var isoCode = request.IsoMarketCode?.Trim() ?? "";
        var detKind = request.DeterminantKind?.Trim() ?? "";
        if (isoCode != "ercot" || detKind != "ercot_rn_ptp_option_derating_v1")
            throw new MarketDataException("ercot_rn_option_determinants",
                "ERCOT §7.9.1.2 billing determinants require isoMarketCode='ercot' and determinantKind='ercot_rn_ptp_option_derating_v1'.");
        if (request.Rows is null || request.Rows.Length is < 1 or > 5000)
            throw new MarketDataException("iso_ftr_input", "Supply 1 to 5,000 certified billing determinant rows.");
        if (string.IsNullOrWhiteSpace(request.DocumentSha256) || request.DocumentSha256.Trim().Length != 64)
            throw new MarketDataException("iso_ftr_input", "Supply a 64-character lowercase hex documentSha256.");

        var ftrStore = new IsoFtrStore(database);
        var (refCat, refRev) = ftrStore.ResolveWriteReference(request.IsoReferenceCatalogId, request.IsoReferenceRevisionId);
        var topoStore = new IsoTopologyStore(database);
        var (contract, _, _) = await topoStore.LoadContractAndCalendar(connection, refCat, refRev, isoCode, null, null, ct);

        var rows = request.Rows.Select(r =>
        {
            var start = IsoFtrStore.ParseUtcInstant(r.HourStartUtc, "ercot_rn_option_determinants");
            var end = IsoFtrStore.ParseUtcInstant(r.HourEndUtc, "ercot_rn_option_determinants");
            if (start.Minute != 0 || start.Second != 0 || start.Millisecond != 0 || start.Microsecond != 0 || end - start != TimeSpan.FromHours(1))
                throw new MarketDataException("ercot_rn_option_determinants", "Each billing determinant must cover an exact whole-hour 1-hour UTC interval.");
            var der = ExactDecimal.Parse(r.DeratingAmountPerMw);
            var hdg = ExactDecimal.Parse(r.HedgeValuePerMw);
            if (der.CompareTo(default) < 0 || hdg.CompareTo(default) < 0)
                throw new MarketDataException("ercot_rn_option_determinants", "Derating amount and hedge value per MW must be non-negative.");
            return new
            {
                sourceNodeId = r.SourceNodeId,
                sinkNodeId = r.SinkNodeId,
                hourStartUtc = start.ToString("O", CultureInfo.InvariantCulture),
                hourEndUtc = end.ToString("O", CultureInfo.InvariantCulture),
                deratingAmountPerMw = der.ToString(),
                hedgeValuePerMw = hdg.ToString(),
                revisionNumber = r.RevisionNumber,
            };
        }).ToArray();

        await using var cmd = new NpgsqlCommand("SELECT security.iso_ftr_record_billing_determinants($1,$2,$3::jsonb)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(request.RequestId);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(new
        {
            isoReferenceCatalogId = refCat,
            isoReferenceRevisionId = refRev,
            isoMarketCode = isoCode,
            determinantKind = detKind,
            provenanceKind = request.ProvenanceKind?.Trim() ?? "",
            documentSha256 = request.DocumentSha256.Trim().ToLowerInvariant(),
            currencyCode = contract.Currency.Code,
            rows,
        }, Json));
        return IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> ReadBillingDeterminants(NpgsqlConnection connection, string? isoMarketCode, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT security.iso_ftr_read_billing_determinants($1,$2)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue((object?)IsoFtrStore.NullIfBlank(isoMarketCode) ?? DBNull.Value);
        return IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> AllocateArr(
        NpgsqlConnection connection,
        AllocateIsoArrRequest request,
        DateTimeOffset executedAt,
        CancellationToken ct)
    {
        IsoFtrStore.RequireGuid(request.RequestId, "iso_ftr_input", "Supply a valid requestId.");
        IsoFtrStore.RequireGuid(request.BookId, "iso_ftr_input", "Supply a valid bookId.");
        IsoFtrStore.RequireGuid(request.IsoAccountId, "iso_ftr_input", "Supply a valid isoAccountId.");
        IsoFtrStore.RequireGuid(request.SourceNodeId, "iso_ftr_path", "Supply a valid sourceNodeId.");
        IsoFtrStore.RequireGuid(request.SinkNodeId, "iso_ftr_path", "Supply a valid sinkNodeId.");
        IsoFtrStore.RequireGuid(request.TouClassId, "iso_ftr_input", "Supply a valid touClassId.");
        IsoFtrStore.RequireGuid(request.LinkedAuctionId, "iso_ftr_auction_missing", "Supply an explicit linkedAuctionId.");
        if (request.DefinitionRevisionId is not { } defRevId || defRevId == Guid.Empty)
            throw new MarketDataException("iso_ftr_definition_missing", "Supply an explicit sealed market-data definition revision.");

        var ftrStore = new IsoFtrStore(database);
        var (refCat, refRev) = ftrStore.ResolveWriteReference(request.IsoReferenceCatalogId, request.IsoReferenceRevisionId);
        var from = IsoFtrStore.ParseDate(request.DeliveryFrom, "iso_ftr_period");
        var to = IsoFtrStore.ParseDate(request.DeliveryTo, "iso_ftr_period");
        var tradeDate = IsoFtrStore.ParseDate(request.TradeDate, "iso_ftr_input");
        var isoCode = request.IsoMarketCode?.Trim().ToLowerInvariant() ?? "";
        var stageCode = request.StageCode?.Trim() ?? "";
        var allocMw = ExactDecimal.Parse(request.AllocatedMw);
        if (allocMw.CompareTo(default) <= 0)
            throw new MarketDataException("iso_arr_quantity", "ARR allocation MW must be strictly positive.");

        if (request.PaymentLagDays is not { } lagDays || lagDays is < 0 or > 90)
            throw new MarketDataException("iso_ftr_acquisition", "Supply an explicit settlement payment lag in days (0–90).");

        var topoStore = new IsoTopologyStore(database);
        var (contract, clock, holidays) = await topoStore.LoadContractAndCalendar(connection, refCat, refRev, isoCode, from, to, ct);
        var (touClassCode, touMask) = await ftrStore.LoadTouClassMask(connection, refCat, refRev, isoCode, request.TouClassId, contract.DaSettlementMinutes, ct);
        var touGrid = IsoFtrTouGridTerm.From(clock, touMask, holidays);

        var payAt = new DateTimeOffset(to.AddDays(lagDays).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        ImmutableArray<IsoArrPeriodTerm> periods = [new IsoArrPeriodTerm(from, to, payAt)];
        var side = new IsoArrSide(
            OperationIdentity.For("iso_arr_side_v1", request.RequestId),
            contract, request.SourceNodeId, request.SinkNodeId, touClassCode, touGrid, clock,
            stageCode, request.LinkedAuctionId, periods, NeutralCalendars);
        var inst = new IsoArrInstrument(OperationIdentity.For("iso_arr_instrument_v1", request.RequestId), side);

        var sideId = side.EconomicIdentity;
        var instId = inst.EconomicIdentity;

        var payload = new
        {
            commandEnvelope = BuildAllocateArrEnvelope(request),
            tradeId = request.TradeId,
            bookId = request.BookId,
            definitionRevisionId = defRevId,
            isoReferenceCatalogId = refCat,
            isoReferenceRevisionId = refRev,
            isoMarketCode = isoCode,
            isoAccountId = request.IsoAccountId,
            sourceNodeId = request.SourceNodeId,
            sinkNodeId = request.SinkNodeId,
            touClassId = request.TouClassId,
            touClassCode,
            stageCode,
            linkedAuctionId = request.LinkedAuctionId,
            deliveryFrom = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            deliveryTo = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            currencyCode = contract.Currency.Code,
            allocatedMw = allocMw.ToString(),
            externalAllocationId = IsoFtrStore.NullIfBlank(request.ExternalAllocationId),
            tradeDate = tradeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            legalEntityId = request.LegalEntityId,
            legalEntityRevision = request.LegalEntityRevision,
            counterpartyId = request.CounterpartyId,
            counterpartyRevision = request.CounterpartyRevision,
            memo = IsoFtrStore.NullIfBlank(request.Memo),
            sideEconomicVersion = sideId.Version,
            sideEconomicCanonical = sideId.Canonical,
            sideTerms = new
            {
                touGrid = IsoFtrStore.SerializeTouGrid(touGrid),
                periods = periods.Select(p => new
                {
                    deliveryFrom = p.DeliveryFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    deliveryTo = p.DeliveryTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    paymentAtUtc = p.PaymentAt.ToString("O", CultureInfo.InvariantCulture),
                }).ToArray(),
            },
            instrumentEconomicVersion = instId.Version,
            instrumentEconomicCanonical = instId.Canonical,
            instrumentTerms = new { stageCode, touClassCode, linkedAuctionId = request.LinkedAuctionId },
        };

        await using var cmd = new NpgsqlCommand("SELECT security.iso_arr_allocate($1,$2,$3::jsonb,$4)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(request.RequestId);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(payload, Json));
        cmd.Parameters.AddWithValue(executedAt.ToUniversalTime());
        return IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<object> ReadArrs(
        NpgsqlConnection connection,
        InputFrame? frame,
        string? isoMarketCode,
        CancellationToken ct,
        Guid? tradeId = null)
    {
        var all = await IsoArrPositions.Read(connection, database.Manifest, [], [], ct, trade: tradeId);
        var filtered = string.IsNullOrWhiteSpace(isoMarketCode)
            ? all
            : [..all.Where(a => string.Equals(a.IsoMarketCode, isoMarketCode.Trim(), StringComparison.Ordinal))];

        var vals = new Dictionary<(Guid, Guid), IsoArrValuationSummary>();
        var errors = new Dictionary<(Guid, Guid), string>();
        if (frame is not null && !filtered.IsEmpty)
        {
            try
            {
                var batch = await IsoFtrSlice3Portfolio.EvaluateArrDetails(connection, database, frame, filtered, ct);
                foreach (var kv in batch) vals[kv.Key] = kv.Value;
            }
            catch (MarketDataException)
            {
                foreach (var p in filtered)
                {
                    try
                    {
                        var d = await IsoFtrSlice3Portfolio.EvaluateArrDetails(connection, database, frame, [p], ct);
                        vals[(p.Trade, p.Binding)] = d[(p.Trade, p.Binding)];
                    }
                    catch (MarketDataException ex)
                    {
                        errors[(p.Trade, p.Binding)] = ex.Message;
                    }
                }
            }
        }

        return new
        {
            allocations = filtered.Select(p => new
            {
                arrTradeId = p.Trade,
                tradeReference = TradingReference.Trade(p.Head),
                instrumentReference = TradingReference.Instrument(p.Head),
                bookId = p.Book.Id("id"),
                bookName = p.Book.Text("name"),
                isoMarketCode = p.IsoMarketCode,
                isoMarketName = p.IsoMarketName,
                isoAccountId = p.Account.Id("id"),
                externalAccountId = p.Account.Text("external_account_id"),
                sourceNodeId = p.Instrument.Id("source_node_id"),
                sourceNodeCode = p.SourceNodeCode,
                sinkNodeId = p.Instrument.Id("sink_node_id"),
                sinkNodeCode = p.SinkNodeCode,
                touClassId = p.Instrument.Id("tou_class_id"),
                touClassCode = p.TouClassCode,
                touClassDisplayName = p.TouClassDisplayName,
                stageCode = p.StageCode,
                linkedAuctionId = p.LinkedAuctionId,
                linkedAuctionCode = p.LinkedAuctionCode,
                deliveryFrom = p.From,
                deliveryTo = p.To,
                currencyCode = p.Currency.Code,
                allocatedMw = p.AllocatedMw.ToString(),
                convertedMw = p.ConvertedMw.ToString(),
                remainingCashArrMw = p.RemainingCashArrMw.ToString(),
                presentValue = vals.TryGetValue((p.Trade, p.Binding), out var v) ? v.NetPresentValue.ToExactString() : null,
                eligibleHours = vals.TryGetValue((p.Trade, p.Binding), out var v2) ? v2.EligibleHours : (int?)null,
                valuationError = errors.GetValueOrDefault((p.Trade, p.Binding)),
                conversions = p.Conversions,
            }).ToArray(),
        };
    }

    public async Task<JsonElement> ConvertArrToFtr(
        NpgsqlConnection connection,
        ConvertIsoArrToFtrRequest request,
        DateTimeOffset executedAt,
        CancellationToken ct)
    {
        IsoFtrStore.RequireGuid(request.RequestId, "iso_ftr_input", "Supply a valid requestId.");
        IsoFtrStore.RequireGuid(request.ArrTradeId, "iso_arr_missing", "Supply a valid arrTradeId.");
        if (string.IsNullOrWhiteSpace(request.ActualRuleVersion))
            throw new MarketDataException("iso_ftr_actual_rule", "Supply an explicit interval actual release rule.");
        var convertMw = ExactDecimal.Parse(request.ConvertMw);

        var arrs = await IsoArrPositions.Read(connection, database.Manifest, [], [], ct, trade: request.ArrTradeId);
        if (arrs.IsEmpty)
            throw new MarketDataException("iso_arr_missing", "The selected ARR allocation was not found.");
        var arr = arrs[0];

        // Domain conservation validation before touching SQL
        IsoArrConversion.ValidateAndPlan(arr.Trade, arr.AllocatedMw, arr.ConvertedMw, convertMw);

        var ftrReq = new BookIsoFtrObligationRequest(
            RequestId: OperationIdentity.For("iso_arr_convert_ftr_child_v1", request.RequestId),
            SnapshotId: request.SnapshotId,
            TradeId: null,
            BookId: arr.Book.Id("id"),
            DefinitionRevisionId: arr.Definition,
            IsoReferenceCatalogId: arr.Reference.CatalogId,
            IsoReferenceRevisionId: arr.Reference.RevisionId,
            IsoMarketCode: arr.IsoMarketCode,
            IsoAccountId: arr.Account.Id("id"),
            SourceNodeId: arr.Instrument.Id("source_node_id"),
            SinkNodeId: arr.Instrument.Id("sink_node_id"),
            TouClassId: arr.Instrument.Id("tou_class_id"),
            DeliveryFrom: arr.From,
            DeliveryTo: arr.To,
            ValuationPolicy: request.ValuationPolicy,
            ActualRuleVersion: request.ActualRuleVersion.Trim(),
            BillingSchedulePolicy: request.BillingSchedulePolicy,
            PriceUnitBasis: request.PriceUnitBasis,
            AcquisitionPrice: "0",
            MwQuantity: convertMw.ToString(),
            AcquisitionKind: "arr_self_schedule_zero_cost",
            EntitlementSettlementBasis: null,
            PinnedEntitlementTradeId: null,
            AuctionId: arr.LinkedAuctionId,
            ExternalAwardId: $"ARR-CONV-{TradingReference.Trade(arr.Head)}",
            TradeDate: request.TradeDate,
            LegalEntityId: request.LegalEntityId,
            LegalEntityRevision: request.LegalEntityRevision,
            CounterpartyId: request.CounterpartyId,
            CounterpartyRevision: request.CounterpartyRevision,
            UpfrontPaymentAtUtc: request.UpfrontPaymentAtUtc,
            PaymentLagDays: request.PaymentLagDays,
            Periods: request.Periods,
            Memo: request.Memo ?? $"ARR self-schedule conversion from {TradingReference.Trade(arr.Head)}");

        var ftrStore = new IsoFtrStore(database);
        var ftrBookingPayload = await ftrStore.BuildObligationBookingPayload(connection, ftrReq, ct);

        var payload = new
        {
            commandEnvelope = BuildConvertArrEnvelope(request),
            arrTradeId = request.ArrTradeId,
            convertMw = convertMw.ToString(),
            memo = IsoFtrStore.NullIfBlank(request.Memo),
            ftrBookingPayload,
        };

        await using var cmd = new NpgsqlCommand("SELECT security.iso_arr_convert_to_ftr($1,$2,$3::jsonb,$4)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(request.RequestId);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(payload, Json));
        cmd.Parameters.AddWithValue(executedAt.ToUniversalTime());
        return IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> SaveBidPortfolio(
        NpgsqlConnection connection,
        SaveIsoAuctionBidPortfolioRequest request,
        CancellationToken ct)
    {
        IsoFtrStore.RequireGuid(request.RequestId, "iso_ftr_input", "Supply a valid requestId.");
        IsoFtrStore.RequireGuid(request.IsoAccountId, "iso_ftr_input", "Supply a valid isoAccountId.");
        IsoFtrStore.RequireGuid(request.BookId, "iso_ftr_input", "Supply a valid bookId.");
        IsoFtrStore.RequireGuid(request.AuctionId, "iso_ftr_input", "Supply a valid auctionId.");
        if (request.Bids is null || request.Bids.Length is < 1 or > 500)
            throw new MarketDataException("iso_ftr_input", "Supply 1 to 500 bid blocks.");

        var isoCode = request.IsoMarketCode?.Trim().ToLowerInvariant() ?? "";
        var ftrStore = new IsoFtrStore(database);
        var (refCat, refRev) = ftrStore.ResolveWriteReference(request.IsoReferenceCatalogId, request.IsoReferenceRevisionId);
        var topoStore = new IsoTopologyStore(database);
        var (contract, _, _) = await topoStore.LoadContractAndCalendar(connection, refCat, refRev, isoCode, null, null, ct);

        var bids = new List<object>(request.Bids.Length);
        foreach (var b in request.Bids)
        {
            var rk = IsoFtrWire.ParseRightKind(b.RightKind);
            if (rk == IsoFtrRightKind.Option && !contract.FtrSupportsOptions)
                throw new MarketDataException("iso_ftr_options_unsupported",
                    $"ISO market '{contract.Name}' does not support FTR or CRR option bids.");
            var uBasis = IsoAuctionMarkNormalizer.ParsePriceUnitBasis(b.PriceUnitBasis);
            var (touCode, _) = await ftrStore.LoadTouClassMask(connection, refCat, refRev, isoCode, b.TouClassId, contract.DaSettlementMinutes, ct);
            var mw = ExactDecimal.Parse(b.BidMw);
            var px = ExactDecimal.Parse(b.BidPricePerMw);
            var estCr = ExactDecimal.Parse(b.EstimatedCreditRequired);
            if (mw.CompareTo(default) <= 0 || estCr.CompareTo(default) < 0)
                throw new MarketDataException("iso_ftr_input", "Bid MW must be positive and estimated credit non-negative.");
            bids.Add(new
            {
                bidCode = b.BidCode?.Trim() ?? "",
                sourceNodeId = b.SourceNodeId,
                sinkNodeId = b.SinkNodeId,
                touClassId = b.TouClassId,
                touClassCode = touCode,
                rightKind = IsoFtrWire.Wire(rk),
                bidMw = mw.ToString(),
                bidPricePerMw = px.ToString(),
                priceUnitBasis = IsoAuctionMarkNormalizer.Wire(uBasis),
                estimatedCreditRequired = estCr.ToString(),
            });
        }

        ExactDecimal? credLimit = string.IsNullOrWhiteSpace(request.CreditLimit) ? null : ExactDecimal.Parse(request.CreditLimit);
        await using var cmd = new NpgsqlCommand("SELECT security.iso_ftr_save_bid_portfolio($1,$2,$3::jsonb)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(request.RequestId);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(new
        {
            isoReferenceCatalogId = refCat,
            isoReferenceRevisionId = refRev,
            isoMarketCode = isoCode,
            isoAccountId = request.IsoAccountId,
            bookId = request.BookId,
            auctionId = request.AuctionId,
            portfolioCode = request.PortfolioCode?.Trim() ?? "",
            revisionNumber = request.RevisionNumber,
            creditLimit = credLimit?.ToString(),
            currencyCode = contract.Currency.Code,
            memo = IsoFtrStore.NullIfBlank(request.Memo),
            bids,
        }, Json));
        return IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<object> ReadBidPortfoliosWithReconciliation(
        NpgsqlConnection connection,
        string? isoMarketCode,
        Guid? auctionId,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT security.iso_ftr_read_bid_portfolios($1,$2,$3)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue((object?)IsoFtrStore.NullIfBlank(isoMarketCode) ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)auctionId ?? DBNull.Value);
        var bidDoc = IsoFtrStore.ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);

        var awardsDoc = await new IsoFtrStore(database).ReadAwardBatches(connection, isoMarketCode, auctionId, ct);
        var awardsByAcctAuction = new Dictionary<(Guid AccountId, Guid AuctionId), List<IsoAwardReconciliationRowInput>>();
        var awardNodeCodeById = new Dictionary<Guid, string>();
        var awardTouDisplayByCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var aw in awardsDoc.GetProperty("rows").EnumerateArray())
        {
            var key = (aw.Id("isoAccountId"), aw.Id("auctionId"));
            if (!awardsByAcctAuction.TryGetValue(key, out var list))
            {
                list = [];
                awardsByAcctAuction[key] = list;
            }
            var srcId = aw.Id("sourceNodeId");
            var sinkId = aw.Id("sinkNodeId");
            if (aw.OptionalText("sourceNodeCode") is { } snc) awardNodeCodeById[srcId] = snc;
            if (aw.OptionalText("sinkNodeCode") is { } knc) awardNodeCodeById[sinkId] = knc;
            if (aw.OptionalText("touClassDisplayName") is { } tdn) awardTouDisplayByCode[aw.Text("touClassCode")] = tdn;
            list.Add(new IsoAwardReconciliationRowInput(
                aw.Id("id"),
                aw.Text("externalAwardId"),
                srcId,
                sinkId,
                aw.Text("touClassCode"),
                IsoFtrRightKind.Obligation,
                ExactDecimal.Parse(aw.Text("mwQuantity")),
                ExactDecimal.Parse(aw.Text("clearingPrice")),
                IsoAuctionMarkNormalizer.ParsePriceUnitBasis(aw.Text("priceUnitBasis"))));
        }

        var portfolios = new List<object>();
        foreach (var p in bidDoc.GetProperty("portfolios").EnumerateArray())
        {
            var pid = p.Id("id");
            var acctId = p.Id("isoAccountId");
            var auctId = p.Id("auctionId");
            ExactDecimal? creditLimit = p.OptionalText("creditLimit") is { } cl ? ExactDecimal.Parse(cl) : null;

            var bidInputs = ImmutableArray.CreateBuilder<OpenEtrm.MarketData.Iso.Ftr.IsoAuctionBidBlockInput>();
            var nodeCodeById = new Dictionary<Guid, string>(awardNodeCodeById);
            var touDisplayByCode = new Dictionary<string, string>(awardTouDisplayByCode, StringComparer.OrdinalIgnoreCase);
            foreach (var b in p.GetProperty("bids").EnumerateArray())
            {
                var srcId = b.Id("sourceNodeId");
                var sinkId = b.Id("sinkNodeId");
                nodeCodeById[srcId] = b.Text("sourceNodeCode");
                nodeCodeById[sinkId] = b.Text("sinkNodeCode");
                var tCode = b.Text("touClassCode");
                if (b.OptionalText("touClassDisplayName") is { } td) touDisplayByCode[tCode] = td;
                bidInputs.Add(new OpenEtrm.MarketData.Iso.Ftr.IsoAuctionBidBlockInput(
                    b.Id("id"),
                    b.Text("bidCode"),
                    srcId,
                    sinkId,
                    tCode,
                    IsoFtrWire.ParseRightKind(b.Text("rightKind")),
                    ExactDecimal.Parse(b.Text("bidMw")),
                    ExactDecimal.Parse(b.Text("bidPricePerMw")),
                    IsoAuctionMarkNormalizer.ParsePriceUnitBasis(b.Text("priceUnitBasis")),
                    ExactDecimal.Parse(b.Text("estimatedCreditRequired"))));
            }

            var matchingAwards = awardsByAcctAuction.TryGetValue((acctId, auctId), out var awList)
                ? [..awList]
                : ImmutableArray<IsoAwardReconciliationRowInput>.Empty;

            var rec = IsoAuctionBidReconciler.Reconcile(pid, auctId, bidInputs.ToImmutable(), matchingAwards, creditLimit);

            portfolios.Add(new
            {
                id = pid,
                isoMarketCode = p.Text("isoMarketCode"),
                isoAccountId = acctId,
                externalAccountId = p.Text("externalAccountId"),
                accountDisplayName = p.Text("accountDisplayName"),
                bookId = p.Id("bookId"),
                bookName = p.Text("bookName"),
                auctionId = auctId,
                auctionCode = p.Text("auctionCode"),
                roundNumber = p.GetProperty("roundNumber").GetInt32(),
                portfolioCode = p.Text("portfolioCode"),
                revisionNumber = p.GetProperty("revisionNumber").GetInt32(),
                creditLimit = creditLimit?.ToString(),
                currencyCode = p.Text("currencyCode"),
                memo = p.OptionalText("memo"),
                bids = p.GetProperty("bids"),
                reconciliation = new
                {
                    totalBidMw = rec.TotalBidMw.ToString(),
                    totalClearedMw = rec.TotalClearedMw.ToString(),
                    totalRejectedMw = rec.TotalRejectedMw.ToString(),
                    totalUnmatchedAwardMw = rec.TotalUnmatchedAwardMw.ToString(),
                    totalEstimatedCredit = rec.TotalEstimatedCreditRequired.ToString(),
                    creditHeadroom = rec.CreditHeadroom?.ToString(),
                    fullClearedCount = rec.FullClearedCount,
                    partialClearedCount = rec.PartialClearedCount,
                    rejectedCount = rec.RejectedCount,
                    unmatchedAwardCount = rec.UnmatchedAwardCount,
                    lines = rec.Lines.Select(l => new
                    {
                        bidId = l.BidId,
                        bidCode = l.ExternalBidRef,
                        matchedAwardRowId = l.MatchedAwardRowId,
                        externalAwardId = l.ExternalAwardId,
                        sourceNodeCode = nodeCodeById.GetValueOrDefault(l.SourceNodeId, l.SourceNodeId.ToString()),
                        sinkNodeCode = nodeCodeById.GetValueOrDefault(l.SinkNodeId, l.SinkNodeId.ToString()),
                        touClassCode = l.TouClassCode,
                        touClassDisplayName = touDisplayByCode.GetValueOrDefault(l.TouClassCode, l.TouClassCode),
                        rightKind = IsoFtrWire.Wire(l.RightKind),
                        status = l.Status.ToString(),
                        bidMw = l.BidMw.ToString(),
                        clearedMw = l.ClearedMw.ToString(),
                        rejectedMw = l.RejectedMw.ToString(),
                        bidPricePerMw = l.BidPricePerMw?.ToString(),
                        clearingPricePerMw = l.ClearingPricePerMw?.ToString(),
                        clearingMarginPerMw = l.ClearingMarginPerMw?.ToString(),
                    }).ToArray(),
                },
            });
        }

        return new { portfolios };
    }

    public async Task<MarginEvaluateResponse> EvaluateIsoFtrCredit(
        NpgsqlConnection connection,
        InputFrame frame,
        ScheduleContext exactContext,
        EvaluateIsoFtrCreditRequest request,
        CancellationToken ct)
    {
        var methodId = request.Methodology?.Trim() ?? "";
        var isPjm = methodId is "IsoPjmFtrCredit" or PjmFtrCreditMethodology.Id;
        var isErcot = methodId is "IsoErcotCrrCredit" or ErcotCrrCreditMethodology.Id;
        if (!isPjm && !isErcot)
            throw new MarketDataException("margin_policy_unsupported", $"Unsupported ISO credit methodology '{request.Methodology}'.");

        var targetIso = string.IsNullOrWhiteSpace(request.IsoMarketCode)
            ? (isPjm ? "pjm" : "ercot")
            : request.IsoMarketCode.Trim().ToLowerInvariant();
        if (isPjm && targetIso != "pjm")
            throw new MarketDataException("iso_credit_parameters", "PJM FTR Credit (pjm_ftr_credit_v1) requires isoMarketCode='pjm'.");
        if (isErcot && targetIso != "ercot")
            throw new MarketDataException("iso_credit_parameters", "ERCOT CRR Credit (ercot_crr_credit_v1) requires isoMarketCode='ercot'.");

        var paramSetVersion = string.IsNullOrWhiteSpace(request.ParameterSetVersion)
            ? throw new MarketDataException("iso_credit_parameters", "Supply an explicit pinned tariff parameterSetVersion.")
            : request.ParameterSetVersion.Trim();
        ExactDecimal? postedCollateral = string.IsNullOrWhiteSpace(request.PostedCreditLimit)
            ? null
            : ExactDecimal.Parse(request.PostedCreditLimit);

        var books = request.BookIds ?? [];
        var portfolios = request.PortfolioIds ?? [];
        var obligations = await IsoFtrPositions.Read(connection, database.Manifest, books, portfolios, ct);
        var options = await IsoFtrOptionPositions.Read(connection, database.Manifest, books, portfolios, ct);

        var creditInputs = ImmutableArray.CreateBuilder<IsoFtrCreditPositionInput>();
        var excluded = ImmutableArray.CreateBuilder<MarginExcludedPositionView>();
        var contracts = ImmutableArray.CreateBuilder<MarginContractAttributionView>();
        ReferenceKey? currencyKey = null;
        string currencyDisplay = "";
        var zero = ExactDecimal.Parse("0");
        var totalBasePv = zero;
        var totalUnpaidAcq = zero;

        var scopedObligations = ImmutableArray.CreateBuilder<IsoFtrPosition>();
        foreach (var ob in obligations)
        {
            if (request.IsoAccountId is { } aid && ob.Account.Id("id") != aid) continue;
            if (!string.Equals(ob.IsoMarketCode, targetIso, StringComparison.OrdinalIgnoreCase))
            {
                excluded.Add(new(ob.Trade, ob.Binding, TradingReference.Trade(ob.Head), ob.Book.Text("name"),
                    ob.IsoMarketName, "FTR Obligation", $"{ob.SourceNodeCode} → {ob.SinkNodeCode}", ob.MarketKey,
                    ob.MwQuantity.ToString(), $"Position belongs to {ob.IsoMarketName}, outside {targetIso.ToUpperInvariant()} credit scope."));
                continue;
            }
            scopedObligations.Add(ob);
        }

        var obDetails = new Dictionary<(Guid, Guid), IsoFtrPositionValuationSummary>();
        var obErrors = new Dictionary<(Guid, Guid), string>();
        var scopedObArr = scopedObligations.ToImmutable();
        if (!scopedObArr.IsEmpty)
        {
            try
            {
                foreach (var kv in await IsoFtrPortfolio.EvaluateDetails(connection, database, frame, scopedObArr, ct))
                    obDetails[kv.Key] = kv.Value;
            }
            catch (MarketDataException)
            {
                foreach (var ob in scopedObArr)
                {
                    try
                    {
                        var d = await IsoFtrPortfolio.EvaluateDetails(connection, database, frame, [ob], ct);
                        obDetails[(ob.Trade, ob.Binding)] = d[(ob.Trade, ob.Binding)];
                    }
                    catch (MarketDataException ex) when (CreditExcludable(ex))
                    {
                        obErrors[(ob.Trade, ob.Binding)] = ex.Message;
                    }
                }
            }
        }

        foreach (var ob in scopedObArr)
        {
            if (obErrors.TryGetValue((ob.Trade, ob.Binding), out var err) || !obDetails.TryGetValue((ob.Trade, ob.Binding), out var detail))
            {
                excluded.Add(new(ob.Trade, ob.Binding, TradingReference.Trade(ob.Head), ob.Book.Text("name"),
                    ob.IsoMarketName, "FTR Obligation", $"{ob.SourceNodeCode} → {ob.SinkNodeCode}", ob.MarketKey,
                    ob.MwQuantity.ToString(), err ?? "Valuation unavailable for this FTR obligation."));
                continue;
            }
            var (effMarkPerMwh, targetPvAmt, unpaidAcq, grossNotional) = ExtractCreditInputs(
                ob.MwQuantity, detail.TotalHours, detail.UnsettledHours, detail.TargetAllocationPv, detail.AcquisitionCostPv);
            totalBasePv += targetPvAmt;
            totalUnpaidAcq += unpaidAcq;

            currencyKey ??= ob.Currency;
            currencyDisplay = ob.Instrument.Text("currency");
            creditInputs.Add(new IsoFtrCreditPositionInput(
                ob.Trade, TradingReference.Trade(ob.Head), ob.IsoMarketCode, ob.Account.Id("id"),
                ob.Account.Text("external_account_id"), IsoFtrRightKind.Obligation,
                ob.Instrument.Id("source_node_id"), ob.Instrument.Id("sink_node_id"), ob.TouClassCode,
                ob.MwQuantity, detail.UnsettledHours, effMarkPerMwh, effMarkPerMwh, unpaidAcq, ob.Currency));

            contracts.Add(new(
                $"{ob.IsoMarketCode}:obligation:{ob.SourceNodeCode}->{ob.SinkNodeCode}:{ob.TouClassCode}:{TradingReference.Trade(ob.Head)}",
                ob.IsoMarketName, "FTR Obligation", $"{ob.SourceNodeCode} → {ob.SinkNodeCode} ({ob.TouClassDisplayName})",
                "Power", ob.MarketKey, $"{ob.From} .. {ob.To}", ob.Currency.Code, currencyDisplay,
                ob.Book.Text("name"),
                ob.MwQuantity.CompareTo(zero) > 0 ? ob.MwQuantity.ToString() : "0",
                ob.MwQuantity.CompareTo(zero) < 0 ? (-ob.MwQuantity).ToString() : "0",
                ob.MwQuantity.ToString(), effMarkPerMwh.ToString(), null,
                detail.NetPresentValue.ToExactString(), null, null, "0", null,
                unpaidAcq.ToString(), grossNotional.ToString(), 1));
        }

        var scopedOptions = ImmutableArray.CreateBuilder<IsoFtrOptionPosition>();
        foreach (var opt in options)
        {
            if (request.IsoAccountId is { } aid && opt.Account.Id("id") != aid) continue;
            if (!string.Equals(opt.IsoMarketCode, targetIso, StringComparison.OrdinalIgnoreCase))
            {
                excluded.Add(new(opt.Trade, opt.Binding, TradingReference.Trade(opt.Head), opt.Book.Text("name"),
                    opt.IsoMarketName, "FTR Option", $"{opt.SourceNodeCode} → {opt.SinkNodeCode}", opt.MarketKey,
                    opt.MwQuantity.ToString(), $"Position belongs to {opt.IsoMarketName}, outside {targetIso.ToUpperInvariant()} credit scope."));
                continue;
            }
            scopedOptions.Add(opt);
        }

        var optDetails = new Dictionary<(Guid, Guid), IsoFtrOptionValuationSummary>();
        var optErrors = new Dictionary<(Guid, Guid), string>();
        var scopedOptArr = scopedOptions.ToImmutable();
        if (!scopedOptArr.IsEmpty)
        {
            try
            {
                foreach (var kv in await IsoFtrSlice3Portfolio.EvaluateOptionDetails(connection, database, frame, scopedOptArr, ct))
                    optDetails[kv.Key] = kv.Value;
            }
            catch (MarketDataException)
            {
                foreach (var opt in scopedOptArr)
                {
                    try
                    {
                        var d = await IsoFtrSlice3Portfolio.EvaluateOptionDetails(connection, database, frame, [opt], ct);
                        optDetails[(opt.Trade, opt.Binding)] = d[(opt.Trade, opt.Binding)];
                    }
                    catch (MarketDataException ex) when (CreditExcludable(ex))
                    {
                        optErrors[(opt.Trade, opt.Binding)] = ex.Message;
                    }
                }
            }
        }

        foreach (var opt in scopedOptArr)
        {
            if (optErrors.TryGetValue((opt.Trade, opt.Binding), out var err) || !optDetails.TryGetValue((opt.Trade, opt.Binding), out var detail))
            {
                excluded.Add(new(opt.Trade, opt.Binding, TradingReference.Trade(opt.Head), opt.Book.Text("name"),
                    opt.IsoMarketName, "FTR Option", $"{opt.SourceNodeCode} → {opt.SinkNodeCode}", opt.MarketKey,
                    opt.MwQuantity.ToString(), err ?? "Valuation unavailable for this FTR option."));
                continue;
            }
            var (effMarkPerMwh, targetPvAmt, unpaidAcq, grossNotional) = ExtractCreditInputs(
                opt.MwQuantity, detail.TotalHours, detail.UnsettledHours, detail.TargetAllocationPv, detail.AcquisitionCostPv);
            totalBasePv += targetPvAmt;
            totalUnpaidAcq += unpaidAcq;

            currencyKey ??= opt.Currency;
            currencyDisplay = opt.Instrument.Text("currency");
            creditInputs.Add(new IsoFtrCreditPositionInput(
                opt.Trade, TradingReference.Trade(opt.Head), opt.IsoMarketCode, opt.Account.Id("id"),
                opt.Account.Text("external_account_id"), IsoFtrRightKind.Option,
                opt.Instrument.Id("source_node_id"), opt.Instrument.Id("sink_node_id"), opt.TouClassCode,
                opt.MwQuantity, detail.UnsettledHours, effMarkPerMwh, effMarkPerMwh, unpaidAcq, opt.Currency));

            contracts.Add(new(
                $"{opt.IsoMarketCode}:option:{opt.SourceNodeCode}->{opt.SinkNodeCode}:{opt.TouClassCode}:{TradingReference.Trade(opt.Head)}",
                opt.IsoMarketName, "FTR Option", $"{opt.SourceNodeCode} → {opt.SinkNodeCode} ({opt.TouClassDisplayName})",
                "Power", opt.MarketKey, $"{opt.From} .. {opt.To}", opt.Currency.Code, currencyDisplay,
                opt.Book.Text("name"),
                opt.MwQuantity.CompareTo(zero) > 0 ? opt.MwQuantity.ToString() : "0",
                opt.MwQuantity.CompareTo(zero) < 0 ? (-opt.MwQuantity).ToString() : "0",
                opt.MwQuantity.ToString(), effMarkPerMwh.ToString(), null,
                detail.NetPresentValue.ToExactString(), null, null, "0", null,
                unpaidAcq.ToString(), grossNotional.ToString(), 1));
        }

        var posArray = creditInputs.ToImmutable();
        var refCcy = currencyKey ?? new ReferenceKey(new ReferenceRevision(database.Manifest.ReferenceCatalogId, database.Manifest.ReferenceRevisionId), "usd");

        IsoFtrCreditAssessmentResult creditResult;
        string adapterId;
        string methodFamily;
        string methodVersion;
        string softwareVersion;
        if (isPjm)
        {
            if (string.IsNullOrWhiteSpace(request.MinimumPerMwhFloor) || string.IsNullOrWhiteSpace(request.UndiversifiedAdderPerMwh))
                throw new MarketDataException("iso_credit_parameters",
                    "PJM FTR Credit requires explicit minimumPerMwhFloor and undiversifiedAdderPerMwh parameters (zero silent defaults).");
            var p = new PjmFtrCreditParameters(
                paramSetVersion,
                ExactDecimal.Parse(request.MinimumPerMwhFloor),
                ExactDecimal.Parse(request.UndiversifiedAdderPerMwh),
                postedCollateral);
            var adapter = new PjmFtrCreditMethodology();
            creditResult = adapter.Assess(posArray, p, refCcy);
            adapterId = adapter.Descriptor.AdapterId;
            methodFamily = adapter.MethodFamily.ToString();
            methodVersion = adapter.MethodologyId;
            softwareVersion = PjmFtrCreditMethodology.SoftwareVersion;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.ForwardAuctionExposureMultiplier) ||
                string.IsNullOrWhiteSpace(request.NegativeObligationBufferMultiplier) ||
                string.IsNullOrWhiteSpace(request.MinimumPerMwhFloor))
                throw new MarketDataException("iso_credit_parameters",
                    "ERCOT CRR Credit requires explicit forwardAuctionExposureMultiplier, negativeObligationBufferMultiplier, and minimumPerMwhFloor parameters (zero silent defaults).");
            var p = new ErcotCrrCreditParameters(
                paramSetVersion,
                ExactDecimal.Parse(request.ForwardAuctionExposureMultiplier),
                ExactDecimal.Parse(request.NegativeObligationBufferMultiplier),
                ExactDecimal.Parse(request.MinimumPerMwhFloor),
                postedCollateral);
            var adapter = new ErcotCrrCreditMethodology();
            creditResult = adapter.Assess(posArray, p, refCcy);
            adapterId = adapter.Descriptor.AdapterId;
            methodFamily = adapter.MethodFamily.ToString();
            methodVersion = adapter.MethodologyId;
            softwareVersion = ErcotCrrCreditMethodology.SoftwareVersion;
        }

        var reqByTrade = creditResult.Positions.ToDictionary(x => x.TradeReference, x => x.CreditRequirement.ToString());
        var updatedContracts = contracts.Select(c =>
        {
            var tr = c.ContractKey.Split(':')[^1];
            var req = reqByTrade.GetValueOrDefault(tr, "0");
            return c with { StandaloneIm = req, PortfolioContribution = req };
        }).ToImmutableArray();

        ImmutableArray<MarginCurrencySummaryView> summaries = posArray.IsEmpty
            ? []
            : [new MarginCurrencySummaryView(
                refCcy.Code,
                currencyDisplay,
                creditResult.TotalPortfolioCreditRequirement.ToString(),
                null,
                creditResult.TotalPortfolioCreditRequirement.ToString(),
                "0",
                totalBasePv.ToString(),
                null,
                null,
                totalUnpaidAcq.ToString(),
                isPjm ? "PjmFtrCredit" : "ErcotCrrCredit",
                posArray.Length,
                posArray.Length,
                creditResult.InputSha256,
                creditResult.OutputSha256)];

        var compLines = posArray.IsEmpty
            ? ImmutableArray<MarginComponentLineView>.Empty
            : creditResult.Components.Select(c => new MarginComponentLineView(
                refCcy.Code,
                currencyDisplay,
                c.Component.ToString(),
                c.GroupCode,
                c.Amount.ToExactString(),
                c.Explanation)).ToImmutableArray();

        return new MarginEvaluateResponse(
            isPjm ? "IsoPjmFtrCredit" : "IsoErcotCrrCredit",
            adapterId,
            methodFamily,
            methodVersion,
            softwareVersion,
            creditResult.RuleVersion,
            creditResult.ResultKind.ToString(),
            IsOfficialClearingStatement: false,
            GrossPositionMargined: true,
            ConnectorValidation.FormatUtc(ConnectorValidation.TruncateToMicroseconds(frame.At)),
            ConnectorValidation.FormatUtc(ConnectorValidation.TruncateToMicroseconds(SchedulePreview.ParseAt(exactContext.KnownAt))),
            creditResult.ProvenanceNotice,
            summaries,
            updatedContracts,
            compLines,
            excluded.ToImmutable());
    }

    // Leaving a position out understates the requirement. Two day-ahead sources on its node are a conflict to resolve,
    // not an input that is still missing, so they refuse the whole assessment.
    private static bool CreditExcludable(MarketDataException error) => error.Code != "iso_ftr_da_source_ambiguous";

    private static readonly AmountFormat CreditRateFormat = new(6, CashTieRule.ToEven, false, true);
    private static readonly AmountFormat CreditCashFormat = new(6, CashTieRule.ToEven, false, true);

    private static (ExactDecimal EffectiveRatePerMwh, ExactDecimal TargetPv, ExactDecimal UnpaidAcquisition, ExactDecimal GrossNotional)
        ExtractCreditInputs(
            ExactDecimal mwQuantity,
            int totalHours,
            int unsettledHours,
            ExactMoney targetAllocationPv,
            ExactMoney acquisitionCostPv)
    {
        var zero = ExactDecimal.Parse("0");
        var absMw = mwQuantity.CompareTo(zero) >= 0 ? mwQuantity : zero - mwQuantity;
        var absMwh = absMw * ExactDecimal.Parse(totalHours.ToString(CultureInfo.InvariantCulture));
        var signedUnit = mwQuantity.CompareTo(zero) >= 0 ? ExactDecimal.Parse("1") : ExactDecimal.Parse("-1");
        var effMarkPerMwh = unsettledHours > 0 && totalHours > 0 && absMwh.CompareTo(zero) > 0
            ? targetAllocationPv.Scale(signedUnit).DivideBy(absMwh).ToMoney(CreditRateFormat).Amount
            : zero;
        var targetPvAmt = targetAllocationPv.ToMoney(CreditCashFormat).Amount;
        var unpaidAcq = acquisitionCostPv.ToMoney(CreditCashFormat).Amount;
        var absTargetPv = targetPvAmt.CompareTo(zero) >= 0 ? targetPvAmt : zero - targetPvAmt;
        var absUnpaidAcq = unpaidAcq.CompareTo(zero) >= 0 ? unpaidAcq : zero - unpaidAcq;
        var grossNotional = absTargetPv.CompareTo(absUnpaidAcq) >= 0 ? absTargetPv : absUnpaidAcq;
        return (effMarkPerMwh, targetPvAmt, unpaidAcq, grossNotional);
    }

    private static ImmutableArray<IsoOptionPeriodTerm> BuildOptionPeriods(
        IsoFtrOptionValuationPolicy policy,
        IsoFtrVolatilityInputMode? volMode,
        DefinitionRevision defRev,
        DateOnly from,
        DateOnly to,
        int paymentLagDays,
        IsoOptionPeriodInput[]? supplied)
    {
        if (supplied is { Length: > 0 })
        {
            var list = ImmutableArray.CreateBuilder<IsoOptionPeriodTerm>(supplied.Length);
            foreach (var p in supplied)
            {
                var pf = IsoFtrStore.ParseDate(p.DeliveryFrom, "iso_ftr_period");
                var pt = IsoFtrStore.ParseDate(p.DeliveryTo, "iso_ftr_period");
                var pay = IsoFtrStore.ParseUtcInstant(p.PaymentAtUtc, "iso_ftr_period");
                CurveRequest? pathCurve = !string.IsNullOrWhiteSpace(p.PathCurveCode) && p.PathContractId is { } pci
                    ? new CurveRequest(new CurveKey(defRev, p.PathCurveCode.Trim()), new ContractKey(defRev, pci)) : null;
                CurveRequest? sinkCurve = !string.IsNullOrWhiteSpace(p.SinkCurveCode) && p.SinkContractId is { } kci
                    ? new CurveRequest(new CurveKey(defRev, p.SinkCurveCode.Trim()), new ContractKey(defRev, kci)) : null;
                CurveRequest? srcCurve = !string.IsNullOrWhiteSpace(p.SourceCurveCode) && p.SourceContractId is { } sci
                    ? new CurveRequest(new CurveKey(defRev, p.SourceCurveCode.Trim()), new ContractKey(defRev, sci)) : null;
                ExactDecimal? pathVol = string.IsNullOrWhiteSpace(p.PathSpreadNormalVol) ? null : ExactDecimal.Parse(p.PathSpreadNormalVol);
                ExactDecimal? sinkVol = string.IsNullOrWhiteSpace(p.SinkNormalVol) ? null : ExactDecimal.Parse(p.SinkNormalVol);
                ExactDecimal? srcVol = string.IsNullOrWhiteSpace(p.SourceNormalVol) ? null : ExactDecimal.Parse(p.SourceNormalVol);
                ExactDecimal? corr = string.IsNullOrWhiteSpace(p.NodalCorrelation) ? null : ExactDecimal.Parse(p.NodalCorrelation);

                list.Add(new IsoOptionPeriodTerm(pf, pt, pay, pathCurve, sinkCurve, srcCurve, pathVol, sinkVol, srcVol, corr));
            }
            return list.ToImmutable();
        }

        if (policy != IsoFtrOptionValuationPolicy.MarkToAuctionOption)
            throw new MarketDataException("iso_ftr_curve",
                "Bachelier and path-option-mark FTR options require explicit per-period curve and volatility inputs.");

        var payAt = new DateTimeOffset(to.AddDays(paymentLagDays).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        return [new IsoOptionPeriodTerm(from, to, payAt)];
    }
}
