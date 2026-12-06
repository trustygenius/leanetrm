using System.Buffers;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using OpenEtrm.MarketData.CustomCurves;

namespace OpenEtrm.MarketData.Calculation;

// Streams canonical UTF-8 JSON directly into SHA-256 via a chunked pooled
// IBufferWriter<byte>, avoiding intermediate anonymous-object trees and byte[].
// Produces 100% byte-identical digests to System.Text.Json default options.
internal sealed class StreamingSha256Json : IBufferWriter<byte>, IDisposable
{
    private const int InitialBufferSize = 4096;
    private const int MaxRetainedBufferSize = 65536;

    [ThreadStatic]
    private static StreamingSha256Json? cached;

    private readonly IncrementalHash hash;
    private readonly Utf8JsonWriter writer;
    private byte[] buffer;

    private StreamingSha256Json()
    {
        hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        buffer = ArrayPool<byte>.Shared.Rent(InitialBufferSize);
        writer = new Utf8JsonWriter(this);
    }

    private bool IsReusable => buffer.Length <= MaxRetainedBufferSize;

    private static StreamingSha256Json Rent()
    {
        var instance = cached;
        if (instance is not null)
        {
            cached = null;
            instance.writer.Reset(instance);
            return instance;
        }
        return new StreamingSha256Json();
    }

    private void Return(bool clean)
    {
        if (clean && cached is null && IsReusable)
        {
            cached = this;
            return;
        }
        Dispose();
    }

    public void Dispose()
    {
        writer.Dispose();
        hash.Dispose();
        var buf = buffer;
        buffer = [];
        if (buf.Length > 0) ArrayPool<byte>.Shared.Return(buf);
    }

    public void Advance(int count)
    {
        if ((uint)count > (uint)buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
        if (count > 0) hash.AppendData(buffer, 0, count);
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return buffer.AsMemory();
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return buffer.AsSpan();
    }

    private void EnsureCapacity(int sizeHint)
    {
        if (sizeHint <= buffer.Length) return;
        var next = ArrayPool<byte>.Shared.Rent(sizeHint);
        ArrayPool<byte>.Shared.Return(buffer);
        buffer = next;
    }

    internal static string HashHex<TState>(TState state, Action<Utf8JsonWriter, TState> write)
    {
        var hasher = Rent();
        var clean = false;
        try
        {
            write(hasher.writer, state);
            hasher.writer.Flush();
            Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
            hasher.hash.GetHashAndReset(digest);
            clean = true;
            return Convert.ToHexStringLower(digest);
        }
        finally
        {
            hasher.Return(clean);
        }
    }

    internal static Guid HashGuid<TState>(TState state, Action<Utf8JsonWriter, TState> write)
    {
        var hasher = Rent();
        var clean = false;
        try
        {
            write(hasher.writer, state);
            hasher.writer.Flush();
            Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
            hasher.hash.GetHashAndReset(digest);
            clean = true;
            return new Guid(digest[..16]);
        }
        finally
        {
            hasher.Return(clean);
        }
    }

    internal static void WriteDateTimeOffset(Utf8JsonWriter w, ReadOnlySpan<byte> name, DateTimeOffset value, bool escapeOffset)
    {
        if (!escapeOffset)
        {
            w.WriteString(name, value);
            return;
        }
        Span<byte> buf = stackalloc byte[33];
        if (!System.Buffers.Text.Utf8Formatter.TryFormat(value, buf, out var written, 'O'))
            throw new InvalidOperationException("Failed to format DateTimeOffset.");
        // Trim trailing fractional zeros identically to Utf8JsonWriter.WriteStringValue(DateTimeOffset):
        // 'O' format is YYYY-MM-DDTHH:MM:SS.fffffff+HH:MM (len 33, dot at 19, offset at 27..33).
        var fracEnd = 27;
        while (fracEnd > 20 && buf[fracEnd - 1] == (byte)'0') fracEnd--;
        if (fracEnd == 20) fracEnd = 19; // drop '.' when all 7 fractional digits are zero
        var offsetLen = written - 27;
        if (fracEnd < 27) buf.Slice(27, offsetLen).CopyTo(buf[fracEnd..]);
        w.WriteString(name, buf[..(fracEnd + offsetLen)]);
    }

    internal static void WriteDateOnly(Utf8JsonWriter w, ReadOnlySpan<byte> name, DateOnly value)
    {
        Span<byte> buf = stackalloc byte[10];
        FormatDateOnly(value, buf);
        w.WriteString(name, buf);
    }

    internal static void WriteDateOnlyValue(Utf8JsonWriter w, DateOnly value)
    {
        Span<byte> buf = stackalloc byte[10];
        FormatDateOnly(value, buf);
        w.WriteStringValue(buf);
    }

    internal static void WriteYearMonth(Utf8JsonWriter w, ReadOnlySpan<byte> name, DateOnly value)
    {
        Span<byte> buf = stackalloc byte[7];
        var y = value.Year;
        buf[0] = (byte)('0' + (y / 1000));
        buf[1] = (byte)('0' + ((y / 100) % 10));
        buf[2] = (byte)('0' + ((y / 10) % 10));
        buf[3] = (byte)('0' + (y % 10));
        buf[4] = (byte)'-';
        var m = value.Month;
        buf[5] = (byte)('0' + (m / 10));
        buf[6] = (byte)('0' + (m % 10));
        w.WriteString(name, buf);
    }

    private static void FormatDateOnly(DateOnly value, Span<byte> buf)
    {
        var y = value.Year;
        buf[0] = (byte)('0' + (y / 1000));
        buf[1] = (byte)('0' + ((y / 100) % 10));
        buf[2] = (byte)('0' + ((y / 10) % 10));
        buf[3] = (byte)('0' + (y % 10));
        buf[4] = (byte)'-';
        var m = value.Month;
        buf[5] = (byte)('0' + (m / 10));
        buf[6] = (byte)('0' + (m % 10));
        buf[7] = (byte)'-';
        var d = value.Day;
        buf[8] = (byte)('0' + (d / 10));
        buf[9] = (byte)('0' + (d % 10));
    }

    internal static void WriteDefinitionRevision(Utf8JsonWriter w, DefinitionRevision value)
    {
        w.WriteStartObject();
        w.WriteString("CatalogId"u8, value.CatalogId);
        w.WriteString("RevisionId"u8, value.RevisionId);
        w.WriteEndObject();
    }

    internal static void WriteReferenceRevision(Utf8JsonWriter w, ReferenceRevision value)
    {
        w.WriteStartObject();
        w.WriteString("CatalogId"u8, value.CatalogId);
        w.WriteString("RevisionId"u8, value.RevisionId);
        w.WriteEndObject();
    }

    internal static void WriteReferenceKey(Utf8JsonWriter w, ReferenceKey value)
    {
        w.WriteStartObject();
        w.WritePropertyName("Revision"u8);
        WriteReferenceRevision(w, value.Revision);
        w.WriteString("Code"u8, value.Code);
        w.WriteEndObject();
    }

    internal static void WriteNullableReferenceKey(Utf8JsonWriter w, ReadOnlySpan<byte> name, ReferenceKey? value)
    {
        w.WritePropertyName(name);
        if (value is { } rk) WriteReferenceKey(w, rk);
        else w.WriteNullValue();
    }

    internal static void WriteContractKey(Utf8JsonWriter w, ContractKey value)
    {
        w.WriteStartObject();
        w.WritePropertyName("Revision"u8);
        WriteDefinitionRevision(w, value.Revision);
        w.WriteString("Id"u8, value.Id);
        w.WriteEndObject();
    }

    internal static void WriteCurveKey(Utf8JsonWriter w, CurveKey value)
    {
        w.WriteStartObject();
        w.WritePropertyName("Revision"u8);
        WriteDefinitionRevision(w, value.Revision);
        w.WriteString("Code"u8, value.Code);
        w.WriteEndObject();
    }

    internal static void WriteSeriesKey(Utf8JsonWriter w, SeriesKey value)
    {
        w.WriteStartObject();
        w.WritePropertyName("Revision"u8);
        WriteDefinitionRevision(w, value.Revision);
        w.WriteString("Id"u8, value.Id);
        w.WriteEndObject();
    }

    internal static void WriteObservationKey(Utf8JsonWriter w, ObservationKey value)
    {
        w.WriteStartObject();
        w.WriteString("CatalogId"u8, value.CatalogId);
        w.WriteString("Id"u8, value.Id);
        w.WriteEndObject();
    }

    internal static void WriteInputKey(Utf8JsonWriter w, InputKey value)
    {
        w.WriteStartObject();
        w.WritePropertyName("Series"u8);
        WriteSeriesKey(w, value.Series);
        w.WriteNumber("Use"u8, (int)value.Use);
        w.WriteEndObject();
    }

    internal static void WriteCurveRequest(Utf8JsonWriter w, CurveRequest value)
    {
        w.WriteStartObject();
        w.WritePropertyName("Curve"u8);
        WriteCurveKey(w, value.Curve);
        w.WritePropertyName("Contract"u8);
        WriteContractKey(w, value.Contract);
        w.WriteEndObject();
    }

    internal static void WriteCurvePointKey(Utf8JsonWriter w, CurvePointKey value)
    {
        w.WriteStartObject();
        w.WritePropertyName("Curve"u8);
        WriteCurveKey(w, value.Curve);
        w.WriteString("PointId"u8, value.PointId);
        w.WriteEndObject();
    }

    internal static void WriteLogicalCurveKey(Utf8JsonWriter w, LogicalCurveKey value)
    {
        w.WriteStartObject();
        w.WriteString("CatalogId"u8, value.CatalogId);
        w.WriteString("Code"u8, value.Code);
        w.WriteEndObject();
    }

    internal static void WriteResolvedCalculationContext(Utf8JsonWriter w, ResolvedCalculationContext value, bool escapeDateTimeOffset = false)
    {
        w.WriteStartObject();
        w.WriteString("ContextId"u8, value.ContextId);
        w.WriteString("ManifestId"u8, value.ManifestId);
        WriteDateTimeOffset(w, "EffectiveAt"u8, value.EffectiveAt, escapeDateTimeOffset);
        WriteDateTimeOffset(w, "KnownAt"u8, value.KnownAt, escapeDateTimeOffset);
        WriteDateTimeOffset(w, "ValuationAt"u8, value.ValuationAt, escapeDateTimeOffset);
        WriteDateTimeOffset(w, "MarketAsOf"u8, value.MarketAsOf, escapeDateTimeOffset);
        w.WriteEndObject();
    }

    internal static void WriteSourceSample(Utf8JsonWriter w, ConnectedSourceSample value, bool escapeDateTimeOffset = false)
    {
        w.WriteStartObject();
        w.WriteString("SnapshotId"u8, value.SnapshotId);
        WriteDateTimeOffset(w, "ValuationAt"u8, value.ValuationAt, escapeDateTimeOffset);
        WriteDateTimeOffset(w, "MarketCutoff"u8, value.MarketCutoff, escapeDateTimeOffset);
        w.WriteNumber("SelectionPolicy"u8, (int)value.SelectionPolicy);
        w.WriteNumber("OriginalUse"u8, (int)value.OriginalUse);
        w.WriteBoolean("FreezeHistorical"u8, value.FreezeHistorical);
        if (value.FreezeObservation) w.WriteBoolean("FreezeObservation"u8, true);
        w.WriteEndObject();
    }

    internal static void WritePriceUnit(Utf8JsonWriter w, PriceUnit value)
    {
        w.WriteStartObject();
        w.WritePropertyName("Currency"u8);
        WriteReferenceKey(w, value.Currency);
        w.WritePropertyName("Quantity"u8);
        WriteReferenceKey(w, value.Quantity);
        w.WriteString("Multiplier"u8, value.Multiplier.ToString());
        w.WriteEndObject();
    }

    internal static void WriteQuoteSpecification(Utf8JsonWriter w, QuoteSpecification value)
    {
        w.WriteStartObject();
        w.WritePropertyName("Key"u8);
        WriteReferenceKey(w, value.Key);
        w.WriteNumber("Kind"u8, (int)value.Kind);
        w.WritePropertyName("Currency"u8);
        WriteReferenceKey(w, value.Currency);
        w.WritePropertyName("Quantity"u8);
        WriteReferenceKey(w, value.Quantity);
        w.WriteString("Multiplier"u8, value.Multiplier.ToString());
        w.WriteString("TradingTick"u8, value.TradingTick.ToString());
        w.WriteString("ClearingIncrement"u8, value.ClearingIncrement.ToString());
        w.WriteString("Minimum"u8, value.Minimum.ToString());
        w.WriteString("Maximum"u8, value.Maximum.ToString());
        w.WriteEndObject();
    }

    internal static void WriteMarketSeries(Utf8JsonWriter w, MarketSeries value)
    {
        w.WriteStartObject();
        w.WritePropertyName("Key"u8);
        WriteSeriesKey(w, value.Key);
        w.WritePropertyName("Contract"u8);
        if (value.Contract is { } contract) WriteContractKey(w, contract);
        else w.WriteNullValue();
        WriteNullableReferenceKey(w, "Quote"u8, value.Quote);
        WriteNullableReferenceKey(w, "ValueSpecification"u8, value.ValueSpecification);
        w.WriteEndObject();
    }

    internal static void WriteMarketObservation(Utf8JsonWriter w, MarketObservation value, bool escapeDateTimeOffset = false)
    {
        w.WriteStartObject();
        w.WritePropertyName("Key"u8);
        WriteObservationKey(w, value.Key);
        w.WritePropertyName("Series"u8);
        WriteSeriesKey(w, value.Series);
        w.WritePropertyName("Source"u8);
        WriteReferenceKey(w, value.Source);
        w.WriteNumber("Role"u8, (int)value.Role);
        w.WriteNumber("State"u8, (int)value.State);
        WriteDateTimeOffset(w, "ObservedAt"u8, value.ObservedAt, escapeDateTimeOffset);
        w.WriteString("Value"u8, value.Value.ToString());
        w.WriteEndObject();
    }

    internal static void WriteDeliveryInterval(Utf8JsonWriter w, DeliveryInterval value, bool escapeDateTimeOffset = false)
    {
        w.WriteStartObject();
        WriteDateTimeOffset(w, "Start"u8, value.Start, escapeDateTimeOffset);
        WriteDateTimeOffset(w, "End"u8, value.End, escapeDateTimeOffset);
        WriteDateOnly(w, "OperatingDate"u8, value.OperatingDate);
        w.WriteNumber("HourBeginning"u8, value.HourBeginning);
        w.WriteNumber("Minute"u8, value.Minute);
        w.WriteNumber("Occurrence"u8, value.Occurrence);
        w.WriteEndObject();
    }

    internal static void WriteMarketContract(Utf8JsonWriter w, MarketContract value, bool escapeDateTimeOffset = false)
    {
        w.WriteStartObject();
        w.WritePropertyName("Key"u8);
        WriteContractKey(w, value.Key);
        w.WriteNumber("Kind"u8, (int)value.Kind);
        WriteDateOnly(w, "DeliveryFrom"u8, value.DeliveryFrom);
        WriteDateOnly(w, "DeliveryTo"u8, value.DeliveryTo);
        WriteDateTimeOffset(w, "Expiry"u8, value.Expiry, escapeDateTimeOffset);
        WriteNullableReferenceKey(w, "FuturesSeries"u8, value.FuturesSeries);
        w.WritePropertyName("Interval"u8);
        if (value.Interval is { } interval) WriteDeliveryInterval(w, interval, escapeDateTimeOffset);
        else w.WriteNullValue();
        w.WriteEndObject();
    }

    internal static void WriteConnectedSource(Utf8JsonWriter w, ConnectedSource source, bool escapeDateTimeOffset = false)
    {
        w.WriteStartObject();
        w.WritePropertyName("Request"u8);
        WriteCurveRequest(w, source.Request);
        w.WritePropertyName("Input"u8);
        WriteInputKey(w, source.Input);
        w.WritePropertyName("Sample"u8);
        if (source.Sample is { } sample) WriteSourceSample(w, sample, escapeDateTimeOffset);
        else w.WriteNullValue();
        w.WritePropertyName("SeriesDefinition"u8);
        WriteMarketSeries(w, source.Series);
        w.WritePropertyName("Key"u8);
        WriteObservationKey(w, source.Observation.Key);
        w.WritePropertyName("Series"u8);
        WriteSeriesKey(w, source.Observation.Series);
        w.WritePropertyName("Source"u8);
        WriteReferenceKey(w, source.Observation.Source);
        w.WriteNumber("Role"u8, (int)source.Observation.Role);
        w.WriteNumber("State"u8, (int)source.Observation.State);
        WriteDateTimeOffset(w, "ObservedAt"u8, source.Observation.ObservedAt, escapeDateTimeOffset);
        w.WriteString("Value"u8, source.Observation.Value.ToString());
        w.WritePropertyName("Quote"u8);
        WriteQuoteSpecification(w, source.Quote);
        w.WriteEndObject();
    }

    // Matches ConnectedIdentity.Evidence(ConnectedBuiltCurve): ReferenceConverter serializes
    // ExactCurveReference / LogicalCurveReference directly without a "Kind" discriminator.
    internal static void WriteBuiltCurve(Utf8JsonWriter w, ConnectedBuiltCurve built)
    {
        w.WriteStartObject();
        w.WriteNumber("Rule"u8, (int)built.Rule);
        w.WritePropertyName("Base"u8);
        WriteBuiltPointReference(w, built.Base);
        w.WritePropertyName("Spread"u8);
        WriteBuiltPointReference(w, built.Spread);
        w.WritePropertyName("Multiplier"u8);
        if (built.Multiplier is { } mult)
        {
            w.WriteStartObject();
            w.WriteString("Value"u8, mult.Value.ToString());
            w.WritePropertyName("Specification"u8);
            w.WriteStartObject();
            w.WritePropertyName("Key"u8);
            WriteReferenceKey(w, mult.Specification.Key);
            w.WriteNumber("Kind"u8, (int)mult.Specification.Kind);
            WriteNullableReferenceKey(w, "NumeratorQuantity"u8, mult.Specification.NumeratorQuantity);
            WriteNullableReferenceKey(w, "DenominatorQuantity"u8, mult.Specification.DenominatorQuantity);
            w.WriteString("Minimum"u8, mult.Specification.Minimum.ToString());
            w.WriteString("Maximum"u8, mult.Specification.Maximum.ToString());
            w.WriteEndObject();
            w.WriteEndObject();
        }
        else w.WriteNullValue();
        w.WritePropertyName("MultiplierInput"u8);
        if (built.MultiplierInput is { } numeric)
        {
            w.WriteStartObject();
            w.WritePropertyName("Input"u8);
            WriteInputKey(w, numeric.Input);
            w.WritePropertyName("Series"u8);
            WriteMarketSeries(w, numeric.Series);
            w.WritePropertyName("Observation"u8);
            WriteMarketObservation(w, numeric.Observation, escapeDateTimeOffset: true);
            w.WriteEndObject();
        }
        else w.WriteNullValue();
        w.WritePropertyName("Quote"u8);
        WriteQuoteSpecification(w, built.Quote);
        w.WritePropertyName("Sample"u8);
        WriteSourceSample(w, built.Sample, escapeDateTimeOffset: true);
        w.WriteString("NumericalPolicy"u8, built.NumericalPolicy);
        w.WriteEndObject();
    }

    private static void WriteBuiltPointReference(Utf8JsonWriter w, CurvePointReference point)
    {
        w.WriteStartObject();
        w.WritePropertyName("Curve"u8);
        w.WriteStartObject();
        switch (point.Curve)
        {
            case ExactCurveReference exact:
                w.WritePropertyName("Curve"u8);
                WriteCurveKey(w, exact.Curve);
                break;
            case LogicalCurveReference logical:
                w.WritePropertyName("Curve"u8);
                WriteLogicalCurveKey(w, logical.Curve);
                break;
            default:
                throw new InvalidOperationException("An uncompiled curve reference entered a resolved plan.");
        }
        w.WriteEndObject();
        w.WriteString("PointId"u8, point.PointId);
        w.WriteEndObject();
    }

    // Matches ConnectedCurvePlan Reference(...) / PointReference(...) with explicit "Kind" tag.
    internal static void WriteCurveReference(Utf8JsonWriter w, ConnectedCurveReference reference)
    {
        w.WriteStartObject();
        switch (reference)
        {
            case ExactCurveReference exact:
                w.WriteString("Kind"u8, "exact"u8);
                w.WritePropertyName("Curve"u8);
                WriteCurveKey(w, exact.Curve);
                break;
            case LogicalCurveReference logical:
                w.WriteString("Kind"u8, "logical"u8);
                w.WritePropertyName("Curve"u8);
                WriteLogicalCurveKey(w, logical.Curve);
                break;
            default:
                throw new InvalidOperationException("An uncompiled curve reference entered a resolved plan.");
        }
        w.WriteEndObject();
    }

    internal static void WritePointReference(Utf8JsonWriter w, CurvePointReference point)
    {
        w.WriteStartObject();
        w.WritePropertyName("Curve"u8);
        WriteCurveReference(w, point.Curve);
        w.WriteString("PointId"u8, point.PointId);
        w.WriteEndObject();
    }

    internal static void WriteWeightedTerms(Utf8JsonWriter w, ImmutableArray<ConnectedWeightedTerm> terms)
    {
        w.WriteStartObject();
        w.WritePropertyName("Terms"u8);
        w.WriteStartArray();
        foreach (var t in terms)
        {
            w.WriteStartObject();
            w.WritePropertyName("Point"u8);
            WritePointReference(w, t.Point);
            w.WriteString("Weight"u8, t.Weight!.Value.ToString());
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    internal static void WriteClockChange(Utf8JsonWriter w, ClockChange clock)
    {
        w.WriteStartObject();
        w.WriteString("At"u8, clock.At);
        w.WriteString("Policy"u8, clock.Policy);
        w.WritePropertyName("Calendar"u8);
        if (clock.Calendar is { } cal)
        {
            w.WriteStartObject();
            w.WriteString("From"u8, cal.From);
            w.WriteString("Zone"u8, cal.Zone);
            w.WriteString("Rules"u8, cal.Rules);
            w.WriteString("Fingerprint"u8, cal.Fingerprint);
            w.WriteString("Convention"u8, cal.Convention);
            w.WriteEndObject();
        }
        else w.WriteNullValue();
        w.WriteEndObject();
    }

    internal static void WriteVolatilityShiftDigest(Utf8JsonWriter w, VolatilityShift v)
    {
        w.WriteStartObject();
        w.WriteString("InputId"u8, v.InputId);
        w.WriteString("size"u8, v.Size.ToString());
        w.WriteString("Convention"u8, v.Convention);
        if (v.BucketMonth is { } bm)
        {
            w.WriteBoolean("ParallelSurface"u8, v.ParallelSurface);
            WriteYearMonth(w, "bucketMonth"u8, bm);
        }
        else if (v.Slice is null && v.ModelParameter is null)
        {
            if (v.ParallelSurface) w.WriteBoolean("ParallelSurface"u8, true);
        }
        else
        {
            w.WriteBoolean("ParallelSurface"u8, v.ParallelSurface);
            if (v.Slice is { } slice)
            {
                w.WritePropertyName("slice"u8);
                w.WriteStartObject();
                w.WriteString("ExpiryAt"u8, slice.ExpiryAt.ToUniversalTime());
                w.WriteString("UnderlyingCode"u8, slice.UnderlyingCode);
                w.WriteEndObject();
            }
            if (v.ModelParameter is { } mp)
                w.WriteString("modelParameter"u8, mp);
        }
        w.WriteEndObject();
    }
}
