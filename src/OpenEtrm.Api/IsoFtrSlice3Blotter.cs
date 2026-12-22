using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

internal static class IsoFtrOptionBlotter
{
    internal static async Task<OptionRun> Run(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<Guid> books,
        ImmutableArray<Guid> portfolios,
        CancellationToken ct,
        TradePositionSelection? position = null,
        ImmutableHashSet<Guid>? trades = null) =>
        new(connection, database, frame, BlotterRun.Selected(await IsoFtrOptionPositions.Read(connection, database.Manifest, books, portfolios, ct, position),trades,p=>p.Trade));

    private static bool IsPositionUnavailable(MarketDataException ex) => ex.Code is
        "iso_ftr_mta_missing" or
        "iso_ftr_mta_ambiguous" or
        "iso_ftr_da_source_ambiguous" or
        "interval_actual_missing" or
        "iso_ftr_unresolved_interval" or
        "ercot_rn_option_determinants_missing" or
        "side_payment_due" or
        "market_inputs_missing" or
        "market_inputs_not_effective" or
        "curve_not_selected" or
        "missing_observation";

    internal sealed class OptionRun(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<IsoFtrOptionPosition> positions) : IBlotterProductRun
    {
        public int Positions => positions.Length;

        public async IAsyncEnumerable<ImmutableArray<JsonObject>> Units([EnumeratorCancellation] CancellationToken ct)
        {
            if (positions.IsEmpty) yield break;

            ImmutableDictionary<(Guid TradeId, Guid BindingId), IsoFtrOptionValuationSummary>? details = null;
            try
            {
                details = await IsoFtrSlice3Portfolio.EvaluateOptionDetails(connection, database, frame, positions, ct);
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
                    var single = await IsoFtrSlice3Portfolio.EvaluateOptionDetails(connection, database, frame, [position], ct);
                    Populate(row, single[(position.Trade, position.Binding)]);
                }
                catch (MarketDataException ex) when (IsPositionUnavailable(ex))
                {
                    row["unavailableReason"] = ex.Message;
                }
                yield return [row];
            }
        }

        private static JsonObject Populate(JsonObject row, IsoFtrOptionValuationSummary summary)
        {
            row["presentValue"] = summary.NetPresentValue.ToExactString();
            row["targetAllocationPv"] = summary.TargetAllocationPv.ToExactString();
            row["acquisitionCostPv"] = summary.AcquisitionCostPv.ToExactString();
            row["deratingAdjustment"] = summary.DeratingAdjustment.ToExactString();
            row["settledHours"] = summary.SettledHours;
            row["unsettledHours"] = summary.UnsettledHours;
            row["totalHours"] = summary.TotalHours;
            return row;
        }
    }
}

internal static class IsoArrBlotter
{
    internal static async Task<ArrRun> Run(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<Guid> books,
        ImmutableArray<Guid> portfolios,
        CancellationToken ct,
        TradePositionSelection? position = null,
        ImmutableHashSet<Guid>? trades = null) =>
        new(connection, database, frame, BlotterRun.Selected(await IsoArrPositions.Read(connection, database.Manifest, books, portfolios, ct, position),trades,p=>p.Trade));

    private static bool IsPositionUnavailable(MarketDataException ex) => ex.Code is
        "iso_arr_clearing_missing" or
        "iso_ftr_mta_missing" or
        "iso_ftr_mta_ambiguous" or
        "market_inputs_missing" or
        "market_inputs_not_effective";

    internal sealed class ArrRun(
        NpgsqlConnection connection,
        PreviewDatabase database,
        InputFrame frame,
        ImmutableArray<IsoArrPosition> positions) : IBlotterProductRun
    {
        public int Positions => positions.Length;

        public async IAsyncEnumerable<ImmutableArray<JsonObject>> Units([EnumeratorCancellation] CancellationToken ct)
        {
            if (positions.IsEmpty) yield break;

            ImmutableDictionary<(Guid TradeId, Guid BindingId), IsoArrValuationSummary>? details = null;
            try
            {
                details = await IsoFtrSlice3Portfolio.EvaluateArrDetails(connection, database, frame, positions, ct);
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
                    var single = await IsoFtrSlice3Portfolio.EvaluateArrDetails(connection, database, frame, [position], ct);
                    Populate(row, single[(position.Trade, position.Binding)]);
                }
                catch (MarketDataException ex) when (IsPositionUnavailable(ex))
                {
                    row["unavailableReason"] = ex.Message;
                }
                yield return [row];
            }
        }

        private static JsonObject Populate(JsonObject row, IsoArrValuationSummary summary)
        {
            row["presentValue"] = summary.NetPresentValue.ToExactString();
            row["eligibleHours"] = summary.EligibleHours;
            return row;
        }
    }
}
