using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

internal static class IsoVirtualBlotter
{
    internal static async Task<VirtualRun> Run(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<Guid> books,
        ImmutableArray<Guid> portfolios,
        CancellationToken ct,
        TradePositionSelection? position = null,
        ImmutableHashSet<Guid>? trades = null) =>
        new(connection, database, frame, BlotterRun.Selected(await IsoVirtualPositions.Read(connection, database.Manifest, books, portfolios, ct, position),trades,p=>p.Trade));

    private static string? UnavailableReasonCode(MarketDataException ex) => ex.Code switch
    {
        "interval_actual_missing" or "iso_virtual_actual_missing" => "iso_virtual_actual_missing",
        "iso_virtual_rt_source_conflict" => "iso_virtual_rt_source_conflict",
        "iso_virtual_rt_source_ambiguous" => "iso_virtual_rt_source_ambiguous",
        "iso_lmp_incomplete_hour" => "iso_lmp_incomplete_hour",
        "iso_virtual_curve_unit" or "iso_lmp_component_mismatch" or "iso_lmp_component_missing" or "iso_lmp_structure_mismatch" or "iso_lmp_interval" or "iso_lmp_cadence" => "iso_lmp_data_invalid",
        "market_inputs_missing" or "market_inputs_not_effective" or "curve_not_selected" or "missing_observation" => "market_inputs_missing",
        _ => null,
    };

    private static bool IsPositionUnavailable(MarketDataException ex) => UnavailableReasonCode(ex) is not null;

    internal sealed class VirtualRun(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<IsoVirtualPosition> positions) : IBlotterProductRun
    {
        public int Positions => positions.Length;

        public async IAsyncEnumerable<ImmutableArray<JsonObject>> Units([EnumeratorCancellation] CancellationToken ct)
        {
            if (positions.IsEmpty) yield break;

            ImmutableDictionary<(Guid TradeId, Guid BindingId), IsoVirtualValuationSummary>? details = null;
            try
            {
                details = await IsoVirtualPortfolio.EvaluateDetails(connection, database, frame, positions, ct);
            }
            catch (MarketDataException ex) when (IsPositionUnavailable(ex))
            {
                details = null;
            }

            if (details is not null)
            {
                foreach (var position in positions)
                    yield return [Populate(position.Holding(), details[(position.Trade, position.Binding)])];
                yield break;
            }

            foreach (var position in positions)
            {
                var row = position.Holding();
                try
                {
                    var single = await IsoVirtualPortfolio.EvaluateDetails(connection, database, frame, [position], ct);
                    Populate(row, single[(position.Trade, position.Binding)]);
                }
                catch (MarketDataException ex) when (UnavailableReasonCode(ex) is { } reasonCode)
                {
                    row["unavailableReason"] = reasonCode;
                }
                yield return [row];
            }
        }

        private static JsonObject Populate(JsonObject row, IsoVirtualValuationSummary summary)
        {
            row["presentValue"] = summary.NetDartPnl.ToExactString();
            row["daClearedCash"] = summary.DaClearedCash.ToExactString();
            row["rtFloatingValue"] = summary.RtFloatingValue.ToExactString();
            row["realizedDartPnl"] = summary.RealizedDartPnl.ToExactString();
            row["unrealizedDartPnl"] = summary.UnrealizedDartPnl.ToExactString();
            row["settledHours"] = summary.SettledHours;
            row["unsettledHours"] = summary.UnsettledHours;
            row["totalHours"] = summary.TotalHours;
            return row;
        }
    }
}
