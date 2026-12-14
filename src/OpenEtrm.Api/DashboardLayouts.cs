using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveDashboardLayout(Guid RequestId,JsonElement Layout,Guid? ExpectedVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PutDashboardWidget(Guid RequestId,JsonElement Widget,[property:JsonRequired] Guid? ExpectedVersion);

public static class DashboardLayouts
{
    // The only layout version. Widgets hold references to curves and definitions, never prices, dates or figures.
    private const int Version=1;
    private const int MaxWidgets=32,MaxBytes=24000;
    private static readonly string[] Arrangements=["board","morning","dock"];
    private static readonly string[] Sections=["weather_events","inventories","prices_positions","missed"];
    private static readonly Regex CurveCode=new(@"\A[a-z][a-z0-9_.-]{0,63}\z",RegexOptions.Compiled);
    private static MarketDataException Invalid()=>new("dashboard_layout","Supply a valid dashboard layout. Dates, authority and market figures cannot be saved in a layout.");
    private static MarketDataException Conflict()=>new("dashboard_layout_conflict","This dashboard changed. Refresh before saving it.");
    private static void Exactly(JsonElement value,params string[] names)
    {
        if(value.ValueKind!=JsonValueKind.Object||value.EnumerateObject().Count()!=names.Length||value.EnumerateObject().Any(p=>!names.Contains(p.Name)))throw Invalid();
    }
    private static int Integer(JsonElement value,int min,int max)
    {
        if(value.ValueKind!=JsonValueKind.Number||!value.TryGetInt32(out var number)||number<min||number>max)throw Invalid();
        return number;
    }
    private static Guid Id(JsonElement value)
    {
        var text=value.ValueKind==JsonValueKind.String?value.GetString():null;
        return Guid.TryParseExact(text,"D",out var id)?id:throw Invalid();
    }
    private static void Config(string kind,JsonElement config)
    {
        switch(kind)
        {
            case "latest_levels":
                Exactly(config,"curves");
                var curves=config.GetProperty("curves");
                if(curves.ValueKind!=JsonValueKind.Array)throw Invalid();
                var codes=curves.EnumerateArray().Select(c=>c.ValueKind==JsonValueKind.String&&CurveCode.IsMatch(c.GetString()!)?c.GetString()!:throw Invalid()).ToArray();
                if(codes.Length is <1 or >12||codes.Distinct().Count()!=codes.Length)throw Invalid();
                break;
            case "price_chart":
                Exactly(config,"curve","contractId");
                var curve=config.GetProperty("curve");
                if(curve.ValueKind!=JsonValueKind.String||!CurveCode.IsMatch(curve.GetString()!))throw Invalid();
                Id(config.GetProperty("contractId"));
                break;
            case "positions":
                Exactly(config,"definitionId");
                Id(config.GetProperty("definitionId"));
                break;
            case "curve_browser": case "trades":
                Exactly(config);
                break;
            case "flows":
                Exactly(config,"desk");
                if(config.GetProperty("desk").GetString() is not("gas" or "crude" or "lng"))throw Invalid();
                break;
            case "system_status":
                Exactly(config,"topics");
                Choices(config.GetProperty("topics"),["market","context","headlines"]);
                break;
            default:
                if(OpenEtrm.Api.Modules.HostProductModules.Default.TryGetDashboardWidget(kind,out var widget))
                {
                    Exactly(config,"items");
                    Choices(config.GetProperty("items"),widget.AllowedItems);
                    break;
                }
                throw Invalid();
        }
    }
    private static void Choices(JsonElement value,IReadOnlyList<string> allowed)
    {
        if(value.ValueKind!=JsonValueKind.Array)throw Invalid();
        var selected=value.EnumerateArray().Select(v=>v.GetString()??throw Invalid()).ToArray();
        if(selected.Length==0||selected.Length>allowed.Count||selected.Distinct().Count()!=selected.Length||selected.Any(v=>!allowed.Contains(v)))throw Invalid();
    }
    private static void Dock(JsonElement dock,HashSet<string> ids)
    {
        Exactly(dock,"layout","collapsed");
        var held=new HashSet<string>(StringComparer.Ordinal);
        void Node(JsonElement node,int depth)
        {
            if(depth>5)throw Invalid();
            if(node.GetProperty("kind").GetString()=="group")
            {
                Exactly(node,"kind","tabs","active");
                var tabs=node.GetProperty("tabs");
                if(tabs.ValueKind!=JsonValueKind.Array||tabs.GetArrayLength()==0)throw Invalid();
                var group=new HashSet<string>(StringComparer.Ordinal);
                foreach(var tab in tabs.EnumerateArray()){Id(tab);var id=tab.GetString()!;if(!ids.Contains(id)||!held.Add(id))throw Invalid();group.Add(id);}
                Id(node.GetProperty("active"));if(!group.Contains(node.GetProperty("active").GetString()!))throw Invalid();
            }
            else
            {
                Exactly(node,"kind","direction","ratio","children");
                if(node.GetProperty("kind").GetString()!="split"||depth>=5||node.GetProperty("direction").GetString() is not("row" or "column"))throw Invalid();
                if(!node.GetProperty("ratio").TryGetDouble(out var ratio)||!double.IsFinite(ratio)||ratio<.15||ratio>.85)throw Invalid();
                var children=node.GetProperty("children");
                if(children.ValueKind!=JsonValueKind.Array||children.GetArrayLength()!=2)throw Invalid();
                foreach(var child in children.EnumerateArray())Node(child,depth+1);
            }
        }
        Node(dock.GetProperty("layout"),0);
        if(!held.SetEquals(ids))throw Invalid();
        var collapsed=dock.GetProperty("collapsed");
        if(collapsed.ValueKind!=JsonValueKind.Array)throw Invalid();
        var hidden=new HashSet<string>(StringComparer.Ordinal);
        foreach(var tab in collapsed.EnumerateArray()){Id(tab);var id=tab.GetString()!;if(!ids.Contains(id)||!hidden.Add(id))throw Invalid();}
    }
    public static void Validate(JsonElement layout)
    {
        try
        {
            var hasDock=layout.ValueKind==JsonValueKind.Object&&layout.TryGetProperty("dock",out _);
            Exactly(layout,hasDock?["version","arrangement","widgets","dock"]:["version","arrangement","widgets"]);
            if(Integer(layout.GetProperty("version"),Version,Version)!=Version||layout.GetProperty("arrangement").GetString() is not string arrangement||!Arrangements.Contains(arrangement))throw Invalid();
            var widgets=layout.GetProperty("widgets");
            if(widgets.ValueKind!=JsonValueKind.Array||widgets.GetArrayLength()>MaxWidgets)throw Invalid();
            var ids=new HashSet<Guid>();
            foreach(var widget in widgets.EnumerateArray())
            {
                Exactly(widget,"id","kind","config","board","morning");
                if(!ids.Add(Id(widget.GetProperty("id"))))throw Invalid();
                Config(widget.GetProperty("kind").GetString()??throw Invalid(),widget.GetProperty("config"));
                var board=widget.GetProperty("board");
                Exactly(board,"x","y","w","h");
                Integer(board.GetProperty("x"),0,11);Integer(board.GetProperty("y"),0,199);Integer(board.GetProperty("w"),1,12);Integer(board.GetProperty("h"),1,12);
                if(board.GetProperty("x").GetInt32()+board.GetProperty("w").GetInt32()>12)throw Invalid();
                var morning=widget.GetProperty("morning");
                Exactly(morning,"section","order");
                if(morning.GetProperty("section").GetString() is not string section||!Sections.Contains(section))throw Invalid();
                Integer(morning.GetProperty("order"),0,63);
            }
            if(hasDock)Dock(layout.GetProperty("dock"),widgets.EnumerateArray().Select(w=>w.GetProperty("id").GetString()!).ToHashSet(StringComparer.Ordinal));
            if(System.Text.Encoding.UTF8.GetByteCount(layout.GetRawText())>MaxBytes)throw Invalid();
        }
        catch(Exception e) when(e is InvalidOperationException or KeyNotFoundException){throw Invalid();}
    }

    private static JsonElement Parse(string json)=>JsonSerializer.Deserialize<JsonElement>(json);

    // A renderer contract for human and assistant clients. Only typed references and presentation state may be stored.
    public static object Catalog()=>new
    {
        version="dashboard_widgets_v1",layoutVersion=Version,maxWidgets=MaxWidgets,maxBytes=MaxBytes,
        arrangements=Arrangements,sections=Sections,
        workflow="Read dashboard/layout for expectedVersion. Choose an exact widget configuration from this catalog. Propose dashboard/widgets/put to add or replace one widget without overwriting others. The user reviews and authorizes assistant changes. Reload Dashboard after applying.",
        placement=new{board=new{x="0..11",y="0..199",w="1..12; x+w <= 12",h="1..12"},morning=new{section=Sections,order="0..63"}},
        widgets=new (int Order,string Kind,object Entry)[]{
            (10,"curve_browser",new{kind="curve_browser",name="Market data",config=new{},description="Searchable authorized curve list with contract details. No curve is selected automatically."}),
            (20,"trades",new{kind="trades",name="Trades",config=new{},description="Paged booked positions across all readable books; select a row for terms. No valuation."}),
            (30,"flows",new{kind="flows",name="Delivery schedule",config=new{desk=new[]{"gas","crude","lng"}},description="Choose exactly one desk. Paged physical trades and native delivery tracks."}),
            (50,"system_status",new{kind="system_status",name="News & status",config=new{topics=new[]{"market","context","headlines"}},description="Select one or more topics. Headlines displays collection unavailable; no external news is fetched."}),
            (60,"latest_levels",new{kind="latest_levels",name="Latest levels",config=new{curves="1..12 unique curve codes from workspace/navigation, excluding rates"},description="Front prices at the selected close."}),
            (70,"price_chart",new{kind="price_chart",name="Price chart",config=new{curve="curve code",contractId="exact contract UUID from market/curve-shapes"},description="An exact contract's retained price history."}),
            (80,"positions",new{kind="positions",name="Positions by month",config=new{definitionId="existing risk definition UUID"},description="The existing definition's completed monthly delta ladder."})
        }
        .Concat(OpenEtrm.Api.Modules.HostProductModules.Default.DashboardWidgets.Select(w=>(Order:w.CatalogOrder,Kind:w.Kind,Entry:(object)new{kind=w.Kind,name=w.Name,config=new{items=w.AllowedItems},description=w.Description})))
        .OrderBy(item=>item.Order).ThenBy(item=>item.Kind,StringComparer.Ordinal)
        .Select(item=>item.Entry).ToArray(),
        limits="No HTML, JavaScript, SQL, arbitrary URLs, credentials, dates or financial results. Widget reads use current authority and the user's selected page context. Arbitrary report queries and new renderer types require application implementation."
    };

    public static JsonElement WithWidget(JsonElement current,JsonElement widget)
    {
        Validate(JsonSerializer.SerializeToElement(new{version=1,arrangement="board",widgets=new[]{widget}}));
        var root=current.ValueKind==JsonValueKind.Null?JsonNode.Parse("{\"version\":1,\"arrangement\":\"board\",\"widgets\":[]}")!:JsonNode.Parse(current.GetRawText())!;
        var widgets=root["widgets"]!.AsArray();var id=widget.GetProperty("id").GetString()!;
        var index=Enumerable.Range(0,widgets.Count).FirstOrDefault(i=>widgets[i]!["id"]!.GetValue<string>()==id,-1);
        if(index>=0)widgets[index]=JsonNode.Parse(widget.GetRawText());
        else
        {
            widgets.Add(JsonNode.Parse(widget.GetRawText()));
            if(root["dock"] is {} dock)
            {
                var group=dock["layout"]!;while(group["kind"]!.GetValue<string>()=="split")group=group["children"]![0]!;
                group["tabs"]!.AsArray().Add(id);group["active"]=id;
            }
        }
        var result=Parse(root.ToJsonString());Validate(result);return result;
    }

    public static async Task<JsonElement> Read(NpgsqlConnection connection,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("SELECT json_build_object('version',version,'layout',layout)::text FROM presentation.dashboard_layouts",connection);
        return Parse(await command.ExecuteScalarAsync(ct) as string??"""{"version":null,"layout":null}""");
    }

    public static Task<JsonElement> Save(NpgsqlConnection connection,SaveDashboardLayout request,CancellationToken ct)
    {
        Validate(request.Layout);
        return SaveCore(connection,request.RequestId,request.ExpectedVersion,request.Layout.GetRawText(),_=>request.Layout,ct);
    }
    public static Task<JsonElement> Put(NpgsqlConnection connection,PutDashboardWidget request,CancellationToken ct)
    {
        Validate(JsonSerializer.SerializeToElement(new{version=1,arrangement="board",widgets=new[]{request.Widget}}));
        var body=JsonSerializer.Serialize(new{operation="put_widget_v1",widget=request.Widget});
        return SaveCore(connection,request.RequestId,request.ExpectedVersion,body,current=>WithWidget(current,request.Widget),ct);
    }
    private static async Task<JsonElement> SaveCore(NpgsqlConnection connection,Guid requestId,Guid? expectedVersion,string body,Func<JsonElement,JsonElement> layoutOf,CancellationToken ct)
    {
        // Serialize this account's saves so a replay, the version check and the write see one state.
        await using(var guard=new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(tenant_id::text||workspace_id::text||principal_id::text||'dashboard',0)) FROM security.dashboard_identity()",connection))
        {
            await using var reader=await guard.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct))throw new PreviewDeniedException();
        }
        // The hash covers the layout's canonical form and the version it expects.
        await using var prior=new NpgsqlCommand("""
            WITH body AS(SELECT sha256(convert_to($2::jsonb::text||coalesce($3::text,''),'UTF8')) AS hash)
            SELECT r.body_hash=body.hash,r.response::text FROM body
            JOIN presentation.dashboard_layout_requests r ON r.request_id=$1
            """,connection);
        prior.Parameters.AddWithValue(requestId);prior.Parameters.AddWithValue(NpgsqlDbType.Jsonb,body);
        prior.Parameters.Add(new NpgsqlParameter{NpgsqlDbType=NpgsqlDbType.Uuid,Value=(object?)expectedVersion??DBNull.Value});
        await using(var reader=await prior.ExecuteReaderAsync(ct))
        {
            if(await reader.ReadAsync(ct))
                return reader.GetBoolean(0)?Parse(reader.GetString(1)):throw new MarketDataException("dashboard_request_conflict","This request id already saved a different dashboard. Reload before saving again.");
        }
        var current=await Read(connection,ct);
        var version=current.GetProperty("version");
        if((version.ValueKind==JsonValueKind.Null?(Guid?)null:version.GetGuid())!=expectedVersion)throw Conflict();
        var layout=layoutOf(current.GetProperty("layout"));
        await using var command=new NpgsqlCommand("""
            WITH saved AS(
             INSERT INTO presentation.dashboard_layouts(tenant_id,workspace_id,principal_id,version,layout)
             SELECT tenant_id,workspace_id,principal_id,$1,$2 FROM security.dashboard_identity()
             ON CONFLICT(tenant_id,workspace_id,principal_id) DO UPDATE SET version=excluded.version,layout=excluded.layout
             RETURNING tenant_id,workspace_id,principal_id,json_build_object('version',version,'layout',layout)::jsonb AS response)
            INSERT INTO presentation.dashboard_layout_requests(tenant_id,workspace_id,principal_id,request_id,body_hash,response)
            SELECT tenant_id,workspace_id,principal_id,$3,sha256(convert_to($5::jsonb::text||coalesce($4::text,''),'UTF8')),response FROM saved
            RETURNING response::text
            """,connection);
        command.Parameters.AddWithValue(Guid.NewGuid());command.Parameters.AddWithValue(NpgsqlDbType.Jsonb,layout.GetRawText());command.Parameters.AddWithValue(requestId);
        command.Parameters.Add(new NpgsqlParameter{NpgsqlDbType=NpgsqlDbType.Uuid,Value=(object?)expectedVersion??DBNull.Value});
        command.Parameters.AddWithValue(NpgsqlDbType.Jsonb,body);
        return Parse((string)(await command.ExecuteScalarAsync(ct)??throw new PreviewDeniedException()));
    }
}
