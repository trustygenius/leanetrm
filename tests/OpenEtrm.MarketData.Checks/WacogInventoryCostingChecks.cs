using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Accounting;

internal static class WacogInventoryCostingChecks
{
    static readonly ReferenceKey Usd = new(new(Guid.Parse("10000000-0000-0000-0000-000000000001"), Guid.Parse("20000000-0000-0000-0000-000000000001")), "usd");

    static Money Amt(string value) => new(ExactDecimal.Parse(value), Usd);
    static ExactDecimal Qty(string value) => ExactDecimal.Parse(value);

    static readonly AccountingBookPolicy AbsorbPolicy = new(
        AccountingLedgerPolicy.CostingWacogMovingAverage,
        AccountingLedgerPolicy.FeeExpenseAsIncurred,
        AccountingLedgerPolicy.FeeCapitalizeIntoInventory,
        AccountingLedgerPolicy.FeeExpenseAsIncurred,
        AccountingLedgerPolicy.FuelAbsorbIntoWacog,
        AccountingLedgerPolicy.AccrualClearOnMatchedInvoice,
        AccountingLedgerPolicy.RoundingHalfToEvenMinorUnits,
        Usd, 2);

    static readonly AccountingBookPolicy ExpenseFuelPolicy = AbsorbPolicy with
    {
        InjectionFeePolicy = AccountingLedgerPolicy.FeeExpenseAsIncurred,
        WithdrawalFeePolicy = AccountingLedgerPolicy.WithdrawalFeeCogs,
        FuelShrinkagePolicy = AccountingLedgerPolicy.FuelExpenseAsIncurred
    };

    static void AssertThrows(Action action, string expectedCode)
    {
        try { action(); }
        catch (MarketDataException ex) when (ex.Code == expectedCode) { return; }
        throw new InvalidOperationException($"Expected MarketDataException({expectedCode}).");
    }

    public static void Run()
    {
        // 1. Hand-derived WACOG oracle: Injection 1 + Injection 2 + Partial Withdrawal + Full Exhaustion.
        var s0 = new WacogPoolState(Qty("0"), Amt("0"));

        // Inj 1: 10,000 gross, 200 fuel (2%), 9,800 net; $30,000 gas + $1,500 transport + $500 inj fee = $32,000.
        var inj1 = WacogInventoryCosting.ApplyInjection(s0, AbsorbPolicy, Qty("10000"), Qty("9800"), Qty("200"),
            Amt("30000.00"), Amt("1500.00"), Amt("500.00"));
        if (inj1.After.Quantity != Qty("9800") || inj1.After.CostPool.Amount != ExactDecimal.Parse("32000.00") ||
            inj1.Journal.DebitTotal.Amount != ExactDecimal.Parse("32000.00") ||
            inj1.Journal.CreditTotal.Amount != ExactDecimal.Parse("32000.00"))
            throw new InvalidOperationException($"Unexpected inj1: {inj1}");
        // Absorbed fuel shrinkage raises unit WACOG to exact 6-dp half-to-even 32000/9800 = 3.265306!
        if (inj1.After.UnitWacog != ExactDecimal.Parse("3.265306"))
            throw new InvalidOperationException($"Expected fuel-absorbed unit WACOG 3.265306, got {inj1.After.UnitWacog}");

        // Inj 2: 5,000 gross, 100 fuel (2%), 4,900 net; $20,000 gas + $0 transport + $250 fee = $20,250.
        var inj2 = WacogInventoryCosting.ApplyInjection(inj1.After, AbsorbPolicy, Qty("5000"), Qty("4900"), Qty("100"),
            Amt("20000.00"), Amt("0.00"), Amt("250.00"));
        if (inj2.After.Quantity != Qty("14700") || inj2.After.CostPool.Amount != ExactDecimal.Parse("52250.00") ||
            inj2.After.UnitWacog != ExactDecimal.Parse("3.554422"))
            throw new InvalidOperationException($"Unexpected inj2: {inj2}");

        // Partial withdrawal: 7,350 gross (exact 50% of 14,700), 73.5 fuel, 7,276.5 net => COGS = $26,125.00 exact!
        var wdr1 = WacogInventoryCosting.ApplyWithdrawal(inj2.After, AbsorbPolicy, Qty("7350"), Qty("7276.5"), Qty("73.5"));
        if (wdr1.RelievedCogsCost.Amount != ExactDecimal.Parse("26125.00") ||
            wdr1.After.Quantity != Qty("7350") || wdr1.After.CostPool.Amount != ExactDecimal.Parse("26125.00"))
            throw new InvalidOperationException($"Unexpected wdr1: {wdr1}");

        // Full exhaustion: remaining 7,350 => exact $26,125.00, leaving Q=0, CostPool=0.
        var wdr2 = WacogInventoryCosting.ApplyWithdrawal(wdr1.After, AbsorbPolicy, Qty("7350"), Qty("7276.5"), Qty("73.5"));
        if (wdr2.RelievedCogsCost.Amount != ExactDecimal.Parse("26125.00") ||
            wdr2.After.Quantity.CompareTo(default) != 0 || wdr2.After.CostPool.Amount.CompareTo(default) != 0)
            throw new InvalidOperationException($"Unexpected wdr2: {wdr2}");

        // Insufficient inventory refusal.
        AssertThrows(() => WacogInventoryCosting.ApplyWithdrawal(wdr2.After, AbsorbPolicy, Qty("1"), Qty("1"), Qty("0")),
            "wacog_insufficient_inventory");

        // 2. Non-divisible 3-way split conservation ($100.00 over 3 units: 33.33 + 33.34 [half-to-even] + 33.33 = 100.00).
        var open3 = WacogInventoryCosting.ApplyOpeningCost(s0, AbsorbPolicy, Qty("3"), Amt("100.00"));
        var d1 = WacogInventoryCosting.ApplyWithdrawal(open3.After, AbsorbPolicy, Qty("1"), Qty("1"), Qty("0"));
        var d2 = WacogInventoryCosting.ApplyWithdrawal(d1.After, AbsorbPolicy, Qty("1"), Qty("1"), Qty("0"));
        var d3 = WacogInventoryCosting.ApplyWithdrawal(d2.After, AbsorbPolicy, Qty("1"), Qty("1"), Qty("0"));
        if (d1.RelievedCogsCost.Amount != ExactDecimal.Parse("33.33") ||
            d2.RelievedCogsCost.Amount != ExactDecimal.Parse("33.34") ||
            d3.RelievedCogsCost.Amount != ExactDecimal.Parse("33.33") ||
            d3.After.CostPool.Amount.CompareTo(default) != 0)
            throw new InvalidOperationException($"Unexpected 3-way split: {d1.RelievedCogsCost}, {d2.RelievedCogsCost}, {d3.RelievedCogsCost}");

        // 2b. Single-step exact rational parity (H3): 3.00 * 1 / 200.000000000000001 < 0.015 MUST round to 0.01 (NOT 0.02)!
        var rationalPool = new WacogPoolState(Qty("200.000000000000001"), Amt("3.00"));
        var rationalWdr = WacogInventoryCosting.ApplyWithdrawal(rationalPool, AbsorbPolicy, Qty("1"), Qty("1"), Qty("0"));
        if (rationalWdr.RelievedCogsCost.Amount != ExactDecimal.Parse("0.01"))
            throw new InvalidOperationException($"Expected exact rational relief 0.01, got {rationalWdr.RelievedCogsCost}");

        // 2c. Sub-minor-unit zero relief refuses explicitly (M2), and early cost exhaustion preserves 1 cent basis!
        var tinyPool = new WacogPoolState(Qty("100000"), Amt("100.00"));
        AssertThrows(() => WacogInventoryCosting.ApplyWithdrawal(tinyPool, AbsorbPolicy, Qty("4"), Qty("4"), Qty("0")),
            "wacog_rounding_zero_relief");
        var smallBasisPool = new WacogPoolState(Qty("10"), Amt("0.02"));
        var cappedWdr = WacogInventoryCosting.ApplyWithdrawal(smallBasisPool, AbsorbPolicy, Qty("9"), Qty("9"), Qty("0"));
        if (cappedWdr.RelievedCogsCost.Amount != ExactDecimal.Parse("0.01") || cappedWdr.After.CostPool.Amount != ExactDecimal.Parse("0.01"))
            throw new InvalidOperationException($"Expected partial relief cap preserving 0.01 basis, got {cappedWdr}");

        // 2d. Invalid negative or unrounded pool state refuses (L1).
        AssertThrows(() => WacogInventoryCosting.ApplyOpeningCost(new WacogPoolState(Qty("-1"), Amt("0")), AbsorbPolicy, Qty("1"), Amt("10.00")), "wacog_input");
        AssertThrows(() => WacogInventoryCosting.ApplyWithdrawal(new WacogPoolState(Qty("1"), Amt("10.005")), AbsorbPolicy, Qty("1"), Qty("1"), Qty("0")), "wacog_input");

        // 3. Expense-as-incurred fuel & injection fee policy splits fuel loss & fee into separate balanced debits.
        var expInj = WacogInventoryCosting.ApplyInjection(s0, ExpenseFuelPolicy, Qty("1000"), Qty("980"), Qty("20"),
            Amt("3000.00"), Amt("0.00"), Amt("50.00"));
        // 2% fuel of $3,000 = $60.00 expensed; $50.00 inj fee expensed; $2,940.00 capitalized; $3,050.00 clearing credit!
        if (expInj.ExpensedFuelCost.Amount != ExactDecimal.Parse("60.00") ||
            expInj.ExpensedFeeCost.Amount != ExactDecimal.Parse("50.00") ||
            expInj.CapitalizedInventoryCost.Amount != ExactDecimal.Parse("2940.00") ||
            expInj.Journal.DebitTotal.Amount != ExactDecimal.Parse("3050.00") ||
            expInj.Journal.Lines.Length != 4)
            throw new InvalidOperationException($"Unexpected expInj: {expInj}");

        // 4. Policy-driven storage fee accrual (C3 — ZERO double-counting of capitalized injection fees!).
        // Capacity ($500 -> storage_fee_expense) + Capitalized Injection ($750 -> reclass Dr inventory_clearing_payable) = Cr $1,250 accrual!
        var capAccrual = WacogInventoryCosting.BuildStorageFeeAccrual(AbsorbPolicy, Amt("500.00"), Amt("750.00"), Amt("750.00"), Amt("0.00"));
        if (capAccrual.DebitTotal.Amount != ExactDecimal.Parse("1250.00") || capAccrual.Lines.Length != 3 ||
            capAccrual.Lines[0].AccountRole != AccountingLedgerPolicy.RoleStorageFeeExpense ||
            capAccrual.Lines[1].AccountRole != AccountingLedgerPolicy.RoleInventoryClearingPayable)
            throw new InvalidOperationException($"Unexpected capAccrual: {capAccrual}");
        // Mismatched capitalized injection clearing MUST refuse accounting_policy_invalid!
        AssertThrows(() => WacogInventoryCosting.BuildStorageFeeAccrual(AbsorbPolicy, Amt("500.00"), Amt("750.00"), Amt("0.00"), Amt("0.00")),
            "accounting_policy_invalid");
        // ExpenseFuelPolicy with cogs_on_withdrawal_v1 routes withdrawal fee to COGS and unbooked injection fee to storage_fee_expense!
        var expAccrual = WacogInventoryCosting.BuildStorageFeeAccrual(ExpenseFuelPolicy, Amt("500.00"), Amt("100.00"), Amt("40.00"), Amt("60.00"));
        if (expAccrual.DebitTotal.Amount != ExactDecimal.Parse("660.00") || expAccrual.Lines.Length != 5 ||
            !expAccrual.Lines.Any(l => l.AccountRole == AccountingLedgerPolicy.RoleCogsExpense && l.Amount.Amount == ExactDecimal.Parse("60.00")))
            throw new InvalidOperationException($"Unexpected expAccrual: {expAccrual}");

        // 5. AP clearing across exact ($1,250), unfavorable ($1,275), and favorable ($1,230).
        var clearExact = WacogInventoryCosting.BuildStorageFeeClearing(AbsorbPolicy, Amt("1250.00"), Amt("1250.00"), "matched");
        if (clearExact.Lines.Length != 2 || clearExact.DebitTotal.Amount != ExactDecimal.Parse("1250.00"))
            throw new InvalidOperationException($"Unexpected clearExact: {clearExact}");

        var clearUnfav = WacogInventoryCosting.BuildStorageFeeClearing(AbsorbPolicy, Amt("1250.00"), Amt("1275.00"), "variance_accepted");
        if (clearUnfav.Lines.Length != 3 || clearUnfav.DebitTotal.Amount != ExactDecimal.Parse("1275.00") ||
            clearUnfav.Lines[1].AccountRole != AccountingLedgerPolicy.RoleStorageFeeVariance ||
            clearUnfav.Lines[1].Side != AccountingLedgerPolicy.SideDebit ||
            clearUnfav.Lines[1].Amount.Amount != ExactDecimal.Parse("25.00"))
            throw new InvalidOperationException($"Unexpected clearUnfav: {clearUnfav}");

        var clearFav = WacogInventoryCosting.BuildStorageFeeClearing(AbsorbPolicy, Amt("1250.00"), Amt("1230.00"), "variance_accepted");
        if (clearFav.Lines.Length != 3 || clearFav.DebitTotal.Amount != ExactDecimal.Parse("1250.00") ||
            clearFav.Lines[1].AccountRole != AccountingLedgerPolicy.RoleStorageFeeVariance ||
            clearFav.Lines[1].Side != AccountingLedgerPolicy.SideCredit ||
            clearFav.Lines[1].Amount.Amount != ExactDecimal.Parse("20.00"))
            throw new InvalidOperationException($"Unexpected clearFav: {clearFav}");

        // Unapproved/disputed operator invoice match MUST NOT clear accrual to AP!
        AssertThrows(() => WacogInventoryCosting.BuildStorageFeeClearing(AbsorbPolicy, Amt("1250.00"), Amt("1275.00"), "disputed"),
            "accounting_match_not_approved");
        AssertThrows(() => WacogInventoryCosting.BuildStorageFeeClearing(AbsorbPolicy, Amt("1250.00"), Amt("1275.00"), "resolved_rejected"),
            "accounting_match_not_approved");

        // Unsupported policy refuses explicitly (zero silent defaults).
        AssertThrows(() => (AbsorbPolicy with { InventoryCostingMethod = "lifo_unknown" }).Validate(), "accounting_policy_invalid");

        Console.WriteLine("PASS D608 WACOG inventory costing, exact rational rounding, policy-split storage accruals & AP variance clearing checks.");
    }
}
