using System.Collections.Immutable;
using OpenEtrm.MarketData.Power;

namespace OpenEtrm.MarketData.Trading;

public sealed record IntervalScopeReceipt(ValuationReceipt Inputs, DefinitionIdentity Instrument, Guid Side, SideSlot Slot,
    DeliveryCoverage Coverage, Risk.QuoteShock? Shock, string Model, string NumericalPolicy, ImmutableArray<SidePaymentFactor> Factors)
{
    public required string ScheduleGraphManifest { get; init; }
    public required string ScheduleScenario { get; init; }
    public required string? RetainedScheduleManifest { get; init; }
}

public sealed record IntervalSideValuation : SideValuation, IMeasuredSideValuation
{
    public ValueMeasureSet Measures { get; }
    public IntervalScopeReceipt Receipt { get; }
    public ImmutableArray<ScheduleRowValue> Rows => Measures.Rows;
    public override SideScheduleSnapshot InspectSchedule(string manifest, ExactDecimal scale, OpenEtrm.Shared.Numerics.SignedRatio coefficient, Func<DateOnly, DateTimeOffset> boundary) => SideScheduleSnapshot.FromRows(this, Rows, manifest, scale, coefficient, boundary);
    public SideScheduleSnapshot InspectMonth(string manifest, ExactDecimal scale, OpenEtrm.Shared.Numerics.SignedRatio coefficient, DateOnly month, Func<DateOnly, DateTimeOffset> boundary, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (month.Day != 1 || Context.IntervalEvaluator is not IntervalSideContext scope || !scope.Graph.Sides.TryGetValue(SideId, out var linked))
            throw new MarketDataException("side_schedule_inspection", "Select an explicit month of the retained interval valuation.");
        // Project detail from the already evaluated graph, without revaluing the trade or replacing its inputs.
        var rows = linked.MaterializeRows(scope.Values, [month], ct);
        IntervalValuationSession.RequireWork(0, rows.Length);
        return SideScheduleSnapshot.FromRows(this, rows, manifest, scale, coefficient, boundary);
    }
    public override string NumericalPolicy => "exact_interval_leg_pv_v1";
    internal IntervalSideValuation(IntervalSideSchedule schedule, SideValuationContext context, ValueMeasureSet measures, IntervalScopeReceipt receipt) : base(schedule, context, measures.ValueExcludingOverdue)
    { Measures = measures; Receipt = receipt; }
}
