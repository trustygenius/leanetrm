using System.Numerics;
using OpenEtrm.Shared.Numerics;

internal static class SignedRatioChecks
{
    public static int Run()
    {
        for (var a = -7; a <= 7; a++)
        for (var b = 1; b <= 9; b++)
        {
            var left = new SignedRatio(a, b);
            Equal(-left, -a, b);
            for (var c = -7; c <= 7; c++)
            for (var d = 1; d <= 9; d++)
            {
                var right = new SignedRatio(c, d);
                Equal(left + right, a * d + c * b, b * d);
                Equal(left - right, a * d - c * b, b * d);
                Equal(left * right, a * c, b * d);
            }
        }
        var large = BigInteger.Pow(10, 1400) + 1;
        Equal(-SignedRatio.Zero, 0, 1);
        Equal(-new SignedRatio(large, 7), -large, 7);
        Equal(new SignedRatio(1, large) + new SignedRatio(large - 1, large), 1, 1);
        Equal(new SignedRatio(large, 3) * new SignedRatio(3, large), 1, 1);
        Equal(new SignedRatio(-large, 7) - new SignedRatio(-large, 7), 0, 1);
        Equal(new SignedRatio(3, 10) + new SignedRatio(7, 10), 1, 1);
        Equal(new SignedRatio(1, 6) + new SignedRatio(1, 6), 1, 3);
        if (!new SignedRatio(-3, 8).TryScaleToInteger(1000, out var exact) || exact != -375)
            throw new Exception("Terminating signed fractions must project exactly.");
        if (new SignedRatio(1, 3).TryScaleToInteger(BigInteger.Pow(10, 18), out _))
            throw new Exception("A nonterminating value must not be silently rounded.");
        RejectInvalid(() => _ = -default(SignedRatio));
        RejectInvalid(() => _ = default(SignedRatio) + default(SignedRatio));
        RejectInvalid(() => _ = default(SignedRatio) + SignedRatio.Zero);
        RejectInvalid(() => _ = SignedRatio.Zero + default(SignedRatio));
        RejectInvalid(() => _ = default(SignedRatio) - SignedRatio.Zero);
        RejectInvalid(() => _ = SignedRatio.Zero - default(SignedRatio));
        RejectInvalid(() => _ = default(SignedRatio) * SignedRatio.Zero);
        RejectInvalid(() => _ = SignedRatio.Zero * default(SignedRatio));
        RejectInvalid(() => default(SignedRatio).TryScaleToInteger(100, out _));
        CheckInt128BoundariesAndZeroAlloc();
        Console.WriteLine("PASS signed rational arithmetic: independent exhaustive fractions, unary negation, large cancellation, Int128 boundaries and zero-allocation fast path");
        return 1;
    }

    private static void CheckInt128BoundariesAndZeroAlloc()
    {
        var max128 = (BigInteger)Int128.MaxValue;
        var min128 = (BigInteger)Int128.MinValue;
        var scale18 = (Int128)1_000_000_000_000_000_000L;

        // Exact Int128.MaxValue and Int128.MinValue boundary handling + promotion/demotion
        var atMax = new SignedRatio(Int128.MaxValue, 1);
        Equal(atMax, max128, 1);
        Equal(-atMax, -max128, 1);

        var aboveMax = atMax + new SignedRatio(1, 1);
        Equal(aboveMax, max128 + 1, 1);
        var demotedFromAbove = aboveMax - new SignedRatio(1, 1);
        Equal(demotedFromAbove, max128, 1);
        if (!demotedFromAbove.Equals(atMax) || demotedFromAbove.GetHashCode() != atMax.GetHashCode())
            throw new Exception("Demoted SignedRatio must match inline Equals and GetHashCode canonically.");

        var atMin = new SignedRatio(Int128.MinValue, 1);
        Equal(atMin, min128, 1);
        Equal(-atMin, -min128, 1);
        var atMinHalf = new SignedRatio(Int128.MinValue, 2);
        Equal(atMinHalf, min128 / 2, 1);
        if (!atMinHalf.Equals(new SignedRatio(min128 / 2, 1)) || atMinHalf.GetHashCode() != new SignedRatio(min128 / 2, 1).GetHashCode())
            throw new Exception("Reduced Int128.MinValue/2 must canonicalize cleanly.");

        // Cross-cancellation near Int128 bounds
        var p1 = new SignedRatio(Int128.MaxValue, 3);
        var p2 = new SignedRatio(3, Int128.MaxValue);
        Equal(p1 * p2, 1, 1);
        if (!(p1 * p2).Equals(new SignedRatio(1, 1)) || (p1 * p2).GetHashCode() != new SignedRatio(1, 1).GetHashCode())
            throw new Exception("Cross-cancelled boundary product must canonicalize to 1/1.");

        // CompareTo across inline, overflow, and mixed pairs
        var over = new SignedRatio(max128 + 5, 1);
        var negOver = new SignedRatio(-max128 - 5, 1);
        if (atMax.CompareTo(over) >= 0 || over.CompareTo(atMax) <= 0)
            throw new Exception("CompareTo failed between inline and positive overflow SignedRatio.");
        if (atMax.CompareTo(negOver) <= 0 || negOver.CompareTo(atMax) >= 0)
            throw new Exception("CompareTo failed between inline and negative overflow SignedRatio.");
        if (new SignedRatio(Int128.MaxValue - 1, Int128.MaxValue).CompareTo(new SignedRatio(Int128.MaxValue - 2, Int128.MaxValue - 1)) <= 0)
            throw new Exception("CompareTo failed on large cross-product inline fractions.");

        // TryScaleToInt128: NotExact, Inline, Overflow
        var status1 = new SignedRatio(1, 3).TryScaleToInt128(scale18, out _, out _);
        if (status1 != ScaleToInt128Status.NotExact)
            throw new Exception($"Expected NotExact for 1/3 at 10^18; got {status1}.");
        var status2 = new SignedRatio(-12345, 8).TryScaleToInt128(scale18, out var scaledInline, out _);
        if (status2 != ScaleToInt128Status.Inline || scaledInline != -(Int128)12345 * (scale18 / 8))
            throw new Exception($"Expected Inline exact scaled value; got {status2}, {scaledInline}.");
        var hugeExact = new SignedRatio(BigInteger.Pow(10, 21), 1);
        var status3 = hugeExact.TryScaleToInt128(scale18, out _, out var scaledOverflow);
        if (status3 != ScaleToInt128Status.Overflow || scaledOverflow != BigInteger.Pow(10, 39))
            throw new Exception($"Expected Overflow exact scaled value for 10^21 at 10^18; got {status3}.");

        // Zero-allocation assertion on inline Int128 SignedRatio arithmetic (after JIT warm-up)
        var a = new SignedRatio((Int128)4525 * (scale18 / 100), scale18);
        var b = new SignedRatio(-(Int128)1275 * (scale18 / 100), scale18);
        var c = new SignedRatio(3, 8);
        int sink = RunInlineWorkload(a, b, c, scale18);
        long before = GC.GetAllocatedBytesForCurrentThread();
        sink ^= RunInlineWorkload(a, b, c, scale18);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        if (allocated != 0 || sink == int.MinValue)
            throw new Exception($"Expected 0 bytes heap allocation on inline SignedRatio arithmetic; allocated {allocated} bytes.");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int RunInlineWorkload(SignedRatio a, SignedRatio b, SignedRatio c, Int128 scale18)
    {
        int acc = 0;
        var cur = a;
        var step = scale18 / 1000;
        var baseNum = (Int128)45 * scale18;
        for (int i = 0; i < 64; i++)
        {
            var sum = cur + b;
            var diff = sum - b;
            var prod = diff * c;
            var neg = -prod;
            acc ^= neg.CompareTo(prod);
            acc ^= diff.Equals(cur) ? 1 : 0;
            acc ^= diff.GetHashCode();
            if (prod.TryScaleToInt128(scale18, out var s, out _) == ScaleToInt128Status.Inline)
                acc ^= (int)s;
            cur = new SignedRatio(baseNum + i * step, scale18);
        }
        return acc;
    }

    private static void RejectInvalid(Action action)
    {
        try { action(); } catch (ArgumentOutOfRangeException) { return; }
        throw new Exception("An uninitialized ratio must fail with an invalid denominator.");
    }

    private static void Equal(SignedRatio value, BigInteger numerator, BigInteger denominator)
    {
        if (value.Denominator <= 0 || value.Numerator * denominator != numerator * value.Denominator ||
            BigInteger.GreatestCommonDivisor(value.Numerator, value.Denominator) != 1)
            throw new Exception("Signed ratio differs from the independent cross-product oracle or is not reduced.");
    }
}
