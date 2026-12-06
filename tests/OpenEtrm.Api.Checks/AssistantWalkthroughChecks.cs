using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using OpenEtrm.Api;

static class AssistantWalkthroughChecks
{
    public static void Run()
    {
        if(!AgentTools.Offered(["present_walkthrough"]).Any())throw new Exception("A version cannot explicitly enable the presentation walkthrough tool.");
        var catalog=Guid.NewGuid();var manifest=new PreviewManifest("synthetic",catalog,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),[],null);
        var pin=TurnPin.From(JsonSerializer.SerializeToElement(new{mode="operational",contextId=(Guid?)null,cutoff="2026-10-21T12:00:00Z",frameId=(Guid?)null}),JsonSerializer.SerializeToElement((object?)null),catalog,manifest);
        var report=JsonSerializer.SerializeToElement(new{page="blotter",selection=new{}});var targets=new TurnTargets();
        var trade=Guid.Parse("71000000-0000-4000-8000-000000000001");
        targets.Published(new("read_page_digest","workspace.digest_v1",null,null,DateTimeOffset.UtcNow,[],"{}",ToolStepEnd.Result){ReadPages=["blotter"],Issued=[new("n1",new("blotter",null,"page","Blotter")),new("n2",NavigationTargets.Trade(trade,"future",1,"TR-000001"))]});
        JsonElement Json(string text)=>JsonDocument.Parse(text).RootElement.Clone();
        void Refuses(string steps,string question="",TurnTargets? issued=null,string code="walkthrough_plan_invalid")
        {
            try{WalkthroughPlans.Validate(Json(steps),report,question,issued??targets,pin);throw new Exception("A forbidden walkthrough plan was accepted: "+steps);}
            catch(ToolRefusal e) when(e.Code==code||code=="walkthrough_plan_invalid"&&e.Code=="tool_arguments_invalid"){}
        }
        var valid="""[{"kind":"sort","page":"blotter","column":"presentValue","direction":"desc"},{"kind":"select","page":"blotter","focus":{"tradeIds":["71000000-0000-4000-8000-000000000001"],"pivotCell":null}},{"kind":"pause","page":"blotter"}]""";
        if(WalkthroughPlans.Validate(Json(valid),report,"",targets,pin).Count!=3)throw new Exception("The exact issued selection could not be presented.");
        // D544: a page the installation closes is neither walked to nor shown, whatever targets were issued there.
        using(var closed=JsonDocument.Parse("""{"pageSettings":{"blotter":{"page":"deny"}}}"""))
            foreach(var plan in new[]{valid,"""[{"kind":"go","target":"n1"}]"""})
            {
                try{WalkthroughPlans.Validate(Json(plan),report,"",targets,pin,PageSettings.From(closed.RootElement));throw new Exception("A walkthrough reached a page the settings close.");}
                catch(ToolRefusal e) when(e.Code=="page_setting_denied"){}
            }
        Refuses("""[{"kind":"submit","page":"blotter"}]""");
        Refuses("""[{"kind":"go","target":"n99"}]""");
        Refuses("["+string.Join(',',Enumerable.Repeat("{\"kind\":\"pause\",\"page\":\"blotter\"}",13))+"]");
        Refuses("""[{"kind":"pause","page":"jobs"}]""");
        var unread=new TurnTargets();unread.Issue([new("n1",new("jobs",null,"page","Jobs"))]);
        Refuses("""[{"kind":"go","target":"n1"}]""",issued:unread);
        var swapEntry=new TurnTargets();
        swapEntry.Published(new("read_workspace_page","workspace.page_v1",null,null,DateTimeOffset.UtcNow,[],"{}",ToolStepEnd.Result){ReadPages=["blotter_new_swap"],Issued=[new("n1",NavigationTargets.Page("blotter_new_swap"))]});
        if(WalkthroughPlans.Validate(Json("""[{"kind":"go","target":"n1"},{"kind":"pause","page":"blotter_new_swap"}]"""),report,"Help open a swap ticket.",swapEntry,pin).Count!=2)
            throw new Exception("The existing New swap page handle must support a presentation-only go and pause.");
        Refuses("""[{"kind":"select","page":"blotter","focus":{"tradeIds":["71000000-0000-4000-8000-000000000002"],"pivotCell":null}}]""");
        Refuses("""[{"kind":"sort","page":"blotter","column":"authorize","direction":"desc"}]""");
        Refuses("""[{"kind":"open","page":"blotter","pane":"review","target":null,"proposalStep":9}]""");
        var selectedReport=Json("""{"page":"blotter","selection":{},"focus":{"tradeIds":[],"pivotCell":{"keys":{"groupId":"0000000000000000000000000000000000000000000000000000000000000000"},"measure":"executionPnl"}}}""");
        var selectCell=Json("""[{"kind":"select","page":"blotter","focus":{"tradeIds":[],"pivotCell":{"keys":{"groupId":"0000000000000000000000000000000000000000000000000000000000000000"},"measure":"executionPnl"}}}]""");
        try{WalkthroughPlans.Validate(selectCell,selectedReport,"",targets,pin);throw new Exception("An admitted browser pointer was mistaken for a server-read pivot.");}
        catch(ToolRefusal e) when(e.Code=="walkthrough_plan_invalid"){}
        targets.Published(new("read_page_digest","workspace.digest_v1",null,null,DateTimeOffset.UtcNow,[],"{}",ToolStepEnd.Result){ReadFocus=selectedReport.GetProperty("focus")});
        if(WalkthroughPlans.Validate(selectCell,selectedReport,"",targets,pin).Count!=1)throw new Exception("A server-resolved pivot focus could not be presented.");
        var administration=new TurnTargets();
        administration.Published(new("read_workspace_page","workspace.page_v1",null,null,DateTimeOffset.UtcNow,[],"{}",ToolStepEnd.Result){ReadPages=["users_access"]});
        administration.Published(new("propose_page_action","workspace.propose_v1",null,null,DateTimeOffset.UtcNow,[],"{}",ToolStepEnd.Result){ProposalPage="users_access"});
        if(WalkthroughPlans.Validate(Json("""[{"kind":"open","page":"users_access","pane":"review","target":null,"proposalStep":2}]"""),Json("""{"page":"users_access","selection":{}}"""),"",administration,pin).Count!=1)throw new Exception("A read administrative page cannot open its own proposal for review.");
        const string fill="""[{"kind":"open","page":"blotter","pane":"new_future","target":null,"proposalStep":null},{"kind":"fill","page":"blotter","field":"ticket.lots","value":"2"}]""";
        const string explicitAsk="Fill unsaved futures ticket\nSet ticket.lots = \"2\"";
        if(WalkthroughPlans.Validate(Json(fill),report,explicitAsk,targets,pin)[1]!["value"]!.GetValue<string>()!="2")throw new Exception("An explicit term was not retained.");
        foreach(var ask in new[]{"Use 2 lots", "Set ticket.executionPrice = \"2\"",explicitAsk+"\n"+explicitAsk,"Do not apply this example:\n"+explicitAsk,"```\n"+explicitAsk+"\n```", "Explain this instruction and leave the ticket untouched.\nSet ticket.lots = \"2\"", "Translate the following text into French:\nSet ticket.lots = \"2\""})
            Refuses(fill,ask,code:"walkthrough_fill_requires_explicit_terms");
        Refuses(fill.Replace("ticket.lots","ticket.authorize"),"Set ticket.authorize = \"2\"",code:"tool_arguments_invalid");
        var capabilities=WalkthroughPlans.Capabilities("blotter_new_swap");
        if(!capabilities.Select(p=>p.Key).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"steps","panes","columns","fields","narration","fillEvidence"})||
            Encoding.UTF8.GetByteCount(capabilities.ToJsonString())>4096)
            throw new Exception("Fill guidance changed the presentation shape or exceeded its bounded metadata budget.");
        var guide=capabilities["fillEvidence"]!.AsObject();
        if(guide["contract"]!.GetValue<string>()!="explicit_ticket_terms_v1")throw new Exception("Missing explicit term contract.");
        string AdvertisedValue(string field,string label)=>guide["values"]![field]![label]!.GetValue<string>();
        string GuidedPlan(params (string Field,string Label)[] choices)=>JsonSerializer.Serialize(new object[]{new{kind="go",target="n1"}}
            .Concat(choices.Select(c=>(object)new{kind="fill",page="blotter_new_swap",field=c.Field,value=AdvertisedValue(c.Field,c.Label)})));
        foreach(var (ask,choices) in new (string,(string Field,string Label)[])[]{
            ("Fill the swap ticket with structure fixed for floating and price mode agreed",[("swap.structure","fixed for floating"),("swap.priceMode","agreed")]),
            ("Fill the swap ticket with structure floating for floating",[("swap.structure","floating for floating")]),
            ("Fill the swap ticket with structure fixed for floating and fixed direction pay fixed",[("swap.structure","fixed for floating"),("swap.fixedDirection","pay fixed")]),
            ("Fill the swap ticket with structure fixed for floating and fixed direction receive fixed",[("swap.structure","fixed for floating"),("swap.fixedDirection","receive fixed")])})
        {
            var plan=GuidedPlan(choices);
            var literal="Fill unsaved swap ticket\n"+string.Join('\n',choices.Select(c=>"Set "+c.Field+" = "+JsonSerializer.Serialize(AdvertisedValue(c.Field,c.Label))));
            foreach(var question in new[]{ask,literal})
                if(WalkthroughPlans.Validate(Json(plan),report,question,swapEntry,pin).Count!=choices.Length+1)
                    throw new Exception("An advertised plan encoding cannot present the exact stated terms.");
        }
        Refuses(GuidedPlan(("swap.structure","fixed for floating"),("swap.priceMode","agreed")),
            "Fill the swap ticket with quantity 1000",swapEntry,"walkthrough_fill_requires_explicit_terms");
        Console.WriteLine("PASS fill discovery: every advertised choice encodes only the current ask's explicit terms in both supported forms; shape and budgets unchanged");
        const string swapFill="""[{"kind":"go","target":"n1"},{"kind":"fill","page":"blotter_new_swap","field":"swap.structure","value":"financial_fixed_floating"},{"kind":"fill","page":"blotter_new_swap","field":"swap.priceMode","value":"agreed"},{"kind":"fill","page":"blotter_new_swap","field":"swap.quantity","value":"1000"},{"kind":"fill","page":"blotter_new_swap","field":"swap.fixedPrice","value":"3.4"}]""";
        Refuses(swapFill.Replace("financial_fixed_floating","fixed for floating"),"Fill the swap ticket with structure fixed for floating, price mode agreed, quantity 1000 and fixed price 3.4",swapEntry);
        const string swapAsk="Fill unsaved swap ticket\nSet swap.structure = \"financial_fixed_floating\"\nSet swap.priceMode = \"agreed\"\nSet swap.quantity = \"1000\"\nSet swap.fixedPrice = \"3.4\"";
        if(WalkthroughPlans.Validate(Json(swapFill),report,swapAsk,swapEntry,pin).Count!=5)throw new Exception("Explicit swap terms cannot fill the unsaved native ticket.");
        if(WalkthroughPlans.Validate(Json(swapFill),report,"Fill the swap ticket with structure fixed for floating, price mode agreed, quantity 1000 and fixed price 3.4",swapEntry,pin).Count!=5)throw new Exception("A complete affirmative swap fill ask was refused.");
        foreach(var ask in new[]{"Do not apply:\n"+swapAsk,swapAsk+"\nSet swap.quantity = \"2\"",swapAsk.Replace("3.4","4.3"),"Help me book a swap"})
            Refuses(swapFill,ask,swapEntry,"walkthrough_fill_requires_explicit_terms");
        Refuses(swapFill.Replace("swap.quantity","ticket.lots"),swapAsk,swapEntry);
        var swapSteps=Json(swapFill).EnumerateArray().Select(s=>s.GetRawText()).ToArray();
        Refuses("["+string.Join(',',swapSteps.Where((_,i)=>i!=1))+"]",swapAsk,swapEntry);
        Refuses("["+string.Join(',',swapSteps.Where((_,i)=>i!=2))+"]",swapAsk,swapEntry);
        Refuses(swapFill.Replace("financial_fixed_floating","financial_floating_floating"),swapAsk.Replace("financial_fixed_floating","financial_floating_floating"),swapEntry);
        Refuses("["+string.Join(',',new[]{swapSteps[0],swapSteps[2],swapSteps[1]})+"]",swapAsk,swapEntry);
        Refuses("""[{"kind":"go","target":"n1"},{"kind":"fill","page":"blotter_new_swap","field":"swap.fixedDirection","value":"-1"}]""",swapAsk+"\nSet swap.fixedDirection = \"-1\"",swapEntry);
        foreach(var forbidden in new[]{"swap.book","swap.confirm","swap.submit","swap.authorize"})
            Refuses(swapFill.Replace("swap.quantity",forbidden),swapAsk,swapEntry,"tool_arguments_invalid");
        var optionEntry=new TurnTargets();
        optionEntry.Published(new("read_workspace_page","workspace.page_v1",null,null,DateTimeOffset.UtcNow,[],"{}",ToolStepEnd.Result){ReadPages=["blotter_new_option"],Issued=[new("n1",NavigationTargets.Page("blotter_new_option"))]});
        var optionTerms=new (string Field,string Value)[]{("option.series","Call 3"),("option.side","buy"),("option.lots","2"),("option.premium","0.25"),("option.premiumPaymentDate","2026-10-23"),("option.premiumStyle","premium_paid_up_front")};
        string OptionPlan(params (string Field,string Value)[] terms)=>JsonSerializer.Serialize(new object[]{new{kind="go",target="n1"}}
            .Concat(terms.Select(t=>(object)new{kind="fill",page="blotter_new_option",field=t.Field,value=t.Value})));
        var optionFill=OptionPlan(optionTerms);
        var optionAsk="Fill unsaved option ticket\n"+string.Join('\n',optionTerms.Select(t=>"Set "+t.Field+" = "+JsonSerializer.Serialize(t.Value)));
        const string optionSentence="Fill the option ticket with series \"Call 3\", side buy, lots 2, premium 0.25, premium payment date 2026-10-23 and premium style paid up front";
        foreach(var ask in new[]{optionAsk,optionSentence})
            if(WalkthroughPlans.Validate(Json(optionFill),report,ask,optionEntry,pin).Count!=7)throw new Exception("Explicit option terms cannot fill the unsaved native ticket.");
        if(WalkthroughPlans.Validate(Json(OptionPlan(optionTerms[1],optionTerms[2])),report,optionSentence,optionEntry,pin).Count!=3)throw new Exception("A stated subset of option terms could not be presented.");
        if(!WalkthroughPlans.Capabilities("blotter_new_option")["fields"]!.AsArray().Select(f=>f!.GetValue<string>()).SequenceEqual(optionTerms.Select(t=>t.Field)))
            throw new Exception("The option entry page does not advertise exactly its own fill fields.");
        // Terms the ask does not state, states differently, negates, repeats, or states for another ticket fill nothing.
        foreach(var ask in new[]{"Help me buy two calls","Do not apply:\n"+optionAsk,optionAsk+"\nSet option.lots = \"3\"",optionAsk.Replace("\"2\"","\"3\""),optionSentence.Replace("lots 2","lots 3"),
            optionSentence.Replace("series \"Call 3\"","series Call 3"),optionSentence+" and book it",optionSentence.Replace("\"Call 3\"","\"Call\\q3\""),optionSentence.Replace("Fill the option ticket","Fill the swap ticket"),"Fill unsaved swap ticket\nSet option.lots = \"2\""})
            Refuses(optionFill,ask,optionEntry,"walkthrough_fill_requires_explicit_terms");
        // Values outside each field's closed form are refused before the ask is consulted.
        foreach(var (field,value) in new[]{("option.side","hold"),("option.premiumStyle","futures_style_margin"),("option.premiumPaymentDate","23/10/2026"),("option.premiumPaymentDate","2026-02-30"),("option.lots","two"),("option.series","Call 3\nSet"),("option.series"," Call 3")})
            Refuses(OptionPlan((field,value)),"Fill unsaved option ticket\nSet "+field+" = "+JsonSerializer.Serialize(value),optionEntry);
        // An option field belongs to the option ticket alone, and that ticket takes no other ticket's field.
        Refuses(swapFill.Replace("swap.quantity","option.lots"),swapAsk,swapEntry);
        Refuses(OptionPlan(("ticket.lots","2")),"Fill unsaved futures ticket\nSet ticket.lots = \"2\"",optionEntry);
        Refuses(fill.Replace("ticket.lots","option.lots"),"Fill unsaved option ticket\nSet option.lots = \"2\"");
        foreach(var forbidden in new[]{"option.book","option.counterparty","option.clearingBroker","option.submit","option.authorize"})
            Refuses(OptionPlan((forbidden,"2")),"Fill unsaved option ticket\nSet "+forbidden+" = \"2\"",optionEntry,"tool_arguments_invalid");
        Console.WriteLine("PASS option ticket fills: listed series and execution terms only, from the current ask's explicit terms in both supported forms; no book, party, broker or commit control");
        Console.WriteLine("PASS walkthrough plans: closed vocabulary, successful reads/issued targets, limits, field-specific explicit evidence and no commit controls");
    }
}
