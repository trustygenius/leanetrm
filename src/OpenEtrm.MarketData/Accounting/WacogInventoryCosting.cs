using System.Collections.Immutable;
using System.Numerics;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Accounting;

// Shared book-scoped WACOG inventory costing, storage fee accrual, and balanced double-entry
// journal proposal contracts (D608). Zero commodity switches and zero silent policy defaults:
// every costing, fee, fuel, accrual and rounding election must be explicitly supplied.
public static class AccountingLedgerPolicy
{
    public const string CostingWacogMovingAverage = "wacog_moving_average_v1";
    public const string CostingSpecificId = "specific_identification_v1";

    public const string FeeExpenseAsIncurred = "expense_as_incurred_v1";
    public const string FeeCapitalizeIntoInventory = "capitalize_into_inventory_v1";
    public const string WithdrawalFeeCogs = "cogs_on_withdrawal_v1";

    public const string FuelAbsorbIntoWacog = "absorb_into_remaining_wacog_v1";
    public const string FuelExpenseAsIncurred = "expense_as_incurred_v1";

    public const string AccrualClearOnMatchedInvoice = "clear_on_matched_invoice_v1";
    public const string RoundingHalfToEvenMinorUnits = "half_to_even_minor_units_v1";

    public const string RoleInventoryAsset = "inventory_asset";
    public const string RoleCogsExpense = "cogs_expense";
    public const string RoleStorageFeeExpense = "storage_fee_expense";
    public const string RoleStorageFeeVariance = "storage_fee_variance";
    public const string RoleUnbilledAccrualLiability = "unbilled_accrual_liability";
    public const string RoleAccountsPayable = "accounts_payable";
    public const string RoleInventoryClearingPayable = "inventory_clearing_payable";
    public const string RoleFuelLossExpense = "fuel_loss_expense";

    public const string SideDebit = "debit";
    public const string SideCredit = "credit";
}

public sealed record AccountingBookPolicy(
    string InventoryCostingMethod,
    string StorageCapacityFeePolicy,
    string InjectionFeePolicy,
    string WithdrawalFeePolicy,
    string FuelShrinkagePolicy,
    string AccrualReversalPolicy,
    string RoundingPolicy,
    ReferenceKey Currency,
    int MinorUnits)
{
    public CashRoundingConvention RoundingConvention
    {
        get
        {
            if (MinorUnits is < 0 or > 6)
                throw new MarketDataException("accounting_policy_invalid", "Minor units must be between 0 and 6.");
            var increment = ExactDecimal.Parse(MinorUnits == 0 ? "1" : "0." + new string('0', MinorUnits - 1) + "1");
            return new CashRoundingConvention(Currency, increment, CashTieRule.ToEven, CashRoundingStage.PaymentTotal);
        }
    }

    public void Validate()
    {
        Money.RequireKey(Currency);
        if (MinorUnits is < 0 or > 6)
            throw new MarketDataException("accounting_policy_invalid", "Minor units must be between 0 and 6.");
        if (InventoryCostingMethod is not (AccountingLedgerPolicy.CostingWacogMovingAverage or AccountingLedgerPolicy.CostingSpecificId))
            throw new MarketDataException("accounting_policy_invalid", "Choose a supported inventory costing method.");
        if (StorageCapacityFeePolicy is not (AccountingLedgerPolicy.FeeExpenseAsIncurred or AccountingLedgerPolicy.FeeCapitalizeIntoInventory))
            throw new MarketDataException("accounting_policy_invalid", "Choose a supported storage capacity fee policy.");
        if (InjectionFeePolicy is not (AccountingLedgerPolicy.FeeCapitalizeIntoInventory or AccountingLedgerPolicy.FeeExpenseAsIncurred))
            throw new MarketDataException("accounting_policy_invalid", "Choose a supported injection fee policy.");
        if (WithdrawalFeePolicy is not (AccountingLedgerPolicy.FeeExpenseAsIncurred or AccountingLedgerPolicy.WithdrawalFeeCogs))
            throw new MarketDataException("accounting_policy_invalid", "Choose a supported withdrawal fee policy.");
        if (FuelShrinkagePolicy is not (AccountingLedgerPolicy.FuelAbsorbIntoWacog or AccountingLedgerPolicy.FuelExpenseAsIncurred))
            throw new MarketDataException("accounting_policy_invalid", "Choose a supported fuel shrinkage policy.");
        if (AccrualReversalPolicy != AccountingLedgerPolicy.AccrualClearOnMatchedInvoice)
            throw new MarketDataException("accounting_policy_invalid", "Choose a supported accrual reversal policy.");
        if (RoundingPolicy != AccountingLedgerPolicy.RoundingHalfToEvenMinorUnits)
            throw new MarketDataException("accounting_policy_invalid", "Choose a supported rounding policy.");
    }
}

public sealed record JournalLineProposal(string AccountRole, string Side, Money Amount, string Memo);

public sealed record JournalBatchProposal(
    string Purpose,
    ImmutableArray<JournalLineProposal> Lines,
    Money DebitTotal,
    Money CreditTotal);

public sealed record WacogPoolState(ExactDecimal Quantity, Money CostPool)
{
    static readonly BigInteger UnitScaleFactor = BigInteger.Pow(10, 6);
    static readonly BigInteger UnitWorkingDivisor = ExactDecimal.WorkingScale / UnitScaleFactor;

    // 6-decimal-place moving-average unit WACOG rounded half-to-even in one exact rational step,
    // matching SQL accounting.round_ratio_half_to_even(cost_pool_after, quantity_after, 6) bit-for-bit.
    public ExactDecimal? UnitWacog => Quantity.CompareTo(default) > 0
        ? ExactDecimal.FromScaled(IntegerRounding.RoundQuotient(
            CostPool.Amount.ScaledValue * UnitScaleFactor,
            Quantity.ScaledValue,
            MidpointRounding.ToEven) * UnitWorkingDivisor)
        : null;
}

public sealed record WacogEventResult(
    string EventKind,
    WacogPoolState Before,
    WacogPoolState After,
    Money CapitalizedInventoryCost,
    Money ExpensedFuelCost,
    Money ExpensedFeeCost,
    Money RelievedCogsCost,
    JournalBatchProposal Journal);

public static class WacogInventoryCosting
{
    static Money Zero(ReferenceKey currency) => new(default, currency);

    // Exact rational half-to-even rounding of (total * numerator / denominator) to book currency minor units
    // with ZERO intermediate division rounding, matching SQL accounting.round_ratio_half_to_even bit-for-bit.
    static Money RoundFractionOfMoney(Money total, ExactDecimal numerator, ExactDecimal denominator, AccountingBookPolicy policy)
    {
        var minorFactor = BigInteger.Pow(10, policy.MinorUnits);
        var roundedMinor = IntegerRounding.RoundQuotient(
            total.Amount.ScaledValue * numerator.ScaledValue * minorFactor,
            denominator.ScaledValue * ExactDecimal.WorkingScale,
            MidpointRounding.ToEven);
        var unitScale = ExactDecimal.WorkingScale / minorFactor;
        return new Money(ExactDecimal.FromScaled(roundedMinor * unitScale), policy.Currency);
    }

    static Money MinorIncrement(AccountingBookPolicy policy) =>
        new(policy.RoundingConvention.Increment, policy.Currency);

    static void RequireMinorScale(Money money, AccountingBookPolicy policy, string errCode)
    {
        if (money.Currency != policy.Currency)
            throw new MarketDataException("accounting_currency_mismatch", "Cost currency must match the accounting book currency.");
        var rounded = money.Round(policy.RoundingConvention, CashRoundingStage.PaymentTotal);
        if (rounded.Amount != money.Amount)
            throw new MarketDataException(errCode, "Monetary input must be representable in the book currency minor units.");
    }

    static void ValidatePoolState(WacogPoolState before, AccountingBookPolicy policy)
    {
        if (before.CostPool.Currency != policy.Currency)
            throw new MarketDataException("accounting_currency_mismatch", "Pool currency must match book policy currency.");
        if (before.Quantity.CompareTo(default) < 0 || before.CostPool.Amount.CompareTo(default) < 0)
            throw new MarketDataException("wacog_input", "WACOG pool quantity and cost pool must be non-negative.");
        RequireMinorScale(before.CostPool, policy, "wacog_input");
    }

    public static JournalBatchProposal BuildBalancedJournal(
        string purpose,
        ReferenceKey currency,
        IEnumerable<JournalLineProposal> rawLines)
    {
        var lines = rawLines.Where(l => l.Amount.Amount.CompareTo(default) != 0).ToImmutableArray();
        if (lines.Length < 2)
            throw new MarketDataException("accounting_journal_unbalanced", "A posted journal batch must have at least two non-zero lines.");
        var zero = Zero(currency);
        var debit = zero;
        var credit = zero;
        foreach (var line in lines)
        {
            if (line.Amount.Currency != currency)
                throw new MarketDataException("accounting_currency_mismatch", "Every journal line must use the book currency.");
            if (line.Amount.Amount.CompareTo(default) <= 0)
                throw new MarketDataException("accounting_journal_unbalanced", "Journal line amounts must be strictly positive.");
            if (line.Side == AccountingLedgerPolicy.SideDebit) debit = debit.Add(line.Amount);
            else if (line.Side == AccountingLedgerPolicy.SideCredit) credit = credit.Add(line.Amount);
            else throw new MarketDataException("accounting_journal_unbalanced", "Journal line side must be debit or credit.");
        }
        if (debit.Amount != credit.Amount || debit.Amount.CompareTo(default) <= 0)
            throw new MarketDataException("accounting_journal_unbalanced", "Journal batch debits must equal credits and be strictly positive.");
        return new JournalBatchProposal(purpose, lines, debit, credit);
    }

    public static WacogEventResult ApplyOpeningCost(
        WacogPoolState before,
        AccountingBookPolicy policy,
        ExactDecimal quantity,
        Money openingCost)
    {
        policy.Validate();
        if (policy.InventoryCostingMethod != AccountingLedgerPolicy.CostingWacogMovingAverage)
            throw new MarketDataException("accounting_policy_invalid", "WACOG cost pool requires wacog_moving_average_v1.");
        ValidatePoolState(before, policy);
        if (quantity.CompareTo(default) <= 0 || openingCost.Amount.CompareTo(default) <= 0)
            throw new MarketDataException("wacog_input", "Opening inventory quantity and cost must be strictly positive.");
        RequireMinorScale(openingCost, policy, "wacog_input");

        var after = new WacogPoolState(before.Quantity + quantity, before.CostPool.Add(openingCost));
        var zero = Zero(policy.Currency);
        var journal = BuildBalancedJournal("wacog_opening_cost", policy.Currency,
        [
            new(AccountingLedgerPolicy.RoleInventoryAsset, AccountingLedgerPolicy.SideDebit, openingCost, "Capitalize opening working-gas inventory"),
            new(AccountingLedgerPolicy.RoleInventoryClearingPayable, AccountingLedgerPolicy.SideCredit, openingCost, "Opening working-gas inventory clearing")
        ]);
        return new("opening_cost", before, after, openingCost, zero, zero, zero, journal);
    }

    public static WacogEventResult ApplyInjection(
        WacogPoolState before,
        AccountingBookPolicy policy,
        ExactDecimal grossQuantity,
        ExactDecimal netQuantity,
        ExactDecimal fuelQuantity,
        Money commodityCost,
        Money inboundTransportCost,
        Money injectionFeeCost)
    {
        policy.Validate();
        if (policy.InventoryCostingMethod != AccountingLedgerPolicy.CostingWacogMovingAverage)
            throw new MarketDataException("accounting_policy_invalid", "WACOG cost pool requires wacog_moving_average_v1.");
        ValidatePoolState(before, policy);
        if (grossQuantity.CompareTo(default) <= 0 || netQuantity.CompareTo(default) <= 0 || fuelQuantity.CompareTo(default) < 0 ||
            netQuantity + fuelQuantity != grossQuantity)
            throw new MarketDataException("wacog_input", "Injection gross, net and fuel quantities must conserve gross = net + fuel.");
        if (commodityCost.Amount.CompareTo(default) < 0 || inboundTransportCost.Amount.CompareTo(default) < 0 || injectionFeeCost.Amount.CompareTo(default) < 0)
            throw new MarketDataException("wacog_input", "Injection cost components must be non-negative.");
        RequireMinorScale(commodityCost, policy, "wacog_input");
        RequireMinorScale(inboundTransportCost, policy, "wacog_input");
        RequireMinorScale(injectionFeeCost, policy, "wacog_input");

        var totalClearing = commodityCost.Add(inboundTransportCost).Add(injectionFeeCost);
        if (totalClearing.Amount.CompareTo(default) <= 0)
            throw new MarketDataException("wacog_input", "Total injection cost must be strictly positive.");

        var zero = Zero(policy.Currency);
        var capFee = policy.InjectionFeePolicy == AccountingLedgerPolicy.FeeCapitalizeIntoInventory ? injectionFeeCost : zero;
        var expFee = policy.InjectionFeePolicy == AccountingLedgerPolicy.FeeExpenseAsIncurred ? injectionFeeCost : zero;

        var gasAndTransport = commodityCost.Add(inboundTransportCost);
        Money expFuel = policy.FuelShrinkagePolicy == AccountingLedgerPolicy.FuelExpenseAsIncurred && fuelQuantity.CompareTo(default) > 0
            ? RoundFractionOfMoney(gasAndTransport, fuelQuantity, grossQuantity, policy)
            : zero;

        var capitalized = gasAndTransport.Subtract(expFuel).Add(capFee);
        if (capitalized.Amount.CompareTo(default) <= 0)
            throw new MarketDataException("wacog_input", "Injection capitalization must leave strictly positive capitalized inventory cost.");

        var after = new WacogPoolState(before.Quantity + netQuantity, before.CostPool.Add(capitalized));

        var journal = BuildBalancedJournal("wacog_injection", policy.Currency,
        [
            new(AccountingLedgerPolicy.RoleInventoryAsset, AccountingLedgerPolicy.SideDebit, capitalized, "Capitalize injected working gas into WACOG pool"),
            new(AccountingLedgerPolicy.RoleFuelLossExpense, AccountingLedgerPolicy.SideDebit, expFuel, "In-kind injection fuel shrinkage expense"),
            new(AccountingLedgerPolicy.RoleStorageFeeExpense, AccountingLedgerPolicy.SideDebit, expFee, "Storage injection fee expense"),
            new(AccountingLedgerPolicy.RoleInventoryClearingPayable, AccountingLedgerPolicy.SideCredit, totalClearing, "Working-gas purchase, transport and injection clearing")
        ]);

        return new("injection_capitalization", before, after, capitalized, expFuel, expFee, zero, journal);
    }

    public static WacogEventResult ApplyWithdrawal(
        WacogPoolState before,
        AccountingBookPolicy policy,
        ExactDecimal grossQuantity,
        ExactDecimal netQuantity,
        ExactDecimal fuelQuantity)
    {
        policy.Validate();
        if (policy.InventoryCostingMethod != AccountingLedgerPolicy.CostingWacogMovingAverage)
            throw new MarketDataException("accounting_policy_invalid", "WACOG cost pool requires wacog_moving_average_v1.");
        ValidatePoolState(before, policy);
        if (grossQuantity.CompareTo(default) <= 0 || netQuantity.CompareTo(default) <= 0 || fuelQuantity.CompareTo(default) < 0 ||
            netQuantity + fuelQuantity != grossQuantity)
            throw new MarketDataException("wacog_input", "Withdrawal gross, net and fuel quantities must conserve gross = net + fuel.");
        if (before.Quantity.CompareTo(grossQuantity) < 0)
            throw new MarketDataException("wacog_insufficient_inventory", "Withdrawal quantity exceeds available WACOG pool quantity.");
        if (before.CostPool.Amount.CompareTo(default) <= 0)
            throw new MarketDataException("wacog_insufficient_inventory", "WACOG pool has zero remaining cost basis to relieve.");

        var zero = Zero(policy.Currency);
        // Full exhaustion relieves 100% of remaining cost pool with zero penny drift.
        Money totalRelieved;
        if (grossQuantity == before.Quantity)
        {
            totalRelieved = before.CostPool;
        }
        else
        {
            totalRelieved = RoundFractionOfMoney(before.CostPool, grossQuantity, before.Quantity, policy);
            if (totalRelieved.Amount.CompareTo(default) <= 0)
                throw new MarketDataException("wacog_rounding_zero_relief", "Partial withdrawal cost relief rounds to zero minor units.");
            var minorInc = MinorIncrement(policy);
            if (totalRelieved.Amount.CompareTo(before.CostPool.Amount) >= 0)
            {
                if (before.CostPool.Amount.CompareTo(minorInc.Amount) <= 0)
                    throw new MarketDataException("wacog_insufficient_inventory", "Remaining WACOG cost pool cannot preserve carrying basis for positive remaining inventory.");
                totalRelieved = before.CostPool.Subtract(minorInc);
            }
        }

        Money expFuel = policy.FuelShrinkagePolicy == AccountingLedgerPolicy.FuelExpenseAsIncurred && fuelQuantity.CompareTo(default) > 0
            ? RoundFractionOfMoney(totalRelieved, fuelQuantity, grossQuantity, policy)
            : zero;

        var cogs = totalRelieved.Subtract(expFuel);
        var after = new WacogPoolState(before.Quantity - grossQuantity, before.CostPool.Subtract(totalRelieved));

        var journal = BuildBalancedJournal("wacog_withdrawal", policy.Currency,
        [
            new(AccountingLedgerPolicy.RoleCogsExpense, AccountingLedgerPolicy.SideDebit, cogs, "Relieve moving-average WACOG to COGS on withdrawal"),
            new(AccountingLedgerPolicy.RoleFuelLossExpense, AccountingLedgerPolicy.SideDebit, expFuel, "In-kind withdrawal fuel shrinkage expense"),
            new(AccountingLedgerPolicy.RoleInventoryAsset, AccountingLedgerPolicy.SideCredit, totalRelieved, "Reduce working-gas inventory carrying cost")
        ]);

        return new("withdrawal_cogs", before, after, zero, expFuel, zero, cogs, journal);
    }

    public static JournalBatchProposal BuildStorageFeeAccrual(
        AccountingBookPolicy policy,
        Money capacityFee,
        Money injectionFee,
        Money bookedInjectionFeeClearing,
        Money withdrawalFee)
    {
        policy.Validate();
        RequireMinorScale(capacityFee, policy, "accounting_accrual_input");
        RequireMinorScale(injectionFee, policy, "accounting_accrual_input");
        RequireMinorScale(bookedInjectionFeeClearing, policy, "accounting_accrual_input");
        RequireMinorScale(withdrawalFee, policy, "accounting_accrual_input");
        if (capacityFee.Amount.CompareTo(default) < 0 || injectionFee.Amount.CompareTo(default) < 0 ||
            bookedInjectionFeeClearing.Amount.CompareTo(default) < 0 || withdrawalFee.Amount.CompareTo(default) < 0)
            throw new MarketDataException("accounting_accrual_input", "Accrued storage fee components must be non-negative.");

        var total = capacityFee.Add(injectionFee).Add(withdrawalFee);
        if (total.Amount.CompareTo(default) <= 0)
            throw new MarketDataException("accounting_accrual_input", "Total accrued storage fee must be strictly positive.");

        var lines = new List<JournalLineProposal>();
        if (capacityFee.Amount.CompareTo(default) > 0)
        {
            if (policy.StorageCapacityFeePolicy != AccountingLedgerPolicy.FeeExpenseAsIncurred)
                throw new MarketDataException("accounting_policy_invalid", "Month-end storage capacity fee accrual requires expense_as_incurred_v1.");
            lines.Add(new(AccountingLedgerPolicy.RoleStorageFeeExpense, AccountingLedgerPolicy.SideDebit, capacityFee, "Accrue unbilled monthly storage capacity demand fee"));
        }
        if (injectionFee.Amount.CompareTo(default) > 0)
        {
            if (bookedInjectionFeeClearing.Amount.CompareTo(injectionFee.Amount) > 0)
                throw new MarketDataException("accounting_accrual_input", "Booked WACOG injection fees exceed settled monthly injection fees.");
            if (policy.InjectionFeePolicy == AccountingLedgerPolicy.FeeCapitalizeIntoInventory)
            {
                if (bookedInjectionFeeClearing.Amount != injectionFee.Amount)
                    throw new MarketDataException("accounting_policy_invalid", "Capitalized injection fees must match WACOG injection fee clearing before month-end accrual.");
                lines.Add(new(AccountingLedgerPolicy.RoleInventoryClearingPayable, AccountingLedgerPolicy.SideDebit, injectionFee, "Reclassify capitalized storage injection fees to unbilled operator accrual"));
            }
            else
            {
                if (bookedInjectionFeeClearing.Amount.CompareTo(default) > 0)
                    lines.Add(new(AccountingLedgerPolicy.RoleInventoryClearingPayable, AccountingLedgerPolicy.SideDebit, bookedInjectionFeeClearing, "Reclassify booked storage injection fees to unbilled operator accrual"));
                var unbooked = injectionFee.Subtract(bookedInjectionFeeClearing);
                if (unbooked.Amount.CompareTo(default) > 0)
                    lines.Add(new(AccountingLedgerPolicy.RoleStorageFeeExpense, AccountingLedgerPolicy.SideDebit, unbooked, "Accrue unbilled monthly storage injection fees"));
            }
        }
        if (withdrawalFee.Amount.CompareTo(default) > 0)
        {
            var wdRole = policy.WithdrawalFeePolicy == AccountingLedgerPolicy.WithdrawalFeeCogs
                ? AccountingLedgerPolicy.RoleCogsExpense
                : AccountingLedgerPolicy.RoleStorageFeeExpense;
            lines.Add(new(wdRole, AccountingLedgerPolicy.SideDebit, withdrawalFee, "Accrue unbilled monthly storage withdrawal fees"));
        }

        lines.Add(new(AccountingLedgerPolicy.RoleUnbilledAccrualLiability, AccountingLedgerPolicy.SideCredit, total, "Unbilled storage service fee accrual liability"));
        return BuildBalancedJournal("storage_fee_accrual", policy.Currency, lines);
    }

    public static JournalBatchProposal BuildStorageFeeClearing(
        AccountingBookPolicy policy,
        Money accruedAmount,
        Money invoicedPayableAmount,
        string matchStatus)
    {
        policy.Validate();
        if (matchStatus is not ("matched" or "variance_accepted"))
            throw new MarketDataException("accounting_match_not_approved", "Operator invoice match must be matched or variance_accepted before clearing accrual to AP.");
        if (accruedAmount.Amount.CompareTo(default) <= 0 || invoicedPayableAmount.Amount.CompareTo(default) <= 0)
            throw new MarketDataException("accounting_accrual_input", "Accrued and invoiced payable amounts must be strictly positive.");
        RequireMinorScale(accruedAmount, policy, "accounting_accrual_input");
        RequireMinorScale(invoicedPayableAmount, policy, "accounting_accrual_input");

        var variance = invoicedPayableAmount.Subtract(accruedAmount);
        var lines = new List<JournalLineProposal>
        {
            new(AccountingLedgerPolicy.RoleUnbilledAccrualLiability, AccountingLedgerPolicy.SideDebit, accruedAmount, "Clear month-end unbilled storage fee accrual")
        };
        if (variance.Amount.CompareTo(default) > 0)
        {
            lines.Add(new(AccountingLedgerPolicy.RoleStorageFeeVariance, AccountingLedgerPolicy.SideDebit, variance, "Unfavorable accepted operator invoice fee variance"));
        }
        else if (variance.Amount.CompareTo(default) < 0)
        {
            var favorable = new Money(ExactDecimal.Parse("0") - variance.Amount, policy.Currency);
            lines.Add(new(AccountingLedgerPolicy.RoleStorageFeeVariance, AccountingLedgerPolicy.SideCredit, favorable, "Favorable accepted operator invoice fee variance"));
        }
        lines.Add(new(AccountingLedgerPolicy.RoleAccountsPayable, AccountingLedgerPolicy.SideCredit, invoicedPayableAmount, "Recognize matched operator storage invoice payable"));
        return BuildBalancedJournal("storage_fee_ap_clearing", policy.Currency, lines);
    }
}
