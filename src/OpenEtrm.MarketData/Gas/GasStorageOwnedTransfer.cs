using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Gas;

/// <summary>Direction of a commercial storage day transferred into Owned Gas Holdings (D605).</summary>
public enum GasStorageOwnedTransferDirection
{
    Injection,
    Withdrawal
}

/// <summary>
/// Exact, zero-division working-gas title quantities derived from a reconciled completed storage day (D605).
/// On injection: <c>NetWorkingGasQuantity + FuelShrinkageQuantity == GrossQuantity == injection</c>.
/// On withdrawal: <c>NetWorkingGasQuantity + FuelShrinkageQuantity == GrossQuantity == opening - closing</c>,
/// where <c>NetWorkingGasQuantity == withdrawal</c> and <c>FuelShrinkageQuantity == (opening - closing) - withdrawal</c>.
/// </summary>
public sealed record GasStorageOwnedTransferQuantities(
    int GasDayOrdinal,
    DateOnly GasDay,
    GasStorageOwnedTransferDirection Direction,
    Quantity GrossQuantity,
    Quantity NetWorkingGasQuantity,
    Quantity FuelShrinkageQuantity,
    ExactQuantity DayOpeningInventory,
    ExactQuantity DayClosingInventory);

/// <summary>
/// Pure working-gas title derivation and lot-capacity guards bridging reconciled commercial gas storage
/// actuals (D600) to Owned Gas Holdings (D605). Never divides by <c>(1 - withdrawalFuel)</c>, never rounds,
/// never transfers from breached or uncompleted actuals, and never permits negative working-gas stock.
/// </summary>
public static class GasStorageOwnedTransfer
{
    public const string OriginPolicy = "gas_storage_injection_v1";
    private static readonly ExactDecimal MinusOne = ExactDecimal.Parse("-1");

    public static string DirectionWire(GasStorageOwnedTransferDirection direction) => direction switch
    {
        GasStorageOwnedTransferDirection.Injection => "injection",
        GasStorageOwnedTransferDirection.Withdrawal => "withdrawal",
        _ => throw new MarketDataException("gas_storage_input", "Unsupported working-gas transfer direction.")
    };

    private static string ExceptionLabel(string code) => code switch
    {
        "direction" => "simultaneous injection and withdrawal",
        "opening_outside_bands" => "opening inventory outside capacity range",
        "ratchet" => "daily ratchet limit exceeded",
        "inventory" => "reported closing outside capacity range",
        "calculated_inventory" => "calculated closing outside capacity range",
        "balance" => "reported closing differs from fuel-adjusted balance",
        "terminal" => "final closing outside terminal inventory range",
        _ => "statement balance exception"
    };

    /// <summary>
    /// Validates the breach-free actuals prefix <c>0 .. ordinal</c> and derives exact working-gas and in-kind fuel
    /// quantities for <paramref name="ordinal"/> without division or rounding.
    /// </summary>
    public static GasStorageOwnedTransferQuantities DeriveDay(
        GasStorageEntitlement entitlement,
        GasStorageState contractOpening,
        GasStorageTerminal terminal,
        ImmutableArray<GasStorageContractDay> contractDays,
        GasStorageActualsRecord actuals,
        int ordinal,
        DateTimeOffset asOf)
    {
        GasStoragePlans.ValidateEntitlement(entitlement);
        GasStoragePlans.ValidateTerminal(entitlement, terminal);
        if (contractOpening is null || contractOpening.Inventory is null ||
            contractOpening.Inventory.Specification != entitlement.Quantity)
        {
            throw new MarketDataException("gas_storage_terms", "Supply the contract opening inventory in the contract quantity.");
        }
        if (contractDays.IsDefaultOrEmpty || contractDays.Any(d => d is null || d.GasDay is null))
            throw new MarketDataException("gas_storage_terms", "Supply a nonempty ordered schedule of contract gas days.");
        var unit = entitlement.Quantity;
        var zero = new Quantity(default, unit);
        GasStoragePlans.ValidateGrid([.. contractDays.Select(d => new GasStorageDay(d.GasDay, zero, zero))]);

        if (actuals is null || actuals.Days.IsDefaultOrEmpty)
            throw new MarketDataException("gas_storage_actuals_missing", "Record operator actuals before transferring working-gas title.");
        if (ordinal < 0 || ordinal >= contractDays.Length || ordinal >= actuals.Days.Length)
            throw new MarketDataException("gas_storage_statement", "Select a completed gas day covered by the operator statement.");
        if (contractDays[ordinal].GasDay.End > asOf)
            throw new MarketDataException("gas_storage_statement", "Only completed gas days can transfer working-gas title to Owned Gas Holdings.");
        if (actuals.Opening.Specification != unit || GasStoragePlans.Compare(actuals.Opening, contractOpening.Inventory) != 0)
            throw new MarketDataException("gas_storage_actuals_breach", "Operator actuals opening inventory does not match the booked contract.");

        var balance = contractOpening.Inventory;
        ExactQuantity dayOpening = balance;
        GasStorageActualDay target = null!;
        for (var i = 0; i <= ordinal; i++)
        {
            var actual = actuals.Days[i];
            if (actual is null || actual.GasDay != contractDays[i].GasDay)
                throw new MarketDataException("gas_storage_actuals_breach", "Operator actuals gas days do not match the booked contract schedule.");
            var observed = GasStoragePlans.Observe(
                entitlement,
                balance,
                new GasStorageDay(actual.GasDay, actual.Injection, actual.Withdrawal),
                actual.Closing,
                finalTarget: i == contractDays.Length - 1 ? terminal : null);
            if (!observed.Exceptions.IsEmpty)
            {
                throw new MarketDataException("gas_storage_actuals_breach",
                    $"Resolve statement exceptions through {actual.GasDay.OperatingDate:yyyy-MM-dd} before transferring working-gas title ({string.Join("; ", observed.Exceptions.Select(ExceptionLabel))}).");
            }
            if (i == ordinal)
            {
                dayOpening = balance;
                target = actual;
            }
            balance = actual.Closing;
        }

        var inj = target.Injection.Amount;
        var wdr = target.Withdrawal.Amount;
        if (inj.CompareTo(default) == 0 && wdr.CompareTo(default) == 0)
        {
            throw new MarketDataException("gas_storage_owned_idle_day",
                $"Gas day {target.GasDay.OperatingDate:yyyy-MM-dd} is idle with zero injection and zero withdrawal.");
        }

        if (inj.CompareTo(default) > 0)
        {
            // Net working gas entering the cavern is exact (closing - opening) == injection * (1 - injectionFuel).
            var netExact = target.Closing.Add(dayOpening.Scale(MinusOne));
            var grossExact = ExactQuantity.FromQuantity(target.Injection);
            var fuelExact = grossExact.Add(netExact.Scale(MinusOne));
            var netQty = netExact.ToQuantity();
            var fuelQty = fuelExact.ToQuantity();
            if (netQty.Amount.CompareTo(default) <= 0 || fuelQty.Amount.CompareTo(default) < 0)
                throw new MarketDataException("gas_storage_actuals_breach", "Injection working-gas balance is incoherent.");

            return new GasStorageOwnedTransferQuantities(
                ordinal,
                target.GasDay.OperatingDate,
                GasStorageOwnedTransferDirection.Injection,
                target.Injection,
                netQty,
                fuelQty,
                dayOpening,
                target.Closing);
        }
        else
        {
            // Exact zero-division withdrawal algebra:
            // Because (opening - closing) * (1 - withdrawalFuel) == withdrawal passed Observe above,
            // grossDraw = opening - closing and fuelShrinkage = grossDraw - withdrawal are exact finite decimals.
            var grossExact = dayOpening.Add(target.Closing.Scale(MinusOne));
            var netExact = ExactQuantity.FromQuantity(target.Withdrawal);
            var fuelExact = grossExact.Add(netExact.Scale(MinusOne));
            var grossQty = grossExact.ToQuantity();
            var fuelQty = fuelExact.ToQuantity();
            if (grossQty.Amount.CompareTo(default) <= 0 || fuelQty.Amount.CompareTo(default) < 0)
                throw new MarketDataException("gas_storage_actuals_breach", "Withdrawal working-gas balance is incoherent.");

            return new GasStorageOwnedTransferQuantities(
                ordinal,
                target.GasDay.OperatingDate,
                GasStorageOwnedTransferDirection.Withdrawal,
                grossQty,
                target.Withdrawal,
                fuelQty,
                dayOpening,
                target.Closing);
        }
    }

    /// <summary>Verifies that a selected Owned Gas Holdings lot has sufficient unreserved stock to cover gross withdrawal draw.</summary>
    public static void RequireWithdrawalLotCapacity(Quantity availableLotStock, Quantity grossDraw)
    {
        if (availableLotStock is null || grossDraw is null || availableLotStock.Specification != grossDraw.Specification)
            throw new MarketDataException("gas_storage_owned_lot", "Selected working-gas lot must use the contract quantity specification.");
        if (grossDraw.Amount.CompareTo(default) <= 0)
            throw new MarketDataException("gas_storage_input", "Gross working-gas draw must be strictly positive.");
        if (availableLotStock.Amount.CompareTo(grossDraw.Amount) < 0)
        {
            throw new MarketDataException("gas_storage_owned_stock_capacity",
                $"Selected working-gas lot has only {availableLotStock.Amount} available, which is less than the required gross withdrawal draw of {grossDraw.Amount}.");
        }
    }
}
