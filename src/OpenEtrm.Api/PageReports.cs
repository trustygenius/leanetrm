using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

// A panel's page kind, the read its selection names once parsed, any Blotter layout it states, and its mounted panelId.
sealed record PageRead(string Page,ToolCall? Call,BlotterLayout? Layout,bool SupportsRead=true,string PanelId="main");

// One mounted panel inside a canonical composite page report (D562).
sealed record MountedPanel(string PanelId,string Kind,JsonElement Selection,JsonElement Raw,ToolCall? Call,BlotterLayout? Layout,DateOnly? BusinessDate,bool SupportsRead=true);

// Canonical composite page report (D562): 1..6 mounted panels with distinct panelIds and an explicit focusedPanelId.
sealed record CompositePageReport(ImmutableArray<MountedPanel> Panels,string FocusedPanelId)
{
    public MountedPanel Focused=>Panels.Single(p=>p.PanelId==FocusedPanelId);
    public MountedPanel? Find(string? panelId)=>panelId is null?Focused:Panels.FirstOrDefault(p=>p.PanelId==panelId);
    public ImmutableArray<string> Kinds=>[..Panels.Select(p=>p.Kind).Distinct(StringComparer.Ordinal)];
    // Focused panel kind first, then remaining mounted panels in mount order, deduplicated.
    public ImmutableArray<string> OrderedKinds=>[..new[]{Focused.Kind}.Concat(Panels.Select(p=>p.Kind)).Distinct(StringComparer.Ordinal)];
}

// What the Blotter showed of its panes and window when the question was asked (D271): whether its details and charts were
// open, each the shown tab of its group in the panes as drawn and not put away, and whether it was in a window of its own.
sealed record BlotterLayout(bool Details,bool Charts,bool PoppedOut);

// The mounted panels a question was asked from (docs/ai-assistant.md §7.3, §8, D562): exactly {"panels","focusedPanelId"}
// with 1..6 panels (standalone pages emit a 1-element array with panelId "main"), each carrying {"panelId","kind","selection"}
// and optional Blotter/operating fields. Ask refuses any other report (including legacy flat reports) before admission,
// and multi-panel tools dispatch the stored report with the same parser.
static partial class PageReports
{
    // A page/panel kind: the tool that reads it, the operations behind the views it shows and, for a kind the assistant reads,
    // the name navigation targets label it with and whether Navigate opens it (D250).
    sealed record Page(string? Tool,ImmutableHashSet<string> Operations,string? Name,bool Navigable=true,Func<ToolCall,bool>? ShowsFilter=null);

    static readonly ImmutableDictionary<string,Page> Pages=BuildPages();
    static ImmutableDictionary<string,Page> BuildPages()
    {
        var pages=new Dictionary<string,Page>(StringComparer.Ordinal)
        {
            ["curves"]=new("read_market_data",["market_data.curves_v1","market_data.curve_v1","market_data.observations_v1"],"Curves & prices"),
            ["contract_definitions"]=new("read_market_data",["market_data.contract_definitions_v1"],"Contract definitions"),
            ["schedules"]=new("read_schedules",["schedules.library_v1"],"Schedules"),
            ["power_tous"]=new("read_schedules",["schedules.tou_products_v1","schedules.power_hours_v1"],"Power TOUs"),
            ["reference_data"]=new("read_reference_data",["reference_data.table_v1"],"Reference data"),
            ["parties"]=new("read_trade_parties",["trade_parties.versions_v1"],"Entities & counterparties"),
            ["blotter"]=new("read_trades",["trades.blotter_v1","trades.trade_v1","trades.futures_option_catalog_v2"],"Blotter"),
            ["custom_curves"]=new("read_custom_curves",["custom_curves.catalog_v1","custom_curves.prepare_v1","custom_curves.save_draft_v1"],"Curve builder"),
            ["jobs"]=new("read_jobs",["jobs.list_v1","jobs.history_v1"],"Jobs"),
            ["blotter_risk"]=Workspace("Blotter risk"),["blotter_risk_lens"]=Workspace("Blotter risk lens"),["blotter_new_trade"]=Workspace("New trade"),["blotter_new_future"]=Workspace("New futures trade"),["blotter_new_swap"]=Workspace("New swap"),["blotter_new_gas"]=Unsupported("New physical gas trade"),["blotter_new_park_loan"]=Unsupported("New Park and Loan agreement"),["blotter_new_crude"]=Unsupported("New physical crude trade"),["blotter_new_lng"]=Unsupported("New physical LNG cargo"),["blotter_new_gas_storage"]=Unsupported("New gas storage contract"),["blotter_new_option"]=Workspace("New futures option trade"),
            ["blotter_new_fx"]=Unsupported("New FX hedge"),["blotter_fx_trade"]=Unsupported("Saved FX hedge"),["dashboard"]=Workspace("Dashboard"),["vol_surfaces"]=Workspace("Vol surfaces"),["options"]=Workspace("Options"),
            ["blotter_new_transport"]=Unsupported("New Transport agreement"),
            ["facility_definitions"]=Unsupported("Facility definitions"),["facility_activity"]=Unsupported("Physical facility activity"),["transport_capacity"]=Unsupported("Transport capacity"),["transport_route_plans"]=Unsupported("Transport route plans"),
            ["delivery_workbench_gas"]=Unsupported("Gas delivery workbench"),["delivery_workbench_crude"]=Unsupported("Crude delivery workbench"),["crude_inventory"]=Unsupported("Crude in store"),["crude_parcels"]=new("read_workspace_page",["workspace.page_v1"],"Crude parcels and movements",false),
            ["facility_outlook"]=Unsupported("Gas day position"),["facility_trades"]=Unsupported("Trades and volumes"),["curve_definitions"]=Unsupported("Curve definitions"),// Surface definitions is read where it is shown; its target opens Vol surfaces, from which a person opens it (D550).
            ["vol_surface_definitions"]=new("read_workspace_page",["workspace.page_v1"],"Surface definitions",false),
            ["lifecycle"]=Workspace("Lifecycle"),["physical_operations"]=Workspace("Physical operations"),["facility_quantities"]=new("read_workspace_page",["workspace.page_v1"],"Facilities",false),["gas_setup"]=Workspace("Gas delivery setup"),["crude_setup"]=Workspace("Crude delivery setup"),["physical_gas"]=Unsupported("Physical gas bookings"),["physical_crude"]=Unsupported("Physical crude bookings"),["risk_jobs"]=Workspace("Risk"),["delivery_prices"]=Workspace("Delivery prices"),["interval_series"]=Workspace("Interval data"),
            ["interval_curves"]=Workspace("Hourly / sub-hourly curves"),["users_access"]=Workspace("Users & access"),["settings_ai"]=Workspace("AI settings")
        };
        foreach(var page in OpenEtrm.Api.Modules.HostProductModules.Default.PageReports)
            pages.Add(page.PageId,new(page.Tool,page.Operations,page.Name,page.Navigable,page.ShowsFilter));
        return pages.ToImmutableDictionary(StringComparer.Ordinal);
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\z")] internal static partial Regex PanelIdPattern();

    static Page Unsupported(string name)=>new(null,[],name);
    static Page Workspace(string name)=>new("read_workspace_page",["workspace.page_v1"],name);
    internal static IEnumerable<string> All=>Pages.Keys.Order(StringComparer.Ordinal);
    internal static bool Operational(string page)=>page is "users_access" or "settings_ai" or "jobs" or "risk_jobs" or "delivery_prices" or "interval_series";
    internal static bool Operational(JsonElement report)=>ParseComposite(report) is {} composite&&composite.Panels.All(p=>Operational(p.Kind));

    // The pages the Blotter reports, which alone may state its layout.
    static readonly ImmutableHashSet<string> BlotterPages=[
        "blotter_new_transport","blotter_new_fx","blotter_fx_trade","blotter","blotter_risk","blotter_risk_lens","blotter_new_trade","blotter_new_future","blotter_new_swap","blotter_new_gas","blotter_new_park_loan","blotter_new_option","blotter_new_crude","blotter_new_lng","blotter_new_gas_storage",
        ..OpenEtrm.Api.Modules.HostProductModules.Default.PageReports.Where(p=>p.IsBlotterPage).Select(p=>p.PageId)];

    // The pages the assistant reads, those Navigate opens, and those it does not read.
    internal static IEnumerable<string> Supported=>Pages.Where(p=>p.Value.Tool is not null).Select(p=>p.Key);
    internal static IEnumerable<string> Navigable=>Pages.Where(p=>p.Value is {Tool:not null,Navigable:true}).Select(p=>p.Key);
    internal static IEnumerable<string> NotSupported=>Pages.Where(p=>p.Value.Tool is null).Select(p=>p.Key);
    internal static bool Opens(string page)=>Pages[page] is {Tool:not null,Navigable:true};

    // A page the assistant reads: its read tool, the operations behind the views it shows and its name; and the page an
    // operation reads.
    internal static string Tool(string page)=>Pages[page].Tool??throw new InvalidOperationException("The assistant does not read this page.");
    internal static ImmutableHashSet<string> Operations(string page)=>Pages[page].Operations;
    internal static string Name(string page)=>Pages[page].Name??throw new InvalidOperationException("The assistant does not read this page.");
    // An operation two pages show belongs to the one Navigate opens.
    internal static string PageOf(string operation)
    {
        var pages=Pages.Where(p=>p.Value.Operations.Contains(operation)).ToArray();
        return (pages.Length==1?pages[0]:pages.Single(p=>p.Value.Navigable)).Key;
    }

    // A report ask accepts, or page_report_invalid.
    public static void Require(JsonElement report)
    {
        if(ParseComposite(report) is not {} composite||composite.Panels.Any(p=>p.SupportsRead&&p.Call is null&&Pages[p.Kind].Tool is not null))
            throw new MarketDataException("page_report_invalid","Name the open panels you asked from, from the supported set, with their selections in the documented form.");
    }

    internal static CompositePageReport Composite(JsonElement report)=>
        ParseComposite(report)??throw new InvalidOperationException("The stored page report is invalid.");

    internal static MountedPanel Focused(JsonElement report)=>Composite(report).Focused;

    internal static MountedPanel? Panel(JsonElement report,string? panelId=null)=>ParseComposite(report)?.Find(panelId);

    internal static bool TryOrderedKinds(JsonElement report,out ImmutableArray<string> kinds)
    {
        if(ParseComposite(report) is {} composite){kinds=composite.OrderedKinds;return true;}
        if(report.ValueKind==JsonValueKind.Object&&report.TryGetProperty("panels",out var panels)&&panels.ValueKind==JsonValueKind.Array
            &&report.TryGetProperty("focusedPanelId",out var focused)&&focused.ValueKind==JsonValueKind.String)
        {
            var focusedId=focused.GetString()!;
            string? focusedKind=null;
            var all=new List<string>();
            foreach(var elem in panels.EnumerateArray())
            {
                if(elem.ValueKind!=JsonValueKind.Object||!elem.TryGetProperty("kind",out var kindEl)||kindEl.ValueKind!=JsonValueKind.String)continue;
                var kind=kindEl.GetString()!;
                all.Add(kind);
                if(elem.TryGetProperty("panelId",out var idEl)&&idEl.ValueKind==JsonValueKind.String&&idEl.GetString()==focusedId)
                    focusedKind=kind;
            }
            if(all.Count>0)
            {
                kinds=[..(focusedKind is not null?new[]{focusedKind}.Concat(all):all).Distinct(StringComparer.Ordinal)];
                return true;
            }
        }
        kinds=[];return false;
    }

    // The stored report's target panel read: none for an unsupported panel, and no Call for a selection that does not parse.
    public static PageRead? Dispatch(JsonElement report,string? panelId=null)=>
        Panel(report,panelId) is {SupportsRead:true} panel&&Pages[panel.Kind].Tool is not null
            ?new(panel.Kind,panel.Call,panel.Layout,true,panel.PanelId):null;

    internal static BlotterDigestView? DigestView(JsonElement report,string? panelId=null)
    {
        if(Panel(report,panelId) is not {} panel)return null;
        if(panel.Raw.TryGetProperty("view",out var view))return BlotterDigestView.Parse(view);
        if(panel.Call?.Arguments is BlotterArguments blotter)
            return new(blotter.View.Mode!,blotter.View.BookIds,blotter.View.PortfolioIds,blotter.View.GroupBy,blotter.View.Measures,null);
        return null;
    }

    // Facility and physical cash panels have an operating date independent of a pricing frame. All mounted panels that
    // report a businessDate must agree on the same date; conflicting dates are refused.
    internal static DateOnly? BusinessDate(JsonElement report)
    {
        if(report.ValueKind!=JsonValueKind.Object||!report.TryGetProperty("panels",out var panels)||panels.ValueKind!=JsonValueKind.Array)
            throw ToolInput.Invalid();
        DateOnly? common=null;
        foreach(var elem in panels.EnumerateArray())
        {
            if(elem.ValueKind!=JsonValueKind.Object)throw ToolInput.Invalid();
            if(PanelBusinessDate(elem) is not {} day)continue;
            if(common is not null&&common.Value!=day)throw ToolInput.Invalid();
            common=day;
        }
        return common;
    }

    static DateOnly? PanelBusinessDate(JsonElement panel)
    {
        if(!panel.TryGetProperty("businessDate",out var date))return null;
        if(!panel.TryGetProperty("kind",out var kind)||kind.ValueKind!=JsonValueKind.String
            ||kind.GetString() is not ("facility_quantities" or "physical_operations" or "crude_parcels")
            ||date.ValueKind!=JsonValueKind.String
            ||!DateOnly.TryParseExact(date.GetString(),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day))
            throw ToolInput.Invalid();
        return day;
    }

    static CompositePageReport? ParseComposite(JsonElement report)
    {
        if(report.ValueKind!=JsonValueKind.Object)return null;
        var raw=report.GetRawText();
        if(Encoding.UTF8.GetByteCount(raw)+raw.Count(c=>c is ',' or ':')>RuntimeSet.PageReportBytes)return null;
        var fields=report.EnumerateObject().Select(m=>m.Name).ToArray();
        if(fields.Distinct(StringComparer.Ordinal).Count()!=fields.Length)return null;
        if(!fields.Order(StringComparer.Ordinal).SequenceEqual(["focusedPanelId","panels"]))return null;
        var panelsEl=report.GetProperty("panels");
        var focusedEl=report.GetProperty("focusedPanelId");
        if(panelsEl.ValueKind!=JsonValueKind.Array||focusedEl.ValueKind!=JsonValueKind.String)return null;
        var focusedId=focusedEl.GetString()!;
        if(!PanelIdPattern().IsMatch(focusedId))return null;
        var count=panelsEl.GetArrayLength();
        if(count is <1 or >RuntimeSet.MaxMountedPanels)return null;
        var seenIds=new HashSet<string>(StringComparer.Ordinal);
        var builder=ImmutableArray.CreateBuilder<MountedPanel>(count);
        DateOnly? sharedDate=null;
        foreach(var elem in panelsEl.EnumerateArray())
        {
            var panel=ReadPanel(elem);
            if(panel is null||!seenIds.Add(panel.PanelId))return null;
            if(panel.BusinessDate is {} day)
            {
                if(sharedDate is not null&&sharedDate.Value!=day)return null;
                sharedDate=day;
            }
            builder.Add(panel);
        }
        if(!seenIds.Contains(focusedId))return null;
        return new(builder.MoveToImmutable(),focusedId);
    }

    static MountedPanel? ReadPanel(JsonElement panel)
    {
        if(panel.ValueKind!=JsonValueKind.Object)return null;
        var fields=panel.EnumerateObject().Select(m=>m.Name).ToArray();
        if(fields.Distinct(StringComparer.Ordinal).Count()!=fields.Length)return null;
        var hasView=panel.TryGetProperty("view",out var digestView);
        var hasFocus=panel.TryGetProperty("focus",out var focus);
        var members=fields.Where(f=>f is not("view" or "focus" or "businessDate")).Order(StringComparer.Ordinal).ToArray();
        var laid=members.SequenceEqual(["kind","layout","panelId","selection"]);
        if(!laid&&!members.SequenceEqual(["kind","panelId","selection"]))return null;
        if(panel.GetProperty("panelId") is not {ValueKind:JsonValueKind.String} idEl||!PanelIdPattern().IsMatch(idEl.GetString()!))
            return null;
        if(panel.GetProperty("kind") is not {ValueKind:JsonValueKind.String} named||!Pages.TryGetValue(named.GetString()!,out var page))
            return null;
        var panelId=idEl.GetString()!;
        var id=named.GetString()!;
        DateOnly? businessDate;
        try{businessDate=PanelBusinessDate(panel);}catch(ToolRefusal){return null;}
        if(hasFocus)
        {
            if(!BlotterPages.Contains(id))return null;
            try{_=PageFocus.Parse(focus);}catch(ToolRefusal){return null;}
        }
        if(hasView)
        {
            if(!BlotterPages.Contains(id))return null;
            try{_=BlotterDigestView.Parse(digestView);}catch(Exception e) when(e is ToolRefusal or MarketDataException){return null;}
        }
        BlotterLayout? layout=null;
        if(laid&&(!BlotterPages.Contains(id)||(layout=Layout(panel.GetProperty("layout"))) is null))return null;
        var selection=panel.GetProperty("selection");
        if(page.Tool is null)
            return selection.ValueKind==JsonValueKind.Object&&!selection.EnumerateObject().Any()
                ?new(panelId,id,selection,panel,null,layout,businessDate):null;
        try
        {
            // A retained gas-service trade can host a question before its trade reader is qualified.
            // Validate its identity without offering or dispatching another product's reader.
            if(id=="blotter"&&selection.ValueKind==JsonValueKind.Object&&selection.TryGetProperty("instrumentType",out var instrument)
                &&instrument.ValueKind==JsonValueKind.String&&instrument.GetString() is ("physical_gas_park_loan" or "physical_gas_park_custody" or "physical_gas_transport"))
            {
                var trade=new ToolInput(selection);
                trade.Exactly("view","mode","bookIds","portfolioIds","groupBy","measures","tradeId","instrumentType","revision");
                _=trade.Choice("view","trade");
                trade.Null("mode","bookIds","portfolioIds","groupBy","measures");
                _=trade.Id("tradeId");_=trade.Revision("revision");
                return new(panelId,id,selection,panel,null,layout,businessDate,SupportsRead:false);
            }
            if(page.Tool=="read_workspace_page")
            {
                _=new ToolInput(selection);
                if(id=="risk_jobs")RiskSelection(selection);
                else if(id=="physical_operations"&&selection.EnumerateObject().Any())PhysicalSelection(selection);
                else if(id=="facility_quantities"&&selection.EnumerateObject().Any())
                {
                    var facility=new ToolInput(selection);facility.Exactly("ledgerId");
                    if(facility.Has("ledgerId"))_=facility.Id("ledgerId");
                }
                else if(id=="crude_parcels"&&selection.EnumerateObject().Any())
                {
                    var parcel=new ToolInput(selection);parcel.Exactly("parcelId");
                    if(parcel.Has("parcelId"))_=parcel.Id("parcelId");
                }
                else if(selection.EnumerateObject().Any())Selected(id,selection);
                return new(panelId,id,selection,panel,AgentTools.Parse(page.Tool,JsonSerializer.SerializeToElement(new{page=id})),layout,businessDate);
            }
            // Curve builder reports the curve it has open, if any, and whether it holds unsaved edits, and reads its catalog (D260).
            if(id=="custom_curves"){_=OpenCurve(selection);return new(panelId,id,selection,panel,AgentTools.Parse(page.Tool,NoInput),layout,businessDate);}
            var call=AgentTools.Parse(page.Tool,selection);
            if(hasView&&call.Arguments is BlotterArguments blotter)
            {
                var view=BlotterDigestView.Parse(digestView);var selected=blotter.View;
                if(view.Mode!=selected.Mode||!view.BookIds.ToHashSet().SetEquals(selected.BookIds)||
                    !view.PortfolioIds.ToHashSet().SetEquals(selected.PortfolioIds)||
                    view.Mode=="pivot"&&(!view.GroupBy.SequenceEqual(selected.GroupBy)||!view.Measures.SequenceEqual(selected.Measures)))
                    throw ToolInput.Invalid();
                if(view.TradeFilters is not null)
                    call=call with{Arguments=new BlotterArguments(selected with{TradeFilters=view.TradeFilters})};
            }
            return new(panelId,id,selection,panel,page.Operations.Contains(call.Operation.Id)&&Shows(id,call)?call:null,layout,businessDate);
        }
        catch(ToolRefusal){return new(panelId,id,selection,panel,null,layout,businessDate);}
    }

    // A workspace page's selected read: one of the page's own reads, never a command (the Blotter's lens reads as its risk report).
    static void Selected(string id,JsonElement selection)
    {
        var operation=SelectedRead(id,selection)?.Operation is {} code?AssistantOperations.Find(code):null;
        if(operation is null||operation.RequiresApproval||operation.Page!=(id=="blotter_risk_lens"?"blotter_risk":id))throw ToolInput.Invalid();
    }

    // The read a workspace page's selection names, if any: Risk's selection without its view, any other page's as it is.
    internal static WorkspaceArguments? SelectedRead(string page,JsonElement selection)
    {
        if(!selection.TryGetProperty("operation",out _))return null;
        var read=page=="risk_jobs"?JsonSerializer.SerializeToElement(selection.EnumerateObject().Where(m=>m.Name!="view").ToDictionary(m=>m.Name,m=>m.Value)):selection;
        // A page reports the read it shows, never a part of one.
        var arguments=(WorkspaceArguments)AgentTools.Parse("read_page_operation",read).Arguments;
        return arguments.Input is {} input&&input.TryGetProperty("part",out _)?throw ToolInput.Invalid():arguments;
    }

    // Risk's views, by the name its report gives each and the name Looking at and the page digest show (D392).
    static readonly ImmutableDictionary<string,string> RiskViews=new Dictionary<string,string>
    {
        ["reports"]="Reports",["pnl_explain"]="P&L explain",["scenarios_greeks"]="Scenarios & Greeks",["var_es"]="VaR / ES",["run_history"]="Run history"
    }.ToImmutableDictionary(StringComparer.Ordinal);

    // Risk's selection: exactly the view it shows and, in Reports, the retained report open there or, in P&L explain, the saved
    // report shown there, each read by its id.
    static void RiskSelection(JsonElement selection)
    {
        var input=new ToolInput(selection);
        var view=input.Choice("view",[..RiskViews.Keys]);
        if(!input.Has("operation")){input.Exactly("view");return;}
        input.Exactly("view","operation","inputJson");
        // Reports names the retained report open there; P&L explain the saved report it shows. No other view names a read.
        var named=view switch{"reports"=>"portfolio.risk.jobs.id_v1","pnl_explain"=>"portfolio.pnl.saved.id_v1",_=>throw ToolInput.Invalid()};
        if(SelectedRead("risk_jobs",selection) is not {Input:{} read} selected||selected.Operation!=named)throw ToolInput.Invalid();
        var request=new ToolInput(read);request.Exactly("body","parameters");request.Null("body");
        var parameters=request.Members("parameters");parameters.Exactly("id");_=parameters.Id("id");
    }

    internal static string RiskViewName(JsonElement selection)=>RiskViews[selection.GetProperty("view").GetString()!];

    // Physical operations' instrument and tab and, on a selected gas delivery row, its day, delivery side and stage: all of them or
    // none of them. They identify what the page shows; the assistant reads them with its own authorized operations.
    static void PhysicalSelection(JsonElement selection)
    {
        var input=new ToolInput(selection);
        // Retained reports may predate desk identity. Absence stays unspecified, never an inferred desk.
        var desk=selection.TryGetProperty("desk",out _)?input.Choice("desk","gas","crude","lng"):null;
        if(desk is not null&&!input.Has("tradeId")){input.Exactly("desk");return;}
        string[] fields=["tradeId","bindingId","revision","instrumentType","tab","day","obligationId","stage"];
        input.Exactly(desk is null?fields:[..fields,"desk"]);
        _=input.Id("tradeId");_=input.Id("bindingId");_=input.Whole("revision",1,int.MaxValue);
        var kind=input.Choice("instrumentType","physical_gas","physical_crude","physical_lng");
        if(desk is not null&&kind!="physical_"+desk)throw ToolInput.Invalid();
        var tab=input.Choice("tab",kind=="physical_gas"?["overview","delivery","cash"]:["overview","delivery"]);
        if(kind=="physical_gas"&&tab=="delivery"&&input.Has("day"))
        {
            if(!DateOnly.TryParseExact(input.Text("day",10,10),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))
                throw ToolInput.Invalid();
            _=input.Id("obligationId");_=input.Whole("stage",0,3);
        }
        else input.Null("day","obligationId","stage");
    }

    // The Blotter's layout: exactly {"pane":{"details","charts"},"poppedOut"}, each a flag; anything else is none.
    static BlotterLayout? Layout(JsonElement layout)
    {
        try
        {
            var members=new ToolInput(layout);
            members.Exactly("pane","poppedOut");
            var pane=members.Members("pane");
            pane.Exactly("details","charts");
            return new(pane.Flag("details"),pane.Flag("charts"),members.Flag("poppedOut"));
        }
        catch(ToolRefusal){return null;}
    }

    static readonly JsonElement NoInput=JsonDocument.Parse("{}").RootElement.Clone();

    // Curve builder's selection: exactly the curve it has open, or null, and whether it holds unsaved edits.
    static (Guid? Curve,bool Unsaved) OpenCurve(JsonElement selection)
    {
        var members=new ToolInput(selection);
        members.Exactly("curve","unsaved");
        return(members.Has("curve")?members.Id("curve"):null,members.Flag("unsaved"));
    }

    // Whether any mounted Curve builder panel holds this curve open with unsaved edits (D260, D562).
    internal static bool HoldsUnsaved(JsonElement report,Guid curve)=>
        ParseComposite(report) is {} composite&&composite.Panels.Any(p=>p.Kind=="custom_curves"&&p.Call is not null
            &&OpenCurve(p.Selection) is {Unsaved:true} open&&open.Curve==curve);

    static bool Shows(string page,ToolCall call)=>Pages[page].ShowsFilter is not {} filter||filter(call);
}
