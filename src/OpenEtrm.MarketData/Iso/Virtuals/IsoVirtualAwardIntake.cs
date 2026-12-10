using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Iso.Virtuals;

public sealed record IsoVirtualAwardRow(
    int RowOrdinal,
    string ExternalAwardId,
    string ExternalAccountId,
    DateOnly OperatingDate,
    IsoVirtualKind VirtualKind,
    string SourceNodeCode,
    string? SinkNodeCode,
    DateTimeOffset HourStartUtc,
    DateTimeOffset HourEndUtc,
    int HourBeginning,
    int DstOccurrence,
    ExactDecimal ClearedMw,
    ExactDecimal ClearedDaPrice,
    ExactDecimal? ClearedDaSourcePrice,
    ExactDecimal? ClearedDaSinkPrice,
    IsoVirtualSettlementPolicy SettlementPolicy,
    IsoVirtualRtSourcePolicy RtSourcePolicy,
    IsoVirtualValuationPolicy ValuationPolicy,
    string CurrencyCode);

public sealed record IsoVirtualAwardStripGroup(
    string StripKey,
    string ExternalAccountId,
    DateOnly OperatingDate,
    IsoVirtualKind VirtualKind,
    string SourceNodeCode,
    string? SinkNodeCode,
    IsoVirtualSettlementPolicy SettlementPolicy,
    IsoVirtualRtSourcePolicy RtSourcePolicy,
    IsoVirtualValuationPolicy ValuationPolicy,
    string CurrencyCode,
    ExactDecimal TotalClearedMwh,
    ImmutableArray<IsoVirtualAwardRow> Rows,
    ImmutableArray<IsoVirtualHourlySlot> Slots);

public sealed record IsoVirtualAwardIntakeBatch(
    string DocumentSha256,
    int TotalRows,
    ImmutableArray<IsoVirtualAwardStripGroup> Strips);

public static class IsoVirtualAwardIntake
{
    public const int MaxPayloadBytes = 1024 * 1024;
    public const int MaxRowsPerBatch = 10_000;

    private static readonly string[] ExpectedCsvColumns =
    [
        "external_award_id", "external_account_id", "operating_date", "virtual_kind",
        "source_node_code", "sink_node_code", "hour_start_utc", "hour_end_utc",
        "hour_beginning", "dst_occurrence", "cleared_mw", "cleared_da_price",
        "cleared_da_source_price", "cleared_da_sink_price", "settlement_policy",
        "rt_source_policy", "valuation_policy", "currency_code"
    ];

    private static readonly HashSet<string> AllowedJsonKeys = new(StringComparer.Ordinal)
    {
        "externalAwardId", "external_award_id",
        "externalAccountId", "external_account_id",
        "operatingDate", "operating_date",
        "virtualKind", "virtual_kind",
        "sourceNodeCode", "source_node_code",
        "sinkNodeCode", "sink_node_code",
        "hourStartUtc", "hour_start_utc",
        "hourEndUtc", "hour_end_utc",
        "hourBeginning", "hour_beginning",
        "dstOccurrence", "dst_occurrence",
        "clearedMw", "cleared_mw",
        "clearedDaPrice", "cleared_da_price",
        "clearedDaSourcePrice", "cleared_da_source_price",
        "clearedDaSinkPrice", "cleared_da_sink_price",
        "settlementPolicy", "settlement_policy",
        "rtSourcePolicy", "rt_source_policy",
        "valuationPolicy", "valuation_policy",
        "currencyCode", "currency_code"
    };

    public static IsoVirtualAwardIntakeBatch ParseAndGroup(
        string format,
        string contentText,
        IsoMarketContract market,
        PowerClock clock)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(clock);
        if (string.IsNullOrWhiteSpace(contentText))
            throw new MarketDataException("iso_virtual_intake", "Supply non-empty CSV or JSON daily cleared virtual award content.");

        var bytes = Encoding.UTF8.GetBytes(contentText);
        if (bytes.Length > MaxPayloadBytes)
            throw new MarketDataException("iso_virtual_intake_size", $"Virtual award intake payload exceeds the {MaxPayloadBytes} byte cap.");

        var docSha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var normalizedFormat = (format ?? "").Trim().ToLowerInvariant();
        var parsedRows = normalizedFormat switch
        {
            "csv" => ParseCsv(contentText, market),
            "json" => ParseJson(contentText, market),
            _ => throw new MarketDataException("iso_virtual_intake", "Choose CSV or JSON format for virtual award intake.")
        };

        if (parsedRows.Length == 0)
            throw new MarketDataException("iso_virtual_intake", "Virtual award intake file contains no data rows.");
        if (parsedRows.Length > MaxRowsPerBatch)
            throw new MarketDataException("iso_virtual_intake_size", $"Virtual award intake exceeds the {MaxRowsPerBatch} row limit.");

        var unit = new PriceUnit(market.Currency, market.EnergyQuantity, ExactDecimal.Parse("1"));
        var grouped = parsedRows
            .GroupBy(r => (
                r.ExternalAccountId,
                r.OperatingDate,
                r.VirtualKind,
                r.SourceNodeCode,
                Sink: r.SinkNodeCode ?? "",
                r.SettlementPolicy,
                r.RtSourcePolicy,
                r.ValuationPolicy,
                r.CurrencyCode))
            .OrderBy(g => g.Key.OperatingDate)
            .ThenBy(g => g.Key.ExternalAccountId, StringComparer.Ordinal)
            .ThenBy(g => g.Key.VirtualKind)
            .ThenBy(g => g.Key.SourceNodeCode, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Sink, StringComparer.Ordinal)
            .ToArray();

        var strips = ImmutableArray.CreateBuilder<IsoVirtualAwardStripGroup>(grouped.Length);
        foreach (var grp in grouped)
        {
            var rows = grp.OrderBy(r => r.HourStartUtc).ToImmutableArray();
            var isPath = IsoVirtualPolicies.IsPathKind(grp.Key.VirtualKind);
            var rawSlots = rows.Select(r => new IsoVirtualHourlySlot(
                r.HourStartUtc, r.HourEndUtc, r.OperatingDate, r.HourBeginning, r.DstOccurrence,
                r.ClearedMw,
                new UnitPrice(r.ClearedDaPrice, unit),
                r.ClearedDaSourcePrice is { } sp ? new UnitPrice(sp, unit) : null,
                r.ClearedDaSinkPrice is { } kp ? new UnitPrice(kp, unit) : null)).ToImmutableArray();

            var validatedSlots = IsoVirtualPolicies.ValidateAndOrderSlots(
                market, clock, grp.Key.OperatingDate, rawSlots, isPath, grp.Key.SettlementPolicy);
            var totalMwh = ExactDecimal.Parse("0");
            foreach (var s in validatedSlots) totalMwh += s.ClearedMw;

            var fullKey = string.Join('\u001f',
                grp.Key.ExternalAccountId,
                grp.Key.OperatingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                IsoVirtualPolicies.Wire(grp.Key.VirtualKind),
                grp.Key.SourceNodeCode,
                grp.Key.Sink,
                IsoVirtualPolicies.Wire(grp.Key.SettlementPolicy),
                IsoVirtualPolicies.Wire(grp.Key.RtSourcePolicy),
                IsoVirtualPolicies.Wire(grp.Key.ValuationPolicy),
                grp.Key.CurrencyCode);
            var keyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fullKey)))[..16];
            var readable = $"{grp.Key.ExternalAccountId}|{grp.Key.OperatingDate:yyyy-MM-dd}|{IsoVirtualPolicies.Wire(grp.Key.VirtualKind)}|{grp.Key.SourceNodeCode}|{grp.Key.Sink}|{IsoVirtualPolicies.Wire(grp.Key.SettlementPolicy)}|{IsoVirtualPolicies.Wire(grp.Key.ValuationPolicy)}";
            var stripKey = readable.Length > 239 ? $"{readable[..239]}|{keyHash}" : $"{readable}|{keyHash}";
            strips.Add(new IsoVirtualAwardStripGroup(
                stripKey,
                grp.Key.ExternalAccountId,
                grp.Key.OperatingDate,
                grp.Key.VirtualKind,
                grp.Key.SourceNodeCode,
                string.IsNullOrEmpty(grp.Key.Sink) ? null : grp.Key.Sink,
                grp.Key.SettlementPolicy,
                grp.Key.RtSourcePolicy,
                grp.Key.ValuationPolicy,
                grp.Key.CurrencyCode,
                totalMwh,
                rows,
                validatedSlots));
        }

        return new IsoVirtualAwardIntakeBatch(docSha, parsedRows.Length, strips.ToImmutable());
    }

    private static ImmutableArray<IsoVirtualAwardRow> ParseCsv(string content, IsoMarketContract market)
    {
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var nonEmpty = lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        if (nonEmpty.Length < 2)
            throw new MarketDataException("iso_virtual_intake", "CSV virtual award intake must include a header row and at least one award row.");

        var headers = SplitCsvLine(nonEmpty[0]).Select(h => h.Trim()).ToArray();
        if (headers.Length != ExpectedCsvColumns.Length)
            throw new MarketDataException("iso_virtual_intake",
                $"CSV header must contain exactly {ExpectedCsvColumns.Length} supported columns.");
        var colMap = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < headers.Length; i++)
        {
            if (!ExpectedCsvColumns.Contains(headers[i], StringComparer.Ordinal) || !colMap.TryAdd(headers[i], i))
                throw new MarketDataException("iso_virtual_intake", $"Unsupported or duplicate CSV column '{headers[i]}'.");
        }

        var rows = ImmutableArray.CreateBuilder<IsoVirtualAwardRow>(nonEmpty.Length - 1);
        for (var r = 1; r < nonEmpty.Length; r++)
        {
            var cols = SplitCsvLine(nonEmpty[r]);
            if (cols.Length != headers.Length)
                throw new MarketDataException("iso_virtual_intake", $"CSV row {r} has {cols.Length} columns; expected {headers.Length}.");
            string Get(string name) => cols[colMap[name]].Trim();
            rows.Add(BuildRow(
                r,
                Get("external_award_id"), Get("external_account_id"), Get("operating_date"), Get("virtual_kind"),
                Get("source_node_code"), Get("sink_node_code"), Get("hour_start_utc"), Get("hour_end_utc"),
                Get("hour_beginning"), Get("dst_occurrence"), Get("cleared_mw"), Get("cleared_da_price"),
                Get("cleared_da_source_price"), Get("cleared_da_sink_price"), Get("settlement_policy"),
                Get("rt_source_policy"), Get("valuation_policy"), Get("currency_code"),
                market));
        }
        return rows.ToImmutable();
    }

    private static ImmutableArray<IsoVirtualAwardRow> ParseJson(string content, IsoMarketContract market)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(content); }
        catch (JsonException ex)
        {
            throw new MarketDataException("iso_virtual_intake", $"Invalid JSON virtual award payload: {ex.Message}");
        }

        using (doc)
        {
            JsonElement arrayEl;
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                arrayEl = doc.RootElement;
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("rows", out var rProp) && rProp.ValueKind == JsonValueKind.Array)
            {
                var seenRows = false;
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    if (p.Name != "rows")
                        throw new MarketDataException("iso_virtual_intake", $"Unsupported JSON top-level field '{p.Name}'.");
                    if (seenRows)
                        throw new MarketDataException("iso_virtual_intake", "Duplicate JSON top-level field 'rows'.");
                    seenRows = true;
                }
                arrayEl = rProp;
            }
            else
            {
                throw new MarketDataException("iso_virtual_intake", "JSON virtual award intake must be an array of award rows or an object with a 'rows' array.");
            }

            var rows = ImmutableArray.CreateBuilder<IsoVirtualAwardRow>();
            var ordinal = 0;
            foreach (var item in arrayEl.EnumerateArray())
            {
                ordinal++;
                if (item.ValueKind != JsonValueKind.Object)
                    throw new MarketDataException("iso_virtual_intake", $"JSON row {ordinal} must be an object.");
                var seenProps = new HashSet<string>(StringComparer.Ordinal);
                foreach (var prop in item.EnumerateObject())
                {
                    if (!AllowedJsonKeys.Contains(prop.Name))
                        throw new MarketDataException("iso_virtual_intake", $"Unsupported JSON virtual award field '{prop.Name}'.");
                    if (!seenProps.Add(prop.Name))
                        throw new MarketDataException("iso_virtual_intake", $"Duplicate JSON virtual award field '{prop.Name}' on row {ordinal}.");
                }

                string Get(string camel, string snake)
                {
                    var hasCamel = item.TryGetProperty(camel, out var vc);
                    var hasSnake = item.TryGetProperty(snake, out var vs);
                    if (hasCamel && hasSnake)
                        throw new MarketDataException("iso_virtual_intake", $"Row {ordinal} cannot supply both '{camel}' and '{snake}'.");
                    if (hasCamel || hasSnake)
                    {
                        var v = hasCamel ? vc : vs;
                        return v.ValueKind switch
                        {
                            JsonValueKind.Null => "",
                            JsonValueKind.String => (v.GetString() ?? "").Trim(),
                            JsonValueKind.Number => v.GetRawText().Trim(),
                            _ => throw new MarketDataException("iso_virtual_intake", $"Field '{camel}' on row {ordinal} must be a string or number.")
                        };
                    }
                    return "";
                }

                rows.Add(BuildRow(
                    ordinal,
                    Get("externalAwardId", "external_award_id"),
                    Get("externalAccountId", "external_account_id"),
                    Get("operatingDate", "operating_date"),
                    Get("virtualKind", "virtual_kind"),
                    Get("sourceNodeCode", "source_node_code"),
                    Get("sinkNodeCode", "sink_node_code"),
                    Get("hourStartUtc", "hour_start_utc"),
                    Get("hourEndUtc", "hour_end_utc"),
                    Get("hourBeginning", "hour_beginning"),
                    Get("dstOccurrence", "dst_occurrence"),
                    Get("clearedMw", "cleared_mw"),
                    Get("clearedDaPrice", "cleared_da_price"),
                    Get("clearedDaSourcePrice", "cleared_da_source_price"),
                    Get("clearedDaSinkPrice", "cleared_da_sink_price"),
                    Get("settlementPolicy", "settlement_policy"),
                    Get("rtSourcePolicy", "rt_source_policy"),
                    Get("valuationPolicy", "valuation_policy"),
                    Get("currencyCode", "currency_code"),
                    market));
            }
            return rows.ToImmutable();
        }
    }

    private static IsoVirtualAwardRow BuildRow(
        int rowOrdinal,
        string externalAwardId,
        string externalAccountId,
        string operatingDateText,
        string virtualKindText,
        string sourceNodeCode,
        string sinkNodeCode,
        string hourStartText,
        string hourEndText,
        string hourBeginningText,
        string dstOccurrenceText,
        string clearedMwText,
        string clearedDaPriceText,
        string clearedDaSourcePriceText,
        string clearedDaSinkPriceText,
        string settlementPolicyText,
        string rtSourcePolicyText,
        string valuationPolicyText,
        string currencyCodeText,
        IsoMarketContract market)
    {
        if (string.IsNullOrWhiteSpace(externalAwardId) || externalAwardId.Length > 128)
            throw new MarketDataException("iso_virtual_intake", $"Row {rowOrdinal}: external_award_id must be 1–128 characters.");
        if (string.IsNullOrWhiteSpace(externalAccountId) || externalAccountId.Length > 128)
            throw new MarketDataException("iso_virtual_intake", $"Row {rowOrdinal}: external_account_id must be 1–128 characters.");
        if (!DateOnly.TryParseExact(operatingDateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var opDate))
            throw new MarketDataException("iso_virtual_date", $"Row {rowOrdinal}: operating_date must be YYYY-MM-DD.");

        var kind = IsoVirtualPolicies.ParseKind(virtualKindText);
        var settle = IsoVirtualPolicies.ParseSettlementPolicy(settlementPolicyText);
        var rtSrc = IsoVirtualPolicies.ParseRtSourcePolicy(rtSourcePolicyText);
        var valPol = IsoVirtualPolicies.ParseValuationPolicy(valuationPolicyText);
        IsoVirtualPolicies.ValidateContractAlignment(market, kind, settle, rtSrc, valPol);

        if (string.IsNullOrWhiteSpace(sourceNodeCode) || sourceNodeCode.Length > 128)
            throw new MarketDataException("iso_virtual_node", $"Row {rowOrdinal}: source_node_code is required.");
        var isPath = IsoVirtualPolicies.IsPathKind(kind);
        string? sinkNorm = string.IsNullOrWhiteSpace(sinkNodeCode) ? null : sinkNodeCode;
        if (isPath && (sinkNorm is null || string.Equals(sinkNorm, sourceNodeCode, StringComparison.Ordinal)))
            throw new MarketDataException("iso_virtual_path", $"Row {rowOrdinal}: path virtual awards require a distinct sink_node_code.");
        if (!isPath && sinkNorm is not null)
            throw new MarketDataException("iso_virtual_node", $"Row {rowOrdinal}: single-node virtual awards must leave sink_node_code blank.");

        if (!TryParseExplicitUtcOffset(hourStartText, out var hStart) ||
            !TryParseExplicitUtcOffset(hourEndText, out var hEnd))
            throw new MarketDataException("iso_virtual_slot", $"Row {rowOrdinal}: hour_start_utc and hour_end_utc must include an explicit UTC 'Z' or numeric timezone offset.");
        if (!int.TryParse(hourBeginningText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hb) || hb is < 0 or > 23)
            throw new MarketDataException("iso_virtual_slot", $"Row {rowOrdinal}: hour_beginning must be an integer 0–23.");
        if (!int.TryParse(dstOccurrenceText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var occ) || occ is not (1 or 2))
            throw new MarketDataException("iso_virtual_slot", $"Row {rowOrdinal}: dst_occurrence must be 1 or 2.");

        var mw = ExactDecimal.Parse(clearedMwText);
        var daPrice = ExactDecimal.Parse(clearedDaPriceText);
        ExactDecimal? daSrc = string.IsNullOrWhiteSpace(clearedDaSourcePriceText) ? null : ExactDecimal.Parse(clearedDaSourcePriceText);
        ExactDecimal? daSink = string.IsNullOrWhiteSpace(clearedDaSinkPriceText) ? null : ExactDecimal.Parse(clearedDaSinkPriceText);
        var ccy = currencyCodeText.ToLowerInvariant();
        if (!string.Equals(ccy, market.Currency.Code, StringComparison.Ordinal))
            throw new MarketDataException("iso_virtual_currency", $"Row {rowOrdinal}: currency_code '{ccy}' must match ISO market currency '{market.Currency.Code}'.");

        return new IsoVirtualAwardRow(
            rowOrdinal, externalAwardId, externalAccountId, opDate, kind, sourceNodeCode, sinkNorm,
            hStart, hEnd, hb, occ, mw, daPrice, daSrc, daSink, settle, rtSrc, valPol, ccy);
    }

    private static bool TryParseExplicitUtcOffset(string value, out DateTimeOffset parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var s = value.Trim();
        var hasOffset = s.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
            (s.Length >= 6 && (s[^6] is '+' or '-') && s[^3] == ':' &&
             char.IsDigit(s[^5]) && char.IsDigit(s[^4]) && char.IsDigit(s[^2]) && char.IsDigit(s[^1]));
        if (!hasOffset) return false;
        if (!DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            return false;
        parsed = dto.ToUniversalTime();
        return TradingInstant.IsSupported(parsed);
    }

    private static string[] SplitCsvLine(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') inQuotes = false;
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        if (inQuotes)
            throw new MarketDataException("iso_virtual_intake", "Unterminated quoted field in CSV virtual award intake.");
        fields.Add(sb.ToString());
        return fields.ToArray();
    }
}
