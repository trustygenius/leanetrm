using System.Collections.Immutable;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso.Physical;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api.Power;

internal sealed record GenerationOperatorAmount(Guid RequestId, Guid TradeId, DateOnly OperatingDate, string Kind, string Amount);

internal sealed partial class IsoGenerationStore
{
    internal async Task<IResult?> ReplayOperatorAmount(NpgsqlConnection connection, Guid request, string digest, CancellationToken ct)
    {
        await using var query = ScheduleStore.Command(connection,
            "SELECT security.iso_generation_operator_replay($1,$2,$3)::text", Catalog, request, digest);
        return await query.ExecuteScalarAsync(ct) is string row ? Results.Ok(JsonSerializer.Deserialize<JsonElement>(row)) : null;
    }

    internal Task<JsonElement> RecordOperatorAmount(NpgsqlConnection connection, GenerationOperatorAmount request,
        string digest, CancellationToken ct)
    {
        if (request.Kind is not ("uplift" or "make_whole") || !ExactDecimal.TryParse(request.Amount, out var amount))
            throw new MarketDataException("iso_generation_operator", IsoGenerationRoutes.Refusal("iso_generation_operator"));
        return Result(connection, ct, "SELECT security.iso_generation_operator_amount($1,$2,$3,$4,$5,$6,$7::text::numeric)::text",
            Catalog, request.RequestId, digest, request.TradeId, request.OperatingDate, request.Kind, amount.ToString());
    }

    // Valuation can still price the unpaid term when a due day is missing.
    // Only a complete ledger may attest accounting coverage for the holding.
    internal async Task<BindingAccountingFacts?> Accounting(NpgsqlConnection connection, JsonElement head,
        IsoGenerationTerms terms, Guid context, DateTimeOffset at, DateTimeOffset knownAt, bool required, CancellationToken ct)
    {
        var owner = new AccountingPositionKey(head.Id("trade_id"), head.Id("binding_id"), head.Id("book_id"));
        var entries = await Result(connection, ct, "SELECT security.iso_generation_accounting($1,$2,$3)::text",
            Catalog, owner.TradeId, owner.BindingId);
        var days = entries.EnumerateArray().ToLookup(e => e.GetProperty("operating_date").Deserialize<DateOnly>());
        var flows = ImmutableArray.CreateBuilder<AccountingFlow>();
        for (var day = terms.From; day < terms.To;)
        {
            var first = new DateOnly(day.Year, day.Month, 1);
            var next = first.AddMonths(1);
            var payment = PaymentDatePolicy.Start(terms.Payment.Generate(first, next).Date);
            for (; day < next && day < terms.To; day = day.AddDays(1))
            {
                var determined = false;
                foreach (var entry in days[day])
                {
                    if (entry.OptionalText("amount") is not { } amount) continue;
                    OperatorStatement? statement = entry.Text("item") switch
                    {
                        "energy" => null,
                        "uplift" => new(day, "Uplift"),
                        "make_whole" => new(day, "Make-whole"),
                        _ => throw new MarketDataException("iso_generation_operator", "Unknown operator item.")
                    };
                    if (statement is null) determined = true;
                    flows.Add(new AccountingFlow(entry.Id("allocation"), entry.GetProperty("sequence_no").GetInt32(),
                        owner, payment, entry.GetProperty("known_from").GetDateTimeOffset(),
                        ExactMoney.Parse(amount, terms.Market.Currency),
                        statement is null ? AccountingFlowKind.EconomicCash : AccountingFlowKind.OperatorSupplied)
                        { Statement = statement });
                }
                if (determined || !PaymentDatePolicy.IsDue(payment, at)) continue;
                if (!required) return null;
                throw new MarketDataException("iso_generation_determination_required",
                    FormattableString.Invariant($"Record a gap-free determination for {terms.Resource.Code} on {day:yyyy-MM-dd} before reporting the payment due {payment:yyyy-MM-dd}."));
            }
        }
        return new(owner, context, knownAt, flows.ToImmutable());
    }

    internal async Task<ImmutableArray<AccountingFlow>> Ledger(NpgsqlConnection connection, InputFrame frame,
        DateTimeOffset knownAt, ImmutableArray<RiskTradeChoice> trades, CancellationToken ct)
    {
        var result = ImmutableArray.CreateBuilder<AccountingFlow>();
        foreach (var trade in trades)
        {
            var rows = await Positions(connection, Catalog, [trade.BookId], [], trade.TradeId, null, ct);
            if (rows.Length != 1) throw new PreviewDeniedException();
            var terms = await Terms(connection, Booking(rows[0]), ct);
            var facts = await Accounting(connection, rows[0].GetProperty("head"), terms,
                frame.ContextId ?? throw new PreviewDeniedException(), frame.At, knownAt, true, ct);
            result.AddRange(facts!.Flows);
        }
        return result.ToImmutable();
    }
}
