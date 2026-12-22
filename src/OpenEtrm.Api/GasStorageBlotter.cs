using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;

namespace OpenEtrm.Api;

// Each contract is valued on its own: one without a plan in force, missing volatility marks, or already flowing is
// listed with its reason and does not withhold the others.
internal static class GasStorageBlotter
{
    internal static async Task<ContractRun> Run(NpgsqlConnection connection,PreviewDatabase database,InputFrame frame,
        ImmutableArray<Guid> books,ImmutableArray<Guid> portfolios,CancellationToken ct,TradePositionSelection? position=null,ImmutableHashSet<Guid>? trades=null)=>
        new(connection,database,frame,BlotterRun.Selected(await GasStoragePositions.Read(connection,database.Manifest,books,portfolios,ct,position),trades,p=>p.Trade));
    internal sealed class ContractRun(NpgsqlConnection connection,PreviewDatabase database,InputFrame frame,ImmutableArray<GasStoragePosition> positions):IBlotterProductRun
    {
        public int Positions=>positions.Length;
        public async IAsyncEnumerable<ImmutableArray<JsonObject>> Units([EnumeratorCancellation]CancellationToken ct)
        {
            var policies=positions.IsEmpty
                ? ImmutableDictionary<Guid,RetainedGasStorageValuationPolicy>.Empty
                : await GasStorageExtrinsicStore.ReadActivePolicies(connection,database.Manifest.CatalogId,positions.Select(p=>p.Binding),ct);
            var actualsHeads=positions.IsEmpty
                ? ImmutableDictionary<Guid,RetainedGasStorageActualsHead>.Empty
                : await GasStoragePortfolio.ReadActualsHeads(connection,database.Manifest.CatalogId,positions.Select(p=>p.Binding),ct);
            foreach(var position in positions)
            {
                var row=position.Holding();
                policies.TryGetValue(position.Binding,out var activePolicy);
                row["valuationModel"]=activePolicy?.Model??GasStorageExtrinsicPolicy.PlanValuation;
                row["valuationPolicyRevision"]=activePolicy?.Revision.ToString(CultureInfo.InvariantCulture);
                if(activePolicy is {IsExtrinsic:true})
                {
                    row["measure"]=GasStoragePositions.ExtrinsicMeasure;
                    row["measureLabel"]=GasStoragePositions.ExtrinsicMeasureLabel;
                }
                try{row["presentValue"]=(await GasStoragePortfolio.Value(connection,database,frame,position,ct,activePolicy,actualsHeads)).ToExactString();}
                catch(MarketDataException error)when(GasStoragePortfolio.Unpriced(error)){row["unavailableReason"]=error.Code;}
                yield return [row];
            }
        }
    }
}
