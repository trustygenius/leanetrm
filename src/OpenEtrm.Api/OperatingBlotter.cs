using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power.Structured;

namespace OpenEtrm.Api;

// The report uses the portfolio's retained executor and exact market groups for supplied plans,
// and isolates extrinsic thermal tolls and extrinsic batteries individually so missing volatility
// or correlation marks surface cleanly as unavailableReason without withholding other rows.
internal static class OperatingBlotter
{
 internal static async Task<OperatingRun> Run(NpgsqlConnection connection,PreviewDatabase database,InputFrame frame,
  ImmutableArray<Guid> books,ImmutableArray<Guid> portfolios,CancellationToken ct,TradePositionSelection? position=null,ImmutableHashSet<Guid>? trades=null)=>
  new(connection,database,frame,BlotterRun.Selected(await OperatingPositions.Read(connection,database.Manifest,books,portfolios,ct,position),trades,p=>p.Trade));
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
   var batteryIds=positions.Where(p=>p.Physical.Text("kind")=="battery").Select(p=>p.Binding).ToArray();
   var batteryPolicies=batteryIds.Length==0
    ? ImmutableDictionary<Guid,RetainedBatteryValuationPolicy>.Empty
    : await BatteryExtrinsicStore.ReadActivePolicies(connection,database.Manifest.CatalogId,batteryIds,ct);

   var suppliedPositions=positions.Where(p=>
    !(p.Physical.Text("kind")=="thermal"&&policies.TryGetValue(p.Binding,out var pol)&&pol.IsExtrinsic) &&
    !(p.Physical.Text("kind")=="battery"&&batteryPolicies.TryGetValue(p.Binding,out var bPol)&&bPol.IsExtrinsic)).ToImmutableArray();
   var suppliedValues=suppliedPositions.IsEmpty
    ? ImmutableDictionary<Guid,ExactMoney>.Empty
    : await OperatingPortfolio.Values(connection,database,frame,suppliedPositions,ct,
       ImmutableDictionary<Guid,RetainedThermalTollValuationPolicy>.Empty,
       ImmutableDictionary<Guid,RetainedBatteryValuationPolicy>.Empty);
   if(suppliedValues.Count!=suppliedPositions.Length||!suppliedPositions.Select(p=>p.Binding).ToHashSet().SetEquals(suppliedValues.Keys))
    throw new MarketDataException("operating_portfolio","Every held operating instrument must have exactly one complete retained value.");

   foreach(var position in positions)
   {
    var row=position.Holding();
    var kind=position.Physical.Text("kind");
    var isThermal=kind=="thermal";
    var isBattery=kind=="battery";
    policies.TryGetValue(position.Binding,out var activePolicy);
    batteryPolicies.TryGetValue(position.Binding,out var activeBatteryPolicy);
    if(isThermal)
    {
     row["valuationModel"]=activePolicy?.Model??ThermalTollExtrinsicPolicy.SuppliedPlan;
     row["valuationPolicyRevision"]=activePolicy?.Revision.ToString(CultureInfo.InvariantCulture);
    }
    else if(isBattery)
    {
     row["valuationModel"]=activeBatteryPolicy?.Model??BatteryExtrinsicPolicy.SuppliedPlan;
     row["valuationPolicyRevision"]=activeBatteryPolicy?.Revision.ToString(CultureInfo.InvariantCulture);
    }

    if(isThermal&&activePolicy is {IsExtrinsic:true})
    {
     row["measure"]=OperatingPositions.ExtrinsicMeasure;
     row["measureLabel"]=OperatingPositions.ExtrinsicMeasureLabel;
     try{row["presentValue"]=(await OperatingPortfolio.Value(connection,database,frame,position,ct,activePolicy:activePolicy)).ToExactString();}
     catch(MarketDataException error)when(OperatingPortfolio.Unpriced(error)){row["unavailableReason"]=error.Code;}
    }
    else if(isBattery&&activeBatteryPolicy is {IsExtrinsic:true})
    {
     row["measure"]=OperatingPositions.BatteryExtrinsicMeasure;
     row["measureLabel"]=OperatingPositions.BatteryExtrinsicMeasureLabel;
     try{row["presentValue"]=(await OperatingPortfolio.Value(connection,database,frame,position,ct,activeBatteryPolicy:activeBatteryPolicy)).ToExactString();}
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
