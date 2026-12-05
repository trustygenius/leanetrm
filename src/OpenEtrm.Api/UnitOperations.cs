using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

public sealed record UnitConvertRequest(string? Value, string? From, string? To, int? DecimalPlaces, string? TieRule);
public sealed record DisplayNumberRequest(string Value, int? DecimalPlaces, string? Tick, bool TrimTrailingZeros = false);
public static partial class UnitOperations
{
    // Up to 4096 bits per numerator and denominator (~1234 decimal digits each), matching AmountFormat.FormatFraction.
    private const int MaxFractionDigits = 1234;
    private const int MaxDisplayValueLength = 1 + MaxFractionDigits + 1 + MaxFractionDigits;

    [GeneratedRegex(@"\A-?(0|[1-9][0-9]*)(\.[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainDecimalSyntax();

    [GeneratedRegex(@"\A-?(0|[1-9][0-9]*)/[1-9][0-9]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex RationalSyntax();

    internal static async Task<UnitConverter> ReadConverter(Npgsql.NpgsqlConnection c,ReferenceRevision revision,CancellationToken ct)
    {
        var references=ImmutableDictionary.CreateBuilder<string,ImmutableArray<System.Text.Json.JsonElement>>();
        foreach(var table in new[]{"units","unit_conversions","quantity_specifications"})
            references[table]=await PreviewDatabase.Rows(c,$"SELECT row_to_json(r)::text FROM ref_data.{table} r WHERE(catalog_id,revision_id)=($1,$2)",[revision.CatalogId,revision.RevisionId],ct);
        return Converter(new(revision,references.ToImmutable()));
    }
    public static UnitConverter Converter(UnitCatalogData data)
    {
        ReferenceKey R(string code) => new(data.Revision, code);
        return new(data.References["units"].Select(u => new UnitDefinition(R(u.Text("code")), R(u.Text("dimension_code")), u.Text("symbol"))).ToImmutableArray(),
            data.References["unit_conversions"].Select(c => new UnitConversion(R(c.Text("from_unit_code")), R(c.Text("to_unit_code")), c.Number("factor_numerator"), c.Number("factor_denominator"))).ToImmutableArray(),
            data.References["quantity_specifications"].Select(q => new QuantitySpecification(R(q.Text("code")), R(q.Text("commodity_code")), R(q.Text("basis_code")), R(q.Text("unit_code")), R(q.Text("dimension_code")))).ToImmutableArray());
    }
    public static object Convert(UnitCatalogData data, UnitConvertRequest body,ReferenceDisplayData? referenceDisplay=null)
    {
        if(referenceDisplay is not null&&referenceDisplay.SourceRevision!=data.Revision)
            throw new MarketDataException("reference_display","The display labels belong to another unit reference revision.");
        if (body.Value is null || body.From is null || body.To is null ||
            body.DecimalPlaces is null && body.TieRule is not null || body.DecimalPlaces is not null && body.TieRule is not("to_even" or "away_from_zero"))
            throw new MarketDataException("unit_conversion", "Choose source and target quantities and either exact conversion or explicit final precision/tie rule.");
        var converter = Converter(data);
        var source = new Quantity(ExactDecimal.Parse(body.Value), new(data.Revision, body.From));
        AmountFormat? rounding = body.DecimalPlaces is {} places ? new(places, body.TieRule == "to_even" ? CashTieRule.ToEven : CashTieRule.AwayFromZero, false, false) : null;
        var result = source.ConvertTo(new(data.Revision, body.To), converter, rounding);
        var display = rounding ?? new AmountFormat(18, CashTieRule.ToEven, true, true);
        var symbol=converter.Symbol(result.Specification);
        if(referenceDisplay is not null&&referenceDisplay.References.TryGetValue("units",out var labels))
        {
            var quantity=data.References["quantity_specifications"].Single(q=>q.Text("code")==result.Specification.Code);
            var label=labels.SingleOrDefault(u=>u.Text("code")==quantity.Text("unit_code"));
            if(label.ValueKind==System.Text.Json.JsonValueKind.Object)symbol=label.Text("symbol");
        }
        var text = result.ToString(display, new(result.Specification,symbol));
        bool exact;
        try { exact = source.ConvertTo(result.Specification, converter).Amount == result.Amount; }
        catch (MarketDataException e) when (e.Code == "precision_loss") { exact = false; }
        return new { value = result.Amount.ToString(), formatted = text, exact, source = source.Specification, target = result.Specification,
            implementation = UnitConverter.Implementation, rounding = body.DecimalPlaces is null ? null : new { body.DecimalPlaces, body.TieRule } };
    }
    public static string[] Display(ImmutableArray<DisplayNumberRequest> requests)
    {
        if (requests.IsDefault || requests.Length > 256) throw new MarketDataException("display_precision", "Format at most 256 amounts per request.");
        return requests.Select(r =>
        {
            if (r is null) throw new MarketDataException("display_precision", "A display entry cannot be null.");
            var format = r.Tick is null ? new AmountFormat(r.DecimalPlaces ?? throw new MarketDataException("display_precision", "Display precision must be explicit."), CashTieRule.ToEven, true, r.TrimTrailingZeros) : AmountFormat.ForTick(ExactDecimal.Parse(r.Tick));
            var (n, d) = ParseDisplayFraction(r.Value);
            return format.FormatFraction(n, d);
        }).ToArray();
    }

    private static (BigInteger Numerator, BigInteger Denominator) ParseDisplayFraction(string? value)
    {
        if (value is null || value.Length > MaxDisplayValueLength)
            throw new MarketDataException("numeric_format", "The display value exceeds its supported bound.");
        var slash = value.IndexOf('/');
        if (slash < 0)
        {
            if (!PlainDecimalSyntax().IsMatch(value))
                throw new MarketDataException("numeric_format", "Supply an exact decimal or rational display value.");
            var negative = value[0] == '-';
            var dot = value.IndexOf('.');
            var integerPart = dot < 0 ? value.AsSpan() : value.AsSpan(0, dot);
            var integerDigits = negative ? integerPart.Length - 1 : integerPart.Length;
            if (integerDigits > MaxFractionDigits)
                throw new MarketDataException("numeric_range", "Display fractions exceed the supported bound.");
            if (dot < 0)
                return (BigInteger.Parse(integerPart, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), BigInteger.One);
            var fraction = value.AsSpan(dot + 1).TrimEnd('0');
            if (fraction.IsEmpty)
                return (BigInteger.Parse(integerPart, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), BigInteger.One);
            // 10^1234 is 4,100 bits (> 4,096), whereas 10^1233 is 4,096 bits.
            if (fraction.Length >= MaxFractionDigits)
                throw new MarketDataException("numeric_range", "Display fractions exceed the supported bound.");
            var integerIsZero = integerDigits == 1 && integerPart[^1] == '0';
            if (!integerIsZero && integerDigits + fraction.Length > MaxFractionDigits)
                throw new MarketDataException("numeric_range", "Display fractions exceed the supported bound.");
            var unscaled = string.Concat(integerPart, fraction);
            return (BigInteger.Parse(unscaled, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), BigInteger.Pow(10, fraction.Length));
        }
        if (!RationalSyntax().IsMatch(value))
            throw new MarketDataException("numeric_format", "Supply an exact decimal or rational display value.");
        var numeratorSpan = value.AsSpan(0, slash);
        var denominatorSpan = value.AsSpan(slash + 1);
        var numeratorDigits = numeratorSpan[0] == '-' ? numeratorSpan.Length - 1 : numeratorSpan.Length;
        if (numeratorDigits > MaxFractionDigits || denominatorSpan.Length > MaxFractionDigits)
            throw new MarketDataException("numeric_range", "Display fractions exceed the supported bound.");
        return (BigInteger.Parse(numeratorSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
            BigInteger.Parse(denominatorSpan, NumberStyles.None, CultureInfo.InvariantCulture));
    }
}
