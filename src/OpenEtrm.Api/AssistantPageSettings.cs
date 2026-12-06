using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SavePageSettingRequest([property:JsonRequired]Guid OperationId,[property:JsonRequired]string Scope,
    [property:JsonRequired]int ExpectedVersion,[property:JsonRequired]JsonElement Settings);

// An installation's assistant settings as a turn pinned them at ask (D543): "application" for every page, and one per page.
// They only narrow: what the agent version switches on, what the person may do and what the catalog offers still bound
// the assistant. Each setting is allow, deny or absent; an absent one inherits, a page's own setting first, then the
// application's, and with neither the assistant may.
internal sealed class PageSettings
{
    public const string Application="application";
    public static readonly PageSettings None=new(ImmutableDictionary<string,JsonElement>.Empty);
    readonly ImmutableDictionary<string,JsonElement> scopes;
    PageSettings(ImmutableDictionary<string,JsonElement> scopes)=>this.scopes=scopes;

    // Every started turn carries its pinned settings, empty when none were configured; a start without them is a defect.
    public static PageSettings From(JsonElement started)=>started.GetProperty("pageSettings") is {ValueKind:JsonValueKind.Object} pinned
        ?new(pinned.EnumerateObject().ToImmutableDictionary(p=>p.Name,p=>p.Value.Clone(),StringComparer.Ordinal))
        :throw new InvalidOperationException("A started turn carried no pinned assistant settings.");

    string? Choice(string scope,string key)=>scopes.TryGetValue(scope,out var settings)&&settings.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
    string? Entry(string scope,string group,string id)=>scopes.TryGetValue(scope,out var settings)&&settings.TryGetProperty(group,out var entries)&&
        entries.ValueKind==JsonValueKind.Object&&entries.TryGetProperty(id,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
    static bool Allowed(params string?[] inherited)=>inherited.FirstOrDefault(c=>c is not null)!="deny";

    // Whether the assistant reads, discovers and opens a page.
    public bool Opens(string page)=>Allowed(Choice(page,"page"),Choice(Application,"page"));

    // Whether the assistant may use an operation: read it, or propose it for the person's approval. An operation is
    // governed by the page that owns it, where an entry page shows another page's operation too.
    public bool Allows(AssistantOperation operation)
    {
        var kind=operation.RequiresApproval?"proposals":"reads";
        if(!PageReports.All.Contains(operation.Page))return Allowed(Entry(Application,"operations",operation.Id),Choice(Application,kind));
        return Opens(operation.Page)&&Allowed(Entry(operation.Page,"operations",operation.Id),Choice(operation.Page,kind),
            Entry(Application,"operations",operation.Id),Choice(Application,kind));
    }

    // Whether a tool the agent version switches on is offered on a turn asked from a page.
    public bool Offers(string page,string tool)=>Allowed(Entry(page,"tools",tool),Entry(Application,"tools",tool));
}

static class AssistantPageSettings
{
    static readonly string[] Choices=["page","reads","proposals"];

    public static async Task<object> Directory(NpgsqlConnection connection,CancellationToken ct)=>new
    {
        tools=AgentTools.Tools.Select(tool=>tool.Name),
        scopes=new[]{new{id=PageSettings.Application,name="All pages",operations=Operations(null)}}
            .Concat(PageReports.All.Select(page=>new{id=page,name=PageReports.Name(page),operations=Operations(page)})),
        configuration=await ModelProviders.Read(connection,"SELECT assistant.page_setting_directory()::text",[],ct)
    };
    static object[] Operations(string? page)=>[..AssistantOperations.Catalog.Where(o=>page is null||o.Page==page)
        .Select(o=>new{id=o.Id,page=o.Page,effect=o.RequiresApproval?"proposal":"read"})];

    public static Task<JsonElement> Save(NpgsqlConnection connection,SavePageSettingRequest body,CancellationToken ct)=>
        body.OperationId!=Guid.Empty&&Valid(body.Scope,body.Settings)
            ?ModelProviders.Read(connection,"SELECT assistant.save_page_setting($1,$2,$3,$4::jsonb)::text",[body.OperationId,body.Scope,body.ExpectedVersion,body.Settings.GetRawText()],ct)
            :throw new MarketDataException("page_setting_input","Choose the application or a page, and give each setting as allow or deny for a tool or operation it offers.");

    // A scope's settings name only its own choices, tools the application implements and operations of its catalog: of
    // any page for the application, of the page's own for a page.
    internal static bool Valid(string scope,JsonElement settings)
    {
        var application=scope==PageSettings.Application;
        if(!application&&!PageReports.All.Contains(scope)||settings.ValueKind!=JsonValueKind.Object)return false;
        static bool Choice(JsonElement value)=>value.ValueKind==JsonValueKind.String&&value.GetString() is "allow" or "deny";
        foreach(var member in settings.EnumerateObject())
        {
            if(Choices.Contains(member.Name)){if(!Choice(member.Value))return false;continue;}
            if(member.Name is not("tools" or "operations")||member.Value.ValueKind!=JsonValueKind.Object)return false;
            foreach(var entry in member.Value.EnumerateObject())
            {
                var known=member.Name=="tools"?AgentTools.Tools.Any(t=>t.Name==entry.Name)
                    :AssistantOperations.Find(entry.Name) is {} operation&&(application||operation.Page==scope);
                if(!known||!Choice(entry.Value))return false;
            }
        }
        return true;
    }
}
