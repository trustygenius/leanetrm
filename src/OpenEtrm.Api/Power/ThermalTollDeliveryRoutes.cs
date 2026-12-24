using System.Text.Json;
using Npgsql;
using OpenEtrm.Api.Modules;
using OpenEtrm.MarketData;
using static OpenEtrm.Api.Power.IsoGenerationRoutes;

namespace OpenEtrm.Api.Power;

internal sealed record TollSupplyReference(DateOnly GasDay, Guid ObligationId);
internal sealed record TollLink(Guid RequestId, Guid TollId, Guid GenerationId, int ExpectedVersion,
    string ContractedMw, string MonthlyFee, string? CreditRate, string FuelRule, TollSupplyReference[] Supply);
internal sealed record TollEvidence(Guid RequestId, Guid TollId, Guid GenerationId, int ExpectedVersion,
    string From, string To, string Source, string? Cause, string? Value);
internal sealed record TollRead(Guid TollId, Guid GenerationId, string ValuationAt, string KnownAt,
    string? CompareKnownAt = null, Guid? SnapshotId = null);

internal static class ThermalTollDeliveryRoutes
{
    private const string Path = "/physical/power-trades/delivery/";

    private static T Parse<T>(JsonElement body) where T : class
    {
        try { return body.Deserialize<T>(Json) ?? throw new JsonException(); }
        catch (JsonException)
        {
            throw new MarketDataException("thermal_toll_delivery_input", "Supply the complete delivery command and exact trade identities.");
        }
    }

    internal static void Map(ProductRouteHost host, ReadDeliverySupply? supply)
    {
        var op = host.CurrentMarketOperation("thermal_toll_delivery_context", "Choose working data to specify delivery cutoffs.");
        var store = new IsoGenerationStore(host.Database);
        var catalog = host.Database.Manifest.CatalogId;
        foreach (var kind in new[] { "link", "outage", "start" })
        {
            host.Api.MapPost(Path + kind, (HttpContext context, JsonElement body) =>
            {
                var link = kind == "link" ? Parse<TollLink>(body) : null;
                var evidence = link is null ? Parse<TollEvidence>(body) : null;
                var id = link?.RequestId ?? evidence!.RequestId;
                var digest = Digest(body.GetRawText());
                return op(context, "AmendTrade", null, async (connection, _, ct) =>
                {
                    if (link is not null)
                    {
                        if (link.Supply.Length > 4096 || link.Supply.Any(s => s is null || s.ObligationId == Guid.Empty)
                            || link.Supply.Distinct().Count() != link.Supply.Length)
                            throw new MarketDataException("thermal_toll_delivery_supply", "Select each obligation once per gas day.");
                        StructuredPowerPreview.Decimal(link.ContractedMw);
                        StructuredPowerPreview.Decimal(link.MonthlyFee);
                        if (link.CreditRate is { } rate) StructuredPowerPreview.Decimal(rate);
                        await store.ValidateDeliverySupply(connection, link, supply, ct);
                    }
                    else
                    {
                        if (string.IsNullOrWhiteSpace(evidence!.Source))
                            throw new MarketDataException("thermal_toll_delivery_evidence", "Identify the source of the assessment or withdrawal.");
                        if (evidence.Value is { } value) StructuredPowerPreview.Decimal(value);
                    }
                    context.Items["iso_write_attempted"] = true;
                    await using var write = ScheduleStore.Command(connection,
                        "SELECT security.thermal_delivery_save($1,$2,$3,$4::jsonb)::text", catalog, kind, digest, body.GetRawText());
                    var result = JsonSerializer.Deserialize<JsonElement>((string)(await write.ExecuteScalarAsync(ct))!);
                    return Results.Ok(result);
                }, async (connection, ct) =>
                {
                    await using var replay = ScheduleStore.Command(connection,
                        "SELECT security.thermal_delivery_replay($1,$2,$3,$4)::text", catalog, id, kind, digest);
                    return await replay.ExecuteScalarAsync(ct) is string row ? Results.Ok(JsonSerializer.Deserialize<JsonElement>(row)) : null;
                });
            });
        }
        host.Api.MapPost(Path + "read", (HttpContext context, JsonElement body) =>
        {
            var request = Parse<TollRead>(body);
            return op(context, "ReadTrades", request.SnapshotId, async (connection, pin, ct) =>
                Results.Ok(await store.Delivery(connection, pin, request, supply, ct)));
        });
    }
}
