using System.Text.Json;
using System.Collections.Immutable;
using Npgsql;
using OpenEtrm.Api;
using OpenEtrm.MarketData;

// Close-out drafts of real isolated bookings (tools/check_close_out_drafts.py). The expected marks, quantities and
// settled periods come from the Blotter, the swap editor and the recorded settlement, never from the draft read itself.
internal static class CloseOutDraftChecks
{
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);

    public static async Task Run(string path)
    {
        var root=Environment.GetEnvironmentVariable("OPENETRM_PREVIEW_ROOT")??throw new InvalidOperationException("Use the owned preview runner.");
        await using var database=new PreviewDatabase(root);
        using var document=JsonDocument.Parse(File.ReadAllText(path));var fixture=document.RootElement;
        var reads=new TradeReads(database);
        // Every check runs and reports; the run fails at the end if any did.
        var passed=0;var failed=new List<string>();
        void Check(string name,bool valid,object? detail=null)
        {
            if(!valid){failed.Add(name);Console.WriteLine("FAIL close-out draft: "+name+(detail is null?"":": "+JsonSerializer.Serialize(detail,Json)));return;}
            passed++;Console.WriteLine("PASS close-out draft: "+name);
        }
        InputFrame Frame(string name)=>fixture.GetProperty("frames").GetProperty(name).Deserialize<InputFrame>(Json)!;
        JsonElement Position(string name)=>fixture.GetProperty("positions").GetProperty(name);
        var seeds=new PreviewSession(database.Manifest);
        async Task<InputFrame> ResolveFrame(NpgsqlConnection connection,string name,CancellationToken ct)
        {
            var offered=Frame(name);
            var working=fixture.GetProperty("workingOrigins").TryGetProperty(name,out var origin);
            var sourceFrame=working?Frame(origin.GetString()!):offered;
            if(sourceFrame.OriginCloseId is not {} close)
            {
                if(working)throw new Exception("A working fixture must name its recorded input origin.");
                return seeds.PersistentFrames.Single(f=>f.At==offered.At) with{Id=offered.Id,Name=offered.Name};
            }
            var recorded=await MarketCloses.Frame(connection,database.Manifest.CatalogId,close,null,ct);
            if(!working)return recorded with{Id=offered.Id,Name=offered.Name};
            // The unpriced cases are explicit working selections, not amended
            // recorded closes. Keep other sources intact and omit only these pins.
            var source=recorded.Source??throw new Exception("The recorded fixture requires its primary source.");
            var frozen=recorded.FrozenObservationIds.Where(offered.ObservationIds.Contains).ToImmutableArray();
            var inputs=recorded.SourceInputs??throw new Exception("The recorded fixture requires its exact source matrix.");
            var part=inputs[source.DefinitionRevisionId] with{ObservationIds=offered.ObservationIds,FrozenObservationIds=frozen};
            return recorded.ForMarketSource(offered.ObservationIds,recorded.CurveContracts,frozen) with
            {
                Id=offered.Id,Name=offered.Name,Source=source,
                SourceInputs=inputs.SetItem(source.DefinitionRevisionId,part)
            };
        }
        // One draft read under the trader's own authority, at a working frame or under a context captured earlier.
        Task<JsonElement> Draft(string frameName,JsonElement position,int? revision=null,string? type=null,ScheduleContext? earlier=null)=>
            database.WithIdentity("trader","ReadTrades",async(connection,ct)=>
            {
                var frame=await ResolveFrame(connection,frameName,ct);
                if(earlier is not null)
                {
                    var captured=(await new KnowledgeResolver(database.Manifest.CatalogId).Capture(connection,new(earlier.EffectiveOn,earlier.KnownAt,"at"),ct)).Context;
                    if(!captured.HasSameCoordinates(earlier))throw new Exception("The close-out comparison changed its original input coordinates.");
                    earlier=captured;
                }
                var view=earlier is null?await TradingView.Capture(connection,new KnowledgeResolver(database.Manifest.CatalogId),frame,ct):TradingView.Reread(frame,earlier);
                var request=new CloseOutDraftRequest(new(frame.Id,TradingBlotter.Convention,earlier is null?"current":"retained",earlier?.ContextId),
                    position.Id("tradeId"),position.Id("bindingId"),revision??position.GetProperty("revision").GetInt32(),type??position.Text("instrumentType"));
                return JsonSerializer.SerializeToElement(await reads.CloseOutDraft(connection,view,request,ct),Json);
            },CancellationToken.None);
        // One adjustment draft read under the trader's own authority at a working frame.
        Task<JsonElement> Adjust(string frameName,JsonElement position,string direction,string quantity,string? type=null)=>
            database.WithIdentity("trader","ReadTrades",async(connection,ct)=>
            {
                var frame=await ResolveFrame(connection,frameName,ct);
                var view=await TradingView.Capture(connection,new KnowledgeResolver(database.Manifest.CatalogId),frame,ct);
                var request=new PositionAdjustmentDraftRequest(new(frame.Id,TradingBlotter.Convention,"current",null),
                    position.Id("tradeId"),position.Id("bindingId"),position.GetProperty("revision").GetInt32(),type??position.Text("instrumentType"),direction,quantity);
                return JsonSerializer.SerializeToElement(await reads.PositionAdjustmentDraft(connection,view,request,ct),Json);
            },CancellationToken.None);
        // A refusal is a close_out error whose reason states every given phrase; a draft or any other failure fails the check.
        async Task Refused(string name,Func<Task<JsonElement>> read,params string[] reasons)
        {
            try{var draft=await read();Check(name,false,draft);}
            catch(MarketDataException error){Check(name,error.Code=="close_out"&&reasons.All(r=>error.Message.Contains(r,StringComparison.Ordinal)),new{error.Code,error.Message});}
            catch(Exception error){Check(name,false,error.GetType().Name+": "+error.Message);}
        }
        // And one for a later change states when the latest took effect.
        async Task Stale(string name,Func<Task<JsonElement>> read,string reason,string latest)
        {
            try{var draft=await read();Check(name,false,draft);}
            catch(LaterPositionChangeException error){Check(name,error.Code=="close_out"&&error.Message.Contains(reason,StringComparison.Ordinal)&&error.ChangedAt==Frame(latest).At,new{error.Code,error.Message,error.ChangedAt});}
            catch(Exception error){Check(name,false,error.GetType().Name+": "+error.Message);}
        }
        static string[] Strings(JsonElement array,string field)=>array.EnumerateArray().Select(e=>e.Text(field)).ToArray();

        // A long future closes with a sale of the same lots of the same contract in the same book, at the Blotter's mark.
        var future=Position("future");
        var draft=await Draft("booking",future);var terms=draft.GetProperty("terms");var price=draft.GetProperty("price");
        Check("a long 40-lot future drafts a 40-lot sale of its contract at the Blotter's mark",draft.Text("kind")=="future"&&
            terms.Text("lots")=="-40"&&terms.Text("contractId")==future.Text("contractId")&&terms.Text("curve")==future.Text("curve")&&
            terms.Text("bookId")==future.Text("bookId")&&terms.Text("executionPrice")==future.Text("mark")&&price.Text("value")==future.Text("mark")&&
            terms.Text("legalEntityId")==future.Text("legalEntityId")&&terms.Text("counterpartyId")==future.Text("counterpartyId"),draft);
        Check("the future's price names its source, unit and close",price.Text("source")=="curve_price"&&price.Text("unit")==future.Text("priceUnit")&&
            DateTimeOffset.Parse(price.Text("closeAt"))==Frame("booking").At&&!string.IsNullOrWhiteSpace(price.Text("closeLabel")),price);
        Check("the future draft carries no server-assigned booking facts or operation identity",
            !new[]{"operationId","executedAt","traderId","traderRevision","tradeDate"}.Any(key=>terms.TryGetProperty(key,out _)),terms);
        Check("the same request twice returns identical JSON",(await Draft("booking",future)).GetRawText()==draft.GetRawText());
        await Refused("a future with no mark at the pinned close is refused",()=>Draft("unpriced",future),"no curve price");
        Check("a short future drafts a purchase of its lots",(await Draft("booking",Position("shortFuture"))).GetProperty("terms").Text("lots")=="15");
        // Booking admits a future only from its eligibility to its last trading instant (futures_execution); January's has
        // expired by the February close, so its close-out could not be booked and is refused rather than drafted.
        await Refused("a future whose contract has expired at the close is refused",()=>Draft("february",future),"does not trade at this close");

        // Revisions resolve under the knowledge cutoff: a superseded or not-yet-known revision is refused, never substituted.
        var amended=Position("amendedFuture");var earlier=fixture.GetProperty("earlierContext").Deserialize<ScheduleContext>(Json)!;
        await Refused("a superseded revision is refused",()=>Draft("booking",amended,revision:1),"not the current revision");
        Check("the current revision drafts its own lots",(await Draft("booking",amended)).GetProperty("terms").Text("lots")=="-6");
        Check("under an earlier cutoff, the revision then current drafts its own lots",
            (await Draft("booking",amended,revision:1,earlier:earlier)).GetProperty("terms").Text("lots")=="-5");
        await Refused("under an earlier cutoff, a revision recorded later is refused",()=>Draft("booking",amended,revision:2,earlier:earlier),"not the current revision");

        // A one-period pay-fixed swap closes receiving fixed on the same quantity at its mark.
        var swap=Position("swap");
        draft=await Draft("booking",swap);terms=draft.GetProperty("terms");var periods=draft.GetProperty("periods");
        Check("a pay-fixed swap drafts the receive-fixed swap of its period at the Blotter's mark",draft.Text("kind")=="financial_swap"&&
            terms.Text("fixedCoefficient")=="1"&&terms.Text("quantity")==swap.Text("quantity")&&terms.GetProperty("fixed").Text("price")==swap.Text("mark")&&
            terms.Text("bookId")==swap.Text("bookId")&&periods.GetArrayLength()==1&&periods[0].Text("price")==swap.Text("mark")&&
            periods[0].Text("quantity")==swap.Text("quantity")&&draft.GetProperty("settledPeriodsExcluded").GetInt32()==0,draft);
        Check("the swap draft carries no server-assigned facts or amendment terms",
            !new[]{"operationId","executedAt","traderId","traderRevision","tradeDate","tradeId","expectedRevision","effectiveAt","reason"}.Any(key=>terms.TryGetProperty(key,out _)),terms);
        await Refused("a swap with no mark at the pinned close is refused",()=>Draft("swapUnpriced",swap),"no curve price");
        await Refused("a swap of two floating sides is refused",()=>Draft("booking",Position("floatFloat")),"two floating sides");
        await Refused("a daily-averaged period is refused",()=>Draft("booking",Position("averaged")),"2021-01-01","averages several curve prices");

        // A scheduled swap (D214) reverses every period, each at its own mark and with its own quantity.
        var scheduled=Position("scheduled");
        draft=await Draft("booking",scheduled);terms=draft.GetProperty("terms");periods=draft.GetProperty("periods");
        var first=terms.GetProperty("scheduled").GetProperty("first").GetProperty("periods");
        Check("an unsettled scheduled swap reverses every period at each period's mark",terms.Text("firstCoefficient")=="1"&&
            Strings(periods,"from").SequenceEqual(Strings(scheduled.GetProperty("periods"),"from"))&&
            Strings(periods,"price").SequenceEqual(Strings(scheduled.GetProperty("periods"),"bookingMark"))&&
            first.EnumerateArray().Select(p=>p.GetProperty("fixed").Text("price")).SequenceEqual(Strings(scheduled.GetProperty("periods"),"bookingMark")),draft);
        Check("the scheduled swap keeps its per-period quantities",
            Strings(periods,"quantity").SequenceEqual(Strings(scheduled.GetProperty("periods"),"quantity"))&&
            Strings(first,"amount").SequenceEqual(Strings(scheduled.GetProperty("periods"),"quantity"))&&terms.GetProperty("quantity").ValueKind==JsonValueKind.Null,draft);
        await Refused("a period fixed but not settled refuses the whole draft and names that period",()=>Draft("february",scheduled),"2021-01-01","fixed but not settled");

        // Two settled periods are left untouched; the draft covers only the remaining ones.
        var settled=Position("settled");
        draft=await Draft("february",settled);terms=draft.GetProperty("terms");periods=draft.GetProperty("periods");
        var remaining=scheduled.GetProperty("periods").EnumerateArray().Where(p=>p.Text("from") is "2021-03-01" or "2021-04-01").ToArray();
        Check("a swap with two settled periods drafts only its remaining periods",draft.GetProperty("settledPeriodsExcluded").GetInt32()==2&&
            Strings(periods,"from").SequenceEqual(["2021-03-01","2021-04-01"])&&
            Strings(periods,"price").SequenceEqual(remaining.Select(p=>p.Text("februaryMark")))&&
            Strings(periods,"quantity").SequenceEqual(remaining.Select(p=>p.Text("quantity")))&&
            terms.GetProperty("scheduled").GetProperty("second").GetProperty("periods").GetArrayLength()==2,draft);
        // Settlement determined under an earlier revision still settles the same periods of the amended revision.
        var amendedSettled=Position("amendedSettled");
        try
        {
            draft=await Draft("february",amendedSettled);periods=draft.GetProperty("periods");
            Check("a swap settled across an amendment excludes its two settled periods and drafts the amended March",
                amendedSettled.GetProperty("revision").GetInt32()==2&&draft.GetProperty("settledPeriodsExcluded").GetInt32()==2&&
                Strings(periods,"from").SequenceEqual(["2021-03-01","2021-04-01"])&&Strings(periods,"quantity").SequenceEqual(["350","400"])&&
                Strings(periods,"price").SequenceEqual(remaining.Select(p=>p.Text("februaryMark"))),draft);
        }
        catch(MarketDataException error){Check("a swap settled across an amendment excludes its two settled periods and drafts the amended March",false,new{error.Code,error.Message});}
        await Refused("a period settled on one side only refuses the whole draft and names that period",()=>Draft("february",Position("partlySettled")),"2021-01-01","settled on one side only");
        // Settlement recorded after a cutoff is not known under it: the same close then sees January fixed and unsettled.
        var unsettled=fixture.GetProperty("unsettledContext").Deserialize<ScheduleContext>(Json)!;
        await Refused("under a cutoff before the settlements, the settled swap's January is fixed but not settled",
            ()=>Draft("february",settled,earlier:unsettled),"2021-01-01","fixed but not settled");
        await Refused("a contract-total swap with settled periods is refused",()=>Draft("february",Position("contractTotal")),"contract-total quantity");

        // A draft at a close is refused once the position is known to change, or to settle, after that close: it would offset what the
        // position no longer is. The bookings were for 100 and 8 lots on 16 December, changed on the 17th to 60 and 3. The
        // future was changed again, to 2, at the booking close.
        var unchanged=fixture.GetProperty("unchangedContext").Deserialize<ScheduleContext>(Json)!;
        var staleSwap=Position("swapBeforeChange");var staleFuture=Position("futureBeforeChange");var settledLater=Position("swapBeforeSettlement");
        await Stale("a swap changed after the close is refused, saying when it changed",()=>Draft("before",staleSwap),"changed after the selected close","between");
        await Stale("a future changed twice after the close is refused, saying when it last changed",()=>Draft("before",staleFuture),"changed after the selected close","booking");
        await Stale("a swap settled in part after the close is refused, saying when",()=>Draft("before",settledLater),"settled after the selected close","between");
        await Stale("an increase of a swap changed after the close is refused",()=>Adjust("before",staleSwap,"increase","10"),"changed after the selected close","between");
        await Stale("a reduction of a future changed after the close is refused",()=>Adjust("before",staleFuture,"reduce","1"),"changed after the selected close","booking");
        await Refused("an increase of a scheduled swap settled after the close is refused for what no close would allow",()=>Adjust("before",settledLater,"increase","10"),"Book the change as a swap of its own");
        foreach(var close in new[]{"between","booking"})
            Check($"at the {close} close, the changed swap drafts what it holds then",(await Draft(close,Position("changedSwap"))).GetProperty("terms").Text("quantity")=="60");
        Check("from its last change on, the changed future drafts what it holds",(await Draft("booking",Position("changedFuture"))).GetProperty("terms").Text("lots")=="-2");
        await Refused("from the settlement on, the settled swap says what is ambiguous",()=>Draft("between",settledLater),"settled on one side only");
        // What was recorded after a knowledge cutoff does not enter the view under it.
        Check("under a cutoff before the change, the swap drafts what it was known to hold",
            (await Draft("before",staleSwap,earlier:unchanged)).GetProperty("terms").Text("quantity")=="100");
        Check("under a cutoff before the change, the future drafts what it was known to hold",
            (await Draft("before",staleFuture,earlier:unchanged)).GetProperty("terms").Text("lots")=="-8");
        Check("under a cutoff before the settlement, the swap drafts every period",
            (await Draft("before",settledLater,earlier:unchanged)).GetProperty("periods").GetArrayLength()==4);

        // An adjustment (D424) trades a stated quantity on the position's own side to increase it and on the other to reduce it.
        // The expected lots follow from the bookings (long 40, short 15), never from the draft read.
        var closing=await Draft("booking",future);
        foreach(var (name,held,direction,quantity,lots) in new[]{("long 40-lot",future,"increase","10","10"),("long 40-lot",future,"reduce","10","-10"),("long 40-lot",future,"reduce","40","-40"),
            ("short 15-lot",Position("shortFuture"),"increase","5","-5"),("short 15-lot",Position("shortFuture"),"reduce","15","15")})
        {
            var adjusted=await Adjust("booking",held,direction,quantity);
            Check($"a {name} future drafts {lots} lots to {direction} it by {quantity}",adjusted.Text("kind")=="future"&&adjusted.GetProperty("terms").Text("lots")==lots&&
                adjusted.GetProperty("adjustment").Text("direction")==direction&&adjusted.GetProperty("adjustment").Text("quantity")==quantity,adjusted);
        }
        var more=await Adjust("booking",future,"increase","10");
        Check("an adjustment repeats the close-out's contract, book, parties and price, and differs only in its lots",
            more.GetProperty("price").GetRawText()==closing.GetProperty("price").GetRawText()&&
            closing.GetProperty("terms").EnumerateObject().All(p=>p.Name=="lots"||more.GetProperty("terms").GetProperty(p.Name).GetRawText()==p.Value.GetRawText())&&
            more.GetProperty("terms").EnumerateObject().Count()==closing.GetProperty("terms").EnumerateObject().Count(),more);
        Check("a close-out states no adjustment",!closing.TryGetProperty("adjustment",out _),closing);
        Check("the same adjustment twice returns identical JSON",(await Adjust("booking",future,"increase","10")).GetRawText()==more.GetRawText());
        await Refused("a reduction beyond the lots held is refused, naming what is held",()=>Adjust("booking",Position("shortFuture"),"reduce","20"),"15 lots","would reverse it");
        foreach(var quantity in new[]{"0","0.0","-5","+5","1e3","1/3"," 10","10 ","","1,000",".5","5."})
            await Refused($"a quantity stated as '{quantity}' is refused",()=>Adjust("booking",future,"increase",quantity),"quantity");
        foreach(var direction in new[]{"sell","buy","Increase",""})
            await Refused($"a direction stated as '{direction}' is refused",()=>Adjust("booking",future,direction,"10"),"increases or reduces");
        await Refused("an adjustment of a future with no mark at the pinned close is refused",()=>Adjust("unpriced",future,"increase","10"),"no curve price");
        await Refused("an adjustment of a future whose contract has expired at the close is refused",()=>Adjust("february",future,"increase","10"),"does not trade at this close");
        // A one-schedule swap keeps its own sides to increase and reverses them to reduce; the fixture's swap pays fixed on 100.
        var bigger=await Adjust("booking",swap,"increase","25");var smaller=await Adjust("booking",swap,"reduce","25");
        Check("a pay-fixed swap drafts a pay-fixed swap of the stated quantity to increase it",bigger.GetProperty("terms").Text("fixedCoefficient")=="-1"&&
            bigger.GetProperty("terms").Text("quantity")=="25"&&bigger.GetProperty("periods")[0].Text("quantity")=="25"&&bigger.GetProperty("periods")[0].Text("price")==swap.Text("mark"),bigger);
        Check("and a receive-fixed swap of the stated quantity to reduce it",smaller.GetProperty("terms").Text("fixedCoefficient")=="1"&&
            smaller.GetProperty("terms").Text("quantity")=="25"&&smaller.GetProperty("terms").GetProperty("fixed").Text("price")==swap.Text("mark"),smaller);
        await Refused("a swap's reduction beyond its quantity is refused",()=>Adjust("booking",swap,"reduce","100.5"),"quantity of 100","would reverse it");
        await Refused("a scheduled swap's adjustment is refused",()=>Adjust("booking",Position("scheduled"),"increase","10"),"quantity for each period");
        foreach(var type in new[]{"heat_rate","ppa","physical_gas","futures_option"})
            await Refused($"an adjustment of a {type} position is refused by name",()=>Adjust("booking",swap,"increase","10",type:type),$"Adjustment drafts are not available for {type} yet.");
        await Refused("a close-out of an instrument no draft supports is refused by name",()=>Draft("booking",swap,type:"physical_gas"),"Close-out drafts are not available for physical_gas yet.");

        // Close-out of other instrument types is not yet defined.
        foreach(var type in new[]{"heat_rate","ppa"})
            await Refused($"a {type} position is refused",()=>Draft("booking",swap,type:type),$"Close-out drafts are not available for {type} yet.");
        if(failed.Count!=0)throw new Exception($"{failed.Count} close-out draft checks failed: {string.Join("; ",failed)}");
        Console.WriteLine($"PASS close-out drafts: {passed} checks");
    }
}
