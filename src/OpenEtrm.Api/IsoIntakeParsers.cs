using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Power;

namespace OpenEtrm.Api;

public sealed record ParsedIsoLmpBatch(
    ImmutableArray<IsoLmpIntervalComponents> Rows,
    string DocumentSha256);

public sealed record ParsedIsoAuctionMarkRow(
    string TouClassCode,
    IsoRightType RightType,
    Guid? NodeId,
    Guid? SourceNodeId,
    Guid? SinkNodeId,
    ExactDecimal ClearingPrice,
    IsoPriceUnitBasis PriceUnitBasis,
    string CurrencyCode);

public sealed record ParsedIsoAuctionMarkBatch(
    ImmutableArray<ParsedIsoAuctionMarkRow> Rows,
    string DocumentSha256);

// Hosted-safe UTF-8 CSV/JSON file parsers for multi-component LMPs and ISO auction
// clearing marks. Bounded to 1 MB (1,048,576 bytes) per upload with explicit SHA-256
// provenance, closed schemas, and zero silent defaults.
public static class IsoIntakeParsers
{
    public const int MaxFileBytes = 1_048_576;
    public const int MaxLmpRows = 5_000;
    public const int MaxAuctionRows = 2_000;

    private static readonly Regex ExplicitOffsetPattern = new(
        @"(?:Z|[+-](?:[01][0-9]|2[0-3]):[0-5][0-9])$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> AllowedLmpFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "starts_at_utc",
        "ends_at_utc",
        "total_lmp",
        "energy_component",
        "congestion_component",
        "loss_component",
        "settlement_point_price",
        "provider_revision",
    };

    private static readonly HashSet<string> AllowedAuctionFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "tou_class_code",
        "right_type",
        "node_code",
        "source_node_code",
        "sink_node_code",
        "clearing_price",
        "price_unit_basis",
        "currency_code",
    };

    private static readonly JsonDocumentOptions StrictJsonOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 16,
    };

    public static ParsedIsoLmpBatch ParseComponentLmpFile(
        string format,
        string content,
        IsoMarketContract contract,
        int expectedMinutes,
        PriceUnit unit)
    {
        var (normalized, sha) = ValidatePayload(content, "iso_lmp_file");
        var records = format switch
        {
            "csv" => ParseCsvRecords(normalized, MaxLmpRows, AllowedLmpFields, "iso_lmp_file"),
            "json" => ParseJsonObjectArray(normalized, MaxLmpRows, AllowedLmpFields, "iso_lmp_file"),
            _ => throw new MarketDataException("iso_lmp_file", "Choose CSV or JSON as the LMP import file format.")
        };
        if (records.Length == 0)
            throw new MarketDataException("iso_lmp_file", "The LMP file must contain at least one interval row.");

        var rows = ImmutableArray.CreateBuilder<IsoLmpIntervalComponents>(records.Length);
        var seenStarts = new HashSet<DateTimeOffset>();
        var expectedDuration = TimeSpan.FromMinutes(expectedMinutes);
        foreach (var rec in records)
        {
            var start = ParseExplicitUtcInstant(RequireField(rec, "starts_at_utc", "iso_lmp_file"), "iso_lmp_file");
            var end = ParseExplicitUtcInstant(RequireField(rec, "ends_at_utc", "iso_lmp_file"), "iso_lmp_file");
            if (end - start != expectedDuration)
                throw new MarketDataException("iso_lmp_interval", $"Each interval must span exactly {expectedMinutes} minutes.");
            if (!seenStarts.Add(start))
                throw new MarketDataException("iso_lmp_duplicate_interval", "The LMP import file contains duplicate interval start timestamps.");
            var revText = RequireField(rec, "provider_revision", "iso_lmp_file");
            if (!int.TryParse(revText, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) || revision < 1)
                throw new MarketDataException("iso_lmp_interval", "Supply an explicit positive integer provider revision on every row.");

            UnitPrice? OptPrice(string key) =>
                rec.TryGetValue(key, out var raw) && !string.IsNullOrWhiteSpace(raw)
                    ? new UnitPrice(ParseDecimal(raw, "iso_lmp_file"), unit)
                    : null;

            var total = OptPrice("total_lmp");
            var energy = OptPrice("energy_component");
            var congestion = OptPrice("congestion_component");
            var loss = OptPrice("loss_component");
            var spp = OptPrice("settlement_point_price");

            var components = new IsoLmpIntervalComponents(start, end, total, energy, congestion, loss, spp, revision);
            IsoLmpValidator.ValidateInterval(contract, components, expectedMinutes);
            rows.Add(components);
        }
        return new ParsedIsoLmpBatch(rows.MoveToImmutable(), sha);
    }

    public static ParsedIsoAuctionMarkBatch ParseAuctionClearingFile(
        string format,
        string content,
        IsoMarketContract contract,
        IReadOnlyDictionary<string, Guid> nodeIdByCode,
        IReadOnlySet<string> validTouClasses,
        IReadOnlySet<string>? ambiguousNodeCodes = null)
    {
        var (normalized, sha) = ValidatePayload(content, "iso_auction_file");
        var records = format switch
        {
            "csv" => ParseCsvRecords(normalized, MaxAuctionRows, AllowedAuctionFields, "iso_auction_file"),
            "json" => ParseJsonObjectArray(normalized, MaxAuctionRows, AllowedAuctionFields, "iso_auction_file"),
            _ => throw new MarketDataException("iso_auction_file", "Choose CSV or JSON as the auction clearing file format.")
        };
        if (records.Length == 0)
            throw new MarketDataException("iso_auction_file", "The auction clearing file must contain at least one row.");

        var rows = ImmutableArray.CreateBuilder<ParsedIsoAuctionMarkRow>(records.Length);
        foreach (var rec in records)
        {
            var touClass = RequireField(rec, "tou_class_code", "iso_auction_file");
            if (!validTouClasses.Contains(touClass))
                throw new MarketDataException("iso_auction_mark_input", $"Time-of-use class '{touClass}' is not bound to this ISO market.");
            var rightType = IsoAuctionMarkNormalizer.ParseRightType(RequireField(rec, "right_type", "iso_auction_file"));
            if (rightType == IsoRightType.Option && !contract.FtrSupportsOptions)
                throw new MarketDataException("iso_option_unsupported", $"{contract.Name} does not admit FTR/CRR option clearing prices.");
            var price = ParseDecimal(RequireField(rec, "clearing_price", "iso_auction_file"), "iso_auction_file");
            var unitBasis = IsoAuctionMarkNormalizer.ParsePriceUnitBasis(RequireField(rec, "price_unit_basis", "iso_auction_file"));
            var currency = RequireField(rec, "currency_code", "iso_auction_file");
            if (!string.Equals(currency, contract.Currency.Code, StringComparison.Ordinal))
                throw new MarketDataException("iso_currency_mismatch", $"Clearing price currency '{currency}' must match market currency '{contract.Currency.Code}'.");

            rec.TryGetValue("node_code", out var nodeCode);
            rec.TryGetValue("source_node_code", out var sourceCode);
            rec.TryGetValue("sink_node_code", out var sinkCode);
            nodeCode = string.IsNullOrWhiteSpace(nodeCode) ? null : nodeCode.Trim();
            sourceCode = string.IsNullOrWhiteSpace(sourceCode) ? null : sourceCode.Trim();
            sinkCode = string.IsNullOrWhiteSpace(sinkCode) ? null : sinkCode.Trim();

            Guid ResolveNode(string code)
            {
                if (ambiguousNodeCodes is not null && ambiguousNodeCodes.Contains(code))
                    throw new MarketDataException("iso_auction_mark_input",
                        $"Pricing node code '{code}' exists in multiple network models for this ISO market. Select an explicit network model before uploading.");
                return nodeIdByCode.TryGetValue(code, out var id)
                    ? id
                    : throw new MarketDataException("iso_node_missing", $"Pricing node code '{code}' was not found in this ISO market.");
            }

            Guid? nodeId = null, sourceNodeId = null, sinkNodeId = null;
            if (rightType == IsoRightType.Obligation)
            {
                if (nodeCode is null || sourceCode is not null || sinkCode is not null)
                    throw new MarketDataException("iso_auction_mark_input", "Obligation clearing price rows must supply a single pricing node code only.");
                nodeId = ResolveNode(nodeCode);
            }
            else
            {
                if (nodeCode is not null || sourceCode is null || sinkCode is null)
                    throw new MarketDataException("iso_auction_mark_input", "Option clearing price rows must supply distinct source and sink node codes.");
                sourceNodeId = ResolveNode(sourceCode);
                sinkNodeId = ResolveNode(sinkCode);
                if (sourceNodeId == sinkNodeId)
                    throw new MarketDataException("iso_auction_mark_input", "Option source and sink nodes must be distinct.");
            }
            rows.Add(new ParsedIsoAuctionMarkRow(touClass, rightType, nodeId, sourceNodeId, sinkNodeId, price, unitBasis, currency));
        }
        return new ParsedIsoAuctionMarkBatch(rows.MoveToImmutable(), sha);
    }

    public static string ComputeUtf8Sha256(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    internal static DateTimeOffset ParseExplicitUtcInstant(string raw, string code)
    {
        var trimmed = raw.Trim();
        if (!ExplicitOffsetPattern.IsMatch(trimmed) ||
            !DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            throw new MarketDataException(code, $"Timestamp '{raw}' must include an explicit UTC offset or Z suffix.");
        return parsed.ToUniversalTime();
    }

    private static (string Normalized, string Sha256) ValidatePayload(string content, string code)
    {
        if (string.IsNullOrEmpty(content))
            throw new MarketDataException(code, "Upload a non-empty UTF-8 CSV or JSON file.");
        var bytes = Encoding.UTF8.GetBytes(content);
        if (bytes.Length > MaxFileBytes)
            throw new MarketDataException(code, "Uploaded ISO market files are limited to 1 MB (1,048,576 bytes).");
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var normalized = content.Length > 0 && content[0] == '\uFEFF' ? content[1..] : content;
        return (normalized, sha);
    }

    private static ImmutableArray<Dictionary<string, string>> ParseJsonObjectArray(
        string json,
        int maxRows,
        HashSet<string> allowedFields,
        string code)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, StrictJsonOptions);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                var rootCount = 0;
                JsonElement? nested = null;
                foreach (var prop in root.EnumerateObject())
                {
                    rootCount++;
                    if (prop.Name != "rows" || rootCount > 1)
                        throw new MarketDataException(code, "JSON object import files may contain only a single rows array property.");
                    nested = prop.Value;
                }
                if (nested is null)
                    throw new MarketDataException(code, "JSON import files must contain an array of row objects or an object with a rows array.");
                root = nested.Value;
            }
            if (root.ValueKind != JsonValueKind.Array)
                throw new MarketDataException(code, "JSON import files must contain an array of row objects or an object with a rows array.");

            var list = ImmutableArray.CreateBuilder<Dictionary<string, string>>();
            foreach (var elem in root.EnumerateArray())
            {
                if (list.Count >= maxRows)
                    throw new MarketDataException(code, $"Import file exceeds the {maxRows}-row per-request limit.");
                if (elem.ValueKind != JsonValueKind.Object)
                    throw new MarketDataException(code, "Every JSON row must be an object.");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in elem.EnumerateObject())
                {
                    var key = prop.Name.Trim();
                    if (!allowedFields.Contains(key))
                        throw new MarketDataException(code, "The uploaded JSON file contains an unrecognized field.");
                    if (!seen.Add(key))
                        throw new MarketDataException(code, "A JSON row cannot repeat the same field name.");
                    if (prop.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) continue;
                    map[key] = prop.Value.ValueKind switch
                    {
                        JsonValueKind.String => prop.Value.GetString()!.Trim(),
                        JsonValueKind.Number => prop.Value.GetRawText(),
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        _ => throw new MarketDataException(code, "Every JSON row field must be a scalar value.")
                    };
                }
                list.Add(map);
            }
            return list.DrainToImmutable();
        }
        catch (MarketDataException) { throw; }
        catch (JsonException)
        {
            throw new MarketDataException(code, "The uploaded JSON file could not be parsed.");
        }
    }

    private static ImmutableArray<Dictionary<string, string>> ParseCsvRecords(
        string csv,
        int maxRows,
        HashSet<string> allowedFields,
        string code)
    {
        var lines = ParseCsvRows(csv, code);
        if (lines.Count < 2)
            throw new MarketDataException(code, "CSV import files require a header row and at least one data row.");
        var headers = lines[0].Select(h => h.Trim()).ToArray();
        if (headers.Any(string.IsNullOrEmpty) || headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length)
            throw new MarketDataException(code, "CSV header columns must be non-empty and distinct.");
        foreach (var header in headers)
        {
            if (!allowedFields.Contains(header))
                throw new MarketDataException(code, "The uploaded CSV file contains an unrecognized column header.");
        }
        if (lines.Count - 1 > maxRows)
            throw new MarketDataException(code, $"CSV import file exceeds the {maxRows}-row per-request limit.");

        var list = ImmutableArray.CreateBuilder<Dictionary<string, string>>(lines.Count - 1);
        for (var i = 1; i < lines.Count; i++)
        {
            var row = lines[i];
            if (row.Count != headers.Length)
                throw new MarketDataException(code, $"CSV row {i + 1} has {row.Count} columns; expected {headers.Length}.");
            var map = new Dictionary<string, string>(headers.Length, StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < headers.Length; c++)
                map[headers[c]] = row[c].Trim();
            list.Add(map);
        }
        return list.MoveToImmutable();
    }

    private static List<List<string>> ParseCsvRows(string text, string code)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var inQuotes = false;
        var i = 0;
        while (i < text.Length)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i += 2;
                    }
                    else
                    {
                        inQuotes = false;
                        i++;
                    }
                }
                else
                {
                    cell.Append(ch);
                    i++;
                }
            }
            else if (ch == '"' && cell.Length == 0)
            {
                inQuotes = true;
                i++;
            }
            else if (ch == ',')
            {
                row.Add(cell.ToString());
                cell.Clear();
                i++;
            }
            else if (ch is '\r' or '\n')
            {
                row.Add(cell.ToString());
                cell.Clear();
                if (row.Count > 1 || row[0].Length > 0)
                    rows.Add(row);
                row = new List<string>();
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i += 2;
                else i++;
            }
            else
            {
                cell.Append(ch);
                i++;
            }
        }
        if (inQuotes)
            throw new MarketDataException(code, "CSV file contains an unterminated quoted field.");
        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            if (row.Count > 1 || row[0].Length > 0)
                rows.Add(row);
        }
        return rows;
    }

    private static string RequireField(Dictionary<string, string> rec, string key, string code) =>
        rec.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : throw new MarketDataException(code, $"Required field '{key}' is missing or empty.");

    private static ExactDecimal ParseDecimal(string raw, string code)
    {
        try { return ExactDecimal.Parse(raw.Trim()); }
        catch (Exception)
        {
            throw new MarketDataException(code, $"Numeric value '{raw}' is not a valid exact decimal.");
        }
    }
}
