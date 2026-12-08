using System.Buffers;
using System.Text.Json;

namespace OpenEtrm.Api.Presentation;

// Shared wire formatting for reference projections. It does not change stored
// values or provide a general domain serializer.
internal static class ReferenceJson
{
    [ThreadStatic]
    private static ArrayBufferWriter<byte>? rewriteBuffer;

    internal static JsonElement PreserveNumericLexemes(string json)
    {
        using var document=JsonDocument.Parse(json);
        var root=document.RootElement;
        if(root.ValueKind!=JsonValueKind.Object)throw new InvalidOperationException("Expected a JSON object row.");
        var needsRewrite=false;
        foreach(var field in root.EnumerateObject())
        {
            if(field.Value.ValueKind==JsonValueKind.Number&&!field.NameEquals("ordinal"))
            {
                needsRewrite=true;
                break;
            }
        }
        if(!needsRewrite)return root.Clone();

        var buffer=rewriteBuffer??=new ArrayBufferWriter<byte>(512);
        buffer.ResetWrittenCount();
        try
        {
            using(var writer=new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                foreach(var field in root.EnumerateObject())
                {
                    if(field.Value.ValueKind==JsonValueKind.Number&&!field.NameEquals("ordinal"))
                        writer.WriteString(field.Name,field.Value.GetRawText());
                    else
                        field.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            using var rewritten=JsonDocument.Parse(buffer.WrittenMemory);
            return rewritten.RootElement.Clone();
        }
        finally
        {
            if(buffer.Capacity>65536)rewriteBuffer=null;
        }
    }
}
