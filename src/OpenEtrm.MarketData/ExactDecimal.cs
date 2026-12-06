using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData;

public class MarketDataException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}

// First supported arithmetic policy: exact, at most 18 fractional digits and
// magnitude < 10^24. Every operation checks both bounds; no implicit rounding.
// Stores inline Int128 scaled value (|scaled| <= Int128.MaxValue, ~1.7e20 at 10^-18)
// with zero heap allocations, promoting transparently to BigInteger overflow up to 10^24
// and normalizing back to inline whenever results fit in Int128.
public readonly partial record struct ExactDecimal : IComparable<ExactDecimal>
{
    private const long ScaleInt64 = 1_000_000_000_000_000_000L;
    private const ulong ScaleUInt64 = 1_000_000_000_000_000_000UL;
    private static readonly Int128 Scale128 = ScaleInt64;
    private static readonly UInt128 MaxInlineWhole = (UInt128)Int128.MaxValue / ScaleUInt64;
    private static readonly ulong MaxInlineFrac = (ulong)((UInt128)Int128.MaxValue % ScaleUInt64);
    private static readonly BigInteger Scale = new(ScaleInt64);
    private static readonly BigInteger Limit = BigInteger.Pow(10, 42);
    private static readonly BigInteger MaxInlineBig = (BigInteger)Int128.MaxValue;
    private static readonly BigInteger MinInlineBig = -(BigInteger)Int128.MaxValue;
    private static readonly ulong[] Pow10UInt64 =
    [
        1UL,
        10UL,
        100UL,
        1_000UL,
        10_000UL,
        100_000UL,
        1_000_000UL,
        10_000_000UL,
        100_000_000UL,
        1_000_000_000UL,
        10_000_000_000UL,
        100_000_000_000UL,
        1_000_000_000_000UL,
        10_000_000_000_000UL,
        100_000_000_000_000UL,
        1_000_000_000_000_000UL,
        10_000_000_000_000_000UL,
        100_000_000_000_000_000UL,
        1_000_000_000_000_000_000UL
    ];

    // Canonical invariant:
    // - Whenever |scaled| <= Int128.MaxValue: overflow == null and fast == (Int128)scaled (never Int128.MinValue).
    // - Whenever Int128.MaxValue < |scaled| < 10^42: overflow == scaled and fast == 0.
    // default(ExactDecimal) has fast == 0 and overflow == null, which is canonical 0.
    private readonly Int128 fast;
    private readonly BigInteger? overflow;

    internal bool IsInline => !overflow.HasValue;
    public bool IsZero => !overflow.HasValue && fast == 0;
    public int Sign => !overflow.HasValue ? Int128.Sign(fast) : overflow.GetValueOrDefault().Sign;
    internal BigInteger ScaledValue => overflow ?? (BigInteger)fast;
    internal static BigInteger WorkingScale => Scale;
    internal const long WorkingScaleInt64 = ScaleInt64;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetScaledInt128(out Int128 value)
    {
        if (!overflow.HasValue)
        {
            value = fast;
            return true;
        }
        value = default;
        return false;
    }

    internal static ExactDecimal FromScaled(BigInteger value) => new(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ExactDecimal FromScaled(Int128 value) =>
        value == Int128.MinValue ? new((BigInteger)value) : new(value, inline: true);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ExactDecimal(Int128 value, bool inline)
    {
        _ = inline;
        fast = value;
        overflow = null;
    }

    private ExactDecimal(BigInteger value)
    {
        if (value >= MinInlineBig && value <= MaxInlineBig)
        {
            fast = (Int128)value;
            overflow = null;
            return;
        }
        if (BigInteger.Abs(value) >= Limit)
            throw new MarketDataException("numeric_range", "Magnitude must be below 10^24.");
        fast = default;
        overflow = value;
    }

    public bool Equals(ExactDecimal other) =>
        !overflow.HasValue
            ? !other.overflow.HasValue && fast == other.fast
            : other.overflow.HasValue && overflow.GetValueOrDefault() == other.overflow.GetValueOrDefault();

    public override int GetHashCode() =>
        !overflow.HasValue ? fast.GetHashCode() : overflow.GetValueOrDefault().GetHashCode();

    private enum ParseStatus { Ok, InvalidFormat, OutOfRange }

    private static ParseStatus ParseCore(ReadOnlySpan<char> text, out ExactDecimal result)
    {
        result = default;
        if (text.IsEmpty || text.Length > 45) return ParseStatus.InvalidFormat;

        var pos = 0;
        var negative = false;
        if (text[0] == '-')
        {
            negative = true;
            pos = 1;
            if (pos == text.Length) return ParseStatus.InvalidFormat;
        }

        var intStart = pos;
        var first = text[pos];
        if (first == '0')
        {
            pos++;
            if (pos < text.Length && text[pos] != '.') return ParseStatus.InvalidFormat;
        }
        else if ((uint)(first - '1') <= 8)
        {
            pos++;
            while (pos < text.Length && (uint)(text[pos] - '0') <= 9) pos++;
        }
        else
        {
            return ParseStatus.InvalidFormat;
        }
        var intLen = pos - intStart;

        var fracStart = pos;
        var fracLen = 0;
        if (pos < text.Length)
        {
            if (text[pos] != '.') return ParseStatus.InvalidFormat;
            pos++;
            fracStart = pos;
            while (pos < text.Length && (uint)(text[pos] - '0') <= 9) pos++;
            fracLen = pos - fracStart;
            if (fracLen == 0 || fracLen > 18 || pos != text.Length) return ParseStatus.InvalidFormat;
        }

        // Because leading zeros are rejected for multi-digit integers, intLen > 24 iff |value| >= 10^24.
        if (intLen > 24) return ParseStatus.OutOfRange;

        ulong frac = 0;
        for (var i = 0; i < fracLen; i++)
            frac = frac * 10 + (ulong)(text[fracStart + i] - '0');
        frac *= Pow10UInt64[18 - fracLen];

        // 24 decimal digits < 10^24 < 2^80 << 2^128, so whole always fits in UInt128 without overflow.
        UInt128 whole = 0;
        for (var i = 0; i < intLen; i++)
            whole = whole * 10 + (ulong)(text[intStart + i] - '0');

        if (whole < MaxInlineWhole || (whole == MaxInlineWhole && frac <= MaxInlineFrac))
        {
            var mag = whole * ScaleUInt64 + frac;
            var signed = negative ? -(Int128)mag : (Int128)mag;
            result = new(signed, inline: true);
            return ParseStatus.Ok;
        }

        var bigMag = (BigInteger)whole * Scale + frac;
        result = new(negative ? -bigMag : bigMag);
        return ParseStatus.Ok;
    }

    public static ExactDecimal Parse(string text)
    {
        if (text is null)
            throw new MarketDataException("numeric_format", "Supply a plain decimal with at most 18 fractional digits.");
        return ParseCore(text.AsSpan(), out var result) switch
        {
            ParseStatus.Ok => result,
            ParseStatus.OutOfRange => throw new MarketDataException("numeric_range", "Magnitude must be below 10^24."),
            _ => throw new MarketDataException("numeric_format", "Supply a plain decimal with at most 18 fractional digits.")
        };
    }

    public static bool TryParse(string? text, out ExactDecimal value)
    {
        if (text is null) { value = default; return false; }
        return ParseCore(text.AsSpan(), out value) == ParseStatus.Ok;
    }

    public static bool TryParse(ReadOnlySpan<char> text, out ExactDecimal value) =>
        ParseCore(text, out value) == ParseStatus.Ok;

    public ExactDecimal Abs() =>
        !overflow.HasValue
            ? new(fast < 0 ? -fast : fast, inline: true)
            : new(BigInteger.Abs(overflow.GetValueOrDefault()));

    public static ExactDecimal operator -(ExactDecimal a) =>
        !a.overflow.HasValue
            ? new(-a.fast, inline: true)
            : new(-a.overflow.GetValueOrDefault());

    public static ExactDecimal operator +(ExactDecimal a, ExactDecimal b)
    {
        if (!a.overflow.HasValue && !b.overflow.HasValue)
        {
            var af = a.fast;
            var bf = b.fast;
            if (bf >= 0 ? af <= Int128.MaxValue - bf : af >= -Int128.MaxValue - bf)
                return new(af + bf, inline: true);
            return new((BigInteger)af + (BigInteger)bf);
        }
        return new(a.ScaledValue + b.ScaledValue);
    }

    public static ExactDecimal operator -(ExactDecimal a, ExactDecimal b)
    {
        if (!a.overflow.HasValue && !b.overflow.HasValue)
        {
            var af = a.fast;
            var bf = b.fast;
            if (bf <= 0 ? af <= Int128.MaxValue + bf : af >= -Int128.MaxValue + bf)
                return new(af - bf, inline: true);
            return new((BigInteger)af - (BigInteger)bf);
        }
        return new(a.ScaledValue - b.ScaledValue);
    }

    public static ExactDecimal operator *(ExactDecimal a, ExactDecimal b)
    {
        if (!a.overflow.HasValue && !b.overflow.HasValue)
        {
            var af = a.fast;
            var bf = b.fast;
            if (af == 0 || bf == 0) return default;
            if (af == Scale128) return b;
            if (bf == Scale128) return a;
            if (af == -Scale128) return -b;
            if (bf == -Scale128) return -a;
            return MultiplyInline(af, bf);
        }
        var result = BigInteger.DivRem(a.ScaledValue * b.ScaledValue, Scale, out var remainder);
        if (!remainder.IsZero)
            throw new MarketDataException("precision_loss", "Product requires an explicitly supported rounding policy.");
        return new ExactDecimal(result);
    }

    private static ExactDecimal MultiplyInline(Int128 af, Int128 bf)
    {
        var negative = (af < 0) ^ (bf < 0);
        var ua = (UInt128)(af < 0 ? -af : af);
        var ub = (UInt128)(bf < 0 ? -bf : bf);

        var a0 = (ulong)ua;
        var a1 = (ulong)(ua >> 64);
        var b0 = (ulong)ub;
        var b1 = (ulong)(ub >> 64);

        if (a1 == 0 && b1 == 0)
        {
            var prod = (UInt128)a0 * b0;
            var (qSmall, remSmall) = UInt128.DivRem(prod, ScaleUInt64);
            if (remSmall != 0)
                throw new MarketDataException("precision_loss", "Product requires an explicitly supported rounding policy.");
            var signedSmall = negative ? -(Int128)qSmall : (Int128)qSmall;
            return new(signedSmall, inline: true);
        }

        // Exact 128x128 -> 256-bit unsigned product (w3, w2, w1, w0).
        var p00Hi = Math.BigMul(a0, b0, out var w0);
        var p01Hi = Math.BigMul(a0, b1, out var p01Lo);
        var p10Hi = Math.BigMul(a1, b0, out var p10Lo);
        var p11Hi = Math.BigMul(a1, b1, out var w2);

        var mid1 = (UInt128)p00Hi + p01Lo + p10Lo;
        var w1 = (ulong)mid1;

        var mid2 = (mid1 >> 64) + p01Hi + p10Hi + w2;
        w2 = (ulong)mid2;

        var w3 = p11Hi + (ulong)(mid2 >> 64);

        // Divide 256-bit unsigned integer by ScaleUInt64 (10^18 < 2^60).
        ulong q3 = 0, q2 = 0, rem = 0;
        if (w3 != 0)
            (q3, rem) = ulong.DivRem(w3, ScaleUInt64);
        if (rem != 0 || w2 != 0)
        {
            var (q2u, r2u) = UInt128.DivRem(((UInt128)rem << 64) | w2, ScaleUInt64);
            q2 = (ulong)q2u;
            rem = (ulong)r2u;
        }
        var (q1u, r1u) = UInt128.DivRem(((UInt128)rem << 64) | w1, ScaleUInt64);
        var q1 = (ulong)q1u;
        rem = (ulong)r1u;

        var (q0u, r0u) = UInt128.DivRem(((UInt128)rem << 64) | w0, ScaleUInt64);
        if (r0u != 0)
            throw new MarketDataException("precision_loss", "Product requires an explicitly supported rounding policy.");

        if (q3 == 0 && q2 == 0)
        {
            var q128 = ((UInt128)q1 << 64) | (ulong)q0u;
            if (q128 <= (UInt128)Int128.MaxValue)
                return new(negative ? -(Int128)q128 : (Int128)q128, inline: true);
        }

        // Result is exact at 18 fractional digits but exceeds Int128.MaxValue; promote via BigInteger.
        var bigQ = ((((((BigInteger)q3 << 64) | q2) << 64) | q1) << 64) | (ulong)q0u;
        return new(negative ? -bigQ : bigQ);
    }

    public static ExactDecimal operator /(ExactDecimal a, ExactDecimal b) => a.DivideExact(b);

    public int CompareTo(ExactDecimal other)
    {
        if (!overflow.HasValue && !other.overflow.HasValue)
            return fast.CompareTo(other.fast);
        if (!overflow.HasValue)
            return -other.overflow.GetValueOrDefault().Sign;
        if (!other.overflow.HasValue)
            return overflow.GetValueOrDefault().Sign;
        return overflow.GetValueOrDefault().CompareTo(other.overflow.GetValueOrDefault());
    }

    // Compounded values retain exact fractions instead of crossing the 18-place decimal boundary.
    public (BigInteger Numerator, BigInteger Denominator) Power(int exponent)
    {
        if (exponent < 0)
            throw new MarketDataException("numeric_exponent", "An exact contract factor requires a nonnegative integer exponent.");
        var scaled = ScaledValue;
        var gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(scaled), Scale);
        var n = scaled / gcd; var d = Scale / gcd; var resultN = BigInteger.One; var resultD = BigInteger.One;
        while (exponent > 0)
        {
            if ((exponent & 1) != 0) { resultN *= n; resultD *= d; Bound(resultN, resultD); }
            exponent >>= 1;
            if (exponent > 0) { n *= n; d *= d; Bound(n, d); }
        }
        return (resultN, resultD);
        static void Bound(BigInteger n, BigInteger d)
        {
            if (n.GetBitLength() > 4096 || d.GetBitLength() > 4096)
                throw new MarketDataException("numeric_range", "The exact contract factor exceeds the supported 4096-bit bound.");
        }
    }

    public ExactDecimal DivideExact(ExactDecimal denominator)
    {
        if (!overflow.HasValue && !denominator.overflow.HasValue)
        {
            var df = denominator.fast;
            if (df == 0)
                throw new MarketDataException("numeric_division", "A divisor cannot be zero.");
            var nf = fast;
            if (nf == 0) return default;
            if (df == Scale128) return this;
            if (df == -Scale128) return -this;

            var negative = (nf < 0) ^ (df < 0);
            var ua = (UInt128)(nf < 0 ? -nf : nf);
            var ud = (UInt128)(df < 0 ? -df : df);
            var g = Gcd(ud, ScaleUInt64);
            var scaleReduced = ScaleUInt64 / g;
            var denReduced = ud / g;

            if (ua <= UInt128.MaxValue / scaleReduced)
            {
                var (q, r) = UInt128.DivRem(ua * scaleReduced, denReduced);
                if (r != 0)
                    throw new MarketDataException("precision_loss", "The exact quotient exceeds 18 fractional digits; no rounding policy was selected.");
                if (q <= (UInt128)Int128.MaxValue)
                    return new(negative ? -(Int128)q : (Int128)q, inline: true);
                return new(negative ? -(BigInteger)q : (BigInteger)q);
            }
        }
        return DivideExactProduct(this, denominator);
    }

    // Divide as a rational expression so h*h need not fit the working scale.
    // Only the final quotient is represented; there is never implicit rounding.
    internal static ExactDecimal DivideExactProduct(ExactDecimal numerator, params ExactDecimal[] denominators)
    {
        var product = BigInteger.One;
        foreach (var denominator in denominators)
        {
            if (denominator.IsZero)
                throw new MarketDataException("numeric_division", "A divisor cannot be zero.");
            product *= denominator.ScaledValue;
        }
        var quotient = BigInteger.DivRem(numerator.ScaledValue * BigInteger.Pow(Scale, denominators.Length), product, out var remainder);
        if (!remainder.IsZero)
            throw new MarketDataException("precision_loss", "The exact quotient exceeds 18 fractional digits; no rounding policy was selected.");
        return new(quotient);
    }

    public bool IsMultipleOf(ExactDecimal increment)
    {
        if (increment.Sign <= 0)
            throw new MarketDataException("numeric_increment", "Increment must be positive.");
        if (!overflow.HasValue && !increment.overflow.HasValue)
            return fast % increment.fast == 0;
        return ScaledValue % increment.ScaledValue == 0;
    }

    internal ExactDecimal RoundToIncrement(ExactDecimal increment, CashTieRule tieRule)
    {
        if (increment.Sign <= 0 || !Enum.IsDefined(tieRule))
            throw new MarketDataException("rounding_policy", "A positive increment and supported tie rule are required.");
        var rounding = tieRule == CashTieRule.ToEven ? MidpointRounding.ToEven : MidpointRounding.AwayFromZero;
        if (!overflow.HasValue && !increment.overflow.HasValue)
        {
            var q = IntegerRounding.RoundQuotient(fast, increment.fast, rounding);
            var absQ = (UInt128)(q < 0 ? -q : q);
            var incU = (UInt128)increment.fast;
            if (absQ <= (UInt128)Int128.MaxValue / incU)
                return new(q * increment.fast, inline: true);
            return new((BigInteger)q * (BigInteger)increment.fast);
        }
        var incBig = increment.ScaledValue;
        return new ExactDecimal(IntegerRounding.RoundQuotient(ScaledValue, incBig, rounding) * incBig);
    }

    public string ToString(AmountFormat format) => format.Format(this);

    public bool TryFormat(Span<char> destination, out int charsWritten)
    {
        if (!overflow.HasValue)
        {
            if (fast == 0)
            {
                if (destination.Length < 1) { charsWritten = 0; return false; }
                destination[0] = '0';
                charsWritten = 1;
                return true;
            }
            var negative = fast < 0;
            var abs = (UInt128)(negative ? -fast : fast);
            var (whole, fracU) = UInt128.DivRem(abs, ScaleUInt64);
            var frac = (ulong)fracU;

            var pos = 0;
            if (negative)
            {
                if (destination.Length < 1) { charsWritten = 0; return false; }
                destination[pos++] = '-';
            }
            if (!whole.TryFormat(destination[pos..], out var wholeWritten, default, CultureInfo.InvariantCulture))
            {
                charsWritten = 0;
                return false;
            }
            pos += wholeWritten;

            if (frac != 0)
            {
                var fracDigits = 18;
                while (frac % 10 == 0)
                {
                    frac /= 10;
                    fracDigits--;
                }
                if (pos + 1 + fracDigits > destination.Length)
                {
                    charsWritten = 0;
                    return false;
                }
                destination[pos++] = '.';
                for (var i = fracDigits - 1; i >= 0; i--)
                {
                    (frac, var digit) = ulong.DivRem(frac, 10);
                    destination[pos + i] = (char)('0' + digit);
                }
                pos += fracDigits;
            }
            charsWritten = pos;
            return true;
        }

        var text = FormatOverflow(overflow.GetValueOrDefault());
        if (text.Length > destination.Length) { charsWritten = 0; return false; }
        text.AsSpan().CopyTo(destination);
        charsWritten = text.Length;
        return true;
    }

    public override string ToString()
    {
        if (!overflow.HasValue)
        {
            if (fast == 0) return "0";
            Span<char> buffer = stackalloc char[64];
            TryFormat(buffer, out var written);
            return new string(buffer[..written]);
        }
        return FormatOverflow(overflow.GetValueOrDefault());
    }

    private static string FormatOverflow(BigInteger scaled)
    {
        var absolute = BigInteger.Abs(scaled);
        var whole = BigInteger.DivRem(absolute, Scale, out var fraction);
        var suffix = fraction.IsZero ? "" : "." + fraction.ToString("D18", CultureInfo.InvariantCulture).TrimEnd('0');
        return (scaled.Sign < 0 ? "-" : "") + whole.ToString(CultureInfo.InvariantCulture) + suffix;
    }

    private static UInt128 Gcd(UInt128 u, UInt128 v)
    {
        if (u == 0) return v;
        if (v == 0) return u;
        var shift = (int)UInt128.TrailingZeroCount(u | v);
        u >>= (int)UInt128.TrailingZeroCount(u);
        do
        {
            v >>= (int)UInt128.TrailingZeroCount(v);
            if (u > v) (u, v) = (v, u);
            v -= u;
        } while (v != 0);
        return u << shift;
    }
}
