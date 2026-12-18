using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;

// D562: Panel-scoped assistant prompt governance and canonical composite page_report cutover.
static class AssistantPanelScopeChecks
{
    static readonly Guid CurveId=Guid.Parse("71000000-0000-4000-8000-000000000010");
    static readonly Guid ContextId=Guid.Parse("71000000-0000-4000-8000-000000000011");

    public static void Run()
    {
        Require(RuntimeSet.Turns=="turns_v24","runtime set advances to turns_v24");
        Require(RuntimeSet.MaxMountedPanels==6,"maximum mounted panels is 6");
        Require(RuntimeSet.PageReportBytes==12288,"composite page_report limit is 12 KiB");
        Require(RuntimeSet.PanelPromptBudget==18000,"combined panel-prompt budget is 18,000 characters");

        CompositeValidation();
        PanelPromptOrdering();
        MultiPanelDispatchAndSettings();
        Console.WriteLine("PASS assistant panel scopes: composite page_report, panelPrompts ordering, multi-panel dispatch, and per-panel settings isolation");
    }

    static JsonElement Json(string raw)=>JsonDocument.Parse(raw).RootElement.Clone();

    static string? ErrorCode(Action action)
    {
        try{action();return null;}
        catch(MarketDataException e){return e.Code;}
        catch(ToolRefusal e){return e.Code;}
    }

    static void CompositeValidation()
    {
        var single=Json("""{"panels":[{"panelId":"main","kind":"curves","selection":{"view":"curves","curve":null}}],"focusedPanelId":"main"}""");
        PageReports.Require(single);
        Require(PageReports.Focused(single) is {PanelId:"main",Kind:"curves"},"single-panel report resolves focused panel");

        var composed=Json($$$"""
        {
          "panels":[
            {"panelId":"p_iso","kind":"iso_auctions","selection":{}},
            {"panelId":"p_curves","kind":"curves","selection":{"view":"curves","curve":null}},
            {"panelId":"p_blotter","kind":"blotter","selection":{"view":"blotter","mode":"trades","bookIds":[],"portfolioIds":[],"groupBy":[],"measures":[],"tradeId":null,"instrumentType":null,"revision":null},
             "layout":{"pane":{"details":true,"charts":false},"poppedOut":false}},
            {"panelId":"p_custom","kind":"custom_curves","selection":{"curve":"{{{CurveId}}}","unsaved":true}}
          ],
          "focusedPanelId":"p_curves"
        }
        """);
        PageReports.Require(composed);
        var parsed=PageReports.Composite(composed);
        Require(parsed.Panels.Length==4&&parsed.Focused.PanelId=="p_curves"&&parsed.Focused.Kind=="curves",
            "multi-panel composite report validates all panels and tracks focusedPanelId");
        Require(PageReports.Dispatch(composed) is {Page:"curves",PanelId:"p_curves",Call.Operation.Id:"market_data.curves_v1"},
            "default Dispatch targets focusedPanelId");
        Require(PageReports.Dispatch(composed,"p_blotter") is {Page:"blotter",PanelId:"p_blotter",Call.Operation.Id:"trades.blotter_v1",Layout:{Details:true,Charts:false,PoppedOut:false}},
            "explicit panelId Dispatch targets another mounted panel with its own layout");
        Require(PageReports.Dispatch(composed,"p_iso") is null,"unsupported mounted panel has no read dispatch");
        Require(PageReports.HoldsUnsaved(composed,CurveId),"HoldsUnsaved detects unsaved edits in any mounted custom_curves panel");
        Require(!PageReports.HoldsUnsaved(composed,Guid.NewGuid()),"HoldsUnsaved does not flag unrelated curves");

        // Six mounted panels are admitted; seven are refused.
        static JsonElement CurveDock(int count,string focused)=>JsonSerializer.SerializeToElement(new
        {
            panels=Enumerable.Range(1,count).Select(i=>new{panelId=$"p{i}",kind="curves",selection=new{view="curves",curve=(string?)null}}).ToArray(),
            focusedPanelId=focused
        });
        PageReports.Require(CurveDock(6,"p6"));
        Require(ErrorCode(()=>PageReports.Require(CurveDock(7,"p1")))=="page_report_invalid",
            "more than 6 mounted panels is refused");

        // Operational check requires every mounted panel to be operational.
        var opOnly=Json("""{"panels":[{"panelId":"p1","kind":"jobs","selection":{"view":"jobs","job":null,"page":0,"before":null}},{"panelId":"p2","kind":"risk_jobs","selection":{"view":"reports"}}],"focusedPanelId":"p1"}""");
        var mixedOp=Json("""{"panels":[{"panelId":"p1","kind":"jobs","selection":{"view":"jobs","job":null,"page":0,"before":null}},{"panelId":"p2","kind":"curves","selection":{"view":"curves","curve":null}}],"focusedPanelId":"p1"}""");
        PageReports.Require(opOnly);PageReports.Require(mixedOp);
        Require(PageReports.Operational(opOnly),"all-operational composite dock is operational");
        Require(!PageReports.Operational(mixedOp),"mixed operational and market dock is not operational");

        // Consistent vs conflicting businessDate across panels.
        var sameDate=Json("""{"panels":[{"panelId":"p1","kind":"facility_quantities","selection":{},"businessDate":"2026-04-15"},{"panelId":"p2","kind":"physical_operations","selection":{},"businessDate":"2026-04-15"}],"focusedPanelId":"p1"}""");
        PageReports.Require(sameDate);
        Require(PageReports.BusinessDate(sameDate)==new DateOnly(2026,4,15),"consistent businessDate across panels resolves cleanly");
        var diffDate=Json("""{"panels":[{"panelId":"p1","kind":"facility_quantities","selection":{},"businessDate":"2026-04-15"},{"panelId":"p2","kind":"physical_operations","selection":{},"businessDate":"2026-04-16"}],"focusedPanelId":"p1"}""");
        Require(ErrorCode(()=>PageReports.Require(diffDate))=="page_report_invalid","conflicting businessDate across panels is refused");

        // Legacy flat report and malformed composite shapes are strictly refused (D541).
        foreach(var invalid in new[]
        {
            """{"page":"curves","selection":{"view":"curves","curve":null}}""",
            """{"panels":[],"focusedPanelId":"main"}""",
            """{"panels":[{"panelId":"p1","kind":"curves","selection":{"view":"curves","curve":null}},{"panelId":"p1","kind":"curves","selection":{"view":"curves","curve":null}}],"focusedPanelId":"p1"}""",
            """{"panels":[{"panelId":"p1","kind":"curves","selection":{"view":"curves","curve":null}}],"focusedPanelId":"p2"}""",
            """{"panels":[{"panelId":"p1","kind":"unknown_panel","selection":{}}],"focusedPanelId":"p1"}""",
            """{"panels":[{"panelId":"bad id!","kind":"curves","selection":{"view":"curves","curve":null}}],"focusedPanelId":"bad id!"}""",
            """{"panels":[{"panelId":"p1","kind":"curves","selection":{"view":"curves","curve":null},"layout":{"pane":{"details":false,"charts":false},"poppedOut":false}}],"focusedPanelId":"p1"}""",
            """{"panels":[{"panelId":"p1","kind":"curves","selection":{"view":"curves","curve":null}}],"focusedPanelId":"p1","extra":1}"""
        })
            Require(ErrorCode(()=>PageReports.Require(Json(invalid)))=="page_report_invalid",$"invalid report refused: {invalid}");

        // Over 12 KiB report refused.
        var bigSearch=new string('a',160);
        var pad=new string('x',50);
        var huge=JsonSerializer.SerializeToElement(new
        {
            panels=Enumerable.Range(1,6).Select(i=>new{panelId=$"panel_{pad}_{i}",kind="reference_data",selection=new{table="currencies",search=bigSearch}}).ToArray(),
            focusedPanelId=$"panel_{pad}_1"
        });
        PageReports.Require(huge);
        static object LargeBlotterPanel(string panelId,int bPrefix,int pPrefix)=>new
        {
            panelId,
            kind="blotter",
            selection=new
            {
                view="blotter",mode="trades",
                bookIds=Enumerable.Range(1,64).Select(i=>$"{bPrefix:00}000000-0000-4000-8000-{i:000000000000}").ToArray(),
                portfolioIds=Enumerable.Range(1,64).Select(i=>$"{pPrefix:00}000000-0000-4000-8000-{i:000000000000}").ToArray(),
                groupBy=Array.Empty<string>(),measures=Array.Empty<string>(),
                tradeId=(string?)null,instrumentType=(string?)null,revision=(int?)null
            }
        };
        var oversized=JsonSerializer.SerializeToElement(new
        {
            panels=new[]{LargeBlotterPanel("p1",71,72),LargeBlotterPanel("p2",73,74),LargeBlotterPanel("p3",75,76)},
            focusedPanelId="p1"
        });
        Require(ErrorCode(()=>PageReports.Require(oversized))=="page_report_invalid","composite report above 12,288 bytes is refused");
    }

    static void PanelPromptOrdering()
    {
        var report=Json("""
        {
          "panels":[
            {"panelId":"p1","kind":"blotter","selection":{"view":"blotter","mode":"trades","bookIds":[],"portfolioIds":[],"groupBy":[],"measures":[],"tradeId":null,"instrumentType":null,"revision":null}},
            {"panelId":"p2","kind":"curves","selection":{"view":"curves","curve":null}},
            {"panelId":"p3","kind":"blotter","selection":{"view":"blotter","mode":"trades","bookIds":[],"portfolioIds":[],"groupBy":[],"measures":[],"tradeId":null,"instrumentType":null,"revision":null}},
            {"panelId":"p4","kind":"iso_auctions","selection":{}}
          ],
          "focusedPanelId":"p2"
        }
        """);
        var started=Json("""
        {
          "applicationPrompt":"App guidance.",
          "instructions":"Agent guidance.",
          "panelPrompts":{
            "blotter":"Blotter guidance.",
            "curves":"Curves guidance.",
            "iso_auctions":""
          }
        }
        """);
        var instructions=TurnWorker.Instructions(started,report);
        Require(instructions=="App guidance.\n\nAgent guidance.\n\nCurves guidance.\n\nBlotter guidance.",
            "Instructions joins application, agent, then deduplicated non-empty panelPrompts focused-first then mount-order");

        var legacyOnly=Json("""{"instructions":"Agent only.","pagePrompt":"Legacy ignored.","panelPrompts":{}}""");
        Require(TurnWorker.Instructions(legacyOnly,report)=="Agent only.","legacy pagePrompt field is ignored under D541");
        Require(AgentTurns.Refusal("panel_prompt_budget_exceeded").Contains("18,000",StringComparison.Ordinal),
            "panel_prompt_budget_exceeded refusal states the 18,000-character limit in plain language");
    }

    static void MultiPanelDispatchAndSettings()
    {
        var report=Json("""
        {
          "panels":[
            {"panelId":"p_curves","kind":"curves","selection":{"view":"curves","curve":null}},
            {"panelId":"p_blotter","kind":"blotter","selection":{"view":"blotter","mode":"trades","bookIds":[],"portfolioIds":[],"groupBy":[],"measures":[],"tradeId":null,"instrumentType":null,"revision":null}},
            {"panelId":"p_iso","kind":"iso_auctions","selection":{}}
          ],
          "focusedPanelId":"p_curves"
        }
        """);
        var settings=PageSettings.From(Json("""
        {
          "pageSettings":{
            "blotter":{"tools":{"read_current_page":"deny"}},
            "curves":{"page":"allow"}
          }
        }
        """));
        Require(settings.Offers(["curves","blotter"],"read_current_page"),
            "tool is offered to the model when at least one mounted panel allows it");
        Require(!settings.Offers(["blotter"],"read_current_page"),
            "tool is not offered when every mounted panel denies it");

        var pin=TurnPin.Deferred("retained",ContextId,null,null);
        var turn=new TurnReads(pin,new("agent",Guid.NewGuid()),report,
            ["read_current_page","read_market_data","read_trades","read_page_digest","discover_page_operations"],
            Guid.NewGuid(),TimeSpan.FromSeconds(15),new(500,65536)){Settings=settings};

        var (focusedCall,focusedRead)=AgentTools.Requested(turn,new("t1","read_current_page",Json("""{"panelId":null}""")));
        Require(focusedCall.Operation.Id=="market_data.curves_v1"&&focusedRead is {Page:"curves",PanelId:"p_curves"},
            "read_current_page with null panelId dispatches focused panel");

        Require(ErrorCode(()=>AgentTools.Requested(turn,new("t2","read_current_page",Json("""{"panelId":"p_blotter"}"""))))==
            "page_setting_denied","read_current_page refuses panelId when that panel's PageSettings deny read_current_page");

        var openTurn=turn with{Settings=PageSettings.None};
        var (blotterCall,blotterRead)=AgentTools.Requested(openTurn,new("t3","read_current_page",Json("""{"panelId":"p_blotter"}""")));
        Require(blotterCall.Operation.Id=="trades.blotter_v1"&&blotterRead is {Page:"blotter",PanelId:"p_blotter"},
            "read_current_page with explicit panelId dispatches another mounted panel when allowed");

        Require(ErrorCode(()=>AgentTools.Requested(openTurn,new("t4","read_current_page",Json("""{"panelId":"p_iso"}"""))))==
            "page_not_supported","read_current_page on mounted unsupported panel refuses page_not_supported");
        Require(ErrorCode(()=>AgentTools.Requested(openTurn,new("t5","read_current_page",Json("""{"panelId":"missing"}"""))))==
            "tool_arguments_invalid","read_current_page on unmounted panelId refuses tool_arguments_invalid");
        // A model's request that leaves panelId out reads as null, the focused panel (D585); another member is refused.
        var (omittedCall,omittedRead)=AgentTools.Requested(turn,new("t6","read_current_page",Json("{}")));
        Require(omittedCall.Operation.Id==focusedCall.Operation.Id&&omittedRead==focusedRead,
            "read_current_page without panelId dispatches the focused panel, as with panelId null");
        Require(ErrorCode(()=>AgentTools.Requested(openTurn,new("t7","read_current_page",Json("""{"panel":"p_blotter"}"""))))==
            "tool_arguments_invalid","read_current_page refuses a member it does not take");

        // read_page_digest requires mode + panelId
        Require(AgentTools.Parse("read_page_digest",Json("""{"mode":"overview","panelId":null}""")).Arguments is DigestArguments{Mode:"overview",PanelId:null},
            "read_page_digest parses null panelId");
        Require(AgentTools.Parse("read_page_digest",Json("""{"mode":"controls","panelId":"p_blotter"}""")).Arguments is DigestArguments{Mode:"controls",PanelId:"p_blotter"},
            "read_page_digest parses explicit panelId");
        Require(ErrorCode(()=>AgentTools.Parse("read_page_digest",Json("""{"mode":"overview"}""")))=="tool_arguments_invalid"
            &&AgentTools.Parse("read_page_digest",Json("""{"mode":"overview"}"""),fromModel:true).Arguments is DigestArguments{Mode:"overview",PanelId:null}
            &&ErrorCode(()=>AgentTools.Parse("read_page_digest",Json("""{"panelId":null}"""),fromModel:true))=="tool_arguments_invalid",
            "read_page_digest reads a model's request without panelId as the focused panel, still needs its mode, and refuses any other input that leaves panelId out");

        // discover_page_operations supports page, panelId, mounted, or both null (focused panel), never both page and panelId
        Require(AgentTools.Parse("discover_page_operations",Json("""{"page":null,"panelId":null,"operation":null}""")).Arguments is WorkspaceArguments{Page:null,PanelId:null,Operation:null},
            "discover_page_operations accepts both page and panelId null for focused panel");
        Require(AgentTools.Parse("discover_page_operations",Json("""{"page":null,"panelId":"p_blotter","operation":null}""")).Arguments is WorkspaceArguments{Page:null,PanelId:"p_blotter",Operation:null},
            "discover_page_operations accepts explicit panelId");
        Require(AgentTools.Parse("discover_page_operations",Json("""{"page":"mounted","panelId":null,"operation":null}""")).Arguments is WorkspaceArguments{Page:"mounted",PanelId:null,Operation:null},
            "discover_page_operations accepts page='mounted'");
        Require(ErrorCode(()=>AgentTools.Parse("discover_page_operations",Json("""{"page":"curves","panelId":"p_curves","operation":null}""")))=="tool_arguments_invalid",
            "discover_page_operations refuses both page and panelId");

        // Adversarial regression checks (Findings 1, 4, 7, 9):
        var closedAndDenied=PageSettings.From(Json("""
        {
          "pageSettings":{
            "curves":{"page":"deny"},
            "blotter":{"tools":{"read_current_page":"deny","search_chat_history":"deny","present_walkthrough":"deny"}}
          }
        }
        """));
        Require(!closedAndDenied.Offers(["curves","blotter"],"read_current_page"),
            "mounted-only tool is not offered when one panel is page-denied and the other denies the tool");
        Require(!closedAndDenied.Offers(["curves","blotter"],"search_chat_history"),
            "turn-global search_chat_history is not offered when any mounted panel denies it");
        var historyTurn=turn with{Tools=["search_chat_history"],SearchHistory=true,Settings=closedAndDenied};
        Require(ErrorCode(()=>AgentTools.Requested(historyTurn,new("t7","search_chat_history",Json("""{"query":"test","before":null}"""))))==
            "page_setting_denied","search_chat_history refuses page_setting_denied when any mounted panel denies it");

        // WalkthroughPlans denies present_walkthrough when target panel's PageSettings deny that tool
        var walkTargets=new TurnTargets();
        walkTargets.Published(new("read_page_digest","workspace.digest_v1",null,null,DateTimeOffset.UtcNow,[],"{}",ToolStepEnd.Result){ReadPages=["blotter"],Issued=[new("n1",NavigationTargets.Page("blotter"))]});
        var blotterFocused=Json("""{"panels":[{"panelId":"p_blotter","kind":"blotter","selection":{"view":"blotter","mode":"trades","bookIds":[],"portfolioIds":[],"groupBy":[],"measures":[],"tradeId":null,"instrumentType":null,"revision":null}},{"panelId":"p_iso","kind":"iso_auctions","selection":{}}],"focusedPanelId":"p_blotter"}""");
        Require(ErrorCode(()=>WalkthroughPlans.Validate(Json("""[{"kind":"pause","page":"blotter"}]"""),blotterFocused,"",walkTargets,pin,closedAndDenied))==
            "page_setting_denied","WalkthroughPlans refuses present_walkthrough when denied on focused page");
        Require(ErrorCode(()=>WalkthroughPlans.Validate(Json("""[{"kind":"go","target":"n1"}]"""),report,"",walkTargets,pin,closedAndDenied))==
            "page_setting_denied","WalkthroughPlans refuses present_walkthrough go step when denied on target page");

        // TurnWorker.Instructions excludes unmounted panelPrompts keys and PageSettings-closed panels
        var filteredStart=Json("""
        {
          "applicationPrompt":"App.",
          "instructions":"Agent.",
          "panelPrompts":{"curves":"Curves hidden.","blotter":"Blotter shown.","jobs":"Unmounted ignored."},
          "pageSettings":{"curves":{"page":"deny"}}
        }
        """);
        Require(TurnWorker.Instructions(filteredStart,report)=="App.\n\nAgent.\n\nBlotter shown.",
            "TurnWorker.Instructions omits unmounted keys and PageSettings-closed panel prompts");

        // TurnPin.From catches ToolRefusal from malformed stored page reports as InvalidOperationException
        var badStoredReport=Json("""{"panels":[{"panelId":"p1","kind":"facility_quantities","selection":{},"businessDate":"2026-02-31"}],"focusedPanelId":"p1"}""");
        var catalogId=Guid.NewGuid();
        var manifest=new PreviewManifest("synthetic",catalogId,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),[],null);
        var threwInvalid=false;
        try
        {
            _=TurnPin.From(Json($$"""{"mode":"retained","contextId":"{{ContextId}}","cutoff":"2026-04-15T12:00:00Z","frameId":null}"""),Json("null"),catalogId,manifest,badStoredReport);
        }
        catch(InvalidOperationException){threwInvalid=true;}
        Require(threwInvalid,"TurnPin.From translates ToolRefusal into InvalidOperationException instead of leaking it");

        // PageReports.Require accounts for PostgreSQL jsonb::text expansion (',' and ':')
        var manyPairs=string.Join(",",Enumerable.Range(0,950).Select(i=>$"\"k{i:D4}\":\"v\""));
        var compactDense="{\"panels\":[{\"panelId\":\"main\",\"kind\":\"dashboard\",\"selection\":{}},{\"panelId\":\"p2\",\"kind\":\"blotter\",\"selection\":{\"view\":\"blotter\",\"mode\":\"trades\",\"bookIds\":[],\"portfolioIds\":[],\"groupBy\":[],\"measures\":[],\"tradeId\":null,\"instrumentType\":null,\"revision\":null},\"focus\":{\"tradeIds\":[],\"pivotCell\":{\"keys\":{"+manyPairs+"},\"measure\":\"presentValue\"}}}],\"focusedPanelId\":\"main\"}";
        Require(System.Text.Encoding.UTF8.GetByteCount(compactDense)<=12288,"test fixture fits compact UTF-8 bytes");
        Require(ErrorCode(()=>PageReports.Require(Json(compactDense)))=="page_report_invalid",
            "PageReports.Require rejects compact report whose PostgreSQL jsonb::text expansion exceeds 12,288 bytes");
    }

    static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
}
