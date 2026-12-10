using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

internal sealed record IsoVirtualPosition(
    JsonElement Head,
    JsonElement Book,
    JsonElement Instrument,
    JsonElement Members,
    JsonElement Slots,
    JsonElement Account,
    JsonElement Determinations)
{
    internal Guid Trade => Head.Id("trade_id");
    internal Guid InstrumentId => Head.Id("instrument_id");
    internal Guid Binding => Head.Id("binding_id");
    internal Guid Definition => Head.Id("definition_revision_id");
    internal string IsoMarketCode => Instrument.Text("iso_market_code");
    internal string IsoMarketName => Instrument.Text("iso_market_name");
    internal string OperatingDate => Instrument.Text("operating_date");
    internal string VirtualKind => Instrument.Text("virtual_kind");
    internal string SourceNodeCode => Instrument.Text("source_node_code");
    internal string? SinkNodeCode => Instrument.OptionalText("sink_node_code");
    internal string SettlementPolicy => Instrument.Text("settlement_policy");
    internal string RtSourcePolicy => Instrument.Text("rt_source_policy");
    internal string ValuationPolicy => Instrument.Text("valuation_policy");
    internal string PaymentAt => Instrument.Text("payment_at");
    internal int SlotCount => Instrument.GetProperty("slot_count").GetInt32();
    internal ReferenceRevision Reference => new(Instrument.Id("iso_reference_catalog_id"), Instrument.Id("iso_reference_revision_id"));
    internal ReferenceKey EnergyQuantity => new(Reference, Instrument.Text("energy_quantity_code"));
    internal ReferenceKey Currency => new(Reference, Instrument.Text("currency_code"));
    internal ExactDecimal QuantityScale => ExactDecimal.Parse(Head.Text("quantity_scale"));
    internal ExactDecimal StripClearedMwh => ExactDecimal.Parse(Instrument.Text("total_cleared_mwh"));
    internal ExactDecimal ScaledClearedMwh => StripClearedMwh * QuantityScale;

    internal string KindShortLabel => VirtualKind switch
    {
        "virtual_supply" => "INC",
        "virtual_demand" => "DEC",
        "up_to_congestion" => "UTC",
        "dam_ptp_obligation" => "DAM PTP",
        _ => "Virtual",
    };

    internal string MarketKey => SinkNodeCode is null
        ? $"{IsoMarketCode}:{VirtualKind}:{SourceNodeCode}:{OperatingDate}"
        : $"{IsoMarketCode}:{VirtualKind}:{SourceNodeCode}->{SinkNodeCode}:{OperatingDate}";

    internal string MarketLabel => SinkNodeCode is null
        ? $"{IsoMarketName} {KindShortLabel} · {SourceNodeCode} ({OperatingDate})"
        : $"{IsoMarketName} {KindShortLabel} · {SourceNodeCode} → {SinkNodeCode} ({OperatingDate})";

    internal string DeliveryToExclusive =>
        DateOnly.ParseExact(OperatingDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)
            .AddDays(1)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal TradePositionFact Fact() => new(
        Trade, Binding, int.Parse(Head.Text("revision"), CultureInfo.InvariantCulture),
        TradingReference.Trade(Head), Book.Id("id"), Book.Text("name"),
        IsoVirtualPositions.Type, MarketLabel, OperatingDate, DeliveryToExclusive,
        ScaledClearedMwh.ToString(), Instrument.Text("energy_unit"));

    internal JsonObject Holding() => JsonSerializer.SerializeToNode(new
    {
        booking = new
        {
            tradeDate = Head.Text("trade_date"),
            legalEntityId = Head.Id("legal_entity_id"),
            legalEntityRevision = int.Parse(Head.Text("legal_entity_revision"), CultureInfo.InvariantCulture),
            legalEntity = Head.Text("legal_entity"),
            counterpartyId = Head.Id("counterparty_id"),
            counterpartyRevision = int.Parse(Head.Text("counterparty_revision"), CultureInfo.InvariantCulture),
            counterparty = Head.Text("counterparty"),
        },
        traderId = Head.Id("booker_id"),
        trader = Head.Text("booker_name"),
        traderCode = Head.Text("booker_login"),
        memo = Head.OptionalText("memo"),
        tradeId = Trade,
        bindingId = Binding,
        instrumentId = InstrumentId,
        revision = Head.Text("revision"),
        tradeReference = TradingReference.Trade(Head),
        instrumentReference = TradingReference.Instrument(Head),
        bookId = Book.Id("id"),
        book = Book.Text("name"),
        portfolioId = Book.Id("portfolio_id"),
        portfolio = Book.Text("portfolio"),
        instrumentType = IsoVirtualPositions.Type,
        contractIdentityKind = "iso_virtual",
        contractId = InstrumentId,
        definitionRevisionId = Definition,
        curve = MarketKey,
        projectionCurves = ProjectionCurves(),
        marketKey = MarketKey,
        marketLabel = MarketLabel,
        commodity = new { code = Instrument.Text("commodity_code"), name = Instrument.Text("commodity_name") },
        isoMarketCode = IsoMarketCode,
        isoMarketName = IsoMarketName,
        operatingDate = OperatingDate,
        virtualKind = VirtualKind,
        sourceNodeCode = SourceNodeCode,
        sinkNodeCode = SinkNodeCode,
        settlementPolicy = SettlementPolicy,
        rtSourcePolicy = RtSourcePolicy,
        valuationPolicy = ValuationPolicy,
        paymentAt = PaymentAt,
        isoAccount = Account.Text("external_account_id"),
        deliveryFrom = OperatingDate,
        deliveryTo = DeliveryToExclusive,
        slotCount = SlotCount,
        quantityScale = QuantityScale.ToString(),
        totalClearedMwh = ScaledClearedMwh.ToString(),
        lots = (string?)null,
        quantity = ScaledClearedMwh.ToString(),
        unit = Instrument.Text("energy_unit"),
        quantitySpecification = EnergyQuantity,
        currency = Instrument.Text("currency"),
        currencyReference = Currency,
        priceUnitReference = new { currency = Currency, quantity = EnergyQuantity, multiplier = "1" },
        priceUnitLabel = PreviewData.PriceUnitLabel(Instrument.Text("currency"), Instrument.Text("energy_unit"), "1"),
        quoteMultiplier = "1",
        direction = VirtualKind == "virtual_supply" ? "sell" : "buy",
        executedAt = Head.Text("executed_at"),
        bookingFacts = new { implementation = Head.Text("booking_implementation"), labelCapturedAt = Head.Text("label_captured_at") },
        executionPrice = (string?)null,
        fixedPrice = (string?)null,
        mark = (string?)null,
        markMinusPrice = (string?)null,
        executionPnl = (string?)null,
        settlement = "unprocessed",
        measure = IsoVirtualPositions.Measure,
        measureLabel = IsoVirtualPositions.MeasureLabel,
        quantityPolicy = "linear_iso_virtual_scale_v1",
        presentValue = (string?)null,
        daClearedCash = (string?)null,
        rtFloatingValue = (string?)null,
        realizedDartPnl = (string?)null,
        unrealizedDartPnl = (string?)null,
        settledHours = (int?)null,
        unsettledHours = (int?)null,
        totalHours = (int?)null,
        unavailableReason = (string?)null,
    }, TradingBlotter.Json)!.AsObject();

    private string[] ProjectionCurves()
    {
        var list = new HashSet<string>(StringComparer.Ordinal);
        if (Instrument.TryGetProperty("terms", out var terms) &&
            terms.TryGetProperty("curves", out var curves) &&
            curves.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in new[] { "rtNodeCurve", "rtSinkCurve", "rtSourceCurve", "rtSinkLossCurve", "rtSourceLossCurve", "dartSpreadCurve" })
            {
                if (curves.TryGetProperty(prop, out var c) && c.ValueKind == JsonValueKind.Object &&
                    c.TryGetProperty("curveCode", out var code) && code.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(code.GetString()))
                {
                    list.Add(code.GetString()!);
                }
            }
        }
        return [..list.Order(StringComparer.Ordinal)];
    }
}

internal static class IsoVirtualPositions
{
    internal const string Type = "iso_virtual";
    internal const string Measure = "iso_virtual_dart_present_value";
    internal const string MeasureLabel = "ISO virtual DART P&L";

    private static MarketDataException Missing() => new("position_facts",
        "Every ISO virtual position needs exact market, node, operating-day hourly slot, party, account, and booking metadata.");

    internal static async Task<ImmutableArray<IsoVirtualPosition>> Read(
        NpgsqlConnection connection,
        PreviewManifest manifest,
        ImmutableArray<Guid> bookIds,
        ImmutableArray<Guid> portfolioIds,
        CancellationToken ct,
        TradePositionSelection? position = null,
        Guid? trade = null,
        ImmutableHashSet<Guid>? trades = null)
    {
        var selectedTrade = position?.TradeId ?? trade;
        if (selectedTrade is { } required && trades is not null && !trades.Contains(required))
            throw TradePositionSelection.Unavailable();
        var scope = selectedTrade is { } one ? ImmutableHashSet.Create(one) : trades;

        var inventory = await PreviewDatabase.Rows(
            connection,
            "SELECT value::text FROM jsonb_array_elements(security.iso_virtual_position_scope($1,$2::uuid[],$3::uuid[],$4::uuid[]))",
            [manifest.CatalogId, bookIds.ToArray(), portfolioIds.ToArray(), (object?)scope?.ToArray() ?? DBNull.Value],
            ct);

        ImmutableArray<JsonElement> rows = inventory.IsEmpty
            ? []
            : await PreviewDatabase.Rows(
                connection,
                "SELECT value::text FROM jsonb_array_elements(security.read_iso_virtual_positions($1,$2::uuid[],$3::uuid[],$4::uuid[]))",
                [manifest.CatalogId, bookIds.ToArray(), portfolioIds.ToArray(), (object?)scope?.ToArray() ?? DBNull.Value],
                ct);

        var heads = rows.Select(r => r.GetProperty("head")).ToImmutableArray();
        PositionInventory.Require(inventory, heads, Missing);
        if (position is not null) position.Require(heads);

        var result = rows.Select(row => new IsoVirtualPosition(
            row.GetProperty("head"),
            row.GetProperty("book"),
            row.GetProperty("instrument"),
            row.GetProperty("members"),
            row.GetProperty("slots"),
            row.GetProperty("account"),
            row.GetProperty("determinations"))).ToImmutableArray();

        foreach (var item in result)
            AsyncReadVisibility.Bundle(manifest with
            {
                RevisionId = item.Definition,
                ReferenceCatalogId = item.Reference.CatalogId,
                ReferenceRevisionId = item.Reference.RevisionId,
            });
        return result;
    }
}
