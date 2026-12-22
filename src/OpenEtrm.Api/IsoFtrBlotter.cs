using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

internal static class IsoFtrBlotter
{
    internal static async Task<IsoFtrRun> Run(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<Guid> books,
        ImmutableArray<Guid> portfolios,
        CancellationToken ct,
        TradePositionSelection? position = null,
        ImmutableHashSet<Guid>? trades = null) =>
        new(connection, database, frame, BlotterRun.Selected(await IsoFtrPositions.Read(connection, database.Manifest, books, portfolios, ct, position),trades,p=>p.Trade));

    private static bool IsPositionUnavailable(MarketDataException ex) => ex.Code is
        "iso_ftr_mta_missing" or
        "iso_ftr_mta_ambiguous" or
        "iso_ftr_da_source_ambiguous" or
        "interval_actual_missing" or
        "iso_ftr_unresolved_interval" or
        "side_payment_due" or
        "market_inputs_missing" or
        "market_inputs_not_effective" or
        "curve_not_selected" or
        "missing_observation";

    internal sealed class IsoFtrRun(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<IsoFtrPosition> positions) : IBlotterProductRun
    {
        public int Positions => positions.Length;

        public async IAsyncEnumerable<ImmutableArray<JsonObject>> Units([EnumeratorCancellation] CancellationToken ct)
        {
            if (positions.IsEmpty) yield break;

            ImmutableDictionary<(Guid TradeId, Guid BindingId), IsoFtrPositionValuationSummary>? details = null;
            try
            {
                details = await IsoFtrPortfolio.EvaluateDetails(connection, database, frame, positions, ct);
            }
            catch (MarketDataException ex) when (IsPositionUnavailable(ex))
            {
                details = null;
            }

            if (details is not null)
            {
                if (details.Count != positions.Length || !positions.Select(p => (p.Trade, p.Binding)).ToHashSet().SetEquals(details.Keys))
                    throw new MarketDataException("iso_ftr_portfolio", "Every held ISO FTR obligation must produce one complete valuation.");
                foreach (var position in positions)
                    yield return [Populate(position.Holding(), details[(position.Trade, position.Binding)])];
                yield break;
            }

            foreach (var position in positions)
            {
                var row = position.Holding();
                try
                {
                    var single = await IsoFtrPortfolio.EvaluateDetails(connection, database, frame, [position], ct);
                    Populate(row, single[(position.Trade, position.Binding)]);
                }
                catch (MarketDataException ex) when (IsPositionUnavailable(ex))
                {
                    row["unavailableReason"] = ex.Message;
                }
                yield return [row];
            }
        }

        private static JsonObject Populate(JsonObject row, IsoFtrPositionValuationSummary summary)
        {
            row["presentValue"] = summary.NetPresentValue.ToExactString();
            row["targetAllocationPv"] = summary.TargetAllocationPv.ToExactString();
            row["acquisitionCostPv"] = summary.AcquisitionCostPv.ToExactString();
            row["settledHours"] = summary.SettledHours;
            row["unsettledHours"] = summary.UnsettledHours;
            row["totalHours"] = summary.TotalHours;
            return row;
        }
    }
}
