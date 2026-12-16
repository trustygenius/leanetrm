using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Settlement;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.Api;

// Physical gas P46 counterparty statement source (D515 / D606): reads visible gas trades, their admitted agreements and
// issued monthly bills through GasBillStore.
public sealed class PhysicalGasSettlementStatementSource(GasBillStore bills) : ISettlementStatementProductSource
{
    static int Int(JsonElement row, string name) => int.Parse(row.Text(name), CultureInfo.InvariantCulture);
    static DateOnly MonthOf(DateOnly day) => new(day.Year, day.Month, 1);

    public string ProductCode => SettlementTermsPolicy.PhysicalGas;

    public async Task<SettlementStatementProductBatch> LoadAsync(NpgsqlConnection c, Guid catalog, Guid context, DateTimeOffset asOf,
        DateOnly month, Guid? entity, Guid? party, CancellationToken ct)
    {
        object Optional(Guid? id) => id is { } value ? value : DBNull.Value;
        var data = await LifecycleNative.Read(c, "SELECT security.read_settlement_gas_trades($1,$2,$3,$4,$5::uuid,$6::uuid)::text", ct,
            catalog, context, asOf, month, Optional(entity), Optional(party));
        var rawTrades = data.GetProperty("trades").EnumerateArray().ToArray();
        var trades = ImmutableArray.CreateBuilder<(Guid Entity, Guid Party, StatementTradeMonth Month)>();
        foreach (var row in rawTrades)
        {
            var trade = row.Id("trade_id");
            var inputs = await bills.Load(c, trade, context, asOf, ct);
            var monthBills = inputs.Documents.Where(b => DateWorkspace.Date(b.Text("month")) == month).ToArray();
            var active = inputs.Expected.Any(e => MonthOf(e.Day) == month) || monthBills.Length > 0 || inputs.LaterMonths.Contains(month)
                || inputs.Determinations.Any(d => MonthOf(DateWorkspace.Date(d.Text("day"))) == month);
            if (!active) continue;
            var (state, refusal, _) = GasBillStore.MonthState(inputs, month);
            var agreements = row.GetProperty("determinations").EnumerateArray().ToDictionary(d => d.Id("id"), d => d.OptionalText("agreement_code"));
            var determinations = inputs.Determinations.ToDictionary(d => d.Id("id"));
            var lines = monthBills.SelectMany(b => b.GetProperty("lines").EnumerateArray().Select(l =>
            {
                var d = determinations[l.Id("determination_id")];
                var ordinal = Int(b, "ordinal");
                return new StatementLineFact(trade, b.Id("id"), ordinal, d.Id("id"), Int(d, "direction") == 1 ? GasBillDirection.Receive : GasBillDirection.Pay,
                    d.GetProperty("due_at").GetDateTimeOffset(),
                    new Money(ExactDecimal.Parse(l.Text("amount")), new(new(d.Id("reference_catalog_id"), d.Id("reference_revision_id")), d.Text("currency_code"))),
                    agreements.TryGetValue(d.Id("id"), out var code) ? code : throw new MarketDataException("settlement_statement_input", "A documented determination is outside the statement month."),
                    SettlementTermsPolicy.PhysicalGas, ordinal == 1 ? "Monthly bill" : $"Adjustment note {ordinal - 1}");
            }));
            var uncovered = inputs.Payments.Where(p => p.OptionalText("reason") is not null)
                .Select(p => new UncoveredPayment(trade, Int(p, "slot"), p.Text("code"), p.Text("reason")));
            trades.Add((row.Id("legal_entity_id"), row.Id("counterparty_id"),
                new(trade, row.OptionalText("agreement_code"), state, refusal, [.. lines], [.. uncovered], SettlementTermsPolicy.PhysicalGas)));
        }
        return SettlementStatementStore.BatchFromNative(rawTrades.Length, trades.ToImmutable(), data);
    }
}

// Commercial gas storage P46 counterparty statement source (D606): reads visible gas storage contracts overlapping the
// delivery month, their admitted agreements and posted D600/D601 monthly settlement revisions.
public sealed class GasStorageSettlementStatementSource : ISettlementStatementProductSource
{
    public const string Product = "gas_storage";

    static int Int(JsonElement row, string name) => int.Parse(row.Text(name), CultureInfo.InvariantCulture);

    public string ProductCode => Product;

    public async Task<SettlementStatementProductBatch> LoadAsync(NpgsqlConnection c, Guid catalog, Guid context, DateTimeOffset asOf,
        DateOnly month, Guid? entity, Guid? party, CancellationToken ct)
    {
        object Optional(Guid? id) => id is { } value ? value : DBNull.Value;
        var data = await LifecycleNative.Read(c, "SELECT security.read_settlement_gas_storage_trades($1,$2,$3,$4,$5::uuid,$6::uuid)::text", ct,
            catalog, context, asOf, month, Optional(entity), Optional(party));
        var rawTrades = data.GetProperty("trades").EnumerateArray().ToArray();
        var trades = ImmutableArray.CreateBuilder<(Guid Entity, Guid Party, StatementTradeMonth Month)>();
        foreach (var row in rawTrades)
        {
            var trade = row.Id("trade_id");
            var agreementCode = row.OptionalText("agreement_code");
            var currency = new ReferenceKey(new(row.Id("reference_catalog_id"), row.Id("reference_revision_id")), row.Text("currency_code"));
            var lines = row.GetProperty("settlements").EnumerateArray().Select(s =>
            {
                var settlementId = s.Id("id");
                var revision = Int(s, "revision");
                var direction = Int(s, "direction") == 1 ? GasBillDirection.Receive : GasBillDirection.Pay;
                return new StatementLineFact(trade, settlementId, revision, settlementId, direction,
                    s.GetProperty("payment_at").GetDateTimeOffset(),
                    new Money(ExactDecimal.Parse(s.Text("adjustment")), currency),
                    agreementCode, Product, revision == 1 ? "Storage settlement" : $"Storage adjustment {revision - 1}");
            });
            trades.Add((row.Id("legal_entity_id"), row.Id("counterparty_id"),
                new(trade, agreementCode, row.Text("state"), row.OptionalText("refusal"), [.. lines], [], Product)));
        }
        return SettlementStatementStore.BatchFromNative(rawTrades.Length, trades.ToImmutable(), data);
    }
}
