using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.Api.Modules;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api.Power;

// D570 Stage 1 Power product module: composes the Power families
// (iso_markets, rec_forward, heat_rate_call, operating_right, ppa, power_infrastructure)
// behind Core's ProductModuleRegistry.
internal sealed class PowerModule : IProductModule
{
    public const string ModuleKey = "power";
    public string Id => ModuleKey;
    public string DisplayName => "Power";

    public ImmutableArray<IProductFamily> Families { get; }

    public ImmutableArray<IProductCliContribution> CliCommands { get; } = [new PowerCliCollection(), new PowerCliDayCalendar()];
    public ImmutableArray<IProductReferenceTableContribution> ReferenceTables { get; } = [new PowerReferenceTables()];
    public ImmutableArray<IProductCollectionJobContribution> CollectionJobs { get; } = [new PowerCollectionJobs()];
    public ImmutableArray<IIntervalActualPriceSource> ActualPriceSources { get; } = [new PowerActualPriceSource()];
    public ImmutableArray<ICustomCurveOperatorContribution> CustomCurveOperators { get; } = [new PowerIntervalCurveOperator()];
    public ImmutableArray<IProductSchedulePreviewContribution> SchedulePreviews { get; } = [new PowerSchedulePreviewContribution()];
    public ImmutableArray<IProductPageReportContribution> PageReports { get; } = [new PowerPageReports()];
    public ImmutableArray<IProductAssistantOperationContribution> AssistantOperations { get; } = [new PowerAssistantOperations()];
    public ImmutableArray<IProductRetainedScheduleContribution> RetainedSchedules { get; } = [new PowerRetainedScheduleContribution()];
    public ImmutableArray<IProductDashboardWidgetContribution> DashboardWidgets { get; } = [new PowerDashboardWidgetContribution()];
    public ImmutableArray<IProductMarginMethodologyContribution> MarginMethodologies { get; } = [new IsoFtrMarginMethodologyContribution()];
    public ImmutableArray<(string Path, long MaxBytes)> RequestBodySizeLimits { get; } =
    [
        ("/api/iso/lmp/import", 4 * 1024 * 1024),
        ("/api/iso/auctions/clearing-prices/import", 4 * 1024 * 1024),
        ("/api/iso/nodes/save", 4 * 1024 * 1024),
        ("/api/iso/ftr/awards/import", 4 * 1024 * 1024),
        ("/api/iso/ftr/awards/book", 4 * 1024 * 1024),
        ("/api/iso/ftr/funding-factors/record", 4 * 1024 * 1024),
        ("/api/iso/generation/record", 4 * 1024 * 1024),
        ("/api/iso/virtuals/awards/import", 4 * 1024 * 1024),
        ("/api/iso/virtuals/awards/book", 4 * 1024 * 1024),
        ("/examples/exchange/api/iso/lmp/import", 4 * 1024 * 1024),
        ("/examples/exchange/api/iso/auctions/clearing-prices/import", 4 * 1024 * 1024),
        ("/examples/exchange/api/iso/nodes/save", 4 * 1024 * 1024),
        ("/examples/exchange/api/iso/ftr/awards/import", 4 * 1024 * 1024),
        ("/examples/exchange/api/iso/ftr/awards/book", 4 * 1024 * 1024),
        ("/examples/exchange/api/iso/ftr/funding-factors/record", 4 * 1024 * 1024),
        ("/examples/exchange/api/iso/generation/record", 4 * 1024 * 1024),
        ("/examples/exchange/api/iso/virtuals/awards/import", 4 * 1024 * 1024),
        ("/examples/exchange/api/iso/virtuals/awards/book", 4 * 1024 * 1024)
    ];

    public PowerModule()
        : this(
        [
            new PowerInfrastructureFamily(),
            new IsoMarketsFamily(),
            new IsoFtrObligationFamily(),
            new IsoFtrOptionFamily(),
            new IsoArrFamily(),
            new IsoVirtualFamily(),
            new IsoGenerationFamily(),
            new PpaFamily(),
            new OperatingRightFamily(),
            new RecForwardFamily(),
            new HeatRateCallFamily()
        ])
    {
    }

    internal PowerModule(ImmutableArray<IProductFamily> families)
    {
        Families = families;
    }

    internal ReadDeliverySupply? DeliverySupply { get; init; }

    public void MapRoutes(ProductRouteHost host)
    {
        PowerRoutes.Map(host);
        IsoGenerationRoutes.Map(host, DeliverySupply);
        ThermalTollDeliveryRoutes.Map(host, DeliverySupply);
    }

    public (int Status, string Code, string Message)? TryMapError(Exception error, PathString apiPath, HttpContext context) => error switch
    {
        PostgresException p when p.MessageText.StartsWith("thermal_toll_delivery_", StringComparison.Ordinal)
            => (p.SqlState == "42501" ? 403 : p.MessageText.EndsWith("_conflict", StringComparison.Ordinal) ? 409 : 422,
                p.MessageText, p.MessageText switch
                {
                    "thermal_toll_delivery_conflict" => "Reload the exclusive link and its current revision, or retry the original command unchanged.",
                    "thermal_toll_delivery_denied" => "Current access to both trades is required.",
                    "thermal_toll_delivery_unlinked" => "No link between these trades is visible at this cutoff.",
                    "thermal_toll_delivery_evidence" => "Provide a covered native interval and evidence of the outage or start.",
                    _ => "Match the whole thermal holder to its covering generation position and supply explicit monthly terms."
                }),
        PostgresException p when p.MessageText.StartsWith("thermal_toll_", StringComparison.Ordinal)
            => (p.SqlState == "42501" ? 403 : p.MessageText.Contains("conflict", StringComparison.Ordinal) || p.MessageText.Contains("stale", StringComparison.Ordinal) ? 409 : 422,
                p.MessageText, ThermalTollExtrinsicStore.Refusal(p.MessageText)),
        PostgresException p when p.MessageText.StartsWith("battery_", StringComparison.Ordinal)
            => (p.SqlState == "42501" ? 403 : p.MessageText.Contains("conflict", StringComparison.Ordinal) || p.MessageText.Contains("stale", StringComparison.Ordinal) ? 409 : 422,
                p.MessageText, BatteryExtrinsicStore.Refusal(p.MessageText)),
        PostgresException p when p.SqlState == "P0001" && p.MessageText == "operating_delivery_lifecycle" && apiPath.StartsWithSegments("/api/physical/power-trades/valuation-policy")
            => (422, p.MessageText, ThermalTollExtrinsicStore.Refusal("operating_delivery_lifecycle")),
        PostgresException p when p.SqlState == "P0001" && p.MessageText == "operating_delivery_lifecycle" && apiPath.StartsWithSegments("/api/physical/power-trades/battery/valuation-policy")
            => (422, p.MessageText, BatteryExtrinsicStore.Refusal("operating_delivery_lifecycle")),
        PostgresException p when p.SqlState == "42501" && p.MessageText == "operating_position_unavailable" && apiPath.StartsWithSegments("/api/physical/power-trades/battery")
            => (403, p.MessageText, BatteryExtrinsicStore.Refusal("operating_position_unavailable")),
        PostgresException p when p.SqlState == "42501" && p.MessageText == "operating_position_unavailable" &&
            (apiPath.StartsWithSegments("/api/physical/power-trades/valuation-policy") || apiPath.StartsWithSegments("/api/physical/power-trades/extrinsic"))
            => (403, p.MessageText, ThermalTollExtrinsicStore.Refusal("operating_position_unavailable")),
        MarketDataException m when m.Code == "operating_position_unavailable"
            => (403, m.Code, m.Message),
        MarketDataException m when m.Code is "rec_request_conflict" or "rec_generation_conflict" or "rec_trade_conflict" or "rec_forward_request_conflict" or "rec_forward_revision_conflict"
            => (409, m.Code, m.Message),
        PostgresException p when p.SqlState == "P0001" && p.MessageText is "rec_request_conflict" or "rec_generation_conflict" or "rec_trade_conflict" or "rec_forward_request_conflict" or "rec_forward_revision_conflict"
            => (409, p.MessageText, "Recover the original certificate command or reload its exact retained revision before recording another fact."),
        PostgresException p when p.SqlState == "P0001" && p.MessageText.StartsWith("rec_", StringComparison.Ordinal)
            => (422, p.MessageText, "Supply exact certificate references, native serial ranges, eligible evidence and explicit future delivery terms."),
        PostgresException p when p.MessageText.StartsWith("heat_rate_call_", StringComparison.Ordinal) || p.MessageText.StartsWith("spread_mark_", StringComparison.Ordinal)
            => (p.SqlState == "42501" ? 403 : p.MessageText.Contains("conflict", StringComparison.Ordinal) || p.MessageText.Contains("stale", StringComparison.Ordinal) ? 409 : 422,
                p.MessageText, HeatRateCallStore.Refusal(p.MessageText)),
        PostgresException p when p.SqlState == "P0001" && p.MessageText is "power_facility_request_conflict" or "power_facility_revision_conflict"
            => (409, p.MessageText, "This facility or request changed. Reload its exact version or recover the original save outcome."),
        PostgresException p when p.SqlState == "P0001" && p.MessageText.StartsWith("power_facility_", StringComparison.Ordinal)
            => (422, p.MessageText, "Choose an available exact facility version and compatible operating parameters under the selected context."),
        PostgresException p when p.SqlState == "P0001" && p.MessageText is "operating_request_conflict" or "operating_right_overlap"
            => (409, p.MessageText, "Recover the original command or select an uncommitted complete operating-right horizon."),
        PostgresException p when p.SqlState == "P0001" && p.MessageText == "operating_booking_clock"
            => (422, p.MessageText, "Select a fixed UTC clock or a published IANA clock for a thermal plan."),
        PostgresException p when p.SqlState == "P0001" && (p.MessageText.StartsWith("operating_booking_", StringComparison.Ordinal) ||
            p.MessageText.StartsWith("operating_schedule", StringComparison.Ordinal) || p.MessageText.StartsWith("operating_battery_", StringComparison.Ordinal) ||
            p.MessageText.StartsWith("operating_thermal_", StringComparison.Ordinal) || p.MessageText.StartsWith("operating_solar_", StringComparison.Ordinal) ||
            p.MessageText is "operating_right_quantity" or "operating_delivery_lifecycle" or "operating_facility_unavailable" or "operating_position_scope" or "operating_position_metadata" or "operating_quantity")
            => (422, p.MessageText, "Supply exact available operating references, a feasible future plan, explicit prices and complete retained Side memberships."),
        MarketDataException m when m.Code == "ppa_conflict" => (409, m.Code, m.Message),
        Exception when context.Items.ContainsKey("iso_write_attempted") && error is (NpgsqlException and not PostgresException) or OperationCanceledException
            => (503, "iso_outcome_unknown", "The ISO market data operation outcome is unknown. Retry the unchanged original request ID or reload the workspace to reconcile."),
        MarketDataException m when m.Code.StartsWith("iso_", StringComparison.Ordinal) || m.Code.StartsWith("ercot_", StringComparison.Ordinal)
            => (m.Code is "iso_denied" or "iso_ftr_denied" or "iso_virtual_denied" or "iso_virtual_unavailable" ? 403 : m.Code.EndsWith("_missing", StringComparison.Ordinal) ? 404 : m.Code.Contains("conflict", StringComparison.Ordinal) || m.Code is "iso_ftr_award_already_booked" or "iso_virtual_award_already_booked" ? 409 : 422, m.Code, m.Message),
        PostgresException p when apiPath.StartsWithSegments("/api/iso") && p.MessageText == "trade_limit_reached"
            => (422, "trade_limit_reached", "This workspace has reached its active trade limit."),
        PostgresException p when p.MessageText == "iso_generation_series_conflict"
            => (409, p.MessageText, "Book a generation position on empty series, then record its readings through that position."),
        PostgresException p when p.MessageText.StartsWith("iso_generation_", StringComparison.Ordinal)
            => (p.SqlState == "42501" ? 403 : p.MessageText.EndsWith("_conflict", StringComparison.Ordinal) ? 409 : 422,
                p.MessageText, IsoGenerationRoutes.Refusal(p.MessageText)),
        PostgresException p when p.MessageText.StartsWith("iso_virtual_", StringComparison.Ordinal)
            => (p.SqlState == "42501" || p.MessageText is "iso_virtual_denied" or "iso_virtual_unavailable" ? 403 : p.SqlState == "P0002" || p.MessageText.EndsWith("_missing", StringComparison.Ordinal) ? 404 : p.SqlState is "40001" or "23505" || p.MessageText.Contains("conflict", StringComparison.Ordinal) || p.MessageText == "iso_virtual_award_already_booked" ? 409 : 422,
                p.MessageText, IsoVirtualStore.Refusal(p.MessageText)),
        PostgresException p when p.MessageText.StartsWith("iso_ftr_", StringComparison.Ordinal) || p.MessageText.StartsWith("iso_arr_", StringComparison.Ordinal) || p.MessageText.StartsWith("ercot_", StringComparison.Ordinal)
            => (p.SqlState == "42501" || p.MessageText is "iso_ftr_denied" or "iso_ftr_unavailable" ? 403 : p.SqlState == "P0002" || p.MessageText.EndsWith("_missing", StringComparison.Ordinal) ? 404 : p.SqlState is "40001" or "23505" || p.MessageText.Contains("conflict", StringComparison.Ordinal) || p.MessageText == "iso_ftr_award_already_booked" ? 409 : 422, p.MessageText, IsoFtrStore.Refusal(p.MessageText)),
        PostgresException p when apiPath.StartsWithSegments("/api/iso") && p.SqlState == "42501"
            => (403, p.MessageText.StartsWith("iso_", StringComparison.Ordinal) ? p.MessageText : "iso_denied", IsoTopologyStore.Refusal("iso_denied")),
        PostgresException p when apiPath.StartsWithSegments("/api/iso") && p.SqlState == "P0002"
            => (404, p.MessageText.StartsWith("iso_", StringComparison.Ordinal) ? p.MessageText : "iso_missing", IsoTopologyStore.Refusal(p.MessageText)),
        PostgresException p when apiPath.StartsWithSegments("/api/iso") && p.SqlState is "40001" or "23505"
            => (409, p.MessageText.StartsWith("iso_", StringComparison.Ordinal) ? p.MessageText : "iso_conflict", IsoTopologyStore.Refusal(p.MessageText)),
        PostgresException p when apiPath.StartsWithSegments("/api/iso") && p.SqlState is "P0001" or "22023" or "23514" or "23503" or "23502" or "22P02" or "22P05" or "22003" or "22007" or "22008" or "55000"
            => (422, p.MessageText.StartsWith("iso_", StringComparison.Ordinal) || p.MessageText.StartsWith("ercot_", StringComparison.Ordinal) ? p.MessageText : "iso_input",
                p.MessageText.StartsWith("iso_virtual_", StringComparison.Ordinal)
                    ? IsoVirtualStore.Refusal(p.MessageText)
                    : p.MessageText.StartsWith("iso_ftr_", StringComparison.Ordinal) || p.MessageText.StartsWith("iso_arr_", StringComparison.Ordinal) || p.MessageText.StartsWith("ercot_", StringComparison.Ordinal)
                    ? IsoFtrStore.Refusal(p.MessageText)
                    : IsoTopologyStore.Refusal(p.MessageText)),
        PostgresException p when p.SqlState == "P0001" && (p.MessageText.StartsWith("power_prefix_", StringComparison.Ordinal) || p.MessageText == "power_location_conflict")
            => (422, p.MessageText, "The activated power output must preserve its declared actual-only history and exact location coverage."),
        PostgresException p when p.SqlState == "P0001" && p.MessageText.StartsWith("power_price_shape_", StringComparison.Ordinal)
            => (422, p.MessageText, "Select a compatible exact hourly shape series and the supported daily-native calibration policy."),
        PostgresException p when p.SqlState == "P0001" && p.MessageText == "ppa_conflict"
            => (409, p.MessageText, "The trade or operation changed. Reconcile its original request or current head."),
        PostgresException p when p.SqlState == "P0001" && p.MessageText.StartsWith("ppa_", StringComparison.Ordinal)
            => (422, p.MessageText, "The PPA operation does not meet its explicit terms, pins, coverage or limits."),
        _ => null
    };

    public (int Status, string Code, string Message)? TryMapFallbackError(Exception error, HttpContext context) => error switch
    {
        Exception when context.Items.ContainsKey("thermal_toll_attempted") && error is (NpgsqlException and not PostgresException) or OperationCanceledException
            => (503, "thermal_toll_outcome_unknown", "The thermal toll valuation policy outcome could not be confirmed. Check status or retry the exact retained request identity."),
        Exception when context.Items.ContainsKey("battery_attempted") && error is (NpgsqlException and not PostgresException) or OperationCanceledException
            => (503, "battery_outcome_unknown", "The battery valuation policy outcome could not be confirmed. Check status or retry the exact retained request identity."),
        Exception when context.Items.ContainsKey("rec_inventory_attempted") && error is NpgsqlException or OperationCanceledException
            => (503, "rec_inventory_outcome_unknown", "The certificate evidence outcome is unknown. Recover the original command before retrying."),
        Exception when context.Items.ContainsKey("rec_trade_attempted") && error is NpgsqlException or OperationCanceledException
            => (503, "rec_trade_outcome_unknown", "The certificate trade outcome is unknown. Recover the original booking command before retrying."),
        Exception when context.Items.ContainsKey("operating_trade_attempted") && error is NpgsqlException or OperationCanceledException
            => (503, "operating_trade_outcome_unknown", "The operating-right outcome is unknown. Recover the original booking command before retrying."),
        Exception when context.Items.ContainsKey("power_facility_attempted") && error is NpgsqlException or OperationCanceledException
            => (503, "power_facility_outcome_unknown", "The facility save outcome is unknown. Recover the original save command before retrying."),
        _ => null
    };
}

internal sealed class PowerInfrastructureFamily : IProductFamily
{
    public string Code => "power_infrastructure";
    public string DisplayName => "Power infrastructure";
    public string ModuleId => PowerModule.ModuleKey;
}

internal sealed class IsoMarketsFamily : IProductFamily
{
    public string Code => "iso_markets";
    public string DisplayName => "ISO markets";
    public string ModuleId => PowerModule.ModuleKey;
}

internal sealed class IsoGenerationFamily : IProductFamily
{
    public string Code => IsoGenerationPortfolio.Type;
    public string DisplayName => "ISO generation";
    public string ModuleId => PowerModule.ModuleKey;
    public string MeasureCode => IsoGenerationPortfolio.Measure;
    public string MeasureLabel => IsoGenerationPortfolio.MeasureLabel;
    public IProductBlotterContribution Blotter { get; } = new IsoGenerationBlotter();
    public IProductPositionContribution Positions { get; } = new IsoGenerationPositions();
    public IProductValuationContribution Valuation { get; } = new IsoGenerationPortfolio();
}

internal sealed class PpaFamily : IProductFamily
{
    public string Code => "ppa";
    public string DisplayName => "Power purchase agreement";
    public string ModuleId => PowerModule.ModuleKey;
    public string? MeasureCode => PortfolioValuation.PpaMeasure;
    public string? MeasureLabel => "Value excluding overdue cash";
    public IProductBlotterContribution? Blotter { get; } = new PpaBlotterContribution();
    public IProductPositionContribution? Positions { get; } = new PpaPositionContribution();
    public IProductValuationContribution? Valuation { get; } = new PpaValuationContribution();
    public IProductScheduleSourceContribution? ScheduleSource { get; } = new PpaScheduleSourceContribution();
    public IProductTradeReadContribution? TradeRead { get; } = new PpaTradeReadContribution();
}

internal sealed class OperatingRightFamily : IProductFamily
{
    public string Code => "operating_right";
    public string DisplayName => "Operating right";
    public string ModuleId => PowerModule.ModuleKey;
    public string? MeasureCode => OperatingPositions.Measure;
    public string? MeasureLabel => OperatingPositions.MeasureLabel;
    public ImmutableArray<(string Code, string Label)> AdditionalMeasures { get; } =
    [
        (OperatingPositions.ExtrinsicMeasure, OperatingPositions.ExtrinsicMeasureLabel),
        (OperatingPositions.BatteryExtrinsicMeasure, OperatingPositions.BatteryExtrinsicMeasureLabel)
    ];
    public string? TradingConvention => TradingBlotter.Convention;
    public bool SupportsCurveMarks => true;
    public IProductBlotterContribution? Blotter { get; } = new OperatingBlotterContribution();
    public IProductPositionContribution? Positions { get; } = new OperatingPositionContribution();
    public IProductValuationContribution? Valuation { get; } = new OperatingValuationContribution();
    public IProductScheduleSourceContribution? ScheduleSource { get; } = new OperatingScheduleSourceContribution();
}

internal sealed class RecForwardFamily : IProductFamily
{
    public string Code => "rec_forward";
    public string DisplayName => "REC forward";
    public string ModuleId => PowerModule.ModuleKey;
    public string? MeasureCode => RecPositions.Measure;
    public string? MeasureLabel => "Certificate contractual PV";
    public string? TradingConvention => RecForwardStore.Convention;
    public IProductBlotterContribution? Blotter { get; } = new RecBlotterContribution();
    public IProductPositionContribution? Positions { get; } = new RecPositionContribution();
    public IProductValuationContribution? Valuation { get; } = new RecValuationContribution();
    public IProductScheduleSourceContribution? ScheduleSource { get; } = new RecScheduleSourceContribution();
}

internal sealed class HeatRateCallFamily : IProductFamily
{
    public string Code => "heat_rate_call";
    public string DisplayName => "Heat-rate call option";
    public string ModuleId => PowerModule.ModuleKey;
    public string? MeasureCode => HeatRateCallPositions.Measure;
    public string? MeasureLabel => HeatRateCallPositions.MeasureLabel;
    public string? TradingConvention => HeatRateCallStore.Convention;
    public bool SupportsCurveMarks => true;
    public IProductBlotterContribution? Blotter { get; } = new HeatRateCallBlotterContribution();
    public IProductPositionContribution? Positions { get; } = new HeatRateCallPositionContribution();
    public IProductValuationContribution? Valuation { get; } = new HeatRateCallValuationContribution();
}

internal sealed class PpaBlotterContribution : IProductBlotterContribution
{
    public string Key => "ppa";
    public int Order => 10;
    public ImmutableArray<string> InstrumentTypes { get; } = ["ppa"];

    public async Task<bool> HasVisibleRevisionsAsync(NpgsqlConnection connection, Guid catalogId, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection,
            "SELECT EXISTS(SELECT 1 FROM trading.ppa_trade_revisions WHERE catalog_id=$1)",
            catalogId);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? throw new PreviewDeniedException());
    }

    public async Task<IBlotterProductRun?> BeginRunAsync(BlotterRunContext context, CancellationToken ct) =>
        await PpaBlotter.Run(context.Connection, context.Database, context.Data, context.Frame, context.BookIds, context.PortfolioIds, ct, trades: context.Trades);

    public Task<ImmutableArray<JsonObject>> ReadPositionAsync(BlotterRunContext context, TradePositionSelection selected, CancellationToken ct) =>
        PpaBlotter.Read(context.Connection, context.Database, context.Data, context.Frame, [], [], ct, selected);
}

internal sealed class OperatingBlotterContribution : IProductBlotterContribution
{
    public string Key => "operating_right";
    public int Order => 100;
    public ImmutableArray<string> InstrumentTypes { get; } = [OperatingPositions.Type];

    public async Task<bool> HasVisibleRevisionsAsync(NpgsqlConnection connection, Guid catalogId, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection,
            "SELECT EXISTS(SELECT 1 FROM jsonb_array_elements(security.operating_position_scope($1,ARRAY[]::uuid[],ARRAY[]::uuid[],NULL)))",
            catalogId);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? throw new PreviewDeniedException());
    }

    public async Task<IBlotterProductRun?> BeginRunAsync(BlotterRunContext context, CancellationToken ct) =>
        await OperatingBlotter.Run(context.Connection, context.Database, context.Frame, context.BookIds, context.PortfolioIds, ct, trades: context.Trades);

    public async Task<ImmutableArray<JsonObject>> ReadPositionAsync(BlotterRunContext context, TradePositionSelection selected, CancellationToken ct)
    {
        var run = await OperatingBlotter.Run(context.Connection, context.Database, context.Frame, [], [], ct, selected);
        var rows = new List<JsonObject>();
        await foreach (var unit in run.Units(ct)) rows.AddRange(unit);
        return [.. rows];
    }
}

internal sealed class RecBlotterContribution : IProductBlotterContribution
{
    public string Key => "rec_forward";
    public int Order => 110;
    public ImmutableArray<string> InstrumentTypes { get; } = [RecPositions.Type];

    public async Task<bool> HasVisibleRevisionsAsync(NpgsqlConnection connection, Guid catalogId, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection,
            "SELECT EXISTS(SELECT 1 FROM jsonb_array_elements(security.rec_forward_position_scope($1,ARRAY[]::uuid[],ARRAY[]::uuid[],NULL)))",
            catalogId);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? throw new PreviewDeniedException());
    }

    public async Task<IBlotterProductRun?> BeginRunAsync(BlotterRunContext context, CancellationToken ct) =>
        await RecBlotter.Run(context.Connection, context.Database, context.Frame, context.BookIds, context.PortfolioIds, ct, trades: context.Trades);

    public async Task<ImmutableArray<JsonObject>> ReadPositionAsync(BlotterRunContext context, TradePositionSelection selected, CancellationToken ct)
    {
        var run = await RecBlotter.Run(context.Connection, context.Database, context.Frame, [], [], ct, selected);
        var rows = new List<JsonObject>();
        await foreach (var unit in run.Units(ct)) rows.AddRange(unit);
        return [.. rows];
    }
}

internal sealed class HeatRateCallBlotterContribution : IProductBlotterContribution
{
    public string Key => "heat_rate_call";
    public int Order => 120;
    public ImmutableArray<string> InstrumentTypes { get; } = [HeatRateCallPositions.Type];

    public async Task<bool> HasVisibleRevisionsAsync(NpgsqlConnection connection, Guid catalogId, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection,
            "SELECT EXISTS(SELECT 1 FROM jsonb_array_elements(security.heat_rate_call_position_scope($1,ARRAY[]::uuid[],ARRAY[]::uuid[],NULL)))",
            catalogId);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? throw new PreviewDeniedException());
    }

    public async Task<IBlotterProductRun?> BeginRunAsync(BlotterRunContext context, CancellationToken ct) =>
        await HeatRateCallBlotter.Run(context.Connection, context.Database, context.Frame, context.BookIds, context.PortfolioIds, ct, trades: context.Trades);

    public async Task<ImmutableArray<JsonObject>> ReadPositionAsync(BlotterRunContext context, TradePositionSelection selected, CancellationToken ct)
    {
        var run = await HeatRateCallBlotter.Run(context.Connection, context.Database, context.Frame, [], [], ct, selected);
        var rows = new List<JsonObject>();
        await foreach (var unit in run.Units(ct)) rows.AddRange(unit);
        return [.. rows];
    }
}

internal sealed class PpaPositionContribution : IProductPositionContribution
{
    public string Key => "ppa";
    public ImmutableArray<string> HeadCheckInstrumentTypes => [];

    internal static (JsonElement Row, string DeliveryFrom, string DeliveryTo, string Quantity, string Unit) ParseBindingFact(
        JsonElement binding, JsonElement head, JsonElement header, JsonElement alias)
    {
        if (TradePositionFacts.Integer(head, "revision") != TradePositionFacts.Integer(binding, "revision") ||
            header.Id("reference_catalog_id") != binding.Id("reference_catalog_id") ||
            header.Id("reference_revision_id") != binding.Id("reference_revision_id"))
            throw TradePositionFacts.Missing();
        var row = JsonSerializer.SerializeToElement(new
        {
            trade_id = binding.Id("trade_id"),
            binding_id = binding.Id("binding_id"),
            revision = TradePositionFacts.Integer(binding, "revision"),
            trade_reference = TradePositionFacts.Integer(alias, "trade_reference"),
            book_id = head.Id("book_id")
        });
        return (
            row,
            TradePositionFacts.Utc(binding, "coverage_from"),
            TradePositionFacts.Utc(binding, "coverage_to"),
            TradePositionFacts.RequiredText(binding, "quantity"),
            TradePositionFacts.RequiredText(header, "unit"));
    }

    public async Task ReadFactsAsync(PositionFactsContext context, List<(int Reference, TradePositionFact Position)> facts, HashSet<Guid> references, CancellationToken ct)
    {
        var ppas = await PpaPortfolio.Scope(context.Connection, context.Manifest.CatalogId, context.View.CalculationFrame, context.View.Context, [.. context.ScopeBooks], ct);
        var ppaReferences = await PreviewDatabase.Rows(context.Connection, """
            SELECT json_build_object('trade_id',trade_id,'trade_reference',reference_number)::text FROM trading.trade_references
            WHERE catalog_id=$1 AND trade_id=ANY($2::uuid[])
            """, [context.Manifest.CatalogId, ppas.Heads.Keys.ToArray()], ct);
        var aliases = ppaReferences.ToDictionary(r => r.Id("trade_id"));
        var headers = await PreviewDatabase.Rows(context.Connection, """
            SELECT row_to_json(r)::text FROM(
             SELECT i.instrument_id,i.reference_catalog_id,i.reference_revision_id,u.symbol AS unit,q.commodity_code,co.name commodity_name,
              ARRAY(SELECT DISTINCT code FROM trading.ppa_memberships m
               JOIN trading.ppa_sides s ON(s.catalog_id,s.id)=(m.catalog_id,m.side_id)
               CROSS JOIN LATERAL unnest(ARRAY[s.settlement_target_index_code,s.settlement_index_code]) AS ix(code)
               WHERE(m.catalog_id,m.instrument_id)=(i.catalog_id,i.instrument_id) AND code IS NOT NULL) AS indexes
             FROM trading.ppa_instruments i
             LEFT JOIN ref_data.quantity_specifications q ON(q.catalog_id,q.revision_id,q.code)=(i.reference_catalog_id,i.reference_revision_id,i.unit_quantity_code)
             LEFT JOIN ref_data.commodities co ON(co.catalog_id,co.revision_id,co.code)=(q.catalog_id,q.revision_id,q.commodity_code)
             LEFT JOIN ref_data.units u ON(u.catalog_id,u.revision_id,u.code)=(q.catalog_id,q.revision_id,q.unit_code)
             WHERE i.catalog_id=$1 AND i.instrument_id=ANY($2::uuid[]))r
            """, [context.Manifest.CatalogId, ppas.Bindings.Select(b => b.Id("instrument_id")).Distinct().ToArray()], ct);
        var instruments = headers.ToDictionary(r => r.Id("instrument_id"));
        foreach (var (headId, head) in ppas.Heads)
        {
            references.Add(TradePositionFacts.RequiredId(head, "reference_catalog_id"));
            if (!aliases.TryGetValue(headId, out var alias)) throw TradePositionFacts.Missing();
            if (TradePositionFacts.Integer(alias, "trade_reference") <= 0) throw TradePositionFacts.Missing();
            if (!ppas.Bindings.Any(b => b.Id("trade_id") == headId) && head.Text("event_kind") != "terminated") throw TradePositionFacts.Missing();
        }
        foreach (var binding in ppas.Bindings)
        {
            if (!ppas.Heads.TryGetValue(binding.Id("trade_id"), out var head) || !instruments.TryGetValue(binding.Id("instrument_id"), out var header))
                throw TradePositionFacts.Missing();
            var alias = aliases[binding.Id("trade_id")];
            var (row, deliveryFrom, deliveryTo, quantity, unit) = ParseBindingFact(binding, head, header, alias);
            var source = new ReferenceRevision(header.Id("reference_catalog_id"), header.Id("reference_revision_id"));
            var terms = TradeTerms.Commodity(header) with
            {
                Indexes = [.. header.GetProperty("indexes").EnumerateArray().Select(code => new ReferenceKey(source, code.GetString()!))]
            };
            context.AddFact(row, "ppa", null, deliveryFrom, deliveryTo, quantity, unit, terms);
        }
    }

    public async Task<ImmutableArray<Guid>> ReadAccountedTradeIdsAsync(NpgsqlConnection connection, Guid catalogId, Guid[] books, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection, """
            SELECT DISTINCT t.id FROM trading.trades t
            WHERE t.catalog_id=$1 AND t.book_id=ANY($2::uuid[])
             AND EXISTS(SELECT 1 FROM trading.ppa_trade_revisions r WHERE(r.catalog_id,r.trade_id)=(t.catalog_id,t.id))
            """, catalogId, books);
        var ids = ImmutableArray.CreateBuilder<Guid>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) ids.Add(reader.GetGuid(0));
        return ids.ToImmutable();
    }

    public async Task<(ImmutableArray<JsonElement> Rows, bool AllAvailable)> ReadRiskTradeChoicesAsync(
        NpgsqlConnection connection, Guid catalogId, ImmutableArray<Guid> books, ImmutableArray<Guid>? tradeIds, CancellationToken ct)
    {
        // PPA heads are available to the worker only through a lease-fenced
        // identity projection, not direct access to its retained booking ledger.
        var ppas = await PreviewDatabase.Rows(connection, """
            SELECT (h.value||jsonb_build_object('product','ppa','trade_reference',t.reference_number))::text
            FROM security.risk_ppa_trade_heads($1,$2::uuid[],$3::uuid[]) h(value)
            LEFT JOIN trading.trade_references t ON(t.catalog_id,t.trade_id)=($1,(h.value->>'trade_id')::uuid)
            """, [catalogId, books.ToArray(), (object?)tradeIds?.ToArray() ?? DBNull.Value], ct);
        var complete = !ppas.Any(r => r.TryGetProperty("__unavailable_ppa_identity", out _));
        return ([.. ppas.Where(r => r.TryGetProperty("trade_id", out _))], complete);
    }
}

internal sealed class OperatingPositionContribution : IProductPositionContribution
{
    public string Key => "operating_right";
    public ImmutableArray<string> HeadCheckInstrumentTypes { get; } = [OperatingPositions.Type];

    public async Task ReadFactsAsync(PositionFactsContext context, List<(int Reference, TradePositionFact Position)> facts, HashSet<Guid> references, CancellationToken ct)
    {
        foreach (var operating in await OperatingPositions.Read(context.Connection, context.Manifest, context.BookIds, context.PortfolioIds, ct))
            facts.Add((operating.Head.GetProperty("trade_reference").GetInt32(), operating.Fact() with { Terms = TradeTerms.Commodity(operating.Physical) }));
    }

    public async Task<(ImmutableArray<JsonElement> Rows, bool AllAvailable)> ReadRiskTradeChoicesAsync(
        NpgsqlConnection connection, Guid catalogId, ImmutableArray<Guid> books, ImmutableArray<Guid>? tradeIds, CancellationToken ct)
    {
        var rows = await PreviewDatabase.Rows(connection, """
            SELECT (value||jsonb_build_object('product','operating_right'))::text FROM jsonb_array_elements(
             security.operating_position_scope($1,$2::uuid[],ARRAY[]::uuid[],$3::uuid[]))
            """, [catalogId, books.ToArray(), (object?)tradeIds?.ToArray() ?? DBNull.Value], ct);
        return (rows, true);
    }
}

internal sealed class RecPositionContribution : IProductPositionContribution
{
    public string Key => "rec_forward";
    public ImmutableArray<string> HeadCheckInstrumentTypes { get; } = [RecPositions.Type];

    public async Task ReadFactsAsync(PositionFactsContext context, List<(int Reference, TradePositionFact Position)> facts, HashSet<Guid> references, CancellationToken ct)
    {
        foreach (var rec in await RecPositions.Read(context.Connection, context.Manifest, context.BookIds, context.PortfolioIds, ct))
            facts.Add((rec.Head.GetProperty("trade_reference").GetInt32(), rec.Fact() with { Terms = TradeTerms.Commodity(rec.Product) }));
    }

    public async Task<(ImmutableArray<JsonElement> Rows, bool AllAvailable)> ReadRiskTradeChoicesAsync(
        NpgsqlConnection connection, Guid catalogId, ImmutableArray<Guid> books, ImmutableArray<Guid>? tradeIds, CancellationToken ct)
    {
        var rows = await PreviewDatabase.Rows(connection, """
            SELECT (value||jsonb_build_object('product','rec_forward'))::text FROM jsonb_array_elements(
             security.rec_forward_position_scope($1,$2::uuid[],ARRAY[]::uuid[],$3::uuid[]))
            """, [catalogId, books.ToArray(), (object?)tradeIds?.ToArray() ?? DBNull.Value], ct);
        return (rows, true);
    }
}

internal sealed class HeatRateCallPositionContribution : IProductPositionContribution
{
    public string Key => "heat_rate_call";
    public ImmutableArray<string> HeadCheckInstrumentTypes { get; } = [HeatRateCallPositions.Type];

    public async Task ReadFactsAsync(PositionFactsContext context, List<(int Reference, TradePositionFact Position)> facts, HashSet<Guid> references, CancellationToken ct)
    {
        foreach (var option in await HeatRateCallPositions.Read(context.Connection, context.Manifest, context.BookIds, context.PortfolioIds, ct))
            facts.Add((option.Head.GetProperty("trade_reference").GetInt32(), option.Fact() with
            {
                Terms = new([new(option.Terms.Text("power_commodity_code"),option.Terms.Text("power_commodity")),
                    new(option.Terms.Text("fuel_commodity_code"),option.Terms.Text("fuel_commodity"))],[])
            }));
    }

    public async Task<(ImmutableArray<JsonElement> Rows, bool AllAvailable)> ReadRiskTradeChoicesAsync(
        NpgsqlConnection connection, Guid catalogId, ImmutableArray<Guid> books, ImmutableArray<Guid>? tradeIds, CancellationToken ct)
    {
        var rows = await PreviewDatabase.Rows(connection, """
            SELECT (value||jsonb_build_object('product','heat_rate_call'))::text FROM jsonb_array_elements(
             security.heat_rate_call_position_scope($1,$2::uuid[],ARRAY[]::uuid[],$3::uuid[]))
            """, [catalogId, books.ToArray(), (object?)tradeIds?.ToArray() ?? DBNull.Value], ct);
        return (rows, true);
    }
}

internal sealed class PpaValuationContribution : IProductValuationContribution
{
    public string Key => "ppa";
    public int EvidenceOrder => 100;
    public bool AfterSwaps => true;

    public void ValidatePolicy(PortfolioValuationPolicy policy) { }

    public void ValidateCloseDefinition(CloseBookRiskDefinition definition)
    {
        if (definition.PpaImplementation != PpaCapabilities.Version)
            throw new MarketDataException("pilot_close_inputs", "Select an existing close, complete books and every explicit PPA policy.");
    }

    internal static IntervalValuationReceiptSummary SummarizeReceipt(ValuationReceipt r, bool hasLocationEvidence = false) =>
        new(
            PpaPortfolio.Receipt(r),
            new CloseReportIntervalReceipt(
                r.Definitions, r.Reference, r.Snapshot, r.ValuationAt, r.KnownAt, r.KnowledgeContext,
                r.Pending == PendingActualsPolicy.RequireActuals ? "require_actuals_v1" : "estimate_until_actual_v1",
                r.Coverage, r.Implementations, r.QuantityRevisions,
                [.. r.Shapes.Select(s => (s.Curve.Code, s.Series, s.Revision))],
                r.Actuals,
                [.. r.AssetVersions.Select(a => (a.Asset.Code, a.From))]),
            hasLocationEvidence);

    public async Task<ProductPortfolioPreparation?> PrepareAsync(PortfolioPrepareContext context, CancellationToken ct)
    {
        var ppaScope = await PpaPortfolio.Scope(context.Connection, context.Database.Manifest.CatalogId, context.Frame, context.Context, context.BookIds, ct, context.Selection?.For("ppa"));
        var sources = ImmutableArray.CreateBuilder<PortfolioProductSource>();
        var evidence = ImmutableArray.CreateBuilder<PortfolioPositionEvidence>();
        var discounts = ImmutableArray.CreateBuilder<Func<ImmutableArray<PortfolioDiscountEvidence>>>();
        var receipts = ImmutableArray.CreateBuilder<IntervalValuationReceiptSummary>();
        var valuationIds = ImmutableHashSet.CreateBuilder<Guid>();
        var readContexts = ImmutableArray.CreateBuilder<Guid>();
        long rows = 0;

        foreach (var source in await PpaPortfolio.Inputs(context.Connection, context.Database, context.Frame, ppaScope,
            MarketInputSelection.WithRoot(context.Data, context.Frame, context.Supplemental),
            context.RequireRetainedGraphs || context.ClosePolicy is not null, ct))
        {
            var preparedPpa = await PpaPortfolio.Prepare(context.Connection, source.Data, source.Frame, context.Context, source.Scope,
                context.ClosePolicy?.PendingActuals ?? context.Policy.PpaPendingActuals,
                context.ClosePolicy is null ? SchedulePreview.ParseAt(context.ExactContext.KnownAt) : context.Frame.At,
                context.ClosePolicy is null ? IntervalKnowledgePolicy.ResolvedCutoff : IntervalKnowledgePolicy.ValuationInstant, ct);
            if (preparedPpa is null) continue;

            var selected = MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame), context.ExactContext.ContextId!.Value, context.KnownAt);
            sources.Add(new(source.Data, source.Frame, selected, preparedPpa.Portfolio, PortfolioValuation.PpaMeasure));
            evidence.AddRange(preparedPpa.Evidence);
            // Side pricing populates these providers. Read their evidence only after valuation.
            var providers = preparedPpa.Portfolio.Setup.InstrumentDiscounting;
            discounts.Add(() => PpaReads.DiscountInputs(providers));
            rows += preparedPpa.Rows;
            readContexts.AddRange(preparedPpa.ReadContexts);
            foreach (var pos in preparedPpa.Portfolio.Positions)
                valuationIds.Add(pos.ValuationId);
            receipts.Add(SummarizeReceipt(preparedPpa.Receipt, !preparedPpa.PowerLocations.IsEmpty));
        }

        if (sources.Count == 0) return null;
        return new(sources.ToImmutable(), evidence.ToImmutable())
        {
            DiscountReaders = discounts.ToImmutable(),
            IntervalReceipts = receipts.ToImmutable(),
            IntervalWorkRows = rows,
            IntervalValuationIds = valuationIds.ToImmutable(),
            IntervalReadContexts = readContexts.ToImmutable()
        };
    }
}

internal sealed class OperatingValuationContribution : IProductValuationContribution
{
    public string Key => "operating_right";
    public int EvidenceOrder => 10;

    public void ValidatePolicy(PortfolioValuationPolicy policy) { }

    public async Task<ProductPortfolioPreparation?> PrepareAsync(PortfolioPrepareContext context, CancellationToken ct)
    {
        var operating = await OperatingPortfolio.Prepare(context.Connection, context.Database, context.Frame,
            await OperatingPositions.Read(context.Connection, context.Database.Manifest, context.BookIds, [], ct, trades: context.Selection?.Ids),
            MarketInputSelection.WithRoot(context.Data, context.Frame, context.Supplemental), context.RequireRetainedGraphs, ct,
            context.Policy.FuturesOptions, context.WorkerVolSurfaces, context.WorkerCurveVolBindings);
        if (operating.IsEmpty) return null;
        var boundSurfaces = ImmutableDictionary.CreateBuilder<Guid, BoundVolSurface>();
        foreach (var contract in operating)
            foreach (var (id, surface) in contract.BoundVolSurfaces)
                boundSurfaces[id] = surface;
        return new(
            [.. operating.Select(m => new PortfolioProductSource(m.Data, m.Frame, m.Snapshot, m.Portfolio, m.Measure))],
            [.. operating.SelectMany(m => m.Evidence)])
        {
            VolSurfaceBindings = [.. operating.SelectMany(m => m.VolSurfaceBindings)],
            BoundVolSurfaces = boundSurfaces.ToImmutable(),
            CurveVolBindings = [.. operating.SelectMany(m => m.CurveVolBindings)]
        };
    }
}

internal sealed class RecValuationContribution : IProductValuationContribution
{
    public string Key => "rec_forward";
    public int EvidenceOrder => 20;

    public void ValidatePolicy(PortfolioValuationPolicy policy) { }

    public async Task<ProductPortfolioPreparation?> PrepareAsync(PortfolioPrepareContext context, CancellationToken ct)
    {
        var recs = await RecPortfolio.Prepare(context.Connection, context.Database, context.Frame,
            await RecPositions.Read(context.Connection, context.Database.Manifest, context.BookIds, [], ct, trades: context.Selection?.Ids),
            MarketInputSelection.WithRoot(context.Data, context.Frame, context.Supplemental), context.RequireRetainedGraphs, ct);
        if (recs.IsEmpty) return null;
        return new(
            [.. recs.Select(m => new PortfolioProductSource(m.Data, m.Frame, m.Snapshot, m.Portfolio, RecPositions.Measure))],
            [.. recs.SelectMany(m => m.Evidence)]);
    }
}

internal sealed class HeatRateCallValuationContribution : IProductValuationContribution
{
    public string Key => "heat_rate_call";
    public int EvidenceOrder => 30;

    public void ValidatePolicy(PortfolioValuationPolicy policy)
    {
        if (policy.HeatRateCallsSpecified && policy.HeatRateCalls is null)
            throw new MarketDataException("portfolio_policy", "Select a heat-rate mark source explicitly.");
        policy.HeatRateCalls?.Validate();
    }

    public async Task<ProductPortfolioPreparation?> PrepareAsync(PortfolioPrepareContext context, CancellationToken ct)
    {
        var heatRateCalls = await HeatRateCallPortfolio.Prepare(context.Connection, context.Database, context.Frame,
            await HeatRateCallPositions.Read(context.Connection, context.Database.Manifest, context.BookIds, [], ct, trades: context.Selection?.Ids),
            MarketInputSelection.WithRoot(context.Data, context.Frame, context.Supplemental), context.RequireRetainedGraphs, ct,
            context.Policy.FuturesOptions, context.WorkerVolSurfaces, context.WorkerCurveVolBindings,
            context.Policy.HeatRateCalls?.Source ?? HeatRateCallMarks.HeldLogReturn);
        if (heatRateCalls.IsEmpty) return null;
        var boundSurfaces = new Dictionary<Guid, BoundVolSurface>();
        foreach (var h in heatRateCalls)
            foreach (var (id, surface) in h.BoundVolSurfaces)
                boundSurfaces[id] = surface;
        return new(
            [.. heatRateCalls.Select(m => new PortfolioProductSource(m.Data, m.Frame, m.Snapshot, m.Portfolio, HeatRateCallPositions.Measure))],
            [.. heatRateCalls.SelectMany(m => m.Evidence)])
        {
            VolSurfaceBindings = [.. heatRateCalls.SelectMany(h => h.VolSurfaceBindings)],
            BoundVolSurfaces = boundSurfaces.ToImmutableDictionary(),
            CurveVolBindings = [.. heatRateCalls.SelectMany(h => h.CurveVolBindings)]
        };
    }
}

internal sealed class PpaScheduleSourceContribution : IProductScheduleSourceContribution
{
    public string Key => "ppa";
    public IBookedScheduleSource Create(PreviewDatabase database) => new PpaScheduleSource(database);
}

internal sealed class OperatingScheduleSourceContribution : IProductScheduleSourceContribution
{
    public string Key => "operating_right";
    public IBookedScheduleSource Create(PreviewDatabase database) => new OperatingScheduleSource(database);
}

internal sealed class RecScheduleSourceContribution : IProductScheduleSourceContribution
{
    public string Key => "rec_forward";
    public IBookedScheduleSource Create(PreviewDatabase database) => new RecScheduleSource(database);
}

internal sealed class PpaTradeReadContribution : IProductTradeReadContribution
{
    public string InstrumentType => "ppa";
    public string? BookViewName => "ppa_book";
    public string? BookOperationId => "trades.ppa_book_v1";
    public ImmutableArray<string> TradeErrorCodes { get; } = ["ppa_trade", "ppa_revision"];
    public ImmutableArray<string> BookErrorCodes { get; } = ["ppa_scope"];

    private static PpaStore Store(PreviewDatabase database)
    {
        var manifest = database.Manifest;
        return new(database, new TouProductStore(manifest.CatalogId, manifest.ReferenceCatalogId, manifest.ReferenceRevisionId));
    }

    private static Guid Bound(TradingView view) =>
        view.Context.ContextId ?? throw new InvalidOperationException("A trading view binds no context.");

    private static string Cutoff(TradingView view) =>
        SchedulePreview.ParseAt(view.Context.KnownAt).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    public async Task<object> ReadTradeAsync(TradeReadContext context, Guid tradeId, int? revision, CancellationToken ct)
    {
        var manifest = context.Database.Manifest;
        var editor = JsonSerializer.SerializeToNode(
            await Store(context.Database).Editor(context.Connection, context.View.CalculationFrame, new(context.View.Frame.Id, tradeId, Cutoff(context.View)), ct, Bound(context.View)),
            PpaStore.Json)!.AsObject();
        var head = editor["head"]!.AsObject();
        var selected = head["revision"]!.GetValue<int>();
        if (revision is { } requested && requested != selected)
            throw new MarketDataException("ppa_revision", "Select the historical context of the requested PPA revision; this context retains its current head and complete visible history.");
        var references = await PreviewDatabase.Rows(context.Connection,
            "SELECT json_build_object('trade_reference',reference_number)::text FROM trading.trade_references WHERE catalog_id=$1 AND trade_id=$2",
            [manifest.CatalogId, tradeId], ct);
        if (references.Length != 1) throw new MarketDataException("ppa_trade", "The retained PPA trade reference is unavailable.");
        return new
        {
            state = new
            {
                tradeId,
                revision = selected,
                tradeReference = TradingReference.Trade(references[0]),
                head,
                bindings = editor["bindings"]!.DeepClone(),
                instruments = editor["instruments"]!.DeepClone()
            },
            history = editor["history"]!.DeepClone()
        };
    }

    public async Task<object> ReadBookAsync(TradeReadContext context, Guid bookId, CancellationToken ct)
    {
        var store = Store(context.Database);
        var directory = await store.Directory(context.Connection, context.View.CalculationFrame,
            new(context.View.Frame.Id, [bookId], Cutoff(context.View), 0, TradeReads.PpaBookLimit), ct, Bound(context.View));
        await store.RecheckScope(context.Connection, context.View.CalculationFrame, Cutoff(context.View),
            "books", [bookId], store.ReferenceFor(context.View.CalculationFrame), ct, Bound(context.View));
        return directory;
    }

    public ToolResult? FormatTradeResult(JsonObject read, string instrumentType)
    {
        read["instrumentType"] = "ppa";
        var history = read["history"]!.AsArray();
        return new(read, history.Count, false, ToolResults.ReferenceAccessFor(history));
    }

    public ToolResult? FormatBookResult(object read) => ToolResults.PpaBook(read);
}

internal sealed class IsoFtrObligationFamily : IProductFamily
{
    public string Code => "iso_ftr_obligation";
    public string DisplayName => "ISO FTR/CRR obligation";
    public string ModuleId => PowerModule.ModuleKey;
    public string? MeasureCode => IsoFtrPositions.Measure;
    public string? MeasureLabel => IsoFtrPositions.MeasureLabel;
    public IProductBlotterContribution? Blotter { get; } = new IsoFtrBlotterContribution();
    public IProductPositionContribution? Positions { get; } = new IsoFtrPositionContribution();
    public IProductValuationContribution? Valuation { get; } = new IsoFtrValuationContribution();
}

internal sealed class IsoFtrOptionFamily : IProductFamily
{
    public string Code => "iso_ftr_option";
    public string DisplayName => "ISO FTR/CRR option";
    public string ModuleId => PowerModule.ModuleKey;
    public string? MeasureCode => IsoFtrOptionPositions.Measure;
    public string? MeasureLabel => IsoFtrOptionPositions.MeasureLabel;
    public IProductBlotterContribution? Blotter { get; } = new IsoFtrOptionBlotterContribution();
    public IProductPositionContribution? Positions { get; } = new IsoFtrOptionPositionContribution();
    public IProductValuationContribution? Valuation { get; } = new IsoFtrOptionValuationContribution();
}

internal sealed class IsoArrFamily : IProductFamily
{
    public string Code => "iso_arr";
    public string DisplayName => "ISO ARR";
    public string ModuleId => PowerModule.ModuleKey;
    public string? MeasureCode => IsoArrPositions.Measure;
    public string? MeasureLabel => IsoArrPositions.MeasureLabel;
    public IProductBlotterContribution? Blotter { get; } = new IsoArrBlotterContribution();
    public IProductPositionContribution? Positions { get; } = new IsoArrPositionContribution();
    public IProductValuationContribution? Valuation { get; } = new IsoArrValuationContribution();
}

internal sealed class IsoVirtualFamily : IProductFamily
{
    public string Code => "iso_virtual";
    public string DisplayName => "ISO virtual";
    public string ModuleId => PowerModule.ModuleKey;
    public string? MeasureCode => IsoVirtualPositions.Measure;
    public string? MeasureLabel => IsoVirtualPositions.MeasureLabel;
    public IProductBlotterContribution? Blotter { get; } = new IsoVirtualBlotterContribution();
    public IProductPositionContribution? Positions { get; } = new IsoVirtualPositionContribution();
    public IProductValuationContribution? Valuation { get; } = new IsoVirtualValuationContribution();
}

internal sealed class IsoFtrBlotterContribution : IProductBlotterContribution
{
    public string Key => "iso_ftr_obligation";
    public int Order => 130;
    public ImmutableArray<string> InstrumentTypes { get; } = [IsoFtrPositions.Type];

    public async Task<bool> HasVisibleRevisionsAsync(NpgsqlConnection connection, Guid catalogId, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection,
            "SELECT EXISTS(SELECT 1 FROM jsonb_array_elements(security.iso_ftr_position_scope($1,ARRAY[]::uuid[],ARRAY[]::uuid[],NULL)))",
            catalogId);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? throw new PreviewDeniedException());
    }

    public async Task<IBlotterProductRun?> BeginRunAsync(BlotterRunContext context, CancellationToken ct) =>
        await IsoFtrBlotter.Run(context.Connection, context.Database, context.Frame, context.BookIds, context.PortfolioIds, ct, trades: context.Trades);

    public async Task<ImmutableArray<JsonObject>> ReadPositionAsync(BlotterRunContext context, TradePositionSelection selected, CancellationToken ct)
    {
        var run = await IsoFtrBlotter.Run(context.Connection, context.Database, context.Frame, [], [], ct, selected);
        var rows = new List<JsonObject>();
        await foreach (var unit in run.Units(ct)) rows.AddRange(unit);
        return [.. rows];
    }
}

internal sealed class IsoFtrOptionBlotterContribution : IProductBlotterContribution
{
    public string Key => "iso_ftr_option";
    public int Order => 140;
    public ImmutableArray<string> InstrumentTypes { get; } = [IsoFtrOptionPositions.Type];

    public async Task<bool> HasVisibleRevisionsAsync(NpgsqlConnection connection, Guid catalogId, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection,
            "SELECT EXISTS(SELECT 1 FROM jsonb_array_elements(security.iso_ftr_option_position_scope($1,ARRAY[]::uuid[],ARRAY[]::uuid[],NULL)))",
            catalogId);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? throw new PreviewDeniedException());
    }

    public async Task<IBlotterProductRun?> BeginRunAsync(BlotterRunContext context, CancellationToken ct) =>
        await IsoFtrOptionBlotter.Run(context.Connection, context.Database, context.Frame, context.BookIds, context.PortfolioIds, ct, trades: context.Trades);

    public async Task<ImmutableArray<JsonObject>> ReadPositionAsync(BlotterRunContext context, TradePositionSelection selected, CancellationToken ct)
    {
        var run = await IsoFtrOptionBlotter.Run(context.Connection, context.Database, context.Frame, [], [], ct, selected);
        var rows = new List<JsonObject>();
        await foreach (var unit in run.Units(ct)) rows.AddRange(unit);
        return [.. rows];
    }
}

internal sealed class IsoArrBlotterContribution : IProductBlotterContribution
{
    public string Key => "iso_arr";
    public int Order => 150;
    public ImmutableArray<string> InstrumentTypes { get; } = [IsoArrPositions.Type];

    public async Task<bool> HasVisibleRevisionsAsync(NpgsqlConnection connection, Guid catalogId, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection,
            "SELECT EXISTS(SELECT 1 FROM jsonb_array_elements(security.iso_arr_position_scope($1,ARRAY[]::uuid[],ARRAY[]::uuid[],NULL)))",
            catalogId);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? throw new PreviewDeniedException());
    }

    public async Task<IBlotterProductRun?> BeginRunAsync(BlotterRunContext context, CancellationToken ct) =>
        await IsoArrBlotter.Run(context.Connection, context.Database, context.Frame, context.BookIds, context.PortfolioIds, ct, trades: context.Trades);

    public async Task<ImmutableArray<JsonObject>> ReadPositionAsync(BlotterRunContext context, TradePositionSelection selected, CancellationToken ct)
    {
        var run = await IsoArrBlotter.Run(context.Connection, context.Database, context.Frame, [], [], ct, selected);
        var rows = new List<JsonObject>();
        await foreach (var unit in run.Units(ct)) rows.AddRange(unit);
        return [.. rows];
    }
}

internal sealed class IsoVirtualBlotterContribution : IProductBlotterContribution
{
    public string Key => "iso_virtual";
    public int Order => 160;
    public ImmutableArray<string> InstrumentTypes { get; } = [IsoVirtualPositions.Type];

    public async Task<bool> HasVisibleRevisionsAsync(NpgsqlConnection connection, Guid catalogId, CancellationToken ct)
    {
        await using var command = ScheduleStore.Command(connection,
            "SELECT EXISTS(SELECT 1 FROM jsonb_array_elements(security.iso_virtual_position_scope($1,ARRAY[]::uuid[],ARRAY[]::uuid[],NULL)))",
            catalogId);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? throw new PreviewDeniedException());
    }

    public async Task<IBlotterProductRun?> BeginRunAsync(BlotterRunContext context, CancellationToken ct) =>
        await IsoVirtualBlotter.Run(context.Connection, context.Database, context.Frame, context.BookIds, context.PortfolioIds, ct, trades: context.Trades);

    public async Task<ImmutableArray<JsonObject>> ReadPositionAsync(BlotterRunContext context, TradePositionSelection selected, CancellationToken ct)
    {
        var run = await IsoVirtualBlotter.Run(context.Connection, context.Database, context.Frame, [], [], ct, selected);
        var rows = new List<JsonObject>();
        await foreach (var unit in run.Units(ct)) rows.AddRange(unit);
        return [.. rows];
    }
}

internal sealed class IsoFtrPositionContribution : IProductPositionContribution
{
    public string Key => "iso_ftr_obligation";
    public ImmutableArray<string> HeadCheckInstrumentTypes { get; } = [IsoFtrPositions.Type];

    public async Task ReadFactsAsync(PositionFactsContext context, List<(int Reference, TradePositionFact Position)> facts, HashSet<Guid> references, CancellationToken ct)
    {
        foreach (var isoFtr in await IsoFtrPositions.Read(context.Connection, context.Manifest, context.BookIds, context.PortfolioIds, ct))
            facts.Add((TradePositionFacts.Integer(isoFtr.Head, "trade_reference"), isoFtr.Fact() with { Terms = TradeTerms.Commodity(isoFtr.Instrument) }));
    }

    public async Task<(ImmutableArray<JsonElement> Rows, bool AllAvailable)> ReadRiskTradeChoicesAsync(
        NpgsqlConnection connection, Guid catalogId, ImmutableArray<Guid> books, ImmutableArray<Guid>? tradeIds, CancellationToken ct)
    {
        var rows = await PreviewDatabase.Rows(connection, """
            SELECT (value||jsonb_build_object('product','iso_ftr_obligation'))::text FROM jsonb_array_elements(
             security.iso_ftr_position_scope($1,$2::uuid[],ARRAY[]::uuid[],$3::uuid[]))
            """, [catalogId, books.ToArray(), (object?)tradeIds?.ToArray() ?? DBNull.Value], ct);
        return (rows, true);
    }
}

internal sealed class IsoFtrOptionPositionContribution : IProductPositionContribution
{
    public string Key => "iso_ftr_option";
    public ImmutableArray<string> HeadCheckInstrumentTypes { get; } = [IsoFtrOptionPositions.Type];

    public async Task ReadFactsAsync(PositionFactsContext context, List<(int Reference, TradePositionFact Position)> facts, HashSet<Guid> references, CancellationToken ct)
    {
        foreach (var isoOpt in await IsoFtrOptionPositions.Read(context.Connection, context.Manifest, context.BookIds, context.PortfolioIds, ct))
            facts.Add((TradePositionFacts.Integer(isoOpt.Head, "trade_reference"), isoOpt.Fact() with { Terms = TradeTerms.Commodity(isoOpt.Instrument) }));
    }

    public async Task<(ImmutableArray<JsonElement> Rows, bool AllAvailable)> ReadRiskTradeChoicesAsync(
        NpgsqlConnection connection, Guid catalogId, ImmutableArray<Guid> books, ImmutableArray<Guid>? tradeIds, CancellationToken ct)
    {
        var rows = await PreviewDatabase.Rows(connection, """
            SELECT (value||jsonb_build_object('product','iso_ftr_option'))::text FROM jsonb_array_elements(
             security.iso_ftr_option_position_scope($1,$2::uuid[],ARRAY[]::uuid[],$3::uuid[]))
            """, [catalogId, books.ToArray(), (object?)tradeIds?.ToArray() ?? DBNull.Value], ct);
        return (rows, true);
    }
}

internal sealed class IsoArrPositionContribution : IProductPositionContribution
{
    public string Key => "iso_arr";
    public ImmutableArray<string> HeadCheckInstrumentTypes { get; } = [IsoArrPositions.Type];

    public async Task ReadFactsAsync(PositionFactsContext context, List<(int Reference, TradePositionFact Position)> facts, HashSet<Guid> references, CancellationToken ct)
    {
        foreach (var isoArr in await IsoArrPositions.Read(context.Connection, context.Manifest, context.BookIds, context.PortfolioIds, ct))
            facts.Add((TradePositionFacts.Integer(isoArr.Head, "trade_reference"), isoArr.Fact() with { Terms = TradeTerms.Commodity(isoArr.Instrument) }));
    }

    public async Task<(ImmutableArray<JsonElement> Rows, bool AllAvailable)> ReadRiskTradeChoicesAsync(
        NpgsqlConnection connection, Guid catalogId, ImmutableArray<Guid> books, ImmutableArray<Guid>? tradeIds, CancellationToken ct)
    {
        var rows = await PreviewDatabase.Rows(connection, """
            SELECT (value||jsonb_build_object('product','iso_arr'))::text FROM jsonb_array_elements(
             security.iso_arr_position_scope($1,$2::uuid[],ARRAY[]::uuid[],$3::uuid[]))
            """, [catalogId, books.ToArray(), (object?)tradeIds?.ToArray() ?? DBNull.Value], ct);
        return (rows, true);
    }
}

internal sealed class IsoVirtualPositionContribution : IProductPositionContribution
{
    public string Key => "iso_virtual";
    public ImmutableArray<string> HeadCheckInstrumentTypes { get; } = [IsoVirtualPositions.Type];

    public async Task ReadFactsAsync(PositionFactsContext context, List<(int Reference, TradePositionFact Position)> facts, HashSet<Guid> references, CancellationToken ct)
    {
        foreach (var isoVirtual in await IsoVirtualPositions.Read(context.Connection, context.Manifest, context.BookIds, context.PortfolioIds, ct))
            facts.Add((TradePositionFacts.Integer(isoVirtual.Head, "trade_reference"), isoVirtual.Fact() with { Terms = TradeTerms.Commodity(isoVirtual.Instrument) }));
    }

    public async Task<(ImmutableArray<JsonElement> Rows, bool AllAvailable)> ReadRiskTradeChoicesAsync(
        NpgsqlConnection connection, Guid catalogId, ImmutableArray<Guid> books, ImmutableArray<Guid>? tradeIds, CancellationToken ct)
    {
        var rows = await PreviewDatabase.Rows(connection, """
            SELECT (value||jsonb_build_object('product','iso_virtual'))::text FROM jsonb_array_elements(
             security.iso_virtual_position_scope($1,$2::uuid[],ARRAY[]::uuid[],$3::uuid[]))
            """, [catalogId, books.ToArray(), (object?)tradeIds?.ToArray() ?? DBNull.Value], ct);
        return (rows, true);
    }
}

internal sealed class IsoFtrValuationContribution : IProductValuationContribution
{
    public string Key => "iso_ftr_obligation";
    public int EvidenceOrder => 40;

    public void ValidatePolicy(PortfolioValuationPolicy policy) { }

    public async Task<ProductPortfolioPreparation?> PrepareAsync(PortfolioPrepareContext context, CancellationToken ct)
    {
        var isoFtr = await IsoFtrPortfolio.Prepare(context.Connection, context.Database, context.Frame,
            await IsoFtrPositions.Read(context.Connection, context.Database.Manifest, context.BookIds, [], ct, trades: context.Selection?.Ids),
            MarketInputSelection.WithRoot(context.Data, context.Frame, context.Supplemental), context.RequireRetainedGraphs, ct);
        if (isoFtr.IsEmpty) return null;
        return new(
            [.. isoFtr.Select(m => new PortfolioProductSource(m.Data, m.Frame, m.Snapshot, m.Portfolio, IsoFtrPositions.Measure))],
            [.. isoFtr.SelectMany(m => m.Evidence)]);
    }
}

internal sealed class IsoFtrOptionValuationContribution : IProductValuationContribution
{
    public string Key => "iso_ftr_option";
    public int EvidenceOrder => 50;

    public void ValidatePolicy(PortfolioValuationPolicy policy) { }

    public async Task<ProductPortfolioPreparation?> PrepareAsync(PortfolioPrepareContext context, CancellationToken ct)
    {
        var isoFtrOptions = await IsoFtrSlice3Portfolio.PrepareOptions(context.Connection, context.Database, context.Frame,
            await IsoFtrOptionPositions.Read(context.Connection, context.Database.Manifest, context.BookIds, [], ct, trades: context.Selection?.Ids),
            MarketInputSelection.WithRoot(context.Data, context.Frame, context.Supplemental), context.RequireRetainedGraphs, ct);
        if (isoFtrOptions.IsEmpty) return null;
        return new(
            [.. isoFtrOptions.Select(m => new PortfolioProductSource(m.Data, m.Frame, m.Snapshot, m.Portfolio, IsoFtrOptionPositions.Measure))],
            [.. isoFtrOptions.SelectMany(m => m.Evidence)]);
    }
}

internal sealed class IsoArrValuationContribution : IProductValuationContribution
{
    public string Key => "iso_arr";
    public int EvidenceOrder => 60;

    public void ValidatePolicy(PortfolioValuationPolicy policy) { }

    public async Task<ProductPortfolioPreparation?> PrepareAsync(PortfolioPrepareContext context, CancellationToken ct)
    {
        var isoArrs = await IsoFtrSlice3Portfolio.PrepareArrs(context.Connection, context.Database, context.Frame,
            await IsoArrPositions.Read(context.Connection, context.Database.Manifest, context.BookIds, [], ct, trades: context.Selection?.Ids),
            MarketInputSelection.WithRoot(context.Data, context.Frame, context.Supplemental), context.RequireRetainedGraphs, ct);
        if (isoArrs.IsEmpty) return null;
        return new(
            [.. isoArrs.Select(m => new PortfolioProductSource(m.Data, m.Frame, m.Snapshot, m.Portfolio, IsoArrPositions.Measure))],
            [.. isoArrs.SelectMany(m => m.Evidence)]);
    }
}

internal sealed class IsoVirtualValuationContribution : IProductValuationContribution
{
    public string Key => "iso_virtual";
    public int EvidenceOrder => 70;

    public void ValidatePolicy(PortfolioValuationPolicy policy) { }

    public async Task<ProductPortfolioPreparation?> PrepareAsync(PortfolioPrepareContext context, CancellationToken ct)
    {
        var isoVirtuals = await IsoVirtualPortfolio.Prepare(context.Connection, context.Database, context.Frame,
            await IsoVirtualPositions.Read(context.Connection, context.Database.Manifest, context.BookIds, [], ct, trades: context.Selection?.Ids),
            MarketInputSelection.WithRoot(context.Data, context.Frame, context.Supplemental), context.RequireRetainedGraphs, ct);
        if (isoVirtuals.IsEmpty) return null;
        return new(
            [.. isoVirtuals.Select(m => new PortfolioProductSource(m.Data, m.Frame, m.Snapshot, m.Portfolio, IsoVirtualPositions.Measure))],
            [.. isoVirtuals.SelectMany(m => m.Evidence)]);
    }
}

internal sealed class PowerDashboardWidgetContribution : IProductDashboardWidgetContribution
{
    public string Kind => "power_tools";
    public string Name => "Power tools";
    public string Description => "Select one or more workspace identifiers, without duplicates.";
    public int CatalogOrder => 40;
    public ImmutableArray<string> AllowedItems { get; } = ["market", "delivery", "interval-series", "interval-curves", "power", "ppa", "physical-power", "rec-inventory"];
}

internal sealed class IsoFtrMarginMethodologyContribution : IProductMarginMethodologyContribution
{
    public ImmutableArray<string> Methodologies { get; } = ["IsoPjmFtrCredit", "IsoErcotCrrCredit"];

    public Task<MarginEvaluateResponse> EvaluateAsync(
        PreviewDatabase database,
        NpgsqlConnection connection,
        InputFrame frame,
        ScheduleContext exactContext,
        MarginEvaluateRequest request,
        CancellationToken ct) =>
        new IsoFtrSlice3Store(database).EvaluateIsoFtrCredit(
            connection,
            frame,
            exactContext,
            new EvaluateIsoFtrCreditRequest(
                request.Context,
                request.Methodology,
                request.IsoMarketCode,
                request.BookIds,
                request.PortfolioIds,
                request.IsoAccountId,
                request.ParameterSetVersion,
                request.MinimumPerMwhFloor,
                request.UndiversifiedAdderPerMwh,
                request.ForwardAuctionExposureMultiplier,
                request.NegativeObligationBufferMultiplier,
                request.PostedCreditLimit),
            ct);
}
