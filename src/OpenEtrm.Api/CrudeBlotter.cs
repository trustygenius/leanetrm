using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

// The report uses the portfolio's retained executor and exact market groups.
// Keep row order and the exact held binding even when it has no value.
internal static class CrudeBlotter
{
 internal static async Task<CrudeRun> Run(NpgsqlConnection connection,PreviewDatabase database,InputFrame frame,
  ImmutableArray<Guid> books,ImmutableArray<Guid> portfolios,CancellationToken ct,TradePositionSelection? position=null,ImmutableHashSet<Guid>? trades=null)=>
  new(connection,database,frame,BlotterRun.Selected(await CrudePositions.Read(connection,database.Manifest,books,portfolios,ct,position),trades,p=>p.Trade));
 internal sealed class CrudeRun(NpgsqlConnection connection,PreviewDatabase database,InputFrame frame,ImmutableArray<CrudePosition> positions):IBlotterProductRun
 {
  public int Positions=>positions.Length;
  public async IAsyncEnumerable<ImmutableArray<JsonObject>> Units([EnumeratorCancellation]CancellationToken ct)
  {
   if(positions.IsEmpty)yield break;
   var held=await CrudeHeldStore.Read(connection,database.Manifest.CatalogId,positions,frame.At,ct);
   var inputs=await CrudePortfolio.Prepare(connection,database,frame,positions,held,[],false,ct);
   var values=await PhysicalPortfolioInput.Blotter(connection,database,inputs.Groups,ct);
   var parts=inputs.Groups.SelectMany(g=>g.Evidence).ToLookup(e=>e.TradeId);
   var unpriced=inputs.Unpriced.ToDictionary(e=>e.TradeId,e=>e.Reason);
   foreach(var position in positions)
   {
    var row=position.Holding();
    if(!held.TryGetValue(position.Trade,out var now))
    {
     var (value,reason)=values[(position.Trade,position.Binding)];
     row["presentValue"]=value;
     row["unavailableReason"]=reason;
    }
    else Fill(row,position,now,[..parts[position.Trade].Select(e=>
    {
     var (value,reason)=values[(e.TradeId,e.BindingId)];
     return new HeldPart(e.InstrumentType switch{CrudePositions.CashType=>"accepted_cash",CrudePositions.StoreType=>"in_store",_=>"undelivered"},
      e.Quantity,value is null?null:ExactMoney.Parse(value,position.Currency),reason);
    }),..unpriced.TryGetValue(position.Trade,out var missing)?[new HeldPart("in_store",now.Owned,null,missing)]:ImmutableArray<HeldPart>.Empty]);
    yield return [row];
   }
  }
 }

 // One part of a started trade: the contract still to be delivered, the unpaid cash on accepted barrels, or the barrels in store.
 internal sealed record HeldPart(string Part,Quantity Quantity,ExactMoney? Value,string? Reason);

 // The trade stays one row whose value is the sum of its parts. Barrels left over after the delivery window cannot be valued until
 // someone records what happened to them; the rest of the trade keeps its value, and the row says that it is incomplete. Any other
 // missing part leaves the row without a value, because a sum without it would look complete.
 internal static void Fill(JsonObject row,CrudePosition position,CrudeHeldTrade held,ImmutableArray<HeldPart> parts)
 {
  var missing=parts.FirstOrDefault(p=>p.Reason is not null&&p.Reason!=CrudePortfolio.Unresolved)??
   (parts.Any(p=>p.Value is not null)?null:parts.FirstOrDefault(p=>p.Reason is not null));
  row["unavailableReason"]=missing?.Reason;
  row["presentValue"]=missing is not null?null:parts.Where(p=>p.Value is not null)
   .Aggregate(ExactMoney.Parse("0",position.Currency),(sum,p)=>sum.Add(p.Value!)).ToExactString();
  row["incomplete"]=missing is null&&parts.Any(p=>p.Reason is not null);
  row["held"]=new JsonObject{["accepted"]=held.Quantities.Accepted.Amount.ToString(),["released"]=held.Quantities.Released.Amount.ToString(),
   ["undelivered"]=held.Quantities.Open.Amount.ToString(),["parts"]=new JsonArray([..parts.Select(p=>new JsonObject{
    ["part"]=p.Part,["quantity"]=p.Quantity.Amount.ToString(),["presentValue"]=p.Value?.ToExactString(),["unavailableReason"]=p.Reason})])};
 }
}
