using System.Collections.Immutable;
using OpenEtrm.MarketData.Crude;

namespace OpenEtrm.MarketData.Physical;

public sealed record CrudeParcelDeliveryInput(
    CrudeParcelIdentity Parcel,
    ImmutableArray<CrudeParcelStageRevision> Stages,
    ImmutableArray<CrudeParcelSplitOut> Splits,
    ImmutableArray<CrudeParcelMeasurement> Measurements,
    ImmutableArray<CrudeParcelGoverningSelection> GoverningSelections,
    ImmutableArray<CrudeParcelAllocationPlan> AllocationPlans,
    ImmutableArray<CrudeParcelTradeSource> TradeSources,
    DateTimeOffset AsOf);

// DeliveryBehavior adapter over CrudeParcelLedger keeping lifting windows as
// explicit DeliveryIntervalGeometry and custody tickets as discrete
// DeliveryTransferGeometry without creating a parallel quantity store or PV.
public sealed class CrudeParcelDeliveryBehavior : DeliveryBehavior<CrudeParcelDeliveryInput>
{
    public const string Implementation = CrudeParcelLedger.Implementation;
    public override string Profile => Implementation;

    private static readonly ImmutableArray<DeliveryCapability> Supported = [
        new("lifting_window", "Scheduled lifting/delivery interval window"),
        new("custody_transfers", "Discrete multi-role custody measurements (direct NSV or API MPMS 11.1)"),
        new("discrepancy_reconciliation", "Explicit ship/shore and load/discharge variance tracking"),
        new("parcel_allocation_conservation", "Many-to-many supply, sale, split and owned-inventory conservation")];

    protected override DeliveryAssessment AssessResolved(CrudeParcelDeliveryInput inputs)
    {
        if (inputs.Parcel is null || inputs.Stages.IsDefaultOrEmpty || inputs.Splits.IsDefault ||
            inputs.Measurements.IsDefault || inputs.GoverningSelections.IsDefaultOrEmpty ||
            inputs.AllocationPlans.IsDefault || inputs.TradeSources.IsDefault)
            throw Invalid();

        var assessed = CrudeParcelLedger.Assess(
            inputs.Parcel, inputs.Stages, inputs.Splits, inputs.Measurements,
            inputs.GoverningSelections, inputs.AllocationPlans, inputs.TradeSources, inputs.AsOf);

        var activities = ImmutableArray.CreateBuilder<DeliveryActivity>();
        activities.Add(new(
            assessed.CurrentStage.Id,
            CrudeParcelLedger.FormatStage(assessed.CurrentStage.Stage),
            $"Lifting window ({CrudeParcelLedger.FormatTransportMode(assessed.Parcel.TransportMode)})",
            new DeliveryIntervalGeometry(assessed.CurrentStage.LiftingFrom, assessed.CurrentStage.LiftingTo),
            assessed.Parcel.Origin.CustodyPoint,
            assessed.CurrentStage.PlannedQuantity.Amount.ToString()));

        foreach (var measurement in assessed.ActiveMeasurements
            .OrderBy(m => m.ObservedAt).ThenBy(m => m.Role).ThenBy(m => m.TicketKey, StringComparer.Ordinal))
        {
            if (measurement.Role == CrudeMeasurementRole.InTankGauge)
                continue;
            var location = measurement.Role is CrudeMeasurementRole.DischargeShore or CrudeMeasurementRole.DischargeVessel
                ? assessed.Parcel.Destination.CustodyPoint
                : assessed.Parcel.Origin.CustodyPoint;
            activities.Add(new(
                measurement.Id,
                CrudeParcelLedger.FormatMeasurementRole(measurement.Role),
                $"{measurement.TicketKey} (rev {measurement.Revision}, {measurement.Result.Method})",
                new DeliveryTransferGeometry(measurement.ObservedAt),
                location,
                measurement.Result.NetStandardVolume.ToString()));
        }

        var measures = ImmutableArray.CreateBuilder<DeliveryMeasure>();
        measures.Add(new("planned_quantity", "Planned stage quantity", assessed.CurrentStage.PlannedQuantity.Amount.ToString()));
        measures.Add(new("supply_governing", "Supply governing quantity", assessed.SupplyGoverningQuantity.Amount.ToString()));
        measures.Add(new("disposition_governing", "Disposition governing quantity", assessed.DispositionGoverningQuantity.Amount.ToString()));
        measures.Add(new("split_out", "Split-out child parcel volume", assessed.TotalSplitOut.Amount.ToString()));
        measures.Add(new("net_supply_capacity", "Net supply capacity", assessed.NetSupplyCapacity.Amount.ToString()));
        measures.Add(new("net_disposition_capacity", "Net disposition capacity", assessed.NetDispositionCapacity.Amount.ToString()));
        measures.Add(new("supply_allocated", "Supply allocated to purchases", assessed.SupplyAllocated.Amount.ToString()));
        measures.Add(new("supply_unallocated", "Supply unallocated", assessed.SupplyUnallocated.Amount.ToString()));
        measures.Add(new("sale_allocated", "Disposition allocated to sales", assessed.SaleAllocated.Amount.ToString()));
        measures.Add(new("owned_inventory", "Disposition held in owned inventory", assessed.OwnedInventoryAllocated.Amount.ToString()));
        measures.Add(new("disposition_unallocated", "Disposition unallocated", assessed.DispositionUnallocated.Amount.ToString()));
        measures.Add(new("commercial_basis_variance", "Disposition vs supply governing variance", assessed.CommercialBasisVariance.ToString()));
        if (assessed.ActiveRoleTotals.TryGetValue(CrudeMeasurementRole.InTankGauge, out var tankTotal))
            measures.Add(new("in_tank_gauge_total", "In-tank gauge stock volume", tankTotal.Amount.ToString()));

        var constraints = ImmutableArray.CreateBuilder<DeliveryConstraint>();
        constraints.Add(new("supply_conservation", "Supply allocation conservation",
            assessed.SupplyUnallocated.Amount.CompareTo(default) >= 0 ? "within_limit" : "breached",
            assessed.CurrentAllocationPlan?.Id, null,
            assessed.SupplyAllocated.Amount.ToString(), assessed.NetSupplyCapacity.Amount.ToString(),
            assessed.SupplyUnallocated.Amount.ToString(), "net_standard_volume"));
        constraints.Add(new("disposition_conservation", "Disposition allocation conservation",
            assessed.DispositionUnallocated.Amount.CompareTo(default) >= 0 ? "within_limit" : "breached",
            assessed.CurrentAllocationPlan?.Id, null,
            (assessed.SaleAllocated.Amount + assessed.OwnedInventoryAllocated.Amount).ToString(),
            assessed.NetDispositionCapacity.Amount.ToString(),
            assessed.DispositionUnallocated.Amount.ToString(), "net_standard_volume"));
        constraints.Add(new("governing_supply_currency", "Supply governing ticket currency",
            assessed.SupplyGoverningStale ? "breached" : "within_limit",
            assessed.CurrentGoverning.SupplyMeasurementId, null,
            assessed.SupplyGoverningQuantity.Amount.ToString(), null, null,
            assessed.SupplyGoverningStale ? "superseded_measurement_ticket" : "current_governing_basis"));
        constraints.Add(new("governing_disposition_currency", "Disposition governing ticket currency",
            assessed.DispositionGoverningStale ? "breached" : "within_limit",
            assessed.CurrentGoverning.DispositionMeasurementId, null,
            assessed.DispositionGoverningQuantity.Amount.ToString(), null, null,
            assessed.DispositionGoverningStale ? "superseded_measurement_ticket" : "current_governing_basis"));

        foreach (var d in assessed.Discrepancies)
        {
            if (d.DeltaVolume is { } dv)
                measures.Add(new($"discrepancy_volume_{d.Code}", $"{d.Label} volume delta", dv.ToString()));
            string? residual = null;
            if (d.BaselineQuantity is { } baseQty && d.DeltaVolume is { } deltaVol &&
                assessed.CurrentStage.DiscrepancyTolerancePercent is { } tolPct)
            {
                // Exact rational residual: tolPct - |deltaVol| * 100 / baseQty
                var num = tolPct.ScaledValue * baseQty.Amount.ScaledValue
                    - System.Numerics.BigInteger.Abs(deltaVol.ScaledValue) * new System.Numerics.BigInteger(100) * ExactDecimal.WorkingScale;
                var den = baseQty.Amount.ScaledValue * ExactDecimal.WorkingScale;
                var res4 = PetroleumMeasurement.RoundScaledQuotient(num, den, 4);
                if (d.State == "breached" && res4.CompareTo(default) == 0)
                {
                    var res6 = PetroleumMeasurement.RoundScaledQuotient(num, den, 6);
                    residual = res6.CompareTo(default) < 0 ? $"{res6}%" : "<0%";
                }
                else
                {
                    residual = $"{res4}%";
                }
            }
            constraints.Add(new(d.Code, d.Label, d.State, null, null,
                d.DeltaPercent is { } pct ? $"{pct}%" : null,
                assessed.CurrentStage.DiscrepancyTolerancePercent is { } tol ? $"{tol}%" : null,
                residual,
                d.Basis));
        }

        return new(Profile, assessed.Parcel.Quantity.Key, activities.ToImmutable(), measures.ToImmutable(), constraints.ToImmutable(), Supported);
    }
}
