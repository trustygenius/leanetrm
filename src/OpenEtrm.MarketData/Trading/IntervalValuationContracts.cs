using System.Collections.Immutable;
using OpenEtrm.MarketData.Power;

namespace OpenEtrm.MarketData.Trading;

public sealed record IntervalReferenceData(DefinitionRevision Definitions, ReferenceRevision Reference,
    ImmutableDictionary<ReferenceKey, PowerClock> Clocks, ImmutableDictionary<ReferenceKey, QuantitySpecification> Quantities,
    ImmutableDictionary<AssetKey, GenerationAsset> Assets, ImmutableDictionary<VolumeSourceKey, VolumeSourceDefinition> Sources,
    ImmutableArray<LocationAssignment> Assignments);

public enum IntervalKnowledgePolicy { ResolvedCutoff = 1, ValuationInstant }

public sealed record IntervalReadData(ImmutableDictionary<Guid, QuantitySeries> Series, ImmutableDictionary<CurveKey, PreparedCurve> Curves);

public interface IIntervalValuationSession
{
    int UniqueSideCalculations { get; }
    long RowEvaluations { get; }
    long GraphEvaluatedNodes { get; }
    long GraphReusedReads { get; }
    int ResolvedPrices { get; }
    int ReusedPriceMonths { get; }
    int CalibratedPriceBlocks { get; }
    int ReusedPriceBlocks { get; }
}

public interface IIntervalValuationInputs
{
    int VolumeComputations { get; }
    internal CurveBuild BaseMarket { get; }
    IIntervalValuationSession CreateSession(CurveBuild scenario, IIntervalValuationSession? basis = null);
}

internal interface IMeasuredSideValuation
{
    ValueMeasureSet Measures { get; }
}

internal interface IIntervalSideEvaluator
{
    SideValuation Evaluate(Side side, SideValuationContext context);
}

public abstract record PpaSchedule : SideSchedule
{
    protected PpaSchedule(Guid id, ReferenceKey currency, Quantity unit) : base(id, currency, unit, "interval_side_schedule_v1") { }
    public override ImmutableArray<CurveRequest> Dependencies => throw PpaErrors.Error("ppa_context", "dependencies", "Dependencies require prepared delivery coverage.");
}

public sealed record IntervalSideSchedule : PpaSchedule
{
    public Side Side { get; }
    public ImmutableArray<IntervalScheduleMonth> Months { get; }
    public override IReadOnlyList<ScheduleRow> Rows { get; }
    public override SideValuation Evaluate(SideValuationContext context) =>
        context.IntervalEvaluator is { } evaluator
            ? evaluator.Evaluate(Side, context)
            : throw PpaErrors.Error("ppa_context", "side", "Use this instrument's prepared interval scope.");
    internal IntervalSideSchedule(Side side) : base(side.Id, side.Terms.Currency, side.Terms.UnitQuantity)
    {
        if (side.Terms.Schedule is null || side.Terms.Schedule.Delivery != side.Terms.Delivery)
            throw PpaErrors.Error("side_schedule_parameters", "schedule", "The side must retain its exact whole-term schedule parameters.");
        Side = side;
        Months = side.RetainedPlan is { } retained ? retained.Months() : side.Terms.Schedule.Generate(side.Id, side.Terms.Currency, side.Terms.DateRule);
        Rows = new IntervalRows(side, Months, side.IntervalSchedulePrice);
    }
    private sealed class IntervalRows(Side side, ImmutableArray<IntervalScheduleMonth> months, IntervalSchedulePrice price) : IReadOnlyList<ScheduleRow>
    {
        private readonly ImmutableArray<IntervalRowBlock> blocks = [.. months.Select(month => new IntervalRowBlock(RetainedSideSchedules.Terms(side), month, price, side.RetainedPlan))];
        public int Count { get; } = months.Sum(m => m.Intervals.Length);
        public ScheduleRow this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                var low = 0; var high = months.Length - 1;
                while (low < high) { var middle = low + (high - low + 1) / 2; if (months[middle].FirstRowOrdinal <= index) low = middle; else high = middle - 1; }
                return new(blocks[low], index - months[low].FirstRowOrdinal);
            }
        }
        public IEnumerator<ScheduleRow> GetEnumerator()
        {
            foreach (var block in blocks)
                for (var n = 0; n < block.Month.Intervals.Length; n++) yield return new(block, n);
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

public sealed partial class SideValuationContext
{
    internal IIntervalSideEvaluator? IntervalEvaluator { get; init; }
}
