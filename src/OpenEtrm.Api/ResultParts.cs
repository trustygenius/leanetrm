using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenEtrm.Api;

// One part of a read's result, and the outline of a result or part too large to return (D536). Both are mechanical: a part
// is the member a path names, or a window of its rows, exactly as the operation returned it; an outline states names,
// kinds, counts and sizes and no value. Neither knows what any operation returns, selects on meaning, sorts or summarizes.
internal sealed record ResultPart(JsonArray Path,int? Offset,int? Limit)
{
    // {"path":[member or index, ...],"offset":n,"limit":n}; a window is of a list's rows or an object's members, in their order.
    internal static ResultPart Parse(JsonNode? node)
    {
        if(node is not JsonObject part||part["path"] is not JsonArray path||part.Any(p=>p.Key is not("path" or "offset" or "limit")))throw Invalid();
        foreach(var step in path)
            if(step is not JsonValue value||!(value.TryGetValue<string>(out _)||value.GetValueKind()==JsonValueKind.Number&&value.TryGetValue<int>(out var index)&&index>=0))throw Invalid();
        int? Count(string name,int least)=>!part.ContainsKey(name)?null:
            part[name] is JsonValue value&&value.GetValueKind()==JsonValueKind.Number&&value.TryGetValue<int>(out var count)&&count>=least?count:throw Invalid();
        return new((JsonArray)path.DeepClone(),Count("offset",0),Count("limit",1));
    }
    static ToolRefusal Invalid()=>new("tool_arguments_invalid");

    // The part of a result this names, and what it is a part of: its path and, for a window, where it starts and how many
    // rows or members there are. A path that leads nowhere, or a window on a single value, is refused. A window is a new
    // value; any other part is the result's own node, which the caller copies before it gives it another parent.
    internal (JsonNode? Value,JsonObject Described) Of(JsonNode? result)
    {
        var at=result;
        foreach(var step in Path)
        {
            var value=(JsonValue)step!;
            at=value.TryGetValue<string>(out var member)
                ?at is JsonObject held&&held.TryGetPropertyValue(member,out var found)?found:throw Invalid()
                :at is JsonArray rows&&value.GetValue<int>()<rows.Count?rows[value.GetValue<int>()]:throw Invalid();
        }
        var described=new JsonObject{["path"]=Path.DeepClone()};
        if(Offset is null&&Limit is null)return(at,described);
        var offset=Offset??0;var limit=Limit??int.MaxValue;described["offset"]=offset;
        if(at is JsonArray list)
        {
            var window=list.Skip(offset).Take(limit).ToArray();described["rows"]=window.Length;described["count"]=list.Count;
            return(new JsonArray([..window.Select(row=>row?.DeepClone())]),described);
        }
        if(at is not JsonObject members)throw Invalid();
        var shown=members.Skip(offset).Take(limit).ToArray();described["members"]=shown.Length;described["count"]=members.Count;
        return(new JsonObject(shown.Select(m=>KeyValuePair.Create(m.Key,m.Value?.DeepClone()))),described);
    }

    // The shape of a value that was not returned: for an object its members, for a list its count and the shape its rows
    // share, with the UTF-8 size of each object and list as the operation returned it.
    internal static JsonObject Outline(JsonNode? node)=>node switch
    {
        JsonObject held=>new(){["kind"]="object",["bytes"]=Bytes(held),["members"]=new JsonObject(held.Select(m=>KeyValuePair.Create(m.Key,(JsonNode?)Outline(m.Value))))},
        JsonArray rows=>new(){["kind"]="list",["count"]=rows.Count,["bytes"]=Bytes(rows),["rows"]=Shared([..rows])},
        _=>new(){["kind"]=Kind(node)}
    };
    static int Bytes(JsonNode node)=>Encoding.UTF8.GetByteCount(node.ToJsonString());
    static string Kind(JsonNode? node)=>node switch
    {
        null=>"null",JsonObject=>"object",JsonArray=>"list",
        _=>node.GetValueKind() switch{JsonValueKind.String=>"text",JsonValueKind.Number=>"number",JsonValueKind.True or JsonValueKind.False=>"boolean",_=>"null"}
    };
    // What the values at one place have in common: their kinds, the members any of them has, and the longest list among them.
    static JsonObject? Shared(IReadOnlyCollection<JsonNode?> values)
    {
        if(values.Count==0)return null;
        var shape=new JsonObject{["kind"]=string.Join('|',values.Select(Kind).Distinct().Order(StringComparer.Ordinal))};
        var held=values.OfType<JsonObject>().ToArray();var lists=values.OfType<JsonArray>().ToArray();
        if(held.Length>0)
        {
            // One pass over the rows: each member name with the values found under it, in the order names first appear.
            var under=new Dictionary<string,List<JsonNode?>>(StringComparer.Ordinal);var order=new List<string>();
            foreach(var row in held)foreach(var member in row)
            {
                if(!under.TryGetValue(member.Key,out var found)){under[member.Key]=found=[];order.Add(member.Key);}
                found.Add(member.Value);
            }
            shape["members"]=new JsonObject(order.Select(name=>KeyValuePair.Create(name,(JsonNode?)Shared(under[name]))));
        }
        if(lists.Length>0){shape["longest"]=lists.Max(l=>l.Count);shape["rows"]=Shared([..lists.SelectMany(l=>l)]);}
        return shape;
    }
}
