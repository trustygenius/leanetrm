using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.Api.Modules;

namespace OpenEtrm.Api.Power;

internal sealed class PowerCliCollection : IProductCliContribution
{
    public string Command => "--collect-power";
    public async Task<int?> RunAsync(string[] args) => await PowerCollection.Run(args);
}

internal sealed class PowerCliDayCalendar : IProductCliContribution
{
    public string Command => "--render-power-days";
    public Task<int?> RunAsync(string[] args)
    {
        if (args.Length != 2) return Task.FromResult<int?>(null);
        PowerDayCalendar.Run(args[0], args[1]);
        return Task.FromResult<int?>(0);
    }
}

internal sealed class PowerReferenceTables : IProductReferenceTableContribution
{
    public string Key => "power";
    public ImmutableArray<ProductReferenceTableSpec> Tables { get; } =
    [
        new("iso_markets", "code", OptionalInLegacyCatalogs: true)
    ];
}

internal sealed class PowerCollectionJobs : IProductCollectionJobContribution
{
    public string Key => "power";

    public async Task<JsonNode?> ReadDirectoryAsync(NpgsqlConnection connection, int collectionPage, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection, "SELECT power_data.job_directory($1)::text", collectionPage);
        return JsonNode.Parse((string)(await command.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> UpdateAsync(NpgsqlConnection connection, CollectionJobUpdate request, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection, "SELECT power_data.update_job($1::jsonb)::text",
            JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        return JsonSerializer.Deserialize<JsonElement>((string)(await command.ExecuteScalarAsync(ct))!);
    }
}

internal sealed class PowerPageReports : IProductPageReportContribution
{
    public string Key => "power";

    private static PageReportRegistration Unsupported(string id, string name, bool blotter = false) =>
        new(id, null, [], name, Navigable: true, IsBlotterPage: blotter);

    public ImmutableArray<PageReportRegistration> Pages { get; } =
    [
        // The inspected PPA is the Blotter's trade view of it; its target opens it in the Blotter.
        new("ppa", "read_trades", ["trades.trade_v1", "trades.ppa_book_v1"], "PPA bookings",
            Navigable: false,
            IsBlotterPage: false,
            ShowsFilter: static call => call.Arguments is not TradeArguments { InstrumentType: not "ppa" } and not TradeArguments { Revision: null }),
        Unsupported("blotter_new_ppa", "New PPA", blotter: true),
        Unsupported("blotter_new_heat_rate_call", "New heat-rate call option", blotter: true),
        Unsupported("blotter_new_rec", "New REC forward", blotter: true),
        Unsupported("blotter_new_ftr", "New ISO FTR/CRR obligation", blotter: true),
        Unsupported("blotter_iso_ftr", "Saved ISO FTR/CRR obligation", blotter: true),
        Unsupported("blotter_operating_right", "Saved operating right", blotter: true),
        Unsupported("blotter_rec_forward", "Saved REC forward", blotter: true),
        Unsupported("physical_power", "Operating facilities"),
        Unsupported("rec_inventory", "REC inventory"),
        Unsupported("iso_markets", "ISO markets & nodes"),
        Unsupported("iso_auctions", "ISO LMPs & auctions")
    ];
}

internal sealed class PowerAssistantOperations : IProductAssistantOperationContribution
{
    public string Key => "power";

    public ImmutableArray<AssistantOperationSpec> Operations { get; } =
    [
        new("power_tous", "ReadMarketData", true, "!tou-products power/catalog power/preview power/settlement"),
        new("power_tous", "WriteMarketDefinitions", true, "", "tou-products/save"),
        new("power_tous", "SealMarketDefinitions", true, "", "tou-products/publish"),
        new("delivery_prices", "ReadMarketData", true, "!power-imports power-imports/period power-imports/history"),
        new("interval_curves", "ReadMarketData", true, "ppa/quantities ppa/capacity ppa/profile"),
        new("ppa", "ReadTrades|ReadMarketData", true, "!ppa/frames ppa/catalog ppa/directory ppa/editor ppa/legs ppa/validate ppa/preview ppa/inspect ppa/break-even ppa/status"),
        new("ppa", "ProposeSettlementDeterminations|ReadTrades|ReadMarketData", true, "settlement/payment-lineages/read settlement/ppa/preview", "settlement/payment-lineages/plan"),
        new("ppa", "BookTrade|ReadTrades|ReadMarketData", true, "", "ppa/book"),
        new("ppa", "AmendTrade|ReadTrades|ReadMarketData", true, "", "ppa/amend ppa/terminate")
    ];

    public bool? NeedsFinancialContext(AssistantOperation operation)
    {
        if (operation.Page == "ppa")
            return operation.Path is not ("ppa/frames" or "ppa/status");
        if (operation.Path is "power/catalog" or "power/preview" or "power/settlement")
            return true;
        return null;
    }
}
