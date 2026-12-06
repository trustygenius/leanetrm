using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData.CustomCurves;

namespace OpenEtrm.MarketData.Calculation;

public sealed record ConnectedSourceSample(Guid SnapshotId,DateTimeOffset ValuationAt,DateTimeOffset MarketCutoff,
    InputSelectionPolicy SelectionPolicy,InputUse OriginalUse,bool FreezeHistorical)
{
    // An explicitly fixed current observation is distinct from a current forward
    // projection of that same series. Historical freezing remains unchanged.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool FreezeObservation { get; init; }
}
public sealed record ConnectedNumericInput(InputKey Input,MarketSeries Series,MarketObservation Observation);
// Existing source rules keep their selected working-decimal arithmetic and quote
// domain. Recipe means consume their exact results without rounding the means.
public sealed record ConnectedBuiltCurve(CurveRule Rule,CurvePointReference Base,CurvePointReference Spread,
    NumericValue? Multiplier,ConnectedNumericInput? MultiplierInput,QuoteSpecification Quote,
    ConnectedSourceSample Sample,string NumericalPolicy):ConnectedCurveExpression;
public sealed record ConnectedCurveExport(ImmutableArray<ConnectedCurveDefinition> Definitions,
    ImmutableDictionary<(CurveRequest Request,InputUse Use),CurvePointKey> Points)
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ConnectedCurveExport, System.Collections.Frozen.FrozenDictionary<InputKey, ConnectedCurvePoint>> VariableSourceCache = new();
    internal System.Collections.Frozen.FrozenDictionary<InputKey, ConnectedCurvePoint> VariableSources() =>
        VariableSourceCache.GetValue(this, static export =>
        {
            var map = new Dictionary<InputKey, ConnectedCurvePoint>();
            foreach (var def in export.Definitions)
                foreach (var point in def.Points)
                    if (point.Expression is ConnectedSource { Input.Use: InputUse.Variable } src)
                        map.TryAdd(src.Input, point);
            return System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(map);
        });
}

internal static class ConnectedIdentity
{
    private static readonly JsonSerializerOptions Json=Options();
    private static JsonSerializerOptions Options()
    {
        var result=new JsonSerializerOptions();
        result.Converters.Add(new DecimalConverter());result.Converters.Add(new ExpressionConverter());
        result.Converters.Add(new ReferenceConverter());result.Converters.Add(new DeclarationConverter());return result;
    }
    internal static Guid Id(object value)=>StreamingSha256Json.HashGuid(value,static (w,v)=>JsonSerializer.Serialize(w,v,Json));
    internal static string Digest(object value)=>StreamingSha256Json.HashHex(value,static (w,v)=>JsonSerializer.Serialize(w,v,Json));
    internal static Guid BuildPointId(CurveRequest request,InputUse use,ConnectedSourceSample sample)=>
        StreamingSha256Json.HashGuid((request,use,sample),static (w,s)=>
        {
            w.WriteStartObject();
            w.WriteString("Version"u8,"connected_curve_build_v1"u8);
            w.WritePropertyName("request"u8);
            StreamingSha256Json.WriteCurveRequest(w,s.request);
            w.WriteNumber("Use"u8,(int)s.use);
            w.WritePropertyName("Sample"u8);
            StreamingSha256Json.WriteSourceSample(w,s.sample);
            w.WriteEndObject();
        });
    internal static JsonElement Evidence(object value)=>JsonSerializer.SerializeToElement(value,Json);
    private sealed class DecimalConverter:JsonConverter<ExactDecimal>
    {
        public override ExactDecimal Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer,ExactDecimal value,JsonSerializerOptions options)
        {
            Span<char> buffer=stackalloc char[64];
            if(value.TryFormat(buffer,out var written))writer.WriteStringValue(buffer[..written]);
            else writer.WriteStringValue(value.ToString());
        }
    }
    private sealed class ExpressionConverter:JsonConverter<ConnectedCurveExpression>
    {
        public override ConnectedCurveExpression Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer,ConnectedCurveExpression value,JsonSerializerOptions options)
        {writer.WriteStartObject();writer.WriteString("Operator",value.GetType().Name);writer.WritePropertyName("Declaration");JsonSerializer.Serialize(writer,value,value.GetType(),options);writer.WriteEndObject();}
    }
    private sealed class ReferenceConverter:JsonConverter<ConnectedCurveReference>
    {
        public override ConnectedCurveReference Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer,ConnectedCurveReference value,JsonSerializerOptions options)=>JsonSerializer.Serialize(writer,value,value.GetType(),options);
    }
    private sealed class DeclarationConverter:JsonConverter<ConnectedRecipeDeclaration>
    {
        public override ConnectedRecipeDeclaration Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer,ConnectedRecipeDeclaration value,JsonSerializerOptions options)=>JsonSerializer.Serialize(writer,value.Canonical,options);
    }
}
