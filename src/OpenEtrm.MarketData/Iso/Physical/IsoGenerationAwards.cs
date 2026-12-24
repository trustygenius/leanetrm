using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace OpenEtrm.MarketData.Iso.Physical;

public sealed record IsoGenerationAward(DateTimeOffset Start, int Occurrence, ExactDecimal Mw);

// A file declares a complete operating day. Partial corrections use individual intervals.
// The explicit offset identifies the instant, occurrence checks the local market label.
public static class IsoGenerationAwards
{
    public static ImmutableArray<IsoGenerationAward> NotCleared(IsoGenerationTerms position, DateOnly day)
    {
        if (day < position.From || day >= position.To)
            throw new MarketDataException("iso_generation_day", "Choose an operating day within the participation term.");
        return [..position.DayAhead(day).Select(x => new IsoGenerationAward(x.Start, x.Occurrence, default))];
    }

    public static ImmutableArray<IsoGenerationAward> Parse(IsoGenerationTerms position, DateOnly day, string document)
    {
        static MarketDataException Invalid() => new("iso_generation_awards",
            "Supply start,occurrence,mw and one ordered row per PJM hour with an explicit offset and nonnegative MW.");
        if (string.IsNullOrEmpty(document) || Encoding.UTF8.GetByteCount(document) > 1_000_000)
            throw Invalid();
        using var reader = new StringReader(document);
        if (reader.ReadLine() != "start,occurrence,mw") throw Invalid();
        var hours = NotCleared(position, day).ToBuilder();
        for (var i = 0; i < hours.Count; i++)
        {
            var row = reader.ReadLine();
            if (row is null || row.Length > 96) throw Invalid();
            var fields = row.Split(',');
            if (fields.Length != 3 ||
                !DateTimeOffset.TryParseExact(fields[0],
                    ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start) ||
                start != hours[i].Start ||
                fields[1] != hours[i].Occurrence.ToString(CultureInfo.InvariantCulture) ||
                !ExactDecimal.TryParse(fields[2], out var mw) || mw.CompareTo(default) < 0)
                throw Invalid();
            hours[i] = hours[i] with { Mw = mw };
        }
        if (reader.ReadLine() is not null) throw Invalid();
        return hours.MoveToImmutable();
    }
}
