using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;
using OpenEtrm.Shared.Temporal;

internal static class DeterministicBinary64Checks
{
    public static int Run()
    {
        CheckPolicyConstantsAndBoundaryConversions();
        CheckTranscendentalsAndNormalDistributionOracle();
        CheckBachelierSpreadOptionOracle();
        CheckBlack76AndKirkKernelOracles();
        CheckCanonicalSumAndParallelBitIdentity();
        CheckMultilevelBasisSwapPortfolioOracleAndDeterminism();
        CheckEuropeanOptionAndHeatRateCallPortfolioOracles();
        CheckRefusalsAndCancellationDiagnostics();
        CheckAdversarialHardeningRegressions();
        Console.WriteLine("PASS p48a deterministic_binary64_v1: boundary conversions, pure-IEEE754 transcendentals/NormalCdf, Bachelier/Black76/Kirk oracles, multi-thread & permutation bit-identity, refusals, cancellation diagnostics and adversarial regressions");
        return 9;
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

    private static void RequireClose(double actual, double expected, double absTol, double relTol, string label)
    {
        var diff = Math.Abs(actual - expected);
        var scale = Math.Max(Math.Abs(expected), 1.0);
        if (diff > absTol && diff > relTol * scale)
            throw new Exception($"{label}: got {actual:R}, expected {expected:R}, diff={diff:E3} (rel={diff / scale:E3}).");
    }

    private static void CheckPolicyConstantsAndBoundaryConversions()
    {
        Require(DeterministicBinary64.PolicyId == "deterministic_binary64_v1", "Unexpected PolicyId.");
        Require(DeterministicBinary64.ReductionPolicyId == "canonical_pairwise_tree_v1", "Unexpected ReductionPolicyId.");
        Require(RiskEngine.ExactNumericalPolicy == "exact_rational_portfolio_repricing_v1", "Default exact policy must remain unchanged.");

        // FromExact bit-for-bit parity with exact IEEE-754 decimal parsing
        string[] samples =
        [
            "0", "-0", "1", "-1", "0.01", "0.125", "45.25", "-123456.789012345678",
            "0.000000000000000001", "-0.000000000000000001",
            "170141183460469231731.687303715884105727", // Int128.MaxValue
            "170141183460469231731.687303715884105728", // overflow
            "999999999999999999999999.999999999999999999"
        ];
        foreach (var s in samples)
        {
            var ed = ExactDecimal.Parse(s);
            var actual = DeterministicBinary64.FromExact(ed);
            var expected = double.Parse(ed.ToString(), CultureInfo.InvariantCulture);
            Require(BitConverter.DoubleToInt64Bits(actual) == BitConverter.DoubleToInt64Bits(expected),
                $"FromExact('{s}') bits mismatch: got {actual:R}, expected {expected:R}.");
        }

        // FromRatio across inline, huge cancelling rationals, subnormals, double.MaxValue, and overflow refusal
        Require(BitConverter.DoubleToInt64Bits(DeterministicBinary64.FromRatio(new SignedRatio(1, 3))) ==
                BitConverter.DoubleToInt64Bits(1.0 / 3.0), "FromRatio(1/3) bit mismatch.");
        var huge = BigInteger.Pow(10, 500) + 1;
        var ratioCancel = new SignedRatio(huge, 3 * huge);
        Require(BitConverter.DoubleToInt64Bits(DeterministicBinary64.FromRatio(ratioCancel)) ==
                BitConverter.DoubleToInt64Bits(1.0 / 3.0), "FromRatio(huge/(3*huge)) bit mismatch.");
        // Unreduced-scale huge prime pair (coprime, ~10^500)
        var hugeN = BigInteger.Pow(10, 500) + 7;
        var hugeD2 = BigInteger.Pow(10, 500) * 3 + 22;
        RequireClose(DeterministicBinary64.FromRatio(new SignedRatio(hugeN, hugeD2)), 1.0 / 3.0, 1e-16, 1e-15, "FromRatio(10^500 coprime)");

        // Exact double.MaxValue = (2^53 - 1) * 2^971
        var maxDoubleBig = ((BigInteger.One << 53) - 1) << 971;
        Require(DeterministicBinary64.FromRatio(new SignedRatio(maxDoubleBig, 1)) == double.MaxValue,
            "FromRatio(double.MaxValue) must equal double.MaxValue.");
        // Just above rounding threshold for double.MaxValue -> must refuse with numeric_overflow
        var overflowDoubleBig = maxDoubleBig + (BigInteger.One << 970);
        Reject("numeric_overflow", () => _ = DeterministicBinary64.FromRatio(new SignedRatio(overflowDoubleBig, 1)), "above double.MaxValue");
        Reject("numeric_overflow", () => _ = DeterministicBinary64.FromRatio(new SignedRatio(BigInteger.Pow(10, 350), 1)), "10^350");

        // Subnormal exact rounding (2^-1074 = double.Epsilon)
        var minSub = new SignedRatio(1, BigInteger.One << 1074);
        Require(DeterministicBinary64.FromRatio(minSub) == double.Epsilon, "FromRatio(2^-1074) must equal double.Epsilon.");
        Require(DeterministicBinary64.FromRatio(new SignedRatio(-1, BigInteger.One << 1074)) == -double.Epsilon,
            "FromRatio(-2^-1074) must equal -double.Epsilon.");

        // Non-finite refusals
        Reject("numeric_overflow", () => _ = DeterministicBinary64.RequireFinite(double.NaN), "NaN");
        Reject("numeric_overflow", () => _ = DeterministicBinary64.RequireFinite(double.PositiveInfinity), "+Inf");
        Reject("numeric_overflow", () => _ = DeterministicBinary64.RequireFinite(double.NegativeInfinity), "-Inf");
        Reject("numeric_division", () => _ = DeterministicBinary64.FromRatio(default), "default(SignedRatio)");
    }

    private static void CheckTranscendentalsAndNormalDistributionOracle()
    {
        // Exp and Log vs 30-digit LatticeDecimal oracle (same exact decimal input string)
        string[] expPoints = ["-35", "-10.5", "-2.345", "-0.5", "-0.000001", "0", "0.000001", "0.5", "1", "2.718281828", "10.5", "35", "50"];
        foreach (var xs in expPoints)
        {
            var x = double.Parse(xs, CultureInfo.InvariantCulture);
            var expected = double.Parse(LatticeDecimal.Parse(xs).Exp().ToString(), CultureInfo.InvariantCulture);
            var actual = DeterministicBinary64.Exp(x);
            RequireClose(actual, expected, 1e-300, 1e-15, $"Exp({xs})");
        }
        Require(DeterministicBinary64.Exp(0.0) == 1.0, "Exp(0) must be exact 1.0.");
        Require(DeterministicBinary64.Exp(-800.0) == 0.0, "Exp(-800) must underflow cleanly to 0.0.");
        Reject("numeric_overflow", () => _ = DeterministicBinary64.Exp(710.0), "Exp(710)");
        Reject("numeric_overflow", () => _ = DeterministicBinary64.Exp(double.NaN), "Exp(NaN)");

        string[] logPoints = ["0.000000000001", "0.001", "0.5", "0.7071067811865476", "0.9999999", "1", "1.0000001", "1.4142135623730951", "2", "10", "123456.789", "1000000000000000000"];
        foreach (var xs in logPoints)
        {
            var x = double.Parse(xs, CultureInfo.InvariantCulture);
            var expected = double.Parse(LatticeDecimal.Parse(xs).Ln().ToString(), CultureInfo.InvariantCulture);
            var actual = DeterministicBinary64.Log(x);
            RequireClose(actual, expected, 1e-15, 1e-15, $"Log({xs})");
        }
        Require(DeterministicBinary64.Log(1.0) == 0.0, "Log(1) must be exact 0.0.");
        Reject("numeric_domain", () => _ = DeterministicBinary64.Log(0.0), "Log(0)");
        Reject("numeric_domain", () => _ = DeterministicBinary64.Log(-1.0), "Log(-1)");
        Reject("numeric_overflow", () => _ = DeterministicBinary64.Log(double.PositiveInfinity), "Log(+Inf)");

        // NormalCdf & NormalPdf vs 30-digit NormalDistribution.Cdf(LatticeDecimal) oracle across [-11.5, 11.5]
        var invSqrt2PiLattice = LatticeDecimal.Parse("0.398942280401432677939946059934");
        double maxAbsCdfErr = 0.0;
        double prevCdf = -1.0;
        for (int i = -230; i <= 230; i++)
        {
            double x = i * 0.05; // [-11.5, +11.5] in 0.05 steps, crossing all region boundaries (0, 2, 4, 8)
            var xl = LatticeDecimal.Parse(x.ToString("0.##", CultureInfo.InvariantCulture));
            var expectedCdf = double.Parse(NormalDistribution.Cdf(xl).ToString(), CultureInfo.InvariantCulture);
            var actualCdf = DeterministicBinary64.NormalCdf(x);
            var absErr = Math.Abs(actualCdf - expectedCdf);
            if (absErr > maxAbsCdfErr) maxAbsCdfErr = absErr;
            Require(absErr < 1e-15, $"NormalCdf({x}) abs error {absErr:E3} >= 1e-15 (got {actualCdf:R}, expected {expectedCdf:R}).");
            Require(actualCdf >= prevCdf, $"NormalCdf must be monotone non-decreasing at x={x}.");
            prevCdf = actualCdf;

            // Symmetry check: Phi(x) + Phi(-x) == 1 within 2 ULP
            var symErr = Math.Abs(actualCdf + DeterministicBinary64.NormalCdf(-x) - 1.0);
            Require(symErr <= 4.5e-16, $"NormalCdf symmetry error {symErr:E3} at x={x}.");

            // NormalPdf vs LatticeDecimal oracle
            var expectedPdf = double.Parse((invSqrt2PiLattice * (LatticeDecimal.Parse("-0.5") * xl * xl).Exp()).ToString(), CultureInfo.InvariantCulture);
            var actualPdf = DeterministicBinary64.NormalPdf(x);
            RequireClose(actualPdf, expectedPdf, 1e-30, 1e-15, $"NormalPdf({x})");
        }
        Require(maxAbsCdfErr < 1e-15, $"Max NormalCdf abs error {maxAbsCdfErr:E3} exceeded 1e-15.");
        Require(DeterministicBinary64.NormalCdf(0.0) == 0.5, "NormalCdf(0) must be exact 0.5.");
        Require(DeterministicBinary64.NormalCdf(-25.0) > 0.0 && DeterministicBinary64.NormalCdf(-35.0) > 0.0,
            "NormalCdf must preserve strictly positive deep-left tails down to -35.");
        Require(DeterministicBinary64.NormalCdf(-40.0) == 0.0 && DeterministicBinary64.NormalCdf(10.0) == 1.0,
            "NormalCdf must saturate cleanly at extreme tails.");

        // L1: Strict bit-adjacent monotonicity across every branch boundary and accuracy at x = -2.0
        double[] boundaries = [-38.5, -8.5, -8.0, -4.0, -2.0, -1.0, 0.0, 1.0, 2.0, 4.0, 8.0, 8.5, 38.5];
        foreach (var b in boundaries)
        {
            double x0 = Math.BitDecrement(Math.BitDecrement(b));
            double x1 = Math.BitDecrement(b);
            double x2 = b;
            double x3 = Math.BitIncrement(b);
            double x4 = Math.BitIncrement(Math.BitIncrement(b));
            double y0 = DeterministicBinary64.NormalCdf(x0);
            double y1 = DeterministicBinary64.NormalCdf(x1);
            double y2 = DeterministicBinary64.NormalCdf(x2);
            double y3 = DeterministicBinary64.NormalCdf(x3);
            double y4 = DeterministicBinary64.NormalCdf(x4);
            Require(y0 <= y1 && y1 <= y2 && y2 <= y3 && y3 <= y4,
                $"NormalCdf bit-adjacent monotonicity violation around boundary {b}: [{y0:R}, {y1:R}, {y2:R}, {y3:R}, {y4:R}].");
        }
        var expectedNeg2 = double.Parse(NormalDistribution.Cdf(LatticeDecimal.Parse("-2")).ToString(), CultureInfo.InvariantCulture);
        RequireClose(DeterministicBinary64.NormalCdf(-2.0), expectedNeg2, 5e-16, 1e-14, "NormalCdf(-2.0)");
    }

    // Independent 30-digit LatticeDecimal Bachelier oracle:
    //   Call(S, K) = D * ((S - K) * Phi(d) + stdDev * phi(d)),  d = (S - K) / stdDev
    //   Put(S, K)  = D * ((K - S) * Phi(-d) + stdDev * phi(d))
    private static double BachelierLatticeOracle(OptionRight right, string forward, string strike, string normalVol, string years, string discount)
    {
        var zero = LatticeDecimal.Parse("0");
        var half = LatticeDecimal.Parse("-0.5");
        var invSqrt2Pi = LatticeDecimal.Parse("0.398942280401432677939946059934");
        var f = LatticeDecimal.Parse(forward);
        var k = LatticeDecimal.Parse(strike);
        var v = LatticeDecimal.Parse(normalVol);
        var t = LatticeDecimal.Parse(years);
        var d = LatticeDecimal.Parse(discount);
        var stdDev = v * t.Sqrt();
        var signedM = right == OptionRight.Call ? f - k : k - f;
        if (stdDev == zero)
            return double.Parse((d * LatticeDecimal.Max(signedM, zero)).ToString(), CultureInfo.InvariantCulture);
        var z = signedM / stdDev;
        var cdf = NormalDistribution.Cdf(z);
        var pdf = invSqrt2Pi * (half * z * z).Exp();
        var price = d * (signedM * cdf + stdDev * pdf);
        return double.Parse(LatticeDecimal.Max(price, d * LatticeDecimal.Max(signedM, zero)).ToString(), CultureInfo.InvariantCulture);
    }

    private static void CheckBachelierSpreadOptionOracle()
    {
        (string Label, string F, string K, string Vol, string T, string D)[] cases =
        [
            ("negative spread OTM", "-25", "-10", "12.5", "0.5", "0.98"),
            ("negative spread ITM", "-5", "-15", "8.0", "0.25", "0.99"),
            ("negative spread ATM", "-10", "-10", "6.5", "1.0", "0.95"),
            ("zero spread ATM", "0", "0", "15.0", "0.5", "0.97"),
            ("positive spread ITM", "18.5", "10", "9.25", "0.75", "0.96"),
            ("deep ITM spread", "60", "-20", "5.0", "0.25", "0.99"),
            ("deep OTM spread (d=-10)", "-40", "10", "5.0", "1.0", "0.98"),
            ("zero volatility positive", "12.5", "10", "0", "0.5", "0.99"),
            ("zero volatility negative", "-12.5", "-10", "0", "0.5", "0.99"),
            ("zero time to expiry", "7.5", "10", "12.0", "0", "0.99")
        ];

        foreach (var c in cases)
        {
            double f = double.Parse(c.F, CultureInfo.InvariantCulture);
            double k = double.Parse(c.K, CultureInfo.InvariantCulture);
            double v = double.Parse(c.Vol, CultureInfo.InvariantCulture);
            double t = double.Parse(c.T, CultureInfo.InvariantCulture);
            double d = double.Parse(c.D, CultureInfo.InvariantCulture);

            var call = DeterministicBinary64.BachelierOptionPrice(OptionRight.Call, f, k, v, t, d);
            var put = DeterministicBinary64.BachelierOptionPrice(OptionRight.Put, f, k, v, t, d);
            var expCall = BachelierLatticeOracle(OptionRight.Call, c.F, c.K, c.Vol, c.T, c.D);
            var expPut = BachelierLatticeOracle(OptionRight.Put, c.F, c.K, c.Vol, c.T, c.D);

            RequireClose(call, expCall, 1e-13, 1e-13, $"Bachelier Call ({c.Label})");
            RequireClose(put, expPut, 1e-13, 1e-13, $"Bachelier Put ({c.Label})");

            // Put-call parity: C - P = D * (F - K)
            RequireClose(call - put, d * (f - k), 1e-13, 1e-13, $"Bachelier put-call parity ({c.Label})");
        }

        // Ultra-deep OTM (d = -15): must stay strictly positive and finite (no cancellation underflow to negative)
        var ultraOtm = DeterministicBinary64.BachelierOptionPrice(OptionRight.Call, -75.0, 0.0, 5.0, 1.0, 1.0);
        Require(ultraOtm > 0.0 && double.IsFinite(ultraOtm), $"Bachelier ultra-deep OTM must stay strictly positive; got {ultraOtm:R}.");
    }

    private static void CheckBlack76AndKirkKernelOracles()
    {
        // Black-76 against ALL oracle cases in FuturesOptionChecks.Black76Cases()
        var policy = OptionNumericalPolicies.Require(OptionNumericalPolicies.Black76);
        int b76Count = 0;
        foreach (var c in FuturesOptionChecks.Black76Cases())
        {
            double f = double.Parse(c.Futures, CultureInfo.InvariantCulture);
            double k = double.Parse(c.Strike, CultureInfo.InvariantCulture);
            double v = double.Parse(c.Volatility, CultureInfo.InvariantCulture);
            double t = double.Parse(c.Years, CultureInfo.InvariantCulture);
            double d = double.Parse(c.Discount, CultureInfo.InvariantCulture);

            var expiry = FuturesOptionChecks.ExpiryAfter(c.Years);
            var callTerms = new FuturesOptionTerms(OptionRight.Call, ExactDecimal.Parse(c.Strike), expiry, FuturesOptionTerms.European, "exercise_into_future");
            var putTerms = new FuturesOptionTerms(OptionRight.Put, ExactDecimal.Parse(c.Strike), expiry, FuturesOptionTerms.European, "exercise_into_future");

            var oracleCall = double.Parse(EuropeanFuturesOptionModel.UnitPrice(callTerms, LatticeDecimal.Parse(c.Futures),
                LatticeDecimal.Parse(c.Volatility), LatticeDecimal.Parse(c.Discount), FuturesOptionChecks.ValuationAt, policy).ToString(), CultureInfo.InvariantCulture);
            var oraclePut = double.Parse(EuropeanFuturesOptionModel.UnitPrice(putTerms, LatticeDecimal.Parse(c.Futures),
                LatticeDecimal.Parse(c.Volatility), LatticeDecimal.Parse(c.Discount), FuturesOptionChecks.ValuationAt, policy).ToString(), CultureInfo.InvariantCulture);

            var actualCall = DeterministicBinary64.Black76Price(OptionRight.Call, f, k, v, t, d);
            var actualPut = DeterministicBinary64.Black76Price(OptionRight.Put, f, k, v, t, d);
            RequireClose(actualCall, oracleCall, 1e-13, 1e-13, $"Black76 Call F={c.Futures} K={c.Strike}");
            RequireClose(actualPut, oraclePut, 1e-13, 1e-13, $"Black76 Put F={c.Futures} K={c.Strike}");
            b76Count++;
        }
        Require(b76Count >= 10, $"Expected >= 10 Black-76 oracle cases; checked {b76Count}.");

        // Zero-vol & zero-time intrinsic limits
        Require(DeterministicBinary64.Black76Price(OptionRight.Call, 55.0, 50.0, 0.0, 0.5, 0.98) == 0.98 * 5.0, "Black76 zero-vol call intrinsic mismatch.");
        Require(DeterministicBinary64.Black76Price(OptionRight.Put, 55.0, 50.0, 0.0, 0.5, 0.98) == 0.0, "Black76 zero-vol OTM put mismatch.");
        Require(DeterministicBinary64.Black76Price(OptionRight.Put, 45.0, 50.0, 0.4, 0.0, 0.98) == 0.98 * 5.0, "Black76 zero-time put intrinsic mismatch.");

        // Kirk spread call against ALL rows of spread-option-oracle.json and KirkSpreadCall.UnitPrice
        var calls = JsonNode.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "fixtures", "spread-option-oracle.json")))!["calls"]!.AsArray();
        int kirkCount = 0;
        foreach (var row in calls)
        {
            string T(string key) => row![key]!.GetValue<string>();
            var lInputs = new SpreadCallInputs(
                LatticeDecimal.Parse(T("long")), LatticeDecimal.Parse(T("short")), LatticeDecimal.Parse(T("strike")),
                LatticeDecimal.Parse(T("long_volatility")), LatticeDecimal.Parse(T("short_volatility")),
                LatticeDecimal.Parse(T("correlation")), LatticeDecimal.Parse(T("years")), LatticeDecimal.Parse(T("discount")));
            var oracle = double.Parse(KirkSpreadCall.UnitPrice(lInputs).ToString(), CultureInfo.InvariantCulture);
            var actual = DeterministicBinary64.KirkSpreadCallPrice(
                double.Parse(T("long"), CultureInfo.InvariantCulture),
                double.Parse(T("short"), CultureInfo.InvariantCulture),
                double.Parse(T("strike"), CultureInfo.InvariantCulture),
                double.Parse(T("long_volatility"), CultureInfo.InvariantCulture),
                double.Parse(T("short_volatility"), CultureInfo.InvariantCulture),
                double.Parse(T("correlation"), CultureInfo.InvariantCulture),
                double.Parse(T("years"), CultureInfo.InvariantCulture),
                double.Parse(T("discount"), CultureInfo.InvariantCulture));
            RequireClose(actual, oracle, 1e-13, 1e-13, $"Kirk spread call row {kirkCount}");
            kirkCount++;
        }
        Require(kirkCount >= 10, $"Expected >= 10 Kirk spread oracle cases; checked {kirkCount}.");
    }

    private static void CheckCanonicalSumAndParallelBitIdentity()
    {
        // Ill-conditioned 10,000-element alternating array where reduction order visibly changes IEEE-754 rounding
        const int n = 10_003;
        var data = new double[n];
        var rng = new Random(20261206);
        for (int i = 0; i < n; i++)
        {
            double mag = Math.Pow(10.0, rng.NextDouble() * 12.0 - 4.0);
            data[i] = ((i & 1) == 0 ? 1.0 : -1.0) * mag * (0.1 + rng.NextDouble());
        }

        double seq = DeterministicBinary64.CanonicalSum(data);
        long seqBits = BitConverter.DoubleToInt64Bits(seq);

        foreach (int threads in new[] { 1, 2, 4, 8 })
        {
            double par = DeterministicBinary64.CanonicalSumParallel(data, threads);
            long parBits = BitConverter.DoubleToInt64Bits(par);
            Require(parBits == seqBits,
                $"CanonicalSumParallel(threads={threads}) drifted from CanonicalSum: {par:R} (0x{parBits:X16}) vs {seq:R} (0x{seqBits:X16}).");
        }

        // Edge lengths: 0, 1, 2, 3, 4, 5, 7, 1023, 1024, 1025
        foreach (int len in new[] { 0, 1, 2, 3, 4, 5, 7, 1023, 1024, 1025 })
        {
            var slice = data[..len];
            long b1 = BitConverter.DoubleToInt64Bits(DeterministicBinary64.CanonicalSum(slice));
            long b4 = BitConverter.DoubleToInt64Bits(DeterministicBinary64.CanonicalSumParallel(slice, 4));
            Require(b1 == b4, $"CanonicalSumParallel length {len} mismatch.");
        }
    }

    private sealed class SimpleBindingResolver(HashSet<CurveKey> visible) : ICurveBindingResolver
    {
        public CurveKey Resolve(LogicalCurveKey key, ResolvedCalculationContext context) =>
            throw new MarketDataException("curve_binding", "Logical curves are not used in this synthetic test.");
        public void RequireVisible(CurveKey key, ResolvedCalculationContext context)
        {
            if (!visible.Contains(key)) throw new MarketDataException("definition_pin", "Unexpected curve key.");
        }
    }

    private static (PreparedConnectedPortfolioRisk Prepared, ImmutableArray<ConnectedRiskBump> Bumps,
        CurveModel Model, MarketSnapshot Snapshot, ImmutableArray<Instrument> Instruments, ImmutableArray<RiskPosition> Positions,
        ValuationSetup Setup, ConnectedValuation Valuation, ImmutableDictionary<CurveRequest, CurvePointKey> Bindings)
        BuildMultilevelBasisSwapFixture()
    {
        Guid Id(int n) => new Guid(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 9);
        var rev = new DefinitionRevision(Id(1), Id(2));
        var refRev = new ReferenceRevision(Id(3), Id(4));
        ReferenceKey R(string c) => new(refRev, c);
        CurveKey C(string c) => new(rev, c);
        var one = ExactDecimal.Parse("1");
        var negOne = ExactDecimal.Parse("-1");
        var at = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);

        var usd = R("USD");
        var qty = new QuantitySpecification(R("MWh"), R("power"), R("energy"), R("MWh"), R("energy"));
        var outQ = new QuoteSpecification(R("outright"), QuoteKind.Outright, usd, qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));
        var basQ = new QuoteSpecification(R("basis"), QuoteKind.Basis, usd, qty.Key, one, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("0.01"), ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));

        const int months = 4;
        const int zoneCount = 3;
        const int pnodePerZone = 4;
        var contracts = new List<MarketContract>();
        var series = new List<MarketSeries>();
        var curves = new List<Curve>();
        var selections = new List<SelectedObservation>();

        int nextId = 2000;
        var hubCks = new ContractKey[months];
        var hubMcs = new MarketContract[months];
        for (int m = 0; m < months; m++)
        {
            var from = new DateOnly(2026, 3, 1).AddMonths(m);
            var to = from.AddMonths(1);
            var exp = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            var ck = new ContractKey(rev, Id(nextId++));
            var mc = new MarketContract(ck, ContractKind.Forward, from, to, exp, null);
            hubCks[m] = ck; hubMcs[m] = mc;
            contracts.Add(mc);
            var sk = new SeriesKey(rev, Id(nextId++));
            series.Add(new MarketSeries(sk, ck, outQ.Key, null));
            selections.Add(new SelectedObservation(new InputKey(sk, InputUse.Variable),
                new MarketObservation(new ObservationKey(rev.CatalogId, Id(nextId++)), sk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse((42.5m + m * 1.25m).ToString(CultureInfo.InvariantCulture)))));
        }
        var hubCurve = new Curve(C("hub"), outQ.Key, R("hub"), R("peak"), new(SettlementKind.Index, R("idx_hub"), null),
            CurveRule.Direct, [.. hubCks], [], ObservationRole.TraderMark, R("src"), null);
        curves.Add(hubCurve);

        var pnodeCurves = new List<(CurveKey Curve, ContractKey[] Cks, MarketContract[] Mcs, SeriesKey[] Sks, string IdxCode)>();
        var rng = new Random(999);
        for (int z = 0; z < zoneCount; z++)
        {
            var zbCks = new ContractKey[months];
            var zoCks = new ContractKey[months];
            var hMaps = new ConstituentMapping[months];
            var bMaps = new ConstituentMapping[months];
            for (int m = 0; m < months; m++)
            {
                var from = new DateOnly(2026, 3, 1).AddMonths(m);
                var to = from.AddMonths(1);
                var exp = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
                var bck = new ContractKey(rev, Id(nextId++));
                var ock = new ContractKey(rev, Id(nextId++));
                zbCks[m] = bck; zoCks[m] = ock;
                contracts.Add(new MarketContract(bck, ContractKind.Forward, from, to, exp, null));
                contracts.Add(new MarketContract(ock, ContractKind.Forward, from, to, exp, null));
                var bsk = new SeriesKey(rev, Id(nextId++));
                var osk = new SeriesKey(rev, Id(nextId++));
                series.Add(new MarketSeries(bsk, bck, basQ.Key, null));
                series.Add(new MarketSeries(osk, ock, outQ.Key, null));
                var bVal = Math.Round((rng.NextDouble() - 0.5) * 6.0, 2);
                selections.Add(new SelectedObservation(new InputKey(bsk, InputUse.Variable),
                    new MarketObservation(new ObservationKey(rev.CatalogId, Id(nextId++)), bsk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse(bVal.ToString("F2", CultureInfo.InvariantCulture)))));
                hMaps[m] = new ConstituentMapping(ock, hubCks[m]);
                bMaps[m] = new ConstituentMapping(ock, bck);
            }
            var zBas = new Curve(C($"zone_bas_{z}"), basQ.Key, R($"z_{z}"), R("peak"), new(SettlementKind.IndexDifference, R($"idx_z_{z}"), R("idx_hub")),
                CurveRule.Direct, [.. zbCks], [], ObservationRole.TraderMark, R("src"), null);
            var zOut = new Curve(C($"zone_{z}"), outQ.Key, R($"z_{z}"), R("peak"), new(SettlementKind.Index, R($"idx_z_{z}"), null),
                CurveRule.Add, [.. zoCks],
                [new CurveInput(InputSlot.Base, hubCurve.Key, SourceExpiryRule.RequireLive, [.. hMaps]),
                 new CurveInput(InputSlot.Spread, zBas.Key, SourceExpiryRule.RequireLive, [.. bMaps])], null, null, null);
            curves.Add(zBas); curves.Add(zOut);

            for (int p = 0; p < pnodePerZone; p++)
            {
                var pbCks = new ContractKey[months];
                var poCks = new ContractKey[months];
                var poMcs = new MarketContract[months];
                var poSks = new SeriesKey[months];
                var zMaps = new ConstituentMapping[months];
                var pMaps = new ConstituentMapping[months];
                for (int m = 0; m < months; m++)
                {
                    var from = new DateOnly(2026, 3, 1).AddMonths(m);
                    var to = from.AddMonths(1);
                    var exp = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
                    var bck = new ContractKey(rev, Id(nextId++));
                    var ock = new ContractKey(rev, Id(nextId++));
                    var omc = new MarketContract(ock, ContractKind.Forward, from, to, exp, null);
                    pbCks[m] = bck; poCks[m] = ock; poMcs[m] = omc;
                    contracts.Add(new MarketContract(bck, ContractKind.Forward, from, to, exp, null));
                    contracts.Add(omc);
                    var bsk = new SeriesKey(rev, Id(nextId++));
                    var osk = new SeriesKey(rev, Id(nextId++));
                    poSks[m] = osk;
                    series.Add(new MarketSeries(bsk, bck, basQ.Key, null));
                    series.Add(new MarketSeries(osk, ock, outQ.Key, null));
                    var bVal = Math.Round((rng.NextDouble() - 0.5) * 10.0, 2);
                    selections.Add(new SelectedObservation(new InputKey(bsk, InputUse.Variable),
                        new MarketObservation(new ObservationKey(rev.CatalogId, Id(nextId++)), bsk, R("src"), ObservationRole.TraderMark, PublicationState.Final, at, ExactDecimal.Parse(bVal.ToString("F2", CultureInfo.InvariantCulture)))));
                    zMaps[m] = new ConstituentMapping(ock, zoCks[m]);
                    pMaps[m] = new ConstituentMapping(ock, bck);
                }
                var idxCode = $"idx_p_{z}_{p}";
                var pBas = new Curve(C($"pnode_bas_{z}_{p}"), basQ.Key, R($"p_{z}_{p}"), R("peak"), new(SettlementKind.IndexDifference, R(idxCode), R($"idx_z_{z}")),
                    CurveRule.Direct, [.. pbCks], [], ObservationRole.TraderMark, R("src"), null);
                var pOut = new Curve(C($"pnode_{z}_{p}"), outQ.Key, R($"p_{z}_{p}"), R("peak"), new(SettlementKind.Index, R(idxCode), null),
                    CurveRule.Add, [.. poCks],
                    [new CurveInput(InputSlot.Base, zOut.Key, SourceExpiryRule.RequireLive, [.. zMaps]),
                     new CurveInput(InputSlot.Spread, pBas.Key, SourceExpiryRule.RequireLive, [.. pMaps])], null, null, null);
                curves.Add(pBas); curves.Add(pOut);
                pnodeCurves.Add((pOut.Key, poCks, poMcs, poSks, idxCode));
            }
        }

        var model = new CurveModel(rev, refRev, [qty], [outQ, basQ], [.. contracts], [.. curves], [], [], [.. series]);
        var snapshot = new MarketSnapshot(Id(99), rev, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [.. selections]);

        var cal = new CalendarDefinition(R("cal"), new(2026, 1, 1), new(2028, 1, 1), 0, [], CalendarDefinition.Implementation);
        var floatCalPolicy = SideCalendarPolicy.UseOne(cal, true, true, true);
        var fixedCalPolicy = SideCalendarPolicy.UseOne(cal, true, false, true);
        var unitQty = new Quantity(one, qty.Key);
        var books = new[] { Id(501), Id(502), Id(503) };

        var instruments = new List<Instrument>();
        var positions = new List<RiskPosition>();
        var requests = new HashSet<CurveRequest>();

        // Create both floating/floating FTR spread obligations and fixed/floating swaps across 3 books
        for (int t = 0; t < 48; t++)
        {
            var srcNode = pnodeCurves[t % pnodeCurves.Count];
            var snkNode = pnodeCurves[(t * 5 + 3) % pnodeCurves.Count];
            if (srcNode.Curve == snkNode.Curve) snkNode = pnodeCurves[(t + 1) % pnodeCurves.Count];
            int m = t % months;
            var from = new DateOnly(2026, 3, 1).AddMonths(m);
            var to = from.AddMonths(1);
            var payAt = new DateTimeOffset(to.AddDays(15).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            var fixAt = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

            var snkReq = new CurveRequest(snkNode.Curve, snkNode.Cks[m]);
            requests.Add(snkReq);
            var snkIdx = R(snkNode.IdxCode);
            var snkSide = new FloatingSide(Id(nextId++), PriceSettlementSelection.CurveTarget(snkIdx), outQ, unitQty,
                from, to, [new(snkIdx, outQ.Key, from, to, fixAt, snkNode.Sks[m], R("src"), IndexFixing.SupportedImplementation)], payAt, FloatingAveraging.MonthlyIndexPrice,
                [new(snkReq, snkNode.Mcs[m])], FloatingSide.IndexedImplementation, floatCalPolicy);

            Side firstSide;
            if ((t % 5) == 0)
            {
                firstSide = new FixedSide(Id(nextId++), new UnitPrice(ExactDecimal.Parse((40 + t % 7).ToString(CultureInfo.InvariantCulture)), outQ),
                    unitQty, from, to, payAt, FixedSide.Implementation, outQ, fixedCalPolicy);
            }
            else
            {
                var srcReq = new CurveRequest(srcNode.Curve, srcNode.Cks[m]);
                requests.Add(srcReq);
                var srcIdx = R(srcNode.IdxCode);
                firstSide = new FloatingSide(Id(nextId++), PriceSettlementSelection.CurveTarget(srcIdx), outQ, unitQty,
                    from, to, [new(srcIdx, outQ.Key, from, to, fixAt, srcNode.Sks[m], R("src"), IndexFixing.SupportedImplementation)], payAt, FloatingAveraging.MonthlyIndexPrice,
                    [new(srcReq, srcNode.Mcs[m])], FloatingSide.IndexedImplementation, floatCalPolicy);
            }

            var inst = new FinancialSwapInstrument(Id(nextId++), [new(firstSide, negOne), new(snkSide, one)], FinancialSwapInstrument.Implementation, discounting: true);
            instruments.Add(inst);
            var posQty = new Quantity(ExactDecimal.Parse((25 + (t % 9) * 13.5m).ToString(CultureInfo.InvariantCulture)), qty.Key);
            positions.Add(new RiskPosition(Id(nextId++), Id(nextId++), books[t % books.Length], inst.Id, posQty,
                new UnitMoney(new Money(default, usd), qty.Key), new Money(default, usd)));
        }

        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(ExactDecimal.Parse("0.985"), DiscountFactorSource.Explicit));
        var portfolio = new ValuationPortfolio([.. instruments], [.. positions], setup);

        var ctx = new ResolvedCalculationContext(Id(80), "p48a-basis", at, at, at, at);
        var reqArr = requests.ToImmutableArray();
        var exported = model.Compile(snapshot, reqArr, false, ctx);
        var roots = reqArr.Select(r => exported.Points[(r, InputUse.Variable)]).ToImmutableArray();
        var plan = ConnectedCurves.Compile(exported.Definitions, roots, ctx,
            new SimpleBindingResolver(exported.Definitions.Select(d => d.Key).ToHashSet()));
        var baseScenario = ConnectedScenario.Base(plan);
        var valuation = ConnectedValuation.Prepare(baseScenario, snapshot);
        var bindings = reqArr.ToImmutableDictionary(r => r, r => exported.Points[(r, InputUse.Variable)]);
        var authority = model.Build(snapshot, []);
        var prepared = RiskEngine.PrepareConnected(valuation, bindings, [portfolio], authority);

        // Bump hub + several zone/pnode basis quotes across months
        var bumpList = ImmutableArray.CreateBuilder<ConnectedRiskBump>();
        bumpList.Add(new(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(hubCurve.Key, hubCks[0]), PriceUnit.FromQuote(outQ), ExactDecimal.Parse("0.05"), ConnectedRiskBump.Convention));
        bumpList.Add(new(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(hubCurve.Key, hubCks[1]), PriceUnit.FromQuote(outQ), ExactDecimal.Parse("0.05"), ConnectedRiskBump.Convention));
        foreach (var factor in prepared.Factors.Take(8))
        {
            var curveKey = factor.Curves[0];
            if (curveKey == hubCurve.Key && (factor.Contract == hubCks[0] || factor.Contract == hubCks[1])) continue;
            bumpList.Add(new(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(curveKey, factor.Contract), factor.Unit, ExactDecimal.Parse("0.05"), ConnectedRiskBump.Convention));
        }

        return (prepared, bumpList.ToImmutable(), model, snapshot, [.. instruments], [.. positions], setup, valuation, bindings);
    }

    private static void CheckMultilevelBasisSwapPortfolioOracleAndDeterminism()
    {
        var f = BuildMultilevelBasisSwapFixture();

        // Oracle: exact rational repricing
        var exact = RiskEngine.CalculateExact(f.Prepared, f.Bumps, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var bin1 = RiskEngine.CalculateBinary64(f.Prepared, f.Bumps, DeterministicBinary64.PolicyId, maxDegreeOfParallelism: 1);

        Require(bin1.Receipt.NumericalPolicy == DeterministicBinary64.PolicyId, "Receipt NumericalPolicy mismatch.");
        Require(bin1.Receipt.ReductionPolicy == DeterministicBinary64.ReductionPolicyId, "Receipt ReductionPolicy mismatch.");
        Require(bin1.Groups.Length == exact.Groups.Length && bin1.Groups.Length == 1, "Expected 1 group.");

        var eGroup = exact.Groups[0];
        var bGroup = bin1.Groups[0];
        Require(bGroup.BaseValues.Length == eGroup.BaseValues.Length, "Book count mismatch.");
        for (int i = 0; i < eGroup.BaseValues.Length; i++)
        {
            Require(bGroup.BaseValues[i].BookId == eGroup.BaseValues[i].BookId, "Canonical book ordering mismatch.");
            var expectedBase = DeterministicBinary64.FromRatio(eGroup.BaseValues[i].Value.Ratio);
            RequireClose(bGroup.BaseValues[i].Value, expectedBase, 1e-10, 1e-12, $"Base PV book {i}");
        }

        Require(bGroup.Factors.Length == eGroup.Factors.Length, "Factor count mismatch.");
        int directionalPairs = 0;
        for (int k = 0; k < eGroup.Factors.Length; k++)
        {
            var ef = eGroup.Factors[k];
            var bf = bGroup.Factors[k];
            for (int b = 0; b < ef.Totals.Length; b++)
            {
                var et = ef.Totals[b].Values;
                var bt = bf.Totals[b].Diagnostic;
                var exactDelta = DeterministicBinary64.FromRatio(et.Delta.Value.Ratio);
                RequireClose(bt.Base, DeterministicBinary64.FromRatio(et.Base.Ratio), 1e-10, 1e-12, $"Factor {k} Book {b} Base");
                RequireClose(bt.UpPnl, DeterministicBinary64.FromRatio(et.UpPnl.Ratio), 1e-10, 1e-12, $"Factor {k} Book {b} UpPnl");
                RequireClose(bt.DownPnl, DeterministicBinary64.FromRatio(et.DownPnl.Ratio), 1e-10, 1e-12, $"Factor {k} Book {b} DownPnl");
                RequireClose(bt.Delta, exactDelta, 1e-10, 1e-11, $"Factor {k} Book {b} Delta");
                RequireClose(bt.Gamma, 0.0, 1e-7, 1e-11, $"Factor {k} Book {b} Linear Gamma");
                if (et.Delta.Value.Ratio != SignedRatio.Zero)
                {
                    Require(!bt.CancellationWarning, $"Healthy 0.05 bump should not warn on directional Factor {k} Book {b} (lost {bt.DeltaDigitsLost:F2} digits).");
                    directionalPairs++;
                }
            }
        }
        Require(directionalPairs >= 10, $"Expected >= 10 directional (factor, book) pairs; found {directionalPairs}.");

        // H1: GraphWork on every factor and total run must match CalculateExact's lazy-post-evaluation GraphWork exactly
        Require(bin1.GraphWork == exact.GraphWork,
            $"GraphWork mismatch: binary64={bin1.GraphWork}, exact={exact.GraphWork}.");
        for (int k = 0; k < eGroup.Factors.Length; k++)
        {
            Require(bGroup.Factors[k].UpWork.Graph == eGroup.Factors[k].UpWork.Graph &&
                    bGroup.Factors[k].DownWork.Graph == eGroup.Factors[k].DownWork.Graph,
                $"Factor {k} UpWork/DownWork GraphWork mismatch vs CalculateExact.");
        }

        // Bit-for-bit determinism across 1, 2, 4, 8 threads
        foreach (int threads in new[] { 2, 4, 8 })
        {
            var binT = RiskEngine.CalculateBinary64(f.Prepared, f.Bumps, DeterministicBinary64.PolicyId, maxDegreeOfParallelism: threads);
            RequireBitIdenticalRuns(bin1, binT, $"threads={threads}");
        }

        // Bit-for-bit determinism across 5 random permutations of input positions
        var rng = new Random(424242);
        var authority = f.Model.Build(f.Snapshot, []);
        for (int perm = 0; perm < 5; perm++)
        {
            var shuffled = f.Positions.OrderBy(_ => rng.Next()).ToImmutableArray();
            var permPortfolio = new ValuationPortfolio(f.Instruments, shuffled, f.Setup);
            var permPrepared = RiskEngine.PrepareConnected(f.Valuation, f.Bindings, [permPortfolio], authority);
            var binPerm = RiskEngine.CalculateBinary64(permPrepared, f.Bumps, DeterministicBinary64.PolicyId, maxDegreeOfParallelism: 4);
            RequireBitIdenticalRuns(bin1, binPerm, $"permutation={perm}");
        }
    }

    private static void RequireBitIdenticalRuns(Binary64GroupedRiskRun a, Binary64GroupedRiskRun b, string label)
    {
        var ga = a.Groups[0]; var gb = b.Groups[0];
        for (int i = 0; i < ga.BaseValues.Length; i++)
            Require(BitConverter.DoubleToInt64Bits(ga.BaseValues[i].Value) == BitConverter.DoubleToInt64Bits(gb.BaseValues[i].Value),
                $"Base PV bit drift for {label} book {i}.");
        for (int k = 0; k < ga.Factors.Length; k++)
        {
            var fa = ga.Factors[k]; var fb = gb.Factors[k];
            for (int j = 0; j < fa.Totals.Length; j++)
            {
                var da = fa.Totals[j].Diagnostic; var db = fb.Totals[j].Diagnostic;
                Require(BitConverter.DoubleToInt64Bits(da.Base) == BitConverter.DoubleToInt64Bits(db.Base) &&
                        BitConverter.DoubleToInt64Bits(da.Up) == BitConverter.DoubleToInt64Bits(db.Up) &&
                        BitConverter.DoubleToInt64Bits(da.Down) == BitConverter.DoubleToInt64Bits(db.Down) &&
                        BitConverter.DoubleToInt64Bits(da.UpPnl) == BitConverter.DoubleToInt64Bits(db.UpPnl) &&
                        BitConverter.DoubleToInt64Bits(da.DownPnl) == BitConverter.DoubleToInt64Bits(db.DownPnl) &&
                        BitConverter.DoubleToInt64Bits(da.Delta) == BitConverter.DoubleToInt64Bits(db.Delta) &&
                        BitConverter.DoubleToInt64Bits(da.Gamma) == BitConverter.DoubleToInt64Bits(db.Gamma),
                    $"Factor {k} Book {j} bit drift for {label}.");
            }
        }
    }

    private static (PreparedConnectedPortfolioRisk Prepared, ImmutableArray<ConnectedRiskBump> Bumps) PrepareConnectedFor(
        CurveModel model, MarketSnapshot snapshot, ImmutableArray<CurveRequest> requests, ValuationPortfolio portfolio, ExactDecimal bumpSize)
    {
        var ctx = new ResolvedCalculationContext(Guid.NewGuid(), "p48a-connected", snapshot.ValuationAt, snapshot.ValuationAt, snapshot.MarketCutoff, snapshot.ValuationAt);
        var exported = model.Compile(snapshot, requests, false, ctx);
        var roots = requests.Select(r => exported.Points[(r, InputUse.Variable)]).ToImmutableArray();
        var plan = ConnectedCurves.Compile(exported.Definitions, roots, ctx,
            new SimpleBindingResolver(exported.Definitions.Select(d => d.Key).ToHashSet()));
        var val = ConnectedValuation.Prepare(ConnectedScenario.Base(plan), snapshot);
        var bindings = requests.ToImmutableDictionary(r => r, r => exported.Points[(r, InputUse.Variable)]);
        var authority = model.Build(snapshot, []);
        var prepared = RiskEngine.PrepareConnected(val, bindings, [portfolio], authority);
        var bumps = prepared.Factors
            .Select(factor => new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(factor.Curves[0], factor.Contract), factor.Unit, bumpSize, ConnectedRiskBump.Convention))
            .ToImmutableArray();
        return (prepared, bumps);
    }

    private static void CheckEuropeanOptionAndHeatRateCallPortfolioOracles()
    {
        // 1. HeatRateCallInstrument portfolio oracle: CalculateBinary64 vs CalculateExact
        var strip = new HeatRateCallChecks.Strip();
        var hrco = strip.Instrument();
        var hrcoPortfolio = strip.Portfolio(hrco, "25");
        var (preparedHrco, hrcoBumps) = PrepareConnectedFor(strip.Model, strip.Snapshot, [strip.Power, strip.Fuel], hrcoPortfolio, ExactDecimal.Parse("0.25"));

        var exactHrco = RiskEngine.CalculateExact(preparedHrco, hrcoBumps, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var binHrco = RiskEngine.CalculateBinary64(preparedHrco, hrcoBumps, DeterministicBinary64.PolicyId, maxDegreeOfParallelism: 2);
        RequireClose(binHrco.Groups[0].BaseValues[0].Value,
            DeterministicBinary64.FromRatio(exactHrco.Groups[0].BaseValues[0].Value.Ratio), 1e-9, 1e-11, "HRCO Base PV");
        for (int k = 0; k < exactHrco.Groups[0].Factors.Length; k++)
        {
            var et = exactHrco.Groups[0].Factors[k].Totals[0].Values;
            var bt = binHrco.Groups[0].Factors[k].Totals[0].Diagnostic;
            RequireClose(bt.Delta, DeterministicBinary64.FromRatio(et.Delta.Value.Ratio), 1e-8, 1e-9, $"HRCO Factor {k} Delta");
            RequireClose(bt.Gamma, DeterministicBinary64.FromRatio(et.Gamma.Value.Ratio), 1e-7, 1e-7, $"HRCO Factor {k} Gamma");
        }

        // 2. European FuturesOptionInstrument portfolio oracle: CalculateBinary64 vs CalculateExact
        var optMarket = new FuturesOptionChecks.OptionMarket();
        var optSnapshot = optMarket.Snapshot();
        var optModel = optMarket.Model();
        var euOption = optMarket.EuropeanOption(11);
        var euPolicy = OptionNumericalPolicies.Require(OptionNumericalPolicies.Black76);
        var euDiscount = new ExplicitDiscounting(ExactDecimal.Parse("0.995"), DiscountFactorSource.Explicit);
        var optReqs = FuturesOptionPricing.Requests(optModel, euOption.Series, FuturesOptionPricing.DailySettlement);
        var euBinding = FuturesOptionPricing.Prepare(euOption, optModel.Build(optSnapshot, [optReqs.Underlying, optReqs.Settlement]),
            optSnapshot, euDiscount, FuturesOptionPricing.DailySettlement, euPolicy, false, default);
        var euSetup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, euDiscount)
        {
            OptionBindings = ImmutableDictionary<Guid, FuturesOptionMarketBinding>.Empty.Add(euOption.Id, euBinding)
        };
        var euPortfolio = ValuationPortfolio.FromTrades([FuturesOptionChecks.OptionMarket.Holding(1, 1, euOption, "10")], euSetup);
        var (euPrepared, euBumps) = PrepareConnectedFor(optModel, optSnapshot, [euBinding.Underlying], euPortfolio, ExactDecimal.Parse("0.01"));

        var exactEu = RiskEngine.CalculateExact(euPrepared, euBumps, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var binEu = RiskEngine.CalculateBinary64(euPrepared, euBumps, DeterministicBinary64.PolicyId, maxDegreeOfParallelism: 2);
        RequireClose(binEu.Groups[0].BaseValues[0].Value,
            DeterministicBinary64.FromRatio(exactEu.Groups[0].BaseValues[0].Value.Ratio), 1e-8, 1e-11, "European Option Base PV");
        var euEt = exactEu.Groups[0].Factors[0].Totals[0].Values;
        var euBt = binEu.Groups[0].Factors[0].Totals[0].Diagnostic;
        RequireClose(euBt.Delta, DeterministicBinary64.FromRatio(euEt.Delta.Value.Ratio), 1e-7, 1e-8, "European Option Delta");
        RequireClose(euBt.Gamma, DeterministicBinary64.FromRatio(euEt.Gamma.Value.Ratio), 1e-5, 1e-5, "European Option Gamma");
    }

    private static void CheckRefusalsAndCancellationDiagnostics()
    {
        var f = BuildMultilevelBasisSwapFixture();

        // 1. Policy refusals: never silently fall back or substitute
        Reject("unsupported_numerical_policy",
            () => _ = RiskEngine.CalculateBinary64(f.Prepared, f.Bumps, RiskEngine.ExactNumericalPolicy),
            "CalculateBinary64 with exact policy");
        Reject("unsupported_numerical_policy",
            () => _ = RiskEngine.CalculateBinary64(f.Prepared, f.Bumps, ""),
            "CalculateBinary64 with empty policy");
        Reject("unsupported_numerical_policy",
            () => _ = RiskEngine.CalculateBinary64(f.Prepared, f.Bumps, "unknown_policy_v1"),
            "CalculateBinary64 with unknown policy");
        Reject("risk_policy",
            () => _ = RiskEngine.CalculateExact(f.Prepared, f.Bumps, DeterministicBinary64.PolicyId),
            "CalculateExact with deterministic_binary64_v1");

        // 2. Unsupported instrument refusal: American option MUST refuse with unsupported_numerical_policy (NO silent fallback!)
        var amMarket = new FuturesOptionChecks.OptionMarket();
        var amSnapshot = amMarket.Snapshot();
        var amModel = amMarket.Model();
        var amOption = amMarket.Option(11);
        var amPolicy = OptionNumericalPolicies.Require(OptionNumericalPolicies.CoxRossRubinstein);
        var amDiscount = new ExplicitDiscounting(ExactDecimal.Parse("0.995"), DiscountFactorSource.Explicit);
        var amReqs = FuturesOptionPricing.Requests(amModel, amOption.Series, FuturesOptionPricing.DailySettlement);
        var amBinding = FuturesOptionPricing.Prepare(amOption, amModel.Build(amSnapshot, [amReqs.Underlying, amReqs.Settlement]),
            amSnapshot, amDiscount, FuturesOptionPricing.DailySettlement, amPolicy, false, default);
        var amSetup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, amDiscount)
        {
            OptionBindings = ImmutableDictionary<Guid, FuturesOptionMarketBinding>.Empty.Add(amOption.Id, amBinding)
        };
        var amPortfolio = ValuationPortfolio.FromTrades([FuturesOptionChecks.OptionMarket.Holding(2, 1, amOption, "5")], amSetup);
        var (amPrepared, _) = PrepareConnectedFor(amModel, amSnapshot, [amBinding.Underlying], amPortfolio, ExactDecimal.Parse("0.01"));

        Reject("unsupported_numerical_policy",
            () => _ = RiskEngine.CalculateBinary64(amPrepared, [], DeterministicBinary64.PolicyId),
            "CalculateBinary64 with American tree option");

        // 3. Non-finite / overflow refusals
        Reject("numeric_overflow", () => _ = DeterministicBinary64.CanonicalSum([1.0, double.NaN]), "CanonicalSum(NaN)");
        Reject("numeric_overflow", () => _ = DeterministicBinary64.CanonicalSum([1e308, 1e308]), "CanonicalSum overflow");
        var parallelBad = new double[2048];
        parallelBad[1500] = double.NaN;
        Reject("numeric_overflow", () => _ = DeterministicBinary64.CanonicalSumParallel(parallelBad, 4), "CanonicalSumParallel(NaN)");
        Reject("numeric_overflow", () => _ = DeterministicBinary64.FiniteDifferenceCheck(double.NaN, 1.0, 1.0, 0.01), "FD NaN");
        Reject("numeric_division", () => _ = DeterministicBinary64.FiniteDifferenceCheck(100.0, 101.0, 99.0, 0.0), "FD zero bump");
        Reject("numeric_division", () => _ = DeterministicBinary64.FiniteDifferenceCheck(100.0, 101.0, 99.0, -0.01), "FD negative bump");
        Reject("numeric_overflow", () => _ = DeterministicBinary64.BachelierOptionPrice(OptionRight.Call, double.PositiveInfinity, 0.0, 1.0, 1.0, 1.0), "Bachelier +Inf");
        Reject("spread_option_inputs", () => _ = DeterministicBinary64.KirkSpreadCallPrice(-1.0, 10.0, 1.0, 0.2, 0.2, 0.5, 1.0, 0.99), "Kirk negative long");

        // 4. Finite-difference cancellation diagnostics
        var healthy = DeterministicBinary64.FiniteDifferenceCheck(1000.0, 1001.0, 999.0, 0.01);
        Require(!healthy.CancellationWarning && healthy.WarningReason is null, "Healthy bump must not trigger cancellation warning.");
        RequireClose(healthy.Delta, 100.0, 1e-12, 1e-12, "Healthy Delta");
        RequireClose(healthy.Gamma, 0.0, 1e-12, 1e-12, "Healthy Gamma");

        var tinyBumpDiag = DeterministicBinary64.FiniteDifferenceCheck(1000.0, 1000.0 + 1e-9, 1000.0 - 1e-9, 1e-10);
        Require(tinyBumpDiag.CancellationWarning, "Tiny bump losing ~11.7 digits must set CancellationWarning = true.");
        Require(tinyBumpDiag.DeltaDigitsLost > 10.0 && tinyBumpDiag.RelativeStepDigitsLost > 10.0,
            $"Expected > 10 digits lost; got {tinyBumpDiag.DeltaDigitsLost:F2}.");
        Require(!string.IsNullOrWhiteSpace(tinyBumpDiag.WarningReason), "Cancellation warning must include a plain operational reason.");

        // Unaffected factor (exact zero move) must NOT emit a false cancellation warning
        var unaffected = DeterministicBinary64.FiniteDifferenceCheck(1_000_000.0, 1_000_000.0, 1_000_000.0, 0.01);
        Require(!unaffected.CancellationWarning && unaffected.Delta == 0.0 && unaffected.Gamma == 0.0,
            "Unaffected factor with exact zero move must not trigger cancellation warning.");

        // Portfolio-level cancellation diagnostic trigger with tiny bump 1e-12
        var tinyTarget = f.Bumps[0].Target;
        var tinyPortfolioBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote,
            tinyTarget, f.Bumps[0].Unit, ExactDecimal.Parse("0.000000000001"), ConnectedRiskBump.Convention);
        var tinyRun = RiskEngine.CalculateBinary64(f.Prepared, [tinyPortfolioBump], DeterministicBinary64.PolicyId);
        Require(tinyRun.Groups[0].Factors[0].HasCancellationWarning,
            "Tiny 1e-12 portfolio bump must surface HasCancellationWarning on the factor.");
    }

    private sealed class CustomDiscounting(Func<ImmutableArray<SidePaymentKey>, MarketSnapshot, ImmutableArray<SidePaymentFactor>> resolve) : ISideDiscounting
    {
        public ImmutableArray<SidePaymentFactor> Resolve(ImmutableArray<SidePaymentKey> payments, MarketSnapshot snapshot) => resolve(payments, snapshot);
    }

    private static void CheckAdversarialHardeningRegressions()
    {
        var f = BuildMultilevelBasisSwapFixture();

        // H2a: authority == null for floating swap terms MUST refuse with side_market_inputs (no silent bypass of PeriodPriceSelector.Admit)
        var noAuthPortfolio = new ValuationPortfolio(f.Instruments, f.Positions, f.Setup);
        var noAuthPrepared = RiskEngine.PrepareConnected(f.Valuation, f.Bindings, [noAuthPortfolio], authority: null);
        Reject("side_market_inputs",
            () => _ = RiskEngine.CalculateBinary64(noAuthPrepared, [], DeterministicBinary64.PolicyId),
            "H2: swap binary64 with null authority");

        // H2b: Full SidePaymentSchedule.ResolveFactors validation (duplicate keys, missing/wrong keys, bad source, Undiscounted != 1, CurrencyDefault w/o RateDefinition, PaymentDay on non-payment day)
        var singleSwap = (FinancialSwapInstrument)f.Instruments[0];
        var singlePos = f.Positions.First(p => p.ValuationId == singleSwap.Id);
        var authority = f.Model.Build(f.Snapshot, []);
        var badProviders = new (string Label, ISideDiscounting Provider)[]
        {
            ("duplicate payment keys", new CustomDiscounting((keys, snap) =>
                [..keys.Select(_ => new SidePaymentFactor(keys[0], ExactDecimal.Parse("0.985"), snap, DiscountFactorSource.Explicit)),
                 new SidePaymentFactor(keys[0], ExactDecimal.Parse("0.985"), snap, DiscountFactorSource.Explicit)])),
            ("missing/wrong payment key", new CustomDiscounting((keys, snap) =>
                [..keys.Select(k => new SidePaymentFactor(k with { Ordinal = k.Ordinal + 99 }, ExactDecimal.Parse("0.985"), snap, DiscountFactorSource.Explicit))])),
            ("undefined DiscountFactorSource", new CustomDiscounting((keys, snap) =>
                [..keys.Select(k => new SidePaymentFactor(k, ExactDecimal.Parse("0.985"), snap, (DiscountFactorSource)99))])),
            ("Undiscounted with factor != 1", new CustomDiscounting((keys, snap) =>
                [..keys.Select(k => new SidePaymentFactor(k, ExactDecimal.Parse("0.99"), snap, DiscountFactorSource.Undiscounted))])),
            ("CurrencyDefault without RateDefinition", new CustomDiscounting((keys, snap) =>
                [..keys.Select(k => new SidePaymentFactor(k, ExactDecimal.Parse("0.985"), snap, DiscountFactorSource.CurrencyDefault))])),
            ("PaymentDay on future non-payment day", new CustomDiscounting((keys, snap) =>
                [..keys.Select(k => new SidePaymentFactor(k, ExactDecimal.Parse("1"), snap, DiscountFactorSource.PaymentDay))]))
        };
        foreach (var (label, provider) in badProviders)
        {
            var badSetup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, provider);
            var badPortfolio = new ValuationPortfolio([singleSwap], [singlePos], badSetup);
            var badPrepared = RiskEngine.PrepareConnected(f.Valuation, f.Bindings, [badPortfolio], authority);
            Reject("side_payment_factors",
                () => _ = RiskEngine.CalculateBinary64(badPrepared, [], DeterministicBinary64.PolicyId),
                $"H2: bad SidePaymentFactor ({label})");
        }

        // H3a: European IntrinsicFallback option parity vs CalculateExact AND futures <= 0 refusal
        var fbMarket = new FuturesOptionChecks.OptionMarket();
        var fbSnapshot = fbMarket.Snapshot();
        var fbModel = fbMarket.Model();
        var fbOption = fbMarket.EuropeanOption(15); // call struck at 2, settles at 0.999 with F=3 -> discounted fallback
        var euPolicy = OptionNumericalPolicies.Require(OptionNumericalPolicies.Black76);
        var fbDiscount = new ExplicitDiscounting(ExactDecimal.Parse("0.9995"), DiscountFactorSource.Explicit);
        var fbReqs = FuturesOptionPricing.Requests(fbModel, fbOption.Series, FuturesOptionPricing.DailySettlement);
        var fbBinding = FuturesOptionPricing.Prepare(fbOption, fbModel.Build(fbSnapshot, [fbReqs.Underlying, fbReqs.Settlement]),
            fbSnapshot, fbDiscount, FuturesOptionPricing.DailySettlement, euPolicy, fallbackDeclared: true, default);
        Require(fbBinding.Calibration is IntrinsicFallback, "Expected IntrinsicFallback calibration for option 15.");
        var fbSetup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, fbDiscount)
        {
            OptionBindings = ImmutableDictionary<Guid, FuturesOptionMarketBinding>.Empty.Add(fbOption.Id, fbBinding)
        };
        var fbPortfolio = ValuationPortfolio.FromTrades([FuturesOptionChecks.OptionMarket.Holding(1, 1, fbOption, "1")], fbSetup);
        var (fbPrepared, fbBumps) = PrepareConnectedFor(fbModel, fbSnapshot, [fbBinding.Underlying], fbPortfolio, ExactDecimal.Parse("1.25"));
        var exactFb = RiskEngine.CalculateExact(fbPrepared, fbBumps, RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var binFb = RiskEngine.CalculateBinary64(fbPrepared, fbBumps, DeterministicBinary64.PolicyId);
        RequireClose(binFb.Groups[0].BaseValues[0].Value, DeterministicBinary64.FromRatio(exactFb.Groups[0].BaseValues[0].Value.Ratio), 1e-9, 1e-12, "H3 IntrinsicFallback Base PV");
        RequireClose(binFb.Groups[0].Factors[0].Totals[0].Diagnostic.Delta, DeterministicBinary64.FromRatio(exactFb.Groups[0].Factors[0].Totals[0].Values.Delta.Value.Ratio), 1e-8, 1e-11, "H3 IntrinsicFallback Delta");
        RequireClose(binFb.Groups[0].Factors[0].Totals[0].Diagnostic.Gamma, DeterministicBinary64.FromRatio(exactFb.Groups[0].Factors[0].Totals[0].Values.Gamma.Value.Ratio), 1e-8, 1e-11, "H3 IntrinsicFallback Gamma");

        // Bumping F=3 by 3.0 drives down-scenario futures to 0.0 (inside quote domain [0, ...]) -> MUST refuse with option_inputs
        var zeroFuturesBump = fbBumps[0] with { Size = ExactDecimal.Parse("3") };
        Reject("option_inputs",
            () => _ = RiskEngine.CalculateBinary64(fbPrepared, [zeroFuturesBump], DeterministicBinary64.PolicyId),
            "H3: IntrinsicFallback non-positive futures refusal");

        // H3b: Unsupported DayCount policy refused explicitly (no silent act/365 default)
        var badDayCountPolicy = euPolicy with { DayCount = "act_360_v1" };
        var badDcBinding = new FuturesOptionMarketBinding(fbBinding.Id, fbBinding.Instrument, fbBinding.Underlying, fbBinding.Settlement,
            fbBinding.ObservationRole, fbBinding.Calibration, fbBinding.BaseFutures, fbBinding.BaseSettlement, fbBinding.DiscountToExpiry,
            badDayCountPolicy, fbBinding.SnapshotId) { Discounting = fbDiscount };
        var badDcSetup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, fbDiscount)
        {
            OptionBindings = ImmutableDictionary<Guid, FuturesOptionMarketBinding>.Empty.Add(fbOption.Id, badDcBinding)
        };
        var badDcPortfolio = ValuationPortfolio.FromTrades([FuturesOptionChecks.OptionMarket.Holding(1, 1, fbOption, "1")], badDcSetup);
        var (badDcPrepared, _) = PrepareConnectedFor(fbModel, fbSnapshot, [fbBinding.Underlying], badDcPortfolio, ExactDecimal.Parse("0.01"));
        Reject("unsupported_numerical_policy",
            () => _ = RiskEngine.CalculateBinary64(badDcPrepared, [], DeterministicBinary64.PolicyId),
            "H3: unsupported DayCount refusal");

        // H3c: Drifted DiscountToExpiry during CalculateBinary64 refused with option_context (both compile-time Binding() and runtime Discount() guards)
        int driftAfter = int.MaxValue;
        int discCalls = 0;
        var driftingDisc = new CustomDiscounting((keys, snap) =>
        {
            var n = Interlocked.Increment(ref discCalls);
            var val = n > driftAfter ? ExactDecimal.Parse("0.95") : ExactDecimal.Parse("0.9995");
            return [..keys.Select(k => new SidePaymentFactor(k, val, snap, DiscountFactorSource.Explicit))];
        });
        var badDiscBinding = fbBinding with { Discounting = driftingDisc };
        var badDiscSetup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, driftingDisc)
        {
            OptionBindings = ImmutableDictionary<Guid, FuturesOptionMarketBinding>.Empty.Add(fbOption.Id, badDiscBinding)
        };
        var badDiscPortfolio = ValuationPortfolio.FromTrades([FuturesOptionChecks.OptionMarket.Holding(1, 1, fbOption, "1")], badDiscSetup);
        var (badDiscPrepared, _) = PrepareConnectedFor(fbModel, fbSnapshot, [fbBinding.Underlying], badDiscPortfolio, ExactDecimal.Parse("0.01"));
        // 1) Immediate drift caught by CompileBinary64 -> Binding()
        driftAfter = discCalls;
        Reject("option_context",
            () => _ = RiskEngine.CalculateBinary64(badDiscPrepared, [], DeterministicBinary64.PolicyId),
            "H3: compile-time mismatched DiscountToExpiry refusal");
        // 2) Drift after CompileBinary64 Binding() (1st call) caught by runtime market.Discount() guard (2nd call)
        driftAfter = discCalls + 1;
        Reject("option_context",
            () => _ = RiskEngine.CalculateBinary64(badDiscPrepared, [], DeterministicBinary64.PolicyId),
            "H3: runtime mismatched DiscountToExpiry refusal");

        // H4: Intermediate overflow refusals + extreme LogRatio underflow/overflow fallback
        Reject("numeric_overflow",
            () => _ = DeterministicBinary64.BachelierOptionPrice(OptionRight.Call, -1e308, 1e308, 1.0, 1.0, 1.0),
            "H4: Bachelier signedMoneyness overflow");
        Reject("numeric_overflow",
            () => _ = DeterministicBinary64.BachelierOptionPrice(OptionRight.Call, 10.0, 10.0, 1e308, 4.0, 1.0),
            "H4: Bachelier stdDev overflow");
        Reject("numeric_overflow",
            () => _ = DeterministicBinary64.KirkSpreadCallPrice(1e308, 1e308, 1e308, 0.2, 0.2, 0.5, 1.0, 1.0),
            "H4: Kirk floor overflow");
        var b76HugeRatio = DeterministicBinary64.Black76Price(OptionRight.Call, 1e300, 1e-200, 0.2, 1.0, 1.0);
        Require(double.IsFinite(b76HugeRatio) && b76HugeRatio == 1e300, $"H4: Black76 extreme high ratio expected 1e300; got {b76HugeRatio:R}.");
        var b76TinyRatio = DeterministicBinary64.Black76Price(OptionRight.Put, 1e-200, 1e300, 0.2, 1.0, 1.0);
        Require(double.IsFinite(b76TinyRatio) && b76TinyRatio == 1e300, $"H4: Black76 extreme low ratio expected 1e300; got {b76TinyRatio:R}.");
        var kirkHugeRatio = DeterministicBinary64.KirkSpreadCallPrice(1e300, 1e-200, 0.0, 0.2, 0.2, 0.5, 1.0, 1.0);
        Require(double.IsFinite(kirkHugeRatio) && kirkHugeRatio == 1e300, $"H4: Kirk extreme high ratio expected 1e300; got {kirkHugeRatio:R}.");

        // M1: StickyMoneynessModel + WithLayer parity against CalculateExact
        var (smPrepared, smBump, smSurfaceId) = VolSurfaceStickyMoneynessChecks.CreateEuropeanStickyMoneynessScenario();
        var smLayerShift = new CurveShift(smBump.Coordinate, smBump.Target, smBump.Unit, ExactDecimal.Parse("0.15"), CurveShift.ParentAdditive);
        var smVolShift = new VolatilityShift(smSurfaceId, ExactDecimal.Parse("0.02"), VolatilityShift.ParentAdditive) { ParallelSurface = true };
        var smStressed = RiskEngine.WithLayer(smPrepared, [smLayerShift], null, [smVolShift]);
        var exactSm = RiskEngine.CalculateExact(smStressed, [smBump], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Books);
        var binSm = RiskEngine.CalculateBinary64(smStressed, [smBump], DeterministicBinary64.PolicyId, maxDegreeOfParallelism: 2);
        RequireClose(binSm.Groups[0].BaseValues[0].Value, DeterministicBinary64.FromRatio(exactSm.Groups[0].BaseValues[0].Value.Ratio), 1e-7, 1e-10, "M1 StickyMoneyness WithLayer Base PV");
        RequireClose(binSm.Groups[0].Factors[0].Totals[0].Diagnostic.Delta, DeterministicBinary64.FromRatio(exactSm.Groups[0].Factors[0].Totals[0].Values.Delta.Value.Ratio), 1e-6, 1e-8, "M1 StickyMoneyness WithLayer Delta");
        RequireClose(binSm.Groups[0].Factors[0].Totals[0].Diagnostic.Gamma, DeterministicBinary64.FromRatio(exactSm.Groups[0].Factors[0].Totals[0].Values.Gamma.Value.Ratio), 1e-5, 1e-5, "M1 StickyMoneyness WithLayer Gamma");

        // M2: Cancellation threading and multi-fault parallel lowest-index determinism
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        bool sumCancelled = false;
        try { _ = DeterministicBinary64.CanonicalSumParallel(new double[2048], 4, cts.Token); }
        catch (OperationCanceledException) { sumCancelled = true; }
        Require(sumCancelled, "M2: CanonicalSumParallel must honor CancellationToken.");

        bool riskCancelled = false;
        try { _ = RiskEngine.CalculateBinary64(f.Prepared, f.Bumps, DeterministicBinary64.PolicyId, cts.Token, maxDegreeOfParallelism: 4); }
        catch (OperationCanceledException) { riskCancelled = true; }
        Require(riskCancelled, "M2: CalculateBinary64 must honor CancellationToken.");

        // M2: Deterministic lowest-index exception even when higher indices fail earlier in wall-clock time
        for (int trial = 0; trial < 12; trial++)
        {
            string? code = null;
            try
            {
                DeterministicBinary64.RunParallelDeterministic(8, 4, CancellationToken.None, i =>
                {
                    if (i == 2)
                    {
                        Thread.SpinWait(50_000);
                        throw new MarketDataException("err_idx_2", "lowest failing index");
                    }
                    if (i == 5) throw new MarketDataException("err_idx_5", "higher failing index 5");
                    if (i == 7) throw new MarketDataException("err_idx_7", "higher failing index 7");
                });
            }
            catch (MarketDataException e) { code = e.Code; }
            Require(code == "err_idx_2", $"M2: RunParallelDeterministic must deterministically rethrow lowest index 'err_idx_2'; got '{code}'.");
        }

        // Multi-fault parallel lowest-index determinism in CanonicalSumParallel (block 1 = NaN, block 3 = +Inf)
        var multiBad = new double[4096];
        multiBad[1500] = double.NaN;
        multiBad[3500] = double.PositiveInfinity;
        string? seqMsg = null;
        try { _ = DeterministicBinary64.CanonicalSumParallel(multiBad, 1); } catch (MarketDataException e) { seqMsg = $"{e.Code}:{e.Message}"; }
        Require(seqMsg is not null, "Expected sequential multi-fault exception.");
        for (int trial = 0; trial < 8; trial++)
        {
            string? parMsg = null;
            try { _ = DeterministicBinary64.CanonicalSumParallel(multiBad, 4); } catch (MarketDataException e) { parMsg = $"{e.Code}:{e.Message}"; }
            Require(parMsg == seqMsg, $"M2: multi-fault parallel exception drifted: '{parMsg}' vs '{seqMsg}'.");
        }

        // Multi-fault portfolio risk: two European options where option A fails on expired/negative-futures at index 0
        // and option B fails on non-positive futures at index 1; assert 1-thread and 4-thread report identical lowest-index error.
        var optMkt2 = new FuturesOptionChecks.OptionMarket();
        var optSnap2 = optMkt2.Snapshot();
        var optMod2 = optMkt2.Model();
        var optA = optMkt2.EuropeanOption(11);
        var optB = optMkt2.EuropeanOption(15);
        var reqA = FuturesOptionPricing.Requests(optMod2, optA.Series, FuturesOptionPricing.DailySettlement);
        var reqB = FuturesOptionPricing.Requests(optMod2, optB.Series, FuturesOptionPricing.DailySettlement);
        var disc2 = new ExplicitDiscounting(ExactDecimal.Parse("0.9995"), DiscountFactorSource.Explicit);
        var bindA = FuturesOptionPricing.Prepare(optA, optMod2.Build(optSnap2, [reqA.Underlying, reqA.Settlement]), optSnap2, disc2, FuturesOptionPricing.DailySettlement, euPolicy, true, default);
        var bindB = FuturesOptionPricing.Prepare(optB, optMod2.Build(optSnap2, [reqB.Underlying, reqB.Settlement]), optSnap2, disc2, FuturesOptionPricing.DailySettlement, euPolicy, true, default);
        var setup2 = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, disc2)
        {
            OptionBindings = ImmutableDictionary<Guid, FuturesOptionMarketBinding>.Empty.Add(optA.Id, bindA).Add(optB.Id, bindB)
        };
        var port2 = ValuationPortfolio.FromTrades([
            FuturesOptionChecks.OptionMarket.Holding(1, 1, optA, "1"),
            FuturesOptionChecks.OptionMarket.Holding(2, 2, optB, "1")], setup2);
        var (prep2, bumps2) = PrepareConnectedFor(optMod2, optSnap2, [bindA.Underlying], port2, ExactDecimal.Parse("3"));
        string? riskSeqErr = null;
        try { _ = RiskEngine.CalculateBinary64(prep2, bumps2, DeterministicBinary64.PolicyId, maxDegreeOfParallelism: 1); }
        catch (MarketDataException e) { riskSeqErr = $"{e.Code}:{e.Message}"; }
        Require(riskSeqErr is not null, "Expected sequential multi-fault portfolio exception.");
        for (int trial = 0; trial < 8; trial++)
        {
            string? riskParErr = null;
            try { _ = RiskEngine.CalculateBinary64(prep2, bumps2, DeterministicBinary64.PolicyId, maxDegreeOfParallelism: 4); }
            catch (MarketDataException e) { riskParErr = $"{e.Code}:{e.Message}"; }
            Require(riskParErr == riskSeqErr, $"M2: multi-fault parallel portfolio exception drifted: '{riskParErr}' vs '{riskSeqErr}'.");
        }

        // M3: Overflow-free FiniteDifferenceCheck ratio + total cancellation detection on affected books
        var extremeFd = DeterministicBinary64.FiniteDifferenceCheck(1e300, 1e-300, -1e-300, 1.0);
        Require(double.IsFinite(extremeFd.DeltaDigitsLost) && extremeFd.DeltaDigitsLost > 500.0 && extremeFd.CancellationWarning,
            $"M3: extreme FD ratio must not overflow and must warn; got DeltaDigitsLost={extremeFd.DeltaDigitsLost:R}.");

        var totalCancelAffected = DeterministicBinary64.FiniteDifferenceCheck(1000.0, 1000.0, 1000.0, 1e-18, inputsChanged: true);
        Require(totalCancelAffected.CancellationWarning && totalCancelAffected.DeltaDigitsLost >= 16.0,
            "M3: total cancellation on an affected non-zero book must set CancellationWarning = true.");

        var zeroUnaffected = DeterministicBinary64.FiniteDifferenceCheck(1000.0, 1000.0, 1000.0, 0.01, inputsChanged: false);
        Require(!zeroUnaffected.CancellationWarning && zeroUnaffected.DeltaDigitsLost == 0.0,
            "M3: unaffected book with exact zero move must remain CancellationWarning = false.");

        // Portfolio total cancellation at 1e-18 bump: affected books round to identical up==base==down -> MUST warn!
        var totalCancelBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote,
            f.Bumps[0].Target, f.Bumps[0].Unit, ExactDecimal.Parse("0.000000000000000001"), ConnectedRiskBump.Convention);
        var totalCancelRun = RiskEngine.CalculateBinary64(f.Prepared, [totalCancelBump], DeterministicBinary64.PolicyId);
        Require(totalCancelRun.Groups[0].Factors[0].HasCancellationWarning,
            "M3: 1e-18 portfolio bump causing total cancellation on affected books must surface HasCancellationWarning.");
    }
}
