using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Fx;

public sealed record FxTableEntry(
    ReferenceKey BaseCurrency,
    ReferenceKey QuoteCurrency,
    DateOnly ValueDate,
    ExactDecimal Rate,
    bool IsSpot);

public sealed record FxTableLeg(
    ReferenceKey BaseCurrency,
    ReferenceKey QuoteCurrency,
    bool Inverse);

public sealed record FxTablePath(
    ReferenceKey SourceCurrency,
    ReferenceKey TargetCurrency,
    ImmutableArray<FxTableLeg> Legs);

public sealed record FxTableQuote(
    Guid TableId,
    int Revision,
    string Code,
    ReferenceKey BaseCurrency,
    ReferenceKey QuoteCurrency,
    DateOnly ValueDate,
    SignedRatio Rate,
    DateOnly SpotDate,
    string InterpolationPolicy,
    string ExtrapolationPolicy,
    DateTimeOffset EffectiveAt,
    DateTimeOffset KnownAt,
    ImmutableArray<FxTableEntry> UsedPillars);

/// <summary>
/// An immutable, versioned user-supplied FX spot/forward table with explicit
/// interpolation, extrapolation, quote-direction and triangulation contracts.
/// Missing pairs, out-of-range dates under no-extrapolation, or ambiguous
/// currency paths raise structured errors rather than substituting defaults.
/// </summary>
public sealed class FxObservedTable
{
    public const string TablePolicy = "fx_observed_forward_table_v1";
    public const string LinearDaysInterpolation = "fx_table_linear_days_v1";
    public const string ExactPillarOnly = "fx_table_exact_pillar_only_v1";
    public const string SpotOnly = "fx_table_spot_only_v1";
    public const string NoExtrapolation = "none";
    public const string FlatNearestPillar = "flat_nearest_pillar_v1";
    public const int MaximumEntries = 2048;

    private readonly ImmutableDictionary<(ReferenceKey Base, ReferenceKey Quote), ImmutableArray<FxTableEntry>> pairs;

    public Guid CatalogId { get; }
    public Guid TableId { get; }
    public int Revision { get; }
    public string Code { get; }
    public string Name { get; }
    public ReferenceRevision ReferenceRevision { get; }
    public DateOnly SpotDate { get; }
    public string InterpolationPolicy { get; }
    public string ExtrapolationPolicy { get; }
    public DateTimeOffset EffectiveAt { get; }
    public DateTimeOffset KnownAt { get; }
    public ImmutableArray<FxTableEntry> Entries { get; }

    public FxObservedTable(
        Guid catalogId,
        Guid tableId,
        int revision,
        string code,
        string name,
        ReferenceRevision referenceRevision,
        DateOnly spotDate,
        string interpolationPolicy,
        string extrapolationPolicy,
        DateTimeOffset effectiveAt,
        DateTimeOffset knownAt,
        ImmutableArray<FxTableEntry> entries)
    {
        if (catalogId == Guid.Empty || tableId == Guid.Empty || revision < 1 ||
            string.IsNullOrWhiteSpace(code) || code.Length > 64 || code.Trim() != code ||
            string.IsNullOrWhiteSpace(name) || name.Length > 120 || name.Trim() != name ||
            referenceRevision.CatalogId == Guid.Empty || referenceRevision.RevisionId == Guid.Empty ||
            spotDate.Year is < 1901 or > 2199 ||
            !TradingInstant.IsSupported(effectiveAt) || !TradingInstant.IsSupported(knownAt))
            throw new MarketDataException("fx_table_definition", "Supply complete exact FX table identity, reference revision, spot date and UTC timestamps.");

        if (interpolationPolicy is not (LinearDaysInterpolation or ExactPillarOnly or SpotOnly))
            throw new MarketDataException("fx_table_policy", "Select an explicit supported FX table interpolation policy.");
        if (extrapolationPolicy is not (NoExtrapolation or FlatNearestPillar))
            throw new MarketDataException("fx_table_policy", "Select an explicit supported FX table extrapolation policy.");
        if (entries.IsDefaultOrEmpty || entries.Length > MaximumEntries)
            throw new MarketDataException("fx_table_entries", $"Supply between 1 and {MaximumEntries} explicit FX rate rows.");

        var byPair = new Dictionary<(ReferenceKey Base, ReferenceKey Quote), List<FxTableEntry>>();
        var unorderedPairs = new HashSet<(ReferenceKey First, ReferenceKey Second)>();
        foreach (var entry in entries)
        {
            if (entry is null)
                throw new MarketDataException("fx_table_entries", "Every FX table row must be explicit.");
            Money.RequireKey(entry.BaseCurrency);
            Money.RequireKey(entry.QuoteCurrency);
            if (entry.BaseCurrency.Revision != referenceRevision || entry.QuoteCurrency.Revision != referenceRevision)
                throw new MarketDataException("fx_table_entries", "Every currency in an FX table must belong to the table's exact reference revision.");
            if (string.Equals(entry.BaseCurrency.Code, entry.QuoteCurrency.Code, StringComparison.OrdinalIgnoreCase))
                throw new MarketDataException("fx_table_entries", "An FX pair requires two distinct currencies.");
            if (entry.ValueDate.Year is < 1901 or > 2199)
                throw new MarketDataException("fx_table_entries", "Every FX pillar requires a valid value date.");
            if (entry.Rate.CompareTo(default) <= 0)
                throw new MarketDataException("fx_factor", "Every FX rate in a table must be strictly positive.");
            if (interpolationPolicy == SpotOnly && !entry.IsSpot)
                throw new MarketDataException("fx_table_entries", "A spot-only FX table requires every row to be marked as a spot quote.");

            var pairKey = (entry.BaseCurrency, entry.QuoteCurrency);
            if (!byPair.TryGetValue(pairKey, out var list))
            {
                var ordered = string.CompareOrdinal(entry.BaseCurrency.Code, entry.QuoteCurrency.Code) < 0
                    ? (entry.BaseCurrency, entry.QuoteCurrency)
                    : (entry.QuoteCurrency, entry.BaseCurrency);
                if (!unorderedPairs.Add(ordered))
                    throw new MarketDataException("fx_table_entries",
                        $"FX table cannot declare both '{entry.BaseCurrency.Code}/{entry.QuoteCurrency.Code}' and its inverse '{entry.QuoteCurrency.Code}/{entry.BaseCurrency.Code}'; choose one canonical quote direction per pair.");
                list = [];
                byPair.Add(pairKey, list);
            }
            list.Add(entry);
        }

        var builder = ImmutableDictionary.CreateBuilder<(ReferenceKey Base, ReferenceKey Quote), ImmutableArray<FxTableEntry>>();
        foreach (var (pairKey, list) in byPair)
        {
            list.Sort((a, b) => a.ValueDate.CompareTo(b.ValueDate));
            for (var i = 1; i < list.Count; i++)
                if (list[i].ValueDate == list[i - 1].ValueDate)
                    throw new MarketDataException("fx_table_entries",
                        $"Duplicate value date {list[i].ValueDate:yyyy-MM-dd} for pair '{pairKey.Base.Code}/{pairKey.Quote.Code}'.");
            if (list.Count(e => e.IsSpot) > 1)
                throw new MarketDataException("fx_table_entries",
                    $"Pair '{pairKey.Base.Code}/{pairKey.Quote.Code}' can declare at most one spot pillar.");
            builder.Add(pairKey, [.. list]);
        }

        CatalogId = catalogId;
        TableId = tableId;
        Revision = revision;
        Code = code;
        Name = name;
        ReferenceRevision = referenceRevision;
        SpotDate = spotDate;
        InterpolationPolicy = interpolationPolicy;
        ExtrapolationPolicy = extrapolationPolicy;
        EffectiveAt = effectiveAt;
        KnownAt = knownAt;
        Entries = [.. entries.OrderBy(e => e.BaseCurrency.Code, StringComparer.Ordinal)
            .ThenBy(e => e.QuoteCurrency.Code, StringComparer.Ordinal)
            .ThenBy(e => e.ValueDate)];
        pairs = builder.ToImmutable();
    }

    public ImmutableArray<(ReferenceKey Base, ReferenceKey Quote)> Pairs =>
        [.. pairs.Keys.OrderBy(k => k.Base.Code, StringComparer.Ordinal).ThenBy(k => k.Quote.Code, StringComparer.Ordinal)];

    public ImmutableArray<FxTableEntry> PillarsFor(ReferenceKey baseCurrency, ReferenceKey quoteCurrency) =>
        pairs.TryGetValue((baseCurrency, quoteCurrency), out var list)
            ? list
            : throw new MarketDataException("fx_rate_missing", $"Pair '{baseCurrency.Code}/{quoteCurrency.Code}' is absent from FX table '{Code}'.");

    public FxTableQuote QuoteSpot(ReferenceKey baseCurrency, ReferenceKey quoteCurrency)
    {
        var pillars = PillarsFor(baseCurrency, quoteCurrency);
        var spot = pillars.SingleOrDefault(p => p.IsSpot);
        if (spot is not null)
            return new(TableId, Revision, Code, baseCurrency, quoteCurrency, spot.ValueDate,
                Ratio(spot.Rate), SpotDate, InterpolationPolicy, ExtrapolationPolicy, EffectiveAt, KnownAt, [spot]);
        return QuotePair(baseCurrency, quoteCurrency, SpotDate);
    }

    public FxTableQuote QuotePair(ReferenceKey baseCurrency, ReferenceKey quoteCurrency, DateOnly valueDate)
    {
        if (valueDate.Year is < 1901 or > 2199)
            throw new MarketDataException("fx_date", "Query FX tables using a valid contractual value date.");
        var pillars = PillarsFor(baseCurrency, quoteCurrency);
        var exact = pillars.FirstOrDefault(p => p.ValueDate == valueDate);
        if (exact is not null)
            return new(TableId, Revision, Code, baseCurrency, quoteCurrency, valueDate,
                Ratio(exact.Rate), SpotDate, InterpolationPolicy, ExtrapolationPolicy, EffectiveAt, KnownAt, [exact]);

        var first = pillars[0];
        var last = pillars[^1];
        if (valueDate < first.ValueDate)
        {
            if (ExtrapolationPolicy == FlatNearestPillar)
                return new(TableId, Revision, Code, baseCurrency, quoteCurrency, valueDate,
                    Ratio(first.Rate), SpotDate, InterpolationPolicy, ExtrapolationPolicy, EffectiveAt, KnownAt, [first]);
            throw new MarketDataException("fx_table_coverage",
                $"Value date {valueDate:yyyy-MM-dd} precedes the earliest FX pillar ({first.ValueDate:yyyy-MM-dd}) for '{baseCurrency.Code}/{quoteCurrency.Code}' under policy '{ExtrapolationPolicy}'.");
        }
        if (valueDate > last.ValueDate)
        {
            if (ExtrapolationPolicy == FlatNearestPillar)
                return new(TableId, Revision, Code, baseCurrency, quoteCurrency, valueDate,
                    Ratio(last.Rate), SpotDate, InterpolationPolicy, ExtrapolationPolicy, EffectiveAt, KnownAt, [last]);
            throw new MarketDataException("fx_table_coverage",
                $"Value date {valueDate:yyyy-MM-dd} follows the latest FX pillar ({last.ValueDate:yyyy-MM-dd}) for '{baseCurrency.Code}/{quoteCurrency.Code}' under policy '{ExtrapolationPolicy}'.");
        }

        if (InterpolationPolicy == ExactPillarOnly || InterpolationPolicy == SpotOnly)
            throw new MarketDataException("fx_table_coverage",
                $"Value date {valueDate:yyyy-MM-dd} has no exact pillar for '{baseCurrency.Code}/{quoteCurrency.Code}' under policy '{InterpolationPolicy}'.");

        // Linear exact rational interpolation in calendar days between bracketing pillars.
        FxTableEntry lower = first, upper = last;
        for (var i = 0; i < pillars.Length - 1; i++)
        {
            if (pillars[i].ValueDate < valueDate && valueDate < pillars[i + 1].ValueDate)
            {
                lower = pillars[i];
                upper = pillars[i + 1];
                break;
            }
        }
        var totalDays = upper.ValueDate.DayNumber - lower.ValueDate.DayNumber;
        var elapsedDays = valueDate.DayNumber - lower.ValueDate.DayNumber;
        var r1 = Ratio(lower.Rate);
        var r2 = Ratio(upper.Rate);
        var weight = new SignedRatio(elapsedDays, totalDays);
        var interpolated = FxReportingNumerics.Require(r1 + FxReportingNumerics.Multiply(r2 - r1, weight));
        if (interpolated.Numerator <= 0)
            throw new MarketDataException("fx_factor", "Interpolated FX rate must remain strictly positive.");
        return new(TableId, Revision, Code, baseCurrency, quoteCurrency, valueDate,
            interpolated, SpotDate, InterpolationPolicy, ExtrapolationPolicy, EffectiveAt, KnownAt, [lower, upper]);
    }

    /// <summary>
    /// Lists all valid 1-leg (direct/inverse) and 2-leg triangulated paths connecting
    /// sourceCurrency to targetCurrency in this table, ordered deterministically.
    /// Does not silently pick between multiple candidate paths.
    /// </summary>
    public ImmutableArray<FxTablePath> SuggestPaths(ReferenceKey sourceCurrency, ReferenceKey targetCurrency)
    {
        Money.RequireKey(sourceCurrency);
        Money.RequireKey(targetCurrency);
        if (sourceCurrency.Revision != ReferenceRevision || targetCurrency.Revision != ReferenceRevision)
            throw new MarketDataException("fx_path", "Currencies must belong to the FX table's exact reference revision.");
        if (sourceCurrency == targetCurrency)
            return [new(sourceCurrency, targetCurrency, [])];

        var result = ImmutableArray.CreateBuilder<FxTablePath>();
        // 1-leg direct or inverse
        if (pairs.ContainsKey((sourceCurrency, targetCurrency)))
            result.Add(new(sourceCurrency, targetCurrency, [new(sourceCurrency, targetCurrency, false)]));
        else if (pairs.ContainsKey((targetCurrency, sourceCurrency)))
            result.Add(new(sourceCurrency, targetCurrency, [new(targetCurrency, sourceCurrency, true)]));

        // 2-leg triangulation via any common pivot currency
        var neighborsOfSource = new List<(ReferenceKey Pivot, FxTableLeg Leg)>();
        foreach (var (b, q) in Pairs)
        {
            if (b == sourceCurrency && q != targetCurrency) neighborsOfSource.Add((q, new(b, q, false)));
            else if (q == sourceCurrency && b != targetCurrency) neighborsOfSource.Add((b, new(b, q, true)));
        }
        foreach (var (pivot, firstLeg) in neighborsOfSource.OrderBy(n => n.Pivot.Code, StringComparer.Ordinal))
        {
            if (pairs.ContainsKey((pivot, targetCurrency)))
                result.Add(new(sourceCurrency, targetCurrency, [firstLeg, new(pivot, targetCurrency, false)]));
            else if (pairs.ContainsKey((targetCurrency, pivot)))
                result.Add(new(sourceCurrency, targetCurrency, [firstLeg, new(targetCurrency, pivot, true)]));
        }
        return result.ToImmutable();
    }

    public (SignedRatio Factor, ImmutableArray<FxTableQuote> Quotes) Rate(
        ReferenceKey sourceCurrency,
        ReferenceKey targetCurrency,
        ImmutableArray<FxTableLeg> legs,
        DateOnly valueDate,
        Func<ReferenceKey, ReferenceKey, SignedRatio, DateOnly, string, SignedRatio>? shiftTransform = null) =>
        ResolvePathRate(sourceCurrency, targetCurrency, legs, (b, q) => QuotePair(b, q, valueDate), shiftTransform);

    public (SignedRatio Factor, ImmutableArray<FxTableQuote> Quotes) SpotRate(
        ReferenceKey sourceCurrency,
        ReferenceKey targetCurrency,
        ImmutableArray<FxTableLeg> legs,
        Func<ReferenceKey, ReferenceKey, SignedRatio, DateOnly, string, SignedRatio>? shiftTransform = null) =>
        ResolvePathRate(sourceCurrency, targetCurrency, legs, QuoteSpot, shiftTransform);

    private (SignedRatio Factor, ImmutableArray<FxTableQuote> Quotes) ResolvePathRate(
        ReferenceKey sourceCurrency,
        ReferenceKey targetCurrency,
        ImmutableArray<FxTableLeg> legs,
        Func<ReferenceKey, ReferenceKey, FxTableQuote> quoteLeg,
        Func<ReferenceKey, ReferenceKey, SignedRatio, DateOnly, string, SignedRatio>? shiftTransform)
    {
        Money.RequireKey(sourceCurrency);
        Money.RequireKey(targetCurrency);
        if (sourceCurrency.Revision != ReferenceRevision || targetCurrency.Revision != ReferenceRevision)
            throw new MarketDataException("fx_path", "Conversion currencies must belong to the FX table's exact reference revision.");
        if (sourceCurrency == targetCurrency)
        {
            if (!legs.IsDefaultOrEmpty)
                throw new MarketDataException("fx_path", "Same-currency conversion takes no FX legs.");
            return (new(1, 1), []);
        }
        if (legs.IsDefaultOrEmpty || legs.Length > 2 || legs.Any(l => l is null))
            throw new MarketDataException("fx_path", "Select one or two explicit ordered FX legs.");

        var current = sourceCurrency;
        var factor = new SignedRatio(1, 1);
        var quotes = ImmutableArray.CreateBuilder<FxTableQuote>(legs.Length);
        foreach (var leg in legs)
        {
            var legSource = leg.Inverse ? leg.QuoteCurrency : leg.BaseCurrency;
            var legTarget = leg.Inverse ? leg.BaseCurrency : leg.QuoteCurrency;
            if (legSource != current)
                throw new MarketDataException("fx_path",
                    $"FX leg '{leg.BaseCurrency.Code}/{leg.QuoteCurrency.Code}' ({(leg.Inverse ? "inverse" : "direct")}) does not connect from '{current.Code}'.");
            var quote = quoteLeg(leg.BaseCurrency, leg.QuoteCurrency);
            var effectiveRate = shiftTransform is not null
                ? FxReportingNumerics.Require(shiftTransform(leg.BaseCurrency, leg.QuoteCurrency, quote.Rate, quote.ValueDate, Code))
                : quote.Rate;
            if (effectiveRate.Numerator <= 0)
                throw new MarketDataException("fx_factor", "Effective FX rate must remain strictly positive.");
            var legFactor = leg.Inverse
                ? FxReportingNumerics.Divide(new(1, 1), effectiveRate)
                : effectiveRate;
            factor = FxReportingNumerics.Multiply(factor, legFactor);
            quotes.Add(quote with { Rate = effectiveRate });
            current = legTarget;
        }
        if (current != targetCurrency)
            throw new MarketDataException("fx_path", $"Selected FX legs end in '{current.Code}' rather than '{targetCurrency.Code}'.");
        return (factor, quotes.ToImmutable());
    }

    public ExactMoney ConvertMoney(
        ExactMoney native,
        ReferenceKey targetCurrency,
        ImmutableArray<FxTableLeg> legs,
        DateOnly valueDate,
        string numericalPolicy,
        Func<ReferenceKey, ReferenceKey, SignedRatio, DateOnly, string, SignedRatio>? shiftTransform = null)
    {
        if (native is null)
            throw new MarketDataException("fx_factor", "Supply one native monetary amount explicitly.");
        var (factor, _) = Rate(native.Currency, targetCurrency, legs, valueDate, shiftTransform);
        return FxReportingNumerics.Translate(native, targetCurrency, factor, numericalPolicy);
    }

    /// <summary>
    /// Converts a unit price across currency, price multiplier and (optionally)
    /// compatible physical quantity unit in exact rational arithmetic:
    ///   v_target = v_source * (m_source / m_target) * U_price * R_fx.
    /// </summary>
    public ExactUnitPrice ConvertPrice(
        ExactUnitPrice source,
        PriceUnit targetUnit,
        ImmutableArray<FxTableLeg> legs,
        DateOnly valueDate,
        UnitConverter? unitConverter = null,
        Func<ReferenceKey, ReferenceKey, SignedRatio, DateOnly, string, SignedRatio>? shiftTransform = null)
    {
        if (source is null || targetUnit is null)
            throw new MarketDataException("fx_factor", "Supply explicit source price and target price unit.");
        var (fxFactor, _) = Rate(source.Unit.Currency, targetUnit.Currency, legs, valueDate, shiftTransform);
        var multiplierScale = FxReportingNumerics.Divide(Ratio(source.Unit.Multiplier), Ratio(targetUnit.Multiplier));
        var quantityScale = new SignedRatio(1, 1);
        if (source.Unit.Quantity != targetUnit.Quantity)
        {
            if (unitConverter is null)
                throw new MarketDataException("quantity_conversion", "Converting between different quantity units requires an explicit unit catalog.");
            // UnitConverter.Convert(UnitPrice) multiplies price by (source qty per 1 target qty).
            var probe = unitConverter.Convert(new ExactQuantity(1, 1, targetUnit.Quantity), source.Unit.Quantity);
            quantityScale = new SignedRatio(probe.NumeratorValue, probe.DenominatorValue);
        }
        var combined = FxReportingNumerics.Multiply(FxReportingNumerics.Multiply(fxFactor, multiplierScale), quantityScale);
        return source.ConvertUnit(combined, targetUnit);
    }

    /// <summary>
    /// Parses a neutral CSV FX rate table in the backend. Accepts either:
    ///   base,quote,value_date,rate[,is_spot]
    /// or:
    ///   pair,value_date,rate[,is_spot]   (where pair is e.g. EUR/USD or USD/CAD).
    /// Header line is optional. Every row is validated strictly; no defaults are fabricated.
    /// </summary>
    public static ImmutableArray<FxTableEntry> ParseCsv(
        string csv,
        ReferenceRevision referenceRevision,
        IReadOnlyDictionary<string, string> currencyLookup,
        DateOnly spotDate)
    {
        if (string.IsNullOrWhiteSpace(csv))
            throw new MarketDataException("fx_table_csv", "Supply at least one CSV FX rate row.");
        var lines = csv.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var entries = ImmutableArray.CreateBuilder<FxTableEntry>();
        var first = true;
        foreach (var raw in lines)
        {
            if (raw.StartsWith('#')) continue;
            var cols = raw.Split(',', StringSplitOptions.TrimEntries);
            if (first && (cols[0].Equals("base", StringComparison.OrdinalIgnoreCase) ||
                          cols[0].Equals("base_currency", StringComparison.OrdinalIgnoreCase) ||
                          cols[0].Equals("pair", StringComparison.OrdinalIgnoreCase)))
            {
                first = false;
                continue;
            }
            first = false;
            string baseRaw, quoteRaw, dateRaw, rateRaw;
            string? spotRaw;
            if (cols.Length is 3 or 4 && cols[0].Contains('/'))
            {
                var parts = cols[0].Split('/', StringSplitOptions.TrimEntries);
                if (parts.Length != 2)
                    throw new MarketDataException("fx_table_csv", $"Invalid currency pair '{cols[0]}'; use BASE/QUOTE format.");
                baseRaw = parts[0];
                quoteRaw = parts[1];
                dateRaw = cols[1];
                rateRaw = cols[2];
                spotRaw = cols.Length == 4 ? cols[3] : null;
            }
            else if (cols.Length is 4 or 5)
            {
                baseRaw = cols[0];
                quoteRaw = cols[1];
                dateRaw = cols[2];
                rateRaw = cols[3];
                spotRaw = cols.Length == 5 ? cols[4] : null;
            }
            else
            {
                throw new MarketDataException("fx_table_csv",
                    $"Invalid CSV row '{raw}': expected 'BASE/QUOTE,YYYY-MM-DD,RATE[,is_spot]' or 'BASE,QUOTE,YYYY-MM-DD,RATE[,is_spot]'.");
            }
            if (!currencyLookup.TryGetValue(baseRaw, out var baseCode))
                throw new MarketDataException("fx_table_csv", $"Currency '{baseRaw}' is not in the selected reference revision.");
            if (!currencyLookup.TryGetValue(quoteRaw, out var quoteCode))
                throw new MarketDataException("fx_table_csv", $"Currency '{quoteRaw}' is not in the selected reference revision.");
            if (!DateOnly.TryParseExact(dateRaw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var valueDate))
                throw new MarketDataException("fx_table_csv", $"Value date '{dateRaw}' must be an exact YYYY-MM-DD calendar date.");
            var rate = ExactDecimal.Parse(rateRaw);
            bool isSpot;
            if (string.IsNullOrEmpty(spotRaw))
                isSpot = valueDate == spotDate;
            else if (spotRaw.Equals("true", StringComparison.OrdinalIgnoreCase) || spotRaw.Equals("spot", StringComparison.OrdinalIgnoreCase) || spotRaw == "1")
                isSpot = true;
            else if (spotRaw.Equals("false", StringComparison.OrdinalIgnoreCase) || spotRaw.Equals("forward", StringComparison.OrdinalIgnoreCase) || spotRaw == "0")
                isSpot = false;
            else
                throw new MarketDataException("fx_table_csv", $"Spot flag '{spotRaw}' must be true/false or spot/forward.");
            entries.Add(new(new(referenceRevision, baseCode), new(referenceRevision, quoteCode), valueDate, rate, isSpot));
        }
        if (entries.Count == 0)
            throw new MarketDataException("fx_table_csv", "Supply at least one CSV FX rate row.");
        return entries.ToImmutable();
    }

    private static SignedRatio Ratio(ExactDecimal value) => new(value.ScaledValue, ExactDecimal.WorkingScale);
}
