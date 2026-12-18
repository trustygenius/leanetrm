using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

// A forward-curve file publishes each row through the ordinary direct point producer
// (D595). Review previews every row; recording publishes the whole file in one
// transaction or, when any row is refused, nothing.
internal sealed partial class PointTraderMarkStore
{
    internal async Task<JsonObject> Import(NpgsqlConnection c,CurveMarkImportRequest request,bool record,CancellationToken ct)
    {
        if(request is null||request.OperationId==Guid.Empty||request.Context is null||request.Source is null||string.IsNullOrWhiteSpace(request.OwnerId))throw Source();
        if(string.IsNullOrWhiteSpace(request.Evidence)||request.Evidence.Length>2000||request.Evidence.Contains('\0'))
            throw new MarketDataException("curve_import_evidence","Say where these values come from, in at most 2,000 characters.");
        // Import never offers the per-point edited-inputs view; that stays a separate explicit action.
        request=request with{Context=request.Context with{SnapshotId=null}};
        var parsed=CurveMarkImport.Parse(request.Text);
        var errors=parsed.Errors.ToList();var rows=new JsonArray();
        // Every row reads and publishes under this one source cutoff, so it is registered once for the whole file.
        // It stays registered when rows roll back, because each point lookup is admitted again at commit.
        await RequireOwner(c,request.OwnerId,ct);
        var known=await RequireContext(c,request.Context,ct);
        if(known.ReadCut is {} cut)await cut.Register(c,known,ct);
        await Sql(c,"SAVEPOINT curve_mark_import",ct);
        foreach(var row in parsed.Rows)
        {
            await Sql(c,"SAVEPOINT curve_mark_import_row",ct);
            try
            {
                rows.Add(await ImportRow(c,request,row,record,ct));
                await Sql(c,"RELEASE SAVEPOINT curve_mark_import_row",ct);
            }
            catch(Exception error)when(RowRefusal(error) is {} refusal)
            {
                await Sql(c,"ROLLBACK TO SAVEPOINT curve_mark_import_row;RELEASE SAVEPOINT curve_mark_import_row",CancellationToken.None);
                errors.Add(new(row.Row,null,refusal.Code,refusal.Message));
            }
        }
        var recorded=record&&errors.Count==0;
        await Sql(c,record&&!recorded?"ROLLBACK TO SAVEPOINT curve_mark_import;RELEASE SAVEPOINT curve_mark_import":"RELEASE SAVEPOINT curve_mark_import",ct);
        return JsonSerializer.SerializeToNode(new{format=CurveMarkImport.Format,request.OperationId,request.OwnerId,request.Context,request.Source,
            recorded,rows=record&&!recorded?new JsonArray():rows,errors=errors.OrderBy(e=>e.Row)},PointTraderMarkCommands.Json)!.AsObject();
    }

    private async Task<JsonNode> ImportRow(NpgsqlConnection c,CurveMarkImportRequest request,CurveMarkImportRow row,bool record,CancellationToken ct)
    {
        var operation=CurveMarkImport.RowOperation(request.OperationId,row);
        var value=ExactDecimal.Parse(row.Value).ToString();
        // A retried import returns each row's first outcome rather than resolving the point again.
        var prior=await Status(c,new(request.OwnerId,operation),ct);
        if(prior["found"]!.GetValue<bool>())
        {
            var command=prior["command"]!;
            if(command["value"]!.GetValue<string>()!=value||command["target"]!["curveCode"]!.GetValue<string>()!=row.Curve)
                throw new MarketDataException("curve_import_conflict",$"This import already published {command["value"]} for this point. Start a new import to publish a different value.");
            return Row(row,operation,value,null,null,"already_recorded");
        }
        // The point lookup binds its transaction to the source cutoff, which refuses every later write.
        // Rolling the lookup back releases that binding and keeps only the point it found.
        await Sql(c,"SAVEPOINT curve_mark_import_point",ct);
        var setup=JsonSerializer.SerializeToElement(await Setup(c,new(request.Context,request.Source,row.Curve,null,CurveMarkImport.Search(row),0,2,null,"live_at_value_time_v1"),null,ct),PointTraderMarkCommands.Json);
        await Sql(c,"ROLLBACK TO SAVEPOINT curve_mark_import_point;RELEASE SAVEPOINT curve_mark_import_point",ct);
        var choices=setup.GetProperty("choices");var unavailable=setup.GetProperty("unavailable");
        if(choices.GetArrayLength()+unavailable.GetArrayLength()>1)
            throw new MarketDataException("curve_import_ambiguous","More than one point matches this curve and delivery period.");
        if(unavailable.GetArrayLength()==1)throw Unavailable(unavailable[0].Text("reason"));
        if(choices.GetArrayLength()==0)
            throw new MarketDataException("curve_import_point","No directly marked point has this curve code and delivery period under the selected source.");
        var choice=choices[0];
        var target=choice.GetProperty("target").Deserialize<PointTraderMarkTarget>(PointTraderMarkCommands.Json)!;
        var result=await Execute(c,new(operation,request.OwnerId,request.Context,PointTraderMarkCommands.Policy,target,row.Value,request.Evidence,null),!record,ct);
        var previous=choice.GetProperty("previous");
        return Row(row,operation,result["command"]!["value"]!.GetValue<string>(),choice.Text("label"),
            previous.ValueKind==JsonValueKind.Null?null:previous.Text("value"),result["acknowledgement"]!.GetValue<bool>()?"acknowledge":"publish");
    }

    private static JsonNode Row(CurveMarkImportRow row,Guid operation,string value,string? label,string? previous,string effect)=>
        JsonSerializer.SerializeToNode(new{row.Row,row.Curve,row.DeliveryFrom,row.DeliveryTo,value,label,previous,effect,operationId=operation},PointTraderMarkCommands.Json)!;

    private static MarketDataException Unavailable(string reason)=>new("curve_import_"+reason,reason switch{
        "source_expired"=>"This contract expired before the value time.",
        "ambiguous_point"=>"This point already has competing source values. Resolve them before importing.",
        "final_predecessor_required"=>"This point's current value is not final.",
        "point_source_stale"=>"This point's current value is not known at the selected knowledge time.",
        _=>"This point cannot be published."});

    // Refusals of one row are reported against that row. Authority, ownership and
    // connection failures concern the whole request and still refuse it.
    private static MarketDataException? RowRefusal(Exception error)=>error switch
    {
        MarketDataException m when m.Code is not("point_trader_mark_owner_changed" or "point_trader_mark_source")=>m,
        Npgsql.PostgresException p when p.SqlState=="P0001"&&p.MessageText.StartsWith("point_trader_mark_",StringComparison.Ordinal)&&p.MessageText!="point_trader_mark_denied"
            =>new(p.MessageText,p.MessageText is "point_trader_mark_stale" or "point_trader_mark_conflict"
                ?"This point changed while the file was reviewed. Review the file again."
                :"The market value producer refused this point."),
        _=>null
    };

    private static async Task Sql(NpgsqlConnection c,string sql,CancellationToken ct)
    {
        await using var command=ScheduleStore.Command(c,sql);
        await command.ExecuteNonQueryAsync(ct);
    }
}
