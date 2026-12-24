using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.Shared.Temporal;
using static OpenEtrm.Api.Power.IsoGenerationRoutes;

namespace OpenEtrm.Api.Power;

internal sealed record GenerationDetermine(Guid RequestId, Guid TradeId, DateOnly OperatingDate,
    string? ValuationAt = null, string? KnownAt = null);
internal sealed record GenerationReceipt(Guid TradeId, DateOnly OperatingDate, int Sequence);

internal sealed partial class IsoGenerationStore
{
    private static IEnumerable<object> Changes(JsonElement previous, Line[] lines, ReferenceKey currency)
    {
        if (previous.ValueKind != JsonValueKind.Object) yield break;
        var old = previous.GetProperty("lines").EnumerateArray()
            .ToDictionary(l => (l.Text("side"), l.GetProperty("start").GetDateTimeOffset()));
        foreach (var line in lines)
        {
            var prior = old[(line.Side, line.Start)];
            var beforeState = prior.Text("state");
            var beforeAmount = prior.OptionalText("amount");
            if (beforeState == line.State && beforeAmount == line.Amount) continue;
            var label = (beforeState, line.State) switch
            {
                ("realised", "realised") => "adjustment",
                ("realised", _) => "realised_withdrawn",
                ("estimated", "estimated") => "estimate_restated",
                ("estimated", "realised") => "estimate_settled",
                ("estimated", "gap") => "estimate_withdrawn",
                ("gap", "estimated" or "realised") => "gap_resolved",
                _ => throw new MarketDataException("iso_generation_state", "Check the states of the two settlement lines.")
            };
            var inputs = new List<string>();
            void Compare(string name, object? input)
            {
                if (!JsonElement.DeepEquals(prior.GetProperty(name), JsonSerializer.SerializeToElement(input, Json)))
                    inputs.Add(name);
            }
            Compare("award", line.Award);
            Compare("instruction", line.Instruction);
            Compare("available", line.Available);
            Compare("meter", line.Meter);
            Compare("price", line.Price);
            yield return new
            {
                line.Side, line.Start, line.End, label, inputs, beforeState, afterState = line.State,
                beforeReason = prior.OptionalText("reason"), afterReason = line.Reason, beforeAmount,
                afterAmount = line.Amount,
                difference = ExactMoney.Parse(line.Amount ?? "0", currency)
                    .Subtract(ExactMoney.Parse(beforeAmount ?? "0", currency)).ToExactString()
            };
        }
    }

    private Task<JsonElement> Stored(NpgsqlConnection connection, Guid trade, DateOnly day, int? sequence, CancellationToken ct) =>
        Result(connection, ct, "SELECT security.iso_generation_receipt($1,$2,$3,$4::int)::text",
            Catalog, trade, day, (object?)sequence ?? DBNull.Value);

    internal async Task<JsonElement> Receipt(NpgsqlConnection connection, PinnedContext pin, GenerationReceipt request, CancellationToken ct)
    {
        if (pin.Context is { } historical)
            await TradingContext.Bind(connection, Catalog, historical, UserTime.EndOfDay(PublishedSchedules.ContextDate(historical), "UTC"), ct);
        var result = await Stored(connection, request.TradeId, request.OperatingDate, request.Sequence, ct);
        if (result.ValueKind != JsonValueKind.Object)
            throw new MarketDataException("iso_generation_receipt_missing", "Select an existing settlement receipt for this resource day.");
        return result;
    }

    private Task<JsonElement> Outcome(NpgsqlConnection connection, JsonElement pointer, CancellationToken ct) =>
        Receipt(connection, PinnedContext.Current(), pointer.Deserialize<GenerationReceipt>(Json)!, ct);

    internal async Task<IResult?> ReplayDetermination(NpgsqlConnection connection, Guid request, string digest, CancellationToken ct)
    {
        await using var query = ScheduleStore.Command(connection,
            "SELECT security.iso_generation_determination_replay($1,$2,$3)::text", Catalog, request, digest);
        if (await query.ExecuteScalarAsync(ct) is not string value) return null;
        return Results.Ok(await Outcome(connection, JsonSerializer.Deserialize<JsonElement>(value), ct));
    }

    internal async Task<JsonElement> Determine(NpgsqlConnection connection, GenerationDetermine request, string digest,
        CancellationToken ct)
    {
        var day = request.OperatingDate;
        // Resolve both Sides at one certified cut. Leave the bound read view before the write.
        var window = await database.TemporaryView(connection, "generation_settlement", () =>
            LoadWindow(connection, PinnedContext.Current(),
                new(request.TradeId, day, null, request.ValuationAt, request.KnownAt), true, ct), ct);
        var lines = window.Lines(day);
        var totals = new Totals(window.Terms.Market);
        foreach (var line in lines) totals.Add(line);
        var previous = await Stored(connection, request.TradeId, day, null, ct);
        var payload = JsonSerializer.Serialize(new
        {
            request.TradeId, window.BindingId, window.Revision, operatingDate = day,
            window.ValuationAt, window.KnownAt, inputSha256 = window.Hash(day, lines),
            daVersion = window.DayAhead.EconomicIdentity.Version, rtVersion = window.RealTime.EconomicIdentity.Version,
            previous = previous.ValueKind == JsonValueKind.Object ? previous.GetProperty("sequence").GetInt32() : 0,
            totals = totals.Summary(), lines, changes = Changes(previous, lines, window.Terms.Market.Currency)
        }, Json);
        var pointer = await Result(connection, ct, "SELECT security.iso_generation_determine($1,$2,$3,$4::jsonb)::text",
            Catalog, request.RequestId, digest, payload);
        return await Outcome(connection, pointer, ct);
    }
}
