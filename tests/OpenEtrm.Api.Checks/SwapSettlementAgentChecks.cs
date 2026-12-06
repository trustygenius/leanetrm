using System.Text.Json;
using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using Npgsql;

internal static class SwapSettlementAgentChecks
{
    public static async Task Run(string path)
    {
        var root=Environment.GetEnvironmentVariable("OPENETRM_PREVIEW_ROOT")??throw new Exception("Use the owned preview runner.");
        await using var database=new PreviewDatabase(root);
        using var document=JsonDocument.Parse(File.ReadAllText(path));var fixture=document.RootElement;
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        JsonElement Json(object value)=>JsonSerializer.SerializeToElement(value,json);
        var requested=fixture.GetProperty("frame").Deserialize<InputFrame>(json)!;
        var frame=requested.OriginCloseId is {} close
            ?await database.WithIdentity("trader","ReadMarketData",(connection,ct)=>
                MarketCloses.Frame(connection,database.Manifest.CatalogId,close,null,ct),CancellationToken.None)
            :requested;
        var agent=new AgentIdentity(fixture.Text("principal"),fixture.Id("delegation"));
        var operations=new SwapSettlementOperations(database);
        var actions=new LifecycleSwapAgentFixture(database,frame,fixture.Id("bindingId"),fixture.Id("netBindingId"));
        await database.WithIdentity("admin","ManageAccess",async(connection,ct)=>
        {
            await using var read=ScheduleStore.Command(connection,"SELECT security.administration_directory()::text");
            var directory=JsonSerializer.Deserialize<JsonElement>((string)(await read.ExecuteScalarAsync(ct))!);
            if(directory.GetProperty("roles").EnumerateArray().Single(r=>r.Text("code")=="swap_settlement_operator").GetProperty("assignable").GetBoolean())
                throw new Exception("The agent-only financial role was offered to human accounts.");
            return true;
        },CancellationToken.None);
        try
        {
            await database.WithIdentity("admin","ManageAccess",async(connection,ct)=>
            {
                var payload=JsonSerializer.Serialize(new{operationId=Guid.NewGuid(),action="create",login="synthetic_invalid_agent_role",name="Synthetic invalid role assignment",kind="human",enabled=true,roles=new[]{"swap_settlement_operator"}},json);
                await using var write=ScheduleStore.Command(connection,"SELECT security.apply_administration($1::jsonb)",payload);
                return await write.ExecuteScalarAsync(ct);
            },CancellationToken.None,Admission.Administration);
            throw new Exception("A human account received an agent-only role.");
        }
        catch(PostgresException e)when(e.SqlState=="P0001"&&e.MessageText=="agent_managed"){}
        var context=new FuturesReadRequest(frame.Id,SwapStore.Convention,"current");
        var preview=new SwapSettlementPreviewRequest(context,fixture.Id("tradeId"),1,0,0,fixture.GetProperty("currency").Deserialize<ReferenceKey>(json),2,"currency_minor_units_to_even_v1");
        var result=Json(await operations.Preview(agent,frame,preview,CancellationToken.None));
        var command=new SwapSettlementDetermineRequest(preview,Guid.NewGuid(),0,result.GetProperty("value").Text("previewHash"),
            "swap_due_nominal_v1","swap_completed_period_trading_pnl_v1","swap_explicit_correction_due_v1",null);
        async Task Denied(Func<Task<object>> work,string? code=null)
        {
            try{await work();}catch(PreviewDeniedException){if(code is null)return;throw;}
            catch(PostgresException e)when(e.SqlState=="42501"&&code is null){return;}
            catch(MarketDataException e)when(e.Code==code){return;}
            throw new Exception("Expected controlled agent refusal "+code);
        }
        await Denied(()=>actions.Determine(new("synthetic_settlement_readonly",fixture.Id("readonlyDelegation")),frame,command,CancellationToken.None));
        await Denied(()=>actions.Determine(agent,frame,command with{PreviewHash=new('f',64)},CancellationToken.None),"settlement_stale_preview");
        var accepted=Json(await actions.Determine(agent,frame,command,CancellationToken.None));
        var retry=Json(await actions.Determine(agent,frame,command,CancellationToken.None));
        if(accepted.GetRawText()!=retry.GetRawText())throw new Exception("Agent retries duplicated or changed the determination.");
        async Task<string> FinancialState()
        {
            var value=Json(await operations.Inspect(agent,frame,new(context,preview.TradeId,null,
                "swap_due_nominal_v1","swap_completed_period_trading_pnl_v1"),CancellationToken.None)).GetProperty("value").GetProperty("settlement");
            return Json(new{version=value.GetProperty("version"),determinations=value.GetProperty("determinations"),payments=value.GetProperty("payments")}).GetRawText();
        }
        var beforeDeniedReplay=await FinancialState();
        await Denied(()=>actions.ExecuteRetained(new("synthetic_settlement_readonly",fixture.Id("readonlyDelegation")),command.OperationId,CancellationToken.None));
        await Denied(()=>actions.ExecuteRetained(agent with{Delegation=fixture.Id("revokedDelegation")},command.OperationId,CancellationToken.None));
        if(await FinancialState()!=beforeDeniedReplay)throw new Exception("Denied direct shared execution/replay changed the native financial ledger.");
        Console.WriteLine("PASS direct shared assistant execute/replay retains current read-only and revoked-delegation refusal without preview/configuration or financial changes");
        var status=Json(await operations.Status(agent,command.OperationId,CancellationToken.None));
        if(!status.GetProperty("found").GetBoolean()||status.Id("determinationId")!=accepted.Id("determinationId"))throw new Exception("The agent could not reconcile its committed operation.");
        await database.WithIdentity("trader","ReadTrades",async(connection,ct)=>
        {
            var view=await TradingView.Capture(connection,new KnowledgeResolver(database.Manifest.CatalogId),frame,ct);
            return await new TradeReads(database).Read(connection,view,async data=>
            {
                var holdings=await new SwapStore(database).ReadRiskHoldings(connection,data,view.CalculationFrame,[],excluded:[],ct);
                var first=holdings.Single(h=>h.Row.Id("trade_id")==preview.TradeId);
                var state=first.Settlement??throw new Exception("Missing settlement state.");
                var zero=ExactMoney.Parse("0",first.Instrument.Currency);
                var secondState=new SwapSettlementInputs(Guid.NewGuid(),Guid.NewGuid(),state.Quantity,
                    state.Contributions.Select(c=>c with{Id=Guid.NewGuid(),DueAt=c.DueAt.AddDays(1)}).ToImmutableArray(),zero,zero,state.Completions,
                    "swap_due_nominal_v1","swap_completed_period_trading_pnl_v1");
                var second=first with{Settlement=secondState,Discounting=new CurrencyDefaultDiscounting(secondState.DiscountKeys(first.Instrument,first.Snapshot),first.Snapshot,false,null)};
                var receipt=SwapStore.DiscountEvidence([first,second]);
                foreach(var contribution in state.Contributions.Concat(secondState.Contributions))
                    if(!receipt.Any(d=>d.SettlementDeterminationId==contribution.Id&&d.Payment==contribution.DiscountKey))
                        throw new Exception("The shared instrument receipt dropped a trade-owned balance discount key.");
                Console.WriteLine("PASS shared-instrument receipt retains both trade-owned determination keys and distinct future due instants");
                return true;
            },ct);
        },CancellationToken.None);
        var payment=new SwapCashRequest(context,fixture.Id("tradeId"),Guid.NewGuid(),1,1,accepted.Id("determinationId"),accepted.Text("total"),preview.Currency,
            LifecycleNative.Instant(frame.At),"Synthetic delegated contractual cash",null);
        await actions.RecordCash(agent,frame,payment,CancellationToken.None);
        var current=Json(await operations.Inspect(agent,frame,new(context,preview.TradeId,null,"swap_due_nominal_v1","swap_completed_period_trading_pnl_v1"),CancellationToken.None));
        if(current.GetProperty("value").GetProperty("settlement").GetProperty("version").GetInt32()!=2)throw new Exception("Agent cash did not share the durable settlement ledger.");
        var netTrade=fixture.Id("netTradeId");
        var netState=Json(await operations.Inspect(agent,frame,new(context,netTrade,null,"swap_due_nominal_v1","swap_completed_period_trading_pnl_v1"),CancellationToken.None)).GetProperty("value");
        var gross=netState.GetProperty("balances").EnumerateArray().OrderBy(b=>b.GetProperty("membershipOrdinal").GetInt32()).ToArray();
        var netRequest=new SwapNetPreviewRequest(context,netTrade,1,netState.GetProperty("settlement").GetProperty("version").GetInt32(),preview.Currency,"2",
            [new(gross[0].Id("determinationId"),"-10"),new(gross[1].Id("determinationId"),"12")],SwapNetSettlement.Policy,null);
        var netPreview=Json(await operations.PreviewNet(agent,frame,netRequest,CancellationToken.None));
        var netCommand=new SwapNetRecordRequest(netRequest,Guid.NewGuid(),netPreview.GetProperty("value").Text("previewHash"),LifecycleNative.Instant(frame.At),"Synthetic delegated net settlement");
        await Denied(()=>actions.RecordNet(new("synthetic_settlement_readonly",fixture.Id("readonlyDelegation")),frame,netCommand,CancellationToken.None));
        await Denied(()=>actions.RecordNet(agent,frame,netCommand with{PreviewHash=new('f',64)},CancellationToken.None),"lifecycle_stale_review");
        var netResult=Json(await actions.RecordNet(agent,frame,netCommand,CancellationToken.None));
        if(Json(await actions.RecordNet(agent,frame,netCommand,CancellationToken.None)).GetRawText()!=netResult.GetRawText())throw new Exception("Delegated net retry changed its financial result.");
        var reverseNet=netRequest with{ExpectedVersion=netRequest.ExpectedVersion+1,Amount=null,Allocations=[],ReversesId=netResult.Id("paymentId")};
        var reversePreview=Json(await operations.PreviewNet(agent,frame,reverseNet,CancellationToken.None));
        await actions.RecordNet(agent,frame,new(reverseNet,Guid.NewGuid(),reversePreview.GetProperty("value").Text("previewHash"),LifecycleNative.Instant(frame.At),"Synthetic delegated exact net reversal"),CancellationToken.None);
        var historicalNet=Json(await operations.Inspect(agent,frame,new(context with{KnowledgeMode="retained",ContextId=netPreview.GetProperty("context").Id("contextId")},netTrade,null,"swap_due_nominal_v1","swap_completed_period_trading_pnl_v1"),CancellationToken.None));
        if(historicalNet.GetProperty("value").GetProperty("settlement").GetProperty("version").GetInt32()!=netRequest.ExpectedVersion)throw new Exception("Net historical replay substituted later cash.");
        await Denied(()=>actions.RecordNet(agent,frame,netCommand with{Preview=netRequest with{Context=context with{KnowledgeMode="retained",ContextId=netPreview.GetProperty("context").Id("contextId")}}},CancellationToken.None),"lifecycle_context");
        Console.WriteLine("PASS delegated net preview/record/reversal, exact retry, stale refusal and historical/current authority separation");
        var oldContext=context with{KnowledgeMode="retained",ContextId=result.GetProperty("context").Id("contextId")};
        var historical=Json(await operations.Inspect(agent,frame,new(oldContext,preview.TradeId,null,"swap_due_nominal_v1","swap_completed_period_trading_pnl_v1"),CancellationToken.None));
        if(historical.GetProperty("value").GetProperty("settlement").GetProperty("version").GetInt32()!=0)throw new Exception("Agent historical replay substituted current settlement.");
        await Denied(()=>actions.Determine(agent,frame,command with{Preview=preview with{Context=oldContext}},CancellationToken.None),"lifecycle_context");
        await Denied(()=>operations.Inspect(agent with{Delegation=fixture.Id("revokedDelegation")},frame,
            new(context,preview.TradeId,null,"swap_due_nominal_v1","swap_completed_period_trading_pnl_v1"),CancellationToken.None));
        Console.WriteLine("PASS delegated agent settlement: shared preview/determination/payment, exact retry, stale refusal, historical replay and current delegation authority");
    }
}
