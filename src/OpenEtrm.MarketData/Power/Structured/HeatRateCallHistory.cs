using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenEtrm.MarketData.Power.Structured;

public sealed partial class HeatRateCallSettlement
{
    // Retain inputs only. On recovery the caller supplies the independently
    // held trade and schedule. Never trust a supplied outcome or cash amount.
    private sealed record Journal(string Version, Guid Trade, Guid Book, Guid Binding, Guid Instrument, string Economics,
        string Capacity, ReferenceKey PowerSource, ReferenceKey FuelSource, bool IntervalPrices, string Premium,
        DateTimeOffset PremiumAt, string CapacityRate, string Increment, CashTieRule TieRule, ImmutableArray<Entry> Entries);
    private sealed record Entry(Guid Id, DateOnly Day, DateTimeOffset AsOf, DateTimeOffset KnownAt, DateTimeOffset? Due,
        ImmutableArray<Point> Power, Point Fuel);
    private sealed record Point(Guid Id, Guid? CorrectsId, CurveRequest Request, DateOnly Day, DeliveryInterval? Interval,
        string Price, DateTimeOffset PublishedAt, DateTimeOffset KnownAt)
    {
        internal static Point From(HeatRateCallFixing fixing) => new(fixing.Id, fixing.CorrectsId, fixing.Request,
            fixing.IndexDay, fixing.Interval, fixing.Price.Value.ToString(), fixing.PublishedAt, fixing.KnownAt);

        internal HeatRateCallFixing Read(ReferenceKey source, QuoteSpecification quote) =>
            new(Id, CorrectsId, Request, Day, Interval, source, new(ExactDecimal.Parse(Price), quote),
                PublicationState.Final, PublishedAt, KnownAt);
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false, RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private Journal Header(ImmutableArray<Entry> entries) => new("heat_rate_call_determinations_v1",
        Trade.Id, Trade.BookId, binding.Id, binding.RetainedInstrumentId, binding.Instrument.EconomicIdentity.Digest,
        binding.Quantity.Amount.ToString(), powerSource, fuelSource, intervalPrices, charges.Premium.Amount.ToString(),
        charges.PremiumAt, charges.CapacityPerMwDay.Amount.ToString(), charges.Rounding.Increment.ToString(),
        charges.Rounding.TieRule, entries);

    public byte[] WriteHistory() => JsonSerializer.SerializeToUtf8Bytes(Header([.. History.Select(d =>
        new Entry(d.Record.Id, d.Record.DeliveryDay, d.Record.AsOf, d.Record.KnownAt, d.Record.CorrectionDueAt,
            [.. d.Record.Power.Select(Point.From)], Point.From(d.Record.Fuel!)))]), Json);

    public HeatRateCallSettlement Replay(ReadOnlySpan<byte> history)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<Journal>(history, Json);
            if (!History.IsEmpty || saved is null || saved.Entries.IsDefault || saved != Header(saved.Entries))
                throw InvalidHistory();
            var result = this;
            foreach (var entry in saved.Entries)
            {
                if (entry?.Fuel is null || entry.Power.IsDefaultOrEmpty || entry.Power.Any(p => p is null))
                    throw InvalidHistory();
                var next = result.Record(new(entry.Id, entry.Day, entry.AsOf, entry.KnownAt,
                    [.. entry.Power.Select(p => p.Read(powerSource, terms.PowerQuote))],
                    entry.Fuel.Read(fuelSource, terms.FuelQuote), entry.Due));
                if (next == result) throw InvalidHistory();
                result = next;
            }
            return result;
        }
        catch (Exception error) when (error is JsonException or FormatException or OverflowException)
        {
            throw InvalidHistory();
        }
    }

    private static MarketDataException InvalidHistory() => new("heat_rate_call_history",
        "Replay the complete determination history against its original trade binding and cash terms.");
}
