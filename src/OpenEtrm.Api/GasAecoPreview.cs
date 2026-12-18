using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasAecoPreview(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] ReferenceKey Calendar,
    [property: JsonRequired] string Product,
    [property: JsonRequired] DateOnly DeliveryMonth,
    [property: JsonRequired] ImmutableArray<AecoScreenTrade> Observations,
    [property: JsonRequired] AecoFxBenchmark? Fx,
    [property: JsonRequired] ExactDecimal Spread,
    [property: JsonRequired] ExactDecimal DailyQuantity)
{
    internal async Task<object> Read(NpgsqlConnection connection, PreviewData data, CancellationToken ct)
    {
        var prepared = await Prepare(connection, data, Fx is null ? [Calendar] : [Calendar, Fx.Calendar], ct);
        return Aeco7A.Preview(new(Product, DeliveryMonth, Observations, Fx, Spread, DailyQuantity),
            CalendarDefinitions.From(prepared, Calendar), Fx is null ? null : CalendarDefinitions.From(prepared, Fx.Calendar));
    }

    internal static async Task<PreviewData> Prepare(NpgsqlConnection connection, PreviewData data,
        ReferenceKey[] calendars, CancellationToken ct)
    {
        if (calendars.Any(key => key.Revision.CatalogId == Guid.Empty || key.Revision.RevisionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(key.Code)))
            throw new MarketDataException("aeco_calendar", "Select exact business calendars for the requested product.");
        try { return await SideCalendarPolicies.PrepareReferences(connection, data, calendars, ct); }
        catch (PostgresException e) when (e.SqlState == "P0001" && e.MessageText == "calendar_reference")
        {
            throw new MarketDataException("calendar_reference", "The selected calendar is unavailable in this view.", e);
        }
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasAecoOptionPreview(
    [property: JsonRequired] FuturesReadRequest Context,
    [property: JsonRequired] ReferenceKey TradingCalendar,
    [property: JsonRequired] ReferenceKey ClearingCalendar,
    [property: JsonRequired] DateOnly DeliveryMonth,
    [property: JsonRequired] string Right,
    [property: JsonRequired] ExactDecimal Strike,
    [property: JsonRequired] string ReferencePrice,
    [property: JsonRequired] DateOnly PublicationDate,
    [property: JsonRequired] ExactDecimal PriceUsdPerMmbtu)
{
    internal async Task<object> Read(NpgsqlConnection connection, PreviewData data, CancellationToken ct)
    {
        var prepared = await GasAecoPreview.Prepare(connection, data, [TradingCalendar, ClearingCalendar], ct);
        return Aeco7A.Option(new(DeliveryMonth, Right, Strike, ReferencePrice, PublicationDate, PriceUsdPerMmbtu),
            CalendarDefinitions.From(prepared, TradingCalendar), CalendarDefinitions.From(prepared, ClearingCalendar));
    }
}
