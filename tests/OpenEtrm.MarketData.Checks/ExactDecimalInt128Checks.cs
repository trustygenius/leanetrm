using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using OpenEtrm.MarketData;
using OpenEtrm.Shared.Numerics;

internal static class ExactDecimalInt128Checks
{
    private static readonly BigInteger Scale = BigInteger.Pow(10, 18);
    private static readonly BigInteger Limit = BigInteger.Pow(10, 42);

    public static int Run()
    {
        CheckOracleParityAcrossBoundaries();
        CheckPromotionDemotionAndCanonicalEquality();
        CheckParsingFormattingAndRefusals();
        CheckExactAmountInterop();
        CheckZeroAllocationInlineFastPath();
        Console.WriteLine("PASS p48a ExactDecimal Int128: independent BigInteger oracle parity, boundary promotion/demotion, formatting, amount interop and zero-allocation fast path");
        return 5;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject(string code, Action action, string context)
    {
        try { action(); }
        catch (MarketDataException error) when (error.Code == code) { return; }
        throw new Exception($"Expected MarketDataException('{code}') for {context}.");
    }

    private static string OracleToString(BigInteger scaled)
    {
        var abs = BigInteger.Abs(scaled);
        var whole = BigInteger.DivRem(abs, Scale, out var frac);
        var suffix = frac.IsZero ? "" : "." + frac.ToString("D18", CultureInfo.InvariantCulture).TrimEnd('0');
        return (scaled.Sign < 0 ? "-" : "") + whole.ToString(CultureInfo.InvariantCulture) + suffix;
    }

    private static void CheckOracleParityAcrossBoundaries()
    {
        var maxInline = (BigInteger)Int128.MaxValue;
        var minInt128 = (BigInteger)Int128.MinValue;
        var maxLimit = Limit - BigInteger.One;

        BigInteger[] corpus =
        [
            BigInteger.Zero,
            BigInteger.One,
            -BigInteger.One,
            Scale / 100, // 0.01
            -(Scale / 100),
            Scale / 8, // 0.125
            Scale, // 1
            -Scale,
            2 * Scale,
            -2 * Scale,
            BigInteger.Parse("45250000000000000000"), // 45.25
            BigInteger.Parse("-123456789012345678901234"), // -123456.789012345678901234
            BigInteger.Parse("10000000000000000000000000000"), // 10^10
            BigInteger.Parse("-10000000000000000000000000000"),
            maxInline - BigInteger.One,
            maxInline,
            -maxInline,
            maxInline + BigInteger.One,
            minInt128,
            minInt128 - BigInteger.One,
            BigInteger.Pow(10, 40), // 10^22
            -BigInteger.Pow(10, 40),
            maxLimit - Scale,
            maxLimit,
            -maxLimit
        ];

        var decimals = corpus.Select(ExactDecimal.FromScaled).ToArray();

        // Unary ops, Parse, TryParse, ToString, TryFormat, ScaledValue, Abs
        Span<char> fmtBuf = stackalloc char[64];
        for (int i = 0; i < corpus.Length; i++)
        {
            var bi = corpus[i];
            var d = decimals[i];
            Require(d.ScaledValue == bi, $"ScaledValue mismatch for {bi}.");

            var expectedStr = OracleToString(bi);
            Require(d.ToString() == expectedStr, $"ToString mismatch: got '{d}', expected '{expectedStr}'.");
            Require(d.TryFormat(fmtBuf, out int written) && fmtBuf[..written].SequenceEqual(expectedStr),
                $"TryFormat mismatch for '{expectedStr}'.");

            var reparsed = ExactDecimal.Parse(expectedStr);
            Require(reparsed == d && reparsed.Equals(d) && reparsed.GetHashCode() == d.GetHashCode(),
                $"Parse round-trip mismatch for '{expectedStr}'.");
            Require(ExactDecimal.TryParse(expectedStr, out var tp1) && tp1 == d, $"TryParse(string) failed for '{expectedStr}'.");
            Require(ExactDecimal.TryParse(expectedStr.AsSpan(), out var tp2) && tp2 == d, $"TryParse(span) failed for '{expectedStr}'.");

            // Unary negation
            var negBi = -bi;
            if (BigInteger.Abs(negBi) < Limit)
            {
                var negD = -d;
                Require(negD.ScaledValue == negBi && negD.ToString() == OracleToString(negBi), $"Unary minus mismatch for {bi}.");
            }

            // Abs
            var absBi = BigInteger.Abs(bi);
            var absD = d.Abs();
            Require(absD.ScaledValue == absBi && absD.ToString() == OracleToString(absBi), $"Abs mismatch for {bi}.");
        }

        // Pairwise +, -, *, /, CompareTo, Equals, IsMultipleOf, RoundToIncrement
        for (int i = 0; i < corpus.Length; i++)
        for (int j = 0; j < corpus.Length; j++)
        {
            var aBi = corpus[i]; var bBi = corpus[j];
            var a = decimals[i]; var b = decimals[j];

            Require(Math.Sign(a.CompareTo(b)) == Math.Sign(aBi.CompareTo(bBi)), $"CompareTo mismatch for ({a}, {b}).");
            Require(a.Equals(b) == (aBi == bBi), $"Equals mismatch for ({a}, {b}).");
            if (aBi == bBi) Require(a.GetHashCode() == b.GetHashCode(), $"GetHashCode mismatch for equal ({a}, {b}).");

            // Addition
            var sumBi = aBi + bBi;
            if (BigInteger.Abs(sumBi) < Limit)
                Require((a + b).ScaledValue == sumBi, $"Addition mismatch: {a} + {b}.");
            else
                Reject("numeric_range", () => _ = a + b, $"{a} + {b}");

            // Subtraction
            var diffBi = aBi - bBi;
            if (BigInteger.Abs(diffBi) < Limit)
                Require((a - b).ScaledValue == diffBi, $"Subtraction mismatch: {a} - {b}.");
            else
                Reject("numeric_range", () => _ = a - b, $"{a} - {b}");

            // Multiplication
            var prodQ = BigInteger.DivRem(aBi * bBi, Scale, out var prodRem);
            if (!prodRem.IsZero)
                Reject("precision_loss", () => _ = a * b, $"{a} * {b}");
            else if (BigInteger.Abs(prodQ) >= Limit)
                Reject("numeric_range", () => _ = a * b, $"{a} * {b}");
            else
                Require((a * b).ScaledValue == prodQ, $"Multiplication mismatch: {a} * {b}.");

            // Exact division (DivideExact and operator /)
            if (bBi.IsZero)
            {
                Reject("numeric_division", () => _ = a.DivideExact(b), $"{a}.DivideExact(0)");
                Reject("numeric_division", () => _ = a / b, $"{a} / 0");
            }
            else
            {
                var divQ = BigInteger.DivRem(aBi * Scale, bBi, out var divRem);
                if (!divRem.IsZero)
                {
                    Reject("precision_loss", () => _ = a.DivideExact(b), $"{a} / {b}");
                    Reject("precision_loss", () => _ = a / b, $"{a} / {b}");
                }
                else if (BigInteger.Abs(divQ) >= Limit)
                {
                    Reject("numeric_range", () => _ = a.DivideExact(b), $"{a} / {b}");
                }
                else
                {
                    var q1 = a.DivideExact(b);
                    var q2 = a / b;
                    Require(q1.ScaledValue == divQ && q2 == q1, $"Division mismatch: {a} / {b}.");
                }
            }

            // IsMultipleOf and RoundToIncrement for positive b
            if (bBi.Sign > 0)
            {
                Require(a.IsMultipleOf(b) == (aBi % bBi == 0), $"IsMultipleOf mismatch: ({a}, {b}).");
                foreach (var tie in new[] { CashTieRule.ToEven, CashTieRule.AwayFromZero })
                {
                    var roundedBi = IntegerRounding.RoundQuotient(aBi, bBi,
                        tie == CashTieRule.ToEven ? MidpointRounding.ToEven : MidpointRounding.AwayFromZero) * bBi;
                    if (BigInteger.Abs(roundedBi) < Limit)
                        Require(a.RoundToIncrement(b, tie).ScaledValue == roundedBi, $"RoundToIncrement mismatch: ({a}, {b}, {tie}).");
                    else
                        Reject("numeric_range", () => _ = a.RoundToIncrement(b, tie), $"RoundToIncrement({a}, {b}, {tie})");
                }
            }
        }
    }

    private static void CheckPromotionDemotionAndCanonicalEquality()
    {
        var maxInline = ExactDecimal.FromScaled(Int128.MaxValue);
        var negMaxInline = ExactDecimal.FromScaled(-Int128.MaxValue);
        var eps = ExactDecimal.Parse("0.000000000000000001");
        var zero = ExactDecimal.Parse("0");
        var negZero = ExactDecimal.Parse("-0");
        var negZeroFrac = ExactDecimal.Parse("-0.000");

        Require(default(ExactDecimal) == zero && default(ExactDecimal).GetHashCode() == zero.GetHashCode(),
            "default(ExactDecimal) must equal ExactDecimal.Parse(\"0\") with identical hash.");
        Require(negZero == zero && negZero.GetHashCode() == zero.GetHashCode() && negZero.ToString() == "0",
            "-0 must canonicalize to 0.");
        Require(negZeroFrac == zero && negZeroFrac.GetHashCode() == zero.GetHashCode() && negZeroFrac.ToString() == "0",
            "-0.000 must canonicalize to 0.");

        // Promote above Int128.MaxValue and demote back
        var promotedPos = maxInline + eps;
        Require(!promotedPos.IsInline && maxInline.IsInline, "maxInline must be inline and maxInline + eps must promote to overflow.");
        var demotedPos = promotedPos - eps;
        Require(demotedPos.IsInline, "Demoting back to Int128.MaxValue must normalize to inline.");
        Require(demotedPos.Equals(maxInline) && demotedPos.GetHashCode() == maxInline.GetHashCode(),
            "Demoted Int128.MaxValue must equal inline Int128.MaxValue with identical hash.");

        // Promote to Int128.MinValue (overflow because -Int128.MinValue overflows Int128) and demote back
        var promotedMin = negMaxInline - eps;
        Require(!promotedMin.IsInline && negMaxInline.IsInline, "-Int128.MaxValue must be inline and Int128.MinValue must promote.");
        Require((-promotedMin).ScaledValue == (BigInteger)Int128.MaxValue + 1, "Negating Int128.MinValue must succeed without overflow.");
        var demotedNeg = promotedMin + eps;
        Require(demotedNeg.IsInline && demotedNeg.Equals(negMaxInline) && demotedNeg.GetHashCode() == negMaxInline.GetHashCode(),
            "Demoted -Int128.MaxValue must equal inline -Int128.MaxValue with identical hash.");

        // High-magnitude promotion to 10^24 - 1e-18 and demotion back to 42.5
        var nearLimit = ExactDecimal.Parse("999999999999999999999999.999999999999999999");
        var offset = ExactDecimal.Parse("999999999999999999999957.499999999999999999");
        var diff = nearLimit - offset;
        var expected = ExactDecimal.Parse("42.5");
        Require(diff.IsInline && diff.Equals(expected) && diff.GetHashCode() == expected.GetHashCode(),
            "High-magnitude difference demoting to 42.5 must be inline and canonically equal.");

        // 256-bit intermediate product staying inline vs promoting
        var bigA = ExactDecimal.Parse("10000000000"); // 10^10
        var bigB = ExactDecimal.Parse("10000000000"); // 10^10
        var prodInline = bigA * bigB; // 10^20 < 1.7014e20 -> stays inline!
        Require(prodInline.IsInline && prodInline.ToString() == "100000000000000000000", "10^10 * 10^10 must fit inline.");
        var prodPromote = bigA * ExactDecimal.Parse("20000000000"); // 2e20 > 1.7014e20 -> promotes!
        Require(!prodPromote.IsInline && prodPromote.ToString() == "200000000000000000000", "10^10 * 2*10^10 must promote cleanly.");
        var backInline = prodPromote / ExactDecimal.Parse("2");
        Require(backInline.IsInline && backInline == prodInline && backInline.GetHashCode() == prodInline.GetHashCode(),
            "Dividing promoted 2e20 by 2 must demote canonically back to inline 1e20.");
    }

    private static void CheckParsingFormattingAndRefusals()
    {
        string[] invalidFormats =
        [
            "", " ", " 1", "1 ", "+1", "+0", "-", "-.", ".", ".5", "1.", "00", "01", "-00", "-01",
            "1e5", "1E-2", "1_000", "1,000", "NaN", "Infinity",
            "1.0000000000000000001", // 19 fractional digits
            "-10000000000000000000000000.000000000000000000", // length 46 > 45
            "\u0661", // Arabic-Indic digit 1
            "1.\u0665"
        ];
        foreach (var bad in invalidFormats)
        {
            Reject("numeric_format", () => _ = ExactDecimal.Parse(bad), $"Parse('{bad}')");
            Require(!ExactDecimal.TryParse(bad, out _), $"TryParse(string) must reject '{bad}'.");
            Require(!ExactDecimal.TryParse(bad.AsSpan(), out _), $"TryParse(span) must reject '{bad}'.");
        }
        Require(!ExactDecimal.TryParse((string?)null, out _), "TryParse(null) must return false.");
        Reject("numeric_format", () => _ = ExactDecimal.Parse(null!), "Parse(null)");

        // Range bounds at 10^24
        Reject("numeric_range", () => _ = ExactDecimal.Parse("1000000000000000000000000"), "10^24");
        Reject("numeric_range", () => _ = ExactDecimal.Parse("-1000000000000000000000000"), "-10^24");
        Reject("numeric_range", () => _ = ExactDecimal.Parse("-1000000000000000000000000.000000000000000000"), "-10^24 with 18 zeros");
        Require(!ExactDecimal.TryParse("1000000000000000000000000", out _), "TryParse must reject 10^24.");

        // TryFormat buffer too small returns false cleanly
        Span<char> tiny = stackalloc char[3];
        Require(!ExactDecimal.Parse("1234.5").TryFormat(tiny, out _), "TryFormat into undersized buffer must return false.");
    }

    private static void CheckExactAmountInterop()
    {
        var rev = new ReferenceRevision(Guid.Parse("00000000-0000-0000-0000-000000000021"), Guid.Parse("00000000-0000-0000-0000-000000000022"));
        var usd = new ReferenceKey(rev, "USD");
        var mwh = new ReferenceKey(rev, "MWh");
        var unit = new PriceUnit(usd, mwh, ExactDecimal.Parse("1"));

        var m1 = ExactMoney.FromMoney(new Money(ExactDecimal.Parse("12345.67"), usd));
        var m2 = ExactMoney.FromMoney(new Money(ExactDecimal.Parse("-2345.67"), usd));
        Require(m1.Add(m2).ToMoney().Amount == ExactDecimal.Parse("10000"), "ExactMoney inline add/ToMoney mismatch.");
        Require(m1.Scale(ExactDecimal.Parse("2")).DivideBy(ExactDecimal.Parse("2")) == m1, "ExactMoney Scale/DivideBy round-trip mismatch.");

        // Overflow ExactDecimal -> ExactMoney -> ToMoney round-trip
        var huge = ExactDecimal.Parse("500000000000000000000.125"); // 5e20 + 0.125 (overflow ExactDecimal)
        var mHuge = ExactMoney.FromMoney(new Money(huge, usd));
        Require(mHuge.ToMoney().Amount == huge, "Overflow ExactMoney ToMoney round-trip failed.");

        var p1 = ExactUnitPrice.FromPrice(new UnitPrice(ExactDecimal.Parse("48.75"), unit));
        var p2 = ExactUnitPrice.FromPrice(new UnitPrice(ExactDecimal.Parse("1.25"), unit));
        var qty = new Quantity(ExactDecimal.Parse("744"), mwh);
        Require(p1.Add(p2).ExactTimes(qty).ToMoney().Amount == ExactDecimal.Parse("37200"), "ExactUnitPrice Add/ExactTimes mismatch.");
        Require(p1.Scale(ExactDecimal.Parse("2")).ToUnitPriceExact().Value == ExactDecimal.Parse("97.5"), "ExactUnitPrice Scale/ToUnitPriceExact mismatch.");

        // L2: Uninitialized default(SignedRatio) refused consistently by ExactMoney.FromRatio and ExactQuantity.FromRatio
        Reject("numeric_division", () => _ = ExactMoney.FromRatio(default, usd), "ExactMoney.FromRatio(default)");
        Reject("numeric_division", () => _ = ExactQuantity.FromRatio(default, mwh), "ExactQuantity.FromRatio(default)");
    }

    private static void CheckZeroAllocationInlineFastPath()
    {
        // Warm up JIT thoroughly before measuring thread allocations
        var a = ExactDecimal.Parse("45123.456789");
        var b = ExactDecimal.Parse("12876.543211");
        var c = ExactDecimal.Parse("0.25");
        var inc = ExactDecimal.Parse("0.01");
        int sink = RunZeroAllocLoop(a, b, c, inc);

        long before = GC.GetAllocatedBytesForCurrentThread();
        sink ^= RunZeroAllocLoop(a, b, c, inc);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Require(allocated == 0 && sink != int.MinValue,
            $"Expected 0 bytes heap allocation on inline Int128 ExactDecimal arithmetic/parse/format; allocated {allocated} bytes.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunZeroAllocLoop(ExactDecimal a, ExactDecimal b, ExactDecimal c, ExactDecimal inc)
    {
        Span<char> buf = stackalloc char[64];
        ReadOnlySpan<char> text = "-987654321.123456";
        int acc = 0;
        var cur = a;
        for (int i = 0; i < 64; i++)
        {
            var sum = cur + b;
            var diff = sum - b;
            var neg = -diff;
            var abs = neg.Abs();
            var prod = abs * c;
            var quot = prod / c;
            var rounded = quot.RoundToIncrement(inc, CashTieRule.ToEven);
            acc ^= rounded.CompareTo(cur);
            acc ^= quot.Equals(abs) ? 1 : 0;
            acc ^= quot.GetHashCode();
            acc ^= rounded.IsMultipleOf(inc) ? 2 : 0;
            if (ExactDecimal.TryParse(text, out var parsed) && parsed.TryFormat(buf, out int len))
                acc ^= len ^ buf[0] ^ parsed.GetHashCode();
            cur = cur + inc;
        }
        return acc;
    }
}
