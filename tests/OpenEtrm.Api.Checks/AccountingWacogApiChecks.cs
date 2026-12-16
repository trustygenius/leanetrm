using OpenEtrm.Api;
using OpenEtrm.MarketData;

internal static class AccountingWacogApiChecks
{
    static void AssertThrows(Action action, string expectedCode)
    {
        try { action(); }
        catch (MarketDataException ex) when (ex.Code == expectedCode) { return; }
        throw new InvalidOperationException($"Expected MarketDataException({expectedCode}).");
    }

    public static void Run()
    {
        // Core accounting ledger owns core ledger/policy/period/journal codes ONLY (zero gas leakage).
        foreach (var code in new[] { "accounting_denied", "accounting_approval", "accounting_policy_required", "accounting_period_closed", "accounting_journal_unbalanced" })
            if (!AccountingLedgerStore.Owns(code))
                throw new InvalidOperationException($"Expected AccountingLedgerStore.Owns({code}) == true.");
        if (AccountingLedgerStore.Owns("wacog_insufficient_inventory") || AccountingLedgerStore.Owns("accounting_accrual_duplicate"))
            throw new InvalidOperationException("Core AccountingLedgerStore must not own gas-specific WACOG/accrual error codes.");

        foreach (var code in new[] { "accounting_book_conflict", "accounting_policy_stale", "accounting_period_stale", "accounting_request_conflict" })
            if (!AccountingLedgerStore.Conflict(code))
                throw new InvalidOperationException($"Expected AccountingLedgerStore.Conflict({code}) == true.");

        // Gas WACOG & storage accrual store owns its product-module error codes.
        foreach (var code in new[] { "wacog_insufficient_inventory", "wacog_rounding_zero_relief", "accounting_accrual_duplicate", "accounting_match_not_approved" })
            if (!GasWacogAccountingStore.Owns(code))
                throw new InvalidOperationException($"Expected GasWacogAccountingStore.Owns({code}) == true.");
        foreach (var code in new[] { "accounting_accrual_duplicate", "accounting_accrual_already_cleared", "wacog_pool_conflict", "wacog_stale", "wacog_source_already_costed" })
            if (!GasWacogAccountingStore.Conflict(code))
                throw new InvalidOperationException($"Expected GasWacogAccountingStore.Conflict({code}) == true.");

        var m = AccountingLedgerStore.RequireMonth("2026-02-01");
        if (m != new DateOnly(2026, 2, 1))
            throw new InvalidOperationException($"Unexpected month: {m}");
        AssertThrows(() => AccountingLedgerStore.RequireMonth("2026-02-15"), "accounting_input");
        AssertThrows(() => AccountingLedgerStore.RequireWorking(new FuturesReadRequest(Guid.NewGuid(), "trading_workspace_v1", "retained", Guid.NewGuid())), "historical_read_only");

        Console.WriteLine("PASS D608 AccountingLedgerStore (core) and GasWacogAccountingStore (gas) API contract checks.");
    }
}
