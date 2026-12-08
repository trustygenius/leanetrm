using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Connectors;

namespace OpenEtrm.Api.Connectors;

/// <summary>
/// Wraps the existing PJM/ERCOT PowerPriceClient behind the unified IIntervalPriceConnector interface
/// so additional ISO/RTO feeds (CAISO, MISO, NYISO, ISO-NE, SPP) can share one clean domain contract.
/// </summary>
public sealed class IsoPowerIntervalConnector : IIntervalPriceConnector
{
    private readonly PowerPriceClient client;
    private readonly PowerProviderSettings settings;

    public ConnectorDescriptor Descriptor { get; }

    public IsoPowerIntervalConnector(
        HttpClient http,
        Func<Task> requestSlot,
        PowerProviderSettings settings,
        int pageSize,
        int maximumRows,
        ConnectorProvenanceKind provenanceKind = ConnectorProvenanceKind.OfficialExchangeApi)
    {
        this.settings = settings ?? throw new MarketDataException("connector_configuration", "Supply explicit power provider settings.");
        if (!ConnectorValidation.IsCode(settings.Provider))
            throw new MarketDataException("connector_configuration", "Supply a valid ISO/RTO provider code.");
        if (provenanceKind is not (ConnectorProvenanceKind.OfficialExchangeApi or ConnectorProvenanceKind.SyntheticProxy))
            throw new MarketDataException("connector_configuration", "HTTP ISO interval connector supports only OfficialExchangeApi or SyntheticProxy provenance.");
        var allowLoopback = provenanceKind == ConnectorProvenanceKind.SyntheticProxy;
        ConnectorHttpGuard.ValidateEndpointUri(settings.BaseUrl, allowLoopback, "connector_configuration", requireHttpsAlways: true);
        if (!string.IsNullOrWhiteSpace(settings.TokenUrl))
            ConnectorHttpGuard.ValidateEndpointUri(settings.TokenUrl, allowLoopback, "connector_configuration", requireHttpsAlways: true);

        client = new PowerPriceClient(http, requestSlot, settings, pageSize, maximumRows);
        Descriptor = new(
            settings.Provider,
            $"iso_interval_{settings.Provider.ToLowerInvariant()}",
            "power_import_v1",
            [ConnectorCapability.IntervalPrices],
            provenanceKind,
            requiresEntitlement: provenanceKind == ConnectorProvenanceKind.OfficialExchangeApi,
            "Unified ISO/RTO interval price connector over PowerPriceClient. Grants no ISO/RTO data rights.");
    }

    public async Task<IntervalPriceBatch> FetchIntervalsAsync(IntervalPriceQuery query, CancellationToken ct)
    {
        if (query is null) throw new MarketDataException("connector_query", "Supply an explicit interval price query.");
        if (!string.Equals(query.MarketOperator, settings.Provider, StringComparison.Ordinal))
            throw new MarketDataException("connector_query", $"Connector serves {settings.Provider}, not {query.MarketOperator}.");

        var started = ConnectorValidation.UtcNowMicros();
        var rows = await client.Fetch(query.Dataset, query.Market, query.PricingPoint, query.IntervalMinutes,
            query.FromDate, query.ThroughDate, query.Clock, query.Unit, ct);
        var completed = ConnectorValidation.UtcNowMicros();

        var intervals = rows.Select(r => new CapturedIntervalPrice(r.Start, r.End, r.Price, r.Revision)).ToImmutableArray();
        var inputSha = ConnectorValidation.CanonicalJsonSha256(new
        {
            query.RequestId, query.MarketOperator, query.Dataset, query.Market, query.PricingPoint, query.IntervalMinutes,
            fromDate = query.FromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            throughDate = query.ThroughDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        });
        var outputSha = ConnectorValidation.CanonicalJsonSha256(intervals.Select(i => new
        {
            startUtc = ConnectorValidation.FormatUtc(i.StartUtc),
            endUtc = ConnectorValidation.FormatUtc(i.EndUtc),
            price = i.Price.Value.ToString(),
            i.Revision
        }));
        // PowerPriceClient streams pages internally without retaining raw wire bytes; keep Documents empty rather than fabricating a 0-byte document hash.
        var receipt = new ConnectorBatchReceipt(
            ConnectorBatchReceipt.IntakeSchema, Descriptor.ConnectorId, Descriptor.ProviderCode,
            Descriptor.ProvenanceKind, query.RequestId, started, completed, inputSha, outputSha, [], tradingEnabled: false);

        return new(receipt, intervals);
    }
}
