using System.Collections.Immutable;
using System.Text.Json;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Iso.Ftr;
using OpenEtrm.MarketData.Iso.Physical;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;
using static OpenEtrm.Api.Power.IsoGenerationRoutes;
using static OpenEtrm.Api.SwapPaymentOptions;

namespace OpenEtrm.Api.Power;

internal sealed partial class IsoGenerationStore(PreviewDatabase database)
{
    private Guid Catalog => database.Manifest.CatalogId;

    internal async Task<IResult?> Replay(NpgsqlConnection connection, Guid request, string action, string digest, CancellationToken ct)
    {
        await using var query = ScheduleStore.Command(connection,
            "SELECT security.iso_generation_replay($1,$2,$3,$4)::text", Catalog, request, action, digest);
        return await query.ExecuteScalarAsync(ct) is string row ? Results.Ok(JsonSerializer.Deserialize<JsonElement>(row)) : null;
    }

    private static async Task<JsonElement> Result(NpgsqlConnection connection, CancellationToken ct, string sql, params object[] args)
    {
        await using var command = ScheduleStore.Command(connection, sql, args);
        return await command.ExecuteScalarAsync(ct) is string text
            ? JsonSerializer.Deserialize<JsonElement>(text) : throw new PreviewDeniedException();
    }

    private async Task<IsoGenerationTerms> Terms(NpgsqlConnection connection, GenerationBooking b, CancellationToken ct)
    {
        if (b.IsoMarketCode != "pjm")
            throw new MarketDataException("iso_generation_market", "Only PJM generation positions are supported.");
        if (b.Measure != "total_lmp" || !ExactDecimal.TryParse(b.Quantity, out var quantity) ||
            quantity != ExactDecimal.Parse("1") || string.IsNullOrWhiteSpace(b.OperatorResource) ||
            b.DeliveryFrom >= b.DeliveryTo || b.DeliveryFrom.Year < 2000 || b.DeliveryTo.Year > 2100)
            throw new MarketDataException("iso_generation_input", "Choose a whole resource, total LMP and an ordered participation term.");

        var (market, clock, _) = await new IsoTopologyStore(database).LoadContractAndCalendar(connection,
            b.IsoReferenceCatalogId, b.IsoReferenceRevisionId, b.IsoMarketCode, b.DeliveryFrom, b.DeliveryTo, ct);
        var p = b.Payment;
        CalendarDefinition? calendar = null;
        if (p.Calendar is { } code)
        {
            var key = new ReferenceKey(market.Reference, code);
            var choice = (await SideCalendarPolicies.Catalog(connection, ct)).SingleOrDefault(x => x.Reference == key)
                ?? throw new MarketDataException("iso_generation_calendar", "Choose a published calendar on the pinned reference revision.");
            calendar = new(key, choice.CoverageFrom, choice.CoverageTo, choice.WeekendMask, choice.Exceptions,
                CalendarDefinition.Implementation, choice.Publication);
        }
        var payment = new PaymentRule(Parse(Frequencies, p.Frequency), Parse(Rules, p.Rule), p.Days, p.DayOfMonth,
            p.DayBasis is null ? null : Parse(DayBases, p.DayBasis), p.ShortMonth is null ? null : Parse(ShortMonths, p.ShortMonth),
            Parse(Adjustments, p.Adjustment), calendar is null ? null : new(calendar.Key, calendar.BusinessDays), p.Implementation);
        var calendars = calendar is null
            ? new SideCalendarPolicy(CalendarBinding.NotApplicable(), CalendarBinding.NotApplicable(),
                CalendarBinding.NotApplicable(), SideCalendarPolicy.Implementation)
            : SideCalendarPolicy.UseOne(calendar, false, false, true);
        return new(market, clock, b.NodeId, new(market.Reference, b.Resource), b.DeliveryFrom, b.DeliveryTo,
            market.PowerQuantity, b.SettlementPolicy, IsoPriceMeasure.TotalLmp, payment, calendars);
    }

    private IsoDeviationTerms Deviation(GenerationBooking b) =>
        new(b.AwardProfile, b.MeterGrid, b.Deadline, b.MeterRange, b.ExpectedOutput, b.PendingRule, b.ContractRule,
            b.Mark is null ? null : new CurveKey(new(Catalog, b.DefinitionRevisionId), b.Mark));

    internal async Task<JsonElement> Book(NpgsqlConnection connection, GenerationBooking b, string digest,
        DateTimeOffset at, CancellationToken ct)
    {
        var terms = await Terms(connection, b, ct);
        var deviation = Deviation(b);
        var evidence = new IsoGenerationEvidence(terms, terms.From, terms.To, at, [], [], deviation.Mark, []);
        var actual = new IsoFtrActualRuleTerm(b.ActualRule.Anchor, b.ActualRule.OffsetMinutes, b.ActualRule.Version);
        var position = new InstrumentIdentityMap(Catalog).Retain(new IsoGenerationInstrument(Guid.NewGuid(),
            new(Guid.NewGuid(), terms, evidence, actual), new(Guid.NewGuid(), terms, evidence, deviation)));

        static object Member(string role, IsoGenerationSide side) =>
            new { role, side.Id, side.EconomicIdentity.Version, side.EconomicIdentity.Canonical };
        var payload = JsonSerializer.Serialize(new
        {
            booking = b, instrumentId = position.Id, position.EconomicIdentity.Version, position.EconomicIdentity.Canonical,
            sides = new[] { Member("da_energy", position.DayAhead), Member("rt_deviation", position.RealTime) }
        }, Json);
        return await Result(connection, ct, "SELECT security.iso_generation_book($1,$2,$3,$4::jsonb,$5)::text",
            Catalog, b.RequestId, digest, payload, at);
    }

    internal static Task<ImmutableArray<JsonElement>> Positions(NpgsqlConnection connection, Guid catalog,
        ImmutableArray<Guid> books, ImmutableArray<Guid> portfolios, Guid? trade, DateTimeOffset? cutoff, CancellationToken ct) =>
        PreviewDatabase.Rows(connection, """
            SELECT value::text FROM jsonb_array_elements(
              security.iso_generation_positions($1,$2::uuid[],$3::uuid[],$4::uuid,$5::timestamptz))
            """, [catalog, books.ToArray(), portfolios.ToArray(), (object?)trade ?? DBNull.Value, (object?)cutoff ?? DBNull.Value], ct);

    internal static GenerationBooking Booking(JsonElement row) =>
        row.GetProperty("booking").Deserialize<GenerationBooking>(Json) ?? throw new PreviewDeniedException();

    private async Task<(JsonElement Row, GenerationBooking Booking, IsoGenerationTerms Terms)> Load(
        NpgsqlConnection connection, Guid trade, DateOnly day, DateTimeOffset? cutoff, CancellationToken ct)
    {
        var rows = await Positions(connection, Catalog, [], [], trade, cutoff, ct);
        if (rows.Length != 1) throw TradePositionSelection.Unavailable();
        var b = Booking(rows[0]);
        if (day < b.DeliveryFrom || day >= b.DeliveryTo)
            throw new MarketDataException("iso_generation_day", "Choose a day in the generation participation term.");
        return (rows[0], b, await Terms(connection, b, ct));
    }

    internal async Task<JsonElement> Record(NpgsqlConnection connection, GenerationRecord request, string digest, CancellationToken ct)
    {
        var day = request.OperatingDate;
        var (_, booking, terms) = await Load(connection, request.TradeId, day, null, ct);
        var starts = new List<DateTimeOffset>();
        var values = new List<string?>();
        static MarketDataException Invalid() => new("iso_generation_fact",
            "Supply one nonempty native interval list, a complete award file with its reference, or a whole-day zero award.");

        if (request.Intervals is { } rows)
        {
            if (rows.Length is 0 or > 300 || request.NotCleared is not null || request.Document is not null ||
                request.OperatorReference is not null) throw Invalid();
            var grid = request.Kind is "award" or "burn"
                ? terms.Market.CompileDayAheadIntervals(day, day.AddDays(1), terms.Clock, TimeOfUse.All(60), [])
                : terms.Market.CompileRealTimePhysicalIntervals(day, day.AddDays(1), terms.Clock, []);
            var allowed = grid.Select(x => x.Start).ToHashSet();
            foreach (var row in rows)
            {
                if (row is null) throw Invalid();
                var start = IntervalSeriesStore.ParseInstant(row.Start);
                if (!allowed.Remove(start)) throw Invalid();
                var value = row.Value is null ? (ExactDecimal?)null : ExactDecimal.Parse(row.Value);
                if (value is { } v && v.CompareTo(default) < 0 &&
                    (request.Kind != "meter" || booking.MeterRange != "signed_net_output_v1")) throw Invalid();
                starts.Add(start);
                values.Add(value?.ToString());
            }
        }
        else
        {
            if (request.Kind != "award") throw Invalid();
            var hours = request switch
            {
                { NotCleared: true, Document: null, OperatorReference: null } => IsoGenerationAwards.NotCleared(terms, day),
                { NotCleared: null, Document: { } file, OperatorReference: { Length: > 0 and <= 128 } } =>
                    IsoGenerationAwards.Parse(terms, day, file),
                _ => throw Invalid()
            };
            foreach (var hour in hours)
            {
                starts.Add(hour.Start);
                values.Add(hour.Mw.ToString());
            }
        }
        return await Result(connection, ct, """
            SELECT security.iso_generation_record($1,$2,$3,$4,$5,$6,$7,$8::text,$9::text,$10::timestamptz[],$11::text[])::text
            """, Catalog, request.RequestId, digest, request.TradeId, request.Kind, day, request.Reason,
            request.Document is null ? DBNull.Value : Digest(request.Document),
            (object?)request.OperatorReference ?? DBNull.Value, starts.ToArray(), values.ToArray());
    }

    internal async Task<object> Read(NpgsqlConnection connection, GenerationRead request, CancellationToken ct)
    {
        var day = request.OperatingDate;
        var cutoff = IntervalSeriesStore.ParseInstant(request.KnownAt);
        var (row, b, terms) = await Load(connection, request.TradeId, day, cutoff, ct);
        var start = terms.Clock.StartOfDay(day).ToUniversalTime();
        var end = terms.Clock.StartOfDay(day.AddDays(1)).ToUniversalTime();
        var data = await Result(connection, ct, "SELECT security.iso_generation_facts($1,$2,$3,$4,$5)::text",
            Catalog, request.TradeId, start, end, cutoff);
        var deviation = Deviation(b);
        var evidence = new IsoGenerationEvidence(terms, day, day.AddDays(1), cutoff, Facts(data), [], deviation.Mark, []);
        var sideId = row.GetProperty("sides")[1].Id("id");
        var side = new IsoRealTimeDeviationSide(sideId, terms, evidence, deviation);
        // End of day requests every grid row, including gaps. The cutoff alone
        // selects the known quantities. No price or monetary result is returned.
        return new
        {
            request.TradeId, request.OperatingDate, knownAt = cutoff, b.Resource, b.OperatorResource,
            intervals = side.Report(day, end).Lines.Select(line => Interval(line, terms.Market.EnergyQuantity)).ToArray()
        };
    }

    private static IEnumerable<IsoGenerationFact> Facts(JsonElement data) =>
        data.EnumerateArray().Select(Fact);

    private static IsoGenerationFact Fact(JsonElement x) => new(
            Enum.Parse<IsoGenerationFactKind>(x.Text("kind"), true), x.GetProperty("start_at").GetDateTimeOffset(),
            x.GetProperty("end_at").GetDateTimeOffset(),
            x.OptionalText("amount") is { } amount ? ExactDecimal.Parse(amount) : null,
            x.Id("series_id"), x.GetProperty("revision").GetInt32(), x.GetProperty("known_from").GetDateTimeOffset());

    private static IEnumerable<IsoGenerationPrice> Prices(JsonElement window, IsoMarketContract market,
        Guid node, DateTimeOffset cutoff, string resource)
    {
        if (window.GetProperty("cutoff").GetDateTimeOffset() != cutoff)
            throw new MarketDataException("iso_generation_cutoff", "Use the same knowledge cutoff for the position and market.");
        if (window.TryGetProperty("ambiguousRole", out var role))
            throw new MarketDataException("iso_generation_source_ambiguous",
                $"Generation position {resource} has multiple {role.GetString()} price sources at the selected node.");
        var unit = new PriceUnit(market.Currency, market.EnergyQuantity, ExactDecimal.Parse("1"));
        foreach (var price in window.GetProperty("prices").EnumerateArray())
        {
            var measures = price.GetProperty("measures");
            UnitPrice? Component(string name) => measures.OptionalText(name) is { } text
                ? new(ExactDecimal.Parse(text), unit) : null;
            yield return new(node, price.GetProperty("day_ahead").GetBoolean()
                    ? IsoSeriesRole.DaHourlyLmp : IsoSeriesRole.RtPhysicalIntervalLmp,
                new(price.GetProperty("starts_at").GetDateTimeOffset(), price.GetProperty("ends_at").GetDateTimeOffset(),
                    Component("total_lmp"), Component("energy_component"), Component("congestion_component"),
                    Component("loss_component"), null, price.GetProperty("provider_revision").GetInt32()),
                price.Id("batch_id"), price.GetProperty("known_from").GetDateTimeOffset());
        }
    }

    internal async Task<IsoGenerationInstrument> Instrument(NpgsqlConnection connection, JsonElement row,
        GenerationBooking booking, PreviewData data, MarketSnapshot snapshot, CancellationToken ct)
    {
        var head = row.GetProperty("head");
        var terms = await Terms(connection, booking, ct);
        var deviation = Deviation(booking);
        var cutoff = snapshot.Knowledge?.KnownAt ?? throw new PreviewDeniedException();
        var facts = new List<IsoGenerationFact>();
        var prices = new List<IsoGenerationPrice>();
        var from = terms.To;
        for (var day = terms.From; day < terms.To;)
        {
            var first = new DateOnly(day.Year, day.Month, 1);
            var next = first.AddMonths(1);
            var end = next < terms.To ? next : terms.To;
            var payment = PaymentDatePolicy.Start(terms.Payment.Generate(first, next).Date);
            if (!PaymentDatePolicy.IsDue(payment, snapshot.ValuationAt))
            {
                if (day < from) from = day;
                var window = await Result(connection, ct, "SELECT security.iso_generation_evidence($1,$2,$3,$4)::text",
                    Catalog, head.Id("trade_id"), terms.Clock.StartOfDay(day).ToUniversalTime(),
                    terms.Clock.StartOfDay(end).ToUniversalTime());
                prices.AddRange(Prices(window, terms.Market, terms.NodeId, cutoff, booking.Resource));
                facts.AddRange(Facts(window.GetProperty("facts")));
            }
            day = end;
        }

        // Fully paid holdings still have their booked Sides, with no evidence or live curve demand.
        ImmutableArray<MarketContract> contracts = from < terms.To && deviation.Mark is { } mark
            ? [.. ContractPriceTermsStore.Members(data, mark.Code).Where(c => c.DeliveryFrom < terms.To && c.DeliveryTo > from)]
            : [];
        var evidence = new IsoGenerationEvidence(terms, from < terms.To ? from : terms.From, terms.To,
            cutoff, facts, prices, deviation.Mark, contracts);
        var rule = booking.ActualRule;
        var sides = row.GetProperty("sides");
        return new(head.Id("instrument_id"),
            new(sides[0].Id("id"), terms, evidence, new(rule.Anchor, rule.OffsetMinutes, rule.Version)),
            new(sides[1].Id("id"), terms, evidence, deviation));
    }

    private static object Interval(IsoGenerationLine line, ReferenceKey energy)
    {
        var span = line.Interval;
        string? difference = null;
        if (line.Instruction?.Value is { } mw && line.Reading?.Value is { } reading)
            difference = ExactQuantity.FromQuantity(new(mw, energy))
                .Scale(new ExactRatio((span.End - span.Start).Ticks, TimeSpan.TicksPerHour))
                .Add(ExactQuantity.FromQuantity(new(-reading, energy))).ToExactString();

        static object? Source(IsoGenerationFact? fact) => fact is null ? null :
            new { fact.SeriesId, fact.Revision, fact.KnownAt, withdrawn = fact.Value is null };
        return new
        {
            span.Start, span.End, awardMw = line.Award?.Value?.ToString(), instructionMw = line.Instruction?.Value?.ToString(),
            availableMw = line.Available?.Value?.ToString(), meterMwh = line.Reading?.Value?.ToString(),
            expectedMw = line.ExpectedOutputMw?.ToString(), instructedMinusMeteredMwh = difference,
            sources = new { award = Source(line.Award), instruction = Source(line.Instruction),
                available = Source(line.Available), meter = Source(line.Reading) }
        };
    }
}
