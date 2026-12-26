using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Npgsql;

namespace OpenEtrm.Api;

internal static class FxTradeBlotter
{
    internal static async Task<FxRun> Run(
        NpgsqlConnection connection,
        PreviewDatabase database,
        PreviewData data,
        InputFrame frame,
        ImmutableArray<Guid> books,
        ImmutableArray<Guid> portfolios,
        FxValuationSelection? fxValuation,
        CancellationToken ct,
        TradePositionSelection? position = null,
        ImmutableHashSet<Guid>? trades = null) =>
        new(connection, database, data, frame, BlotterRun.Selected(await FxTradePositions.Read(connection, database.Manifest, books, portfolios, ct, position),trades,p=>p.Trade), fxValuation);

    internal sealed class FxRun(
        NpgsqlConnection connection,
        PreviewDatabase database,
        PreviewData data,
        InputFrame frame,
        ImmutableArray<FxTradePosition> positions,
        FxValuationSelection? fxValuation) : IBlotterProductRun
    {
        public int Positions => positions.Length;

        public async IAsyncEnumerable<ImmutableArray<JsonObject>> Units([EnumeratorCancellation] CancellationToken ct)
        {
            if (positions.IsEmpty) yield break;
            var (values, timings, unavailable) = await FxTradePortfolio.EvaluateForBlotter(connection, database, data, frame, positions, fxValuation, ct);
            foreach (var position in positions)
            {
                var row = position.Holding();
                var key = (position.Trade, position.Binding);
                if (values.TryGetValue(key, out var pv))
                {
                    row["presentValue"] = pv.ToExactString();
                    if (timings.TryGetValue(key, out var timing)) TradingBlotter.StateDiscountTiming(row, timing);
                }
                else if (unavailable.TryGetValue(key, out var reason))
                    row["unavailableReason"] = reason;
                else
                    row["unavailableReason"] = "fx_table_not_selected";
                yield return [row];
            }
        }
    }
}
