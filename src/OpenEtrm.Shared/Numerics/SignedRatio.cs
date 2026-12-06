using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace OpenEtrm.Shared.Numerics;

public enum ScaleToInt128Status
{
    NotExact = 0,
    Inline = 1,
    Overflow = 2
}

// Signed reduced ratio with a positive denominator, read from plain ASCII decimals.
// Arithmetic is exact; rounding happens only when a caller reports at its own scale
// and tie rule. ExactRatio is positive-only.
// Stores inline Int128 numerator/denominator (|num| <= Int128.MaxValue, 0 < den <= Int128.MaxValue)
// with zero heap allocations, promoting to BigInteger only on overflow and canonically
// demoting back whenever reduced values fit in Int128.
public readonly partial record struct SignedRatio : IComparable<SignedRatio>
{
    private sealed record BigRatio(BigInteger Numerator, BigInteger Denominator);

    private static readonly BigInteger MaxInlineBig = (BigInteger)Int128.MaxValue;
    private static readonly BigInteger MinInlineBig = -(BigInteger)Int128.MaxValue;

    private readonly Int128 fastNum;
    private readonly Int128 fastDen; // > 0 iff valid and inline; 0 iff default(SignedRatio) or overflow != null
    private readonly BigRatio? overflow;

    public BigInteger Numerator => overflow is not null ? overflow.Numerator : (BigInteger)fastNum;
    public BigInteger Denominator => overflow is not null ? overflow.Denominator : (BigInteger)fastDen;

    public bool IsZero => overflow is null && fastDen > 0 && fastNum == 0;
    public bool IsInline => overflow is null && fastDen > 0;

    public bool TryGetInline(out Int128 numerator, out Int128 denominator)
    {
        if (overflow is null && fastDen > 0)
        {
            numerator = fastNum;
            denominator = fastDen;
            return true;
        }
        numerator = default;
        denominator = default;
        return false;
    }

    public SignedRatio(BigInteger numerator, BigInteger denominator)
    {
        RequireDenominator(denominator);
        if (numerator.IsZero)
        {
            fastNum = 0;
            fastDen = 1;
            overflow = null;
            return;
        }
        if (numerator >= MinInlineBig && numerator <= MaxInlineBig && denominator <= MaxInlineBig)
        {
            var n128 = (Int128)numerator;
            var d128 = (Int128)denominator;
            if (d128 == 1)
            {
                fastNum = n128;
                fastDen = 1;
                overflow = null;
                return;
            }
            var absN = (UInt128)(n128 < 0 ? -n128 : n128);
            var absD = (UInt128)d128;
            var g = Gcd(absN, absD);
            if (g != 1) { absN /= g; absD /= g; }
            fastNum = n128 < 0 ? -(Int128)absN : (Int128)absN;
            fastDen = (Int128)absD;
            overflow = null;
            return;
        }
        if (!denominator.IsOne)
        {
            var gcd = BigInteger.GreatestCommonDivisor(numerator, denominator);
            if (!gcd.IsOne) { numerator /= gcd; denominator /= gcd; }
        }
        if (numerator >= MinInlineBig && numerator <= MaxInlineBig && denominator <= MaxInlineBig)
        {
            fastNum = (Int128)numerator;
            fastDen = (Int128)denominator;
            overflow = null;
            return;
        }
        fastNum = 0;
        fastDen = 0;
        overflow = new(numerator, denominator);
    }

    public SignedRatio(Int128 numerator, Int128 denominator)
    {
        if (denominator <= 0)
            throw new ArgumentOutOfRangeException(nameof(denominator), "The denominator must be positive.");
        if (numerator == 0)
        {
            fastNum = 0;
            fastDen = 1;
            overflow = null;
            return;
        }
        if (numerator == Int128.MinValue)
        {
            var absN = (UInt128)Int128.MaxValue + 1;
            var absD = (UInt128)denominator;
            var g = Gcd(absN, absD);
            if (g != 1) { absN /= g; absD /= g; }
            if (absN <= (UInt128)Int128.MaxValue)
            {
                fastNum = -(Int128)absN;
                fastDen = (Int128)absD;
                overflow = null;
                return;
            }
            fastNum = 0;
            fastDen = 0;
            overflow = new(-(BigInteger)absN, (BigInteger)absD);
            return;
        }
        if (denominator == 1)
        {
            fastNum = numerator;
            fastDen = 1;
            overflow = null;
            return;
        }
        var uNum = (UInt128)(numerator < 0 ? -numerator : numerator);
        var uDen = (UInt128)denominator;
        var gcd128 = Gcd(uNum, uDen);
        if (gcd128 != 1) { uNum /= gcd128; uDen /= gcd128; }
        fastNum = numerator < 0 ? -(Int128)uNum : (Int128)uNum;
        fastDen = (Int128)uDen;
        overflow = null;
    }

    private SignedRatio(Int128 numerator, Int128 denominator, bool reduced)
    {
        _ = reduced;
        fastNum = numerator;
        fastDen = denominator;
        overflow = null;
    }

    private SignedRatio(BigInteger numerator, BigInteger denominator, bool reduced)
    {
        _ = reduced;
        if (numerator.IsZero)
        {
            fastNum = 0;
            fastDen = 1;
            overflow = null;
            return;
        }
        if (numerator >= MinInlineBig && numerator <= MaxInlineBig && denominator <= MaxInlineBig)
        {
            fastNum = (Int128)numerator;
            fastDen = (Int128)denominator;
            overflow = null;
            return;
        }
        fastNum = 0;
        fastDen = 0;
        overflow = new(numerator, denominator);
    }

    private static void RequireDenominator(BigInteger denominator)
    {
        if (denominator.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(denominator), "The denominator must be positive.");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RequireInitialized()
    {
        if (fastDen <= 0 && overflow is null)
            throw new ArgumentOutOfRangeException("denominator", "The denominator must be positive.");
    }

    public static SignedRatio Zero { get; } = new(0, 1, reduced: true);

    public bool Equals(SignedRatio other) =>
        overflow is null
            ? other.overflow is null && fastNum == other.fastNum && fastDen == other.fastDen
            : other.overflow is not null && overflow.Numerator == other.overflow.Numerator && overflow.Denominator == other.overflow.Denominator;

    public override int GetHashCode() =>
        overflow is null
            ? HashCode.Combine(fastNum, fastDen)
            : HashCode.Combine(overflow.Numerator, overflow.Denominator);

    public static bool TryParse(string text, out SignedRatio value)
    {
        value = Zero;
        if (text is null || !PlainDecimal().IsMatch(text)) return false;
        var dot = text.IndexOf('.');
        var places = dot >= 0 ? text.Length - dot - 1 : 0;
        value = new(BigInteger.Parse(dot >= 0 ? text.Replace(".", "") : text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), BigInteger.Pow(10, places));
        return true;
    }

    public static SignedRatio Sum(IEnumerable<SignedRatio> terms) => terms.Aggregate(Zero, (sum, term) => sum + term);

    public static SignedRatio operator -(SignedRatio a)
    {
        a.RequireInitialized();
        if (a.overflow is null)
            return a.fastNum == 0 ? Zero : new(-a.fastNum, a.fastDen, reduced: true);
        return new(-a.overflow.Numerator, a.overflow.Denominator, reduced: true);
    }

    public static SignedRatio operator +(SignedRatio a, SignedRatio b)
    {
        a.RequireInitialized();
        b.RequireInitialized();
        if (a.overflow is null && b.overflow is null)
        {
            if (a.fastNum == 0) return b;
            if (b.fastNum == 0) return a;
            if (a.fastDen == b.fastDen)
            {
                if (TryAddInline(a.fastNum, b.fastNum, out var sum))
                {
                    if (sum == 0) return Zero;
                    return a.fastDen == 1 ? new(sum, 1, reduced: true) : new(sum, a.fastDen);
                }
                return new((BigInteger)a.fastNum + (BigInteger)b.fastNum, (BigInteger)a.fastDen);
            }
            var shared = Gcd((UInt128)a.fastDen, (UInt128)b.fastDen);
            var bDen = shared == 1 ? b.fastDen : (Int128)((UInt128)b.fastDen / shared);
            var aDen = shared == 1 ? a.fastDen : (Int128)((UInt128)a.fastDen / shared);
            if (TryMulInline(a.fastNum, bDen, out var left) &&
                TryMulInline(b.fastNum, aDen, out var right) &&
                TryAddInline(left, right, out var num) &&
                TryMulInline(a.fastDen, bDen, out var den))
                return new(num, den);
            return new((BigInteger)a.fastNum * (BigInteger)bDen + (BigInteger)b.fastNum * (BigInteger)aDen,
                (BigInteger)a.fastDen * (BigInteger)bDen);
        }
        return AddBig(a.Numerator, a.Denominator, b.Numerator, b.Denominator);
    }

    public static SignedRatio operator -(SignedRatio a, SignedRatio b)
    {
        a.RequireInitialized();
        b.RequireInitialized();
        if (a.overflow is null && b.overflow is null)
        {
            if (b.fastNum == 0) return a;
            if (a.fastNum == 0) return new(-b.fastNum, b.fastDen, reduced: true);
            if (a.fastDen == b.fastDen)
            {
                if (TrySubInline(a.fastNum, b.fastNum, out var diff))
                {
                    if (diff == 0) return Zero;
                    return a.fastDen == 1 ? new(diff, 1, reduced: true) : new(diff, a.fastDen);
                }
                return new((BigInteger)a.fastNum - (BigInteger)b.fastNum, (BigInteger)a.fastDen);
            }
            var shared = Gcd((UInt128)a.fastDen, (UInt128)b.fastDen);
            var bDen = shared == 1 ? b.fastDen : (Int128)((UInt128)b.fastDen / shared);
            var aDen = shared == 1 ? a.fastDen : (Int128)((UInt128)a.fastDen / shared);
            if (TryMulInline(a.fastNum, bDen, out var left) &&
                TryMulInline(b.fastNum, aDen, out var right) &&
                TrySubInline(left, right, out var num) &&
                TryMulInline(a.fastDen, bDen, out var den))
                return new(num, den);
            return new((BigInteger)a.fastNum * (BigInteger)bDen - (BigInteger)b.fastNum * (BigInteger)aDen,
                (BigInteger)a.fastDen * (BigInteger)bDen);
        }
        return SubBig(a.Numerator, a.Denominator, b.Numerator, b.Denominator);
    }

    public static SignedRatio operator *(SignedRatio a, SignedRatio b)
    {
        a.RequireInitialized();
        b.RequireInitialized();
        if (a.overflow is null && b.overflow is null)
        {
            if (a.fastNum == 0 || b.fastNum == 0) return Zero;
            var aAbs = (UInt128)(a.fastNum < 0 ? -a.fastNum : a.fastNum);
            var bAbs = (UInt128)(b.fastNum < 0 ? -b.fastNum : b.fastNum);
            var aDen = (UInt128)a.fastDen;
            var bDen = (UInt128)b.fastDen;
            // Cancel before multiplying: gcd(a.num, a.den) = 1 and gcd(b.num, b.den) = 1 guarantees
            // cross-cancellation leaves a coprime pair.
            var left = Gcd(aAbs, bDen);
            var right = Gcd(bAbs, aDen);
            var an = left == 1 ? aAbs : aAbs / left;
            var bd = left == 1 ? bDen : bDen / left;
            var bn = right == 1 ? bAbs : bAbs / right;
            var ad = right == 1 ? aDen : aDen / right;
            if (TryMulUnsignedInline(an, bn, out var prodNum) && TryMulUnsignedInline(ad, bd, out var prodDen))
            {
                var negative = (a.fastNum < 0) ^ (b.fastNum < 0);
                return new(negative ? -prodNum : prodNum, prodDen, reduced: true);
            }
            var bigNum = (BigInteger)an * (BigInteger)bn;
            if ((a.fastNum < 0) ^ (b.fastNum < 0)) bigNum = -bigNum;
            return new(bigNum, (BigInteger)ad * (BigInteger)bd, reduced: true);
        }
        return MulBig(a.Numerator, a.Denominator, b.Numerator, b.Denominator);
    }

    public bool TryScaleToInteger(BigInteger scale, out BigInteger value)
    {
        if (scale.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        RequireInitialized();
        if (overflow is null && scale <= MaxInlineBig)
        {
            var status = TryScaleToInt128((Int128)scale, out var inlineValue, out var overflowValue);
            if (status == ScaleToInt128Status.NotExact) { value = BigInteger.Zero; return false; }
            value = status == ScaleToInt128Status.Inline ? (BigInteger)inlineValue : overflowValue;
            return true;
        }
        value = BigInteger.DivRem(Numerator * scale, Denominator, out var remainder);
        return remainder.IsZero;
    }

    public ScaleToInt128Status TryScaleToInt128(Int128 scale, out Int128 inlineValue, out BigInteger overflowValue)
    {
        if (scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        RequireInitialized();
        if (overflow is null)
        {
            if (fastNum == 0)
            {
                inlineValue = 0;
                overflowValue = BigInteger.Zero;
                return ScaleToInt128Status.Inline;
            }
            // Since gcd(|fastNum|, fastDen) == 1, fastDen | (fastNum * scale) iff fastDen | scale.
            var scaleU = (UInt128)scale;
            var denU = (UInt128)fastDen;
            if (scaleU % denU != 0)
            {
                inlineValue = 0;
                overflowValue = BigInteger.Zero;
                return ScaleToInt128Status.NotExact;
            }
            var factor = scaleU / denU;
            var numAbs = (UInt128)(fastNum < 0 ? -fastNum : fastNum);
            if (TryMulUnsignedInline(numAbs, factor, out var mag))
            {
                inlineValue = fastNum < 0 ? -mag : mag;
                overflowValue = BigInteger.Zero;
                return ScaleToInt128Status.Inline;
            }
            inlineValue = 0;
            overflowValue = (BigInteger)fastNum * (BigInteger)factor;
            return ScaleToInt128Status.Overflow;
        }
        var quotient = BigInteger.DivRem(overflow.Numerator * (BigInteger)scale, overflow.Denominator, out var rem);
        if (!rem.IsZero)
        {
            inlineValue = 0;
            overflowValue = BigInteger.Zero;
            return ScaleToInt128Status.NotExact;
        }
        if (quotient >= MinInlineBig && quotient <= MaxInlineBig)
        {
            inlineValue = (Int128)quotient;
            overflowValue = BigInteger.Zero;
            return ScaleToInt128Status.Inline;
        }
        inlineValue = 0;
        overflowValue = quotient;
        return ScaleToInt128Status.Overflow;
    }

    public static SignedRatio operator /(SignedRatio a, Int128 divisor)
    {
        if (divisor <= 0) throw new ArgumentOutOfRangeException(nameof(divisor), "The denominator must be positive.");
        a.RequireInitialized();
        if (a.overflow is null)
        {
            if (a.fastNum == 0) return Zero;
            var aAbs = (UInt128)(a.fastNum < 0 ? -a.fastNum : a.fastNum);
            var divU = (UInt128)divisor;
            var g = Gcd(aAbs, divU);
            var numU = g == 1 ? aAbs : aAbs / g;
            var divReduced = g == 1 ? divU : divU / g;
            if (TryMulUnsignedInline((UInt128)a.fastDen, divReduced, out var newDen))
                return new(a.fastNum < 0 ? -(Int128)numU : (Int128)numU, newDen, reduced: true);
            return new(a.fastNum < 0 ? -(BigInteger)numU : (BigInteger)numU, (BigInteger)a.fastDen * (BigInteger)divReduced, reduced: true);
        }
        return new(a.overflow.Numerator, a.overflow.Denominator * (BigInteger)divisor);
    }

    public static SignedRatio operator /(SignedRatio a, BigInteger divisor)
    {
        if (a.overflow is null && a.fastDen > 0 && divisor > 0 && divisor <= MaxInlineBig)
            return a / (Int128)divisor;
        return new(a.Numerator, a.Denominator * divisor);
    }

    public int CompareTo(SignedRatio other)
    {
        if (overflow is null && other.overflow is null && fastDen > 0 && other.fastDen > 0)
        {
            var leftSign = Int128.Sign(fastNum);
            var rightSign = Int128.Sign(other.fastNum);
            if (leftSign != rightSign) return leftSign.CompareTo(rightSign);
            if (fastDen == other.fastDen) return fastNum.CompareTo(other.fastNum);
            if (TryMulInline(fastNum, other.fastDen, out var lhs) && TryMulInline(other.fastNum, fastDen, out var rhs))
                return lhs.CompareTo(rhs);
        }
        return (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);
    }

    // The value rounded once at the scale, as a ratio for exact use after reporting.
    public SignedRatio Round(int scale, MidpointRounding tieRule) =>
        new(IntegerRounding.RoundQuotient(Numerator * BigInteger.Pow(10, scale), Denominator, tieRule), BigInteger.Pow(10, scale));

    // The value rounded once at the scale, as a plain decimal without trailing zeros.
    public string Format(int scale, MidpointRounding tieRule)
    {
        var scaled = IntegerRounding.RoundQuotient(Numerator * BigInteger.Pow(10, scale), Denominator, tieRule);
        var digits = BigInteger.Abs(scaled).ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
        var whole = digits[..^scale];
        var fraction = digits[^scale..].TrimEnd('0');
        return (scaled.Sign < 0 ? "-" : "") + (fraction.Length == 0 ? whole : $"{whole}.{fraction}");
    }

    private static SignedRatio AddBig(BigInteger an, BigInteger ad, BigInteger bn, BigInteger bd)
    {
        if (an.IsZero) return new(bn, bd, reduced: true);
        if (bn.IsZero) return new(an, ad, reduced: true);
        if (ad == bd)
        {
            var sum = an + bn;
            if (sum.IsZero) return Zero;
            return ad.IsOne ? new(sum, BigInteger.One, reduced: true) : new(sum, ad);
        }
        var shared = BigInteger.GreatestCommonDivisor(ad, bd);
        var bDen = shared.IsOne ? bd : bd / shared;
        var aDen = shared.IsOne ? ad : ad / shared;
        return new(an * bDen + bn * aDen, ad * bDen);
    }

    private static SignedRatio SubBig(BigInteger an, BigInteger ad, BigInteger bn, BigInteger bd)
    {
        if (bn.IsZero) return new(an, ad, reduced: true);
        if (an.IsZero) return new(-bn, bd, reduced: true);
        if (ad == bd)
        {
            var diff = an - bn;
            if (diff.IsZero) return Zero;
            return ad.IsOne ? new(diff, BigInteger.One, reduced: true) : new(diff, ad);
        }
        var shared = BigInteger.GreatestCommonDivisor(ad, bd);
        var bDen = shared.IsOne ? bd : bd / shared;
        var aDen = shared.IsOne ? ad : ad / shared;
        return new(an * bDen - bn * aDen, ad * bDen);
    }

    private static SignedRatio MulBig(BigInteger an, BigInteger ad, BigInteger bn, BigInteger bd)
    {
        if (an.IsZero || bn.IsZero) return Zero;
        var left = BigInteger.GreatestCommonDivisor(an, bd);
        var right = BigInteger.GreatestCommonDivisor(bn, ad);
        var aNum = left.IsOne ? an : an / left;
        var bDen = left.IsOne ? bd : bd / left;
        var bNum = right.IsOne ? bn : bn / right;
        var aDen = right.IsOne ? ad : ad / right;
        return new(aNum * bNum, aDen * bDen, reduced: true);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryAddInline(Int128 a, Int128 b, out Int128 result)
    {
        // Both a and b are in [-Int128.MaxValue, Int128.MaxValue].
        if (b >= 0 ? a <= Int128.MaxValue - b : a >= -Int128.MaxValue - b)
        {
            result = a + b;
            return true;
        }
        result = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TrySubInline(Int128 a, Int128 b, out Int128 result)
    {
        // Both a and b are in [-Int128.MaxValue, Int128.MaxValue].
        if (b <= 0 ? a <= Int128.MaxValue + b : a >= -Int128.MaxValue + b)
        {
            result = a - b;
            return true;
        }
        result = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryMulInline(Int128 a, Int128 b, out Int128 result)
    {
        if (a == 0 || b == 0) { result = 0; return true; }
        var ua = (UInt128)(a < 0 ? -a : a);
        var ub = (UInt128)(b < 0 ? -b : b);
        if (TryMulUnsignedInline(ua, ub, out var mag))
        {
            result = ((a < 0) ^ (b < 0)) ? -mag : mag;
            return true;
        }
        result = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryMulUnsignedInline(UInt128 a, UInt128 b, out Int128 result)
    {
        if (a == 0 || b == 0) { result = 0; return true; }
        if ((a >> 63) == 0 && (b >> 63) == 0)
        {
            result = (Int128)(a * b);
            return true;
        }
        if (a <= (UInt128)Int128.MaxValue / b)
        {
            result = (Int128)(a * b);
            return true;
        }
        result = default;
        return false;
    }

    private static UInt128 Gcd(UInt128 u, UInt128 v)
    {
        if (u == 0) return v;
        if (v == 0) return u;
        if (u <= ulong.MaxValue && v <= ulong.MaxValue)
            return Gcd64((ulong)u, (ulong)v);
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Gcd64(ulong u, ulong v)
    {
        var shift = BitOperations.TrailingZeroCount(u | v);
        u >>= BitOperations.TrailingZeroCount(u);
        do
        {
            v >>= BitOperations.TrailingZeroCount(v);
            if (u > v) (u, v) = (v, u);
            v -= u;
        } while (v != 0);
        return u << shift;
    }

    [GeneratedRegex(@"^-?[0-9]+(\.[0-9]+)?\z")]
    private static partial Regex PlainDecimal();
}

// exact_rational_half_even_18_v1: exact signed rational arithmetic; each reported
// value is rounded once, half to even, at 18 decimal places.
public static class HalfEven18
{
    public const string Policy = "exact_rational_half_even_18_v1";
    private const int Scale = 18;
    public static string Report(SignedRatio value) => value.Format(Scale, MidpointRounding.ToEven);
    public static SignedRatio Round(SignedRatio value) => value.Round(Scale, MidpointRounding.ToEven);
}
