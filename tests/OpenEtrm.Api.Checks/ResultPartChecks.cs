using System.Text.Json;
using System.Text.Json.Nodes;
using OpenEtrm.Api;

// One part of a read's result and the outline of what was not returned (D536): mechanical, exact and closed in what a request may ask.
static class ResultPartChecks
{
    internal static void Run()
    {
        var result=JsonNode.Parse("""{"name":"synthetic","rows":[{"id":"a","amount":"1/3","legs":[1,2]},{"id":"b","amount":null,"note":"x","legs":[]},{"id":"c","amount":"-2.50"}],"nested":{"flag":true,"list":[]}}""")!;
        static ResultPart Part(string json)=>ResultPart.Parse(JsonNode.Parse(json));
        static string Text(JsonNode? node)=>node?.ToJsonString()??"null";
        var (window,described)=Part("""{"path":["rows"],"offset":1,"limit":5}""").Of(result);
        if(Text(window)!=Text(new JsonArray(result["rows"]![1]!.DeepClone(),result["rows"]![2]!.DeepClone()))||Text(described)!="""{"path":["rows"],"offset":1,"rows":2,"count":3}""")
            throw new Exception("A window must be the list's own rows from its offset, with where it starts and how many the list holds: "+Text(window)+Text(described));
        if(Text(Part("""{"path":["rows",2,"amount"]}""").Of(result).Value)!="\"-2.50\""||Text(Part("""{"path":[]}""").Of(result).Value)!=Text(result)||
            Text(Part("""{"path":["rows"],"offset":7}""").Of(result).Value)!="[]"||Part("""{"path":["rows",1,"amount"]}""").Of(result).Value is not null)
            throw new Exception("A path must reach the exact member, the whole result when empty, no rows past the end and a null where the result states one.");
        foreach(var refused in new[]{"""{"path":["absent"]}""","""{"path":["rows",3]}""","""{"path":["name"],"limit":1}""","""{"path":["rows",0,"id"],"offset":0}""","""{"path":["rows","id"]}"""})
            try{Part(refused).Of(result);throw new Exception("A part that leads nowhere was returned: "+refused);}catch(ToolRefusal e)when(e.Code=="tool_arguments_invalid"){}
        foreach(var refused in new[]{"""{}""","""{"path":"rows"}""","""{"path":[-1]}""","""{"path":[1.5]}""","""{"path":[true]}""","""{"path":[],"limit":0}""","""{"path":[],"offset":-1}""",
            """{"path":[],"offset":"1"}""","""{"path":[],"offset":null}""","""{"path":[],"limit":null}""","""{"path":[],"sort":"id"}""","""{"path":[],"fields":["id"]}""","""[]""","""null"""})
            try{Part(refused);throw new Exception("A part request outside the closed form was accepted: "+refused);}catch(ToolRefusal e)when(e.Code=="tool_arguments_invalid"){}
        // An object's members are windowed in their order, as a list's rows are.
        var (members,counted)=Part("""{"path":["rows",0],"offset":1,"limit":1}""").Of(result);
        if(Text(members)!="""{"amount":"1/3"}"""||Text(counted)!="""{"path":["rows",0],"offset":1,"members":1,"count":3}""")
            throw new Exception("A window of an object must be its own members from the offset: "+Text(members)+Text(counted));
        // The outline names members, kinds, counts and sizes; a list's rows by what they share. It holds no value of the result.
        var outline=ResultPart.Outline(result);var rows=outline["members"]!["rows"]!;var shared=rows["rows"]!["members"]!;
        if(Text(outline["kind"])!="\"object\""||outline["bytes"]!.GetValue<int>()!=System.Text.Encoding.UTF8.GetByteCount(result.ToJsonString())||rows["count"]!.GetValue<int>()!=3||
            Text(shared["amount"]!["kind"])!="\"null|text\""||Text(shared["note"]!["kind"])!="\"text\""||shared["legs"]!["longest"]!.GetValue<int>()!=2||Text(shared["legs"]!["rows"]!["kind"])!="\"number\""||
            Text(outline["members"]!["nested"]!["members"]!["list"])!="""{"kind":"list","count":0,"bytes":2,"rows":null}"""||Text(outline["members"]!["name"])!="""{"kind":"text"}""")
            throw new Exception("An outline must state each member's kind, a list's count and the shape its rows share: "+Text(outline));
        foreach(var value in new[]{"synthetic","1/3","-2.50","\"a\"","\"x\""})
            if(Text(outline).Contains(value,StringComparison.Ordinal))throw new Exception("An outline must hold no value of the result: "+value);
        Console.WriteLine("PASS result parts: exact windows and members, refused paths and request forms, and an outline of kinds, counts and sizes without values.");
    }
}
