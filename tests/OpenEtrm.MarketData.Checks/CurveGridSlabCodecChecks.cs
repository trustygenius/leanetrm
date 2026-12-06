using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OpenEtrm.MarketData;

internal static class CurveGridSlabCodecChecks
{
    public static int Run()
    {
        CheckExactBinaryHeaderAndRoundTrip();
        CheckExplicitAbsenceRefusalAndQuotedZeroDistinction();
        CheckExactDecimalParityPrecisionAndRangeGuards();
        CheckMalformedTruncatedOversizedAndTamperedRefusals();
        CheckLargeFtr20kBy24mEncodeDecodeSanity();
        Console.WriteLine("PASS p48b curve-grid slab codec: header layout, round-trip, explicit absence refusal, ExactDecimal parity, corruption guards and 20k x 24m (480k-pt) encode/decode");
        return 5;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void ExpectMarketError(Action action, string expectedCode, string label)
    {
        try
        {
            action();
        }
        catch (MarketDataException ex) when (ex.Code == expectedCode)
        {
            return;
        }
        catch (MarketDataException ex)
        {
            throw new Exception($"{label}: expected MarketDataException('{expectedCode}'), got '{ex.Code}' ({ex.Message})");
        }
        throw new Exception($"{label}: expected MarketDataException('{expectedCode}'), but succeeded.");
    }

    private static byte[] SyntheticGridHash(string label) =>
        CurveGridSlabCodec.ComputeGridLayoutHash(Encoding.UTF8.GetBytes(label));

    private static void CheckExactBinaryHeaderAndRoundTrip()
    {
        // Independent oracle layout check for 3 nodes x 3 tenors = 9 points (non-byte-aligned mask = 2 bytes).
        const int nodes = 3;
        const int tenors = 3;
        var gridHash = SyntheticGridHash("ftr_topology_v1:synthetic_3x3");
        Require(gridHash.Length == 32, "grid layout hash must be 32 bytes");
        Require(gridHash.AsSpan().SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes("ftr_topology_v1:synthetic_3x3"))),
            "ComputeGridLayoutHash must equal raw SHA-256 of topology payload");

        var values = new ExactDecimal?[]
        {
            ExactDecimal.Parse("42.125"),        // (0,0) ->  42_125_000
            ExactDecimal.Parse("-15.000001"),    // (0,1) -> -15_000_001
            ExactDecimal.Parse("0"),             // (0,2) ->           0 (quoted!)
            null,                                // (1,0) -> absent
            ExactDecimal.Parse("123456.789012"), // (1,1) -> 123_456_789_012
            null,                                // (1,2) -> absent
            ExactDecimal.Parse("-0.000001"),     // (2,0) ->          -1
            ExactDecimal.Parse("0.000001"),      // (2,1) ->           1
            ExactDecimal.Parse("999.5")          // (2,2) -> 999_500_000
        };

        var encoded = CurveGridSlabCodec.EncodeWithDigest(nodes, tenors, gridHash, values);
        var bytes = encoded.Payload.ToArray();

        // Exact size: 64-byte header + ceil(9/8)=2-byte mask + 9*8=72-byte values = 138 bytes.
        Require(bytes.Length == 64 + 2 + 72, $"unexpected encoded length: {bytes.Length}");
        Require(encoded.QuotedCount == 7, $"expected 7 quoted points, got {encoded.QuotedCount}");

        // Verify raw header bytes independently against spec §3.2.
        Require(Encoding.ASCII.GetString(bytes, 0, 8) == "OETRMG01", "magic mismatch");
        Require(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8, 4)) == 0u, "flags must be 0");
        Require(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12, 4)) == 3u, "node_count LE mismatch");
        Require(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16, 4)) == 3u, "tenor_count LE mismatch");
        Require(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(20, 4)) == -6, "scale_exp LE mismatch");
        Require(bytes.AsSpan(24, 32).SequenceEqual(gridHash), "grid_hash[32] offset 24..55 mismatch");
        for (int i = 56; i < 64; i++)
            Require(bytes[i] == 0, $"reserved byte {i} must be zero");

        // Verify bitmask independently: points 0,1,2,4,6,7,8 quoted -> byte0 = 0b1101_0111 = 0xD7, byte1 = 0b0000_0001 = 0x01.
        Require(bytes[64] == 0xD7, $"mask byte 0 expected 0xD7, got 0x{bytes[64]:X2}");
        Require(bytes[65] == 0x01, $"mask byte 1 expected 0x01, got 0x{bytes[65]:X2}");

        // Verify raw int64 LE values at offset 66.
        long[] expectedScaled =
        [
            42_125_000L, -15_000_001L, 0L,
            0L, 123_456_789_012L, 0L,
            -1L, 1L, 999_500_000L
        ];
        for (int i = 0; i < expectedScaled.Length; i++)
        {
            var actual = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(66 + i * 8, 8));
            Require(actual == expectedScaled[i], $"raw i64 slot {i} expected {expectedScaled[i]}, got {actual}");
        }

        // Verify SHA-256 digest independently.
        var independentSha = SHA256.HashData(bytes);
        Require(encoded.PayloadSha256.AsSpan().SequenceEqual(independentSha), "payload SHA-256 mismatch");

        // Decode with expected dimensions, gridHash and payloadSha256 verification.
        var decoded = CurveGridSlabCodec.Decode(encoded.Payload.AsSpan(), nodes, tenors, gridHash, independentSha);
        Require(decoded.NodeCount == nodes && decoded.TenorCount == tenors && decoded.PointCount == 9, "decoded shape mismatch");
        Require(decoded.QuotedCount == 7, "decoded quoted count mismatch");
        Require(decoded.GridHash.AsSpan().SequenceEqual(gridHash), "decoded grid hash mismatch");
        Require(decoded.PayloadSha256.AsSpan().SequenceEqual(independentSha), "decoded payload digest mismatch");
        Require(decoded.ValidityMask.SequenceEqual(bytes.AsSpan(64, 2)), "ValidityMask span mismatch");
        Require(decoded.RawValuesI64E6.Length == 9, "RawValuesI64E6 length mismatch");

        // Verify raw SoA Encode path produces byte-for-byte identical bytes.
        var reencoded = CurveGridSlabCodec.Encode(nodes, tenors, gridHash, decoded.ValidityMask, decoded.RawValuesI64E6);
        Require(reencoded.AsSpan().SequenceEqual(bytes), "SoA re-encode must be byte-for-byte identical");
    }

    private static void CheckExplicitAbsenceRefusalAndQuotedZeroDistinction()
    {
        var gridHash = SyntheticGridHash("ftr_topology_v1:absence_zero");
        var values = new ExactDecimal?[]
        {
            ExactDecimal.Parse("0"), null,
            null, ExactDecimal.Parse("0.000000")
        };

        var payload = CurveGridSlabCodec.Encode(2, 2, gridHash, values);
        var slab = CurveGridSlabCodec.Decode(payload, gridHash);

        // Quoted zeros must read cleanly as 0.
        Require(slab.IsQuoted(0, 0), "(0,0) quoted zero must be quoted");
        Require(slab.GetScaledValue(0, 0) == 0L, "(0,0) scaled value must be 0");
        Require(slab.GetExactDecimal(0, 0) == ExactDecimal.Parse("0"), "(0,0) ExactDecimal must be 0");
        Require(slab.TryGetScaledValue(1, 1, out var s11) && s11 == 0L, "(1,1) TryGetScaledValue must succeed with 0");
        Require(slab.TryGetExactDecimal(1, 1, out var d11) && d11 == ExactDecimal.Parse("0"), "(1,1) TryGetExactDecimal must succeed with 0");

        // Explicitly absent points must NEVER silently return zero.
        Require(!slab.IsQuoted(0, 1), "(0,1) must be absent");
        Require(!slab.IsQuoted(1, 0), "(1,0) must be absent");
        Require(!slab.TryGetScaledValue(0, 1, out _), "(0,1) TryGetScaledValue must return false");
        Require(!slab.TryGetExactDecimal(1, 0, out _), "(1,0) TryGetExactDecimal must return false");
        ExpectMarketError(() => slab.GetScaledValue(0, 1), "missing_grid_mark", "absent point GetScaledValue");
        ExpectMarketError(() => slab.GetExactDecimal(1, 0), "missing_grid_mark", "absent point GetExactDecimal");

        // Out-of-range coordinates must raise ArgumentOutOfRangeException.
        foreach (var (r, c) in new[] { (-1, 0), (0, -1), (2, 0), (0, 2) })
        {
            bool threw = false;
            try { slab.GetScaledValue(r, c); }
            catch (ArgumentOutOfRangeException) { threw = true; }
            Require(threw, $"out-of-range ({r},{c}) must throw ArgumentOutOfRangeException");
        }
    }

    private static void CheckExactDecimalParityPrecisionAndRangeGuards()
    {
        var gridHash = SyntheticGridHash("ftr_topology_v1:exactness");
        // Extreme representable signed 64-bit values at 10^-6 scale:
        // long.MaxValue =  9_223_372_036_854_775_807 ->  9223372036854.775807
        // long.MinValue = -9_223_372_036_854_775_808 -> -9223372036854.775808
        var extremeText = new[]
        {
            "9223372036854.775807",
            "-9223372036854.775808",
            "0.000001",
            "-0.000001",
            "54.321987",
            "-102.5"
        };
        var input = extremeText.Select(t => (ExactDecimal?)ExactDecimal.Parse(t)).ToArray();
        var payload = CurveGridSlabCodec.Encode(2, 3, gridHash, input);
        var slab = CurveGridSlabCodec.Decode(payload, gridHash);

        for (int n = 0; n < 2; n++)
        {
            for (int t = 0; t < 3; t++)
            {
                int idx = n * 3 + t;
                var decoded = slab.GetExactDecimal(n, t);
                var expected = ExactDecimal.Parse(extremeText[idx]);
                Require(decoded == expected, $"ExactDecimal mismatch at ({n},{t}): got {decoded}, expected {expected}");
                Require(decoded.ToString() == expected.ToString(), $"Canonical string mismatch at ({n},{t})");
            }
        }
        Require(slab.GetScaledValue(0, 0) == long.MaxValue, "long.MaxValue exactness");
        Require(slab.GetScaledValue(0, 1) == long.MinValue, "long.MinValue exactness");

        // 7th fractional digit must fail with precision_loss (no silent rounding!).
        ExpectMarketError(
            () => CurveGridSlabCodec.Encode(1, 1, gridHash, new ExactDecimal?[] { ExactDecimal.Parse("12.3456789") }),
            "precision_loss",
            "7 fractional digits refused");
        ExpectMarketError(
            () => CurveGridSlabCodec.Encode(1, 1, gridHash, new ExactDecimal?[] { ExactDecimal.Parse("-0.0000001") }),
            "precision_loss",
            "negative sub-micro refused");

        // Out-of-int64 range must fail with numeric_range.
        ExpectMarketError(
            () => CurveGridSlabCodec.Encode(1, 1, gridHash, new ExactDecimal?[] { ExactDecimal.Parse("9223372036854.775808") }),
            "numeric_range",
            "above long.MaxValue refused");
        ExpectMarketError(
            () => CurveGridSlabCodec.Encode(1, 1, gridHash, new ExactDecimal?[] { ExactDecimal.Parse("-9223372036854.775809") }),
            "numeric_range",
            "below long.MinValue refused");
    }

    private static void CheckMalformedTruncatedOversizedAndTamperedRefusals()
    {
        var gridHash = SyntheticGridHash("ftr_topology_v1:guards");
        var otherHash = SyntheticGridHash("ftr_topology_v1:other");
        var validEncoded = CurveGridSlabCodec.EncodeWithDigest(2, 3, gridHash, new ExactDecimal?[]
        {
            ExactDecimal.Parse("10"), null, ExactDecimal.Parse("30"),
            ExactDecimal.Parse("40"), ExactDecimal.Parse("50"), null
        });
        var valid = validEncoded.Payload.ToArray();

        // Transposed dimensions (2x3 slab decoded as 3x2) must fail explicitly (H5).
        ExpectMarketError(
            () => CurveGridSlabCodec.Decode(valid, 3, 2, gridHash, validEncoded.PayloadSha256.AsSpan()),
            "curve_grid_slab_bounds",
            "transposed 2x3 slab refused for 3x2 expectation");
        ExpectMarketError(
            () => CurveGridSlabCodec.DecodeWithDigest(valid, 3, 2, validEncoded.PayloadSha256.AsSpan()),
            "curve_grid_slab_bounds",
            "transposed 2x3 slab refused by DecodeWithDigest");

        // Too short (< 64 bytes).
        ExpectMarketError(() => CurveGridSlabCodec.Decode(ReadOnlySpan<byte>.Empty), "curve_grid_slab_length", "empty buffer");
        ExpectMarketError(() => CurveGridSlabCodec.Decode(valid.AsSpan(0, 63)), "curve_grid_slab_length", "63-byte truncated header");

        // Truncated & oversized payloads.
        ExpectMarketError(() => CurveGridSlabCodec.Decode(valid.AsSpan(0, valid.Length - 1)), "curve_grid_slab_length", "truncated by 1 byte");
        var oversized = new byte[valid.Length + 1];
        valid.CopyTo(oversized, 0);
        ExpectMarketError(() => CurveGridSlabCodec.Decode(oversized), "curve_grid_slab_length", "oversized by 1 byte");

        // Bad magic.
        var badMagic = (byte[])valid.Clone();
        badMagic[7] = (byte)'2';
        ExpectMarketError(() => CurveGridSlabCodec.Decode(badMagic), "curve_grid_slab_magic", "bad magic");

        // Non-zero flags.
        var badFlags = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badFlags.AsSpan(8, 4), 1u);
        ExpectMarketError(() => CurveGridSlabCodec.Decode(badFlags), "curve_grid_slab_header", "non-zero flags");

        // Non-zero reserved bytes.
        var badReserved = (byte[])valid.Clone();
        badReserved[63] = 1;
        ExpectMarketError(() => CurveGridSlabCodec.Decode(badReserved), "curve_grid_slab_header", "non-zero reserved");

        // Unsupported scale_exp.
        var badScale = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(badScale.AsSpan(20, 4), -4);
        ExpectMarketError(() => CurveGridSlabCodec.Decode(badScale), "curve_grid_slab_scale", "unsupported scale_exp");

        // Zero or oversized node/tenor bounds (including uint32 overflow attack).
        foreach (var (n, t) in new (uint, uint)[]
        {
            (0u, 1u), (1u, 0u),
            ((uint)(CurveGridSlabCodec.MaxNodeCount + 1), 1u),
            (1u, (uint)(CurveGridSlabCodec.MaxTenorCount + 1)),
            (50_000u, 201u), // 10,050,000 > MaxPointCount (10,000,000)
            (uint.MaxValue, 2u)
        })
        {
            var badBounds = (byte[])valid.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(badBounds.AsSpan(12, 4), n);
            BinaryPrimitives.WriteUInt32LittleEndian(badBounds.AsSpan(16, 4), t);
            ExpectMarketError(() => CurveGridSlabCodec.Decode(badBounds), "curve_grid_slab_bounds", $"bounds ({n},{t})");
        }

        // Expected gridHash mismatch and invalid gridHash length.
        ExpectMarketError(() => CurveGridSlabCodec.Decode(valid, otherHash), "curve_grid_slab_grid_hash", "gridHash mismatch");
        ExpectMarketError(() => CurveGridSlabCodec.Decode(valid, new byte[31]), "curve_grid_slab_grid_hash", "short gridHash");
        ExpectMarketError(() => CurveGridSlabCodec.Encode(1, 1, new byte[31], new ExactDecimal?[] { ExactDecimal.Parse("1") }),
            "curve_grid_slab_grid_hash", "encode short gridHash");

        // Expected payload SHA-256 digest mismatch (tampered value byte).
        var tampered = (byte[])valid.Clone();
        tampered[^1] ^= 0x01;
        ExpectMarketError(() => CurveGridSlabCodec.Decode(tampered, gridHash, validEncoded.PayloadSha256.AsSpan()),
            "curve_grid_slab_digest", "tampered payload SHA-256 mismatch");
        ExpectMarketError(() => CurveGridSlabCodec.Decode(valid, gridHash, new byte[16]),
            "curve_grid_slab_digest", "short expected SHA-256");

        // Non-zero trailing bit in validity bitmask (6 points -> bits 6 and 7 of byte 64 must be 0).
        var badMaskTail = (byte[])valid.Clone();
        badMaskTail[64] |= 0x80;
        ExpectMarketError(() => CurveGridSlabCodec.Decode(badMaskTail, gridHash), "curve_grid_slab_mask", "non-zero mask trailing bit");

        // Non-zero int64 value in an absent slot (point 1 is absent -> bytes at 65 + 1*8).
        var badAbsentSlot = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(badAbsentSlot.AsSpan(65 + 8, 8), 12345L);
        ExpectMarketError(() => CurveGridSlabCodec.Decode(badAbsentSlot, gridHash), "curve_grid_slab_mask", "non-zero value in absent slot");

        // Raw SoA encode rejects non-zero absent slot or bad mask/value array length.
        ExpectMarketError(() => CurveGridSlabCodec.Encode(2, 3, gridHash, new byte[] { 0x01 }, new long[] { 1, 99, 0, 0, 0, 0 }),
            "curve_grid_slab_mask", "raw encode non-zero absent slot");
        ExpectMarketError(() => CurveGridSlabCodec.Encode(2, 3, gridHash, new byte[] { 0xFF }, new long[6]),
            "curve_grid_slab_mask", "raw encode non-zero trailing mask bits");
        ExpectMarketError(() => CurveGridSlabCodec.Encode(2, 3, gridHash, new byte[2], new long[6]),
            "curve_grid_slab_mask", "raw encode wrong mask length");
        ExpectMarketError(() => CurveGridSlabCodec.Encode(2, 3, gridHash, new byte[1], new long[5]),
            "curve_grid_slab_length", "raw encode wrong values length");
    }

    private static void CheckLargeFtr20kBy24mEncodeDecodeSanity()
    {
        const int nodes = 20_000;
        const int tenors = 24;
        const int totalPoints = nodes * tenors; // 480,000 points
        const int maskLength = (totalPoints + 7) / 8; // 60,000 bytes
        const int expectedBytes = 64 + maskLength + totalPoints * 8; // 3,900,064 bytes

        var gridHash = SyntheticGridHash("ftr_topology_v1:iso_20000_x_24");
        var mask = new byte[maskLength];
        var scaled = new long[totalPoints];
        int expectedQuoted = 0;

        for (int n = 0; n < nodes; n++)
        {
            for (int t = 0; t < tenors; t++)
            {
                int idx = n * tenors + t;
                // Make every 101st point explicitly absent (~1% sparsity), every 257th point quoted zero.
                if (idx % 101 == 0)
                    continue;
                mask[idx >> 3] |= (byte)(1 << (idx & 7));
                scaled[idx] = idx % 257 == 0 ? 0L : ((long)(n - 10_000) * 1_000L + t * 125_000L);
                expectedQuoted++;
            }
        }

        var sw = Stopwatch.StartNew();
        var encoded = CurveGridSlabCodec.EncodeWithDigest(nodes, tenors, gridHash, mask, scaled);
        var encodeMs = sw.Elapsed.TotalMilliseconds;

        Require(encoded.Payload.Length == expectedBytes, $"480k-pt payload expected {expectedBytes} B, got {encoded.Payload.Length}");
        Require(encoded.QuotedCount == expectedQuoted, $"480k-pt quoted count mismatch: {encoded.QuotedCount} vs {expectedQuoted}");

        sw.Restart();
        var decoded = CurveGridSlabCodec.Decode(encoded.Payload.AsSpan(), nodes, tenors, gridHash, encoded.PayloadSha256.AsSpan());
        var decodeMs = sw.Elapsed.TotalMilliseconds;

        Require(decoded.NodeCount == nodes && decoded.TenorCount == tenors && decoded.QuotedCount == expectedQuoted,
            "480k-pt decoded metadata mismatch");
        Require(decoded.RawValuesI64E6.SequenceEqual(scaled), "480k-pt raw values mismatch");
        Require(decoded.ValidityMask.SequenceEqual(mask), "480k-pt validity mask mismatch");

        // Spot-check absent, quoted zero, negative congestion node, and last corner.
        ExpectMarketError(() => decoded.GetScaledValue(0, 0), "missing_grid_mark", "480k-pt (0,0) absent");
        Require(decoded.GetScaledValue(0, 1) == -10_000_000L + 125_000L, "480k-pt (0,1) negative value mismatch");
        Require(decoded.GetExactDecimal(0, 1) == ExactDecimal.Parse("-9.875"), "480k-pt (0,1) ExactDecimal mismatch");
        // idx = 257 -> node = 10, tenor = 17 -> quoted 0.
        Require(decoded.IsQuoted(10, 17) && decoded.GetScaledValue(10, 17) == 0L, "480k-pt quoted zero mismatch");
        // Last point: idx = 479,999 (479,999 % 101 != 0 -> quoted).
        Require(decoded.GetScaledValue(19_999, 23) == 9_999_000L + 23L * 125_000L, "480k-pt last corner mismatch");
        Console.WriteLine($"INFO p48b 20k x 24m (480k-pt, {expectedBytes:N0} B): encode={encodeMs:F2} ms, decode+sha256={decodeMs:F2} ms");
    }
}
