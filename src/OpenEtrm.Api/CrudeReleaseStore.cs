using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

// Both sides agree to end the obligation for barrels that were never delivered. A corrected quantity under the same business key replaces it.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeReleaseRequest([property: JsonRequired] FuturesReadRequest Context, [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid TradeId, [property: JsonRequired] int ExpectedRevision, [property: JsonRequired] int ExpectedVersion,
    [property: JsonRequired] string BusinessKey, [property: JsonRequired] string Profile, [property: JsonRequired] string EffectiveAt,
    [property: JsonRequired] string Evidence, [property: JsonRequired] string Quantity, [property: JsonRequired] string Policy);

public sealed class CrudeReleaseStore(PreviewDatabase database)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Refusal(string code) => code == "crude_released_capacity"
        ? "These barrels are already delivered, promised to a sale, planned in a parcel or released. A release cannot use a barrel that something else uses."
        : "Enter the barrels to release, when both sides agreed, and the written agreement. The delivery window must have opened.";

    // Barrels nobody will deliver any more, from the releases in force in the selected view.
    internal static Quantity Released(JsonElement state, ReferenceKey quantity) => new(state.GetProperty("releases").EnumerateArray()
        .Where(r => r.GetProperty("in_force").GetBoolean()).Aggregate(default(ExactDecimal), (sum, r) => sum + ExactDecimal.Parse(r.Text("quantity"))), quantity);

    public async Task<JsonElement> Save(NpgsqlConnection connection, InputFrame frame, CrudeReleaseRequest body, CancellationToken ct)
    {
        ExactDecimal.Parse(body.Quantity);
        TradingInstant.Parse(body.EffectiveAt, "crude_release_input");
        var payload = JsonSerializer.Serialize(body, Json);
        var first = await LifecycleNative.Read(connection, "SELECT security.crude_lifecycle_status($1,$2,$3::jsonb||'{\"commandKind\":\"release\"}')::text", ct,
            database.Manifest.CatalogId, body.OperationId, payload);
        if (first.TryGetProperty("eventId", out _)) return first;
        var context = await TradingBookingRead.Run(database, connection, frame, async (_, pinned) =>
        {
            await CrudePositions.Read(connection, database.Manifest, [], [], ct, trade: body.TradeId);
            return pinned.ContextId!.Value;
        }, ct, physicalMarket: PhysicalMarketSelection.Crude);
        return await LifecycleNative.Read(connection, "SELECT security.record_crude_release($1,$2::jsonb,$3,$4)::text", ct,
            database.Manifest.CatalogId, payload, frame.At, context);
    }
}
