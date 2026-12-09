using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power.Structured;

namespace OpenEtrm.Api;

// The report uses the portfolio's retained executor and exact market groups for supplied plans,
// and isolates extrinsic thermal tolls individually so missing volatility/correlation marks surface
// cleanly as unavailableReason without withholding other rows.
internal static class OperatingBlotter
{
 internal static async Task<OperatingRun> Run(NpgsqlConnection connection,PreviewDatabase database,InputFrame frame,
  ImmutableArray<Guid> books,ImmutableArray<Guid> portfolios,CancellationToken ct,TradePositionSelection? position=null)=>
  new(connection,database,frame,await OperatingPositions.Read(connection,database.Manifest,books,portfolios,ct,position));
 internal sealed class OperatingRun(NpgsqlConnection connection,PreviewDatabase database,InputFrame frame,ImmutableArray<OperatingPosition> positions):IBlotterProductRun
 {
  public int Positions=>positions.Length;
  public async IAsyncEnumerable<ImmutableArray<JsonObject>> Units([EnumeratorCancellation]CancellationToken ct)
  {
   if(positions.IsEmpty)yield break;
   var thermalIds=positions.Where(p=>p.Physical.Text("kind")=="thermal").Select(p=>p.Binding).ToArray();
   var policies=thermalIds.Length==0
    ? ImmutableDictionary<Guid,RetainedThermalTollValuationPolicy>.Empty
    : await ThermalTollExtrinsicStore.ReadActivePolicies(connection,database.Manifest.CatalogId,thermalIds,ct);

   var suppliedPositions=positions.Where(p=>!(p.Physical.Text("kind")=="thermal"&&policies.TryGetValue(p.Binding,out var pol)&&pol.IsExtrinsic)).ToImmutableArray();
   var suppliedValues=suppliedPositions.IsEmpty
    ? ImmutableDictionary<Guid,ExactMoney>.Empty
    : await OperatingPortfolio.Values(connection,database,frame,suppliedPositions,ct,ImmutableDictionary<Guid,RetainedThermalTollValuationPolicy>.Empty);
   if(suppliedValues.Count!=suppliedPositions.Length||!suppliedPositions.Select(p=>p.Binding).ToHashSet().SetEquals(suppliedValues.Keys))
    throw new MarketDataException("operating_portfolio","Every held operating instrument must have exactly one complete retained value.");

   foreach(var position in positions)
   {
    var row=position.Holding();
    var isThermal=position.Physical.Text("kind")=="thermal";
    policies.TryGetValue(position.Binding,out var activePolicy);
    if(isThermal)
    {
     row["valuationModel"]=activePolicy?.Model??ThermalTollExtrinsicPolicy.SuppliedPlan;
     row["valuationPolicyRevision"]=activePolicy?.Revision.ToString(CultureInfo.InvariantCulture);
    }
    if(isThermal&&activePolicy is {IsExtrinsic:true})
    {
     row["measure"]=OperatingPositions.ExtrinsicMeasure;
     row["measureLabel"]=OperatingPositions.ExtrinsicMeasureLabel;
     try{row["presentValue"]=(await OperatingPortfolio.Value(connection,database,frame,position,ct,activePolicy)).ToExactString();}
     catch(MarketDataException error)when(OperatingPortfolio.Unpriced(error)){row["unavailableReason"]=error.Code;}
    }
    else
    {
     row["presentValue"]=suppliedValues[position.Binding].ToExactString();
    }
    yield return [row];
   }
  }
 }
}
