using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Npgsql;

namespace OpenEtrm.Api;

// The report uses the portfolio's retained executor and exact market groups.
// Keep row order and the exact held binding even when it has no value.
internal static class LngBlotter
{
 internal static async Task<LngRun> Run(NpgsqlConnection connection,PreviewDatabase database,InputFrame frame,
  ImmutableArray<Guid> books,ImmutableArray<Guid> portfolios,CancellationToken ct,TradePositionSelection? position=null,ImmutableHashSet<Guid>? trades=null)=>
  new(connection,database,frame,BlotterRun.Selected(await LngPositions.Read(connection,database.Manifest,books,portfolios,ct,position),trades,p=>p.Trade));
 internal sealed class LngRun(NpgsqlConnection connection,PreviewDatabase database,InputFrame frame,ImmutableArray<LngPosition> positions):IBlotterProductRun
 {
  public int Positions=>positions.Length;
  public async IAsyncEnumerable<ImmutableArray<JsonObject>> Units([EnumeratorCancellation]CancellationToken ct)
  {
   if(positions.IsEmpty)yield break;
   var groups=await LngPortfolio.Prepare(connection,database,frame,positions,[],false,ct);
   var values=await PhysicalPortfolioInput.Blotter(connection,database,groups,ct);
   foreach(var position in positions)
   {
    var (value,reason)=values[(position.Trade,position.Binding)];
    var row=position.Holding();
    row["presentValue"]=value;
    row["unavailableReason"]=reason;
    yield return [row];
   }
  }
 }
}
