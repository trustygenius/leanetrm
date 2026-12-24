using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Iso.Physical;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Temporal;
using static OpenEtrm.Api.Power.IsoGenerationRoutes;

namespace OpenEtrm.Api.Power;

internal sealed record GenerationSettlement(Guid TradeId, DateOnly OperatingDate, Guid? ReferenceNodeId = null,
    string? ValuationAt = null, string? KnownAt = null);

internal sealed partial class IsoGenerationStore
{
    internal async Task<object> Directory(NpgsqlConnection connection, PinnedContext pin, CancellationToken ct)
    {
        if (pin.Context is { } historical)
            await TradingContext.Bind(connection, Catalog, historical, UserTime.EndOfDay(PublishedSchedules.ContextDate(historical), "UTC"), ct);
        var rows = await Positions(connection, Catalog, [], [], null, null, ct);
        await using var permission = ScheduleStore.Command(connection,
            "SELECT security.current_write_context() AND security.trading_access($1,'AmendTrade')", Catalog);
        var canDetermine = await permission.ExecuteScalarAsync(ct) is true;
        return rows.Select(row =>
        {
            var head = row.GetProperty("head");
            var b = Booking(row);
            return new
            {
                tradeId = head.Id("trade_id"), tradeReference = TradingReference.Trade(head), book = head.Text("book"),
                b.OperatorResource, b.DeliveryFrom, b.DeliveryTo, node = row.Text("node"), b.NodeId,
                b.IsoReferenceCatalogId, b.IsoReferenceRevisionId,
                currency = row.Text("currency"), canDetermine
            };
        }).ToArray();
    }

    private sealed record FactInput(Guid SeriesId, int Revision, string? Value, DateTimeOffset KnownAt);
    private sealed record PriceInput(Guid NodeId, Guid BatchId, int? ProviderRevision, DateTimeOffset KnownAt,
        string Total, string Energy, string Congestion, string Loss);
    private sealed record Basis(string? Amount, string? Energy, string? Congestion, string? Loss, int Missing);
    private sealed record Line(string Side, DateTimeOffset Start, DateTimeOffset End, string State, string? Reason,
        string? Amount, string? EnergyMwh, string? AwardedMwh, string? ExpectedMw, FactInput? Award, FactInput? Instruction,
        FactInput? Available, FactInput? Meter, PriceInput? Price, PriceInput? ReferencePrice, Basis? Basis);

    private static FactInput? Input(IsoGenerationFact? f) =>
        f is null ? null : new(f.SeriesId, f.Revision, f.Value?.ToString(), f.KnownAt);

    private static PriceInput? Input(IsoGenerationPrice? p) => p is null ? null :
        new(p.NodeId, p.BatchId, p.ProviderRevision, p.KnownAt, p.Total.Value.ToString(), p.Energy.Value.ToString(),
            p.Congestion.Value.ToString(), p.Loss.Value.ToString());

    private static Line Detail(string side, IsoGenerationLine line, DateTimeOffset at,
        Dictionary<(IsoSeriesRole, DateTimeOffset), IsoGenerationPrice>? reference)
    {
        var state = line.Interval.End > at ? "open" : line.Class switch
        {
            EconomicClass.Realised => "realised",
            EconomicClass.Estimated => "estimated",
            _ => "gap"
        };
        IsoGenerationPrice? comparison = null;
        Basis? basis = null;
        if (reference is not null && state == "realised")
        {
            var node = line.Price!;
            comparison = reference.GetValueOrDefault((node.Role, line.Interval.Start));
            string Difference(UnitPrice a, UnitPrice b) =>
                line.Energy!.Times(a).Subtract(line.Energy.Times(b)).ToExactString();
            basis = comparison is null ? new(null, null, null, null, 1) :
                new(Difference(node.Total, comparison.Total), Difference(node.Energy, comparison.Energy),
                    Difference(node.Congestion, comparison.Congestion), Difference(node.Loss, comparison.Loss), 0);
        }
        return new(side, line.Interval.Start, line.Interval.End, state, line.Reason, line.Amount?.ToExactString(),
            line.Energy?.ToExactString(), line.AwardedEnergy?.ToExactString(), line.ExpectedOutputMw?.ToString(),
            Input(line.Award), Input(line.Instruction), Input(line.Available), Input(line.Reading), Input(line.Price),
            Input(comparison), basis);
    }

    // Exact subtotals cover ended lines only. A gap has no amount and is counted independently.
    private sealed class Totals(IsoMarketContract market)
    {
        private ExactMoney da = ExactMoney.Parse("0", market.Currency);
        private ExactMoney rt = ExactMoney.Parse("0", market.Currency);
        private ExactMoney estimated = ExactMoney.Parse("0", market.Currency);
        private ExactQuantity awarded = ExactQuantity.Parse("0", market.EnergyQuantity);
        private ExactQuantity metered = ExactQuantity.Parse("0", market.EnergyQuantity);
        private ExactQuantity deviation = ExactQuantity.Parse("0", market.EnergyQuantity);
        private int hours, intervals, realisedCount, estimatedCount, gaps, open;

        internal void Add(Line line)
        {
            if (line.State == "open") { open++; return; }
            if (line.Side == "day_ahead")
            {
                hours++;
                if (line.AwardedMwh is { } mw) awarded = awarded.Add(ExactQuantity.Parse(mw, market.EnergyQuantity));
            }
            else
            {
                intervals++;
                if (line.Meter?.Value is { } mwh) metered = metered.Add(ExactQuantity.Parse(mwh, market.EnergyQuantity));
                if (line.EnergyMwh is { } value) deviation = deviation.Add(ExactQuantity.Parse(value, market.EnergyQuantity));
            }
            if (line.Amount is null) { gaps++; return; }
            var amount = ExactMoney.Parse(line.Amount, market.Currency);
            if (line.Side == "day_ahead") da = da.Add(amount);
            else rt = rt.Add(amount);
            if (line.State == "estimated") { estimatedCount++; estimated = estimated.Add(amount); }
            else realisedCount++;
        }

        internal object Summary() => new
        {
            dayAhead = da.ToExactString(), deviation = rt.ToExactString(), net = da.Add(rt).ToExactString(),
            realised = da.Add(rt).Subtract(estimated).ToExactString(), estimated = estimated.ToExactString(),
            awardedMwh = awarded.ToExactString(), meteredMwh = metered.ToExactString(), deviationMwh = deviation.ToExactString(),
            hours, intervals, realisedCount, estimatedCount, gaps, open
        };
    }

    private static Basis? SumBasis(IReadOnlyList<Basis> rows, ReferenceKey currency)
    {
        if (rows.Count == 0) return null;
        var missing = rows.Sum(x => x.Missing);
        if (missing > 0) return new(null, null, null, null, missing);
        string Sum(Func<Basis, string?> part) => rows.Aggregate(ExactMoney.Parse("0", currency),
            (sum, x) => sum.Add(ExactMoney.Parse(part(x)!, currency))).ToExactString();
        return new(Sum(x => x.Amount), Sum(x => x.Energy), Sum(x => x.Congestion), Sum(x => x.Loss), 0);
    }

    private sealed record Window(Guid TradeId, Guid BindingId, int Revision, DateTimeOffset KnownAt,
        DateTimeOffset ValuationAt, DateOnly From, DateOnly To, IsoDayAheadEnergySide DayAhead,
        IsoRealTimeDeviationSide RealTime, Dictionary<(IsoSeriesRole, DateTimeOffset), IsoGenerationPrice>? Reference)
    {
        public IsoGenerationTerms Terms => DayAhead.Position;
        public bool Ended(DateOnly day) => Terms.Clock.StartOfDay(day.AddDays(1)) <= ValuationAt;

        public Line[] Lines(DateOnly day) =>
            [.. DayAhead.Report(day, ValuationAt).Lines.Select(l => Detail("day_ahead", l, ValuationAt, Reference))
                .Concat(RealTime.Report(day, ValuationAt).Lines.Select(l => Detail("deviation", l, ValuationAt, Reference)))
                .OrderBy(l => l.Start).ThenBy(l => l.Side, StringComparer.Ordinal)];

        // Fixed field order and UTC grid order. A comparison node never changes receipt identity.
        public string Hash(DateOnly day, Line[] lines) => Digest(JsonSerializer.Serialize(new
        {
            TradeId, BindingId, Revision, day, da = DayAhead.EconomicIdentity.Version, rt = RealTime.EconomicIdentity.Version,
            lines = lines.Select(l => new { l.Start, l.End, l.Side, l.State, l.Reason, l.Award, l.Instruction, l.Available, l.Meter, l.Price })
        }, Json));
    }

    private async Task<Window> LoadWindow(NpgsqlConnection connection, PinnedContext pin, GenerationSettlement request,
        bool single, CancellationToken ct)
    {
        var day = request.OperatingDate;
        if (pin.Context is not null && (request.KnownAt is not null || request.ValuationAt is not null))
            throw new MarketDataException("iso_generation_cutoff", "Use the selected historical context without overriding either instant.");
        var context = pin.Context;
        if (context is null)
        {
            // Delivery can extend past the booked definition's effective period.
            // Use the immutable trade date to locate that definition, then load
            // the position and every source again under the certified cutoff.
            var positions = await Positions(connection, Catalog, [], [], request.TradeId, null, ct);
            if (positions.Length != 1) throw TradePositionSelection.Unavailable();
            var tradeDate = Booking(positions[0]).TradeDate;
            context = (await new KnowledgeResolver(Catalog).Source(connection,
                new(tradeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), request.KnownAt,
                    request.KnownAt is null ? "current" : "at"), ct)).Context;
            await PinnedContext.BindExact(connection, Catalog, context, ct);
        }
        var cutoff = SchedulePreview.ParseAt(context.KnownAt);
        var at = pin.Context is not null ? UserTime.EndOfDay(PublishedSchedules.ContextDate(context), "UTC")
            : request.ValuationAt is null ? cutoff : IntervalSeriesStore.ParseInstant(request.ValuationAt);
        await TradingContext.Bind(connection, Catalog, context, at, ct);
        var (row, b, terms) = await Load(connection, request.TradeId, day, null, ct);
        var head = row.GetProperty("head");
        var month = new DateOnly(day.Year, day.Month, 1);
        var from = single ? day : month < terms.From ? terms.From : month;
        var to = single ? day.AddDays(1) : month.AddMonths(1) > terms.To ? terms.To : month.AddMonths(1);
        var start = terms.Clock.StartOfDay(from).ToUniversalTime();
        var end = terms.Clock.StartOfDay(to).ToUniversalTime();
        if (single && (end > at || end > cutoff))
            throw new MarketDataException("iso_generation_open", "Wait until the PJM operating day has ended to record its settlement.");
        var data = await Result(connection, ct, "SELECT security.iso_generation_evidence($1,$2,$3,$4)::text",
            Catalog, request.TradeId, start, end);
        var deviation = Deviation(b);
        var prices = Prices(data, terms.Market, terms.NodeId, cutoff, b.Resource).ToArray();
        var evidence = new IsoGenerationEvidence(terms, from, to, cutoff, Facts(data.GetProperty("facts")),
            prices, deviation.Mark, []);
        var sides = row.GetProperty("sides");
        var rule = b.ActualRule;
        Dictionary<(IsoSeriesRole, DateTimeOffset), IsoGenerationPrice>? reference = null;
        if (request.ReferenceNodeId is { } node)
        {
            var other = await Result(connection, ct, "SELECT security.iso_generation_reference($1,$2,$3,$4,$5,$6,$7)::text",
                Catalog, request.TradeId, node, from, to, start, end);
            reference = Prices(other, terms.Market, node, cutoff, b.Resource).ToDictionary(p => (p.Role, p.Start));
            foreach (var p in reference.Values)
                IsoLmpValidator.ValidateInterval(terms.Market, p.Components, p.Role == IsoSeriesRole.DaHourlyLmp ? 60 : 5);
        }
        return new(request.TradeId, head.Id("binding_id"), head.GetProperty("revision").GetInt32(), cutoff, at, from, to,
            new(sides[0].Id("id"), terms, evidence, new(rule.Anchor, rule.OffsetMinutes, rule.Version)),
            new(sides[1].Id("id"), terms, evidence, deviation), reference);
    }

    // The market grid also covers the partly delivered hour without an award.
    // UTC spans distinguish the two occurrences of a repeated local hour.
    private static IEnumerable<object> Hours(IsoGenerationTerms terms, DateOnly day, Line[] lines)
    {
        var i = 0;
        var market = terms.Market;
        foreach (var hour in market.CompileDayAheadIntervals(day, day.AddDays(1), terms.Clock, TimeOfUse.All(60), []))
        {
            var totals = new Totals(market);
            var basis = new List<Basis>();
            while (i < lines.Length && lines[i].Start < hour.End)
            {
                var line = lines[i++];
                totals.Add(line);
                if (line.Basis is { } comparison) basis.Add(comparison);
            }
            yield return new { hour.Start, hour.End, totals = totals.Summary(), basis = SumBasis(basis, market.Currency) };
        }
    }

    internal async Task<object> Settlement(NpgsqlConnection connection, PinnedContext pin, GenerationSettlement request,
        CancellationToken ct)
    {
        var window = await LoadWindow(connection, pin, request, false, ct);
        var history = await Result(connection, ct, "SELECT security.iso_generation_history($1,$2,$3,$4)::text",
            Catalog, request.TradeId, window.From, window.To);
        var receipts = history.EnumerateArray().ToLookup(x => x.GetProperty("operatingDate").Deserialize<DateOnly>());
        var market = window.Terms.Market;
        var totals = new Totals(market);
        var basis = new List<Basis>();
        var days = new List<object>();
        Line[] selected = [];
        for (var day = window.From; day < window.To; day = day.AddDays(1))
        {
            ct.ThrowIfCancellationRequested();
            var lines = window.Lines(day);
            if (day == request.OperatingDate) selected = lines;
            var daily = new Totals(market);
            foreach (var line in lines) { daily.Add(line); totals.Add(line); }
            var comparison = SumBasis(lines.Select(l => l.Basis).OfType<Basis>().ToArray(), market.Currency);
            if (comparison is not null) basis.Add(comparison);
            var head = receipts[day].FirstOrDefault();
            var saved = head.ValueKind == JsonValueKind.Object;
            days.Add(new
            {
                operatingDate = day, ended = window.Ended(day), totals = daily.Summary(), basis = comparison,
                sequence = saved ? head.GetProperty("sequence").GetInt32() : (int?)null,
                stale = saved && window.Hash(day, lines) != head.Text("inputSha256")
            });
        }
        return new
        {
            request.TradeId, request.OperatingDate, request.ReferenceNodeId, window.KnownAt, window.ValuationAt,
            totals = totals.Summary(), basis = SumBasis(basis, market.Currency), days,
            hours = Hours(window.Terms, request.OperatingDate, selected).ToArray(), lines = selected, receipts = receipts[request.OperatingDate].ToArray()
        };
    }
}
