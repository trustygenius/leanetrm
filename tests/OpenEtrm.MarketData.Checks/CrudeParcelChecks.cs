using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;
using OpenEtrm.MarketData.Physical;
using OpenEtrm.MarketData.Trading;

internal static class CrudeParcelChecks
{
    private static readonly ReferenceRevision RefRev = new(Guid.Parse("10000000-0000-0000-0000-000000000001"), Guid.Parse("20000000-0000-0000-0000-000000000001"));
    private static readonly Guid OwnerEntity = Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static ReferenceKey K(string code) => new(RefRev, code);
    private static readonly QuantitySpecification Bbl = new(K("crude_bbl_60f"), K("synthetic_crude"), K("standard_60f"), K("petroleum_barrel"), K("volume"));
    private static readonly CrudeDeliveryLocation LoadTerminal = new(K("export_terminal_a"), K("berth_1"));
    private static readonly CrudeDeliveryLocation DischargeTerminal = new(K("import_terminal_b"), K("jetty_2"));
    private static ExactDecimal D(string value) => ExactDecimal.Parse(value);
    private static Quantity Q(string value) => new(D(value), Bbl.Key);
    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void RequireThrowsCode(Action action, string expectedCode, string message)
    {
        try
        {
            action();
        }
        catch (MarketDataException ex) when (ex.Code == expectedCode)
        {
            return;
        }
        catch (MarketDataException ex)
        {
            throw new InvalidOperationException($"{message}: expected {expectedCode}, got {ex.Code} ({ex.Message})");
        }
        throw new InvalidOperationException($"{message}: expected {expectedCode}");
    }

    private static CrudeParcelIdentity MarineParcel(Guid? id = null, Guid? parentId = null, Guid? parentSplitId = null) =>
        new(id ?? Guid.NewGuid(), "CARGO-2026-001", parentId, parentSplitId, CrudeTransportMode.MarineVessel,
            OwnerEntity, 1, K("synthetic_crude"), K("synthetic_grade_a"), Bbl, LoadTerminal, DischargeTerminal);

    public static void Run()
    {
        var asOf = Utc("2026-06-20T00:00:00Z");

        // PM08: All 6 transport modes and forward stage progression; backward regression refused
        foreach (var mode in Enum.GetValues<CrudeTransportMode>())
        {
            var p = new CrudeParcelIdentity(Guid.NewGuid(), $"PARCEL-{mode}", null, null, mode,
                OwnerEntity, 1, K("synthetic_crude"), K("synthetic_grade_a"), Bbl, LoadTerminal, DischargeTerminal);
            var s1 = new CrudeParcelStageRevision(Guid.NewGuid(), 1, null, CrudeParcelStageKind.Planned,
                Utc("2026-06-01T00:00:00Z"), Utc("2026-06-03T00:00:00Z"), Q("50000"), "REF-1", null, Utc("2026-05-25T00:00:00Z"), "Initial plan");
            var s2 = new CrudeParcelStageRevision(Guid.NewGuid(), 2, s1.Id, CrudeParcelStageKind.Nominated,
                Utc("2026-06-01T00:00:00Z"), Utc("2026-06-03T00:00:00Z"), Q("50000"), "REF-1", D("0.5"), Utc("2026-05-28T00:00:00Z"), "Nominated");
            var g1 = new CrudeParcelGoverningSelection(Guid.NewGuid(), 1, null,
                CrudeGoverningBasisKind.PlannedSchedule, null, CrudeGoverningBasisKind.PlannedSchedule, null,
                Utc("2026-05-25T00:00:00Z"), "Default planned basis");
            var assessed = CrudeParcelLedger.Assess(p, [s1, s2], [], [], [g1], [], [], asOf);
            Require(assessed.CurrentStage.Stage == CrudeParcelStageKind.Nominated, $"PM08 mode {mode} stage");
            Require(assessed.SupplyGoverningQuantity == Q("50000"), $"PM08 mode {mode} qty");
        }

        // Backward regression Nominated -> Planned refused
        var badParcel = MarineParcel();
        var st1 = new CrudeParcelStageRevision(Guid.NewGuid(), 1, null, CrudeParcelStageKind.Nominated,
            Utc("2026-06-01T00:00:00Z"), Utc("2026-06-03T00:00:00Z"), Q("100000"), "VOY-1", null, Utc("2026-05-25T00:00:00Z"), "Nom");
        var st2Bad = new CrudeParcelStageRevision(Guid.NewGuid(), 2, st1.Id, CrudeParcelStageKind.Planned,
            Utc("2026-06-01T00:00:00Z"), Utc("2026-06-03T00:00:00Z"), Q("100000"), "VOY-1", null, Utc("2026-05-26T00:00:00Z"), "Regress");
        var gov0 = new CrudeParcelGoverningSelection(Guid.NewGuid(), 1, null,
            CrudeGoverningBasisKind.PlannedSchedule, null, CrudeGoverningBasisKind.PlannedSchedule, null,
            Utc("2026-05-25T00:00:00Z"), "Planned");
        RequireThrowsCode(() => CrudeParcelLedger.Assess(badParcel, [st1, st2Bad], [], [], [gov0], [], [], asOf),
            "crude_parcel_stage", "PM08 backward stage transition refused");

        // PM09 + PM10 + PM11 + PM14: Marine cargo with multi-role measurements, discrepancies, governing staleness, FOB/DES split bases, and DeliveryBehavior
        var parcel = MarineParcel();
        var stage1 = new CrudeParcelStageRevision(Guid.NewGuid(), 1, null, CrudeParcelStageKind.Planned,
            Utc("2026-06-01T00:00:00Z"), Utc("2026-06-04T00:00:00Z"), Q("100000"), "MT-SYNTH-01", D("0.25"), Utc("2026-05-25T00:00:00Z"), "Planned voyage");
        var stage2 = new CrudeParcelStageRevision(Guid.NewGuid(), 2, stage1.Id, CrudeParcelStageKind.Actualized,
            Utc("2026-06-01T00:00:00Z"), Utc("2026-06-04T00:00:00Z"), Q("100000"), "MT-SYNTH-01", D("0.25"), Utc("2026-06-12T00:00:00Z"), "Discharged");

        var loadShore = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.LoadShore, "BL-001", 1, null,
            Utc("2026-06-02T10:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("100000"), D("100250"))),
            Utc("2026-06-02T12:00:00Z"), "Independent inspector load shore certificate");
        var loadVessel = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.LoadVessel, "VES-LD-001", 1, null,
            Utc("2026-06-02T11:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("100180"), null, null, D("45"))),
            Utc("2026-06-02T12:30:00Z"), "Vessel ullage after loading");
        var dischVessel = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.DischargeVessel, "VES-DS-001", 1, null,
            Utc("2026-06-11T08:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("100050"), null, null, D("30"))),
            Utc("2026-06-11T09:00:00Z"), "Vessel ullage arrival discharge");
        var dischShore = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.DischargeShore, "OUT-001", 1, null,
            Utc("2026-06-11T16:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("99720"))),
            Utc("2026-06-11T18:00:00Z"), "Discharge terminal shore outturn");

        // PM10: Before governing selection changes, recording measurements does NOT auto-switch governing basis
        var govPlanned = new CrudeParcelGoverningSelection(Guid.NewGuid(), 1, null,
            CrudeGoverningBasisKind.PlannedSchedule, null, CrudeGoverningBasisKind.PlannedSchedule, null,
            Utc("2026-05-25T00:00:00Z"), "Planned basis");
        var stillPlanned = CrudeParcelLedger.Assess(parcel, [stage1, stage2], [],
            [loadShore, loadVessel, dischVessel, dischShore], [govPlanned], [], [], asOf);
        Require(stillPlanned.SupplyGoverningQuantity == Q("100000") && stillPlanned.DispositionGoverningQuantity == Q("100000"),
            "PM10 measurements do not silently switch governing basis");

        // PM09: Verify exact discrepancies and tolerance evaluation (tolerance = 0.25%)
        var loadVsShore = stillPlanned.Discrepancies.Single(x => x.Code == "load_ship_vs_shore");
        Require(loadVsShore.DeltaVolume == D("180"), $"PM09 load ship/shore delta got {loadVsShore.DeltaVolume}");
        Require(loadVsShore.DeltaPercent == D("0.18"), $"PM09 load ship/shore pct got {loadVsShore.DeltaPercent}");
        Require(loadVsShore.State == "within_limit", "PM09 0.18% <= 0.25% tolerance");

        var shoreTransit = stillPlanned.Discrepancies.Single(x => x.Code == "load_to_discharge_shore");
        Require(shoreTransit.DeltaVolume == D("-280"), $"PM09 transit shore delta got {shoreTransit.DeltaVolume}");
        Require(shoreTransit.DeltaPercent == D("-0.28"), $"PM09 transit shore pct got {shoreTransit.DeltaPercent}");
        Require(shoreTransit.State == "breached", "PM09 |-0.28%| > 0.25% tolerance");

        var voyageVessel = stillPlanned.Discrepancies.Single(x => x.Code == "voyage_vessel_loss_gain");
        Require(voyageVessel.DeltaVolume == D("-130"), $"PM09 voyage vessel delta got {voyageVessel.DeltaVolume}");

        var dischShipShore = stillPlanned.Discrepancies.Single(x => x.Code == "discharge_ship_vs_shore");
        Require(dischShipShore.DeltaVolume == D("-330"), $"PM09 discharge ship/shore delta got {dischShipShore.DeltaVolume}");
        Require(dischShipShore.State == "breached", "PM09 discharge ship/shore > 0.25%");

        // Without tolerance declared, nonzero discrepancies must be 'unassessed' (no silent default threshold)
        var noTolStage = stage1 with { DiscrepancyTolerancePercent = null };
        var noTolAssessed = CrudeParcelLedger.Assess(parcel, [noTolStage], [],
            [loadShore, dischShore], [govPlanned], [], [], asOf);
        var noTolTransit = noTolAssessed.Discrepancies.Single(x => x.Code == "load_to_discharge_shore");
        Require(noTolTransit.State == "unassessed" && noTolTransit.Basis == "observed_variance_no_tolerance_policy",
            "PM09 no silent tolerance default");

        // PM11: Explicit FOB supply governing (loadShore = 100,000) & DES disposition governing (dischShore = 99,720)
        var govCertified = new CrudeParcelGoverningSelection(Guid.NewGuid(), 2, govPlanned.Id,
            CrudeGoverningBasisKind.MeasurementTicket, loadShore.Id,
            CrudeGoverningBasisKind.MeasurementTicket, dischShore.Id,
            Utc("2026-06-12T00:00:00Z"), "Pin FOB B/L for supply and DES outturn for sales");

        var purchaseTradeId = Guid.NewGuid();
        var saleTrade1Id = Guid.NewGuid();
        var saleTrade2Id = Guid.NewGuid();
        ImmutableArray<CrudeParcelTradeSource> trades = [
            new(purchaseTradeId, 1, 1, OwnerEntity, 1, K("synthetic_crude"), K("synthetic_grade_a"), Bbl.Key, LoadTerminal, Q("100000"), Q("0"), Utc("2026-05-20T00:00:00Z")),
            new(saleTrade1Id, 1, -1, OwnerEntity, 1, K("synthetic_crude"), K("synthetic_grade_a"), Bbl.Key, DischargeTerminal, Q("40000"), Q("0"), Utc("2026-05-21T00:00:00Z")),
            new(saleTrade2Id, 1, -1, OwnerEntity, 1, K("synthetic_crude"), K("synthetic_grade_a"), Bbl.Key, DischargeTerminal, Q("50000"), Q("0"), Utc("2026-05-22T00:00:00Z"))
        ];
        var allocPlan = new CrudeParcelAllocationPlan(Guid.NewGuid(), 1, null, false, [
            new(CrudeAllocationRole.Supply, CrudeCustodySide.Origin, purchaseTradeId, 1, Q("100000")),
            new(CrudeAllocationRole.Sale, CrudeCustodySide.Destination, saleTrade1Id, 1, Q("40000")),
            new(CrudeAllocationRole.Sale, CrudeCustodySide.Destination, saleTrade2Id, 1, Q("35000")),
            new(CrudeAllocationRole.OwnedInventory, CrudeCustodySide.Destination, null, null, Q("24720"))
        ], Utc("2026-06-12T06:00:00Z"), "Full parcel commercial allocation");

        var allocated = CrudeParcelLedger.Assess(parcel, [stage1, stage2], [],
            [loadShore, loadVessel, dischVessel, dischShore], [govPlanned, govCertified], [allocPlan], trades, asOf);
        Require(allocated.SupplyGoverningQuantity == Q("100000"), "PM11 supply governing");
        Require(allocated.DispositionGoverningQuantity == Q("99720"), "PM11 disposition governing");
        Require(allocated.CommercialBasisVariance == D("-280"), $"PM11 commercial basis variance got {allocated.CommercialBasisVariance}");
        Require(allocated.SupplyAllocated == Q("100000") && allocated.SupplyUnallocated == Q("0"), "PM11 supply fully allocated");
        Require(allocated.SaleAllocated == Q("75000") && allocated.OwnedInventoryAllocated == Q("24720") && allocated.DispositionUnallocated == Q("0"),
            "PM11 disposition 40k+35k+24720 = 99720");
        Require(!allocated.SupplyGoverningStale && !allocated.DispositionGoverningStale, "PM11 governing selections current");

        // PM10 staleness: revising dischShore flags DispositionGoverningStale until explicitly re-pinned
        var dischShoreRev2 = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.DischargeShore, "OUT-001", 2, dischShore.Id,
            Utc("2026-06-11T16:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("99750"))),
            Utc("2026-06-13T00:00:00Z"), "Revised discharge shore outturn");
        var staleAssessed = CrudeParcelLedger.Assess(parcel, [stage1, stage2], [],
            [loadShore, loadVessel, dischVessel, dischShore, dischShoreRev2], [govPlanned, govCertified], [allocPlan], trades, asOf);
        Require(!staleAssessed.SupplyGoverningStale && staleAssessed.DispositionGoverningStale,
            "PM10 revised pinned ticket triggers stale governing flag instead of silent switch");
        Require(staleAssessed.DispositionGoverningQuantity == Q("99720"),
            "PM10 governing quantity remains pinned to exact selected ticket revision");

        // PM14: CrudeParcelDeliveryBehavior keeps lifting window as interval & custody tickets as discrete transfers
        var behavior = new CrudeParcelDeliveryBehavior();
        var delivery = behavior.Assess(new(parcel, [stage1, stage2], [],
            [loadShore, loadVessel, dischVessel, dischShore], [govPlanned, govCertified], [allocPlan], trades, asOf));
        Require(delivery.Profile == CrudeParcelDeliveryBehavior.Implementation, "PM14 profile");
        Require(delivery.Activities.Count(a => a.Geometry is DeliveryIntervalGeometry) == 1, "PM14 1 interval lifting window");
        Require(delivery.Activities.Count(a => a.Geometry is DeliveryTransferGeometry) == 4, "PM14 4 discrete custody transfers");
        Require(delivery.Constraints.Any(c => c.Code == "supply_conservation" && c.State == "within_limit"), "PM14 supply conservation constraint");
        Require(delivery.Constraints.Any(c => c.Code == "load_to_discharge_shore" && c.State == "breached"), "PM14 transit discrepancy constraint");

        // PM12: Parcel split deducts from parent net capacity and preserves conservation
        var split1 = new CrudeParcelSplitOut(Guid.NewGuid(), stage1.Id, Guid.NewGuid(), Q("40000"), Utc("2026-05-28T00:00:00Z"), "Carve 40k to daughter barge");
        var splitParent = CrudeParcelLedger.Assess(parcel, [stage1], [split1], [], [govPlanned], [], [], asOf);
        Require(splitParent.TotalSplitOut == Q("40000"), "PM12 total split out");
        Require(splitParent.NetSupplyCapacity == Q("60000") && splitParent.NetDispositionCapacity == Q("60000"), "PM12 parent net capacity 60k");

        var child = MarineParcel(split1.ChildParcelId, parcel.ParcelId, split1.Id);
        var childStage = stage1 with { Id = Guid.NewGuid(), PlannedQuantity = Q("40000"), EffectiveAt = split1.EffectiveAt };
        var childGrowth = childStage with { Id = Guid.NewGuid(), Revision = 2, PreviousId = childStage.Id, PlannedQuantity = Q("60000"), EffectiveAt = split1.EffectiveAt.AddDays(1) };
        var childGov = govPlanned with { Id = Guid.NewGuid(), EffectiveAt = split1.EffectiveAt };
        RequireThrowsCode(() => CrudeParcelLedger.Assess(child, [childStage, childGrowth], [], [], [childGov], [], [], asOf),
            "crude_parcel_conservation", "A child cannot enlarge the quantity carved from its parent");

        var childMeasured = loadShore with { Id = Guid.NewGuid(), TicketKey = "CHILD-MEASURED", Result = PetroleumMeasurement.EvaluateDirect(new(D("60000"))) };
        Require(CrudeParcelLedger.Assess(child, [childStage], [], [childMeasured], [childGov], [], [], asOf).NetSupplyCapacity == Q("40000"),
            "A measured overage remains evidence without increasing child entitlement");
        var enlargedBasis = childGov with { Id = Guid.NewGuid(), Revision = 2, PreviousId = childGov.Id,
            SupplyBasisKind = CrudeGoverningBasisKind.MeasurementTicket, SupplyMeasurementId = childMeasured.Id,
            EffectiveAt = childMeasured.EffectiveAt };
        RequireThrowsCode(() => CrudeParcelLedger.Assess(child, [childStage], [], [childMeasured], [childGov, enlargedBasis], [], [], asOf),
            "crude_parcel_conservation", "A governing ticket cannot enlarge the parent's carved entitlement");

        // Over-allocating parent beyond net capacity after split refused
        var overParentAlloc = new CrudeParcelAllocationPlan(Guid.NewGuid(), 1, null, false, [
            new(CrudeAllocationRole.Supply, CrudeCustodySide.Origin, purchaseTradeId, 1, Q("65000"))
        ], Utc("2026-05-29T00:00:00Z"), "Over net capacity");
        RequireThrowsCode(() => CrudeParcelLedger.Assess(parcel, [stage1], [split1], [], [govPlanned], [overParentAlloc], trades, asOf),
            "crude_parcel_conservation", "PM12 allocation exceeding parent net capacity after split refused");

        // PM13: Combined trade capacity across parcel + legacy/other parcel allocations enforced
        ImmutableArray<CrudeParcelTradeSource> tradesWithLegacy = [
            new(purchaseTradeId, 1, 1, OwnerEntity, 1, K("synthetic_crude"), K("synthetic_grade_a"), Bbl.Key, LoadTerminal, Q("100000"), Q("30000"), Utc("2026-05-20T00:00:00Z"))
        ];
        var exceedsCombined = new CrudeParcelAllocationPlan(Guid.NewGuid(), 1, null, false, [
            new(CrudeAllocationRole.Supply, CrudeCustodySide.Origin, purchaseTradeId, 1, Q("75000"))
        ], Utc("2026-06-12T06:00:00Z"), "75k + 30k legacy > 100k contract");
        RequireThrowsCode(() => CrudeParcelLedger.Assess(parcel, [stage1], [], [], [govPlanned], [exceedsCombined], tradesWithLegacy, asOf),
            "crude_parcel_trade_capacity", "PM13 combined legacy + parcel trade capacity refused");

        // Wrong custody side for trade location refused
        var wrongSideAlloc = new CrudeParcelAllocationPlan(Guid.NewGuid(), 1, null, false, [
            new(CrudeAllocationRole.Supply, CrudeCustodySide.Destination, purchaseTradeId, 1, Q("10000"))
        ], Utc("2026-06-12T06:00:00Z"), "Purchase at LoadTerminal cannot bind Destination");
        RequireThrowsCode(() => CrudeParcelLedger.Assess(parcel, [stage1], [], [], [govPlanned], [wrongSideAlloc], trades, asOf),
            "crude_parcel_trade_compatibility", "Wrong custody side location mismatch refused");

        // H6: Discrepancy tolerance check uses exact BigInteger ratio rather than 4-dp rounded percent
        var exactTolStage = stage1 with { DiscrepancyTolerancePercent = D("0.25") };
        var mBase100k = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.LoadShore, "EX-1", 1, null,
            Utc("2026-06-05T10:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("100000"))), Utc("2026-06-05T12:00:00Z"), "Exact base");
        var mCompBorder = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.LoadVessel, "EX-2", 1, null,
            Utc("2026-06-05T11:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("100250.04"))), Utc("2026-06-05T12:00:00Z"), "0.25004% exceeds 0.25%");
        var exactBreach = CrudeParcelLedger.Assess(parcel, [exactTolStage], [], [mBase100k, mCompBorder], [govPlanned], [], [], asOf);
        Require(exactBreach.Discrepancies.Single(d => d.Code == "load_ship_vs_shore").State == "breached",
            "H6 0.25004% must breach 0.25% tolerance despite 4-dp rounding to 0.2500");

        var zeroTolStage = stage1 with { DiscrepancyTolerancePercent = D("0") };
        var mBase1M = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.LoadShore, "ZT-1", 1, null,
            Utc("2026-06-05T10:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("1000000"))), Utc("2026-06-05T12:00:00Z"), "Zero tol base");
        var mCompZero = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.LoadVessel, "ZT-2", 1, null,
            Utc("2026-06-05T11:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("1000000.4"))), Utc("2026-06-05T12:00:00Z"), "0.4 bbl variance");
        var zeroBreach = CrudeParcelLedger.Assess(parcel, [zeroTolStage], [], [mBase1M, mCompZero], [govPlanned], [], [], asOf);
        Require(zeroBreach.Discrepancies.Single(d => d.Code == "load_ship_vs_shore").State == "breached",
            "H6 nonzero delta must breach 0% tolerance despite 4-dp rounding to 0.0000");

        // M1: Double release of an already-released allocation plan refused
        var rel1 = new CrudeParcelAllocationPlan(Guid.NewGuid(), 2, allocPlan.Id, true, [], Utc("2026-06-12T08:00:00Z"), "First release");
        var rel2 = new CrudeParcelAllocationPlan(Guid.NewGuid(), 3, rel1.Id, true, [], Utc("2026-06-12T09:00:00Z"), "Second release");
        RequireThrowsCode(() => CrudeParcelLedger.Assess(parcel, [stage1, stage2], [],
            [loadShore, loadVessel, dischVessel, dischShore], [govPlanned, govCertified], [allocPlan, rel1, rel2], trades, asOf),
            "crude_parcel_allocation", "M1 double release must be refused");

        // M3: Measurement observedAt > effectiveAt refused
        var futureObserved = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.LoadShore, "FUT-1", 1, null,
            Utc("2026-06-10T00:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("100000"))), Utc("2026-06-05T00:00:00Z"), "Observed after effective");
        RequireThrowsCode(() => CrudeParcelLedger.Assess(parcel, [stage1], [], [futureObserved], [govPlanned], [], [], asOf),
            "crude_parcel_measurement", "M3 observedAt > effectiveAt refused");

        // L3: Governing selection before pinned measurement effectiveAt refused; split before parent stage effectiveAt refused
        var earlyGov = new CrudeParcelGoverningSelection(Guid.NewGuid(), 2, govPlanned.Id,
            CrudeGoverningBasisKind.MeasurementTicket, loadShore.Id, CrudeGoverningBasisKind.PlannedSchedule, null,
            Utc("2026-06-01T00:00:00Z"), "Pinned before measurement effective time");
        RequireThrowsCode(() => CrudeParcelLedger.Assess(parcel, [stage1], [], [loadShore], [govPlanned, earlyGov], [], [], asOf),
            "crude_parcel_governing", "L3 governing effectiveAt before pinned measurement effectiveAt refused");

        var earlySplit = new CrudeParcelSplitOut(Guid.NewGuid(), stage1.Id, Guid.NewGuid(), Q("10000"),
            Utc("2026-05-24T00:00:00Z"), "Split before parent stage effectiveAt");
        RequireThrowsCode(() => CrudeParcelLedger.Assess(parcel, [stage1], [earlySplit], [], [govPlanned], [], [], asOf),
            "crude_parcel_split", "L3 split effectiveAt before parent stage effectiveAt refused");

        // L2: InTankGauge is surfaced as a stock measure (not silently mapped to Origin transfer) and discrepancy constraints use uniform % units
        var tankGauge = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.InTankGauge, "TK-101", 1, null,
            Utc("2026-06-06T00:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("50000"))), Utc("2026-06-06T02:00:00Z"), "Tank gauge stock snapshot");
        var deliveryWithTank = behavior.Assess(new(parcel, [stage1, stage2], [],
            [loadShore, loadVessel, dischVessel, dischShore, tankGauge], [govPlanned, govCertified], [allocPlan], trades, asOf));
        Require(deliveryWithTank.Activities.Count(a => a.Geometry is DeliveryTransferGeometry) == 4,
            "L2 InTankGauge must not be mislabeled as an Origin custody transfer activity");
        Require(deliveryWithTank.Measures.Any(m => m.Code == "in_tank_gauge_total" && m.Value == "50000"),
            "L2 InTankGauge exposed distinctly as stock measure");
        var transitConstraint = deliveryWithTank.Constraints.Single(c => c.Code == "load_to_discharge_shore");
        Require(transitConstraint.Observed == "-0.28%" && transitConstraint.Limit == "0.25%" && transitConstraint.Residual == "-0.03%",
            $"L2 discrepancy constraint must use uniform % units: obs={transitConstraint.Observed}, lim={transitConstraint.Limit}, res={transitConstraint.Residual}");

        // Exact rational residual never displays "0%" for a sub-4dp or sub-6dp tolerance breach
        var sub4Delivery = behavior.Assess(new(parcel, [exactTolStage], [], [mBase100k, mCompBorder], [govPlanned], [], [], asOf));
        var sub4Constraint = sub4Delivery.Constraints.Single(c => c.Code == "load_ship_vs_shore");
        Require(sub4Constraint.State == "breached" && sub4Constraint.Residual == "-0.00004%",
            $"Expected exact 6dp residual -0.00004% for sub-4dp breach, got {sub4Constraint.Residual}");

        var mBase100M = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.LoadShore, "SUB6-1", 1, null,
            Utc("2026-06-05T10:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("100000000"))), Utc("2026-06-05T12:00:00Z"), "Sub-6dp base");
        var mCompSub6 = new CrudeParcelMeasurement(Guid.NewGuid(), CrudeMeasurementRole.LoadVessel, "SUB6-2", 1, null,
            Utc("2026-06-05T11:00:00Z"), PetroleumMeasurement.EvaluateDirect(new(D("100000000.1"))), Utc("2026-06-05T12:00:00Z"), "Sub-6dp breach");
        var sub6Delivery = behavior.Assess(new(parcel, [zeroTolStage], [], [mBase100M, mCompSub6], [govPlanned], [], [], asOf));
        var sub6Constraint = sub6Delivery.Constraints.Single(c => c.Code == "load_ship_vs_shore");
        Require(sub6Constraint.State == "breached" && sub6Constraint.Residual == "<0%",
            $"Expected '<0%' residual for sub-6dp breach, got {sub6Constraint.Residual}");

        Console.WriteLine("PASS crude parcel and delivery behavior checks (PM08-PM14)");
    }
}
