using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenEtrm.Api;

sealed record WorkspaceArguments(string Kind,string? Page,string? Operation,JsonElement? Input,string? PanelId=null):ToolArguments;

public sealed partial class AgentTools
{
    static ImmutableArray<AgentTool> WorkspaceTools=>[
        WalkthroughTool,
        Tool("read_page_digest",
            """{"type":"object","properties":{"mode":{"type":"string","enum":["overview","controls"]},"panelId":{"type":["string","null"],"minLength":1,"maxLength":64,"pattern":"^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$"}},"required":["mode","panelId"],"additionalProperties":false}""",[AssistantOperations.Permission]),
        Tool("read_workspace_page",
            """{"type":"object","properties":{"page":{"type":"string"}},"required":["page"],"additionalProperties":false}""",[AssistantOperations.Permission]),
        Tool("discover_page_operations",
            """{"type":"object","properties":{"page":{"type":["string","null"],"minLength":1,"maxLength":64},"panelId":{"type":["string","null"],"minLength":1,"maxLength":64,"pattern":"^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$"},"operation":{"type":["string","null"],"minLength":1,"maxLength":128}},"required":["page","panelId","operation"],"additionalProperties":false}""",[AssistantOperations.Permission]),
        Tool("read_page_operation",
            OperationSchema,[AssistantOperations.Permission]),
        Tool("propose_page_action",
            OperationSchema,[AssistantOperations.Permission])
    ];
    const string OperationSchema="""{"type":"object","properties":{"operation":{"type":"string","minLength":1,"maxLength":128},"inputJson":{"type":"string","minLength":2,"maxLength":6144}},"required":["operation","inputJson"],"additionalProperties":false}""";
    static ImmutableArray<ToolOperation> WorkspaceOperations=>[
        new("workspace.walkthrough_v1","present_walkthrough",ToolNeeds.View,WorkspaceAccess,[]),
        new("workspace.digest_v1","read_page_digest",ToolNeeds.View,WorkspaceAccess,[]),
        new("workspace.page_v1","read_workspace_page",ToolNeeds.View,WorkspaceAccess,[]),
        new("workspace.discover_v1","discover_page_operations",ToolNeeds.View,WorkspaceAccess,[]),
        new("workspace.read_v1","read_page_operation",ToolNeeds.View,WorkspaceAccess,[]),
        new("workspace.propose_v1","propose_page_action",ToolNeeds.CurrentOnly,WorkspaceAccess,[])
    ];
    static ImmutableArray<ReadAccess> WorkspaceAccess(PreviewManifest _)=>[new("workspace_access",null,AssistantOperations.Permission)];
    static ToolCall ParseWorkspace(string tool,ToolInput members)
    {
        if(tool=="read_workspace_page")
        {
            members.Exactly("page");
            var page=members.Text("page",1,64);
            if(!PageReports.All.Contains(page))throw ToolInput.Invalid();
            return new(Operations["workspace.page_v1"],new WorkspaceArguments(tool,page,null,null));
        }
        if(tool=="discover_page_operations")
        {
            members.Exactly("page","panelId","operation");
            var page=members.Has("page")?members.Text("page",1,64):null;
            var panelId=members.Has("panelId")?members.Text("panelId",1,64,PageReports.PanelIdPattern()):null;
            if(page is not null&&panelId is not null)throw ToolInput.Invalid();
            if(page is not null&&!PageReports.All.Contains(page)&&page is not ("all" or "mounted" or IssueReports.Page or Perspectives.Page))throw ToolInput.Invalid();
            var operation=members.Has("operation")?members.Text("operation",1,128):null;
            return new(Operations["workspace.discover_v1"],new WorkspaceArguments(tool,page,operation,null,panelId));
        }
        members.Exactly("operation","inputJson");
        var id=members.Text("operation",1,128);
        if(AssistantOperations.Find(id) is null)throw ToolInput.Invalid();
        var input=AssistantWorkspace.ParseInput(members.Formula("inputJson"),tool=="read_page_operation");
        return new(Operations[tool=="read_page_operation"?"workspace.read_v1":"workspace.propose_v1"],new WorkspaceArguments(tool,null,id,input));
    }
    async Task<ToolStep> RunWorkspace(TurnReads turn,TurnTargets targets,string tool,JsonElement input,ToolCall call,WorkspaceArguments arguments,CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(turn.ReadLimit);ct=deadline.Token;
        var access=WorkspaceAccess(database.Manifest);var at=DateTimeOffset.UtcNow;
        try
        {
            var workspace=Workspace??throw new ToolRefusal("operation_unavailable");JsonObject value;
            await database.WithAgent(turn.Agent,turn.ReadLimit,[AssistantOperations.Permission],instant=>at=instant,(_,_)=>Task.FromResult(true),ct);
            access=[..access.Concat(await workspace.SourceAccess(turn,ct)).Distinct()];
            if(arguments.Kind=="propose_page_action")value=await workspace.Propose(turn,arguments.Operation!,arguments.Input!.Value,targets.Steps+1,ct);
            else if(arguments.Kind=="read_page_operation")
            {
                // Keep the actual operation permissions in the source set before execution, including a refusal.
                access=[..access.Concat(AssistantWorkspace.Access(AssistantOperations.RequireRead(arguments.Operation!))).Distinct()];
                var read=await workspace.Read(turn,arguments.Operation!,arguments.Input!.Value,ct,parts:true);value=read.Value;
                access=[..access.Concat(read.Access).Distinct()];
            }
            else if(arguments.Kind=="discover_page_operations"&&arguments.Page=="mounted")
            {
                value=await workspace.DiscoverMounted(turn,arguments.Operation,ct);
            }
            else
            {
                var targetPage=arguments.Page??(PageReports.Panel(turn.PageReport,arguments.PanelId)??throw ToolInput.Invalid()).Kind;
                value=await workspace.Discover(turn,targetPage,arguments.Operation,ct);
                if(arguments.Kind=="read_workspace_page")
                {
                    value["page"]=targetPage;value["presentation"]=WalkthroughPlans.Capabilities(targetPage);
                    var composite=PageReports.Composite(turn.PageReport);
                    MountedPanel? observedPanel=arguments.PanelId is not null
                        ?composite.Find(arguments.PanelId)
                        :composite.Focused.Kind==targetPage
                            ?composite.Focused
                            :composite.Panels.Where(p=>p.Kind==targetPage).ToArray() is [var single]?single:null;
                    var observed=observedPanel is not null&&observedPanel.Kind==targetPage;
                    var selection=observed?observedPanel!.Selection:JsonSerializer.SerializeToElement(new{});
                    value["selection"]=JsonNode.Parse(selection.GetRawText());
                    value["pageStateSource"]=observed?"question":"unobserved";
                    if(PageReports.SelectedRead(targetPage,selection) is {} selected)
                    {
                        // The selected read is answered by its outline where it is too large, and a refusal is reported in its
                        // place, so the rest of the page stays readable.
                        try
                        {
                            var selectedRead=await workspace.Read(turn,selected.Operation!,selected.Input!.Value,ct,parts:true,panelId:observedPanel?.PanelId);
                            value["selectedView"]=selectedRead.Value;access=[..access.Concat(selectedRead.Access).Distinct()];
                        }
                        catch(Exception e) when(e is ToolRefusal||Classify(e) is (_,ToolStepEnd.Refusal))
                        {
                            value["selectedView"]=JsonNode.Parse(Refusal(e is ToolRefusal refused?refused.Code:Classify(e).Item1!));
                        }
                    }
                    else if(targetPage=="physical_operations"&&SelectedGasDay(selection,turn.Pin) is {} gasDay)
                    {
                        // The selected gas day is read as its page reads it, under the turn's pin. A refusal is reported
                        // in place of the day, so the rest of the page stays readable.
                        try
                        {
                            var financial=await workspace.Discover(turn,targetPage,"gas.operations.read_v1",ct);
                            value["context"]=financial["context"]?.DeepClone();
                            gasDay=SelectedGasDay(selection,turn.Pin)!;
                            var dayRead=await workspace.Read(turn,"gas.operations.read_v1",JsonSerializer.SerializeToElement(gasDay),ct);
                            dayRead.Value["inputJson"]=gasDay.ToJsonString();
                            value["selectedView"]=dayRead.Value;access=[..access.Concat(dayRead.Access).Distinct()];
                        }
                        catch(Exception e) when(Classify(e) is (var code,ToolStepEnd.Refusal))
                        {
                            value["selectedView"]=JsonNode.Parse(Refusal(code!));
                        }
                    }
                    var directory=targetPage switch
                    {"risk_jobs"=>"portfolio.risk.jobs_v1","jobs"=>"jobs_v1","delivery_prices"=>"power-imports_v1","interval_series"=>"interval-series_v1",
                        "users_access"=>"admin_v1","gas_setup"=>"gas-setup.catalog_v1","crude_setup"=>"crude-setup.catalog_v1",
                        "facility_quantities"=>selection.TryGetProperty("ledgerId",out var ledger)&&ledger.ValueKind==JsonValueKind.String?"facilities.quantities.read_v1":"facilities.quantities.directory_v1",
                        "crude_parcels"=>selection.TryGetProperty("parcelId",out var parcel)&&parcel.ValueKind==JsonValueKind.String?"crude.parcels.read_v1":"crude.parcels.directory_v1",_=>null};
                    if(directory is not null&&!selection.TryGetProperty("operation",out _))
                    {
                        var operation=AssistantOperations.RequireRead(directory);
                        access=[..access.Concat(AssistantWorkspace.Access(operation)).Distinct()];
                        var native=new JsonObject{["body"]=null,["parameters"]=new JsonObject()};
                        if(directory is "gas-setup.catalog_v1" or "crude-setup.catalog_v1")
                            native["parameters"]!["snapshotId"]=turn.Pin.RequireFrame().Id.ToString();
                        if(targetPage is "facility_quantities" or "crude_parcels")
                        {
                            var financial=await workspace.Discover(turn,targetPage,directory,ct);
                            var certificate=financial["context"]??throw new ToolRefusal("context_required");
                            value["context"]=certificate.DeepClone();
                            native["body"]=new JsonObject{["context"]=new JsonObject{["effectiveOn"]=certificate["effectiveOn"]!.DeepClone(),
                                ["knowledgeMode"]="retained",["retained"]=certificate.DeepClone(),["convention"]=FacilityQuantityStore.Convention}};
                            if(targetPage=="facility_quantities"&&selection.TryGetProperty("ledgerId",out var selectedLedger)&&selectedLedger.ValueKind==JsonValueKind.String)native["body"]!["ledgerId"]=selectedLedger.GetString();
                            if(targetPage=="crude_parcels"&&selection.TryGetProperty("parcelId",out var selectedParcel)&&selectedParcel.ValueKind==JsonValueKind.String)native["body"]!["parcelId"]=selectedParcel.GetString();
                        }
                        var read=await workspace.Read(turn,directory,JsonSerializer.SerializeToElement(native),ct);
                        value["directory"]=read.Value;access=[..access.Concat(read.Access).Distinct()];
                    }
                }
            }
            var (content,issued)=WorkspaceResult(value,arguments.Kind=="read_workspace_page"&&turn.Pin.BusinessDate is null?arguments.Page:null,targets.Next,turn.OutputLimits);
            return new(tool,call.Operation.Id,input,null,at,access,content,ToolStepEnd.Result){Issued=issued,ProposalPage=arguments.Kind=="propose_page_action"?AssistantOperations.Find(arguments.Operation!)!.Page:null,ReadPages=arguments.Kind=="read_workspace_page"?[arguments.Page!]:arguments.Kind=="read_page_operation"?[AssistantOperations.RequireRead(arguments.Operation!).Page]:[]};
        }
        catch(Exception e)
        {
            var (code,end)=Classify(e);
            if(e is ToolRefusal refusal){code=refusal.Code;end=ToolStepEnd.Refusal;}
            return new(tool,call.Operation.Id,input,code,at,access,end==ToolStepEnd.Refusal?Refusal(code!):null,end);
        }
    }
    // The operations read of a selected gas day, with the exact input it is read with: the turn's frame and retained
    // context and the physical gas valuation convention, so the assistant can repeat it for that day.
    internal static JsonObject? SelectedGasDay(JsonElement selection,TurnPin pin)=>
        !pin.Operational&&pin.Frame is {} frame&&selection.TryGetProperty("instrumentType",out var type)&&type.ValueKind==JsonValueKind.String&&type.GetString()==GasPositions.Type&&
        selection.TryGetProperty("tradeId",out var trade)&&trade.ValueKind==JsonValueKind.String&&selection.TryGetProperty("day",out var day)&&day.ValueKind==JsonValueKind.String
            ?new(){["body"]=new JsonObject{["context"]=new JsonObject{["snapshotId"]=frame.Id.ToString(),["convention"]=PhysicalGasStore.Convention,
                ["knowledgeMode"]="retained",["contextId"]=pin.ContextId.ToString()},["tradeId"]=trade.GetString(),["day"]=day.GetString()},["parameters"]=new JsonObject()}
            :null;

    internal static (string Content,ImmutableArray<IssuedTarget> Issued) WorkspaceResult(JsonObject value,string? page,int next,ToolOutputLimits limits)
    {
        ImmutableArray<IssuedTarget> issued=[];
        if(page is not null&&PageReports.Opens(page)&&value["operations"]!.AsArray().Count>0)
        {
            var target=NavigationTargets.Page(page);var handle=NavigationTargets.Handle(next);
            value["target"]=handle;value["targetLabel"]=target.Label;issued=[new(handle,target)];
        }
        var content=Bounded(value,CountRows(value),limits)??throw new ToolRefusal("result_too_large");
        return(content,issued);
    }
    internal static int CountRows(JsonNode? node)=>node switch
    {JsonArray array=>(array.Any(n=>n is JsonObject)?array.Count:0)+array.Sum(CountRows),JsonObject obj=>obj.Sum(p=>CountRows(p.Value)),_=>0};
}
