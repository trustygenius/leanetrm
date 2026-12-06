using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace OpenEtrm.MarketData;

public sealed record EncodedCurveGridSlab(
    ImmutableArray<byte> Payload,
    ImmutableArray<byte> PayloadSha256,
    int QuotedCount);

public sealed class CurveGridSlab
{
    private readonly byte[] validityMask;
    private readonly long[] valuesI64E6;

    internal CurveGridSlab(
        int nodeCount,
        int tenorCount,
        int quotedCount,
        ImmutableArray<byte> gridHash,
        ImmutableArray<byte> payloadSha256,
        byte[] validityMask,
        long[] valuesI64E6)
    {
        NodeCount = nodeCount;
        TenorCount = tenorCount;
        QuotedCount = quotedCount;
        GridHash = gridHash;
        PayloadSha256 = payloadSha256;
        this.validityMask = validityMask;
        this.valuesI64E6 = valuesI64E6;
    }

    public int NodeCount { get; }
    public int TenorCount { get; }
    public int PointCount => NodeCount * TenorCount;
    public int QuotedCount { get; }
    public ImmutableArray<byte> GridHash { get; }
    public ImmutableArray<byte> PayloadSha256 { get; }
    public ReadOnlySpan<byte> ValidityMask => validityMask;
    public ReadOnlySpan<long> RawValuesI64E6 => valuesI64E6;

    private int PointIndex(int nodeIndex, int tenorIndex)
    {
        if ((uint)nodeIndex >= (uint)NodeCount)
            throw new ArgumentOutOfRangeException(nameof(nodeIndex), nodeIndex, $"Node index must be in [0, {NodeCount}).");
        if ((uint)tenorIndex >= (uint)TenorCount)
            throw new ArgumentOutOfRangeException(nameof(tenorIndex), tenorIndex, $"Tenor index must be in [0, {TenorCount}).");
        return nodeIndex * TenorCount + tenorIndex;
    }

    public bool IsQuoted(int nodeIndex, int tenorIndex)
    {
        var idx = PointIndex(nodeIndex, tenorIndex);
        return (validityMask[idx >> 3] & (1 << (idx & 7))) != 0;
    }

    public bool TryGetScaledValue(int nodeIndex, int tenorIndex, out long scaledValue)
    {
        var idx = PointIndex(nodeIndex, tenorIndex);
        if ((validityMask[idx >> 3] & (1 << (idx & 7))) == 0)
        {
            scaledValue = 0;
            return false;
        }
        scaledValue = valuesI64E6[idx];
        return true;
    }

    public long GetScaledValue(int nodeIndex, int tenorIndex)
    {
        if (!TryGetScaledValue(nodeIndex, tenorIndex, out var scaled))
            throw new MarketDataException("missing_grid_mark",
                $"Curve grid point ({nodeIndex}, {tenorIndex}) is explicitly absent from slab.");
        return scaled;
    }

    public bool TryGetExactDecimal(int nodeIndex, int tenorIndex, out ExactDecimal value)
    {
        if (!TryGetScaledValue(nodeIndex, tenorIndex, out var scaled))
        {
            value = default;
            return false;
        }
        value = ExactDecimal.FromScaled((BigInteger)scaled * CurveGridSlabCodec.ExactDecimalSubScale);
        return true;
    }

    public ExactDecimal GetExactDecimal(int nodeIndex, int tenorIndex)
    {
        var scaled = GetScaledValue(nodeIndex, tenorIndex);
        return ExactDecimal.FromScaled((BigInteger)scaled * CurveGridSlabCodec.ExactDecimalSubScale);
    }
}

/// <summary>
/// Binary codec for Proposal P48B packed FTR curve-grid slabs (<c>ftr_slab_i64e6_v1</c>).
/// Layout: 64-byte aligned little-endian header (<c>OETRMG01</c>), explicit LSB-first validity
/// bitmask (<c>ceil(N*T/8)</c> bytes), and contiguous row-major <c>int64</c> values scaled by 10^-6.
/// Absent points carry bit 0 and a canonical zero slot and always raise <c>missing_grid_mark</c>
/// when dereferenced (never silently defaulting to zero).
/// </summary>
public static class CurveGridSlabCodec
{
    public const string PayloadFormat = "ftr_slab_i64e6_v1";
    public const string TopologyFormat = "ftr_topology_v1";
    public const int HeaderLength = 64;
    public const int ScaleExponent = -6;
    public const long ScaleFactor = 1_000_000L;
    internal const long ExactDecimalSubScale = 1_000_000_000_000L; // 10^18 / 10^6
    public const int MaxNodeCount = 200_000;
    public const int MaxTenorCount = 240;
    public const int MaxPointCount = 10_000_000;

    private static ReadOnlySpan<byte> Magic => "OETRMG01"u8;

    public static byte[] ComputeSha256(ReadOnlySpan<byte> data) => SHA256.HashData(data);

    public static byte[] ComputeGridLayoutHash(ReadOnlySpan<byte> topologyPayload)
    {
        if (topologyPayload.IsEmpty)
            throw new MarketDataException("curve_grid_topology", "Curve grid topology payload cannot be empty.");
        return SHA256.HashData(topologyPayload);
    }

    public static int ExpectedPayloadLength(int nodeCount, int tenorCount)
    {
        var pointCount = ValidateBounds(nodeCount, tenorCount);
        var maskLength = (pointCount + 7) / 8;
        return checked(HeaderLength + maskLength + pointCount * sizeof(long));
    }

    public static byte[] Encode(int nodeCount, int tenorCount, ReadOnlySpan<byte> gridHash, ReadOnlySpan<ExactDecimal?> values) =>
        EncodeExactDecimalBytes(nodeCount, tenorCount, gridHash, values, out _);

    public static EncodedCurveGridSlab EncodeWithDigest(
        int nodeCount,
        int tenorCount,
        ReadOnlySpan<byte> gridHash,
        ReadOnlySpan<ExactDecimal?> values)
    {
        var payload = EncodeExactDecimalBytes(nodeCount, tenorCount, gridHash, values, out var quotedCount);
        var sha = SHA256.HashData(payload);
        return new EncodedCurveGridSlab(
            ImmutableCollectionsMarshal.AsImmutableArray(payload),
            ImmutableCollectionsMarshal.AsImmutableArray(sha),
            quotedCount);
    }

    private static byte[] EncodeExactDecimalBytes(
        int nodeCount,
        int tenorCount,
        ReadOnlySpan<byte> gridHash,
        ReadOnlySpan<ExactDecimal?> values,
        out int quotedCount)
    {
        var pointCount = ValidateBounds(nodeCount, tenorCount);
        RequireHash32(gridHash, "curve_grid_slab_grid_hash", "Grid layout hash must be exactly 32 bytes.");
        if (values.Length != pointCount)
            throw new MarketDataException("curve_grid_slab_length",
                $"Expected {pointCount} curve grid values for ({nodeCount} x {tenorCount}), received {values.Length}.");

        var maskLength = (pointCount + 7) / 8;
        var payload = new byte[HeaderLength + maskLength + pointCount * sizeof(long)];
        WriteHeader(payload, nodeCount, tenorCount, gridHash);

        var maskSpan = payload.AsSpan(HeaderLength, maskLength);
        var valueBytes = payload.AsSpan(HeaderLength + maskLength);
        quotedCount = 0;

        for (int i = 0; i < pointCount; i++)
        {
            if (values[i] is not { } dec)
                continue;

            var quotient = BigInteger.DivRem(dec.ScaledValue, ExactDecimalSubScale, out var remainder);
            if (!remainder.IsZero)
                throw new MarketDataException("precision_loss",
                    "Curve grid slab ftr_slab_i64e6_v1 accepts at most 6 fractional digits without rounding.");
            if (quotient < long.MinValue || quotient > long.MaxValue)
                throw new MarketDataException("numeric_range",
                    "Curve grid slab value exceeds signed 64-bit 10^-6 range.");

            maskSpan[i >> 3] |= (byte)(1 << (i & 7));
            BinaryPrimitives.WriteInt64LittleEndian(valueBytes.Slice(i * sizeof(long), sizeof(long)), (long)quotient);
            quotedCount++;
        }

        return payload;
    }

    public static byte[] Encode(
        int nodeCount,
        int tenorCount,
        ReadOnlySpan<byte> gridHash,
        ReadOnlySpan<byte> validityMask,
        ReadOnlySpan<long> scaledValuesI64E6) =>
        EncodeRawBytes(nodeCount, tenorCount, gridHash, validityMask, scaledValuesI64E6, out _);

    public static EncodedCurveGridSlab EncodeWithDigest(
        int nodeCount,
        int tenorCount,
        ReadOnlySpan<byte> gridHash,
        ReadOnlySpan<byte> validityMask,
        ReadOnlySpan<long> scaledValuesI64E6)
    {
        var payload = EncodeRawBytes(nodeCount, tenorCount, gridHash, validityMask, scaledValuesI64E6, out var quotedCount);
        var sha = SHA256.HashData(payload);
        return new EncodedCurveGridSlab(
            ImmutableCollectionsMarshal.AsImmutableArray(payload),
            ImmutableCollectionsMarshal.AsImmutableArray(sha),
            quotedCount);
    }

    private static byte[] EncodeRawBytes(
        int nodeCount,
        int tenorCount,
        ReadOnlySpan<byte> gridHash,
        ReadOnlySpan<byte> validityMask,
        ReadOnlySpan<long> scaledValuesI64E6,
        out int quotedCount)
    {
        var pointCount = ValidateBounds(nodeCount, tenorCount);
        RequireHash32(gridHash, "curve_grid_slab_grid_hash", "Grid layout hash must be exactly 32 bytes.");
        var maskLength = (pointCount + 7) / 8;
        if (validityMask.Length != maskLength)
            throw new MarketDataException("curve_grid_slab_mask",
                $"Validity bitmask must be exactly {maskLength} bytes for {pointCount} points.");
        if (scaledValuesI64E6.Length != pointCount)
            throw new MarketDataException("curve_grid_slab_length",
                $"Expected {pointCount} scaled int64 values, received {scaledValuesI64E6.Length}.");

        quotedCount = ValidateMaskAndAbsentSlots(pointCount, validityMask, scaledValuesI64E6);

        var payload = new byte[HeaderLength + maskLength + pointCount * sizeof(long)];
        WriteHeader(payload, nodeCount, tenorCount, gridHash);
        validityMask.CopyTo(payload.AsSpan(HeaderLength, maskLength));

        var valueDest = payload.AsSpan(HeaderLength + maskLength);
        if (BitConverter.IsLittleEndian)
        {
            MemoryMarshal.AsBytes(scaledValuesI64E6).CopyTo(valueDest);
        }
        else
        {
            for (int i = 0; i < pointCount; i++)
                BinaryPrimitives.WriteInt64LittleEndian(valueDest.Slice(i * sizeof(long), sizeof(long)), scaledValuesI64E6[i]);
        }

        return payload;
    }

    public static CurveGridSlab Decode(ReadOnlySpan<byte> payload) =>
        DecodeCore(payload, checkDimensions: false, 0, 0, checkGridHash: false, default, checkPayloadSha256: false, default);

    public static CurveGridSlab Decode(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> expectedGridHash) =>
        DecodeCore(payload, checkDimensions: false, 0, 0, checkGridHash: true, expectedGridHash, checkPayloadSha256: false, default);

    public static CurveGridSlab Decode(
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> expectedGridHash,
        ReadOnlySpan<byte> expectedPayloadSha256) =>
        DecodeCore(payload, checkDimensions: false, 0, 0, checkGridHash: true, expectedGridHash, checkPayloadSha256: true, expectedPayloadSha256);

    public static CurveGridSlab Decode(
        ReadOnlySpan<byte> payload,
        int expectedNodeCount,
        int expectedTenorCount,
        ReadOnlySpan<byte> expectedGridHash) =>
        DecodeCore(payload, checkDimensions: true, expectedNodeCount, expectedTenorCount, checkGridHash: true, expectedGridHash, checkPayloadSha256: false, default);

    public static CurveGridSlab Decode(
        ReadOnlySpan<byte> payload,
        int expectedNodeCount,
        int expectedTenorCount,
        ReadOnlySpan<byte> expectedGridHash,
        ReadOnlySpan<byte> expectedPayloadSha256) =>
        DecodeCore(payload, checkDimensions: true, expectedNodeCount, expectedTenorCount, checkGridHash: true, expectedGridHash, checkPayloadSha256: true, expectedPayloadSha256);

    public static CurveGridSlab DecodeWithDigest(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> expectedPayloadSha256) =>
        DecodeCore(payload, checkDimensions: false, 0, 0, checkGridHash: false, default, checkPayloadSha256: true, expectedPayloadSha256);

    public static CurveGridSlab DecodeWithDigest(
        ReadOnlySpan<byte> payload,
        int expectedNodeCount,
        int expectedTenorCount,
        ReadOnlySpan<byte> expectedPayloadSha256) =>
        DecodeCore(payload, checkDimensions: true, expectedNodeCount, expectedTenorCount, checkGridHash: false, default, checkPayloadSha256: true, expectedPayloadSha256);

    private static CurveGridSlab DecodeCore(
        ReadOnlySpan<byte> payload,
        bool checkDimensions,
        int expectedNodeCount,
        int expectedTenorCount,
        bool checkGridHash,
        ReadOnlySpan<byte> expectedGridHash,
        bool checkPayloadSha256,
        ReadOnlySpan<byte> expectedPayloadSha256)
    {
        if (checkDimensions)
            ValidateBounds(expectedNodeCount, expectedTenorCount);
        if (checkGridHash)
            RequireHash32(expectedGridHash, "curve_grid_slab_grid_hash", "Expected grid layout hash must be exactly 32 bytes.");
        if (checkPayloadSha256)
            RequireHash32(expectedPayloadSha256, "curve_grid_slab_digest", "Expected payload SHA-256 digest must be exactly 32 bytes.");

        if (payload.Length < HeaderLength)
            throw new MarketDataException("curve_grid_slab_length",
                $"Curve grid slab payload must be at least {HeaderLength} bytes.");

        // Always verify payload digest first when supplied so tampered bytes fail immediately.
        var actualSha = SHA256.HashData(payload);
        if (checkPayloadSha256 && !CryptographicOperations.FixedTimeEquals(actualSha, expectedPayloadSha256))
            throw new MarketDataException("curve_grid_slab_digest",
                "Curve grid slab payload failed SHA-256 integrity verification.");

        if (!payload[..8].SequenceEqual(Magic))
            throw new MarketDataException("curve_grid_slab_magic",
                "Curve grid slab header does not begin with OETRMG01.");

        var flags = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(8, 4));
        if (flags != 0u)
            throw new MarketDataException("curve_grid_slab_header",
                $"Unsupported curve grid slab flags 0x{flags:X8}; expected 0.");

        var rawNodes = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(12, 4));
        var rawTenors = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(16, 4));
        var scaleExp = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(20, 4));
        if (scaleExp != ScaleExponent)
            throw new MarketDataException("curve_grid_slab_scale",
                $"Unsupported curve grid slab scale_exp {scaleExp}; expected {ScaleExponent}.");

        for (int i = 56; i < HeaderLength; i++)
        {
            if (payload[i] != 0)
                throw new MarketDataException("curve_grid_slab_header",
                    "Curve grid slab header reserved bytes must be zero.");
        }

        if (rawNodes == 0u || rawNodes > (uint)MaxNodeCount || rawTenors == 0u || rawTenors > (uint)MaxTenorCount)
            throw new MarketDataException("curve_grid_slab_bounds",
                $"Curve grid slab dimensions ({rawNodes} x {rawTenors}) exceed supported bounds.");
        long pointCountLong = (long)rawNodes * rawTenors;
        if (pointCountLong > MaxPointCount)
            throw new MarketDataException("curve_grid_slab_bounds",
                $"Curve grid slab point count {pointCountLong} exceeds maximum {MaxPointCount}.");

        int nodeCount = (int)rawNodes;
        int tenorCount = (int)rawTenors;
        int pointCount = (int)pointCountLong;

        if (checkDimensions && (nodeCount != expectedNodeCount || tenorCount != expectedTenorCount))
            throw new MarketDataException("curve_grid_slab_bounds",
                $"Curve grid slab dimensions ({nodeCount} x {tenorCount}) do not match expected ({expectedNodeCount} x {expectedTenorCount}).");

        var headerGridHash = payload.Slice(24, 32);
        if (checkGridHash && !CryptographicOperations.FixedTimeEquals(headerGridHash, expectedGridHash))
            throw new MarketDataException("curve_grid_slab_grid_hash",
                "Curve grid slab grid_hash does not match the pinned grid topology.");

        int maskLength = (pointCount + 7) / 8;
        long expectedLength = HeaderLength + (long)maskLength + (long)pointCount * sizeof(long);
        if (payload.Length != expectedLength)
            throw new MarketDataException("curve_grid_slab_length",
                $"Curve grid slab length {payload.Length} does not match expected {expectedLength} bytes.");

        var mask = payload.Slice(HeaderLength, maskLength).ToArray();
        var values = new long[pointCount];
        var valueSource = payload.Slice(HeaderLength + maskLength);
        if (BitConverter.IsLittleEndian)
        {
            MemoryMarshal.Cast<byte, long>(valueSource).CopyTo(values);
        }
        else
        {
            for (int i = 0; i < pointCount; i++)
                values[i] = BinaryPrimitives.ReadInt64LittleEndian(valueSource.Slice(i * sizeof(long), sizeof(long)));
        }

        int quotedCount = ValidateMaskAndAbsentSlots(pointCount, mask, values);
        var gridHashCopy = headerGridHash.ToArray();
        return new CurveGridSlab(
            nodeCount,
            tenorCount,
            quotedCount,
            ImmutableCollectionsMarshal.AsImmutableArray(gridHashCopy),
            ImmutableCollectionsMarshal.AsImmutableArray(actualSha),
            mask,
            values);
    }

    private static int ValidateBounds(int nodeCount, int tenorCount)
    {
        if (nodeCount < 1 || nodeCount > MaxNodeCount)
            throw new MarketDataException("curve_grid_slab_bounds",
                $"Node count {nodeCount} must be between 1 and {MaxNodeCount}.");
        if (tenorCount < 1 || tenorCount > MaxTenorCount)
            throw new MarketDataException("curve_grid_slab_bounds",
                $"Tenor count {tenorCount} must be between 1 and {MaxTenorCount}.");
        long total = (long)nodeCount * tenorCount;
        if (total > MaxPointCount)
            throw new MarketDataException("curve_grid_slab_bounds",
                $"Point count {total} exceeds maximum {MaxPointCount}.");
        return (int)total;
    }

    private static void RequireHash32(ReadOnlySpan<byte> hash, string code, string message)
    {
        if (hash.Length != 32)
            throw new MarketDataException(code, message);
    }

    private static void WriteHeader(Span<byte> header, int nodeCount, int tenorCount, ReadOnlySpan<byte> gridHash)
    {
        Magic.CopyTo(header[..8]);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(8, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(12, 4), (uint)nodeCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(16, 4), (uint)tenorCount);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(20, 4), ScaleExponent);
        gridHash.CopyTo(header.Slice(24, 32));
        header.Slice(56, 8).Clear();
    }

    private static int ValidateMaskAndAbsentSlots(int pointCount, ReadOnlySpan<byte> mask, ReadOnlySpan<long> values)
    {
        int fullBytes = pointCount >> 3;
        int remBits = pointCount & 7;
        int quotedCount = 0;

        for (int b = 0; b < fullBytes; b++)
        {
            byte m = mask[b];
            if (m == 0xFF)
            {
                quotedCount += 8;
                continue;
            }
            quotedCount += BitOperations.PopCount(m);
            int baseIdx = b << 3;
            for (int bit = 0; bit < 8; bit++)
            {
                if ((m & (1 << bit)) == 0 && values[baseIdx + bit] != 0L)
                    throw new MarketDataException("curve_grid_slab_mask",
                        $"Explicitly absent curve grid point index {baseIdx + bit} must store canonical zero.");
            }
        }

        if (remBits != 0)
        {
            byte last = mask[fullBytes];
            byte validBitsMask = (byte)((1 << remBits) - 1);
            if ((last & ~validBitsMask) != 0)
                throw new MarketDataException("curve_grid_slab_mask",
                    "Validity bitmask trailing unused bits must be zero.");
            quotedCount += BitOperations.PopCount(last);
            int baseIdx = fullBytes << 3;
            for (int bit = 0; bit < remBits; bit++)
            {
                if ((last & (1 << bit)) == 0 && values[baseIdx + bit] != 0L)
                    throw new MarketDataException("curve_grid_slab_mask",
                        $"Explicitly absent curve grid point index {baseIdx + bit} must store canonical zero.");
            }
        }

        return quotedCount;
    }
}
