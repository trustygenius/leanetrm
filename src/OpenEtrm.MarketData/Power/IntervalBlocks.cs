using System.Collections.Immutable;

namespace OpenEtrm.MarketData.Power;

public enum BlockMembership { All = 1, Peak, OffPeak, DailyPeak, DailyOffPeak }

// A published TOU product version's peak window: hours beginning [StartHour, EndHour),
// Monday–Friday or Monday–Saturday; holidays are off-peak.
public sealed record TouPeak(int StartHour,int EndHour,bool Saturday);

// The clock, interval length and holidays a curve's blocks are compiled on.
public sealed record DeliveryGrid(PowerClock Clock,int IntervalMinutes,ImmutableArray<DateOnly> Holidays);

// A block curve: each date-only constituent's delivery period crossed with one TOU membership.
// An all-hours block has no TOU peak window. A daily block delivers the window's hours on every
// calendar day, holidays and weekends included; its off-peak is that day's complement.
public sealed record IntervalBlockDefinition(CurveKey Curve,BlockMembership Membership,TouPeak? Peak,ImmutableArray<MarketContract> Contracts);

// A daily mark may refine one monthly product. Keep both identities so that
// projecting a narrow window still uses the complete monthly constraint.
internal sealed record MonthlyProduct(CurveRequest Request,ImmutableArray<PowerInterval> Cells);
internal sealed record MonthlyPartition(FlatBlockProjection Output,ImmutableArray<MonthlyProduct> Products,
    ImmutableDictionary<DateTimeOffset,CurveRequest> Daily);

public static class IntervalBlocks
{
    public static TimeOfUse Mask(BlockMembership membership,int minutes,TouPeak? peak)=>membership switch
    {
        BlockMembership.All=>TimeOfUse.All(minutes),
        BlockMembership.Peak when peak is not null=>TimeOfUse.WeekdayBlock(minutes,peak.StartHour,peak.EndHour,peak.Saturday),
        BlockMembership.OffPeak when peak is not null=>TimeOfUse.WeekdayBlock(minutes,peak.StartHour,peak.EndHour,peak.Saturday).Complement(),
        BlockMembership.DailyPeak when peak is not null=>TimeOfUse.DailyBlock(minutes,peak.StartHour,peak.EndHour),
        BlockMembership.DailyOffPeak when peak is not null=>TimeOfUse.DailyBlock(minutes,peak.StartHour,peak.EndHour).Complement(),
        _=>throw new MarketDataException("interval_block","A peak, off-peak or daily block needs its TOU peak window.")
    };

    // Select complete source periods only. Missing coverage is a partition error;
    // a contract crossing either boundary cannot be prorated or silently dropped.
    public static IntervalBlockDefinition Section(IntervalBlockDefinition block,DateOnly from,DateOnly to,bool daily)
    {
        var selected=block.Contracts.Where(c=>c.DeliveryFrom<to&&from<c.DeliveryTo).ToImmutableArray();
        if(selected.Any(c=>c.DeliveryFrom<from||c.DeliveryTo>to||
            (daily?c.DeliveryTo!=c.DeliveryFrom.AddDays(1):c.DeliveryFrom.Day!=1||c.DeliveryTo!=c.DeliveryFrom.AddMonths(1))))
            throw new MarketDataException("power_forward_period","The selected section requires complete daily or whole monthly source contracts.");
        var next=from;
        foreach(var contract in selected.OrderBy(c=>c.DeliveryFrom))
        {
            if(contract.DeliveryFrom!=next)throw new MarketDataException("power_forward_period","A product section must cover its complete range without gaps or overlaps.");
            next=contract.DeliveryTo;
        }
        if(next!=to)throw new MarketDataException("power_forward_period","A product section must cover its complete range without gaps or overlaps.");
        return block with{Contracts=selected};
    }

    // Validate the retained native tenors even on metadata reads without calendar days.
    // Daily quotes refine the same product. PartitionMonth checks exact TOU cells at valuation.
    public static IntervalBlockDefinition WholeMonthSection(IntervalBlockDefinition block,DateOnly from,DateOnly to)
    {
        var selected=block.Contracts.Where(c=>c.DeliveryFrom<to&&from<c.DeliveryTo).ToImmutableArray();
        var daily=selected.Where(c=>c.DeliveryTo==c.DeliveryFrom.AddDays(1)).ToArray();
        if(daily.DistinctBy(c=>c.DeliveryFrom).Count()!=daily.Length)
            throw new MarketDataException("power_forward_period","Only one daily quote may refine a product on each date.");
        _=Section(block with{Contracts=[..selected.Where(c=>c.DeliveryTo!=c.DeliveryFrom.AddDays(1))]},from,to,false);
        return block with{Contracts=selected};
    }

    internal static MonthlyPartition PartitionMonth(DeliveryGrid grid,ImmutableArray<IntervalBlockDefinition> blocks,
        DateOnly month,ImmutableArray<PowerInterval> requested)
    {
        if(blocks.IsDefaultOrEmpty||blocks.Any(b=>b.Contracts.IsDefaultOrEmpty))
            throw new MarketDataException("interval_block_partition","Supply monthly products and their optional daily marks.");
        var anchors=ImmutableArray.CreateBuilder<(CurveRequest Request,MarketContract Contract)>();
        var indexes=new Dictionary<CurveRequest,int>();
        var products=ImmutableArray.CreateBuilder<MonthlyProduct>();
        var parents=new Dictionary<DateTimeOffset,CurveRequest>();
        var daily=ImmutableDictionary.CreateBuilder<DateTimeOffset,CurveRequest>();
        var end=month.AddMonths(1);
        foreach(var block in blocks)
            foreach(var contract in block.Contracts.Where(c=>c.DeliveryFrom<end&&c.DeliveryTo>month))
            {
                if((block.Membership==BlockMembership.All)==(block.Peak is not null))
                    throw new MarketDataException("interval_block","Every block except an all-hours block is bound to a TOU peak window.");
                if(contract.Kind is not (ContractKind.Future or ContractKind.Forward)||contract.Interval is not null)
                    throw new MarketDataException("interval_flat_source","Whole-month pricing requires date-only futures or forwards.");
                var isDay=contract.DeliveryTo==contract.DeliveryFrom.AddDays(1);
                if(!isDay&&(contract.DeliveryFrom!=month||contract.DeliveryTo!=end))
                    throw new MarketDataException("interval_flat_policy","A whole-month quote cannot be combined with a partial-month quote.");
                var request=new CurveRequest(block.Curve,contract.Key);
                var cells=Compile(grid,block,contract);
                if(cells.IsEmpty||!indexes.TryAdd(request,anchors.Count))throw Ambiguous();
                anchors.Add((request,contract));
                if(!isDay)products.Add(new(request,cells));
                foreach(var cell in cells)
                    if(!(isDay?daily.TryAdd(cell.Start,request):parents.TryAdd(cell.Start,request)))throw Ambiguous();
            }
        // Test containment by exact delivery cells, independent of declaration
        // order, holidays, repeated hours and the names of the two products.
        foreach(var day in daily.GroupBy(p=>p.Value))
            if(day.Any(p=>!parents.ContainsKey(p.Key))||day.Select(p=>parents[p.Key]).Distinct().Count()!=1)
                throw Ambiguous();
        var owners=ImmutableArray.CreateBuilder<int>(requested.Length);
        foreach(var cell in requested)
        {
            if(!parents.TryGetValue(cell.Start,out var parent))throw Ambiguous();
            owners.Add(indexes[daily.TryGetValue(cell.Start,out var quote)?quote:parent]);
        }
        return new(new(requested,anchors.ToImmutable(),owners.MoveToImmutable()),products.ToImmutable(),daily.ToImmutable());

        static MarketDataException Ambiguous()=>new("interval_block_partition",
            "Each requested interval needs one monthly product. Daily marks must be disjoint and each must fit one product.");
    }

    // The intervals of one block constituent on the grid, in delivery order.
    public static ImmutableArray<PowerInterval> Compile(DeliveryGrid grid,IntervalBlockDefinition block,MarketContract contract)
    {
        if(contract.Interval is not null)
            throw new MarketDataException("interval_block","A block constituent is a date-only delivery period.");
        return [..PowerHours.Compile(contract.DeliveryFrom,contract.DeliveryTo,grid.Clock,Mask(block.Membership,grid.IntervalMinutes,block.Peak),
            [..grid.Holidays.Where(d=>d>=contract.DeliveryFrom && d<contract.DeliveryTo)],grid.IntervalMinutes)];
    }
}
