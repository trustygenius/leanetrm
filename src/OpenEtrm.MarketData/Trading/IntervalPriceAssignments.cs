using OpenEtrm.MarketData.Power;

namespace OpenEtrm.MarketData.Trading;

// Where a Side delivers, and the assignments that price it there.
public static class IntervalPriceAssignments
{
    /// <summary>
    /// Whether a booked Side has a price assigned for all it delivers in the coverage, at each place it delivers to. A Side that
    /// delivers nothing needs none. Valuing a Side that does not refuses with <c>location_valuation_missing</c>.
    /// </summary>
    public static bool AssignsPrices(this IntervalReferenceData reference, Side side, DeliveryCoverage coverage)
    {
        if (side.RetainedPlan is not { } plan) throw RetainedSideSchedules.Error("Only a booked Side states where it delivers.");
        var intervals = plan.Months().SelectMany(m => m.Intervals).Where(i => i.Start < coverage.To && i.End > coverage.From);
        return plan.PriceReferences.Where(p => p.Curve is null).Select(reference.Location).Distinct().All(location =>
        {
            var prices = reference.Assignments.Where(a => a.Location == location && a.Attribute == Attribute(side) && a.Answers((side as PowerPhysicalSide)?.Market)).ToArray();
            return prices.Any(p => p.From <= coverage.From && p.To >= coverage.To) || intervals.All(i => prices.Any(p => p.From < i.End && p.To > i.Start));
        });
    }

    internal static ValuedAttribute Attribute(Side side) => side switch
    {
        CertificateDeliverySide => ValuedAttribute.Certificate,
        CapacityDeliverySide => ValuedAttribute.Capacity,
        _ => ValuedAttribute.Energy
    };

    internal static ReferenceKey Location(this IntervalReferenceData reference, RetainedNativePrice price)
    {
        if (price.Location is { } location) return location;
        var asset = price.Asset ?? (price.Source is { } source && reference.Sources.TryGetValue(source, out var selected) ? selected.Asset :
            throw PpaErrors.Error("ppa_quantity_source", "retained_price", "The retained physical price requires its exact source or asset."));
        return reference.Assets.TryGetValue(asset, out var definition) ? definition.Location :
            throw PpaErrors.Error("ppa_quantity_source", "retained_price", "The retained physical price requires its exact asset definition.");
    }
}
