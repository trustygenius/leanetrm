using System.Collections.Immutable;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Integrations.Synthetic;

namespace OpenEtrm.Api;

internal sealed record SyntheticSettlementImport(string? Venue, string? Revision);

internal sealed record SyntheticMarginRow(string Venue, string Revision, DateOnly BusinessDate, string Listing,
    string Source, string SourceRevision, string? Replaces, DateTimeOffset ObservedAt, DateTimeOffset PublishedAt,
    DateTimeOffset KnownAt, DateTimeOffset ImportedAt, string Price, string Margin, string? MarginChange, string Currency,
    string BasePv, string DownPv, string UpPv, string Method, string EngineVersion, string ParameterRevision, string ReceiptId);

internal sealed record SyntheticMarginDesk(bool CanImport, ImmutableArray<SyntheticMarginRow> Rows);

internal static class SyntheticExchangeMargin
{
    public static async Task<SyntheticMarginDesk> Read(NpgsqlConnection connection, Guid catalog, CancellationToken ct)
    {
        var canImport = await PreviewDatabase.HasPermission(connection, "ImportObservations", ct);
        await using var command = ScheduleStore.Command(connection, """
            SELECT r.venue,r.stage,r.business_date,r.listing,r.source_code,r.source_revision,p.source_revision,
                   r.observed_at,r.published_at,r.known_at,r.imported_at,r.price::text,r.margin::text,
                   (r.margin-p.margin)::text,r.currency,r.base_pv::text,r.down_pv::text,r.up_pv::text,
                   r.method,r.engine_version,r.parameter_revision,r.receipt_id
            FROM preview_exchange.settlement_imports r
            LEFT JOIN preview_exchange.settlement_imports p
              ON (p.catalog_id,p.venue,p.business_date,p.stage)=(r.catalog_id,r.venue,r.business_date,r.replaces_stage)
            WHERE r.catalog_id=$1
            ORDER BY r.venue,r.business_date,r.stage
            """, catalog);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = ImmutableArray.CreateBuilder<SyntheticMarginRow>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new(reader.GetString(0), reader.GetInt16(1) == 1 ? "original" : "corrected",
                reader.GetFieldValue<DateOnly>(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7),
                reader.GetFieldValue<DateTimeOffset>(8), reader.GetFieldValue<DateTimeOffset>(9), reader.GetFieldValue<DateTimeOffset>(10),
                reader.GetString(11), reader.GetString(12), reader.IsDBNull(13) ? null : reader.GetString(13),
                reader.GetString(14), reader.GetString(15), reader.GetString(16), reader.GetString(17),
                reader.GetString(18), reader.GetString(19), reader.GetString(20), reader.GetString(21)));
        }
        return new(canImport, rows.ToImmutable());
    }

    public static async Task<SyntheticMarginDesk> Import(NpgsqlConnection connection, Guid catalog,
        SyntheticSettlementImport input, CancellationToken ct)
    {
        var exchange = input.Venue switch
        {
            "cme" => SyntheticExchange.Cme,
            "ice" => SyntheticExchange.Ice,
            _ => throw new MarketDataException("synthetic_exchange", "Choose the synthetic CME or ICE settlement source.")
        };
        var (stage, cutoff) = input.Revision switch
        {
            "original" => ((short)1, SyntheticExchangeDemo.OriginalCutoff),
            "corrected" => ((short)2, SyntheticExchangeDemo.CorrectedCutoff),
            _ => throw new MarketDataException("synthetic_settlement_revision", "Choose the original settlement or the correction.")
        };
        // A repeated command returns the first committed receipt, even across preview sessions.
        var current = await Read(connection, catalog, ct);
        if (current.Rows.Any(row => row.Venue == input.Venue && row.Revision == input.Revision))
            return current;
        if (stage == 2 && !current.Rows.Any(row => row.Venue == input.Venue && row.Revision == "original"))
            throw new MarketDataException("synthetic_original_required", "Import the original settlement for this venue before its correction.");

        var result = await SyntheticExchangeDemo.Run(exchange, cutoff, ct);
        var row = result.Settlement;
        var receipt = result.Margin;
        string Pv(string code) => receipt.Components.Single(component => component.Code == code).Amount.Amount.ToString();

        await using var command = ScheduleStore.Command(connection, """
            INSERT INTO preview_exchange.settlement_imports
                (catalog_id,venue,business_date,stage,replaces_stage,listing,source_code,source_revision,
                 observed_at,published_at,known_at,price,margin,currency,base_pv,down_pv,up_pv,method,engine_version,parameter_revision,receipt_id)
            VALUES ($1,$2,$3,$4,CASE WHEN $4=2 THEN 1 END,$5,$6,$7,$8,$9,$10,$11::numeric,$12::numeric,$13,
                    $14::numeric,$15::numeric,$16::numeric,$17,$18,$19,$20)
            ON CONFLICT (catalog_id,venue,business_date,stage) DO NOTHING
            """, catalog, input.Venue!, row.BusinessDate, stage, row.Mapping.Listing, row.Source.Code, row.SourceRevision,
            row.ObservedAt, row.PublishedAt, row.KnownAt, row.Value.ToString(), receipt.Total.Amount.ToString(), receipt.Total.Currency.Code,
            Pv("base-pv"), Pv("down-pv"), Pv("up-pv"), receipt.Run.Method.Code, receipt.Run.EngineVersion,
            receipt.Run.ParametersRevision, receipt.ResultId);
        await command.ExecuteNonQueryAsync(ct);
        return await Read(connection, catalog, ct);
    }
}
