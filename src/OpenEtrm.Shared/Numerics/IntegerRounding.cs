using System.Numerics;

namespace OpenEtrm.Shared.Numerics;

// Rounds the exact signed quotient once. Callers own units, scales and policies.
public static class IntegerRounding
{
    public static BigInteger RoundQuotient(BigInteger numerator, BigInteger denominator, MidpointRounding tieRule)
    {
        if (denominator.Sign <= 0) throw new ArgumentOutOfRangeException(nameof(denominator));
        if (tieRule is not (MidpointRounding.ToEven or MidpointRounding.AwayFromZero))
            throw new ArgumentOutOfRangeException(nameof(tieRule));
        var quotient = BigInteger.DivRem(BigInteger.Abs(numerator), denominator, out var remainder);
        var comparison = (2 * remainder).CompareTo(denominator);
        if (comparison > 0 || comparison == 0 && (tieRule == MidpointRounding.AwayFromZero || !quotient.IsEven))
            quotient++;
        return numerator.Sign<0?-quotient:quotient;
    }

    public static Int128 RoundQuotient(Int128 numerator, Int128 denominator, MidpointRounding tieRule)
    {
        if (denominator <= 0) throw new ArgumentOutOfRangeException(nameof(denominator));
        if (tieRule is not (MidpointRounding.ToEven or MidpointRounding.AwayFromZero))
            throw new ArgumentOutOfRangeException(nameof(tieRule));
        var negative = numerator < 0;
        var absNum = numerator == Int128.MinValue
            ? (UInt128)Int128.MaxValue + 1
            : (UInt128)(negative ? -numerator : numerator);
        var den = (UInt128)denominator;
        var (quotient, remainder) = UInt128.DivRem(absNum, den);
        // remainder < den <= Int128.MaxValue < 2^127, so 2 * remainder < 2^128 cannot overflow UInt128.
        var comparison = (remainder << 1).CompareTo(den);
        if (comparison > 0 || (comparison == 0 && (tieRule == MidpointRounding.AwayFromZero || (quotient & 1) != 0)))
            quotient++;
        if (negative && quotient == (UInt128)Int128.MaxValue + 1)
            return Int128.MinValue;
        return negative ? -(Int128)quotient : (Int128)quotient;
    }
}
