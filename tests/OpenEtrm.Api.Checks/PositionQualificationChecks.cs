using System.Collections.Immutable;
using OpenEtrm.Api;
using OpenEtrm.MarketData;

internal static class PositionQualificationChecks
{
    internal static async Task Run()
    {
        var positions=Enumerable.Range(0,64).ToImmutableArray();var calls=0;
        var healthy=await ValuationStatus.Qualify(positions,block=>{calls++;return Task.CompletedTask;},default);
        if(calls!=1||!healthy.IsEmpty)throw new Exception("Healthy held bindings must qualify in one shared base valuation, not one valuation per position.");
        calls=0;
        var missing=await ValuationStatus.Qualify(positions,block=>
        {
            calls++;
            if(block.Contains(17))throw new MarketDataException("index_fixing_missing","Synthetic due fixing unavailable.");
            return Task.CompletedTask;
        },default);
        if(missing.Length!=1||missing[0]!=(17,"index_fixing_missing")||calls>14)
            throw new Exception("One unavailable binding must be isolated without valuing each healthy binding separately.");
        foreach(var reason in new[]{"exercise_conflict","exercise_model_scope","holder_choice_inputs"})
        {
            var excluded=await ValuationStatus.Qualify(positions,block=>block.Contains(17)
                ?throw new MarketDataException(reason,"Synthetic holding cannot be valued."):Task.CompletedTask,default);
            if(!excluded.SequenceEqual(new[]{(17,reason)}))throw new Exception("Keep the base holding's exact exercise refusal.");
        }
        var mixed=await ValuationStatus.Qualify(positions,block=>
        {
            if(block.Contains(17))throw new MarketDataException("index_fixing_missing","Synthetic fixing unavailable.");
            if(block.Contains(47))throw new MarketDataException("missing_observation","Synthetic price unavailable.");
            return Task.CompletedTask;
        },default);
        if(!mixed.SequenceEqual(new[]{(17,"index_fixing_missing"),(47,"missing_observation")}))
            throw new Exception("Each excluded held binding must keep its own exact failure reason.");
        foreach(var code in new[]{"contract_observation_source","preview_denied","discount_curve"})
        {
            calls=0;
            await Reject(code,()=>ValuationStatus.Qualify(positions,block=>{calls++;throw new MarketDataException(code,"Synthetic global failure.");},default));
            if(calls!=1)throw new Exception("A malformed definition or authority failure was isolated as a position price failure.");
        }
        await Reject("missing_observation",()=>ValuationStatus.Qualify(positions,block=>
        {
            if(block.Contains(0)&&block.Contains(1))throw new MarketDataException("missing_observation","Synthetic interacting failure.");
            return Task.CompletedTask;
        },default));
        await Reject("missing_observation",()=>ValuationStatus.Qualify(positions,block=>
        {
            if(block.Contains(17))throw new MarketDataException("index_fixing_missing","Synthetic unavailable binding.");
            if(block.Contains(0)&&block.Contains(63))throw new MarketDataException("missing_observation","Synthetic survivor interaction.");
            return Task.CompletedTask;
        },default));
        foreach(var (product,reason,other) in new[]{
            ("physical_crude","crude_delivery_lifecycle","lng_delivery_lifecycle"),
            ("physical_lng","lng_delivery_lifecycle","crude_delivery_lifecycle")})
        {
            Func<string,bool> isLocal=product=="physical_crude"?CrudePortfolio.Excludable:LngPortfolio.Excludable;
            foreach(var code in new[]{other,"delivery_mark_final_settlement","side_payment_due","crude_market_context",
                "lng_market_context","preview_denied","risk_graph_manifest","exercise_conflict"})
                await Reject(code,()=>ValuationStatus.Qualify(positions,_=>throw new MarketDataException(code,"Wrong scope."),default,isLocal));
            await Reject(reason,()=>ValuationStatus.Qualify(positions,_=>throw new MarketDataException(reason,"Other product."),default));
            var item=new ExcludedPosition(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),"Physical",product,reason);
            var second=item with{BindingId=Guid.NewGuid()};
            PhysicalPortfolioInput.RequireReplay([item,second],[second,item]);
            foreach(var changed in new ImmutableArray<ExcludedPosition>[]{
                [],[item],[item,item],[item,second,second],[item,second with{Reason="index_fixing_missing"}],
                [item,second with{BookId=Guid.NewGuid()}],[item,second with{TradeId=Guid.NewGuid()}]})
            {
                try{PhysicalPortfolioInput.RequireReplay(changed,[item,second]);}
                catch(MarketDataException error)when(error.Code=="risk_contract"){continue;}
                throw new Exception("A changed physical refusal cannot be replayed.");
            }
            ImmutableArray<int> survivors=[];
            var failures=await ValuationStatus.Qualify(ImmutableArray.Create(150,100,60),block=>
            {
                if(block.Contains(100))throw new MarketDataException(reason,"Delivery began.");
                survivors=block;
                return Task.CompletedTask;
            },default,isLocal);
            if(!failures.SequenceEqual(new[]{(100,reason)})||!survivors.SequenceEqual(new[]{150,60}))
                throw new Exception("Only the started position should be absent from the final shared physical valuation.");
        }
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        try{await ValuationStatus.Qualify(positions,_=>throw new Exception("Cancelled qualification executed work."),cancellation.Token);}
        catch(OperationCanceledException){Console.WriteLine("PASS position qualification: shared healthy base valuation, bounded failed-binding isolation and strict global failures");return;}
        throw new Exception("Cancelled qualification was accepted.");
    }
    private static async Task Reject<T>(string code,Func<Task<T>> action)
    {
        try{await action();}
        catch(MarketDataException error)when(error.Code==code){return;}
        throw new Exception("Expected qualification refusal "+code);
    }
}
