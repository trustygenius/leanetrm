using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using OpenEtrm.MarketData.Options;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData;

// Explicit finite-difference diagnostic returned for every factor/book evaluation under
// deterministic_binary64_v1 so callers observe numerical cancellation explicitly instead
// of silent ULP noise.
public sealed record FiniteDifferenceDiagnostic(
    double Base,
    double Up,
    double Down,
    double UpPnl,
    double DownPnl,
    double BumpSize,
    double Delta,
    double Gamma,
    double DeltaDigitsLost,
    double GammaDigitsLost,
    double RelativeStepDigitsLost,
    bool CancellationWarning,
    string? WarningReason);

// Immutable calculation receipt persisted alongside every deterministic_binary64_v1 run.
public sealed record DeterministicBinary64Receipt(
    string NumericalPolicy,
    string ReductionPolicy,
    string TranscendentalPolicy,
    double CancellationWarningThresholdDigits,
    int MaxDegreeOfParallelism);

// Explicit, opt-in IEEE-754 binary64 risk & option numerical engine (Proposal P48A §2.2).
// Never a silent default: contractual valuation and settlement continue to use exact rational
// arithmetic. All elementary functions (Exp, Log, NormalPdf, NormalCdf) are implemented in
// pure IEEE-754 binary64 arithmetic (+, -, *, /, sqrt) with zero platform-varying libm/erfc
// calls so x86_64 and arm64 workers produce bit-identical results.
//
// Documented error bounds (verified against 30-digit LatticeDecimal / 60-digit Taylor oracles):
// - Exp(x):       <= 1 ULP (< 2.3e-16 relative) across [-745, 709.78]
// - Log(x):       <= 1 ULP (< 2.3e-16 relative) across all positive finite binary64 values
// - NormalPdf(x): < 5e-16 relative across [-37, +37] via exact 4-bit split exponent
// - NormalCdf(x): < 5e-16 absolute across all real x (< 2e-15 relative down to x = -37),
//                 bit-adjacent monotone across every branch boundary (+/-1, +/-2, +/-4, +/-8, +/-38.5)
public static class DeterministicBinary64
{
    public const string PolicyId = "deterministic_binary64_v1";
    public const string ReductionPolicyId = "canonical_pairwise_tree_v1";
    public const string TranscendentalPolicyId = "ieee754_pure_chebyshev_laplace_v1";
    public const double CancellationWarningDigitsThreshold = 8.0;

    // Power-of-2 leaf block size for parallel canonical tree reduction.
    // Because the canonical tree splits at the largest power of 2 < n, any power-of-2-aligned
    // block is an exact subtree; parallel reduction is bit-for-bit identical for any thread count.
    private const int ParallelBlockSize = 1024;

    private const double InvSqrt2Pi = 0.39894228040143267793994605993438;
    private const double InvLn2 = 1.44269504088896340735992468100189;
    private const double InvLn10 = 0.43429448190325182765112891891661;
    // Cody-Waite hi/lo split of ln(2): Ln2Hi has 20 trailing zero mantissa bits so k * Ln2Hi
    // is exact in IEEE-754 binary64 for all |k| <= 1075.
    private const double Ln2Hi = 6.93147180369123816490e-01; // 0x3FE62E42FEE00000
    private const double Ln2Lo = 1.90821492927058770002e-10; // 0x3DEA39EF35793C76
    private const double Sqrt2 = 1.4142135623730950488016887242097;

    // Clean-room Chebyshev coefficients for (Phi(x) - 0.5) / x as a function of u = x^2 on [0, 1],
    // evaluated via Clenshaw recurrence in t = 2*u - 1 (exact affine map). Max abs error < 2e-16.
    private static readonly double[] CentralCheb0To1 =
    [
        0.3690955161047672,
        -0.028768099550741277,
        0.001047259750914927,
        -3.065264562641616e-05,
        7.371168584164308e-07,
        -1.496603254968702e-08,
        2.6239166153334063e-10,
        -4.043933706377385e-12,
        5.556950740668912e-14,
        -6.887180239708937e-16,
        7.771932123131337e-18,
        -8.048852735243063e-20,
        7.701331055737142e-22,
        -6.847283952644542e-24,
        5.68528035086454e-26,
        -4.427464335260427e-28,
        3.246329727413912e-30,
        -2.2486656293604704e-32
    ];

    // Clean-room Chebyshev coefficients for x * R(x) = x * (1 - Phi(x)) / phi(x) on [1.0, 2.0],
    // evaluated via Clenshaw recurrence in t = 2*x - 3.0 (exact affine map).
    private static readonly double[] MillsCheb1To2 =
    [
        0.7615955976678335,
        0.09217466946206228,
        -0.012256316434006117,
        0.001343421855921816,
        -0.0001293638374289377,
        1.129751658908623e-05,
        -9.119590804121448e-07,
        6.890892651899811e-08,
        -4.918124217094221e-09,
        3.33801601297111e-10,
        -2.165886896676967e-11,
        1.3492200359284736e-12,
        -8.097331394337798e-14,
        4.695468944849745e-15,
        -2.6373621282252387e-16,
        1.437939222263307e-17,
        -7.624257625348324e-19,
        3.9377618479082534e-20,
        -1.98391956630737e-21,
        9.762966950488034e-23,
        -4.698121756416481e-24,
        2.2085314461753893e-25
    ];

    // Clean-room Chebyshev coefficients for x * R(x) on [2.0, 4.0],
    // evaluated via Clenshaw recurrence in t = x - 3.0 (exact affine map). Max rel error < 1.4e-16.
    private static readonly double[] MillsCheb2To4 =
    [
        0.9044450614413632,
        0.050368271715331356,
        -0.009544710098454558,
        0.001537035623031334,
        -0.00022256514275723193,
        2.977819355142364e-05,
        -3.7398260088100723e-06,
        4.4541194848432686e-07,
        -5.06699893434805e-08,
        5.535219800701659e-09,
        -5.830508207589427e-10,
        5.941514235643651e-11,
        -5.873267835565935e-12,
        5.644619451029537e-13,
        -5.2843894641742485e-14,
        4.827009152371099e-15,
        -4.30834443596805e-16,
        3.7622066160765853e-17,
        -3.2176986402914615e-18,
        2.680498179525067e-19
    ];

    // Clean-room Chebyshev coefficients for x * R(x) on [4.0, 8.0],
    // evaluated via Clenshaw recurrence in t = 0.5 * x - 3.0 (exact affine map). Max rel error < 1.5e-16.
    private static readonly double[] MillsCheb4To8 =
    [
        0.9702053157456987,
        0.018350466911277067,
        -0.004212163959812466,
        0.0008447586995676857,
        -0.0001559118213609019,
        2.71232171031961e-05,
        -4.506826825327434e-06,
        7.21177524617594e-07,
        -1.1175434779014719e-07,
        1.6836919811547754e-08,
        -2.4736063573784326e-09,
        3.552014851696205e-10,
        -4.9946112170370524e-11,
        6.8876861503959734e-12,
        -9.327046417704788e-13,
        1.241608038732417e-13,
        -1.6263257095173486e-14,
        2.097801904140804e-15,
        -2.66668749428765e-16,
        3.342797462738732e-17,
        -4.1337542472242696e-18,
        4.976026444303042e-19
    ];

    private const long MaxExactDoubleInt64 = 9_007_199_254_740_992L; // 2^53

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double RequireFinite(double value, string? context = null)
    {
        if (!double.IsFinite(value))
            throw new MarketDataException("numeric_overflow",
                context is null
                    ? "Deterministic binary64 arithmetic requires finite IEEE-754 values; NaN and Infinity are refused."
                    : $"Deterministic binary64 value '{context}' is non-finite (NaN or Infinity).");
        return value;
    }

    // Exact 0.5-ULP boundary conversion from ExactDecimal to IEEE-754 binary64.
    public static double FromExact(ExactDecimal value)
    {
        if (value.IsZero) return 0.0;
        if (value.TryGetScaledInt128(out var fast))
        {
            // Strip powers of 10 from 10^18 so single-rounding IEEE-754 division is exact
            // whenever the reduced integer fits within the 53-bit significand (<= 2^53).
            double divisor = 1e18;
            if (fast % 1_000_000_000L == 0)
            {
                fast /= 1_000_000_000L;
                divisor = 1e9;
                if (fast % 1_000_000L == 0)
                {
                    fast /= 1_000_000L;
                    divisor = 1e3;
                    if (fast % 1_000L == 0)
                    {
                        fast /= 1_000L;
                        divisor = 1.0;
                    }
                }
            }
            if (fast >= -MaxExactDoubleInt64 && fast <= MaxExactDoubleInt64)
            {
                var exact = divisor == 1.0 ? (double)(long)fast : (double)(long)fast / divisor;
                return RequireFinite(exact, "ExactDecimal boundary conversion");
            }

            Span<char> buf = stackalloc char[64];
            if (value.TryFormat(buf, out var written))
                return RequireFinite(double.Parse(buf[..written], CultureInfo.InvariantCulture), "ExactDecimal boundary conversion");
        }
        return RequireFinite(double.Parse(value.ToString(), CultureInfo.InvariantCulture), "ExactDecimal boundary conversion");
    }

    // Exact 0.5-ULP boundary conversion from SignedRatio to IEEE-754 binary64, immune to
    // intermediate overflow when large numerators and denominators cancel, and refusing
    // values outside finite binary64 range with numeric_overflow.
    public static double FromRatio(SignedRatio value)
    {
        if (value.TryGetInline(out var n128, out var d128))
        {
            if (n128 == 0) return 0.0;
            if (n128 >= -MaxExactDoubleInt64 && n128 <= MaxExactDoubleInt64 && d128 <= MaxExactDoubleInt64)
                return RequireFinite((double)(long)n128 / (double)(long)d128, "SignedRatio boundary conversion");
            return FromRatioExactBig((BigInteger)n128, (BigInteger)d128);
        }
        var d = value.Denominator;
        if (d.Sign <= 0)
            throw new MarketDataException("numeric_division", "A rational value requires a positive denominator.");
        var n = value.Numerator;
        if (n.IsZero) return 0.0;
        return FromRatioExactBig(n, d);
    }

    private static double FromRatioExactBig(BigInteger n, BigInteger d)
    {
        var negative = n.Sign < 0;
        var a = BigInteger.Abs(n);
        var bitDiff = a.GetBitLength() - d.GetBitLength();
        if (bitDiff > 1025)
            throw new MarketDataException("numeric_overflow", "Rational value exceeds finite IEEE-754 binary64 range.");
        if (bitDiff < -1076)
            return 0.0;

        var e = (int)bitDiff;
        var lhs = e < 0 ? a << (-e) : a;
        var rhs = e > 0 ? d << e : d;
        if (lhs < rhs) e--;
        else if (lhs >= (rhs << 1)) e++;

        if (e > 1023)
            throw new MarketDataException("numeric_overflow", "Rational value exceeds finite IEEE-754 binary64 range.");
        if (e < -1075)
            return 0.0;

        // Round a / d to 53 significant bits (or fewer for subnormals down to 2^-1074), round-to-nearest-even.
        var isNormal = e >= -1022;
        var shift = isNormal ? 52 - e : 1074;
        var numShifted = shift >= 0 ? a << shift : a;
        var denShifted = shift < 0 ? d << (-shift) : d;
        var q = IntegerRounding.RoundQuotient(numShifted, denShifted, MidpointRounding.ToEven);

        if (q.IsZero) return 0.0;
        if (isNormal && q == (BigInteger.One << 53))
        {
            q >>= 1;
            e++;
            if (e > 1023)
                throw new MarketDataException("numeric_overflow", "Rational value overflows finite IEEE-754 binary64 range on rounding.");
        }

        var scaleExp = isNormal ? e - 52 : -1074;
        var mag = ScaleByPow2((double)(ulong)q, scaleExp);
        RequireFinite(mag, "SignedRatio boundary conversion");
        return negative && mag != 0.0 ? -mag : mag;
    }

    // Deterministic parallel loop: respects CancellationToken before/during/after work and
    // records per-index exceptions so multi-fault runs deterministically rethrow the lowest-index
    // failure (matching sequential maxDegreeOfParallelism == 1), without AggregateException wrapping.
    internal static void RunParallelDeterministic(int count, int maxDegreeOfParallelism, CancellationToken cancellation, Action<int> body)
    {
        cancellation.ThrowIfCancellationRequested();
        if (count <= 0) return;
        if (maxDegreeOfParallelism == 1 || count == 1)
        {
            for (var i = 0; i < count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                body(i);
            }
            return;
        }

        var failures = new Exception?[count];
        var firstFailedIndex = int.MaxValue;
        try
        {
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism, CancellationToken = cancellation }, i =>
            {
                if (i >= Volatile.Read(ref firstFailedIndex)) return;
                try
                {
                    body(i);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failures[i] = ex;
                    int observed;
                    while (i < (observed = Volatile.Read(ref firstFailedIndex)))
                        Interlocked.CompareExchange(ref firstFailedIndex, i, observed);
                }
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }

        cancellation.ThrowIfCancellationRequested();
        var minIndex = Volatile.Read(ref firstFailedIndex);
        if (minIndex < count && failures[minIndex] is { } first)
            ExceptionDispatchInfo.Capture(first).Throw();
    }

    // Deterministic parallel loop with per-worker thread-local scratch initialized once per worker thread,
    // avoiding per-iteration heap/pool allocations while preserving lowest-index exception determinism.
    internal static void RunParallelDeterministic<TLocal>(
        int count,
        int maxDegreeOfParallelism,
        CancellationToken cancellation,
        Func<TLocal> localInit,
        Action<int, TLocal> body,
        Action<TLocal>? localFinally = null)
    {
        cancellation.ThrowIfCancellationRequested();
        if (count <= 0) return;
        if (maxDegreeOfParallelism == 1 || count == 1)
        {
            var local = localInit();
            try
            {
                for (var i = 0; i < count; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    body(i, local);
                }
            }
            finally
            {
                localFinally?.Invoke(local);
            }
            return;
        }

        var failures = new Exception?[count];
        var firstFailedIndex = int.MaxValue;
        try
        {
            Parallel.For(
                0,
                count,
                new ParallelOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism, CancellationToken = cancellation },
                localInit,
                (i, _, local) =>
                {
                    if (i >= Volatile.Read(ref firstFailedIndex)) return local;
                    try
                    {
                        body(i, local);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failures[i] = ex;
                        int observed;
                        while (i < (observed = Volatile.Read(ref firstFailedIndex)))
                            Interlocked.CompareExchange(ref firstFailedIndex, i, observed);
                    }
                    return local;
                },
                local => localFinally?.Invoke(local));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }

        cancellation.ThrowIfCancellationRequested();
        var minIndex = Volatile.Read(ref firstFailedIndex);
        if (minIndex < count && failures[minIndex] is { } first)
            ExceptionDispatchInfo.Capture(first).Throw();
    }

    // Fixed canonical binary tree reduction (canonical_pairwise_tree_v1).
    // Splits [0, n) at the largest power of 2 strictly less than n, evaluated iteratively
    // with an O(log n) binary counter stack (zero heap allocation, zero recursion).
    public static double CanonicalSum(ReadOnlySpan<double> values)
    {
        if (values.IsEmpty) return 0.0;
        if (values.Length == 1) return RequireFinite(values[0], "CanonicalSum input");

        Span<double> stack = stackalloc double[64];
        ulong count = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var acc = RequireFinite(values[i], "CanonicalSum input");
            var c = count;
            var bit = 0;
            while ((c & 1UL) != 0)
            {
                acc = stack[bit] + acc;
                c >>= 1;
                bit++;
            }
            stack[bit] = acc;
            count++;
        }

        var lowBit = BitOperations.TrailingZeroCount(count);
        var total = stack[lowBit];
        var remaining = count & ~(1UL << lowBit);
        while (remaining != 0)
        {
            var bit = BitOperations.TrailingZeroCount(remaining);
            total = stack[bit] + total;
            remaining &= remaining - 1;
        }
        return RequireFinite(total, "CanonicalSum result");
    }

    public static double CanonicalSumParallel(double[] values, int maxDegreeOfParallelism, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        return CanonicalSumParallel(values.AsMemory(), maxDegreeOfParallelism, cancellation);
    }

    // Parallel canonical pairwise tree reduction over fixed power-of-2 blocks.
    // Guaranteed bit-for-bit identical to CanonicalSum for every maxDegreeOfParallelism >= 1,
    // with deterministic lowest-block exception reporting and cancellation support.
    public static double CanonicalSumParallel(ReadOnlyMemory<double> values, int maxDegreeOfParallelism, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (maxDegreeOfParallelism < 1)
            throw new MarketDataException("risk_policy", "Parallelism degree must be at least 1.");
        var length = values.Length;
        if (maxDegreeOfParallelism == 1 || length <= ParallelBlockSize)
            return CanonicalSum(values.Span);

        var blockCount = (length + ParallelBlockSize - 1) / ParallelBlockSize;
        var blockSums = new double[blockCount];
        RunParallelDeterministic(blockCount, maxDegreeOfParallelism, cancellation, b =>
        {
            var start = b * ParallelBlockSize;
            var count = Math.Min(ParallelBlockSize, length - start);
            blockSums[b] = CanonicalSum(values.Span.Slice(start, count));
        });
        return CanonicalSum(blockSums);
    }

    // Central finite-difference calculation with explicit overflow-free cancellation diagnostics.
    // When inputsChanged is true (caller verified at least one input in this book's dependency closure
    // moved), an unchanged non-zero book (upVal == baseVal == downVal) is explicitly flagged as
    // total cancellation (>= 16 digits lost) rather than silently reported as zero noise.
    public static FiniteDifferenceDiagnostic FiniteDifferenceCheck(
        double baseVal,
        double upVal,
        double downVal,
        double bumpSize,
        bool inputsChanged = false)
    {
        RequireFinite(baseVal, "baseVal");
        RequireFinite(upVal, "upVal");
        RequireFinite(downVal, "downVal");
        RequireFinite(bumpSize, "bumpSize");
        if (bumpSize <= 0.0)
            throw new MarketDataException("numeric_division", "A finite-difference bump size must be strictly positive.");

        var upPnl = RequireFinite(upVal - baseVal, "upPnl");
        var downPnl = RequireFinite(downVal - baseVal, "downPnl");
        var firstDiff = RequireFinite(upVal - downVal, "firstDiff");
        var secondDiff = RequireFinite(upPnl + downPnl, "secondDiff");
        var delta = RequireFinite(firstDiff / (2.0 * bumpSize), "delta");
        var gamma = RequireFinite(secondDiff / (bumpSize * bumpSize), "gamma");

        var magnitude = Math.Max(Math.Abs(baseVal), Math.Max(Math.Abs(upVal), Math.Abs(downVal)));
        var absFirst = Math.Abs(firstDiff);
        var absSecond = Math.Abs(secondDiff);

        var totalCancellation = inputsChanged && magnitude > 0.0 && upVal == baseVal && downVal == baseVal;

        // Compute log10(magnitude / absDiff) via (Log(magnitude) - Log(absDiff)) / ln(10)
        // so extreme ratios (e.g., 1e300 / 2e-300) never overflow binary64.
        var deltaDigitsLost = totalCancellation
            ? 16.0
            : magnitude > 0.0 && absFirst > 0.0
                ? Math.Max(0.0, (Log(magnitude) - Log(absFirst)) * InvLn10)
                : 0.0;
        var gammaDigitsLost = totalCancellation
            ? 16.0
            : magnitude > 0.0 && absSecond > 0.0
                ? Math.Max(0.0, (Log(magnitude) - Log(absSecond)) * InvLn10)
                : 0.0;

        var symmetricMove = absFirst == 0.0 && (upVal != baseVal || downVal != baseVal);
        var relativeStepDigitsLost = symmetricMove ? gammaDigitsLost : deltaDigitsLost;
        var warning = totalCancellation || relativeStepDigitsLost > CancellationWarningDigitsThreshold;
        string? reason = totalCancellation
            ? "Finite-difference bump produced no measurable binary64 change on an affected non-zero book (total cancellation >= 16 digits or exact hedge offset); increase bump size or verify against exact rational repricing."
            : warning
                ? $"Finite-difference bump lost {relativeStepDigitsLost:F2} decimal digits of binary64 precision (threshold {CancellationWarningDigitsThreshold:F1}); increase bump size or verify against exact rational repricing."
                : null;

        return new(baseVal, upVal, downVal, upPnl, downPnl, bumpSize, delta, gamma,
            deltaDigitsLost, gammaDigitsLost, relativeStepDigitsLost, warning, reason);
    }

    // Pure IEEE-754 binary64 exp(x) without libm calls: Cody-Waite range reduction +
    // degree-13 Taylor polynomial on |r| <= ln(2)/2. Max error <= 1 ULP (< 2.3e-16 relative).
    public static double Exp(double x)
    {
        RequireFinite(x, "Exp argument");
        if (x == 0.0) return 1.0;
        if (x > 709.78271289338397)
            throw new MarketDataException("numeric_overflow", $"Exp({x:R}) overflows finite IEEE-754 binary64 range.");
        if (x < -745.1332191019412)
            return 0.0;

        var k = (int)Math.Floor(x * InvLn2 + 0.5);
        var r = (x - k * Ln2Hi) - k * Ln2Lo;
        var poly = 1.0 + r * (1.0 + r * (0.5 + r * (1.0 / 6.0 + r * (1.0 / 24.0 + r * (1.0 / 120.0
            + r * (1.0 / 720.0 + r * (1.0 / 5040.0 + r * (1.0 / 40320.0 + r * (1.0 / 362880.0
            + r * (1.0 / 3628800.0 + r * (1.0 / 39916800.0 + r * (1.0 / 479001600.0
            + r * (1.0 / 6227020800.0)))))))))))));
        var result = ScaleByPow2(poly, k);
        return RequireFinite(result, "Exp result");
    }

    // Pure IEEE-754 binary64 ln(x) without libm calls: bit exponent extraction +
    // 2*atanh((m-1)/(m+1)) on m in [sqrt(2)/2, sqrt(2)]. Max error <= 1 ULP (< 2.3e-16 relative).
    public static double Log(double x)
    {
        RequireFinite(x, "Log argument");
        if (x <= 0.0)
            throw new MarketDataException("numeric_domain", "Logarithm requires a strictly positive finite argument.");
        if (x == 1.0) return 0.0;

        var kOffset = 0;
        if (x < 2.2250738585072014e-308)
        {
            x *= 4503599627370496.0; // 2^52
            kOffset = -52;
        }
        var bits = BitConverter.DoubleToInt64Bits(x);
        var k = (int)((bits >> 52) & 0x7FFL) - 1023 + kOffset;
        var m = BitConverter.Int64BitsToDouble((bits & 0x000F_FFFF_FFFF_FFFFL) | 0x3FF0_0000_0000_0000L);
        if (m > Sqrt2)
        {
            m *= 0.5;
            k++;
        }

        var f = m - 1.0;
        var s = f / (2.0 + f);
        var z = s * s;
        var poly = z * (1.0 / 3.0 + z * (1.0 / 5.0 + z * (1.0 / 7.0 + z * (1.0 / 9.0 + z * (1.0 / 11.0
            + z * (1.0 / 13.0 + z * (1.0 / 15.0 + z * (1.0 / 17.0 + z * (1.0 / 19.0)))))))));
        var lnM = f - s * (f - 2.0 * poly);
        return (k * Ln2Lo + lnM) + k * Ln2Hi;
    }

    // Standard normal density phi(x) = exp(-x^2/2) / sqrt(2*pi) with exact 4-bit exponent split.
    public static double NormalPdf(double x)
    {
        RequireFinite(x, "NormalPdf argument");
        var ax = Math.Abs(x);
        if (ax >= 40.0) return 0.0;
        return InvSqrt2Pi * SplitExpNegHalfSquare(ax);
    }

    // Standard normal CDF Phi(x) in pure IEEE-754 arithmetic (zero libm/erfc calls).
    // Piecewise clean-room Chebyshev expansions on [0, 1], [1, 2], [2, 4], [4, 8] with exact
    // power-of-2 affine maps plus Laplace continued fraction for x > 8.
    // Verified max absolute error < 5e-16 across all real x, bit-adjacent monotone across every boundary.
    public static double NormalCdf(double x)
    {
        RequireFinite(x, "NormalCdf argument");
        if (x == 0.0) return 0.5;
        var neg = x < 0.0;
        var ax = neg ? -x : x;

        if (ax <= 1.0)
        {
            var halfDiff = ax * EvalChebyshev(2.0 * (ax * ax) - 1.0, CentralCheb0To1);
            return neg ? 0.5 - halfDiff : 0.5 + halfDiff;
        }

        if (ax >= 38.5) return neg ? 0.0 : 1.0;
        if (!neg && ax >= 8.5) return 1.0;

        double mills;
        if (ax <= 2.0)
            mills = EvalChebyshev(2.0 * ax - 3.0, MillsCheb1To2) / ax;
        else if (ax <= 4.0)
            mills = EvalChebyshev(ax - 3.0, MillsCheb2To4) / ax;
        else if (ax <= 8.0)
            mills = EvalChebyshev(0.5 * ax - 3.0, MillsCheb4To8) / ax;
        else
            mills = 1.0 / (ax + LaplaceContinuedFractionTail(ax));

        var tail = InvSqrt2Pi * SplitExpNegHalfSquare(ax) * mills;
        return neg ? tail : 1.0 - tail;
    }

    // Pure IEEE-754 bit-identical combined Phi(x) and phi(x) for |x| <= 8.0, avoiding
    // duplicate SplitExpNegHalfSquare evaluation on 1 < |x| <= 8 while executing identical
    // IEEE-754 rounding operations in the exact same order as NormalCdf(x) and NormalPdf(x).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void NormalCdfAndPdfCentral(double x, out double cdf, out double pdf)
    {
        if (x == 0.0)
        {
            cdf = 0.5;
            pdf = InvSqrt2Pi;
            return;
        }
        var neg = x < 0.0;
        var ax = neg ? -x : x;
        pdf = InvSqrt2Pi * SplitExpNegHalfSquare(ax);
        if (ax <= 1.0)
        {
            var halfDiff = ax * EvalChebyshev(2.0 * (ax * ax) - 1.0, CentralCheb0To1);
            cdf = neg ? 0.5 - halfDiff : 0.5 + halfDiff;
            return;
        }
        double mills;
        if (ax <= 2.0)
            mills = EvalChebyshev(2.0 * ax - 3.0, MillsCheb1To2) / ax;
        else if (ax <= 4.0)
            mills = EvalChebyshev(ax - 3.0, MillsCheb2To4) / ax;
        else
            mills = EvalChebyshev(0.5 * ax - 3.0, MillsCheb4To8) / ax;
        var tail = pdf * mills;
        cdf = neg ? tail : 1.0 - tail;
    }

    // Bachelier normal European call/put option price on a signed forward/spread S (supports
    // negative, zero, and positive FTR spreads) with exact zero-dispersion intrinsic limit
    // and cancellation-free deep-OTM tail evaluation.
    public static double BachelierOptionPrice(
        OptionRight right,
        double forward,
        double strike,
        double normalVolatility,
        double years,
        double discount)
    {
        if (!Enum.IsDefined(right))
            throw new MarketDataException("option_inputs", "Supply an explicit Call or Put option right.");
        RequireFinite(forward, "forward");
        RequireFinite(strike, "strike");
        RequireFinite(normalVolatility, "normalVolatility");
        RequireFinite(years, "years");
        RequireFinite(discount, "discount");
        if (normalVolatility < 0.0 || years < 0.0 || discount <= 0.0)
            throw new MarketDataException("option_inputs", "Bachelier pricing requires nonnegative normal volatility and time to expiry, and a positive discount factor.");

        var stdDev = RequireFinite(normalVolatility * Math.Sqrt(years), "Bachelier stdDev");
        return BachelierOptionPricePrecomputed(right, forward, strike, stdDev, discount);
    }

    // Internal bit-identical Bachelier kernel with full explicit parameter validation matching
    // public BachelierOptionPrice (right, finite inputs, stdDev >= 0, discount > 0) when
    // stdDev = normalVolatility * Math.Sqrt(years) is precomputed across Monte Carlo paths.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double BachelierOptionPricePrecomputed(
        OptionRight right,
        double forward,
        double strike,
        double stdDev,
        double discount)
    {
        if (!Enum.IsDefined(right))
            throw new MarketDataException("option_inputs", "Supply an explicit Call or Put option right.");
        RequireFinite(forward, "forward");
        RequireFinite(strike, "strike");
        RequireFinite(stdDev, "Bachelier stdDev");
        RequireFinite(discount, "discount");
        if (stdDev < 0.0 || discount <= 0.0)
            throw new MarketDataException("option_inputs", "Bachelier pricing requires nonnegative normal volatility and time to expiry, and a positive discount factor.");

        var signedMoneyness = RequireFinite(right == OptionRight.Call ? forward - strike : strike - forward, "Bachelier signedMoneyness");
        var floor = RequireFinite(discount * Math.Max(signedMoneyness, 0.0), "Bachelier intrinsic floor");
        if (stdDev == 0.0) return floor;

        var d = signedMoneyness / stdDev;
        if (!double.IsFinite(d))
            return signedMoneyness > 0.0 ? floor : 0.0;

        double undiscounted;
        if (d < -8.0)
        {
            // Deep OTM: d*Phi(d) + phi(d) = phi(a) * v / (a + v), strictly positive, zero cancellation.
            var a = -d;
            if (a >= 38.5) return 0.0;
            var v = LaplaceContinuedFractionTail(a);
            undiscounted = stdDev * NormalPdf(a) * (v / (a + v));
        }
        else if (d > 8.0)
        {
            // Deep ITM via put-call parity: signedMoneyness + OTM twin >= signedMoneyness.
            if (d >= 38.5) return floor;
            var v = LaplaceContinuedFractionTail(d);
            undiscounted = signedMoneyness + stdDev * NormalPdf(d) * (v / (d + v));
        }
        else
        {
            NormalCdfAndPdfCentral(d, out var cdf, out var pdf);
            undiscounted = signedMoneyness * cdf + stdDev * pdf;
        }

        var price = Math.Max(discount * undiscounted, floor);
        return RequireFinite(price, "Bachelier option price");
    }

    // Black-76 European call/put price per quote unit in deterministic_binary64_v1.
    public static double Black76Price(
        OptionRight right,
        double futures,
        double strike,
        double volatility,
        double years,
        double discount)
    {
        if (!Enum.IsDefined(right))
            throw new MarketDataException("option_inputs", "Supply an explicit Call or Put option right.");
        RequireFinite(futures, "futures");
        RequireFinite(strike, "strike");
        RequireFinite(volatility, "volatility");
        RequireFinite(years, "years");
        RequireFinite(discount, "discount");
        if (futures <= 0.0 || strike <= 0.0 || volatility < 0.0 || years < 0.0 || discount <= 0.0)
            throw new MarketDataException("option_inputs", "Black-76 pricing requires positive futures, strike and discount, and nonnegative volatility and time.");

        var floor = RequireFinite(discount * (right == OptionRight.Call ? Math.Max(futures - strike, 0.0) : Math.Max(strike - futures, 0.0)), "Black-76 intrinsic floor");
        var width = RequireFinite(volatility * Math.Sqrt(years), "Black-76 width");
        if (width == 0.0) return floor;

        var moneyness = LogRatio(futures, strike);
        var satBound = (38.5 + 0.5 * width) * width;
        if (!double.IsFinite(satBound) || Math.Abs(moneyness) >= satBound)
            return floor;

        var d1 = moneyness / width + 0.5 * width;
        var d2 = d1 - width;
        var undiscounted = right == OptionRight.Call
            ? futures * NormalCdf(d1) - strike * NormalCdf(d2)
            : strike * NormalCdf(-d2) - futures * NormalCdf(-d1);
        var price = Math.Max(discount * undiscounted, floor);
        return RequireFinite(price, "Black-76 option price");
    }

    // Kirk spread call price on (long - short - strike) in deterministic_binary64_v1,
    // matching KirkSpreadCall's validation contract and non-negative variance factorization.
    public static double KirkSpreadCallPrice(double longPrice, double shortPrice, double strike, double longVolatility,
        double shortVolatility, double correlation, double years, double discount) =>
        KirkSpreadCallPrice(longPrice, shortPrice, strike, longVolatility, shortVolatility, correlation, years, discount,
            allowNonPositiveLong: false);

    public static double KirkSpreadCallPrice(
        double longPrice,
        double shortPrice,
        double strike,
        double longVolatility,
        double shortVolatility,
        double correlation,
        double years,
        double discount,
        bool allowNonPositiveLong)
    {
        RequireFinite(longPrice, "longPrice");
        RequireFinite(shortPrice, "shortPrice");
        RequireFinite(strike, "strike");
        RequireFinite(longVolatility, "longVolatility");
        RequireFinite(shortVolatility, "shortVolatility");
        RequireFinite(correlation, "correlation");
        RequireFinite(years, "years");
        RequireFinite(discount, "discount");
        var floor = RequireFinite(shortPrice + strike, "Kirk short plus strike");
        if (shortPrice <= 0.0 || floor <= 0.0 || longVolatility < 0.0 || shortVolatility < 0.0 ||
            correlation < -1.0 || correlation > 1.0 || years < 0.0 || (!allowNonPositiveLong && years == 0.0) || discount <= 0.0)
            throw new MarketDataException("spread_option_inputs",
                "A spread call needs a positive short price, a positive short price plus strike, nonnegative " +
                "volatilities, a correlation from -1 to 1, a valid time to expiry and a positive discount factor.");

        var powerIntrinsic = allowNonPositiveLong && (years == 0.0 || (longVolatility == 0.0 && shortVolatility == 0.0));
        if (longPrice <= 0.0 && !powerIntrinsic)
            throw new MarketDataException("spread_option_inputs", "A lognormal spread call requires a positive long price.");
        var intrinsicFloor = RequireFinite(discount * Math.Max(longPrice - floor, 0.0), "Kirk intrinsic floor");
        if (powerIntrinsic) return intrinsicFloor;
        var rawShare = shortVolatility * shortPrice / floor;
        if (!double.IsFinite(rawShare))
            rawShare = shortVolatility * (shortPrice / floor);
        var shortShare = RequireFinite(rawShare, "Kirk shortShare");
        var offset = RequireFinite(longVolatility - correlation * shortShare, "Kirk offset");
        var variance = RequireFinite(offset * offset + shortShare * shortShare * (1.0 - correlation * correlation), "Kirk variance");
        var deviation = RequireFinite(Math.Sqrt(Math.Max(0.0, variance) * years), "Kirk deviation");
        if (deviation == 0.0) return intrinsicFloor;

        var moneyness = LogRatio(longPrice, floor);
        var satBound = (38.5 + 0.5 * deviation) * deviation;
        if (!double.IsFinite(satBound) || Math.Abs(moneyness) >= satBound)
            return intrinsicFloor;

        var d1 = moneyness / deviation + 0.5 * deviation;
        var undiscounted = longPrice * NormalCdf(d1) - floor * NormalCdf(d1 - deviation);
        var price = Math.Max(discount * undiscounted, intrinsicFloor);
        return RequireFinite(price, "Kirk spread call price");
    }

    // Overflow/underflow-safe ln(a / b) for positive finite a, b: evaluates Log(a / b) on the
    // normal path and falls back to Log(a) - Log(b) when a / b underflows to 0 or overflows to +Inf.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double LogRatio(double a, double b)
    {
        var ratio = a / b;
        if (ratio > 0.0 && double.IsFinite(ratio))
            return Log(ratio);
        return RequireFinite(Log(a) - Log(b), "log ratio");
    }

    // Computes exp(-ax^2 / 2) with exact 4-bit splitting of ax so y^2/2 is exact in binary64,
    // eliminating argument-squaring error in the Gaussian tail.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double SplitExpNegHalfSquare(double ax)
    {
        var y = Math.Floor(ax * 16.0) * 0.0625;
        return Exp(-0.5 * y * y) * Exp(-0.5 * (ax - y) * (ax + y));
    }

    // Evaluates v = 1 / (a + 2 / (a + 3 / (a + ...))) so Mills ratio R(a) = 1 / (a + v).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double LaplaceContinuedFractionTail(double a)
    {
        var v = 0.0;
        for (var k = 20; k >= 1; k--)
            v = k / (a + v);
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double EvalChebyshev(double t, double[] coeffs)
    {
        double b1 = 0.0, b2 = 0.0;
        for (var k = coeffs.Length - 1; k >= 1; k--)
        {
            var b0 = 2.0 * t * b1 - b2 + coeffs[k];
            b2 = b1;
            b1 = b0;
        }
        return t * b1 - b2 + coeffs[0];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double ScaleByPow2(double value, int exp)
    {
        if (exp >= -1022 && exp <= 1023)
            return value * BitConverter.Int64BitsToDouble((long)(exp + 1023) << 52);
        if (exp < -1022)
        {
            var s1 = BitConverter.Int64BitsToDouble((long)(-512 + 1023) << 52);
            var s2 = BitConverter.Int64BitsToDouble((long)(exp + 512 + 1023) << 52);
            return (value * s1) * s2;
        }
        var p1 = BitConverter.Int64BitsToDouble((long)(512 + 1023) << 52);
        var p2 = BitConverter.Int64BitsToDouble((long)(exp - 512 + 1023) << 52);
        return (value * p1) * p2;
    }

    // -------------------------------------------------------------------------
    // Pure IEEE-754 4-lane AVX2 SIMD kernels for Bachelier and Kirk spread
    // options (zero libm calls, no implicit FMA contraction, 100% bit-for-bit
    // identical to scalar BachelierOptionPrice and KirkSpreadCallPrice).
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AllFinite4(Vector256<double> v) =>
        Avx.MoveMask(Vector256.Equals(v - v, Vector256<double>.Zero)) == 0xF;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> EvalChebyshev4(Vector256<double> t, double[] coeffs)
    {
        var twoT = Vector256.Create(2.0) * t;
        var b1 = Vector256<double>.Zero;
        var b2 = Vector256<double>.Zero;
        ref var cRef = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(coeffs);
        for (var k = coeffs.Length - 1; k >= 1; k--)
        {
            var b0 = twoT * b1 - b2 + Vector256.Create(Unsafe.Add(ref cRef, k));
            b2 = b1;
            b1 = b0;
        }
        return t * b1 - b2 + Vector256.Create(cRef);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EvalChebyshev8(
        Vector256<double> t0,
        Vector256<double> t1,
        double[] coeffs,
        out Vector256<double> r0,
        out Vector256<double> r1)
    {
        var two = Vector256.Create(2.0);
        var twoT0 = two * t0;
        var twoT1 = two * t1;
        var b1_0 = Vector256<double>.Zero;
        var b2_0 = Vector256<double>.Zero;
        var b1_1 = Vector256<double>.Zero;
        var b2_1 = Vector256<double>.Zero;
        ref var cRef = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(coeffs);
        for (var k = coeffs.Length - 1; k >= 1; k--)
        {
            var ck = Vector256.Create(Unsafe.Add(ref cRef, k));
            var b0_0 = twoT0 * b1_0 - b2_0 + ck;
            var b0_1 = twoT1 * b1_1 - b2_1 + ck;
            b2_0 = b1_0;
            b1_0 = b0_0;
            b2_1 = b1_1;
            b1_1 = b0_1;
        }
        var c0 = Vector256.Create(cRef);
        r0 = t0 * b1_0 - b2_0 + c0;
        r1 = t1 * b1_1 - b2_1 + c0;
    }

    // Dual-chain interleaved Exp4Bounded: executes 2 independent degree-13 Horner chains in lockstep
    // to saturate dual AVX2 FP execution ports while preserving exact bit-for-bit scalar Exp(x) rounding.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Exp4BoundedPair(
        Vector256<double> x0,
        Vector256<double> x1,
        out Vector256<double> e0,
        out Vector256<double> e1)
    {
        var invLn2 = Vector256.Create(InvLn2);
        var half = Vector256.Create(0.5);
        var ln2Hi = Vector256.Create(Ln2Hi);
        var ln2Lo = Vector256.Create(Ln2Lo);
        var kf0 = Vector256.Floor(x0 * invLn2 + half);
        var kf1 = Vector256.Floor(x1 * invLn2 + half);
        var r0 = (x0 - kf0 * ln2Hi) - kf0 * ln2Lo;
        var r1 = (x1 - kf1 * ln2Hi) - kf1 * ln2Lo;

        var p0 = Vector256.Create(1.0 / 6227020800.0);
        var p1 = p0;
        var c = Vector256.Create(1.0 / 479001600.0); p0 = c + r0 * p0; p1 = c + r1 * p1;
        c = Vector256.Create(1.0 / 39916800.0); p0 = c + r0 * p0; p1 = c + r1 * p1;
        c = Vector256.Create(1.0 / 3628800.0); p0 = c + r0 * p0; p1 = c + r1 * p1;
        c = Vector256.Create(1.0 / 362880.0); p0 = c + r0 * p0; p1 = c + r1 * p1;
        c = Vector256.Create(1.0 / 40320.0); p0 = c + r0 * p0; p1 = c + r1 * p1;
        c = Vector256.Create(1.0 / 5040.0); p0 = c + r0 * p0; p1 = c + r1 * p1;
        c = Vector256.Create(1.0 / 720.0); p0 = c + r0 * p0; p1 = c + r1 * p1;
        c = Vector256.Create(1.0 / 120.0); p0 = c + r0 * p0; p1 = c + r1 * p1;
        c = Vector256.Create(1.0 / 24.0); p0 = c + r0 * p0; p1 = c + r1 * p1;
        c = Vector256.Create(1.0 / 6.0); p0 = c + r0 * p0; p1 = c + r1 * p1;
        p0 = half + r0 * p0; p1 = half + r1 * p1;
        var one = Vector256.Create(1.0);
        p0 = one + r0 * p0; p1 = one + r1 * p1;
        p0 = one + r0 * p0; p1 = one + r1 * p1;

        var bias = Vector256.Create(1023L);
        var expBits0 = Avx2.ShiftLeftLogical(Avx2.ConvertToVector256Int64(Avx.ConvertToVector128Int32WithTruncation(kf0)) + bias, 52);
        var expBits1 = Avx2.ShiftLeftLogical(Avx2.ConvertToVector256Int64(Avx.ConvertToVector128Int32WithTruncation(kf1)) + bias, 52);
        e0 = p0 * expBits0.AsDouble();
        e1 = p1 * expBits1.AsDouble();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> SplitExpNegHalfSquare4(Vector256<double> ax)
    {
        var y = Vector256.Floor(ax * Vector256.Create(16.0)) * Vector256.Create(0.0625);
        var half = Vector256.Create(-0.5);
        Exp4BoundedPair(half * y * y, half * (ax - y) * (ax + y), out var e0, out var e1);
        return e0 * e1;
    }

    // Bit-identical to scalar Log(x) for all 4 positive normal finite binary64 lanes (x >= 2.2250738585072014e-308).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> Log4Normal(Vector256<double> x)
    {
        var bits = x.AsInt64();
        var rawExp = Avx2.ShiftRightLogical(bits, 52) & Vector256.Create(0x7FFL);
        var kf = (rawExp | Vector256.Create(0x4330_0000_0000_0000L)).AsDouble() - Vector256.Create(4503599627371519.0);
        var m = ((bits & Vector256.Create(0x000F_FFFF_FFFF_FFFFL)) | Vector256.Create(0x3FF0_0000_0000_0000L)).AsDouble();
        var gt = Vector256.GreaterThan(m, Vector256.Create(Sqrt2));
        m = Vector256.ConditionalSelect(gt, m * Vector256.Create(0.5), m);
        kf = Vector256.ConditionalSelect(gt, kf + Vector256.Create(1.0), kf);

        var f = m - Vector256.Create(1.0);
        var s = f / (Vector256.Create(2.0) + f);
        var z = s * s;
        var poly = z * (Vector256.Create(1.0 / 3.0) + z * (Vector256.Create(1.0 / 5.0) + z * (Vector256.Create(1.0 / 7.0)
            + z * (Vector256.Create(1.0 / 9.0) + z * (Vector256.Create(1.0 / 11.0) + z * (Vector256.Create(1.0 / 13.0)
            + z * (Vector256.Create(1.0 / 15.0) + z * (Vector256.Create(1.0 / 17.0) + z * Vector256.Create(1.0 / 19.0)))))))));
        var lnM = f - s * (f - Vector256.Create(2.0) * poly);
        return (kf * Vector256.Create(Ln2Lo) + lnM) + kf * Vector256.Create(Ln2Hi);
    }

    // Dual-chain interleaved Log4Normal over 8 positive normal lanes (bit-identical to scalar Log).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Log8Normal(
        Vector256<double> x0,
        Vector256<double> x1,
        out Vector256<double> y0,
        out Vector256<double> y1)
    {
        var maskExp = Vector256.Create(0x7FFL);
        var magicOr = Vector256.Create(0x4330_0000_0000_0000L);
        var magicSub = Vector256.Create(4503599627371519.0);
        var mantMask = Vector256.Create(0x000F_FFFF_FFFF_FFFFL);
        var oneBits = Vector256.Create(0x3FF0_0000_0000_0000L);
        var sqrt2 = Vector256.Create(Sqrt2);
        var half = Vector256.Create(0.5);
        var one = Vector256.Create(1.0);
        var two = Vector256.Create(2.0);

        var bits0 = x0.AsInt64();
        var bits1 = x1.AsInt64();
        var kf0 = ((Avx2.ShiftRightLogical(bits0, 52) & maskExp) | magicOr).AsDouble() - magicSub;
        var kf1 = ((Avx2.ShiftRightLogical(bits1, 52) & maskExp) | magicOr).AsDouble() - magicSub;
        var m0 = ((bits0 & mantMask) | oneBits).AsDouble();
        var m1 = ((bits1 & mantMask) | oneBits).AsDouble();
        var gt0 = Vector256.GreaterThan(m0, sqrt2);
        var gt1 = Vector256.GreaterThan(m1, sqrt2);
        m0 = Vector256.ConditionalSelect(gt0, m0 * half, m0);
        m1 = Vector256.ConditionalSelect(gt1, m1 * half, m1);
        kf0 = Vector256.ConditionalSelect(gt0, kf0 + one, kf0);
        kf1 = Vector256.ConditionalSelect(gt1, kf1 + one, kf1);

        var f0 = m0 - one;
        var f1 = m1 - one;
        var s0 = f0 / (two + f0);
        var s1 = f1 / (two + f1);
        var z0 = s0 * s0;
        var z1 = s1 * s1;

        var p0 = Vector256.Create(1.0 / 19.0);
        var p1 = p0;
        var c = Vector256.Create(1.0 / 17.0); p0 = c + z0 * p0; p1 = c + z1 * p1;
        c = Vector256.Create(1.0 / 15.0); p0 = c + z0 * p0; p1 = c + z1 * p1;
        c = Vector256.Create(1.0 / 13.0); p0 = c + z0 * p0; p1 = c + z1 * p1;
        c = Vector256.Create(1.0 / 11.0); p0 = c + z0 * p0; p1 = c + z1 * p1;
        c = Vector256.Create(1.0 / 9.0); p0 = c + z0 * p0; p1 = c + z1 * p1;
        c = Vector256.Create(1.0 / 7.0); p0 = c + z0 * p0; p1 = c + z1 * p1;
        c = Vector256.Create(1.0 / 5.0); p0 = c + z0 * p0; p1 = c + z1 * p1;
        c = Vector256.Create(1.0 / 3.0); p0 = z0 * (c + z0 * p0); p1 = z1 * (c + z1 * p1);

        var lnM0 = f0 - s0 * (f0 - two * p0);
        var lnM1 = f1 - s1 * (f1 - two * p1);
        var ln2Lo = Vector256.Create(Ln2Lo);
        var ln2Hi = Vector256.Create(Ln2Hi);
        y0 = (kf0 * ln2Lo + lnM0) + kf0 * ln2Hi;
        y1 = (kf1 * ln2Lo + lnM1) + kf1 * ln2Hi;
    }

    // Bit-identical to scalar NormalCdf(x) and NormalPdf(x) when all 4 lanes satisfy |x| <= 8.0.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void NormalCdfAndPdfCentral4(Vector256<double> x, out Vector256<double> cdf, out Vector256<double> pdf)
    {
        var neg = Vector256.LessThan(x, Vector256<double>.Zero);
        var ax = Vector256.Abs(x);
        pdf = Vector256.Create(InvSqrt2Pi) * SplitExpNegHalfSquare4(ax);

        var le1 = Vector256.LessThanOrEqual(ax, Vector256.Create(1.0));
        var m01 = Avx.MoveMask(le1);

        var cdf01 = Vector256<double>.Zero;
        if (m01 != 0)
        {
            var halfDiff = ax * EvalChebyshev4(Vector256.Create(2.0) * (ax * ax) - Vector256.Create(1.0), CentralCheb0To1);
            var half = Vector256.Create(0.5);
            cdf01 = Vector256.ConditionalSelect(neg, half - halfDiff, half + halfDiff);
            if (m01 == 0xF)
            {
                cdf = cdf01;
                return;
            }
        }

        var le2 = Vector256.LessThanOrEqual(ax, Vector256.Create(2.0));
        var le4 = Vector256.LessThanOrEqual(ax, Vector256.Create(4.0));
        var in12 = Vector256.AndNot(le2, le1);
        var in24 = Vector256.AndNot(le4, le2);
        var in48 = Vector256.AndNot(Vector256<double>.AllBitsSet, le4);

        var mills = Vector256<double>.Zero;
        if (Avx.MoveMask(in12) != 0)
            mills = Vector256.ConditionalSelect(in12, EvalChebyshev4(Vector256.Create(2.0) * ax - Vector256.Create(3.0), MillsCheb1To2) / ax, mills);
        if (Avx.MoveMask(in24) != 0)
            mills = Vector256.ConditionalSelect(in24, EvalChebyshev4(ax - Vector256.Create(3.0), MillsCheb2To4) / ax, mills);
        if (Avx.MoveMask(in48) != 0)
            mills = Vector256.ConditionalSelect(in48, EvalChebyshev4(Vector256.Create(0.5) * ax - Vector256.Create(3.0), MillsCheb4To8) / ax, mills);

        var tail = pdf * mills;
        var cdfTail = Vector256.ConditionalSelect(neg, tail, Vector256.Create(1.0) - tail);
        cdf = m01 != 0 ? Vector256.ConditionalSelect(le1, cdf01, cdfTail) : cdfTail;
    }

    // Dual-chain interleaved NormalCdf + NormalPdf across 8 lanes (all |x| <= 8.0), bit-identical to scalar.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void NormalCdfAndPdfCentral8(
        Vector256<double> x0,
        Vector256<double> x1,
        out Vector256<double> cdf0,
        out Vector256<double> cdf1,
        out Vector256<double> pdf0,
        out Vector256<double> pdf1)
    {
        var zero = Vector256<double>.Zero;
        var neg0 = Vector256.LessThan(x0, zero);
        var neg1 = Vector256.LessThan(x1, zero);
        var ax0 = Vector256.Abs(x0);
        var ax1 = Vector256.Abs(x1);
        var invS2P = Vector256.Create(InvSqrt2Pi);
        pdf0 = invS2P * SplitExpNegHalfSquare4(ax0);
        pdf1 = invS2P * SplitExpNegHalfSquare4(ax1);

        var one = Vector256.Create(1.0);
        var two = Vector256.Create(2.0);
        var half = Vector256.Create(0.5);
        var le1_0 = Vector256.LessThanOrEqual(ax0, one);
        var le1_1 = Vector256.LessThanOrEqual(ax1, one);
        var m01_0 = Avx.MoveMask(le1_0);
        var m01_1 = Avx.MoveMask(le1_1);

        var cdf01_0 = zero;
        var cdf01_1 = zero;
        if ((m01_0 | m01_1) != 0)
        {
            if (m01_0 != 0 && m01_1 != 0)
            {
                EvalChebyshev8(two * (ax0 * ax0) - one, two * (ax1 * ax1) - one, CentralCheb0To1, out var ch0, out var ch1);
                var hd0 = ax0 * ch0;
                var hd1 = ax1 * ch1;
                cdf01_0 = Vector256.ConditionalSelect(neg0, half - hd0, half + hd0);
                cdf01_1 = Vector256.ConditionalSelect(neg1, half - hd1, half + hd1);
                if (m01_0 == 0xF && m01_1 == 0xF)
                {
                    cdf0 = cdf01_0;
                    cdf1 = cdf01_1;
                    return;
                }
            }
            else if (m01_0 != 0)
            {
                var hd0 = ax0 * EvalChebyshev4(two * (ax0 * ax0) - one, CentralCheb0To1);
                cdf01_0 = Vector256.ConditionalSelect(neg0, half - hd0, half + hd0);
            }
            else
            {
                var hd1 = ax1 * EvalChebyshev4(two * (ax1 * ax1) - one, CentralCheb0To1);
                cdf01_1 = Vector256.ConditionalSelect(neg1, half - hd1, half + hd1);
            }
        }

        var three = Vector256.Create(3.0);
        var four = Vector256.Create(4.0);
        var le2_0 = Vector256.LessThanOrEqual(ax0, two);
        var le2_1 = Vector256.LessThanOrEqual(ax1, two);
        var le4_0 = Vector256.LessThanOrEqual(ax0, four);
        var le4_1 = Vector256.LessThanOrEqual(ax1, four);
        var in12_0 = Vector256.AndNot(le2_0, le1_0);
        var in12_1 = Vector256.AndNot(le2_1, le1_1);
        var in24_0 = Vector256.AndNot(le4_0, le2_0);
        var in24_1 = Vector256.AndNot(le4_1, le2_1);
        var in48_0 = Vector256.AndNot(Vector256<double>.AllBitsSet, le4_0);
        var in48_1 = Vector256.AndNot(Vector256<double>.AllBitsSet, le4_1);

        var mills0 = zero;
        var mills1 = zero;
        var m12_0 = Avx.MoveMask(in12_0);
        var m12_1 = Avx.MoveMask(in12_1);
        if ((m12_0 | m12_1) != 0)
        {
            if (m12_0 != 0 && m12_1 != 0)
            {
                EvalChebyshev8(two * ax0 - three, two * ax1 - three, MillsCheb1To2, out var c0, out var c1);
                mills0 = Vector256.ConditionalSelect(in12_0, c0 / ax0, mills0);
                mills1 = Vector256.ConditionalSelect(in12_1, c1 / ax1, mills1);
            }
            else if (m12_0 != 0)
                mills0 = Vector256.ConditionalSelect(in12_0, EvalChebyshev4(two * ax0 - three, MillsCheb1To2) / ax0, mills0);
            else
                mills1 = Vector256.ConditionalSelect(in12_1, EvalChebyshev4(two * ax1 - three, MillsCheb1To2) / ax1, mills1);
        }

        var m24_0 = Avx.MoveMask(in24_0);
        var m24_1 = Avx.MoveMask(in24_1);
        if ((m24_0 | m24_1) != 0)
        {
            if (m24_0 != 0 && m24_1 != 0)
            {
                EvalChebyshev8(ax0 - three, ax1 - three, MillsCheb2To4, out var c0, out var c1);
                mills0 = Vector256.ConditionalSelect(in24_0, c0 / ax0, mills0);
                mills1 = Vector256.ConditionalSelect(in24_1, c1 / ax1, mills1);
            }
            else if (m24_0 != 0)
                mills0 = Vector256.ConditionalSelect(in24_0, EvalChebyshev4(ax0 - three, MillsCheb2To4) / ax0, mills0);
            else
                mills1 = Vector256.ConditionalSelect(in24_1, EvalChebyshev4(ax1 - three, MillsCheb2To4) / ax1, mills1);
        }

        var m48_0 = Avx.MoveMask(in48_0);
        var m48_1 = Avx.MoveMask(in48_1);
        if ((m48_0 | m48_1) != 0)
        {
            if (m48_0 != 0 && m48_1 != 0)
            {
                EvalChebyshev8(half * ax0 - three, half * ax1 - three, MillsCheb4To8, out var c0, out var c1);
                mills0 = Vector256.ConditionalSelect(in48_0, c0 / ax0, mills0);
                mills1 = Vector256.ConditionalSelect(in48_1, c1 / ax1, mills1);
            }
            else if (m48_0 != 0)
                mills0 = Vector256.ConditionalSelect(in48_0, EvalChebyshev4(half * ax0 - three, MillsCheb4To8) / ax0, mills0);
            else
                mills1 = Vector256.ConditionalSelect(in48_1, EvalChebyshev4(half * ax1 - three, MillsCheb4To8) / ax1, mills1);
        }

        var tail0 = pdf0 * mills0;
        var tail1 = pdf1 * mills1;
        var cdfTail0 = Vector256.ConditionalSelect(neg0, tail0, one - tail0);
        var cdfTail1 = Vector256.ConditionalSelect(neg1, tail1, one - tail1);
        cdf0 = m01_0 != 0 ? Vector256.ConditionalSelect(le1_0, cdf01_0, cdfTail0) : cdfTail0;
        cdf1 = m01_1 != 0 ? Vector256.ConditionalSelect(le1_1, cdf01_1, cdfTail1) : cdfTail1;
    }

    // Bit-identical to scalar NormalCdf(x) when all 4 lanes satisfy |x| <= 8.0.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> NormalCdfCentral4(Vector256<double> x)
    {
        var neg = Vector256.LessThan(x, Vector256<double>.Zero);
        var ax = Vector256.Abs(x);
        var le1 = Vector256.LessThanOrEqual(ax, Vector256.Create(1.0));
        var m01 = Avx.MoveMask(le1);

        var cdf01 = Vector256<double>.Zero;
        if (m01 != 0)
        {
            var halfDiff = ax * EvalChebyshev4(Vector256.Create(2.0) * (ax * ax) - Vector256.Create(1.0), CentralCheb0To1);
            var half = Vector256.Create(0.5);
            cdf01 = Vector256.ConditionalSelect(neg, half - halfDiff, half + halfDiff);
            if (m01 == 0xF) return cdf01;
        }

        var pdf = Vector256.Create(InvSqrt2Pi) * SplitExpNegHalfSquare4(ax);
        var le2 = Vector256.LessThanOrEqual(ax, Vector256.Create(2.0));
        var le4 = Vector256.LessThanOrEqual(ax, Vector256.Create(4.0));
        var in12 = Vector256.AndNot(le2, le1);
        var in24 = Vector256.AndNot(le4, le2);
        var in48 = Vector256.AndNot(Vector256<double>.AllBitsSet, le4);

        var mills = Vector256<double>.Zero;
        if (Avx.MoveMask(in12) != 0)
            mills = Vector256.ConditionalSelect(in12, EvalChebyshev4(Vector256.Create(2.0) * ax - Vector256.Create(3.0), MillsCheb1To2) / ax, mills);
        if (Avx.MoveMask(in24) != 0)
            mills = Vector256.ConditionalSelect(in24, EvalChebyshev4(ax - Vector256.Create(3.0), MillsCheb2To4) / ax, mills);
        if (Avx.MoveMask(in48) != 0)
            mills = Vector256.ConditionalSelect(in48, EvalChebyshev4(Vector256.Create(0.5) * ax - Vector256.Create(3.0), MillsCheb4To8) / ax, mills);

        var tail = pdf * mills;
        var cdfTail = Vector256.ConditionalSelect(neg, tail, Vector256.Create(1.0) - tail);
        return m01 != 0 ? Vector256.ConditionalSelect(le1, cdf01, cdfTail) : cdfTail;
    }

    // Dual-chain interleaved NormalCdf across 8 lanes (all |x| <= 8.0), bit-identical to scalar.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void NormalCdfCentral8(
        Vector256<double> x0,
        Vector256<double> x1,
        out Vector256<double> cdf0,
        out Vector256<double> cdf1)
    {
        var zero = Vector256<double>.Zero;
        var one = Vector256.Create(1.0);
        var two = Vector256.Create(2.0);
        var half = Vector256.Create(0.5);
        var neg0 = Vector256.LessThan(x0, zero);
        var neg1 = Vector256.LessThan(x1, zero);
        var ax0 = Vector256.Abs(x0);
        var ax1 = Vector256.Abs(x1);
        var le1_0 = Vector256.LessThanOrEqual(ax0, one);
        var le1_1 = Vector256.LessThanOrEqual(ax1, one);
        var m01_0 = Avx.MoveMask(le1_0);
        var m01_1 = Avx.MoveMask(le1_1);

        var cdf01_0 = zero;
        var cdf01_1 = zero;
        if ((m01_0 | m01_1) != 0)
        {
            if (m01_0 != 0 && m01_1 != 0)
            {
                EvalChebyshev8(two * (ax0 * ax0) - one, two * (ax1 * ax1) - one, CentralCheb0To1, out var ch0, out var ch1);
                var hd0 = ax0 * ch0;
                var hd1 = ax1 * ch1;
                cdf01_0 = Vector256.ConditionalSelect(neg0, half - hd0, half + hd0);
                cdf01_1 = Vector256.ConditionalSelect(neg1, half - hd1, half + hd1);
                if (m01_0 == 0xF && m01_1 == 0xF)
                {
                    cdf0 = cdf01_0;
                    cdf1 = cdf01_1;
                    return;
                }
            }
            else if (m01_0 != 0)
            {
                var hd0 = ax0 * EvalChebyshev4(two * (ax0 * ax0) - one, CentralCheb0To1);
                cdf01_0 = Vector256.ConditionalSelect(neg0, half - hd0, half + hd0);
            }
            else
            {
                var hd1 = ax1 * EvalChebyshev4(two * (ax1 * ax1) - one, CentralCheb0To1);
                cdf01_1 = Vector256.ConditionalSelect(neg1, half - hd1, half + hd1);
            }
        }

        var invS2P = Vector256.Create(InvSqrt2Pi);
        var pdf0 = m01_0 == 0xF ? zero : invS2P * SplitExpNegHalfSquare4(ax0);
        var pdf1 = m01_1 == 0xF ? zero : invS2P * SplitExpNegHalfSquare4(ax1);

        var three = Vector256.Create(3.0);
        var four = Vector256.Create(4.0);
        var le2_0 = Vector256.LessThanOrEqual(ax0, two);
        var le2_1 = Vector256.LessThanOrEqual(ax1, two);
        var le4_0 = Vector256.LessThanOrEqual(ax0, four);
        var le4_1 = Vector256.LessThanOrEqual(ax1, four);
        var in12_0 = Vector256.AndNot(le2_0, le1_0);
        var in12_1 = Vector256.AndNot(le2_1, le1_1);
        var in24_0 = Vector256.AndNot(le4_0, le2_0);
        var in24_1 = Vector256.AndNot(le4_1, le2_1);
        var in48_0 = Vector256.AndNot(Vector256<double>.AllBitsSet, le4_0);
        var in48_1 = Vector256.AndNot(Vector256<double>.AllBitsSet, le4_1);

        var mills0 = zero;
        var mills1 = zero;
        var m12_0 = Avx.MoveMask(in12_0);
        var m12_1 = Avx.MoveMask(in12_1);
        if ((m12_0 | m12_1) != 0)
        {
            if (m12_0 != 0 && m12_1 != 0)
            {
                EvalChebyshev8(two * ax0 - three, two * ax1 - three, MillsCheb1To2, out var c0, out var c1);
                mills0 = Vector256.ConditionalSelect(in12_0, c0 / ax0, mills0);
                mills1 = Vector256.ConditionalSelect(in12_1, c1 / ax1, mills1);
            }
            else if (m12_0 != 0)
                mills0 = Vector256.ConditionalSelect(in12_0, EvalChebyshev4(two * ax0 - three, MillsCheb1To2) / ax0, mills0);
            else
                mills1 = Vector256.ConditionalSelect(in12_1, EvalChebyshev4(two * ax1 - three, MillsCheb1To2) / ax1, mills1);
        }

        var m24_0 = Avx.MoveMask(in24_0);
        var m24_1 = Avx.MoveMask(in24_1);
        if ((m24_0 | m24_1) != 0)
        {
            if (m24_0 != 0 && m24_1 != 0)
            {
                EvalChebyshev8(ax0 - three, ax1 - three, MillsCheb2To4, out var c0, out var c1);
                mills0 = Vector256.ConditionalSelect(in24_0, c0 / ax0, mills0);
                mills1 = Vector256.ConditionalSelect(in24_1, c1 / ax1, mills1);
            }
            else if (m24_0 != 0)
                mills0 = Vector256.ConditionalSelect(in24_0, EvalChebyshev4(ax0 - three, MillsCheb2To4) / ax0, mills0);
            else
                mills1 = Vector256.ConditionalSelect(in24_1, EvalChebyshev4(ax1 - three, MillsCheb2To4) / ax1, mills1);
        }

        var m48_0 = Avx.MoveMask(in48_0);
        var m48_1 = Avx.MoveMask(in48_1);
        if ((m48_0 | m48_1) != 0)
        {
            if (m48_0 != 0 && m48_1 != 0)
            {
                EvalChebyshev8(half * ax0 - three, half * ax1 - three, MillsCheb4To8, out var c0, out var c1);
                mills0 = Vector256.ConditionalSelect(in48_0, c0 / ax0, mills0);
                mills1 = Vector256.ConditionalSelect(in48_1, c1 / ax1, mills1);
            }
            else if (m48_0 != 0)
                mills0 = Vector256.ConditionalSelect(in48_0, EvalChebyshev4(half * ax0 - three, MillsCheb4To8) / ax0, mills0);
            else
                mills1 = Vector256.ConditionalSelect(in48_1, EvalChebyshev4(half * ax1 - three, MillsCheb4To8) / ax1, mills1);
        }

        var tail0 = pdf0 * mills0;
        var tail1 = pdf1 * mills1;
        var cdfTail0 = Vector256.ConditionalSelect(neg0, tail0, one - tail0);
        var cdfTail1 = Vector256.ConditionalSelect(neg1, tail1, one - tail1);
        cdf0 = m01_0 != 0 ? Vector256.ConditionalSelect(le1_0, cdf01_0, cdfTail0) : cdfTail0;
        cdf1 = m01_1 != 0 ? Vector256.ConditionalSelect(le1_1, cdf01_1, cdfTail1) : cdfTail1;
    }

    // Internal 8-lane (2xVector256) ILP-interleaved SIMD Bachelier kernel, bit-for-bit identical to scalar.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void BachelierOptionPrice8(
        OptionRight right,
        Vector256<double> fwdLo,
        Vector256<double> fwdHi,
        double strike,
        double stdDev,
        double discount,
        out Vector256<double> priceLo,
        out Vector256<double> priceHi)
    {
        if (!Avx2.IsSupported || !Enum.IsDefined(right) || stdDev <= 0.0 || discount <= 0.0 ||
            !double.IsFinite(strike) || !double.IsFinite(stdDev) || !double.IsFinite(discount))
        {
            priceLo = BachelierOptionPrice4Scalar(right, fwdLo, strike, stdDev, discount);
            priceHi = BachelierOptionPrice4Scalar(right, fwdHi, strike, stdDev, discount);
            return;
        }

        var zero = Vector256<double>.Zero;
        var kVec = Vector256.Create(strike);
        var mLo = right == OptionRight.Call ? fwdLo - kVec : kVec - fwdLo;
        var mHi = right == OptionRight.Call ? fwdHi - kVec : kVec - fwdHi;
        var dVec = Vector256.Create(discount);
        var floorLo = dVec * Vector256.Max(mLo, zero);
        var floorHi = dVec * Vector256.Max(mHi, zero);
        var stdVec = Vector256.Create(stdDev);
        var dLo = mLo / stdVec;
        var dHi = mHi / stdVec;
        var eight = Vector256.Create(8.0);

        if (Avx.MoveMask(Vector256.LessThanOrEqual(Vector256.Abs(dLo), eight)) == 0xF &&
            Avx.MoveMask(Vector256.LessThanOrEqual(Vector256.Abs(dHi), eight)) == 0xF &&
            AllFinite4(fwdLo) && AllFinite4(fwdHi) && AllFinite4(floorLo) && AllFinite4(floorHi))
        {
            NormalCdfAndPdfCentral8(dLo, dHi, out var cdfLo, out var cdfHi, out var pdfLo, out var pdfHi);
            var pLo = Vector256.Max(dVec * (mLo * cdfLo + stdVec * pdfLo), floorLo);
            var pHi = Vector256.Max(dVec * (mHi * cdfHi + stdVec * pdfHi), floorHi);
            if (AllFinite4(pLo) && AllFinite4(pHi))
            {
                priceLo = pLo;
                priceHi = pHi;
                return;
            }
        }

        priceLo = BachelierOptionPrice4(right, fwdLo, strike, stdDev, discount);
        priceHi = BachelierOptionPrice4(right, fwdHi, strike, stdDev, discount);
    }

    // Internal 4-lane SIMD Bachelier option price kernel, bit-for-bit identical to scalar
    // BachelierOptionPricePrecomputed across all inputs (including deep tails, intrinsic limit and refusals).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<double> BachelierOptionPrice4(
        OptionRight right,
        Vector256<double> forwards,
        double strike,
        double stdDev,
        double discount)
    {
        if (!Avx2.IsSupported || !Enum.IsDefined(right) || stdDev <= 0.0 || discount <= 0.0 ||
            !double.IsFinite(strike) || !double.IsFinite(stdDev) || !double.IsFinite(discount))
            return BachelierOptionPrice4Scalar(right, forwards, strike, stdDev, discount);

        var kVec = Vector256.Create(strike);
        var signedMoneyness = right == OptionRight.Call ? forwards - kVec : kVec - forwards;
        var dVec = Vector256.Create(discount);
        var floor = dVec * Vector256.Max(signedMoneyness, Vector256<double>.Zero);
        var stdVec = Vector256.Create(stdDev);
        var d = signedMoneyness / stdVec;

        // Fast SIMD path whenever all 4 lanes are strictly finite and in the central [-8, +8] region.
        if (Avx.MoveMask(Vector256.LessThanOrEqual(Vector256.Abs(d), Vector256.Create(8.0))) == 0xF &&
            AllFinite4(forwards) && AllFinite4(floor))
        {
            NormalCdfAndPdfCentral4(d, out var cdf, out var pdf);
            var undiscounted = signedMoneyness * cdf + stdVec * pdf;
            var price = Vector256.Max(dVec * undiscounted, floor);
            if (AllFinite4(price)) return price;
        }

        return BachelierOptionPrice4Scalar(right, forwards, strike, stdDev, discount);
    }

    private static Vector256<double> BachelierOptionPrice4Scalar(
        OptionRight right,
        Vector256<double> forwards,
        double strike,
        double stdDev,
        double discount) =>
        Vector256.Create(
            BachelierOptionPricePrecomputed(right, forwards.GetElement(0), strike, stdDev, discount),
            BachelierOptionPricePrecomputed(right, forwards.GetElement(1), strike, stdDev, discount),
            BachelierOptionPricePrecomputed(right, forwards.GetElement(2), strike, stdDev, discount),
            BachelierOptionPricePrecomputed(right, forwards.GetElement(3), strike, stdDev, discount));

    // Internal 8-lane (2xVector256) ILP-interleaved SIMD Kirk spread call kernel, bit-for-bit identical to scalar.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void KirkSpreadCallPrice8(
        Vector256<double> longLo,
        Vector256<double> longHi,
        Vector256<double> shortLo,
        Vector256<double> shortHi,
        double strike,
        double longVolatility,
        double shortVolatility,
        double correlation,
        double years,
        double discount,
        out Vector256<double> priceLo,
        out Vector256<double> priceHi)
    {
        if (!Avx2.IsSupported || longVolatility < 0.0 || shortVolatility < 0.0 ||
            correlation < -1.0 || correlation > 1.0 || years <= 0.0 || discount <= 0.0 ||
            !double.IsFinite(strike) || !double.IsFinite(longVolatility) || !double.IsFinite(shortVolatility) ||
            !double.IsFinite(correlation) || !double.IsFinite(years) || !double.IsFinite(discount))
        {
            priceLo = KirkSpreadCallPrice4Scalar(longLo, shortLo, strike, longVolatility, shortVolatility, correlation, years, discount);
            priceHi = KirkSpreadCallPrice4Scalar(longHi, shortHi, strike, longVolatility, shortVolatility, correlation, years, discount);
            return;
        }

        var zero = Vector256<double>.Zero;
        var kVec = Vector256.Create(strike);
        var floorLo = shortLo + kVec;
        var floorHi = shortHi + kVec;
        var minNormal = Vector256.Create(2.2250738585072014e-308);

        if (Avx.MoveMask(Vector256.GreaterThan(longLo, zero)) == 0xF &&
            Avx.MoveMask(Vector256.GreaterThan(longHi, zero)) == 0xF &&
            Avx.MoveMask(Vector256.GreaterThan(shortLo, zero)) == 0xF &&
            Avx.MoveMask(Vector256.GreaterThan(shortHi, zero)) == 0xF &&
            Avx.MoveMask(Vector256.GreaterThan(floorLo, zero)) == 0xF &&
            Avx.MoveMask(Vector256.GreaterThan(floorHi, zero)) == 0xF &&
            AllFinite4(longLo) && AllFinite4(longHi) && AllFinite4(shortLo) && AllFinite4(shortHi) &&
            AllFinite4(floorLo) && AllFinite4(floorHi))
        {
            var dVec = Vector256.Create(discount);
            var intrLo = dVec * Vector256.Max(longLo - floorLo, zero);
            var intrHi = dVec * Vector256.Max(longHi - floorHi, zero);
            var svVec = Vector256.Create(shortVolatility);
            var lvVec = Vector256.Create(longVolatility);
            var corrVec = Vector256.Create(correlation);
            var oneMinusR2 = Vector256.Create(1.0 - correlation * correlation);
            var yVec = Vector256.Create(years);

            var ssLo = svVec * shortLo / floorLo;
            var ssHi = svVec * shortHi / floorHi;
            var offLo = lvVec - corrVec * ssLo;
            var offHi = lvVec - corrVec * ssHi;
            var varLo = offLo * offLo + ssLo * ssLo * oneMinusR2;
            var varHi = offHi * offHi + ssHi * ssHi * oneMinusR2;
            var devLo = Vector256.Sqrt(Vector256.Max(zero, varLo) * yVec);
            var devHi = Vector256.Sqrt(Vector256.Max(zero, varHi) * yVec);
            var ratLo = longLo / floorLo;
            var ratHi = longHi / floorHi;

            if (AllFinite4(intrLo) && AllFinite4(intrHi) && AllFinite4(ssLo) && AllFinite4(ssHi) &&
                AllFinite4(devLo) && AllFinite4(devHi) &&
                Avx.MoveMask(Vector256.GreaterThan(devLo, zero)) == 0xF &&
                Avx.MoveMask(Vector256.GreaterThan(devHi, zero)) == 0xF &&
                Avx.MoveMask(Vector256.GreaterThanOrEqual(ratLo, minNormal)) == 0xF &&
                Avx.MoveMask(Vector256.GreaterThanOrEqual(ratHi, minNormal)) == 0xF &&
                AllFinite4(ratLo) && AllFinite4(ratHi))
            {
                Log8Normal(ratLo, ratHi, out var monLo, out var monHi);
                var half = Vector256.Create(0.5);
                var c385 = Vector256.Create(38.5);
                var satLo = (c385 + half * devLo) * devLo;
                var satHi = (c385 + half * devHi) * devHi;
                if (AllFinite4(satLo) && AllFinite4(satHi) &&
                    Avx.MoveMask(Vector256.LessThan(Vector256.Abs(monLo), satLo)) == 0xF &&
                    Avx.MoveMask(Vector256.LessThan(Vector256.Abs(monHi), satHi)) == 0xF)
                {
                    var d1Lo = monLo / devLo + half * devLo;
                    var d1Hi = monHi / devHi + half * devHi;
                    var d2Lo = d1Lo - devLo;
                    var d2Hi = d1Hi - devHi;
                    var eight = Vector256.Create(8.0);
                    if (Avx.MoveMask(Vector256.LessThanOrEqual(Vector256.Abs(d1Lo), eight)) == 0xF &&
                        Avx.MoveMask(Vector256.LessThanOrEqual(Vector256.Abs(d1Hi), eight)) == 0xF &&
                        Avx.MoveMask(Vector256.LessThanOrEqual(Vector256.Abs(d2Lo), eight)) == 0xF &&
                        Avx.MoveMask(Vector256.LessThanOrEqual(Vector256.Abs(d2Hi), eight)) == 0xF)
                    {
                        NormalCdfCentral8(d1Lo, d1Hi, out var c1Lo, out var c1Hi);
                        NormalCdfCentral8(d2Lo, d2Hi, out var c2Lo, out var c2Hi);
                        var pLo = Vector256.Max(dVec * (longLo * c1Lo - floorLo * c2Lo), intrLo);
                        var pHi = Vector256.Max(dVec * (longHi * c1Hi - floorHi * c2Hi), intrHi);
                        if (AllFinite4(pLo) && AllFinite4(pHi))
                        {
                            priceLo = pLo;
                            priceHi = pHi;
                            return;
                        }
                    }
                }
            }
        }

        priceLo = KirkSpreadCallPrice4(longLo, shortLo, strike, longVolatility, shortVolatility, correlation, years, discount);
        priceHi = KirkSpreadCallPrice4(longHi, shortHi, strike, longVolatility, shortVolatility, correlation, years, discount);
    }

    // Internal 4-lane SIMD Kirk spread call price kernel, bit-for-bit identical to scalar
    // KirkSpreadCallPrice across all inputs (including domain refusals and tail regimes).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<double> KirkSpreadCallPrice4(
        Vector256<double> longPrices,
        Vector256<double> shortPrices,
        double strike,
        double longVolatility,
        double shortVolatility,
        double correlation,
        double years,
        double discount)
    {
        if (!Avx2.IsSupported || longVolatility < 0.0 || shortVolatility < 0.0 ||
            correlation < -1.0 || correlation > 1.0 || years <= 0.0 || discount <= 0.0 ||
            !double.IsFinite(strike) || !double.IsFinite(longVolatility) || !double.IsFinite(shortVolatility) ||
            !double.IsFinite(correlation) || !double.IsFinite(years) || !double.IsFinite(discount))
            return KirkSpreadCallPrice4Scalar(longPrices, shortPrices, strike, longVolatility, shortVolatility, correlation, years, discount);

        var zero = Vector256<double>.Zero;
        var kVec = Vector256.Create(strike);
        var floor = shortPrices + kVec;
        var minNormal = Vector256.Create(2.2250738585072014e-308);

        if (Avx.MoveMask(Vector256.GreaterThan(longPrices, zero)) != 0xF ||
            Avx.MoveMask(Vector256.GreaterThan(shortPrices, zero)) != 0xF ||
            Avx.MoveMask(Vector256.GreaterThan(floor, zero)) != 0xF ||
            !AllFinite4(longPrices) || !AllFinite4(shortPrices) || !AllFinite4(floor))
            return KirkSpreadCallPrice4Scalar(longPrices, shortPrices, strike, longVolatility, shortVolatility, correlation, years, discount);

        var dVec = Vector256.Create(discount);
        var intrinsicFloor = dVec * Vector256.Max(longPrices - floor, zero);
        var svVec = Vector256.Create(shortVolatility);
        var lvVec = Vector256.Create(longVolatility);
        var corrVec = Vector256.Create(correlation);
        var shortShare = svVec * shortPrices / floor;
        var offset = lvVec - corrVec * shortShare;
        var variance = offset * offset + shortShare * shortShare * Vector256.Create(1.0 - correlation * correlation);
        var deviation = Vector256.Sqrt(Vector256.Max(zero, variance) * Vector256.Create(years));
        var ratio = longPrices / floor;

        if (!AllFinite4(intrinsicFloor) || !AllFinite4(shortShare) || !AllFinite4(deviation) ||
            Avx.MoveMask(Vector256.GreaterThan(deviation, zero)) != 0xF ||
            Avx.MoveMask(Vector256.GreaterThanOrEqual(ratio, minNormal)) != 0xF ||
            !AllFinite4(ratio))
            return KirkSpreadCallPrice4Scalar(longPrices, shortPrices, strike, longVolatility, shortVolatility, correlation, years, discount);

        var moneyness = Log4Normal(ratio);
        var satBound = (Vector256.Create(38.5) + Vector256.Create(0.5) * deviation) * deviation;
        if (!AllFinite4(satBound) || Avx.MoveMask(Vector256.LessThan(Vector256.Abs(moneyness), satBound)) != 0xF)
            return KirkSpreadCallPrice4Scalar(longPrices, shortPrices, strike, longVolatility, shortVolatility, correlation, years, discount);

        var d1 = moneyness / deviation + Vector256.Create(0.5) * deviation;
        var d2 = d1 - deviation;
        var eight = Vector256.Create(8.0);
        if (Avx.MoveMask(Vector256.LessThanOrEqual(Vector256.Abs(d1), eight)) == 0xF &&
            Avx.MoveMask(Vector256.LessThanOrEqual(Vector256.Abs(d2), eight)) == 0xF)
        {
            var undiscounted = longPrices * NormalCdfCentral4(d1) - floor * NormalCdfCentral4(d2);
            var price = Vector256.Max(dVec * undiscounted, intrinsicFloor);
            if (AllFinite4(price)) return price;
        }

        return KirkSpreadCallPrice4Scalar(longPrices, shortPrices, strike, longVolatility, shortVolatility, correlation, years, discount);
    }

    private static Vector256<double> KirkSpreadCallPrice4Scalar(
        Vector256<double> longPrices,
        Vector256<double> shortPrices,
        double strike,
        double longVolatility,
        double shortVolatility,
        double correlation,
        double years,
        double discount) =>
        Vector256.Create(
            KirkSpreadCallPrice(longPrices.GetElement(0), shortPrices.GetElement(0), strike, longVolatility, shortVolatility, correlation, years, discount),
            KirkSpreadCallPrice(longPrices.GetElement(1), shortPrices.GetElement(1), strike, longVolatility, shortVolatility, correlation, years, discount),
            KirkSpreadCallPrice(longPrices.GetElement(2), shortPrices.GetElement(2), strike, longVolatility, shortVolatility, correlation, years, discount),
            KirkSpreadCallPrice(longPrices.GetElement(3), shortPrices.GetElement(3), strike, longVolatility, shortVolatility, correlation, years, discount));
}
