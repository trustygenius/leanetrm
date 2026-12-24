using System.Globalization;
using Npgsql;
using OpenEtrm.Api.Modules;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

internal static class GasDeliverySupply
{
    internal static async Task<DeliverySupply> Read(NpgsqlConnection connection, PreviewDatabase database,
        Guid definition, string assignment, ReferenceKey quantity, DateOnly day, Guid[] obligations, CancellationToken ct)
    {
        static MarketDataException Invalid() => new("delivery_supply",
            "Select distinct visible receipts for the facility's exact fuel assignment, unit and delivery day.");
        var catalog = database.Manifest.CatalogId;
        var reference = quantity.Revision;
        var paths = await PreviewDatabase.Rows(connection, """
            SELECT jsonb_build_object('point',a.point_code,'clock',d.clock_code,'minute',d.day_start_minute)::text
            FROM market_data.gas_valuation_assignments a
            JOIN ref_data.gas_delivery_conventions d ON
              (d.catalog_id,d.revision_id,d.pipeline_code,d.zone_code,d.point_code,d.product_code)=
              (a.reference_catalog_id,a.reference_revision_id,a.pipeline_code,a.zone_code,a.point_code,a.product_code)
            JOIN market_data.curves c ON(c.catalog_id,c.revision_id,c.code)=(a.catalog_id,a.revision_id,a.curve_code)
            JOIN ref_data.quote_specifications q ON(q.catalog_id,q.revision_id,q.code)=(d.catalog_id,d.revision_id,c.quote_code)
            WHERE (a.catalog_id,a.revision_id,a.code,d.catalog_id,d.revision_id,q.quantity_code)=($1,$2,$3,$4,$5,$6)
            """, [catalog, definition, assignment, reference.CatalogId, reference.RevisionId, quantity.Code], ct);
        if (paths.Length != 1 || obligations.Length > 256 || obligations.Distinct().Count() != obligations.Length)
            throw Invalid();
        var path = paths[0];
        DeliverySupply result = new(new(reference, path.Text("point")), new(reference, path.Text("clock")),
            int.Parse(path.Text("minute"), CultureInfo.InvariantCulture), []);
        if (obligations.Length == 0) return result;

        var receipts = await PreviewDatabase.Rows(connection, """
            SELECT to_jsonb(o)::text FROM trading.gas_delivery_obligations o
            JOIN trading.gas_component_terms m USING(catalog_id,instrument_id,slot)
            WHERE o.catalog_id=$1 AND o.id=ANY($2::uuid[]) AND m.role='physical' AND m.direction=1
             AND (m.definition_revision_id,m.assignment_code)=($3,$4) AND m.delivery_from<=$5 AND m.delivery_to>$5
            """, [catalog, obligations, definition, assignment, day], ct);
        if (receipts.Length != obligations.Length) throw Invalid();
        // An old binding can remain visible after an amendment but no longer own this day.
        var positions = await GasPositions.Read(connection, database.Manifest, [], [], ct,
            trades: [.. receipts.Select(r => r.Id("trade_id"))]);
        foreach (var receipt in receipts)
            if (!positions.Any(p => p.Trade == receipt.Id("trade_id") && p.Binding == receipt.Id("instrument_id") &&
                p.BindingRevision == int.Parse(receipt.Text("origin_revision"), CultureInfo.InvariantCulture) && p.Coverage?.Contains(day) != false))
                throw Invalid();

        // Every table's access policies repeat those of its parents. Planning a join from the
        // obligations down to the revisions takes seconds, so read the series on their own first.
        var series = (await PreviewDatabase.Rows(connection, """
            SELECT jsonb_build_object('id',s.id,'obligation',s.obligation_id,'kind',s.kind)::text
            FROM trading.gas_quantity_series s WHERE s.catalog_id=$1 AND s.obligation_id=ANY($2::uuid[])
            """, [catalog, obligations], ct)).ToDictionary(s => s.Id("id"));
        var history = await PreviewDatabase.Rows(connection, """
            SELECT jsonb_build_object('series',r.series_id,'id',r.id,'status',r.status,
              'revision',r.revision,'effective',r.effective_at,'known',k.known_from,'amount',r.quantity::text)::text
            FROM trading.gas_quantity_revisions r
            JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(r.catalog_id,r.publication_order)
            WHERE r.catalog_id=$1 AND r.series_id=ANY($2::uuid[]) AND r.day=$3
            """, [catalog, series.Keys.ToArray(), day], ct);
        var trades = receipts.ToDictionary(r => r.Id("id"), r => r.Id("trade_id"));
        return result with
        {
            Revisions = [.. history.Select(r =>
            {
                var source = series[r.Id("series")];
                var obligation = source.Id("obligation");
                return new DeliveryRevision(trades[obligation], obligation, r.Id("id"),
                    source.Text("kind"), r.Text("status"), int.Parse(r.Text("revision"), CultureInfo.InvariantCulture),
                    r.GetProperty("effective").GetDateTimeOffset(), r.GetProperty("known").GetDateTimeOffset(),
                    r.OptionalText("amount") is { } value ? ExactDecimal.Parse(value) : null);
            })]
        };
    }
}
