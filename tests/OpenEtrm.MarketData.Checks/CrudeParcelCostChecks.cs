using System.Collections.Immutable;
using System.Numerics;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;
using OpenEtrm.MarketData.Trading;

internal static class CrudeParcelCostChecks
{
    private static readonly ReferenceRevision RefRev = new(
        Guid.Parse("10000000-0000-0000-0000-000000000001"),
        Guid.Parse("20000000-0000-0000-0000-000000000001"));

    private static ReferenceKey K(string code) => new(RefRev, code);
    private static readonly ReferenceKey Usd = K("USD");
    private static readonly ReferenceKey Eur = K("EUR");
    private static readonly ReferenceKey BblKey = K("crude_bbl_60f");
    private static readonly QuantitySpecification Bbl = new(
        BblKey, K("synthetic_crude"), K("standard_60f"), K("petroleum_barrel"), K("volume"));
    private static readonly CrudeCashRounding UsdRounding = new(
        CrudeReceiptCash.RoundingImplementation, 2, CashTieRule.ToEven);

    private static ExactDecimal D(string value) => ExactDecimal.Parse(value);
    private static Money M(string value, ReferenceKey? currency = null) => new(D(value), currency ?? Usd);
    private static Quantity Q(string value) => new(D(value), BblKey);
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

    // Independent test-side exact rational cumulative ties-to-even allocator.
    private static BigInteger IndependentRoundHalfEven(BigInteger numerator, BigInteger denominator)
    {
        var q = BigInteger.DivRem(BigInteger.Abs(numerator), denominator, out var rem);
        var twice = rem * 2;
        if (twice > denominator || (twice == denominator && !q.IsEven)) q++;
        return numerator.Sign < 0 ? -q : q;
    }

    private static (BigInteger[] Dispatches, BigInteger Remaining) IndependentAllocateMinorUnits(
        BigInteger totalMinorUnits, BigInteger parcelScaledQty, BigInteger[] dispatchScaledQtys)
    {
        var result = new BigInteger[dispatchScaledQtys.Length];
        BigInteger cumQty = 0;
        BigInteger prevCumCost = 0;
        for (var i = 0; i < dispatchScaledQtys.Length; i++)
        {
            cumQty += dispatchScaledQtys[i];
            var nextCumCost = IndependentRoundHalfEven(totalMinorUnits * cumQty, parcelScaledQty);
            result[i] = nextCumCost - prevCumCost;
            prevCumCost = nextCumCost;
        }
        return (result, totalMinorUnits - prevCumCost);
    }

    private static CrudeParcelCostPolicy SyntheticPolicy() => new(
        Guid.Parse("60000000-0000-0000-0000-000000000001"),
        1,
        CrudeParcelCostLedger.SyntheticProfileCode,
        Usd,
        UsdRounding,
        Bbl,
        CrudeParcelCostLedger.DefaultMaxLifetimeClaims,
        CrudeParcelCostLedger.DefaultMaxAcceptedFreightRevisions);

    private static CrudeParcelCostScope SyntheticScope(Guid? parcelId = null, string quantity = "100000") => new(
        parcelId ?? Guid.Parse("70000000-0000-0000-0000-000000000001"),
        Guid.Parse("71000000-0000-0000-0000-000000000001"),
        Guid.Parse("72000000-0000-0000-0000-000000000001"),
        Guid.Parse("73000000-0000-0000-0000-000000000001"),
        1,
        Guid.Parse("74000000-0000-0000-0000-000000000001"),
        Guid.Parse("75000000-0000-0000-0000-000000000001"),
        1,
        Guid.Parse("76000000-0000-0000-0000-000000000001"),
        1,
        Guid.Parse("77000000-0000-0000-0000-000000000001"),
        Q(quantity));

    private static CrudeParcelAcquisitionEvidence RawSqlInvoice(
        CrudeParcelCostScope scope,
        Guid? invoiceId = null,
        string price = "70",
        string rawAmount = "7000000",
        int slot = 1,
        int purchaseDir = 1,
        int considerationDir = -1,
        int invoiceDir = -1,
        string quoteMultiplier = "1",
        bool active = true,
        string? quantity = null,
        ReferenceKey? currency = null,
        string nonOverlap = "Goods-only fixed consideration; inbound freight separately borne by buyer") =>
        CrudeParcelCostLedger.AdmitRawSqlAcquisitionInvoice(
            SyntheticPolicy(),
            scope,
            new CrudeRawSqlAcquisitionInvoice(
                invoiceId ?? Guid.Parse("80000000-0000-0000-0000-000000000001"),
                scope.ReceiptId,
                scope.PurchaseTradeId,
                scope.PurchaseTradeRevision,
                scope.PurchaseInstrumentId,
                slot,
                purchaseDir,
                considerationDir,
                invoiceDir,
                D(price),
                D(quoteMultiplier),
                quantity is null ? scope.Quantity : Q(quantity),
                D(rawAmount),
                currency ?? Usd,
                UsdRounding,
                active,
                Utc("2026-01-03T12:00:00Z"),
                nonOverlap));

    private static CrudeParcelFreightClaim FreightClaim(
        Guid claimId,
        Guid revisionId,
        int revision,
        Guid? previousRevisionId,
        string amount,
        CrudeParcelFreightStatus status,
        string effectiveAt,
        string? docId = null,
        string? lineKey = null,
        Guid? supplierId = null,
        int supplierRevision = 1,
        string claimKey = "INBOUND-FREIGHT-01",
        CrudeParcelChargeCategory category = CrudeParcelChargeCategory.InboundFreight,
        bool isIncurred = true,
        string nonOverlap = "Separately contracted inbound vessel freight borne by owner; excluded from goods invoice",
        ReferenceKey? currency = null) =>
        new(
            claimId,
            claimKey,
            supplierId ?? Guid.Parse("90000000-0000-0000-0000-000000000001"),
            supplierRevision,
            category,
            "Port A to Terminal B inbound voyage service",
            nonOverlap,
            isIncurred,
            status,
            revisionId,
            revision,
            previousRevisionId,
            docId,
            lineKey,
            M(amount, currency),
            Utc(effectiveAt),
            status == CrudeParcelFreightStatus.Estimated ? "Carrier pro-forma incurred voyage statement" : "Final carrier freight invoice");

    public static void Run()
    {
        var policy = SyntheticPolicy();
        var scope = SyntheticScope();
        var saleA = Guid.Parse("a1000000-0000-0000-0000-000000000001");
        var saleB = Guid.Parse("a2000000-0000-0000-0000-000000000002");
        var resA = Guid.Parse("b1000000-0000-0000-0000-000000000001");
        var resB = Guid.Parse("b2000000-0000-0000-0000-000000000002");
        var dispA = Guid.Parse("c1000000-0000-0000-0000-000000000001");
        var dispB = Guid.Parse("c2000000-0000-0000-0000-000000000002");
        var dispC = Guid.Parse("c3000000-0000-0000-0000-000000000003");
        var claim1 = Guid.Parse("d1000000-0000-0000-0000-000000000001");
        var rev1 = Guid.Parse("e1000000-0000-0000-0000-000000000001");
        var rev2 = Guid.Parse("e2000000-0000-0000-0000-000000000002");
        var rev3 = Guid.Parse("e3000000-0000-0000-0000-000000000003");

        // CP20: Native SQL magnitude/direction and already-signed managed cash yield identical +7,000,000 cost
        var acqSql = RawSqlInvoice(scope);
        Require(acqSql.SignedCash == M("-7000000"), "CP20 SQL signed cash");
        Require(acqSql.AdmittedCost == M("7000000"), "CP20 SQL admitted cost");
        var priceUnit = new PriceUnit(Usd, BblKey, D("1"));
        var managedAlloc = CrudeReceiptCash.AllocateInvoice(
            new UnitPrice(D("70"), priceUnit), D("-1"), new Quantity(default, BblKey), scope.Quantity, UsdRounding);
        Require(managedAlloc.Amount == M("-7000000"), "CP20 managed signed allocation");
        var acqManaged = CrudeParcelCostLedger.AdmitManagedSignedAcquisitionInvoice(
            policy, scope,
            new CrudeSignedManagedAcquisitionInvoice(
                acqSql.SourceId, scope.ReceiptId, scope.PurchaseTradeId, scope.PurchaseTradeRevision, scope.PurchaseInstrumentId,
                1, 1, -1, D("70"), D("1"), scope.Quantity, managedAlloc.Amount, UsdRounding, true,
                Utc("2026-01-03T12:00:00Z"), "Goods-only fixed consideration; inbound freight separately borne"));
        Require(acqManaged.AdmittedCost == acqSql.AdmittedCost, "CP20 managed and SQL costs match without double-signing");
        Require(acqManaged.SignedCash == M("-7000000"), "CP20 managed signed cash preserved");

        // CP20: Valid positive-price rounded zero is known zero cost; zero price refuses
        var tinyScope = SyntheticScope(quantity: "0.001");
        var roundedZeroAcq = RawSqlInvoice(tinyScope, price: "0.01", rawAmount: "0", quantity: "0.001");
        Require(roundedZeroAcq.AdmittedCost == M("0"), "CP20 valid positive-price rounded zero is known zero");
        RequireThrowsCode(() => RawSqlInvoice(tinyScope, price: "0", rawAmount: "0", quantity: "0.001"),
            "crude_parcel_cost_acquisition", "CP20 zero fixed price refused");
        RequireThrowsCode(() => RawSqlInvoice(scope, slot: 2),
            "crude_parcel_cost_acquisition", "CP20 handling-fee slot 2 refused");
        RequireThrowsCode(() => RawSqlInvoice(scope, purchaseDir: -1, considerationDir: 1, invoiceDir: 1),
            "crude_parcel_cost_acquisition", "CP20 sale direction refused");
        RequireThrowsCode(() => RawSqlInvoice(scope, rawAmount: "-7000000"),
            "crude_parcel_cost_acquisition", "CP20 negative raw SQL magnitude refused");
        RequireThrowsCode(() => RawSqlInvoice(scope, quoteMultiplier: "100"),
            "crude_parcel_cost_acquisition", "CP20 non-unit quote multiplier refused");
        RequireThrowsCode(() => RawSqlInvoice(scope, rawAmount: "6999999"),
            "crude_parcel_cost_acquisition", "CP20 fabricated invoice amount refused");
        RequireThrowsCode(() => RawSqlInvoice(scope, active: false),
            "crude_parcel_cost_acquisition", "CP20 voided invoice refused");
        RequireThrowsCode(() => RawSqlInvoice(scope, quantity: "50000", rawAmount: "3500000"),
            "crude_parcel_cost_acquisition", "CP20 partial receipt coverage refused");
        RequireThrowsCode(() => RawSqlInvoice(scope, currency: Eur),
            "currency_mismatch", "CP20 wrong currency refused");

        // CP21: Pre-invoice receipt evidence -> confirming invoice replaces without adding
        var preInv = CrudeParcelCostLedger.AdmitPreInvoiceReceiptAcquisition(
            policy, scope,
            new CrudePreInvoiceReceiptEvidence(
                scope.ReceiptId, scope.PurchaseTradeId, scope.PurchaseTradeRevision, scope.PurchaseInstrumentId,
                1, -1, D("70"), D("1"), scope.Quantity, Usd, UsdRounding,
                Utc("2026-01-02T12:00:00Z"), "Accepted full fixed-price receipt; goods-only, freight separate"));
        Require(preInv.AdmittedCost == M("7000000"), "CP21 pre-invoice cost 7m");
        Require(preInv.EvidenceKind == CrudeAcquisitionEvidenceKind.AcceptedReceiptTerms, "CP21 pre-invoice kind");
        var confirmed = CrudeParcelCostLedger.ConfirmAcquisitionInvoice(policy, scope, preInv, acqSql);
        Require(confirmed.AdmittedCost == M("7000000"), "CP21 confirmed invoice stays 7m (no 14m double add)");
        Require(confirmed.EvidenceKind == CrudeAcquisitionEvidenceKind.NativeInvoice, "CP21 confirmed kind");
        var mismatchInvoice = RawSqlInvoice(SyntheticScope(quantity: "100000"), price: "71", rawAmount: "7100000");
        RequireThrowsCode(() => CrudeParcelCostLedger.ConfirmAcquisitionInvoice(policy, scope, preInv, mismatchInvoice),
            "crude_parcel_cost_acquisition_mismatch", "CP21 mismatched invoice refused");

        // CP01: Full receipt 100k, two reservations 40k & 35k, 0 dispatches -> 7.1m remains stock cost
        var fEst = FreightClaim(claim1, rev1, 1, null, "100000", CrudeParcelFreightStatus.Estimated, "2026-01-03T15:00:00Z");
        var res0 = ImmutableArray.Create(
            new CrudeParcelCostReservation(resA, saleA, 1, Q("40000")),
            new CrudeParcelCostReservation(resB, saleB, 1, Q("35000")));
        var s0 = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fEst]), res0, []);
        Require(s0.Completeness == CrudeParcelCostCompleteness.Complete, "CP01 complete");
        Require(s0.HasEstimates, "CP01 estimate flag true");
        Require(s0.OwnedRemainingQuantity == Q("100000"), "CP01 owned 100k");
        Require(s0.ReservedQuantity == Q("75000"), "CP01 reserved 75k");
        Require(s0.AvailableQuantity == Q("25000"), "CP01 available 25k");
        Require(s0.CompleteTotals!.TotalAdmittedCost == M("7100000"), "CP01 total 7.1m");
        Require(s0.CompleteTotals.TotalDispatchedCost == M("0"), "CP01 dispatched cost 0");
        Require(s0.CompleteTotals.RemainingStockCost == M("7100000"), "CP01 stock cost 7.1m");

        // CP02: Dispatch 40k then 35k -> 2,840,000 and 2,485,000; stock 25k at 1,775,000 (S1)
        var d1 = new CrudeParcelCostDispatch(1, dispA, resA, saleA, 1, Q("40000"), Utc("2026-01-05T10:00:00Z"), true);
        var d2 = new CrudeParcelCostDispatch(2, dispB, resB, saleB, 1, Q("35000"), Utc("2026-01-06T10:00:00Z"), true);
        var afterD1 = CrudeParcelCostLedger.Assess(
            policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fEst]),
            [new CrudeParcelCostReservation(resB, saleB, 1, Q("35000"))], [d1]);
        Require(afterD1.OwnedRemainingQuantity == Q("60000"), "CP02 after 1st dispatch owned 60k");
        Require(afterD1.ReservedQuantity == Q("35000"), "CP02 after 1st dispatch reserved 35k");
        Require(afterD1.AvailableQuantity == Q("25000"), "CP02 after 1st dispatch available 25k");
        Require(afterD1.CompleteTotals!.TotalDispatchedCost == M("2840000"), "CP02 1st dispatch cost 2,840,000");
        Require(afterD1.CompleteTotals.RemainingStockCost == M("4260000"), "CP02 remaining cost 4,260,000");

        var s1 = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fEst]), [], [d1, d2]);
        Require(s1.OwnedRemainingQuantity == Q("25000") && s1.ReservedQuantity == Q("0") && s1.AvailableQuantity == Q("25000"), "CP02 S1 quantities");
        Require(s1.DispatchAssignments[0].TotalAssignedCost == M("2840000"), "CP02 S1 dispatch 1 = 2,840,000");
        Require(s1.DispatchAssignments[1].TotalAssignedCost == M("2485000"), "CP02 S1 dispatch 2 = 2,485,000");
        Require(s1.CompleteTotals!.TotalDispatchedCost == M("5325000"), "CP02 S1 dispatched = 5,325,000");
        Require(s1.CompleteTotals.RemainingStockCost == M("1775000"), "CP02 S1 stock = 1,775,000");
        Require(s1.SaleContributions.Length == 2 && s1.SaleContributions.All(c => c.ParcelContributionOnly), "CP02 sale contributions scoped");

        // CP03: Late freight 100k est -> 120k actual at 75k dispatched -> +8k / +7k / +5k; S1 unchanged
        var fAct120 = FreightClaim(claim1, rev2, 2, rev1, "120000", CrudeParcelFreightStatus.Actual, "2026-01-12T10:00:00Z", "VEND-INV-01", "L1");
        var s2 = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fAct120]), [], [d1, d2]);
        var bridge120 = CrudeParcelCostLedger.BridgeComponentRevision(policy, s1, s2, claim1);
        Require(bridge120.Kind == CrudeParcelCostBridgeKind.ComponentRevision, "CP03 revision bridge kind");
        Require(bridge120.TotalCostDelta == M("20000"), "CP03 total delta +20,000");
        Require(bridge120.DispatchDeltas[0].Delta == M("8000"), "CP03 sale A delta +8,000");
        Require(bridge120.DispatchDeltas[1].Delta == M("7000"), "CP03 sale B delta +7,000");
        Require(bridge120.StockDelta == M("5000"), "CP03 stock delta +5,000");
        Require(s2.DispatchAssignments[0].TotalAssignedCost == M("2848000"), "CP03 new sale A = 2,848,000");
        Require(s2.DispatchAssignments[1].TotalAssignedCost == M("2492000"), "CP03 new sale B = 2,492,000");
        Require(s2.CompleteTotals!.RemainingStockCost == M("1780000"), "CP03 new stock = 1,780,000");
        Require(s2.CompleteTotals.TotalAdmittedCost == M("7120000"), "CP03 new total = 7,120,000");
        Require(!s2.HasEstimates, "CP03 actualized -> HasEstimates false");
        Require(s1.CompleteTotals.TotalAdmittedCost == M("7100000"), "CP03 S1 immutable");

        // CP04: Freight decrease 120k actual -> 110k actual -> -4,000 / -3,500 / -2,500
        var fAct110 = FreightClaim(claim1, rev3, 3, rev2, "110000", CrudeParcelFreightStatus.Actual, "2026-01-15T10:00:00Z", "VEND-INV-02", "L1");
        var s3 = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fAct110]), [], [d1, d2]);
        var bridge110 = CrudeParcelCostLedger.BridgeComponentRevision(policy, s2, s3, claim1);
        Require(bridge110.TotalCostDelta == M("-10000"), "CP04 total delta -10,000");
        Require(bridge110.DispatchDeltas[0].Delta == M("-4000"), "CP04 sale A delta -4,000");
        Require(bridge110.DispatchDeltas[1].Delta == M("-3500"), "CP04 sale B delta -3,500");
        Require(bridge110.StockDelta == M("-2500"), "CP04 stock delta -2,500");
        Require(s3.CompleteTotals!.TotalAdmittedCost == M("7110000"), "CP04 new total 7,110,000");

        // CP05: Unchanged-amount estimate -> actual finalization; actual -> estimate regression refuses
        var fAct100 = FreightClaim(claim1, rev2, 2, rev1, "100000", CrudeParcelFreightStatus.Actual, "2026-01-12T10:00:00Z", "VEND-INV-100", "L1");
        var sSame = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fAct100]), [], [d1, d2]);
        var bridgeZero = CrudeParcelCostLedger.BridgeComponentRevision(policy, s1, sSame, claim1);
        Require(bridgeZero.TotalCostDelta == M("0"), "CP05 zero delta");
        Require(bridgeZero.StatusChanged && bridgeZero.SourceRevisionChanged, "CP05 source & status change recorded");
        Require(bridgeZero.DispatchDeltas.All(x => x.Delta == M("0")) && bridgeZero.StockDelta == M("0"), "CP05 all deltas 0");
        var fRegress = FreightClaim(claim1, rev3, 3, rev2, "100000", CrudeParcelFreightStatus.Estimated, "2026-01-14T10:00:00Z");
        var sRegress = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fRegress]), [], [d1, d2]);
        RequireThrowsCode(() => CrudeParcelCostLedger.BridgeComponentRevision(policy, sSame, sRegress, claim1),
            "crude_parcel_cost_status_regression", "CP05 actual-to-estimate regression refused");

        // CP06: Cross-manifest bridge refused; final 25k dispatch under 120k costs 1,780,000
        RequireThrowsCode(() => CrudeParcelCostLedger.BridgeComponentRevision(policy, afterD1, s2, claim1),
            "crude_parcel_cost_manifest_mismatch", "CP06 cross-manifest subtraction refused");
        var d3 = new CrudeParcelCostDispatch(3, dispC, Guid.NewGuid(), saleB, 1, Q("25000"), Utc("2026-01-20T10:00:00Z"), true);
        var sFinal = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fAct120]), [], [d1, d2, d3]);
        Require(sFinal.DispatchAssignments[2].TotalAssignedCost == M("1780000"), "CP06 final 25k dispatch = 1,780,000");
        Require(sFinal.OwnedRemainingQuantity == Q("0") && sFinal.CompleteTotals!.RemainingStockCost == M("0"), "CP06 zero remaining");

        // CP07: All stock vs all dispatched freight correction
        var s0After = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fAct120]), res0, []);
        var bridgeAllStock = CrudeParcelCostLedger.BridgeComponentRevision(policy, s0, s0After, claim1);
        Require(bridgeAllStock.StockDelta == M("20000") && bridgeAllStock.DispatchDeltas.IsEmpty, "CP07 all-stock delta goes to stock");
        var sAllBefore = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fEst]), [], [d1, d2, d3]);
        var bridgeAllDisp = CrudeParcelCostLedger.BridgeComponentRevision(policy, sAllBefore, sFinal, claim1);
        Require(bridgeAllDisp.StockDelta == M("0") && bridgeAllDisp.DispatchDeltas[2].Delta == M("5000"), "CP07 all-dispatched stock delta 0");

        // CP08: Cents, ties-to-even, mixed-sign 3-unit revision deltas, and prime denominator exact check
        var scope2 = SyntheticScope(quantity: "2");
        var zeroAcq2 = CrudeParcelCostLedger.AdmitPreInvoiceReceiptAcquisition(
            policy, scope2,
            new CrudePreInvoiceReceiptEvidence(scope2.ReceiptId, scope2.PurchaseTradeId, 1, scope2.PurchaseInstrumentId,
                1, -1, D("0.001"), D("1"), Q("2"), Usd, UsdRounding, Utc("2026-01-02T00:00:00Z"), "Goods only"));
        Require(zeroAcq2.AdmittedCost == M("0"), "CP08 rounded-zero acquisition for 2-unit cent check");
        var fPenny = FreightClaim(claim1, rev1, 1, null, "0.01", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z");
        var u1 = new CrudeParcelCostDispatch(1, Guid.NewGuid(), Guid.NewGuid(), saleA, 1, Q("1"), Utc("2026-01-04T00:00:00Z"), true);
        var u2 = new CrudeParcelCostDispatch(2, Guid.NewGuid(), Guid.NewGuid(), saleB, 1, Q("1"), Utc("2026-01-05T00:00:00Z"), true);
        var penny2 = CrudeParcelCostLedger.Assess(policy, scope2, zeroAcq2, CrudeParcelFreightCoverage.Selected([fPenny]), [], [u1, u2]);
        Require(penny2.DispatchAssignments[0].TotalAssignedCost == M("0") && penny2.DispatchAssignments[1].TotalAssignedCost == M("0.01"),
            "CP08 0.01 over 2 equal units -> 0.00 then 0.01");

        var scope3 = SyntheticScope(quantity: "3");
        var zeroAcq3 = CrudeParcelCostLedger.AdmitPreInvoiceReceiptAcquisition(
            policy, scope3,
            new CrudePreInvoiceReceiptEvidence(scope3.ReceiptId, scope3.PurchaseTradeId, 1, scope3.PurchaseInstrumentId,
                1, -1, D("0.001"), D("1"), Q("3"), Usd, UsdRounding, Utc("2026-01-02T00:00:00Z"), "Goods only"));
        var u3 = new CrudeParcelCostDispatch(3, Guid.NewGuid(), Guid.NewGuid(), saleB, 1, Q("1"), Utc("2026-01-06T00:00:00Z"), true);
        var p3Before = CrudeParcelCostLedger.Assess(policy, scope3, zeroAcq3, CrudeParcelFreightCoverage.Selected([fPenny]), [], [u1, u2, u3]);
        Require(p3Before.DispatchAssignments[0].TotalAssignedCost == M("0") &&
                p3Before.DispatchAssignments[1].TotalAssignedCost == M("0.01") &&
                p3Before.DispatchAssignments[2].TotalAssignedCost == M("0"), "CP08 0.01 over 3 -> 0.00/0.01/0.00");
        var fTwoCents = FreightClaim(claim1, rev2, 2, rev1, "0.02", CrudeParcelFreightStatus.Actual, "2026-01-07T00:00:00Z", "DOC-2C", "1");
        var p3After = CrudeParcelCostLedger.Assess(policy, scope3, zeroAcq3, CrudeParcelFreightCoverage.Selected([fTwoCents]), [], [u1, u2, u3]);
        Require(p3After.DispatchAssignments[0].TotalAssignedCost == M("0.01") &&
                p3After.DispatchAssignments[1].TotalAssignedCost == M("0") &&
                p3After.DispatchAssignments[2].TotalAssignedCost == M("0.01"), "CP08 0.02 over 3 -> 0.01/0.00/0.01");
        var p3Bridge = CrudeParcelCostLedger.BridgeComponentRevision(policy, p3Before, p3After, claim1);
        Require(p3Bridge.DispatchDeltas[0].Delta == M("0.01") &&
                p3Bridge.DispatchDeltas[1].Delta == M("-0.01") &&
                p3Bridge.DispatchDeltas[2].Delta == M("0.01"), "CP08 mixed-sign deltas +0.01/-0.01/+0.01");

        // Independent rational oracle over 7-unit prime denominator
        var scope7 = SyntheticScope(quantity: "7");
        var acq7 = CrudeParcelCostLedger.AdmitPreInvoiceReceiptAcquisition(
            policy, scope7,
            new CrudePreInvoiceReceiptEvidence(scope7.ReceiptId, scope7.PurchaseTradeId, 1, scope7.PurchaseInstrumentId,
                1, -1, D("10"), D("1"), Q("7"), Usd, UsdRounding, Utc("2026-01-02T00:00:00Z"), "Goods only"));
        var f7 = FreightClaim(claim1, rev1, 1, null, "100", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z");
        var d7 = new[] { "1", "2", "1", "2" }.Select((q, i) =>
            new CrudeParcelCostDispatch(i + 1, Guid.NewGuid(), Guid.NewGuid(), saleA, 1, Q(q), Utc($"2026-01-0{i + 4}T00:00:00Z"), true)).ToImmutableArray();
        var assessed7 = CrudeParcelCostLedger.Assess(policy, scope7, acq7, CrudeParcelFreightCoverage.Selected([f7]), [], d7);
        var (indF7, indRem7) = IndependentAllocateMinorUnits(10000, D("7").ScaledValue, d7.Select(x => x.Quantity.Amount.ScaledValue).ToArray());
        var frtComp7 = assessed7.Components.Single(c => c.ComponentId == claim1);
        for (var i = 0; i < d7.Length; i++)
            Require(frtComp7.DispatchAmounts[i].Amount.ScaledValue == indF7[i] * BigInteger.Pow(10, 16), $"Prime-7 dispatch {i} matches independent oracle");
        Require(frtComp7.RemainingStockAmount.Amount.ScaledValue == indRem7 * BigInteger.Pow(10, 16), "Prime-7 stock matches independent oracle");

        // CP18: Two 0.01 components over two equal withdrawals -> combined 0.00 then 0.02 (NOT 0.01 each)
        var claim2 = Guid.Parse("d2000000-0000-0000-0000-000000000002");
        var fPenny2 = FreightClaim(claim2, Guid.NewGuid(), 1, null, "0.01", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z", claimKey: "INBOUND-FREIGHT-02");
        var twoPenny = CrudeParcelCostLedger.Assess(policy, scope2, zeroAcq2, CrudeParcelFreightCoverage.Selected([fPenny, fPenny2]), [], [u1, u2]);
        Require(twoPenny.DispatchAssignments[0].TotalAssignedCost == M("0") && twoPenny.DispatchAssignments[1].TotalAssignedCost == M("0.02"),
            "CP18 two 0.01 components allocate 0.00 then 0.02");
        // Tampered total-conserving allocation refused
        var tamperedDispatches = twoPenny.DispatchAssignments.SetItem(0, twoPenny.DispatchAssignments[0] with { TotalAssignedCost = M("0.01") })
            .SetItem(1, twoPenny.DispatchAssignments[1] with { TotalAssignedCost = M("0.01") });
        RequireThrowsCode(() => CrudeParcelCostLedger.VerifySubmittedDetermination(policy, twoPenny, tamperedDispatches, twoPenny.CompleteTotals!.RemainingStockCost),
            "crude_parcel_cost_tampered", "CP18 tampered total-conserving cents refused");

        // CP09: Missing costs = Incomplete (not zero), initial adoption after uncosted dispatch, explicit no-freight vs missing
        var incompleteBoth = CrudeParcelCostLedger.Assess(policy, scope, null, CrudeParcelFreightCoverage.Missing, [], [d1, d2]);
        Require(incompleteBoth.Completeness == CrudeParcelCostCompleteness.Incomplete, "CP09 missing both incomplete");
        Require(incompleteBoth.CompleteTotals is null, "CP09 incomplete has null complete totals");
        Require(incompleteBoth.MissingReasons.Contains(CrudeParcelCostMissingReason.MissingAcquisitionEvidence) &&
                incompleteBoth.MissingReasons.Contains(CrudeParcelCostMissingReason.MissingFreightCoverage), "CP09 both reasons");
        Require(incompleteBoth.DispatchAssignments.Length == 2 && incompleteBoth.DispatchAssignments[0].Ordinal == 1 && incompleteBoth.DispatchAssignments[1].Ordinal == 2,
            "CP09 dispatch ordinals retained while uncosted");

        var incompleteFreight = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Missing, [], [d1, d2]);
        Require(incompleteFreight.Completeness == CrudeParcelCostCompleteness.Incomplete && incompleteFreight.CompleteTotals is null, "CP09 missing freight incomplete");
        Require(incompleteFreight.Components.Length == 1 && incompleteFreight.Components[0].TotalAmount == M("7000000"), "CP09 known acquisition preserved separately");

        var noFreight = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.NoFreightElected("Confirmed FOB delivered no owner freight"), [], [d1, d2]);
        Require(noFreight.Completeness == CrudeParcelCostCompleteness.Complete && !noFreight.HasEstimates, "CP09 explicit no-freight complete");
        Require(noFreight.CompleteTotals!.TotalAdmittedCost == M("7000000"), "CP09 no-freight total 7m");

        var initBridge = CrudeParcelCostLedger.BridgeInitialAdoption(policy, incompleteBoth, s1);
        Require(initBridge.Kind == CrudeParcelCostBridgeKind.InitialCoverageAdoption, "CP09 initial adoption bridge kind");
        Require(initBridge.TotalCostDelta == M("7100000") && initBridge.StockDelta == M("1775000"), "CP09 initial adoption assigns 7.1m / 1.775m stock");

        // CP09 / CP17 / CP21 negative validations
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed,
            CrudeParcelFreightCoverage.Selected([FreightClaim(claim1, rev1, 1, null, "-1", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z")]), [], []),
            "crude_parcel_cost_negative_total", "CP09 negative freight total refused");
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed,
            CrudeParcelFreightCoverage.Selected([FreightClaim(claim1, rev1, 1, null, "100.005", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z")]), [], []),
            "crude_parcel_cost_precision", "CP09 sub-cent precision refused without re-rounding");
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed,
            CrudeParcelFreightCoverage.Selected([FreightClaim(claim1, rev1, 1, null, "100", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z", category: CrudeParcelChargeCategory.Demurrage)]), [], []),
            "crude_parcel_cost_unsupported_charge", "CP09 demurrage refused");
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed,
            CrudeParcelFreightCoverage.Selected([FreightClaim(claim1, rev1, 1, null, "100", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z", isIncurred: false)]), [], []),
            "crude_parcel_cost_unperformed_freight", "CP21 unperformed forecast freight refused");
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed,
            CrudeParcelFreightCoverage.Selected([FreightClaim(claim1, rev1, 1, null, "100", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z", nonOverlap: "   ")]), [], []),
            "crude_parcel_cost_overlap", "CP17 missing non-overlap declaration refused");

        // CP17: Duplicate actual supplier document line across supplier revisions refused
        var dupA = FreightClaim(claim1, rev1, 1, null, "60000", CrudeParcelFreightStatus.Actual, "2026-01-05T00:00:00Z", "VEND-INV-99", "LINE-1", supplierRevision: 1, claimKey: "CLM-1");
        var dupB = FreightClaim(claim2, Guid.NewGuid(), 1, null, "40000", CrudeParcelFreightStatus.Actual, "2026-01-05T00:00:00Z", "VEND-INV-99", "LINE-1", supplierRevision: 2, claimKey: "CLM-2");
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([dupA, dupB]), [], []),
            "crude_parcel_cost_duplicate_document_line", "CP17 duplicate actual supplier line across supplier revisions refused");

        // CP23: Two partial dispatches against ONE reservation maintain distinct ordinals
        var p1 = new CrudeParcelCostDispatch(1, Guid.NewGuid(), resA, saleA, 1, Q("15000"), Utc("2026-01-05T08:00:00Z"), true);
        var p2 = new CrudeParcelCostDispatch(2, Guid.NewGuid(), resA, saleA, 1, Q("25000"), Utc("2026-01-05T16:00:00Z"), true);
        var partialRes = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fEst]), [], [p1, p2]);
        Require(partialRes.DispatchAssignments.Length == 2 &&
                partialRes.DispatchAssignments[0].TotalAssignedCost == M("1065000") &&
                partialRes.DispatchAssignments[1].TotalAssignedCost == M("1775000") &&
                partialRes.SaleContributions.Single().AssignedCost == M("2840000"),
            "CP23 two partial dispatches against one reservation sum to 2,840,000");

        // CP26: Lifetime claim & revision bounds
        var hundredClaims = Enumerable.Range(1, 100).Select(i =>
            FreightClaim(Guid.NewGuid(), Guid.NewGuid(), 1, null, "10", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z", claimKey: $"CLM-{i:D3}")).ToImmutableArray();
        var atLimit = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected(hundredClaims), [], [], lifetimeClaimCount: 100, acceptedRevisionCount: 10000);
        Require(atLimit.CompleteTotals!.TotalAdmittedCost == M("7001000"), "CP26 100 claims & 10,000 revisions accepted");
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected(hundredClaims), [], [], lifetimeClaimCount: 101, acceptedRevisionCount: 10000),
            "crude_parcel_cost_claim_limit", "CP26 101st lifetime claim refused");
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected(hundredClaims), [], [], lifetimeClaimCount: 100, acceptedRevisionCount: 10001),
            "crude_parcel_cost_revision_limit", "CP26 10,001st accepted freight revision refused");

        // Adversarial F1 hardening checks (Findings #8 & #9)
        var overRevClaim = FreightClaim(claim1, Guid.NewGuid(), 10001, Guid.NewGuid(), "100", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z");
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([overRevClaim]), [], []),
            "crude_parcel_cost_revision_limit", "Single claim revision > maxAcceptedFreightRevisions refused even when count omitted");
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Missing, [], [], lifetimeClaimCount: 101),
            "crude_parcel_cost_claim_limit", "Over-limit lifetimeClaimCount refused on Missing coverage");
        var selfLoopClaim = FreightClaim(claim1, rev2, 2, rev2, "100", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z");
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([selfLoopClaim]), [], []),
            "crude_parcel_cost_freight", "PreviousRevisionId self-loop refused");
        var receiptIdCollision = FreightClaim(scope.ReceiptId, rev1, 1, null, "100", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z");
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([receiptIdCollision]), [], []),
            "crude_parcel_cost_freight", "ClaimId == scope.ReceiptId collision refused");
        RequireThrowsCode(() => CrudeParcelCostLedger.ConfirmAcquisitionInvoice(policy, scope,
                preInv with { AdmittedCost = M("-1"), SignedCash = M("1") },
                confirmed with { AdmittedCost = M("-1"), SignedCash = M("1") }),
            "crude_parcel_cost_acquisition", "ConfirmAcquisitionInvoice validates both evidence records");
        RequireThrowsCode(() => CrudeParcelCostLedger.ConfirmAcquisitionInvoice(policy, scope,
                preInv, confirmed with { EffectiveAt = preInv.EffectiveAt.AddMinutes(-1) }),
            "crude_parcel_cost_backdated", "ConfirmAcquisitionInvoice rejects earlier invoice effective time");
        var extraClaim = FreightClaim(claim2, Guid.NewGuid(), 1, null, "5000", CrudeParcelFreightStatus.Estimated, "2026-01-03T00:00:00Z", claimKey: "INBOUND-FREIGHT-02");
        var sWithAddedClaim = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fAct120, extraClaim]), [], [d1, d2]);
        RequireThrowsCode(() => CrudeParcelCostLedger.BridgeComponentRevision(policy, s1, sWithAddedClaim, claim1),
            "crude_parcel_cost_manifest_mismatch", "BridgeComponentRevision refuses adding unrelated claim");
        var rekeyed = FreightClaim(claim1, rev2, 2, rev1, "120000", CrudeParcelFreightStatus.Actual, "2026-01-12T10:00:00Z", "VEND-INV-77", "LINE-1", claimKey: "RENAMED-KEY");
        var sRekeyed = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([rekeyed]), [], [d1, d2]);
        RequireThrowsCode(() => CrudeParcelCostLedger.BridgeComponentRevision(policy, s1, sRekeyed, claim1),
            "crude_parcel_cost_manifest_mismatch", "BridgeComponentRevision refuses claim rekeying");
        var dupActualRev = FreightClaim(claim1, rev3, 3, rev2, "125000", CrudeParcelFreightStatus.Actual, "2026-01-14T10:00:00Z", "VEND-INV-01", "L1");
        var sDupActual = CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([dupActualRev]), [], [d1, d2]);
        RequireThrowsCode(() => CrudeParcelCostLedger.BridgeComponentRevision(policy, s2, sDupActual, claim1),
            "crude_parcel_cost_duplicate_document_line", "BridgeComponentRevision refuses changing actual total with same supplier doc line");
        var differentAcq = CrudeParcelCostLedger.AdmitPreInvoiceReceiptAcquisition(
            policy, scope,
            new CrudePreInvoiceReceiptEvidence(scope.ReceiptId, scope.PurchaseTradeId, 1, scope.PurchaseInstrumentId,
                1, -1, D("71"), D("1"), Q("100000"), Usd, UsdRounding, Utc("2026-01-02T00:00:00Z"), "Different goods price"));
        var sDifferentAcq = CrudeParcelCostLedger.Assess(policy, scope, differentAcq, CrudeParcelFreightCoverage.NoFreightElected("No freight"), [], [d1, d2]);
        RequireThrowsCode(() => CrudeParcelCostLedger.BridgeInitialAdoption(policy, incompleteFreight, sDifferentAcq),
            "crude_parcel_cost_manifest_mismatch", "BridgeInitialAdoption refuses altering previously adopted acquisition");
        var mismatchSaleDisp = new CrudeParcelCostDispatch(2, Guid.NewGuid(), resA, saleB, 1, Q("25000"), Utc("2026-01-05T16:00:00Z"), true);
        RequireThrowsCode(() => CrudeParcelCostLedger.Assess(policy, scope, confirmed, CrudeParcelFreightCoverage.Selected([fEst]), [], [p1, mismatchSaleDisp]),
            "crude_parcel_cost_quantities", "Dispatches sharing ReservationId must match SaleTradeId");
        var swappedComp0 = twoPenny.Components[1] with { DispatchAmounts = [M("0.01"), M("0")] };
        var swappedComp1 = twoPenny.Components[2] with { DispatchAmounts = [M("-0.01"), M("0.02")] };
        RequireThrowsCode(() => CrudeParcelCostLedger.VerifySubmittedDetermination(
                policy, twoPenny, twoPenny.DispatchAssignments, twoPenny.CompleteTotals!.RemainingStockCost,
                [twoPenny.Components[0], swappedComp0, swappedComp1]),
            "crude_parcel_cost_tampered", "VerifySubmittedDetermination detects per-component cent swap");

        Console.WriteLine("PASS crude parcel cost numerical oracle checks (F1: CP01-CP09, CP17, CP18, CP20, CP21, CP23, CP26)");
    }
}
