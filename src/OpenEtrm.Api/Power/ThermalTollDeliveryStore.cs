using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.Api.Modules;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso.Physical;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;
using static OpenEtrm.Api.Power.IsoGenerationRoutes;

namespace OpenEtrm.Api.Power;

// Share generation's authenticated loaders, Side projections and determination identity.
internal sealed partial class IsoGenerationStore
{
    private static MarketDataException InvalidDelivery(string message) => new("thermal_toll_delivery", message);

    private async Task<ScheduleContext> DeliveryContext(NpgsqlConnection connection, Guid trade, DateTimeOffset? at,
        string? knownAt, CancellationToken ct)
    {
        var rows = await Positions(connection, Catalog, [], [], trade, null, ct);
        if (rows.Length != 1) throw TradePositionSelection.Unavailable();
        var date = Booking(rows[0]).TradeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var context = (await new KnowledgeResolver(Catalog).Source(connection,
            new(date, knownAt, knownAt is null ? "current" : "at"), ct)).Context;
        await PinnedContext.BindExact(connection, Catalog, context, ct);
        await TradingContext.Bind(connection, Catalog, context, at ?? SchedulePreview.ParseAt(context.KnownAt), ct);
        return context;
    }

    private Task<JsonElement> FuelWindow(NpgsqlConnection connection, Guid trade, IsoGenerationTerms position,
        DateOnly first, DateOnly end, CancellationToken ct) =>
        Result(connection, ct, "SELECT security.iso_generation_fuel_terms($1,$2,$3,$4)::text", Catalog, trade,
            position.Clock.StartOfDay(first).ToUniversalTime(), position.Clock.StartOfDay(end).ToUniversalTime());

    internal async Task ValidateDeliverySupply(NpgsqlConnection connection, TollLink link,
        ReadDeliverySupply? reader, CancellationToken ct)
    {
        if (link.Supply.Length == 0) return;
        // Certify the source before creating a publication in this transaction.
        await database.TemporaryView(connection, "toll_supply", async () =>
        {
            await DeliveryContext(connection, link.GenerationId, null, null, ct);
            var holder = StructuredPowerBookingStore.RequireSelectedPosition(
                await OperatingPositions.Read(connection, database.Manifest, [], [], ct, trade: link.TollId));
            var first = holder.Head.Instant("delivery_from");
            var end = holder.Head.Instant("delivery_to");
            var rows = await Positions(connection, Catalog, [], [], link.GenerationId, null, ct);
            if (rows.Length != 1) throw TradePositionSelection.Unavailable();
            var booking = Booking(rows[0]);
            var position = await Terms(connection, booking, ct);
            var date = position.Clock.OperatingDate(first);
            var binding = await FuelWindow(connection, link.GenerationId, position, date, date.AddDays(1), ct);
            var fuel = new ReferenceKey(position.Market.Reference, binding.Text("fuel"));
            foreach (var group in link.Supply.GroupBy(x => x.GasDay))
            {
                var (_, clock) = await FuelSupply(connection, reader, binding, booking.DefinitionRevisionId,
                    fuel, group.Key, [.. group.Select(x => x.ObligationId)], ct);
                if (group.Key < clock.FlowDate(Hour(first)) || group.Key > clock.FlowDate(Hour(end.AddHours(-1))))
                    throw InvalidDelivery("Select a participating gas day.");
            }
            return true;

            DeliveryInterval Hour(DateTimeOffset start) => new(start, start.AddHours(1),
                position.Clock.OperatingDate(start), 0, 0, 1);
        }, ct);
    }

    private sealed record DeliveryCut(TollDeliveryReport Report, JsonElement History, object[] Days,
        object[] Supply, Dictionary<DateTimeOffset, JsonElement> Burns, object Identity);

    internal async Task<object> Delivery(NpgsqlConnection connection, PinnedContext pin, TollRead request,
        ReadDeliverySupply? reader, CancellationToken ct)
    {
        var at = IntervalSeriesStore.ParseInstant(request.ValuationAt);
        var cutoff = IntervalSeriesStore.ParseInstant(request.KnownAt);
        if (pin.Context is not null || pin.Frame is { } frame && frame.At != at)
            throw InvalidDelivery("Use working data and a market frame at the delivery valuation instant.");
        DeliveryCut? prior = null;
        if (request.CompareKnownAt is { } earlier)
        {
            if (IntervalSeriesStore.ParseInstant(earlier) >= cutoff)
                throw InvalidDelivery("Compare with an earlier certified knowledge cutoff.");
            prior = await database.TemporaryView(connection, "toll_comparison",
                () => DeliveryAt(connection, request, at, earlier, pin.Frame, reader, ct), ct);
        }
        var current = await DeliveryAt(connection, request, at, request.KnownAt, pin.Frame, reader, ct);
        return new
        {
            request.TollId, request.GenerationId, request.SnapshotId, request.CompareKnownAt,
            current.Identity, current.History, current.Days, current.Supply,
            valuationAt = at, knownAt = cutoff,
            hours = HourViews(current), gas = GasViews(current), fees = FeeViews(current),
            totals = TotalsView(current), changes = Corrections(prior, current),
            previous = prior is null ? null : new
            {
                prior.Identity, prior.History, prior.Days, prior.Supply, hours = HourViews(prior),
                gas = GasViews(prior), fees = FeeViews(prior), totals = TotalsView(prior)
            }
        };
    }

    private async Task<DeliveryCut> DeliveryAt(NpgsqlConnection connection, TollRead request, DateTimeOffset at,
        string knownAt, InputFrame? frame, ReadDeliverySupply? reader, CancellationToken ct)
    {
        var trade = request.GenerationId;
        var context = await DeliveryContext(connection, trade, at, knownAt, ct);
        var cutoff = IntervalSeriesStore.ParseInstant(knownAt);
        if (SchedulePreview.ParseAt(context.KnownAt) != cutoff) throw InvalidDelivery("Use the same certified cutoff for both trades.");
        var history = await Result(connection, ct, "SELECT security.thermal_delivery_history($1,$2,$3)::text",
            Catalog, request.TollId, trade);
        var latest = history.EnumerateArray().Last(r => r.Text("kind") == "link");
        var link = latest.GetProperty("command").Deserialize<TollLink>(Json)!;
        var selected = latest.GetProperty("obligations").Deserialize<TollSupplyReference[]>(Json)!;
        var revision = Revision(latest);
        var holder = StructuredPowerBookingStore.RequireSelectedPosition(
            await OperatingPositions.Read(connection, database.Manifest, [], [], ct, trade: request.TollId));
        var saved = holder.Terms(Guid.Empty).Plan;
        var facility = await new PhysicalOperatingFacilityStore(Catalog).ReadExact(connection,
            saved.FacilityId, saved.FacilityVersion, context.ContextId!.Value, at, PublishedSchedules.ContextDate(context), ct);
        var source = new CatalogueSource(holder.Definition, holder.Reference.CatalogId, holder.Reference.RevisionId);
        var data = await database.Read(connection, ct, ppaBundle: source, observationIds: frame?.ObservationIds ?? [],
            referenceScope: ReferenceReadScope.AllVisible, observationScope: ObservationReadScope.ExactPins);
        var plan = StructuredPowerPreview.DeliveryPlan(data, facility, saved);
        var valuation = saved.Valuation!;
        var start = plan.Rows[0].Interval.Start;
        var end = plan.Rows[^1].Interval.End;
        var first = plan.Rows[0].Interval.OperatingDate;
        var (row, b, position) = await Load(connection, trade, first, null, ct);
        var binding = await FuelWindow(connection, trade, position, first, first.AddDays(1), ct);
        if (binding.Id("plantId") != facility.Id || binding.GetProperty("plantVersion").GetInt32() != facility.Version ||
            position.Clock.Fingerprint != plan.Terms.OperatingClock.Fingerprint ||
            start != latest.Instant("from") || end != latest.Instant("to"))
            throw InvalidDelivery("The retained facility, clock and complete power term must match.");
        var fuel = new ReferenceKey(position.Market.Reference, binding.Text("fuel"));
        var (path, clock) = await FuelSupply(connection, reader, binding, b.DefinitionRevisionId, fuel, first, [], ct);
        var one = ExactDecimal.Parse("1");
        var pair = new TollPair(
            new(holder.Trade, holder.Book.Id("id"), holder.Head.Id("legal_entity_id"),
                new(holder.Reference, holder.Curve), start, end, one),
            new(trade, b.BookId, b.LegalEntityId, position.Resource, position.Clock.StartOfDay(position.From).ToUniversalTime(),
                position.Clock.StartOfDay(position.To).ToUniversalTime(), ExactDecimal.Parse(b.Quantity)),
            ThermalTollPerspective.Holder, b.OperatorResource, position.NodeId, binding.Id("profileId"), path.Point,
            b.MeterRange != "net_output_nonnegative_v1", false);
        var currency = holder.Currency;
        var powerUnit = PriceUnit.FromQuote(data.QuoteRows(valuation.EnergyPrice.QuoteCode).Single());
        var terms = new TollDeliveryTerms(pair, link.FuelRule switch
        {
            "guaranteed" => TollFuelRule.Guaranteed, "metered" => TollFuelRule.Metered,
            _ => throw InvalidDelivery("Specify who bears measured fuel variance.")
        }, new(ExactDecimal.Parse(link.ContractedMw), plan.Terms.Power.Key),
            new(valuation.VariablePrice is null ? default : ExactDecimal.Parse(valuation.VariablePrice), powerUnit),
            new(new(ExactDecimal.Parse(link.MonthlyFee), currency), StructuredPowerPreview.OperatingPayment(valuation.PaymentRule)),
            link.CreditRate is null ? null : new(ExactDecimal.Parse(link.CreditRate), new PriceUnit(currency, plan.Terms.Energy.Key, one)),
            position.Payment);

        // A missing projection is a named gap. Never borrow a fixing from a future interval.
        ExactUnitPrice? Mark(string curve, Guid contract)
        {
            if (frame is null || !frame.CurveContracts.TryGetValue(curve, out var members) || !members.Contains(contract)) return null;
            var request = new CurveRequest(new(data.DefinitionRevision, curve), new(data.DefinitionRevision, contract));
            var snapshot = data.Snapshot(frame).WithKnowledge(context.ContextId.Value, cutoff);
            var market = data.Model.Build(snapshot, [request], ct);
            return new SideValuationContext(market, new ExplicitDiscounting(one, DiscountFactorSource.Undiscounted)).ExactPrice(request);
        }
        ExactUnitPrice? Projection(StructuredPowerPriceInput price, DateOnly day)
        {
            if (price.FixedPrice is { } amount)
                return ExactUnitPrice.FromPrice(new(ExactDecimal.Parse(amount), PriceUnit.FromQuote(data.QuoteRows(price.QuoteCode).Single())));
            if (price.CurveCode is not { } curve) return null;
            var candidates = ContractPriceTermsStore.Members(data, curve)
                .Where(c => c.DeliveryFrom <= day && day < c.DeliveryTo && (price.ContractId is null || price.ContractId == c.Key.Id))
                .Take(2).ToArray();
            return candidates.Length == 1 ? Mark(curve, candidates[0].Key.Id) : null;
        }

        var burns = new Dictionary<DateTimeOffset, JsonElement>();
        var supply = new List<object>();
        var gas = ImmutableArray.CreateBuilder<TollGasInput>();
        foreach (var flow in plan.FuelByGasDay(clock))
        {
            var day = flow.GasDay;
            var ids = selected.Where(x => x.GasDay == day).Select(x => x.ObligationId).ToArray();
            var (receipts, _) = await FuelSupply(connection, reader, binding, b.DefinitionRevisionId, fuel, day, ids, ct);
            var from = day < position.From ? position.From : day;
            var to = day.AddDays(2) > position.To ? position.To : day.AddDays(2);
            var window = await FuelWindow(connection, trade, position, from, to, ct);
            if (window.Instant("cutoff") != cutoff || receipts.Point != path.Point) throw InvalidDelivery("Match the fuel point and knowledge cutoff.");
            var facts = window.GetProperty("facts").EnumerateArray().ToArray();
            foreach (var burn in facts.Where(x => x.Text("kind") == "burn" && x.Instant("end_at") <= at))
                burns[burn.Instant("start_at")] = burn;
            var evidence = new IsoGenerationEvidence(position, from, to, cutoff,
                facts.Where(x => x.Text("kind") != "burn").Select(Fact), [], Deviation(b).Mark, []);
            var rate = new QuantityFactor(ExactDecimal.Parse(window.Text("heatRate")), fuel,
                position.Market.EnergyQuantity, QuantityFactor.Implementation);
            gas.Add(DeliveryGas(day, revision, receipts, ids, evidence, position, clock, rate, at,
                Projection(valuation.FuelPrice!, day), supply));
        }

        var hours = ImmutableArray.CreateBuilder<TollPowerHour>();
        var days = new List<object>();
        foreach (var day in plan.Rows.GroupBy(r => r.Interval.OperatingDate))
        {
            var next = day.Key.AddDays(1);
            var raw = await Result(connection, ct, "SELECT security.iso_generation_evidence($1,$2,$3,$4)::text",
                Catalog, trade, position.Clock.StartOfDay(day.Key).ToUniversalTime(), position.Clock.StartOfDay(next).ToUniversalTime());
            var deviation = Deviation(b);
            var evidence = new IsoGenerationEvidence(position, day.Key, next, cutoff, Facts(raw.GetProperty("facts")),
                Prices(raw, position.Market, b.NodeId, cutoff, b.Resource), deviation.Mark, []);
            var sides = row.GetProperty("sides");
            var rule = b.ActualRule;
            var head = row.GetProperty("head");
            var window = new Window(trade, head.Id("binding_id"), head.GetProperty("revision").GetInt32(), cutoff, at, day.Key, next,
                new(sides[0].Id("id"), position, evidence, new(rule.Anchor, rule.OffsetMinutes, rule.Version)),
                new(sides[1].Id("id"), position, evidence, deviation), null);
            var price = Projection(valuation.EnergyPrice, day.Key);
            ExactUnitPrice? rt = null;
            if (b.Mark is { } curve && frame is not null && b.DefinitionRevisionId == holder.Definition)
            {
                var contracts = ContractPriceTermsStore.Members(data, curve)
                    .Where(c => c.Interval is null && c.DeliveryFrom <= day.Key && day.Key < c.DeliveryTo).Take(2).ToArray();
                if (contracts.Length == 1) rt = Mark(curve, contracts[0].Key.Id);
            }
            await AddDeliveryDay(connection, window, day.Key, start, end, revision, history, burns, price, rt, days, hours, ct);
        }
        var report = ThermalTollDelivery.Calculate(new(terms, plan, at, cutoff, clock, hours.ToImmutable(), gas.ToImmutable()));
        return new(report, history, [..days], [..supply], burns, new
        {
            tollBinding = holder.Binding, tollRevision = holder.Head.GetProperty("revision").GetInt32(),
            generationBinding = row.GetProperty("head").Id("binding_id"),
            generationRevision = row.GetProperty("head").GetProperty("revision").GetInt32(),
            bookId = b.BookId, b.LegalEntityId, facilityId = facility.Id, facilityVersion = facility.Version,
            tollDefinition = holder.Definition, tollReference = holder.Reference, generationDefinition = b.DefinitionRevisionId,
            pair.DeskProfile, b.Resource, b.OperatorResource,
            b.NodeId, b.IsoReferenceCatalogId, b.IsoReferenceRevisionId, currency = currency.Code, fuel = fuel.Code,
            fuelPoint = path.Point.Code, fuelAssignment = binding.Text("assignment"), gasClock = path.Clock.Code,
            powerClock = plan.Terms.Clock.Code, burnSeries = binding.Id("burnSeries"), bindingKnownAt = binding.Instant("knownAt"),
            valuation.EnergyPrice, valuation.FuelPrice, valuation.VariablePrice, valuation.PaymentRule, generationPayment = b.Payment,
            guaranteedHeatRate = plan.Terms.GuaranteedFuel.IncrementalHeatRate.Value.ToString(),
            plan = plan.Rows.Select(r => new
            {
                r.Interval.Start, r.Interval.End, r.Interval.OperatingDate, r.Interval.Occurrence,
                plannedMw = r.Output.Amount.ToString(), availableMw = r.Available.Amount.ToString(),
                modelledBurn = r.ConsumptionFuel.ToExactString(), guaranteedFuel = r.GuaranteedFuel.ToExactString()
            }).ToArray()
        });
    }

    private static TollRevision Revision(JsonElement r) => new(r.Id("requestId"), r.GetProperty("version").GetInt32(), r.Instant("knownAt"));

    private static TollGasInput DeliveryGas(DateOnly day, TollRevision revision, DeliverySupply receipts, Guid[] ids,
        IsoGenerationEvidence evidence, IsoGenerationTerms position, ThermalGasDay clock, QuantityFactor rate,
        DateTimeOffset at, ExactUnitPrice? price, List<object> sources)
    {
        var rows = receipts.Revisions.Where(r => r.EffectiveAt <= at && r.KnownAt <= evidence.Cutoff).ToArray();
        ExactQuantity? Volume(DeliveryRevision? r) => r?.Amount is { } amount
            ? ExactQuantity.FromQuantity(new(amount, rate.NumeratorQuantity)) : null;
        var inputs = new IsoGenerationFuelInputs(position.Resource, rate, [.. rows.Select(r =>
            new IsoFuelRevision(r.ObligationId, day, Enum.Parse<IsoFuelKind>(r.Kind, true), r.Revision,
                r.EffectiveAt, r.KnownAt, Volume(r)))], null);
        IsoGenerationFuelCoverage? coverage;
        try { coverage = IsoGenerationFuelCoverage.Calculate(evidence, day, at, clock, inputs); }
        catch (MarketDataException e) when (e.Code == "iso_generation_gap")
        {
            // An ended hour elsewhere in the gas day can lack an award. It must not
            // erase the visible nominations, meters or the toll's own valid hours.
            coverage = null;
        }
        var heads = rows.GroupBy(r => (r.ObligationId, r.Kind)).Select(g => g.MaxBy(r => r.Revision)!)
            .OrderBy(r => r.ObligationId).ThenBy(r => r.Kind, StringComparer.Ordinal).ToArray();
        var supply = ImmutableArray.CreateBuilder<TollSupply>();
        foreach (var id in ids)
        {
            var selected = heads.Where(r => r.ObligationId == id).ToArray();
            var latest = selected.MaxBy(r => r.KnownAt);
            ExactQuantity? Get(string kind) => Volume(selected.SingleOrDefault(r => r.Kind == kind));
            var confirmed = Get("confirmed");
            var allocated = Get("allocated");
            if (confirmed is null && allocated is not null)
                throw InvalidDelivery("An allocation requires a live confirmation for the same obligation.");
            supply.Add(new(id, latest?.EffectiveAt ?? at, latest is null ? revision :
                new(latest.Id, latest.Revision, latest.KnownAt), confirmed, Get("scheduled"), allocated, null));
        }
        var comparison = coverage is null ? null : new TollCommitment(coverage.Resource, receipts.Point, day,
            coverage.Intervals[0].Interval.Start, coverage.Intervals[^1].Interval.End, coverage.EffectiveAt,
            coverage.Cutoff, coverage.HeatRate, coverage.ImpliedFuel, [..ids]);
        sources.Add(new
        {
            gasDay = day, obligations = ids, gap = coverage is null ? "no_award" : null,
            from = comparison?.From, to = comparison?.To, impliedFuel = comparison?.ImpliedFuel.ToExactString(),
            reference = position.Resource.Revision, cutoff = evidence.Cutoff, effectiveAt = at,
            heatRate = rate.Value.ToString(), postedSlots = coverage?.Intervals.Count(i => i.Award?.Value is not null),
            participatingSlots = coverage?.Intervals.Length,
            heads = heads.Select(r => new { r.ObligationId, r.TradeId, r.Id, r.Kind, r.Status, r.Revision,
                r.EffectiveAt, r.KnownAt, quantity = r.Amount?.ToString() }).ToArray()
        });
        return new(day, receipts.Point, revision, price, supply.ToImmutable(), comparison);
    }

    private async Task AddDeliveryDay(NpgsqlConnection connection, Window window, DateOnly day, DateTimeOffset first,
        DateTimeOffset end, TollRevision revision, JsonElement history, Dictionary<DateTimeOffset, JsonElement> burns,
        ExactUnitPrice? forward, ExactUnitPrice? openRt, List<object> days, ImmutableArray<TollPowerHour>.Builder hours,
        CancellationToken ct)
    {
        var receipt = await Stored(connection, window.TradeId, day, null, ct);
        var lines = window.Lines(day);
        var determination = receipt.ValueKind == JsonValueKind.Object ? new TollDetermination(day,
            receipt.GetProperty("sequence").GetInt32(), receipt.Text("inputSha256")) : null;
        var stale = determination is not null && determination.Digest != window.Hash(day, lines);
        days.Add(new
        {
            operatingDate = day, determination, stale, receipt,
            lines = lines.Where(l => l.Start >= first && l.End <= end).ToArray(),
            openFacts = window.RealTime.Evidence.Facts.Where(f => f.Start >= first && f.End <= end &&
                f.End > window.ValuationAt && f.Kind != IsoGenerationFactKind.Meter)
                .Select(f => new { kind = f.Kind.ToString(), f.Start, f.End, fact = Input(f) }).ToArray()
        });

        var at = window.ValuationAt;
        var da = window.DayAhead.Report(day, at).Lines.ToDictionary(l => l.Interval.Start);
        var rt = window.RealTime.Report(day, at).Lines.ToDictionary(l => l.Interval.Start);
        // Open, unawarded cells are absent from the revenue Side. Query its same
        // evidence on the entire native grid, without looking ahead at meters.
        var position = window.Terms;
        var market = position.Market;
        var grid = market.CompileRealTimePhysicalIntervals(day, day.AddDays(1), position.Clock, [])
            .ToDictionary(c => c.Start, c => c.Delivery);
        var facts = window.RealTime.Evidence.Facts.ToDictionary(f => (f.Kind, f.Start));
        var assessments = history.EnumerateArray().Where(r => r.Text("kind") != "link")
            .Select(r => (Revision: Revision(r), Kind: r.Text("kind"), From: r.Instant("from"), To: r.Instant("to"),
                Body: r.GetProperty("command").Deserialize<TollEvidence>(Json)!)).ToArray();
        foreach (var cell in market.CompileDayAheadIntervals(day, day.AddDays(1), position.Clock, TimeOfUse.All(60), []))
        {
            if (cell.Start < first || cell.End > end) continue;
            var award = facts.GetValueOrDefault((IsoGenerationFactKind.Award, cell.Start));
            var dayAhead = da.GetValueOrDefault(cell.Start);
            var slots = ImmutableArray.CreateBuilder<TollPowerSlot>(12);
            for (var index = 0; index < 12; index++)
            {
                var start = cell.Start.AddMinutes(5 * index);
                var interval = grid[start];
                var line = rt.GetValueOrDefault(start);
                var instruction = facts.GetValueOrDefault((IsoGenerationFactKind.Instruction, start));
                var available = facts.GetValueOrDefault((IsoGenerationFactKind.Available, start));
                var meter = line?.Reading;
                var state = interval.End > at ? TollOutput.Open : meter?.Value is not null ? TollOutput.Actual :
                    line?.Class == EconomicClass.Estimated ? TollOutput.Estimated : TollOutput.Missing;
                var price = interval.End > at ? openRt : line?.Price is { } p ? ExactUnitPrice.FromPrice(p.Total) : null;
                var outages = assessments.Where(a => a.Kind == "outage" && a.From <= start && a.To >= interval.End)
                    .Select(a => new TollOutage(a.Revision, a.Body.Cause switch
                    {
                        "owner_forced" => TollOutageCause.OwnerForced, "planned" => TollOutageCause.Planned,
                        "fuel_supply" => TollOutageCause.FuelSupply, "dispatch" => TollOutageCause.Dispatch,
                        "unspecified" => TollOutageCause.Unspecified, _ => throw InvalidDelivery("Unknown outage cause.")
                    }, a.Body.Value is null ? null : ExactDecimal.Parse(a.Body.Value)));
                var source = meter ?? instruction ?? available ?? award;
                slots.Add(new(interval, source is null ? revision : new(source.SeriesId, source.Revision, source.KnownAt),
                    instruction?.Value, available?.Value, line?.ExpectedOutputMw, state, meter?.Value, price, forward,
                    line?.Reason, [..outages]));
            }
            QuantityCell? burn = null;
            if (burns.TryGetValue(cell.Start, out var reading) && reading.OptionalText("amount") is { } value)
                burn = new(cell.Start, reading.Instant("end_at"), ExactDecimal.Parse(value),
                    reading.GetProperty("revision").GetInt32(), reading.Instant("known_from"), reading.Id("series_id"));
            var evidence = assessments.LastOrDefault(a => a.Kind == "start" && a.From == cell.Start).Body;
            Money? charge = evidence?.Value is { } cost ? new(ExactDecimal.Parse(cost), market.Currency) : null;
            hours.Add(new(cell.Delivery, award is null ? revision : new(award.SeriesId, award.Revision, award.KnownAt),
                award?.Value, dayAhead is { Reason: null, Price: { } fixing } ? ExactUnitPrice.FromPrice(fixing.Total) : null,
                slots.MoveToImmutable(), burn, charge, determination));
        }
    }

    private static object[] HourViews(DeliveryCut cut) => [..cut.Report.Hours.Select(h => new
    {
        h.Input.Interval.Start, h.Input.Interval.End, h.Input.Interval.OperatingDate, h.Input.Interval.HourBeginning,
        h.Input.Interval.Occurrence, h.GasDay, h.Estimated, h.Closed, h.GenerationDue, h.DayAheadGap, h.FuelGap,
        awardMw = h.Input.AwardMw?.ToString(), dayAhead = h.DayAhead?.ToExactString(), generation = h.Generation?.ToExactString(),
        replacement = h.Replacement?.ToExactString(), forwardMwh = h.ForwardEnergy.ToExactString(),
        outputMwh = h.Output?.ToExactString(), planningFuel = h.PlanningFuel?.ToExactString(),
        contractFuel = h.ContractFuel?.ToExactString(), holderFuel = h.HolderFuel?.ToExactString(),
        ownerFuel = h.OwnerFuel?.ToExactString(), burn = h.Burn?.ToExactString(), variance = h.Variance?.ToExactString(),
        actualHeatRate = h.ActualHeatRate is { } rate ? $"{rate.Numerator}/{rate.Denominator}" : null,
        burnSource = cut.Burns.TryGetValue(h.Input.Interval.Start, out var reading) ? (JsonElement?)reading : null,
        variableCost = h.VariableCost?.ToExactString(), startCharge = h.Input.StartCharge?.Amount.ToString(),
        forwardRevenue = h.ForwardRevenue?.ToExactString(), h.Input.Determination,
        slots = h.Slots.Select(s => new
        {
            s.Input.Interval.Start, s.Input.Interval.End, state = s.Input.State.ToString(), s.Gap, s.Input.Evidence,
            instructionMw = s.Input.InstructionMw?.ToString(), availableMw = s.Input.AvailableMw?.ToString(),
            expectedMw = s.Input.ExpectedMw?.ToString(), meterMwh = s.Input.MeterMwh?.ToString(),
            outputMwh = s.Output?.ToExactString(), forwardMwh = s.ForwardEnergy.ToExactString(),
            deviationMwh = s.Deviation?.ToExactString(), deviation = s.DeviationAmount?.ToExactString(),
            replacement = s.Replacement?.ToExactString(), creditMwh = s.CreditEnergy.ToExactString(),
            assessment = s.Assessment?.Evidence, rtPrice = s.Input.RealTime?.ToExactString()
        }).ToArray()
    })];

    private static object[] GasViews(DeliveryCut cut) => [..cut.Report.Gas.Select(g => new
    {
        g.Input.Day, g.Matched, g.Gap, required = g.Required?.ToExactString(), confirmed = g.Confirmed.ToExactString(),
        scheduled = g.Scheduled?.ToExactString(), allocated = g.Allocated?.ToExactString(),
        openFuel = g.OpenFuel?.ToExactString(), pipelineCut = g.PipelineCut?.ToExactString(),
        change = g.Change?.ToExactString(), scheduledBalance = g.ScheduledBalance?.ToExactString(),
        provisionalBalance = g.ProvisionalBalance?.ToExactString(), burnLessAllocation = g.BurnLessAllocation?.ToExactString(),
        price = g.Input.Price?.ToExactString(), fuelInKind = g.FuelInKind?.ToExactString()
    })];

    private static object[] FeeViews(DeliveryCut cut) => [..cut.Report.Fees.Select(f => new
    {
        f.Month, f.PaymentAt, f.Closed, charge = f.Charge.ToExactString(), credit = f.Credit.ToExactString(),
        netFee = f.NetFee.ToExactString()
    })];

    private static object TotalsView(DeliveryCut cut)
    {
        var report = cut.Report;
        var due = report.Hours.Any(h => h.GenerationDue);
        // The delivery port attests quantities only. A price or cash invoice on a
        // purchased leg cannot be inferred from a nomination or a confirmation.
        var purchase = report.Gas.Any(g => !g.Input.Supply.IsEmpty);
        return new
        {
            generationDue = due, purchaseValueUnavailable = purchase,
            remainingGeneration = report.Generation?.ToExactString(), toll = report.Toll?.ToExactString(),
            tollCash = report.TollCash?.ToExactString(), plantMargin = due ? null : report.PlantMargin?.ToExactString(),
            combined = due || purchase ? null : report.Combined?.ToExactString(),
            projectedCash = due || purchase ? null : report.Cash?.ToExactString()
        };
    }

    private sealed record Charge(DateTimeOffset From, DateTimeOffset To, string Kind, ExactMoney? Amount);
    private static IEnumerable<Charge> Charges(TollDeliveryReport report)
    {
        var currency = report.Input.Terms.VariableCost.Unit.Currency;
        var zero = ExactMoney.Parse("0", currency);
        foreach (var h in report.Hours)
        {
            var span = h.Input.Interval;
            yield return new(span.Start, span.End, "day_ahead", h.DayAhead);
            yield return new(span.Start, span.End, "variable_cost", h.VariableCost is null ? null : zero.Subtract(h.VariableCost));
            yield return new(span.Start, span.End, "start", h.Input.StartCharge is { } start ? zero.Subtract(ExactMoney.FromMoney(start)) : zero);
            foreach (var s in h.Slots)
            {
                yield return new(s.Input.Interval.Start, s.Input.Interval.End, "deviation", s.DeviationAmount);
                yield return new(s.Input.Interval.Start, s.Input.Interval.End, "forward", s.ForwardRevenue);
            }
        }
        foreach (var gas in report.Gas)
        {
            var hours = report.Hours.Where(h => h.GasDay == gas.Input.Day).ToArray();
            yield return new(hours[0].Input.Interval.Start, hours[^1].Input.Interval.End, "fuel_in_kind", gas.FuelInKind);
        }
        foreach (var fee in report.Fees)
        {
            var hours = report.Hours.Where(h => h.Input.Interval.OperatingDate.Year == fee.Month.Year &&
                h.Input.Interval.OperatingDate.Month == fee.Month.Month).ToArray();
            yield return new(hours[0].Input.Interval.Start, hours[^1].Input.Interval.End, "capacity", fee.Charge);
            yield return new(hours[0].Input.Interval.Start, hours[^1].Input.Interval.End, "credit", fee.Credit);
        }
    }

    private static IEnumerable<object> Corrections(DeliveryCut? prior, DeliveryCut current)
    {
        if (prior is null) yield break;
        var before = Charges(prior.Report).ToDictionary(c => (c.From, c.To, c.Kind));
        foreach (var line in Charges(current.Report))
        {
            var original = before[(line.From, line.To, line.Kind)];
            if (original.Amount == line.Amount) continue;
            var zero = ExactMoney.Parse("0", current.Report.Input.Terms.VariableCost.Unit.Currency);
            yield return new
            {
                line.From, line.To, line.Kind, before = original.Amount?.ToExactString(), after = line.Amount?.ToExactString(),
                difference = (line.Amount ?? zero).Subtract(original.Amount ?? zero).ToExactString()
            };
        }
    }
}
