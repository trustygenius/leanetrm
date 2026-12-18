using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;

namespace OpenEtrm.Api;

// ISO component sources linked to a collection job share its attempt, window and request pacing.
public static class PowerComponentCollection
{
    // Null when the job has no linked component sources; otherwise one payload item per source.
    public static async Task<object[]?> Fetch(NpgsqlConnection connection,PowerPriceClient client,Guid job,DateOnly first,DateOnly last,CancellationToken ct)
    {
        await using var command=ScheduleStore.Command(connection,"SELECT power_data.component_source_config($1)::text",job);
        using var sources=JsonDocument.Parse((string)(await command.ExecuteScalarAsync(ct))!);
        if(sources.RootElement.GetArrayLength()==0)return null;
        var payload=new List<object>();
        foreach(var source in sources.RootElement.EnumerateArray())
        {
            var contract=Contract(source);
            var clock=PublishedClocks.Resolve([source.GetProperty("clockCapture")],ReferenceClockJson.Read(source.GetProperty("clock")));
            var rows=await client.FetchComponents(source.GetProperty("dataset").GetString()!,source.GetProperty("market").GetString()!,
                source.GetProperty("point").GetString()!,source.GetProperty("minutes").GetInt32(),first,last,clock,contract,ct);
            payload.Add(new {componentSourceId=source.GetProperty("id").GetGuid(),rows=rows.Select(Row).ToArray()});
        }
        return payload.ToArray();
    }

    // The sealed market contract exactly as recorded: its cadence, decomposition and sum tolerance.
    public static IsoMarketContract Contract(JsonElement source)
    {
        var row=source.GetProperty("contract");
        var revision=new ReferenceRevision(row.GetProperty("catalog_id").GetGuid(),row.GetProperty("revision_id").GetGuid());
        if(revision.CatalogId!=source.GetProperty("isoReferenceCatalogId").GetGuid()||revision.RevisionId!=source.GetProperty("isoReferenceRevisionId").GetGuid()||
            row.GetProperty("code").GetString()!=source.GetProperty("isoMarketCode").GetString()||
            row.GetProperty("currency_code").GetString()!=source.GetProperty("currencyCode").GetString()||
            row.GetProperty("energy_quantity_code").GetString()!=source.GetProperty("quantityCode").GetString())
            throw new MarketDataException("power_import","The component source does not match its sealed ISO market contract.");
        ReferenceKey Key(string name)=>new(revision,row.GetProperty(name).GetString()!);
        var fmm=row.GetProperty("rt_fmm_minutes");
        return new IsoMarketContract(revision,row.GetProperty("code").GetString()!,row.GetProperty("name").GetString()!,
            Key("clock_code"),Key("currency_code"),Key("energy_quantity_code"),Key("power_quantity_code"),Key("holiday_calendar_code"),
            row.GetProperty("da_settlement_minutes").GetInt32(),row.GetProperty("rt_physical_settlement_minutes").GetInt32(),
            fmm.ValueKind==JsonValueKind.Null?null:fmm.GetInt32(),
            IsoMarketContract.ParseVirtualRtBasis(row.GetProperty("rt_virtual_settlement_basis").GetString()!),
            IsoMarketContract.ParseLmpStructure(row.GetProperty("lmp_structure").GetString()!),
            row.GetProperty("congestion_payoff_sign").GetInt32(),
            IsoMarketContract.ParseFtrSettlementMeasure(row.GetProperty("ftr_settlement_measure").GetString()!),
            row.GetProperty("ftr_supports_options").GetBoolean(),
            IsoMarketContract.ParseFtrBillingStyle(row.GetProperty("ftr_billing_style").GetString()!),
            IsoMarketContract.ParseCapacityMarketKind(row.GetProperty("capacity_market_kind").GetString()!),
            ExactDecimal.Parse(row.GetProperty("lmp_sum_tolerance").GetString()!));
    }

    public static object Row(IsoLmpIntervalComponents row)=>new
    {
        startsAtUtc=Utc(row.Start),endsAtUtc=Utc(row.End),
        totalLmp=row.TotalLmp?.Value.ToString(),energyComponent=row.EnergyComponent?.Value.ToString(),
        congestionComponent=row.CongestionComponent?.Value.ToString(),lossComponent=row.MarginalLossComponent?.Value.ToString(),
        settlementPointPrice=row.SettlementPointPrice?.Value.ToString(),providerRevision=row.ProviderRevision,
    };

    static string Utc(DateTimeOffset value)=>value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture);
}
