using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Connectors;

namespace OpenEtrm.Api.Connectors;

/// <summary>
/// Shared clean-room JSON settlement-feed intake helper for exchange settlement adapters (CME, ICE, and future venues).
/// Keeps date-only settlements with null ObservedAtUtc rather than inventing midnight instants.
/// </summary>
internal static class ExchangeSettlementFeedClient
{
    public static async Task<SettlementPriceBatch> FetchAsync(
        HttpClient http,
        ExchangeApiConnectionSettings settings,
        ConnectorDescriptor descriptor,
        SettlementPriceQuery query,
        CancellationToken ct)
    {
        if (query is null) throw new MarketDataException("connector_query", "Supply an explicit settlement price query.");
        var baseUri = settings.ValidateAndParseBaseUri();
        var started = ConnectorValidation.UtcNowMicros();

        var products = string.Join(",", query.ProductCodes);
        var queryUri = new Uri($"{baseUri.AbsoluteUri.TrimEnd('/')}/settlements?exchange={Uri.EscapeDataString(query.ExchangeCode)}&date={query.BusinessDate:yyyy-MM-dd}&role={Uri.EscapeDataString(query.Role.ToString())}&products={Uri.EscapeDataString(products)}&limit={query.MaximumRecords}");
        using var req = new HttpRequestMessage(HttpMethod.Get, queryUri);
        req.Headers.Authorization = ConnectorHttpGuard.BasicAuth(settings.ClientId, settings.ClientSecret);

        var (bytes, sha256, receivedAt) = await ConnectorHttpGuard.SendBoundedAsync(
            http, req, settings.MaximumResponseBytes, settings.AllowSyntheticLoopback,
            "connector_authentication", "connector_entitlement", "connector_rate_limit",
            "connector_unavailable", "connector_limit", "connector_proxy_not_permitted", ct);

        var prices = ParseSettlements(bytes, sha256, descriptor.ProviderCode, query.MaximumRecords, query);

        var completed = ConnectorValidation.UtcNowMicros();
        var doc = new ConnectorEvidenceDocument(queryUri.AbsoluteUri, receivedAt, sha256, "application/json",
            settings.AllowSyntheticLoopback ? "synthetic_loopback_http" : "http_response", bytes.Length);
        var inputSha = ConnectorValidation.CanonicalJsonSha256(new
        {
            query.RequestId, query.ExchangeCode,
            businessDate = query.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            role = query.Role.ToString(), query.ProductCodes, query.MaximumRecords
        });
        var outputSha = ComputeSettlementsOutputSha(prices);
        var receipt = new ConnectorBatchReceipt(
            ConnectorBatchReceipt.IntakeSchema, descriptor.ConnectorId, descriptor.ProviderCode,
            descriptor.ProvenanceKind, query.RequestId, started, completed, inputSha, outputSha, [doc], tradingEnabled: false);

        return new(receipt, prices);
    }

    public static SettlementPriceBatch ParseRetainedDocument(
        Guid requestId,
        string providerCode,
        string connectorId,
        string fileName,
        string rawPayload,
        int maximumRecords = 500)
    {
        if (requestId == Guid.Empty)
            throw new MarketDataException("exchange_intake_input", "Supply a non-empty requestId.");
        if (!ConnectorValidation.IsCode(providerCode) || !ConnectorValidation.IsCode(connectorId))
            throw new MarketDataException("exchange_intake_input", "Supply valid providerCode and connectorId codes.");
        var started = ConnectorValidation.UtcNowMicros();
        var (safeFile, sourceUri, bytes, sha256) = ConnectorHttpGuard.ValidateRetainedDocument(fileName, rawPayload);
        var receivedAt = ConnectorValidation.UtcNowMicros();
        var prices = ParseSettlements(bytes, sha256, providerCode, maximumRecords, scopeQuery: null);
        if (prices.IsEmpty)
            throw new MarketDataException("connector_response", "Settlement file must contain at least one settlement record.");
        var completed = ConnectorValidation.UtcNowMicros();
        var doc = new ConnectorEvidenceDocument(sourceUri, receivedAt, sha256, "application/json", "operator_retained_file", bytes.Length);
        var inputSha = ConnectorValidation.CanonicalJsonSha256(new
        {
            requestId, providerCode, connectorId, fileName = safeFile, documentSha256 = sha256, maximumRecords
        });
        var outputSha = ComputeSettlementsOutputSha(prices);
        var receipt = new ConnectorBatchReceipt(
            ConnectorBatchReceipt.IntakeSchema, connectorId, providerCode,
            ConnectorProvenanceKind.OperatorRetainedFile, requestId, started, completed, inputSha, outputSha, [doc], tradingEnabled: false);
        return new(receipt, prices);
    }

    private static ImmutableArray<CapturedSettlementPrice> ParseSettlements(
        byte[] bytes,
        string sha256,
        string providerCode,
        int maximumRecords,
        SettlementPriceQuery? scopeQuery)
    {
        using var json = ConnectorHttpGuard.ParseStrictJson(bytes, "connector_response");
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("settlements", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new MarketDataException("connector_response", "Settlement payload must be a JSON object with a 'settlements' array.");

        var allowedProducts = scopeQuery?.ProductCodes.ToHashSet(StringComparer.Ordinal);
        var prices = ImmutableArray.CreateBuilder<CapturedSettlementPrice>();
        foreach (var row in arr.EnumerateArray())
        {
            if (prices.Count >= maximumRecords)
                throw new MarketDataException("connector_limit", "Settlement payload exceeded the requested record limit.");
            if (row.ValueKind != JsonValueKind.Object)
                throw new MarketDataException("connector_response", "Settlement entry must be a JSON object.");

            var exchange = ConnectorHttpGuard.RequiredString(row, "exchangeCode", "connector_response");
            var product = ConnectorHttpGuard.RequiredString(row, "productCode", "connector_response");
            if (scopeQuery is not null && (exchange != scopeQuery.ExchangeCode || !allowedProducts!.Contains(product)))
                throw new MarketDataException("connector_response", $"Settlement row {exchange}/{product} is outside the requested scope.");

            var contract = ConnectorHttpGuard.RequiredString(row, "contractCode", "connector_response");
            var maturity = ConnectorHttpGuard.RequiredString(row, "maturityPeriod", "connector_response");
            var kind = ParseEnum<ExecutionInstrumentKind>(ConnectorHttpGuard.RequiredString(row, "instrumentKind", "connector_response"));
            ExecutionOptionRight? right = ConnectorHttpGuard.OptionalString(row, "optionRight", "connector_response") is { } rText
                ? ParseEnum<ExecutionOptionRight>(rText) : null;
            var strike = ConnectorHttpGuard.OptionalDecimal(row, "strikePrice", "connector_response");

            if (!DateOnly.TryParseExact(ConnectorHttpGuard.RequiredString(row, "businessDate", "connector_response"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var bizDate) ||
                (scopeQuery is not null && bizDate != scopeQuery.BusinessDate))
                throw new MarketDataException("connector_response", "Settlement businessDate is invalid or does not match the requested date.");

            DateTimeOffset? observedAtUtc = ConnectorHttpGuard.OptionalString(row, "observedAtUtc", "connector_response") is { } obsText
                ? ConnectorValidation.ParseStrictUtc(obsText, "connector_response")
                : null;

            var role = ParseEnum<ObservationRole>(ConnectorHttpGuard.RequiredString(row, "role", "connector_response"));
            if (scopeQuery is not null && role != scopeQuery.Role)
                throw new MarketDataException("connector_response", "Settlement observation role does not match the requested role.");

            var state = ParseEnum<PublicationState>(ConnectorHttpGuard.RequiredString(row, "publicationState", "connector_response"));
            var rev = ConnectorHttpGuard.RequiredPositiveInt(row, "revisionNumber", "connector_response");
            var price = ConnectorHttpGuard.RequiredDecimal(row, "price", "connector_response");
            var rawCurrency = ConnectorHttpGuard.RequiredString(row, "currencyCode", "connector_response");
            var unit = ConnectorHttpGuard.RequiredString(row, "quoteUnitCode", "connector_response");
            RegionalMarketIntakeParsers.RejectAmbiguousTherm(unit, "connector_response");
            var rawMultiplier = ConnectorHttpGuard.RequiredDecimal(row, "quoteMultiplier", "connector_response");
            var (currency, multiplier) = RegionalMarketIntakeParsers.ResolveQuoteCurrencyAndMultiplier(
                rawCurrency, rawMultiplier, requireExplicitMultiplier: true, "connector_response");
            var volume = ConnectorHttpGuard.OptionalDecimal(row, "volume", "connector_response");
            var openInterest = ConnectorHttpGuard.OptionalDecimal(row, "openInterest", "connector_response");

            prices.Add(new(providerCode, exchange, product, contract, maturity, kind, right, strike,
                bizDate, observedAtUtc, role, state, rev, price, currency, unit, multiplier, volume, openInterest, sha256));
        }
        return prices.ToImmutable();
    }

    internal static string ComputeSettlementsOutputSha(ImmutableArray<CapturedSettlementPrice> prices) =>
        ConnectorValidation.CanonicalJsonSha256(prices.Select(p => new
        {
            p.IdentityKey,
            p.MaturityPeriod,
            kind = p.InstrumentKind.ToString(),
            right = p.OptionRight?.ToString(),
            strike = p.StrikePrice?.ToString(),
            observedAtUtc = p.ObservedAtUtc is { } o ? ConnectorValidation.FormatUtc(o) : null,
            publicationState = p.PublicationState.ToString(),
            price = p.Price.ToString(),
            p.CurrencyCode,
            p.QuoteUnitCode,
            quoteMultiplier = p.QuoteMultiplier.ToString(),
            volume = p.Volume?.ToString(),
            openInterest = p.OpenInterest?.ToString()
        }));

    private static TEnum ParseEnum<TEnum>(string text) where TEnum : struct, Enum =>
        text.Length > 0 && char.IsAsciiLetter(text[0]) && Enum.TryParse<TEnum>(text, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new MarketDataException("connector_response", $"Unsupported value for {typeof(TEnum).Name}.");
}

public sealed class CmeSettlementPriceAdapter : IMarketSettlementConnector
{
    public const string ProtocolVersion = "cme_settlement_clean_room_v1";
    private readonly HttpClient http;
    private readonly ExchangeApiConnectionSettings settings;

    public ConnectorDescriptor Descriptor { get; }

    public CmeSettlementPriceAdapter(HttpClient http, ExchangeApiConnectionSettings settings, string connectorId = "cme_settlement_prices")
    {
        this.http = http ?? throw new MarketDataException("connector_configuration", "Supply an explicit HttpClient.");
        this.settings = settings ?? throw new MarketDataException("connector_configuration", "Supply explicit CME settlement settings.");
        Descriptor = new("CME", connectorId, ProtocolVersion, [ConnectorCapability.SettlementPrices], settings.Provenance,
            requiresEntitlement: !settings.AllowSyntheticLoopback,
            "Clean-room CME settlement price intake adapter. Grants no CME Group market data redistribution rights.");
    }

    public Task<SettlementPriceBatch> FetchSettlementsAsync(SettlementPriceQuery query, CancellationToken ct) =>
        ExchangeSettlementFeedClient.FetchAsync(http, settings, Descriptor, query, ct);
}

public sealed class IceSettlementPriceAdapter : IMarketSettlementConnector
{
    public const string ProtocolVersion = "ice_settlement_clean_room_v1";
    private readonly HttpClient http;
    private readonly ExchangeApiConnectionSettings settings;

    public ConnectorDescriptor Descriptor { get; }

    public IceSettlementPriceAdapter(HttpClient http, ExchangeApiConnectionSettings settings, string connectorId = "ice_settlement_prices")
    {
        this.http = http ?? throw new MarketDataException("connector_configuration", "Supply an explicit HttpClient.");
        this.settings = settings ?? throw new MarketDataException("connector_configuration", "Supply explicit ICE settlement settings.");
        Descriptor = new("ICE", connectorId, ProtocolVersion, [ConnectorCapability.SettlementPrices], settings.Provenance,
            requiresEntitlement: !settings.AllowSyntheticLoopback,
            "Clean-room ICE settlement price intake adapter. Grants no ICE market data redistribution rights.");
    }

    public Task<SettlementPriceBatch> FetchSettlementsAsync(SettlementPriceQuery query, CancellationToken ct) =>
        ExchangeSettlementFeedClient.FetchAsync(http, settings, Descriptor, query, ct);
}

internal static class SyntheticProxyQueryHelper
{
    public static Dictionary<string, string> ParseQuery(Uri? uri)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var raw = uri?.Query;
        if (string.IsNullOrEmpty(raw)) return map;
        foreach (var part in raw.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            map[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return map;
    }

    public static DateOnly ResolveDate(Dictionary<string, string> query, DateOnly fallback) =>
        query.TryGetValue("date", out var text) &&
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : fallback;

    public static DateOnly ResolveFromDate(Dictionary<string, string> query, DateOnly fallback) =>
        query.TryGetValue("from", out var text) &&
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? DateOnly.FromDateTime(parsed.UtcDateTime)
            : fallback;

    public static bool TryNextMonth(DateOnly bizDate, out DateOnly next)
    {
        if (bizDate.Year >= 9999 && bizDate.Month == 12)
        {
            next = default;
            return false;
        }
        next = bizDate.AddMonths(1);
        return true;
    }
}

public sealed class SyntheticCmeSettlementProxyHandler : HttpMessageHandler
{
    private readonly int revisionNumber;

    public SyntheticCmeSettlementProxyHandler(int revisionNumber = 1)
    {
        if (revisionNumber is < 1 or > 2)
            throw new MarketDataException("connector_configuration", "Synthetic CME settlement proxy supports revision 1 or 2.");
        this.revisionNumber = revisionNumber;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (request.Headers.Authorization is null)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var q = SyntheticProxyQueryHelper.ParseQuery(request.RequestUri);
        var bizDate = SyntheticProxyQueryHelper.ResolveDate(q, new DateOnly(2040, 11, 15));
        if (!SyntheticProxyQueryHelper.TryNextMonth(bizDate, out var maturity))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        var role = q.TryGetValue("role", out var r) && r is "DailySettlement" or "FinalContractSettlement" or "IndexFixing"
            ? r : "DailySettlement";
        var matPeriod = maturity.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var matCode = maturity.ToString("yyyyMM", CultureInfo.InvariantCulture);
        var dateText = bizDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var requestedProducts = q.TryGetValue("products", out var pList) && !string.IsNullOrWhiteSpace(pList)
            ? pList.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal)
            : null;

        var rows = new List<object>();
        if (requestedProducts is null || requestedProducts.Contains("SYN_NG"))
        {
            rows.Add(new
            {
                exchangeCode = "NYMEX", productCode = "SYN_NG", contractCode = $"SYN_NG_{matCode}",
                maturityPeriod = matPeriod, instrumentKind = "Future", businessDate = dateText,
                role, publicationState = "Final", revisionNumber,
                price = revisionNumber == 1 ? "3.275" : "3.295",
                currencyCode = "USD", quoteUnitCode = "MMBtu", quoteMultiplier = "1", volume = "1420", openInterest = "38000"
            });
        }
        if (requestedProducts is null || requestedProducts.Contains("SYN_CL"))
        {
            rows.Add(new
            {
                exchangeCode = "NYMEX", productCode = "SYN_CL", contractCode = $"SYN_CL_{matCode}",
                maturityPeriod = matPeriod, instrumentKind = "Future", businessDate = dateText,
                role, publicationState = "Final", revisionNumber,
                price = revisionNumber == 1 ? "71.40" : "71.85",
                currencyCode = "USD", quoteUnitCode = "bbl", quoteMultiplier = "1", volume = "9800", openInterest = "112000"
            });
        }

        var payload = JsonSerializer.Serialize(new { settlements = rows });
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        response.Headers.Add(ConnectorHttpGuard.SyntheticProxyHeader, "true");
        return Task.FromResult(response);
    }
}

public sealed class SyntheticIceSettlementProxyHandler : HttpMessageHandler
{
    private readonly int revisionNumber;

    public SyntheticIceSettlementProxyHandler(int revisionNumber = 1)
    {
        if (revisionNumber is < 1 or > 2)
            throw new MarketDataException("connector_configuration", "Synthetic ICE settlement proxy supports revision 1 or 2.");
        this.revisionNumber = revisionNumber;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (request.Headers.Authorization is null)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var q = SyntheticProxyQueryHelper.ParseQuery(request.RequestUri);
        var bizDate = SyntheticProxyQueryHelper.ResolveDate(q, new DateOnly(2040, 11, 15));
        if (!SyntheticProxyQueryHelper.TryNextMonth(bizDate, out var maturity))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        var role = q.TryGetValue("role", out var r) && r is "DailySettlement" or "FinalContractSettlement" or "IndexFixing"
            ? r : "FinalContractSettlement";
        var matPeriod = maturity.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var matCode = maturity.ToString("yyyyMM", CultureInfo.InvariantCulture);
        var dateText = bizDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var requestedProducts = q.TryGetValue("products", out var pList) && !string.IsNullOrWhiteSpace(pList)
            ? pList.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal)
            : null;

        var rows = new List<object>();
        if (requestedProducts is null || requestedProducts.Contains("SYN_H"))
        {
            rows.Add(new
            {
                exchangeCode = "IFED", productCode = "SYN_H", contractCode = $"SYN_H_{matCode}",
                maturityPeriod = matPeriod, instrumentKind = "Future", businessDate = dateText,
                role, publicationState = "Final", revisionNumber,
                price = revisionNumber == 1 ? "3.185" : "3.215",
                currencyCode = "USD", quoteUnitCode = "MMBtu", quoteMultiplier = "1", volume = "610", openInterest = "14500"
            });
        }

        var payload = JsonSerializer.Serialize(new { settlements = rows });
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        response.Headers.Add(ConnectorHttpGuard.SyntheticProxyHeader, "true");
        return Task.FromResult(response);
    }
}

public sealed class RegionalSettlementPriceAdapter : IMarketSettlementConnector
{
    public const string ProtocolVersion = "regional_settlement_clean_room_v1";
    private readonly HttpClient http;
    private readonly ExchangeApiConnectionSettings settings;

    public ConnectorDescriptor Descriptor { get; }

    public RegionalSettlementPriceAdapter(
        HttpClient http,
        ExchangeApiConnectionSettings settings,
        string providerCode,
        string connectorId)
    {
        this.http = http ?? throw new MarketDataException("connector_configuration", "Supply an explicit HttpClient.");
        this.settings = settings ?? throw new MarketDataException("connector_configuration", "Supply explicit regional settlement settings.");
        Descriptor = new(providerCode, connectorId, ProtocolVersion, [ConnectorCapability.SettlementPrices], settings.Provenance,
            requiresEntitlement: !settings.AllowSyntheticLoopback,
            $"Clean-room {providerCode} regional settlement intake adapter. Grants no exchange or market-operator redistribution rights.");
    }

    public Task<SettlementPriceBatch> FetchSettlementsAsync(SettlementPriceQuery query, CancellationToken ct) =>
        ExchangeSettlementFeedClient.FetchAsync(http, settings, Descriptor, query, ct);
}

/// <summary>
/// Local synthetic loopback proxy for Canadian (AECO CAD/GJ) and European (UK NBP GBp/therm_ec × 0.01,
/// Dutch TTF EUR/MWh, EEX Power EUR/MWh) settlement &amp; index testing only.
/// </summary>
public sealed class SyntheticRegionalSettlementProxyHandler : HttpMessageHandler
{
    private readonly string venue;
    private readonly int revisionNumber;

    public SyntheticRegionalSettlementProxyHandler(string venue, int revisionNumber = 1)
    {
        if (venue is not ("NGX_SYNTH" or "ICE_EU_SYNTH" or "EEX_SYNTH"))
            throw new MarketDataException("connector_configuration", "Synthetic regional settlement proxy supports venue NGX_SYNTH, ICE_EU_SYNTH or EEX_SYNTH.");
        if (revisionNumber is < 1 or > 2)
            throw new MarketDataException("connector_configuration", "Synthetic regional settlement proxy supports revision 1 or 2.");
        this.venue = venue;
        this.revisionNumber = revisionNumber;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (request.Headers.Authorization is null)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var q = SyntheticProxyQueryHelper.ParseQuery(request.RequestUri);
        var bizDate = SyntheticProxyQueryHelper.ResolveDate(q, new DateOnly(2040, 11, 15));
        if (!SyntheticProxyQueryHelper.TryNextMonth(bizDate, out var maturity))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        var role = q.TryGetValue("role", out var r) && r is "DailySettlement" or "FinalContractSettlement" or "IndexFixing"
            ? r : "DailySettlement";
        var matPeriod = maturity.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var matCode = maturity.ToString("yyyyMM", CultureInfo.InvariantCulture);
        var dateText = bizDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var requestedProducts = q.TryGetValue("products", out var pList) && !string.IsNullOrWhiteSpace(pList)
            ? pList.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal)
            : null;

        var rows = new List<object>();
        if (venue == "NGX_SYNTH" && (requestedProducts is null || requestedProducts.Contains("SYN_AECO")))
        {
            rows.Add(new
            {
                exchangeCode = "NGX_SYNTH", productCode = "SYN_AECO", contractCode = $"SYN_AECO_{matCode}",
                maturityPeriod = matPeriod, instrumentKind = "Future", businessDate = dateText,
                role, publicationState = "Final", revisionNumber,
                price = revisionNumber == 1 ? "2.85" : "2.90",
                currencyCode = "CAD", quoteUnitCode = "GJ", quoteMultiplier = "1", volume = "1850", openInterest = "24000"
            });
        }
        else if (venue == "ICE_EU_SYNTH")
        {
            if (requestedProducts is null || requestedProducts.Contains("SYN_NBP"))
            {
                rows.Add(new
                {
                    exchangeCode = "ICE_EU_SYNTH", productCode = "SYN_NBP", contractCode = $"SYN_NBP_{matCode}",
                    maturityPeriod = matPeriod, instrumentKind = "Future", businessDate = dateText,
                    role, publicationState = "Final", revisionNumber,
                    price = revisionNumber == 1 ? "82.50" : "83.25",
                    currencyCode = "GBp", quoteUnitCode = "therm_ec", quoteMultiplier = "0.01", volume = "3200", openInterest = "45000"
                });
            }
            if (requestedProducts is null || requestedProducts.Contains("SYN_TTF"))
            {
                rows.Add(new
                {
                    exchangeCode = "ICE_EU_SYNTH", productCode = "SYN_TTF", contractCode = $"SYN_TTF_{matCode}",
                    maturityPeriod = matPeriod, instrumentKind = "Future", businessDate = dateText,
                    role, publicationState = "Final", revisionNumber,
                    price = revisionNumber == 1 ? "34.75" : "35.10",
                    currencyCode = "EUR", quoteUnitCode = "MWh", quoteMultiplier = "1", volume = "5100", openInterest = "88000"
                });
            }
        }
        else if (venue == "EEX_SYNTH" && (requestedProducts is null || requestedProducts.Contains("SYN_DE_BASE")))
        {
            rows.Add(new
            {
                exchangeCode = "EEX_SYNTH", productCode = "SYN_DE_BASE", contractCode = $"SYN_DE_BASE_{matCode}",
                maturityPeriod = matPeriod, instrumentKind = "Future", businessDate = dateText,
                role, publicationState = "Final", revisionNumber,
                price = revisionNumber == 1 ? "78.40" : "79.15",
                currencyCode = "EUR", quoteUnitCode = "MWh", quoteMultiplier = "1", volume = "2400", openInterest = "41000"
            });
        }

        var payload = JsonSerializer.Serialize(new { settlements = rows });
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        response.Headers.Add(ConnectorHttpGuard.SyntheticProxyHeader, "true");
        return Task.FromResult(response);
    }
}
