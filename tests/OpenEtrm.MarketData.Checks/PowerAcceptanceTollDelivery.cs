using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Temporal;
using static PpaAcceptanceFixture;
using static OpenEtrm.MarketData.Power.Structured.ThermalTollDelivery;

internal sealed partial class PowerAcceptanceChecks
{
    private void TollDelivery()
    {
        var day = new DateOnly(2041, 1, 5);
        var clock = EasternClock();
        var gas = new ThermalGasDay(CentralClock());
        var point = thermal.Fixture.R("fuel_point");
        var site = thermal.Fixture.R(Plant().Resource.Asset.Code);
        var payment = new PaymentRule(PaymentFrequency.Monthly, PaymentDateRule.DaysAfterPeriodEnd, 10, null,
            PaymentDayBasis.CalendarDays, null, DateRoll.Unadjusted, null, PaymentRule.Implementation);
        var powerUnit = PriceUnit.FromQuote(thermal.PowerQuote);
        var gasUnit = PriceUnit.FromQuote(thermal.FuelQuote);
        ExactUnitPrice Power(string value) => ExactUnitPrice.Parse(value, powerUnit);
        ExactUnitPrice Gas(string value) => ExactUnitPrice.Parse(value, gasUnit);
        ExactQuantity Fuel(string value) => ExactQuantity.Parse(value, thermal.FuelSpec.Key);
        var stamp = new TollRevision(Guid.NewGuid(), 1, At("2041-01-01T00:00:00Z"));
        var obligation = Guid.NewGuid();
        var purchase = new TollSupply(obligation, stamp.KnownAt, stamp, Fuel("3500"), Fuel("3500"),
            Fuel("3500"), new(Guid.NewGuid(), Fuel("3500"), Gas("4")));

        // Native decimal readings sum to the stated hourly energy without rounding an award share.
        static string Reading(int i) => i < 8 ? "41.67" : "41.66";
        TollDeliveryInput FixtureFor(int count = 1, DateOnly? date = null, int first = 10, int step = 60,
            string? award = "500", string? instruction = null, string? available = null, string rt = "80",
            Func<int, string?>? meter = null, string? burn = "3500", int? elapsed = null)
        {
            var from = date ?? day;
            var to = from.AddDays(1 + (first + count) / 24);
            var hours = PowerHours.Compile(from, to, clock, TimeOfUse.All(60), [], 60).Skip(first).Take(count).ToArray();
            var start = hours[0].Start;
            var end = hours[^1].End;
            var at = elapsed is int minutes ? start.AddMinutes(minutes) : end;
            var plant = Plant() with { Clock = thermal.Fixture.R("eastern"), OperatingClock = clock, IntervalMinutes = step };
            var mw = thermal.Mw("500");
            var plan = ThermalToll.Evaluate(plant, new(start, ThermalCommitment.Online, TimeSpan.FromHours(4), mw, 0),
                [.. PowerHours.Compile(from, to, clock, TimeOfUse.All(step), [], step)
                    .Where(h => h.Start >= start && h.End <= end)
                    .Select(h => new ThermalDispatchInterval(h.Delivery, ThermalCommitment.Online, mw, mw, null))]);
            var trade = new TollParty(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), site, start, end, D("1"));
            var pair = new TollPair(trade, trade with { Trade = Guid.NewGuid() }, ThermalTollPerspective.Holder,
                "unit-1", Guid.NewGuid(), Guid.NewGuid(), point, false, false);
            var terms = new TollDeliveryTerms(pair, TollFuelRule.Guaranteed, mw, new(D("3"), powerUnit),
                new(new(D("0"), thermal.Currency), payment), null, payment);
            ExactDecimal? Value(string? value) => value is null ? null : D(value);
            var cells = PowerHours.Compile(from, to, clock, TimeOfUse.All(5), [], 5)
                .Where(c => c.Start >= start && c.End <= end).ToArray();
            TollPowerSlot Slot(PowerInterval cell, int i)
            {
                var value = Value((meter ?? Reading)(i));
                var state = cell.End > at ? TollOutput.Open : value is null ? TollOutput.Estimated : TollOutput.Actual;
                return new(cell.Delivery, stamp, Value(instruction), Value(available), null, state,
                    value, Power(rt), Power("50"), null, []);
            }
            TollPowerHour Hour(PowerInterval h, int i) =>
                new(h.Delivery, stamp, Value(award), Power("50"), [.. cells.Skip(12 * i).Take(12).Select(Slot)],
                    burn is null ? null : new(h.Start, h.End, D(burn), 1, end, stamp.Source), null, null);
            var days = hours.Select(h => gas.FlowDate(h.Delivery)).Distinct();
            return new(terms, plan, at, end, gas, [.. hours.Select(Hour)],
                [.. days.Select(d => new TollGasInput(d, point, stamp, Gas("4"), [], null))]);
        }

        Check("TL-04/TL-05 SP-03: the purchase alone pays for gas and the node alone earns delivered revenue", () =>
        {
            var f = FixtureFor();
            var supply = f.Gas[0] with { Supply = [purchase] };
            var result = Calculate(f with { Gas = [supply] });
            Equal("25000", result.Generation!.ToExactString(), "generation");
            Equal("0", result.Hours[0].ForwardRevenue!.ToExactString(), "delivered toll power");
            Equal("-14000", result.Gas[0].FuelInKind!.ToExactString(), "toll fuel");
            Equal("-1500", result.TollCash!.ToExactString(), "O&M only");
            Equal("-15500", result.Toll!.ToExactString(), "holder");
            Equal("14000", result.Gas[0].Receipt!.ToExactString(), "purchase in kind");
            Equal("-14000", result.Gas[0].PurchaseCash!.ToExactString(), "invoice");
            Equal("9500", result.Combined!.ToExactString(), "three trades");
            Equal("9500", result.Cash!.ToExactString(), "cash reconciliation");
            var moved = Calculate(f with { Gas = [supply with { Price = Gas("5") }] });
            Equal("-19000", moved.Toll!.ToExactString(), "gas mark");
            Equal("3500", moved.Gas[0].PurchaseValue!.ToExactString(), "purchase");
            Equal("9500", moved.Combined!.ToExactString(), "matching receipt");
            var node = Calculate(f with { Hours = [f.Hours[0] with { DayAhead = Power("48") }] });
            Equal("24000", node.Generation!.ToExactString(), "node 48 despite forward 50");
        });

        static TollDeliveryInput ChangeSlots(TollDeliveryInput f, Func<TollPowerSlot, int, TollPowerSlot> change) =>
            f with { Hours = [.. f.Hours.Select((h, i) => h with
                { Slots = [.. h.Slots.Select((s, j) => change(s, 12 * i + j))] })] };

        Check("TL-05/TL-07: permitted estimates cost the expected output while strict and overdue readings leave gaps", () =>
        {
            var f = FixtureFor(meter: _ => null, burn: null);
            var result = Calculate(f);
            var h = result.Hours.Single();
            Equal(true, h.Estimated, "estimated hour");
            Equal(false, h.Closed, "no physical close");
            Equal("500", h.Output!.ToExactString(), "expected MWh");
            Equal("3500", h.HolderFuel!.ToExactString(), "provisional fuel");
            Equal("1500", h.VariableCost!.ToExactString(), "O&M");
            Equal("9500", result.PlantMargin!.ToExactString(), "estimated margin");
            foreach (var gap in new[] { "reading_missing", "reading_overdue" })
            {
                var missing = Calculate(ChangeSlots(f, (s, i) => i == 0 ? s with { State = TollOutput.Missing, Gap = gap } : s));
                Equal(gap, missing.Hours[0].Slots[0].Gap, "native reason");
                Equal(null, missing.Gas[0].Required, "incomplete requirement");
                Equal(null, missing.Combined, "no partial total");
                Equal(11, missing.Hours[0].Slots.Count(s => s.DeviationAmount != null), "valid lines");
            }
        });

        Check("TL-05/TL-07: a late reading replaces just one estimate and a withdrawal reopens the hour", () =>
        {
            var f = FixtureFor(award: "480", meter: i => i == 11 ? null : "39", burn: "3276");
            var pending = Calculate(f);
            var h = pending.Hours.Single();
            Equal("469", h.Output!.ToExactString(), "429 actual plus 40 estimated");
            Equal(true, h.Estimated, "mixed estimate");
            Equal("3283", h.HolderFuel!.ToExactString(), "provisional fuel");
            Equal("3276", h.Burn!.ToExactString(), "independent meter");
            Equal(null, h.OwnerFuel, "split deferred");
            Equal("23120", pending.Generation!.ToExactString(), "DA and RT");
            Equal("1407", h.VariableCost!.ToExactString(), "O&M");
            Equal("8581", pending.PlantMargin!.ToExactString(), "before reading");
            var late = stamp with { Revision = 2, KnownAt = f.Cutoff.AddMinutes(1) };
            var corrected = ChangeSlots(f with { Cutoff = late.KnownAt }, (s, i) => i != 11 ? s :
                s with { State = TollOutput.Actual, MeterMwh = D("39"), Evidence = late });
            var actual = Calculate(corrected);
            Equal("468", actual.Hours[0].Output!.ToExactString(), "final MWh");
            Equal(true, actual.Hours[0].Closed, "meter and burn");
            Equal("8532", actual.PlantMargin!.ToExactString(), "corrected");
            Equal("-49", actual.PlantMargin.Subtract(pending.PlantMargin).ToExactString(), "delta");
            var withdrawn = late with { Revision = 3, KnownAt = late.KnownAt.AddMinutes(1) };
            var replay = Calculate(ChangeSlots(f with { Cutoff = withdrawn.KnownAt }, (s, i) => i == 11
                ? s with { Evidence = withdrawn } : s));
            Equal(pending.PlantMargin, replay.PlantMargin, "withdrawal");
            Equal(withdrawn, replay.Hours[0].Slots[^1].Input.Evidence, "new evidence at unchanged value");
            Equal(pending.PlantMargin, Calculate(f).PlantMargin, "prior cutoff");
            Refused("thermal_toll_delivery", () => Calculate(corrected with { Cutoff = f.Cutoff }));
        });

        Check("TL-04 TM-01/TM-02: Central fuel dates preserve both repeated hours and every five-minute reading", () =>
        {
            foreach (var (date, count, prior, total) in new[]
            {
                (day, 24, "35000", "84000"), (new DateOnly(2041, 3, 10), 23, "31500", "80500"),
                (new DateOnly(2041, 11, 3), 25, "38500", "87500")
            })
            {
                var f = FixtureFor(count, date, first: 0, step: 15);
                var r = Calculate(f with { Gas = [f.Gas[0] with { Price = Gas("3") }, f.Gas[1] with { Price = Gas("5") }] });
                Equal(12 * count, r.Hours.Sum(h => h.Slots.Length), "slots");
                Equal(date.AddDays(-1), r.Gas[0].Input.Day, "prior Central date");
                Equal(prior, r.Gas[0].Required!.ToExactString(), "first requirement");
                Equal(date, r.Gas[1].Input.Day, "second Central date");
                Equal("49000", r.Gas[1].Required!.ToExactString(), "14 hours");
                Equal(total, r.Gas[0].Required!.Add(r.Gas[1].Required!).ToExactString(), "day fuel");
                if (count == 24)
                {
                    Equal("12000", r.Hours.Select(h => h.Output!).Aggregate((a,b) => a.Add(b)).ToExactString(), "energy");
                    Equal("-350000", r.Gas[0].FuelInKind!.Add(r.Gas[1].FuelInKind!).ToExactString(), "in kind");
                }
                if (count == 25)
                {
                    Equal(1, r.Hours[1].Input.Interval.Occurrence, "first 01:00");
                    Equal(2, r.Hours[2].Input.Interval.Occurrence, "second 01:00");
                }
            }
        });

        Check("TL-05: open headroom follows revised awards, capped plan and dispatch in both directions", () =>
        {
            var open = FixtureFor(award: "300", available: "500", elapsed: 0);
            var h = Calculate(open).Hours.Single();
            Equal("200", h.ForwardEnergy.ToExactString(), "unawarded MWh");
            Equal("10000", h.ForwardRevenue!.ToExactString(), "toll projection");
            Equal("500", h.Output!.ToExactString(), "costs include headroom");
            Equal(null, h.Burn, "ignore early burn");
            var revised = open.Hours[0] with { AwardMw = D("400"), Evidence = stamp with { Revision = 2 } };
            Equal("100", Calculate(open with { Hours = [revised] }).Hours[0].ForwardEnergy.ToExactString(), "revised");
            Equal("200", Calculate(open).Hours[0].ForwardEnergy.ToExactString(), "prior award");
            var cap = Calculate(FixtureFor(award: null, available: "350", elapsed: 0));
            Equal("350", cap.Hours[0].ForwardEnergy.ToExactString(), "unawarded availability");
            Equal("2450", cap.Gas[0].Required!.ToExactString(), "fuel without award");
            var up = Calculate(FixtureFor(award: "300", instruction: "400", elapsed: 0));
            Equal("0", up.Hours[0].ForwardEnergy.ToExactString(), "instruction above");
            Equal("400", up.Hours[0].Output!.ToExactString(), "dispatch drives costs");
            var down = Calculate(FixtureFor(instruction: "300", elapsed: 0));
            Equal("0", down.Hours[0].ForwardEnergy.ToExactString(), "instruction below");
            Equal("-200", down.Hours[0].Deviation!.ToExactString(), "negative deviation");
            Equal("9000", down.Generation!.ToExactString(), "no offset");
        });

        Check("TL-05: instruction alone is planning only and explicit zero assigns sales to generation", () =>
        {
            var gap = Calculate(FixtureFor(award: null, instruction: "400", elapsed: 0));
            Equal("no_award", gap.Hours[0].Slots[0].Gap, "missing award");
            Equal("400", gap.Hours[0].Output!.ToExactString(), "planning MWh");
            Equal("2800", gap.Hours[0].PlanningFuel!.ToExactString(), "planning MMBtu");
            Equal(null, gap.Gas[0].Required, "no valued requirement");
            Equal(null, gap.Hours[0].VariableCost, "no cost");
            Equal("0", gap.Hours[0].ForwardRevenue!.ToExactString(), "no sale");
            Equal(null, gap.Toll, "toll only");
            Equal(null, gap.Combined, "combined");
            var zero = Calculate(FixtureFor(award: "0", instruction: "400", elapsed: 0));
            Equal("-11200", zero.Gas[0].FuelInKind!.ToExactString(), "fuel");
            Equal("-1200", zero.TollCash!.ToExactString(), "O&M");
            Equal("-12400", zero.Toll!.ToExactString(), "explicit zero");
            Equal("32000", zero.Generation!.ToExactString(), "open deviation");
            var delivered = Calculate(FixtureFor(award: "0"));
            Equal("40000", delivered.Generation!.ToExactString(), "actual deviation");
            Equal("0", delivered.Hours[0].ForwardEnergy.ToExactString(), "no delivered toll energy");
        });

        Check("TL-07: burn revisions allocate excess, savings and idle burn without changing generation", () =>
        {
            var f = FixtureFor(burn: "4000");
            var g = Calculate(f);
            var h = g.Hours.Single();
            Equal("8", h.ActualHeatRate!.Value.Numerator.ToString(), "actual heat rate");
            Equal("1", h.ActualHeatRate.Value.Denominator.ToString(), "per MWh");
            Equal("3500", h.ContractFuel!.ToExactString(), "contract amount");
            Equal("500", h.Variance!.ToExactString(), "excess");
            Equal("2000", h.Variance.Times(Gas("4")).ToExactString(), "variance value");
            Equal("3500", h.HolderFuel!.ToExactString(), "guarantee");
            Equal("500", h.OwnerFuel!.ToExactString(), "owner supplies excess");
            Equal("9500", g.PlantMargin!.ToExactString(), "guaranteed");
            var metered = f.Terms with { FuelRule = TollFuelRule.Metered };
            var m = Calculate(f with { Terms = metered });
            Equal("4000", m.Hours[0].HolderFuel!.ToExactString(), "measured");
            Equal("0", m.Hours[0].OwnerFuel!.ToExactString(), "no residual");
            Equal("7500", m.PlantMargin!.ToExactString(), "metered");
            var corrected = f.Hours[0].Burn!.Value with { Value = D("3250"), Revision = 2 };
            var saving = Calculate(f with { Hours = [f.Hours[0] with { Burn = corrected }] });
            Equal("-250", saving.Hours[0].OwnerFuel!.ToExactString(), "owner keeps savings");
            Equal(g.Generation, saving.Generation, "no change to revenue");
            Equal(g.PlantMargin, Calculate(f).PlantMargin, "original burn");
            var idle = Calculate(FixtureFor(meter: _ => "0", burn: "20")).Hours.Single();
            Equal("20", idle.OwnerFuel!.ToExactString(), "idle burn");
            Equal(null, idle.ActualHeatRate, "undefined");
            var absent = FixtureFor(burn: null);
            var pending = Calculate(absent);
            Equal(false, pending.Hours[0].Closed, "incomplete");
            Equal("9500", pending.PlantMargin!.ToExactString(), "guarantee retained");
            var gap = Calculate(absent with { Terms = metered });
            Equal("burn_missing", gap.Hours[0].FuelGap, "required burn");
            Equal("3500", gap.Hours[0].ContractFuel!.ToExactString(), "contract known");
            Equal(null, gap.Hours[0].HolderFuel, "allocation withheld");
            Equal(null, gap.PlantMargin, "margin withheld");
        });

        TollDeliveryInput Covered(TollDeliveryInput f, string implied, params TollSupply[] supply)
        {
            var coverage = new TollCommitment(site, point, f.Gas.Single().Day,
                f.Hours[0].Interval.Start, f.Hours[^1].Interval.End, f.At, f.Cutoff,
                f.Plan.Terms.GuaranteedFuel.IncrementalHeatRate, Fuel(implied), [.. supply.Select(s => s.Obligation)]);
            return f with { Gas = [f.Gas.Single() with { Supply = [.. supply], Commitment = coverage }] };
        }

        Check("TL-10 RT-05/11: an outage leaves the purchase intact and replacement inside signed deviation", () =>
        {
            var open = FixtureFor(available: "0", rt: "100", elapsed: 0);
            var r = Calculate(open);
            Equal("0", r.Hours[0].Output!.ToExactString(), "expected");
            Equal("0", r.Hours[0].ForwardEnergy.ToExactString(), "derated plan");
            Equal("-25000", r.Generation!.ToExactString(), "open");
            var bump = Calculate(FixtureFor(available: "0", rt: "101", elapsed: 0));
            Equal("-500", bump.Generation!.Subtract(r.Generation).ToExactString(), "open mark sensitivity");
            var ended = FixtureFor(available: "0", meter: _ => "0", burn: "0", rt: "100");
            var result = Calculate(Covered(ended, "3500", purchase));
            Equal("-25000", result.Combined!.ToExactString(), "no duplicate cost");
            Equal("50000", result.Hours[0].Replacement!.ToExactString(), "exposure");
            Equal("0", result.Hours[0].VariableCost!.ToExactString(), "no variable cost");
            var fuel = result.Gas.Single();
            Equal("0", fuel.Required!.ToExactString(), "no fuel");
            Equal("0", fuel.OpenFuel!.ToExactString(), "confirmed");
            Equal("0", fuel.PipelineCut!.ToExactString(), "scheduled");
            Equal("-3500", fuel.Change!.ToExactString(), "dispatch change");
            Equal("-3500", fuel.ScheduledBalance!.ToExactString(), "surplus");
            Equal(null, fuel.BurnLessAllocation, "partial gas day");
            var low = Calculate(ChangeSlots(ended, (s, _) => s with
                { RealTime = Power("15"), Evidence = stamp with { Revision = 2 } }));
            Equal("17500", low.Generation!.ToExactString(), "low replacement price");
            Equal(fuel.Required, low.Gas[0].Required, "unchanged fuel");
            Equal("0", low.Hours[0].Slots[0].Input.MeterMwh!.Value.ToString(), "unchanged reading");
            Equal(2, low.Hours[0].Slots[0].Input.Evidence.Revision, "corrected line");
            Equal("-25000", Calculate(ended).Generation!.ToExactString(), "prior prices");
        });

        Check("TL-10 RT-02/15: an actual above the derate changes revenue and guaranteed fuel", () =>
        {
            var f = FixtureFor(available: "400", meter: i => i < 4 ? "33.34" : "33.33", burn: "2800");
            var r = Calculate(f);
            Equal("17000", r.Generation!.ToExactString(), "derated");
            Equal("1200", r.Hours[0].VariableCost!.ToExactString(), "O&M");
            Equal("4600", r.PlantMargin!.ToExactString(), "first margin");
            var corrected = Calculate(ChangeSlots(f, (s, i) => i != 0 ? s : s with
                { MeterMwh = D("43.34"), Evidence = stamp with { Revision = 2 } }));
            Equal("800", corrected.Generation!.Subtract(r.Generation).ToExactString(), "RT change");
            Equal("2870", corrected.Hours[0].ContractFuel!.ToExactString(), "contract correction");
            Equal("-70", corrected.Hours[0].OwnerFuel!.ToExactString(), "owner");
            Equal("1230", corrected.Hours[0].VariableCost!.ToExactString(), "revised O&M");
            Equal("5090", corrected.PlantMargin!.ToExactString(), "corrected");
            Equal("490", corrected.PlantMargin.Subtract(r.PlantMargin).ToExactString(), "delta");
            var negative = Calculate(ChangeSlots(f, (s, _) => s with { RealTime = Power("-20") }));
            Equal("27000", negative.Generation!.ToExactString(), "signed RT");
            Equal("-2000", negative.Hours[0].Replacement!.ToExactString(), "signed replacement");
            Equal(r.PlantMargin, Calculate(f).PlantMargin, "before correction");
        });

        TollDeliveryInput Remedy(TollDeliveryInput f) => f with { Terms = f.Terms with
            { Fee = new(new(D("1000000"), thermal.Currency), payment), CreditRate = new(D("10"), powerUnit) } };
        TollOutage Owner(string? value) => new(stamp, TollOutageCause.OwnerForced, value is null ? null : D(value));

        Check("TL-12: only ended, jointly evidenced owner losses reduce the monthly payment", () =>
        {
            var baseFee = Remedy(FixtureFor(2));
            var f = ChangeSlots(baseFee, (s, i) => i >= 12 ? s :
                s with { AvailableMw = D("0"), Outages = [Owner("0")] });
            var fee = Calculate(f).Fees.Single();
            Equal(true, fee.Closed, "missing availability elsewhere permits closure");
            Equal(At("2041-02-10T00:00:00Z"), fee.PaymentAt, "payment");
            Equal("-1000000", fee.Charge.ToExactString(), "gross");
            Equal("5000", fee.Credit.ToExactString(), "credit");
            Equal("995000", fee.NetFee.ToExactString(), "net");
            var contracted = Calculate(f with { Terms = f.Terms with { Contracted = thermal.Mw("450") } });
            Equal("4500", contracted.Fees[0].Credit.ToExactString(), "contracted capacity");
            foreach (var cause in new[] { TollOutageCause.Planned, TollOutageCause.Dispatch,
                TollOutageCause.FuelSupply, TollOutageCause.Unspecified })
            {
                var other = ChangeSlots(f, (s, _) => s with { Outages = [Owner("0") with { Cause = cause }] });
                Equal("0", Calculate(other).Fees[0].Credit.ToExactString(), "excluded cause");
            }
            var revised = ChangeSlots(f, (s, i) => i >= 12 ? s : s with
                { AvailableMw = D("400"), Evidence = stamp with { Revision = 2 } });
            var corrected = Calculate(revised).Fees.Single();
            Equal("999000", corrected.NetFee.ToExactString(), "revised");
            Equal("-4000", corrected.Credit.Subtract(fee.Credit).ToExactString(), "credit delta");
            var later = stamp with { Revision = 2, KnownAt = f.Cutoff.AddHours(1) };
            var withdrawal = Owner(null) with { Evidence = later };
            var history = ChangeSlots(f, (s, i) => i >= 12 ? s : s with { Outages = [withdrawal, Owner("0")] });
            Equal(fee, Calculate(history).Fees.Single(), "before withdrawal");
            Equal("1000000", Calculate(history with { Cutoff = later.KnownAt }).Fees[0].NetFee.ToExactString(), "withdrawn");
            Equal("1000000", Calculate(f with { Terms = f.Terms with { CreditRate = null } }).Fees[0].NetFee.ToExactString(), "no remedy");
            foreach (var v in new[] { "500", null })
                Equal("0", Calculate(ChangeSlots(f, (s, _) => s with { AvailableMw = v is null ? null : D(v) }))
                    .Fees[0].Credit.ToExactString(), "idle or absent");
            var full = ChangeSlots(Remedy(FixtureFor(200, available: "0")), (s, _) => s with { Outages = [Owner("0")] });
            Equal("0", Calculate(full).Fees.Single().NetFee.ToExactString(), "200 hours exhaust the cap");
            var excess = full.Terms with { CreditRate = new(D("11"), powerUnit) };
            Equal("1000000", Calculate(full with { Terms = excess }).Fees[0].Credit.ToExactString(), "no overpayment");
            var accruing = ChangeSlots(Remedy(FixtureFor(2, available: "0", elapsed: 60)), (s, _) => s with { Outages = [Owner("0")] });
            var accrued = Calculate(accruing).Fees.Single();
            Equal(false, accrued.Closed, "still open");
            Equal("5000", accrued.Credit.ToExactString(), "only one hour elapsed");
            var split = Calculate(Remedy(FixtureFor(2, new(2041, 1, 31), 23)));
            Equal(2, split.Fees.Length, "local months");
            Equal("1000000", split.Fees[1].NetFee.ToExactString(), "full partial month");
        });

        Check("TL-04/TL-10/TL-12 TM-11: the pipeline cut reduces scheduled cover without owner credit", () =>
        {
            var f = ChangeSlots(Remedy(FixtureFor(14, elapsed: 0)), (s, i) =>
                i < 48 ? s with { AvailableMw = D("0") } : s);
            var supply = purchase with { Confirmed = Fuel("49000"), Scheduled = Fuel("35000"), Allocated = null, Purchase = null };
            var input = Covered(f, "49000", supply);
            var r = Calculate(input);
            var coverage = r.Gas.Single();
            Equal("0", coverage.OpenFuel!.ToExactString(), "against confirmation");
            Equal("14000", coverage.PipelineCut!.ToExactString(), "cut");
            Equal("-14000", coverage.Change!.ToExactString(), "output change");
            Equal("35000", coverage.Required!.ToExactString(), "holder");
            Equal("0", coverage.ScheduledBalance!.ToExactString(), "outstanding");
            Equal("190000", r.Generation!.ToExactString(), "open revenue");
            Equal("0", r.Fees[0].Credit.ToExactString(), "pipeline alone");
            Equal("1000000", r.Fees[0].NetFee.ToExactString(), "full fee");
            var ended = ChangeSlots(input with { At = f.Hours[^1].Interval.End }, (s, i) => s with
                { State = TollOutput.Actual, MeterMwh = i < 48 ? D("0") : s.MeterMwh });
            Equal("0", Calculate(ended).Fees[0].Credit.ToExactString(), "ended cut");
            var both = ChangeSlots(ended, (s, i) => i < 12 ? s with { Outages = [Owner("400")] } : s);
            Equal("1000", Calculate(both).Fees[0].Credit.ToExactString(), "owner only");
        });

        Check("TL-05: add five-minute deviations exactly and leave only open headroom on the toll", () =>
        {
            var f = FixtureFor(step: 15, award: "480", meter: _ => "39", elapsed: 30);
            var mixed = ChangeSlots(f, (s, i) => i == 0 ? s with { RealTime = Power("100") } : s);
            var r = Calculate(mixed);
            Equal("23500", r.Generation!.ToExactString(), "one short at 100 and five at 80");
            Equal("484", r.Hours[0].Output!.ToExactString(), "234 actual plus 250 open");
            Equal("10", r.Hours[0].ForwardEnergy.ToExactString(), "half the headroom");
            Equal("500", r.Hours[0].ForwardRevenue!.ToExactString(), "half-hour projection");
            Equal("117", r.Hours[0].Slots.Take(3).Select(s => s.Output!).Aggregate((a,b) => a.Add(b)).ToExactString(), "first quarter");
            var missing = Calculate(ChangeSlots(f, (s, i) => i == 0 ? s with { RealTime = null } : s));
            Equal("real_time_price", missing.Hours[0].Slots[0].Gap, "missing fixing");
            Equal(null, missing.Combined, "no total");
            var mark = Calculate(ChangeSlots(FixtureFor(available: "0", elapsed: 0), (s, _) => s with { RealTime = null }));
            Equal("no_real_time_mark", mark.Hours[0].Slots[0].Gap, "required mark");
            var ended = FixtureFor();
            var due = Calculate(ended with { At = At("2041-02-10T00:00:00Z") });
            Equal("0", due.Generation!.ToExactString(), "paid month");
            Equal("0", due.Hours[0].ForwardRevenue!.ToExactString(), "never restored");
            var receipt = new TollDetermination(day, 1, new string('a', 64));
            var started = Calculate(ended with { Hours = [ended.Hours[0] with
                { StartCharge = new(D("500"), thermal.Currency), Determination = receipt }] });
            Equal("9000", started.PlantMargin!.ToExactString(), "one evidenced start");
            Equal(receipt, started.Hours[0].Input.Determination, "determination reference");
        });

        Check("TL-04: partial schedules, missing marks and unmatched receipts stay visible", () =>
        {
            var f = FixtureFor();
            var extra = purchase with { Obligation = Guid.NewGuid(), Scheduled = null, Purchase = null };
            var partial = Calculate(Covered(f, "3500", purchase, extra)).Gas.Single();
            Equal("-3500", partial.OpenFuel!.ToExactString(), "against confirmation");
            Equal("-3500", partial.ProvisionalBalance!.ToExactString(), "provisional");
            Equal(null, partial.PipelineCut, "unknown cut");
            Equal(null, partial.ScheduledBalance, "partial");
            var zero = Calculate(Covered(f, "3500", purchase with { Scheduled = Fuel("0") }));
            Equal("3500", zero.Gas[0].ScheduledBalance!.ToExactString(), "explicit zero");
            var whole = Calculate(Covered(FixtureFor(24), "84000", purchase with { Allocated = Fuel("83000") }));
            Equal("1000", whole.Gas[0].BurnLessAllocation!.ToExactString(), "whole gas day");
            var mismatched = Calculate(Covered(f, "3500", purchase) with { Cutoff = f.Cutoff.AddHours(1) });
            Equal(false, mismatched.Gas[0].Matched, "different cutoff");
            Equal(null, mismatched.Gas[0].Change, "cannot reconcile");
            var market = Covered(f, "3500", purchase).Gas.Single();
            var wrong = market with { Commitment = market.Commitment! with { Resource = point } };
            Equal(false, Calculate(f with { Gas = [wrong] }).Gas[0].Matched, "different plant");
            var unpriced = Calculate(f with { Gas = [f.Gas[0] with { Price = null, Supply = [purchase] }] });
            Equal(null, unpriced.Combined, "missing mark");
            Equal("9500", unpriced.Cash!.ToExactString(), "cash still traceable");
            var unknown = purchase with { Purchase = purchase.Purchase! with { Trade = Guid.Empty } };
            Equal(null, Calculate(Covered(f, "3500", unknown)).Combined, "unknown purchase");
            Refused("thermal_toll_delivery", () => Calculate(Covered(f, "3500", purchase, purchase)));
        });

        Check("TL-05/TL-07: require one whole holder, one site, a flat contract and an exact native grid", () =>
        {
            var f = FixtureFor();
            var pair = f.Terms.Pair;
            void Reject(TollDeliveryInput input) => Refused("thermal_toll_delivery", () => Calculate(input));
            var wrongCatalog = site with { Revision = site.Revision with { CatalogId = Guid.NewGuid() } };
            foreach (var wrong in new[] { pair with { Perspective = ThermalTollPerspective.Writer },
                pair with { DeskProfile = Guid.Empty },
                pair with { Position = pair.Position with { Location = wrongCatalog } },
                pair with { SignedMeter = true }, pair with { OverlappingClaim = true },
                pair with { Holder = pair.Holder with { Location = point }, Position = pair.Position with { Location = point } },
                pair with { Position = pair.Position with { Share = D("0.5") } },
                pair with { Position = pair.Position with { Book = Guid.NewGuid() } },
                pair with { Position = pair.Position with { Entity = Guid.NewGuid() } },
                pair with { Position = pair.Position with { Location = point } },
                pair with { Position = pair.Position with { To = f.At.AddMinutes(-5) } } })
                Reject(f with { Terms = f.Terms with { Pair = wrong } });
            var anotherRevision = site with { Revision = site.Revision with { RevisionId = Guid.NewGuid() } };
            var sameSite = pair with { Position = pair.Position with { Location = anotherRevision } };
            Equal("9500", Calculate(f with { Terms = f.Terms with { Pair = sameSite } }).Combined!.ToExactString(),
                "same reference catalog and location across revisions");
            Reject(f with { Plan = f.Plan with { Terms = f.Plan.Terms with { GuaranteedFuel = thermal.FuelTerms("7", "1", "0") } } });
            Reject(ChangeSlots(f, (s, i) => i == 1 ? f.Hours[0].Slots[0] : s));
            Reject(ChangeSlots(f, (s, _) => s with { ExpectedMw = D("400") }));
            var draw = Calculate(ChangeSlots(f, (s, i) => i == 0 ? s with { MeterMwh = D("-1") } : s));
            Equal("reading_out_of_range", draw.Hours[0].Slots[0].Gap, "station draw");
            Equal(null, draw.Combined, "invalid output");
        });

        Check("TL-05: a missing forward leaves the award visible and missing day-ahead prices preserve RT", () =>
        {
            var open = FixtureFor(award: "300", elapsed: 0);
            var gap = Calculate(ChangeSlots(open, (s, _) => s with { Forward = null }));
            Equal("no_power_forward", gap.Hours[0].Slots[0].Gap, "toll gap");
            Equal(null, gap.Toll, "no invented toll value");
            Equal("15000", gap.Generation?.ToExactString(), "award intact");
            Equal(null, gap.Combined, "cannot combine");
            var actual = FixtureFor();
            var unpriced = Calculate(actual with { Hours = [actual.Hours[0] with { DayAhead = null }] });
            Equal(null, unpriced.Generation, "no substitute");
            Equal("day_ahead_price", unpriced.Hours[0].DayAheadGap, "absent node price");
            Equal("0", unpriced.Hours[0].Slots[0].ForwardRevenue!.ToExactString(), "no reversion");
            Equal(12, unpriced.Hours[0].Slots.Count(s => s.DeviationAmount is not null), "valid RT lines");
        });
    }
}
