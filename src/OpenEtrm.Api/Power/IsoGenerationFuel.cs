using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.Api.Modules;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso.Physical;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api.Power;

internal sealed record GenerationBurnBinding(Guid RequestId, Guid TradeId, Guid ProfileId, Guid BurnSeries);
internal sealed record GenerationFuelRead(Guid TradeId, DateOnly GasDay, string EffectiveAt, string KnownAt,
    Guid[] ObligationIds);

internal sealed partial class IsoGenerationStore
{
    internal async Task<JsonElement> BindBurn(NpgsqlConnection connection, GenerationBurnBinding request, string digest,
        ReadDeliverySupply? readSupply, CancellationToken ct)
    {
        var receipt = await Result(connection, ct,
            "SELECT security.iso_generation_bind_burn($1,$2,$3,$4,$5,$6)::text",
            Catalog, request.RequestId, digest, request.TradeId, request.ProfileId, request.BurnSeries);
        // Check the pinned delivery convention before committing the single-use binding.
        var reference = new ReferenceRevision(receipt.Id("referenceCatalogId"), receipt.Id("referenceRevisionId"));
        await FuelSupply(connection, readSupply, receipt, receipt.Id("definitionRevisionId"),
            new(reference, receipt.Text("fuel")), DateWorkspace.Date(receipt.Text("deliveryFrom")), [], ct);
        return receipt;
    }

    private async Task<(DeliverySupply Supply, ThermalGasDay Clock)> FuelSupply(NpgsqlConnection connection,
        ReadDeliverySupply? readSupply, JsonElement binding, Guid definition, ReferenceKey fuel,
        DateOnly day, Guid[] obligations, CancellationToken ct)
    {
        if (readSupply is null)
            throw new MarketDataException("iso_generation_fuel", "No delivery quantity reader is configured.");
        var supply = await readSupply(connection, database, definition, binding.Text("assignment"), fuel, day, obligations, ct);
        if (supply.StartMinute != 540)
            throw new MarketDataException("iso_generation_fuel", "Select a delivery point with a 09:00 Central flow day.");
        return (supply, new ThermalGasDay(await PublishedClocks.Read(connection, supply.Clock, ct)));
    }

    internal async Task<object> FuelCoverage(NpgsqlConnection connection, PinnedContext pin, GenerationFuelRead request,
        ReadDeliverySupply? readSupply, CancellationToken ct)
    {
        if (pin.Context is not null)
            throw new MarketDataException("iso_generation_cutoff", "Return to working data to choose both fuel replay instants.");
        var at = IntervalSeriesStore.ParseInstant(request.EffectiveAt);
        var cutoff = IntervalSeriesStore.ParseInstant(request.KnownAt);
        var trade = request.TradeId;
        var day = request.GasDay;
        var positions = await Positions(connection, Catalog, [], [], trade, cutoff, ct);
        if (positions.Length != 1) throw TradePositionSelection.Unavailable();
        var booking = Booking(positions[0]);
        if (day < booking.DeliveryFrom.AddDays(-1) || day >= booking.DeliveryTo)
            throw new MarketDataException("iso_generation_window", "Choose a gas day overlapping participation.");

        // Use the position's definition date even when its delivery extends beyond that revision.
        // Bind all operational reads to one effective instant and one certified knowledge cut.
        var context = (await new KnowledgeResolver(Catalog).Source(connection,
            new(booking.TradeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), request.KnownAt, "at"), ct)).Context;
        await PinnedContext.BindExact(connection, Catalog, context, ct);
        await TradingContext.Bind(connection, Catalog, context, at, ct);
        var from = day < booking.DeliveryFrom ? booking.DeliveryFrom : day;
        var to = day.AddDays(2) > booking.DeliveryTo ? booking.DeliveryTo : day.AddDays(2);
        var (_, b, terms) = await Load(connection, trade, from, null, ct);
        var binding = await Result(connection, ct, "SELECT security.iso_generation_fuel_terms($1,$2,$3,$4)::text",
            Catalog, trade, terms.Clock.StartOfDay(from).ToUniversalTime(), terms.Clock.StartOfDay(to).ToUniversalTime());
        if (binding.GetProperty("cutoff").GetDateTimeOffset() != cutoff)
            throw new MarketDataException("iso_generation_cutoff", "Use one cutoff for all fuel and generation evidence.");
        var fuel = new ReferenceKey(terms.Market.Reference, binding.Text("fuel"));
        var rate = new QuantityFactor(ExactDecimal.Parse(binding.Text("heatRate")), fuel, terms.Market.EnergyQuantity,
            QuantityFactor.Implementation);
        var (supply, clock) = await FuelSupply(connection, readSupply, binding, b.DefinitionRevisionId,
            fuel, day, request.ObligationIds, ct);
        var rows = binding.GetProperty("facts").EnumerateArray();
        var facts = rows.Where(r => r.Text("kind") != "burn").Select(Fact);
        var evidence = new IsoGenerationEvidence(terms, from, to, cutoff, facts, [], Deviation(b).Mark, []);
        var readings = rows.Where(r => r.Text("kind") == "burn" && r.OptionalText("amount") is not null);
        var meter = new QuantitySeries(binding.Id("burnSeries"), "metered_energy", terms.Market.Clock, 60, fuel,
            [.. readings.Select(r => new QuantityCell(r.GetProperty("start_at").GetDateTimeOffset(),
                r.GetProperty("end_at").GetDateTimeOffset(), ExactDecimal.Parse(r.Text("amount")),
                r.GetProperty("revision").GetInt32(), r.GetProperty("known_from").GetDateTimeOffset(),
                context.ContextId!.Value))]);
        var inputs = new IsoGenerationFuelInputs(terms.Resource, rate,
            [.. supply.Revisions.Select(r => new IsoFuelRevision(r.ObligationId, day, Enum.Parse<IsoFuelKind>(r.Kind, true),
                r.Revision, r.EffectiveAt, r.KnownAt, r.Amount is { } amount ? ExactQuantity.FromQuantity(new(amount, fuel)) : null))],
            meter);
        var coverage = IsoGenerationFuelCoverage.Calculate(evidence, day, at, clock, inputs);
        return FuelReport(request, b, binding, supply, coverage, terms.Market.RtPhysicalSettlementMinutes);
    }

    private static object FuelReport(GenerationFuelRead request, GenerationBooking b, JsonElement binding,
        DeliverySupply supply, IsoGenerationFuelCoverage c, int stepMinutes)
    {
        var heads = c.SupplyHeads;
        var confirmed = heads.Where(h => h.Kind == IsoFuelKind.Confirmed && h.Quantity is not null)
            .ToDictionary(h => h.ObligationId, h => h.Quantity!);
        var allocated = heads.Where(h => h.Kind == IsoFuelKind.Allocated && h.Quantity is not null).ToArray();
        if (allocated.Any(h => !confirmed.ContainsKey(h.ObligationId)))
            throw new MarketDataException("iso_generation_allocation", "Each allocation needs a live confirmation on its own obligation.");
        var revisions = supply.Revisions.ToDictionary(r => (r.ObligationId, r.Kind, r.Revision));
        var posted = c.Intervals.Count(i => i.Award?.Value is not null);
        return new
        {
            request.TradeId, b.Resource, b.OperatorResource, b.NodeId, b.IsoReferenceCatalogId, b.IsoReferenceRevisionId,
            profileId = binding.Id("profileId"), plantId = binding.Id("plantId"), plantVersion = binding.GetProperty("plantVersion"),
            bindingKnownAt = binding.GetProperty("knownAt"), fuelPoint = supply.Point.Code, fuelAssignment = binding.Text("assignment"),
            from = c.Intervals[0].Interval.Start, to = c.Intervals[^1].Interval.End,
            gasClock = supply.Clock.Code, supply.StartMinute, c.GasDay, c.EffectiveAt, knownAt = c.Cutoff,
            fuelQuantity = c.HeatRate.NumeratorQuantity.Code, heatRate = c.HeatRate.Value.ToString(), c.CoversWholeGasDay,
            awardCoverage = new { postedHours = posted * stepMinutes / 60, participatingHours = c.Intervals.Length * stepMinutes / 60,
                complete = posted == c.Intervals.Length },
            awardedMwh = c.AwardedEnergy.ToExactString(), impliedFuel = c.ImpliedFuel.ToExactString(),
            nominatedSupply = c.NominatedSupply?.ToExactString(), confirmedSupply = c.ConfirmedSupply.ToExactString(),
            openFuel = c.OpenFuel.ToExactString(), uncommittedGas = c.UncommittedGas.ToExactString(),
            scheduledSupply = c.ScheduledSupply?.ToExactString(), pipelineCut = c.PipelineCut?.ToExactString(),
            fuelLimitedMwh = c.FuelLimitedEnergy?.ToExactString(), energyShortfallMwh = c.EnergyShortfall?.ToExactString(),
            aboveConfirmation = allocated.Where(h => h.Quantity!.ToQuantity().Amount.CompareTo(confirmed[h.ObligationId].ToQuantity().Amount) > 0)
                .Select(h => h.ObligationId),
            allocatedSupply = c.AllocatedSupply?.ToExactString(), actualBurn = c.ActualBurn?.ToExactString(),
            burnLessAllocation = c.BurnLessAllocation?.ToExactString(), burnSeries = c.Burn!.Id,
            burn = c.Burn.Cells.Select(r => new { r.Start, r.End, amount = r.Value.ToString(), r.Revision, r.KnownAt }),
            request.ObligationIds,
            supplyHeads = heads.Select(h =>
            {
                var r = revisions[(h.ObligationId, h.Kind.ToString().ToLowerInvariant(), h.Revision)];
                return new { r.TradeId, r.ObligationId, revisionId = r.Id, r.Kind, r.Status, r.Revision,
                    r.EffectiveAt, r.KnownAt, quantity = h.Quantity?.ToExactString() };
            }),
            intervals = c.Intervals.Select(i => new
            {
                i.Interval.Start, i.Interval.End, award = Input(i.Award), available = Input(i.Available),
                uncommittedMw = i.UncommittedMw?.ToString(), unavailableAwardMw = i.UnavailableAwardMw?.ToString()
            })
        };
    }
}
