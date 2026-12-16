using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Settlement;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SettlementStatementReadRequest(FuturesReadRequest Context, string Month, Guid? LegalEntityId, Guid? CounterpartyId);

// One product source's visible trades and supporting parties, agreements and governing terms for a delivery month.
public sealed record SettlementStatementProductBatch(
    int CandidateTradeCount,
    ImmutableArray<(Guid Entity, Guid Party, StatementTradeMonth Month)> Trades,
    ImmutableArray<JsonElement> Entities,
    ImmutableArray<JsonElement> Counterparties,
    ImmutableArray<JsonElement> Agreements,
    ImmutableArray<SettlementTermsRevision> Terms);

// Polymorphic P46 statement product contribution: each product module loads its own visible trades and native monthly
// obligations without adding product-specific branches to core statement orchestration.
public interface ISettlementStatementProductSource
{
    string ProductCode { get; }
    Task<SettlementStatementProductBatch> LoadAsync(NpgsqlConnection c, Guid catalog, Guid context, DateTimeOffset asOf,
        DateOnly month, Guid? entity, Guid? party, CancellationToken ct);
}

// One assessed statement with its parties.
internal sealed record PartyStatement(Guid LegalEntityId, Guid CounterpartyId, StatementScope Scope);

internal sealed record StatementReferenceData(
    ImmutableDictionary<Guid, JsonElement> Entities,
    ImmutableDictionary<Guid, JsonElement> Counterparties,
    ImmutableDictionary<string, string> AgreementNames);

// Counterparty settlement statements (D515 / D606): for one delivery month, one statement per legal entity, counterparty and
// agreement over the native trade settlement documents already issued across registered product sources. The database
// supplies the trades, admitted agreements, terms and counterparty documents (D523); nothing is recorded.
public sealed class SettlementStatementStore(PreviewDatabase database, IReadOnlyList<ISettlementStatementProductSource> sources)
{
    static MarketDataException Error(string code, string message) => new(code, message);
    internal static string Refusal(string code) => code switch
    {
        "settlement_terms_input" => "Supply the agreement, the first day of the effective delivery month, every policy and the expected terms revision.",
        "settlement_terms_product" => "Choose supported settlement products.",
        "settlement_terms_policy" => "Choose a supported procedure, due grouping, scope policy and tax treatment.",
        "settlement_terms_clock" => "Grouping due dates by local date needs one exact published clock; grouping by due instant takes none.",
        "settlement_terms_agreement" => "Choose the current revision of a visible agreement that covers every selected product.",
        "settlement_statement_input" => "Name the delivery month by its first day.",
        "settlement_statement_limit" => "More than 256 trades match. Choose a legal entity and counterparty.",
        "settlement_statement_incomplete" => "Every trade of the agreement needs its issued monthly bill or settlement before the original document is issued.",
        "settlement_statement_later_document" => "A document of this month takes effect after the selected business time. Select a business time at or after it.",
        "settlement_terms_required" => "Record settlement terms covering every active product of this agreement for this month.",
        "settlement_terms_changed_after_issue" => "The governing terms change the election of documents already issued for this month. State that election again.",
        "agreement_unresolved" => "A trade of these parties was booked without an agreement admission.",
        "bill_spans_agreements" => "A trade's documented determinations resolve to another agreement than its latest revision.",
        "currency_revision_mismatch" => "One currency code appears under two reference revisions.",
        "settlement_clock_coverage" => "A date falls outside the captured coverage of the clock that groups or dates it.",
        "settlement_series_input" => "Supply a lower-case code, the legal entity, a prefix of capitals, digits, '/' or '-', a width of 1 to 12 and a first number that fits it.",
        "settlement_series_clock" => "Choose a sealed published clock capture you may read.",
        "settlement_series_entity" => "Choose a visible legal entity; a series numbers one legal entity's documents.",
        "settlement_series_conflict" => "A series with this code has another format. A changed format needs a new series code.",
        "settlement_series_exhausted" => "The series has no number left at its width. Create a new series.",
        "settlement_billing_details_input" => "Supply 1 to 6 address lines, a two-letter country code, an invoice contact, an optional tax registration and the expected revision.",
        "settlement_billing_details_party" => "Choose a visible legal entity or counterparty of that kind.",
        "settlement_billing_details_required" => "Both parties need billing details in force before a document is issued.",
        "settlement_document_input" => "Supply the working context, month, parties, agreement, currency and series of a statement.",
        "settlement_document_procedure" => "Under these terms the counterparty issues the month's document.",
        "settlement_document_empty" => "Every line of this currency that our document would carry is already on a document.",
        "settlement_document_date_out_of_order" => "The series already holds a document dated after this business time. Issue at a later business time.",
        "settlement_document_stale_preview" => "The statement or its inputs changed. Preview and review the current document.",
        "settlement_document_conflict" => "Another document follows the reviewed predecessor. Refresh the statement.",
        "settlement_document_limit" => "Too many documents match. Choose a legal entity and counterparty.",
        "settlement_document_integrity" => "The document would not conserve its bills, totals or digest. Nothing was issued.",
        "settlement_amount_precision" => "A trade settlement amount exceeds exact document precision (18 fractional digits or range).",
        _ => "Check the statement selection."
    };
    // The refusals the statement and document operations raise, and those that ask the caller to refresh and review again.
    internal static bool Owns(string code) => code.StartsWith("settlement_terms_", StringComparison.Ordinal) || code.StartsWith("settlement_statement_", StringComparison.Ordinal)
        || code.StartsWith("settlement_series_", StringComparison.Ordinal) || code.StartsWith("settlement_billing_details_", StringComparison.Ordinal)
        || code.StartsWith("settlement_document_", StringComparison.Ordinal)
        || code is "agreement_unresolved" or "bill_spans_agreements" or "currency_revision_mismatch" or "settlement_clock_coverage" or "settlement_amount_precision";
    internal static bool Conflict(string code) => code is "settlement_series_conflict" or "settlement_document_conflict" or "settlement_document_stale_preview";
    static int Int(JsonElement row, string name) => int.Parse(row.Text(name), CultureInfo.InvariantCulture);
    static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    internal static object Currency(ReferenceKey key) => new { catalogId = key.Revision.CatalogId, revisionId = key.Revision.RevisionId, code = key.Code };

    internal static SettlementStatementProductBatch BatchFromNative(int candidateTradeCount,
        ImmutableArray<(Guid Entity, Guid Party, StatementTradeMonth Month)> trades, JsonElement data)
    {
        var terms = data.GetProperty("terms").EnumerateArray().Select(t => new SettlementTermsRevision(t.Id("id"), t.Text("agreement_code"), Int(t, "revision"),
            DateWorkspace.Date(t.Text("effective_month")), t.Text("procedure"), t.Text("due_grouping"),
            t.OptionalText("clock_code") is { } clock ? new ReferenceKey(new(t.Id("clock_catalog_id"), t.Id("clock_revision_id")), clock) : null,
            [.. t.GetProperty("products").EnumerateArray().Select(p => p.GetString()!)], t.Text("tax_treatment"))).ToImmutableArray();
        var parties = data.GetProperty("parties");
        return new(candidateTradeCount, trades,
            [.. parties.GetProperty("entities").EnumerateArray()],
            [.. parties.GetProperty("counterparties").EnumerateArray()],
            [.. data.GetProperty("agreements").EnumerateArray()],
            terms);
    }

    internal static DateOnly Month(string month)
    {
        var day = DateWorkspace.Date(month);
        return day.Day == 1 ? day : throw Error("settlement_statement_input", "Name the delivery month by its first day.");
    }

    public async Task<object> Read(NpgsqlConnection c, InputFrame frame, SettlementStatementReadRequest request, CancellationToken ct)
    {
        var month = Month(request.Month);
        var (scopes, reference, documents) = await Assess(c, frame, month, request.LegalEntityId, request.CounterpartyId, ct);
        // Issuing is offered only on working data, to a reader who may issue, for a document the statement can name.
        var mayIssue = request.Context is { KnowledgeMode: "current", ContextId: null } && await PreviewDatabase.HasPermission(c, "IssueSettlementDocuments", ct);
        var issued = documents.ToDictionary(d => d.Id("id"));
        object Party(ImmutableDictionary<Guid, JsonElement> parties, Guid id) =>
            parties.TryGetValue(id, out var p) ? new { id, code = (string?)p.Text("code"), name = (string?)p.Text("name") } : new { id, code = (string?)null, name = (string?)null };
        var amountPolicy = scopes.Any(x => x.Scope.Lines.Any(l => l.Product != SettlementTermsPolicy.PhysicalGas))
            ? "native_trade_documents_exact_v1"
            : GasMonthlyBill.AmountPolicy;
        return new
        {
            month = Iso(month), scopePolicy = SettlementTermsPolicy.Scope, amountPolicy, scope = "commercial_statement_only",
            scopes = scopes.Select(x =>
            {
                var s = x.Scope;
                return new
                {
                    legalEntity = Party(reference.Entities, x.LegalEntityId), counterparty = Party(reference.Counterparties, x.CounterpartyId),
                    agreement = s.AgreementCode is null ? null : new { code = s.AgreementCode, name = reference.AgreementNames.GetValueOrDefault(s.AgreementCode) },
                    state = s.State, refusal = s.Refusal,
                    terms = s.Terms is not { } r ? null : new
                    {
                        r.Id, r.Revision, effectiveMonth = Iso(r.EffectiveMonth), r.Procedure, r.DueGrouping, r.Products, r.TaxTreatment,
                        nets = SettlementTermsPolicy.Nets(r.Procedure)
                    },
                    lines = s.Lines.Select(l => new
                    {
                        l.TradeId, l.BillId, l.BillOrdinal, direction = l.Direction == GasBillDirection.Receive ? "receive" : "pay", l.DueAt, l.DueGroup,
                        amount = l.Amount.Amount.ToString(), currency = l.Amount.Currency.Code, l.DocumentNumber, product = l.Product, sourceLabel = l.SourceLabel
                    }),
                    dueRows = s.DueRows.Select(d => new
                    {
                        currency = d.Currency.Code, d.DueGroup, receive = d.Receive.Amount.ToString(), pay = d.Pay.Amount.ToString(), net = d.Net?.Amount.ToString()
                    }),
                    exceptions = s.Exceptions.Select(e => new { e.TradeId, e.Code, e.Detail }),
                    notCovered = s.NotCovered.Select(p => new { p.TradeId, p.CashSlot, p.Code, p.Reason }),
                    documents = s.Documents.Select(d => Summary(issued[d.Id])),
                    next = s.Next.Select(n => new { currency = Currency(n.Currency), n.Kind, n.Ordinal, n.PreviousId, n.Refusal }),
                    canIssue = mayIssue && s.Next.Any(n => n.Refusal is null)
                };
            }).ToArray()
        };
    }

    static object Summary(JsonElement d) => new
    {
        id = d.Id("id"), number = d.Text("number"), kind = d.Text("kind"), label = d.Text("label"), ordinal = Int(d, "ordinal"), previousId = d.OptionalId("previousId"),
        currency = d.GetProperty("currency").Text("code"), documentDate = d.Text("documentDate"), issuedAfterDue = d.GetProperty("issuedAfterDue").GetBoolean(),
        totals = d.GetProperty("totals")
    };

    // The month's statements of the selected parties, with the inputs they were assessed from and the documents the view sees.
    internal async Task<(ImmutableArray<PartyStatement> Scopes, StatementReferenceData Reference, ImmutableArray<JsonElement> Documents)> Assess(NpgsqlConnection c,
        InputFrame frame, DateOnly month, Guid? entity, Guid? party, CancellationToken ct)
    {
        var context = frame.ContextId ?? throw Error("settlement_statement_context", "Retain the certified statement context.");
        var catalog = database.Manifest.CatalogId;
        object Optional(Guid? id) => id is { } value ? value : DBNull.Value;

        var totalCandidates = 0;
        var trades = new List<(Guid Entity, Guid Party, StatementTradeMonth Month)>();
        var entities = new Dictionary<Guid, JsonElement>();
        var counterparties = new Dictionary<Guid, JsonElement>();
        var agreementNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var termsById = new Dictionary<Guid, SettlementTermsRevision>();

        foreach (var source in sources.OrderBy(s => s.ProductCode, StringComparer.Ordinal))
        {
            var batch = await source.LoadAsync(c, catalog, context, frame.At, month, entity, party, ct);
            totalCandidates += batch.CandidateTradeCount;
            if (totalCandidates > 256) throw Error("settlement_statement_limit", Refusal("settlement_statement_limit"));
            trades.AddRange(batch.Trades);
            foreach (var p in batch.Entities) entities.TryAdd(p.Id("id"), p);
            foreach (var p in batch.Counterparties) counterparties.TryAdd(p.Id("id"), p);
            foreach (var a in batch.Agreements) agreementNames.TryAdd(a.Text("code"), a.Text("name"));
            foreach (var t in batch.Terms) termsById.TryAdd(t.Id, t);
        }

        var known = await LifecycleNative.Read(c, "SELECT security.read_counterparty_documents($1,$2,$3,$4,$5::uuid,$6::uuid)::text", ct,
            catalog, context, frame.At, month, Optional(entity), Optional(party));
        var terms = termsById.Values.OrderBy(t => t.AgreementCode, StringComparer.Ordinal).ThenBy(t => t.Revision).ToImmutableArray();
        // Only the terms that govern this month group due instants, so only their clocks are read.
        var governing = terms.Select(t => t.AgreementCode).Distinct().Select(code => SettlementTermsPolicy.Governing(terms, code, month)?.Id)
            .OfType<Guid>().ToHashSet();
        var clocks = new Dictionary<Guid, MarketData.Power.PowerClock>();
        foreach (var t in terms.Where(t => t.Clock is not null && governing.Contains(t.Id)))
            clocks[t.Id] = await PublishedClocks.Read(c, t.Clock!.Value, ct);
        string? DueGroup(SettlementTermsRevision revision, DateTimeOffset due)
        {
            switch (revision.DueGrouping)
            {
                case SettlementTermsPolicy.DueInstant: return due.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
                case SettlementTermsPolicy.DueDateInZone:
                    // A due instant outside the clock's captured coverage refuses its own statement, not the whole read.
                    try { return Iso(DateOnly.FromDateTime(clocks[revision.Id].LocalAt(due).DateTime)); }
                    catch (MarketDataException error) when (error.Code == "clock_rule") { return null; }
                default: throw Error("settlement_terms_policy", "The terms name an unsupported due grouping.");
            }
        }

        var documents = known.GetProperty("documents").EnumerateArray().ToImmutableArray();
        var later = known.GetProperty("later").EnumerateArray().Select(code => code.GetString()!).ToImmutableHashSet();
        var scopes = trades.GroupBy(t => (t.Entity, t.Party)).OrderBy(g => g.Key.Entity).ThenBy(g => g.Key.Party).SelectMany(g =>
            CounterpartyStatement.Assess(month, g.Select(t => t.Month), terms, DueGroup,
                documents.Where(d => d.GetProperty("legalEntity").Id("id") == g.Key.Entity && d.GetProperty("counterparty").Id("id") == g.Key.Party).Select(Document), later)
            .Select(s => new PartyStatement(g.Key.Entity, g.Key.Party, s))).ToImmutableArray();
        return (scopes, new(entities.ToImmutableDictionary(), counterparties.ToImmutableDictionary(), agreementNames.ToImmutableDictionary(StringComparer.Ordinal)), documents);
    }

    // An issued document as the statement assesses it: its scope, the terms it was issued under and the bill directions it covers.
    static StatementDocument Document(JsonElement d)
    {
        static ReferenceKey Key(JsonElement k) => new(new(k.Id("catalogId"), k.Id("revisionId")), k.Text("code"));
        var t = d.GetProperty("terms");
        var terms = new SettlementTermsRevision(t.Id("id"), d.GetProperty("agreement").Text("code"), Int(t, "revision"), DateWorkspace.Date(t.Text("effectiveMonth")),
            t.Text("procedure"), t.Text("dueGrouping"), t.GetProperty("clock").ValueKind == JsonValueKind.Object ? Key(t.GetProperty("clock")) : null,
            [.. t.GetProperty("products").EnumerateArray().Select(p => p.GetString()!)], t.Text("taxTreatment"));
        return new(d.Id("id"), d.Text("number"), d.GetProperty("agreement").Text("code"), Key(d.GetProperty("currency")), d.Text("kind"), Int(d, "ordinal"), terms,
            [.. d.GetProperty("lines").EnumerateArray().Select(l => new DocumentCoverage(l.Id("billId"),
                l.Text("direction") == "receive" ? GasBillDirection.Receive : GasBillDirection.Pay,
                l.OptionalText("product") ?? SettlementTermsPolicy.PhysicalGas)).Distinct()]);
    }
}
