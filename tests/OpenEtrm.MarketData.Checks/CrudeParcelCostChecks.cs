using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;

internal static class CrudeParcelCostChecks
{
    private static readonly ReferenceRevision Revision = new(Guid.NewGuid(), Guid.NewGuid());
    private static readonly ReferenceKey Currency = new(Revision, "usd");
    private static readonly ReferenceKey Barrel = new(Revision, "crude_bbl_60f");
    private static readonly CrudeParcelCostPolicy Policy = new(CrudeParcelCosts.Implementation, Currency, Barrel, 2, CashTieRule.ToEven);
    private static ExactDecimal D(string n) => ExactDecimal.Parse(n);
    private static Quantity Q(string n) => new(D(n), Barrel);
    private static Money M(string n) => new(D(n), Currency);
    private static CrudeParcelCostComponent Component(CrudeParcelCostKind kind, string? amount, CrudeParcelCostState state = CrudeParcelCostState.Estimate) =>
        new(Guid.NewGuid(), Guid.NewGuid(), null, kind, amount is null ? CrudeParcelCostState.Missing : state, amount is null ? null : M(amount));
    private static CrudeParcelCostManifest Manifest(string receipt, string reserved, params string[] dispatches) =>
        new(Q(receipt), Q(reserved), dispatches.Select((q, i) => new CrudeParcelCostDispatch(Guid.NewGuid(), Guid.NewGuid(), 1, i + 1, Q(q))).ToImmutableArray());
    private static void Equal<T>(T actual, T expected, string reason)
    { if (!Equals(actual, expected)) throw new InvalidOperationException($"{reason}: expected {expected}; received {actual}"); }
    private static void Refuses(Action action, string code)
    {
        try { action(); } catch (MarketDataException e) when (e.Code == code) { return; }
        throw new InvalidOperationException("Expected refusal: " + code);
    }
    public static void Run()
    {
        var acquisition = Component(CrudeParcelCostKind.Acquisition, "7000000", CrudeParcelCostState.Actual);
        // CP20: managed signed invoice allocation produces -7,000,000 for a 100,000 bbl x $70 purchase (direction -1);
        // negating once yields +7,000,000 acquisition cost without another sign multiplication.
        var managedInvoice = CrudeReceiptCash.AllocateInvoice(
            new UnitPrice(D("70"), new PriceUnit(Currency, Barrel, D("1"))),
            D("-1"),
            Q("0"),
            Q("100000"),
            new CrudeCashRounding("currency_minor_units_to_even_v1", 2, CashTieRule.ToEven));
        Equal(managedInvoice.Amount, M("-7000000"), "managed signed acquisition invoice cash");
        Equal(new Money(-managedInvoice.Amount.Amount, Currency), acquisition.Amount, "managed signed cash to acquisition cost parity");
        var freight = Component(CrudeParcelCostKind.Freight, "100000");
        var manifest = Manifest("100000", "0", "40000", "35000");
        var cost = CrudeParcelCosts.Assess(Policy, manifest, CrudeFreightCoverage.SelectedClaims, [acquisition, freight]);
        Equal(cost.Complete, true, "complete explicit sources");
        Equal(cost.Total, M("7100000"), "independent purchase plus freight");
        Equal(cost.Dispatches[0].Cost, M("2840000"), "first sale");
        Equal(cost.Dispatches[1].Cost, M("2485000"), "second sale");
        Equal(cost.RemainingCost, M("1775000"), "remaining owned stock");
        var reservation = CrudeParcelCosts.Assess(Policy, Manifest("100000", "75000"), CrudeFreightCoverage.SelectedClaims, [acquisition, freight]);
        Equal(reservation.RemainingCost, M("7100000"), "reservations retain owned cost");
        Equal(reservation.AvailableQuantity, Q("25000"), "available excludes reservations");
        foreach (var (amount, first, second, stock) in new[] { ("120000", "8000", "7000", "5000"), ("80000", "-8000", "-7000", "-5000"), ("100000", "0", "0", "0"), ("0", "-40000", "-35000", "-25000") })
        {
            var replacement = freight with { RevisionId = Guid.NewGuid(), PredecessorId = freight.RevisionId, Amount = M(amount), State = CrudeParcelCostState.Actual };
            var delta = CrudeParcelCosts.CorrectFreight(Policy, manifest, freight, replacement);
            Equal(delta.Total, M(amount).Subtract(freight.Amount!), "freight total delta");
            Equal(delta.Dispatches[0].Cost, M(first), "freight first-sale correction");
            Equal(delta.Dispatches[1].Cost, M(second), "freight second-sale correction");
            Equal(delta.RemainingCost, M(stock), "freight stock correction");
        }
        var zeroFreight = Component(CrudeParcelCostKind.Freight, "0", CrudeParcelCostState.Estimate);
        var zeroActual = zeroFreight with { RevisionId = Guid.NewGuid(), PredecessorId = zeroFreight.RevisionId, State = CrudeParcelCostState.Actual, Amount = M("0") };
        var zeroDelta = CrudeParcelCosts.CorrectFreight(Policy, manifest, zeroFreight, zeroActual);
        Equal(zeroDelta.Total, M("0"), "zero-amount finalization total delta");
        Equal(zeroDelta.RemainingCost, M("0"), "zero-amount finalization stock delta");
        Equal(zeroDelta.Dispatches[0].Cost, M("0"), "zero-amount finalization first dispatch");
        Equal(zeroDelta.Dispatches[1].Cost, M("0"), "zero-amount finalization second dispatch");
        var actualFreight = freight with { RevisionId = Guid.NewGuid(), PredecessorId = freight.RevisionId, Amount = M("120000"), State = CrudeParcelCostState.Actual };
        var actualCorrected = actualFreight with { RevisionId = Guid.NewGuid(), PredecessorId = actualFreight.RevisionId, Amount = M("115000"), State = CrudeParcelCostState.Actual };
        var actualDelta = CrudeParcelCosts.CorrectFreight(Policy, manifest, actualFreight, actualCorrected);
        Equal(actualDelta.Total, M("-5000"), "actual-to-actual reduction total");
        Equal(actualDelta.Dispatches[0].Cost, M("-2000"), "actual-to-actual reduction first sale");
        Equal(actualDelta.Dispatches[1].Cost, M("-1750"), "actual-to-actual reduction second sale");
        Equal(actualDelta.RemainingCost, M("-1250"), "actual-to-actual reduction remaining stock");
        Refuses(() => CrudeParcelCosts.CorrectFreight(Policy, manifest, actualFreight, actualFreight with { RevisionId = Guid.NewGuid(), PredecessorId = actualFreight.RevisionId, State = CrudeParcelCostState.Estimate, Amount = M("100000") }), "crude_cost_predecessor");
        var secondFreight = Component(CrudeParcelCostKind.Freight, "50000", CrudeParcelCostState.Estimate);
        var multiBefore = CrudeParcelCosts.Assess(Policy, manifest, CrudeFreightCoverage.SelectedClaims, [acquisition, freight, secondFreight]);
        var multiAfter = CrudeParcelCosts.Assess(Policy, manifest, CrudeFreightCoverage.SelectedClaims, [acquisition, actualFreight, secondFreight]);
        Equal(multiAfter.Total!.Subtract(multiBefore.Total!), M("20000"), "multi-claim revision affects only target claim");
        Equal(multiAfter.Components[2].DispatchCosts[0], multiBefore.Components[2].DispatchCosts[0], "untouched claim retains allocation");
        var penny = Component(CrudeParcelCostKind.Freight, "0.01");
        var zero = Component(CrudeParcelCostKind.Acquisition, "0");
        var thirds = Manifest("3", "0", "1", "1", "1");
        var rounded = CrudeParcelCosts.Assess(Policy, thirds, CrudeFreightCoverage.SelectedClaims, [zero, penny]);
        Equal(string.Join(",", rounded.Dispatches.Select(x => x.Cost!.Amount.ToString())), "0,0.01,0", "cumulative thirds");
        var correction = CrudeParcelCosts.CorrectFreight(Policy, thirds, penny, penny with { RevisionId = Guid.NewGuid(), PredecessorId = penny.RevisionId, Amount = M("0.02") });
        Equal(string.Join(",", correction.Dispatches.Select(x => x.Cost!.Amount.ToString())), "0.01,-0.01,0.01", "predecessor differences, not rounded delta");
        var halves = CrudeParcelCosts.Assess(Policy, Manifest("2", "0", "1", "1"), CrudeFreightCoverage.SelectedClaims, [zero, penny, Component(CrudeParcelCostKind.Freight, "0.01")]);
        Equal(halves.Dispatches[0].Cost, M("0"), "components round independently to even");
        Equal(halves.Dispatches[1].Cost, M("0.02"), "component conservation");
        var missing = Component(CrudeParcelCostKind.Freight, null);
        var incomplete = CrudeParcelCosts.Assess(Policy, manifest, CrudeFreightCoverage.SelectedClaims, [acquisition, missing]);
        Equal(incomplete.Complete, false, "missing source");
        Equal(incomplete.Total, null, "incomplete is not zero or subtotal");
        Equal(incomplete.Dispatches[0].Cost, null, "incomplete sale cost");
        Equal(incomplete.Components[0].DispatchCosts[0], M("2800000"), "known component retained");
        Equal(CrudeParcelCosts.Assess(Policy, manifest, CrudeFreightCoverage.Unselected, [acquisition]).Complete, false, "freight not selected");
        Equal(CrudeParcelCosts.Assess(Policy, manifest, CrudeFreightCoverage.NoFreight, [acquisition]).Complete, true, "explicit no freight");
        var shuffled = manifest with { Dispatches = manifest.Dispatches.Reverse().ToImmutableArray() };
        Equal(CrudeParcelCosts.Assess(Policy, shuffled, CrudeFreightCoverage.NoFreight, [acquisition]).Dispatches[0].DispatchId, manifest.Dispatches[0].DispatchId, "retained ordinal determines order");
        Refuses(() => CrudeParcelCosts.Assess(Policy, manifest, CrudeFreightCoverage.NoFreight, [acquisition, freight]), "crude_cost_coverage");
        Refuses(() => CrudeParcelCosts.Assess(Policy, Manifest("2", "0", "3"), CrudeFreightCoverage.NoFreight, [acquisition]), "crude_cost_quantity");
        Refuses(() => CrudeParcelCosts.Assess(Policy, Manifest("2", "2", "1"), CrudeFreightCoverage.NoFreight, [acquisition]), "crude_cost_quantity");
        Refuses(() => CrudeParcelCosts.Assess(Policy, manifest, CrudeFreightCoverage.NoFreight, [acquisition with { Amount = M("-1") }]), "crude_cost_amount");
        Refuses(() => CrudeParcelCosts.Assess(Policy, manifest, CrudeFreightCoverage.NoFreight, [acquisition with { Amount = M("0.001") }]), "crude_cost_amount");
        Refuses(() => CrudeParcelCosts.Assess(Policy, manifest, CrudeFreightCoverage.NoFreight, [acquisition with { Amount = new Money(D("1"), new ReferenceKey(Revision, "eur")) }]), "crude_cost_amount");
        Refuses(() => CrudeParcelCosts.Assess(Policy with { TieRule = CashTieRule.AwayFromZero }, manifest, CrudeFreightCoverage.NoFreight, [acquisition]), "crude_cost_policy");
        Refuses(() => CrudeParcelCosts.CorrectFreight(Policy, manifest, freight, freight with { RevisionId = Guid.NewGuid(), PredecessorId = Guid.NewGuid() }), "crude_cost_predecessor");
        Refuses(() => CrudeParcelCosts.CorrectFreight(Policy, manifest, missing, missing with { RevisionId = Guid.NewGuid(), PredecessorId = missing.RevisionId, State = CrudeParcelCostState.Actual, Amount = M("1") }), "crude_cost_predecessor");
        var duplicate = manifest with { Dispatches = [manifest.Dispatches[0], manifest.Dispatches[0]] };
        Refuses(() => CrudeParcelCosts.Assess(Policy, duplicate, CrudeFreightCoverage.NoFreight, [acquisition]), "crude_cost_dispatch");
        var maximum = Enumerable.Range(0, CrudeParcelCosts.MaximumFreightClaims).Select(_ => Component(CrudeParcelCostKind.Freight, "0")).Prepend(zero).ToImmutableArray();
        Equal(CrudeParcelCosts.Assess(Policy, Manifest("1", "0"), CrudeFreightCoverage.SelectedClaims, maximum).Total, M("0"), "maximum claim count includes zero");
        Refuses(() => CrudeParcelCosts.Assess(Policy, Manifest("1", "0"), CrudeFreightCoverage.SelectedClaims, maximum.Add(penny)), "crude_cost_budget");
        Refuses(() => CrudeParcelCosts.Assess(Policy, manifest, CrudeFreightCoverage.NoFreight, [null!]), "crude_cost_component");
        Refuses(() => CrudeParcelCosts.Assess(Policy, manifest with { Dispatches = [null!] }, CrudeFreightCoverage.NoFreight, [zero]), "crude_cost_dispatch");
        Refuses(() => CrudeParcelCosts.Assess(Policy, manifest with { ReceiptQuantity = null! }, CrudeFreightCoverage.NoFreight, [zero]), "crude_cost_quantity");
        Refuses(() => CrudeParcelCosts.Assess(Policy, manifest with { Dispatches = [manifest.Dispatches[0] with { Quantity = null! }] }, CrudeFreightCoverage.NoFreight, [zero]), "crude_cost_dispatch");
        var dispatchLimit = Manifest("10001", "0", Enumerable.Repeat("1", 10000).ToArray());
        Equal(CrudeParcelCosts.Assess(Policy, dispatchLimit, CrudeFreightCoverage.NoFreight, [zero]).Dispatches.Length, 10000, "maximum dispatch count");
        Refuses(() => CrudeParcelCosts.Assess(Policy, Manifest("10001", "0", Enumerable.Repeat("1", 10001).ToArray()), CrudeFreightCoverage.NoFreight, [zero]), "crude_cost_budget");
        var hundred = maximum.RemoveAt(maximum.Length - 1);
        Equal(CrudeParcelCosts.Assess(Policy, Manifest("1000", "0", Enumerable.Repeat("1", 999).ToArray()), CrudeFreightCoverage.SelectedClaims, hundred).Dispatches.Length, 999, "maximum allocation cells");
        Refuses(() => CrudeParcelCosts.Assess(Policy, Manifest("1000", "0", Enumerable.Repeat("1", 1000).ToArray()), CrudeFreightCoverage.SelectedClaims, hundred), "crude_cost_budget");
        Console.WriteLine("PASS crude parcel costs: exact cumulative allocation, corrections, completeness and bounds");
    }
}
