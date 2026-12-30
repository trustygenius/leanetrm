using System.Collections.Immutable;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

// Where barrels lie: identical barrels of one grade at one custody point share one price in each book.
internal sealed record CrudeStockPlace(Guid Book, Guid DeliveryCatalog, string Grade, string Facility, string CustodyPoint);

// The published price somebody named for the barrels in one place, from its effective instant until the next choice.
internal sealed record CrudeStockPrice(CrudeStockPlace Place, Guid Definition, string Assignment, string Curve, string CurveName, Guid Contract,
    string DeliveryFrom, string DeliveryTo, DateTimeOffset ExpiryAt, ReferenceKey Quantity, ReferenceKey Currency)
{
    internal Guid Id { get; init; }
    internal int Revision { get; init; }
    internal DateTimeOffset EffectiveAt { get; init; }
    internal string Evidence { get; init; } = "";
    internal string ChosenBy { get; init; } = "";
    // The close it was named on, the barrels in store there, and what the change of price alone did to their value.
    internal DateTimeOffset MeasuredAt { get; init; }
    internal string StoredQuantity { get; init; } = "0";
    internal string? PriceBasisChange { get; init; }
    internal CurveRequest Mark
    {
        get
        {
            var revision = new DefinitionRevision(CatalogId, Definition);
            return new(new(revision, Curve), new(revision, Contract));
        }
    }
    internal required Guid CatalogId { get; init; }
    internal OwnedStockInstrument Stock() => OwnedStockInstrument.At(Mark, Quantity, Currency);
}

internal static class CrudeStockPriceStore
{
    // A person has this long to name the next price before the current one stops valuing the barrels.
    internal const int WarningDays = 14;

    internal static string Refusal(string code) => code switch
    {
        "crude_stock_price_denied" => "Naming a price for barrels in store needs permission to run valuations.",
        "crude_stock_price_conflict" => "Somebody has named another price for these barrels, or this request was already used for a different choice. Reload them before choosing again.",
        "crude_stock_price_source" => "Choose a price that is published for this grade and custody point.",
        "crude_stock_price_expired" => "This price has already expired. Choose one that is still trading.",
        "crude_stock_price_backdated" => "A later choice already exists for these barrels. Open a close at or after it, and start the new price there.",
        "crude_stock_price_start" => "Start the price no later than the selected close, and no earlier than the first day that this price applies.",
        "crude_stock_price_moved" => "The barrels in store have changed since you read them. Reload them and preview the price again.",
        _ => "Name the place, the published price, when it starts and the reason for choosing it."
    };

    // Every choice the bound view knows, oldest first. The last one of a place values its barrels.
    internal static async Task<ImmutableArray<CrudeStockPrice>> Read(NpgsqlConnection connection, Guid catalog, IEnumerable<Guid> books, CancellationToken ct)
    {
        var rows = await LifecycleNative.Read(connection, "SELECT security.read_crude_stock_prices($1,$2::uuid[])::text", ct, catalog, books.Distinct().ToArray());
        return [..rows.EnumerateArray().Select(row => Proposed(row,
            new(row.Id("book_id"), row.Id("delivery_catalog_id"), row.Text("grade_code"), row.Text("facility_code"), row.Text("custody_point_code")), catalog) with
        {
            Id = row.Id("id"), Revision = row.GetProperty("revision").GetInt32(), EffectiveAt = CrudeLifecycleStore.Time(row, "effective_at"),
            Evidence = row.Text("evidence"), ChosenBy = row.Text("chosen_by"), MeasuredAt = CrudeLifecycleStore.Time(row, "measured_at"), StoredQuantity = row.Text("quantity"), PriceBasisChange = row.OptionalText("price_basis_change")
        })];
    }

    // A published price for one place that nobody has recorded yet.
    internal static CrudeStockPrice Proposed(JsonElement row, CrudeStockPlace place, Guid catalog)
    {
        var reference = new ReferenceRevision(row.Id("reference_catalog_id"), row.Id("reference_revision_id"));
        return new(place, row.Id("definition_revision_id"), row.Text("assignment_code"), row.Text("curve_code"), row.Text("curve_name"), row.Id("contract_id"),
            row.Text("delivery_from"), row.Text("delivery_to"), CrudeLifecycleStore.Time(row, "expiry_at"),
            new(reference, row.Text("quantity_code")), new(reference, row.Text("currency_code"))) { CatalogId = catalog };
    }

    // Barrels keep the quantity definition their trade was booked with. A price published later may name another revision of it, and
    // both must then define the same volume in the same unit. A conversion that only one of them knows says nothing about the unit, but
    // one that they state differently means that the unit itself changed. Nothing is converted.
    internal static async Task<bool> SameQuantity(NpgsqlConnection connection, ReferenceKey barrels, ReferenceKey price, CancellationToken ct)
    {
        if (barrels == price) return true;
        await using var command = ScheduleStore.Command(connection, """
            SELECT count(*)=2 AND count(DISTINCT jsonb_build_array(q.commodity_code,q.basis_code,q.unit_code,
             d.mass_power,d.length_power,d.time_power,d.temperature_power,d.amount_power,d.current_power,d.luminous_power))=1
             AND NOT EXISTS(SELECT 1 FROM ref_data.unit_conversions c JOIN ref_data.unit_conversions o ON(o.from_unit_code,o.to_unit_code)=(c.from_unit_code,c.to_unit_code)
              WHERE(c.catalog_id,c.revision_id)=($1,$2) AND(o.catalog_id,o.revision_id)=($4,$5) AND min(q.unit_code::text) IN(c.from_unit_code,c.to_unit_code)
              AND c.factor_numerator*o.factor_denominator<>o.factor_numerator*c.factor_denominator)
            FROM ref_data.quantity_specifications q JOIN ref_data.dimensions d ON(d.catalog_id,d.revision_id,d.code)=(q.catalog_id,q.revision_id,q.dimension_code)
            WHERE(q.catalog_id,q.revision_id,q.code) IN(($1,$2,$3),($4,$5,$6))
            """, barrels.Revision.CatalogId, barrels.Revision.RevisionId, barrels.Code, price.Revision.CatalogId, price.Revision.RevisionId, price.Code);
        return Equals(await command.ExecuteScalarAsync(ct), true);
    }

    internal static ImmutableDictionary<CrudeStockPlace, CrudeStockPrice> Current(ImmutableArray<CrudeStockPrice> known) =>
        known.GroupBy(p => p.Place).ToImmutableDictionary(g => g.Key, g => g.MaxBy(p => p.Revision)!);
}
