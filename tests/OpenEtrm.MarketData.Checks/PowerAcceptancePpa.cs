using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;
using static PpaAcceptanceFixture;

internal sealed partial class PowerAcceptanceChecks
{
    private void Ppa()
    {
        Check("PPA-11: virtual PPA realises both payments at metered volume and actual prices", () =>
        {
            var fixture = new PpaAcceptanceFixture();
            var terms = fixture.Terms(fixture.Volume);
            var receive = new FloatingSide(Guid.NewGuid(), terms,
                new(fixture.C("synthetic_energy"), D("1"), new(D("0"), fixture.EnergyPrice), null),
                SyntheticSideCalendars.Interval(terms, true));
            var pay = new FixedSide(Guid.NewGuid(), terms, new FlatPrice(new(D("50"), fixture.EnergyPrice)),
                SyntheticSideCalendars.Interval(terms, false));
            var instrument = new PpaInstrument(Guid.NewGuid(), fixture.Definitions, fixture.Reference,
                [new(new(PpaRole.IndexedPayment), receive, D("1")), new(new(PpaRole.StrikePayment), pay, D("-1"))],
                false, "ppa_instrument_v2");

            (string Mwh, string Price, string Floating, string Fixed, string Net)[] hours =
            [
                ("20", "40",   "800", "-1000", "-200"),
                ("30", "60",  "1800", "-1500",  "300"),
                ("40", "80",  "3200", "-2000", "1200"),
                ("10", "-10", "-100",  "-500", "-600")
            ];
            var end = fixture.From.AddHours(hours.Length);
            int Index(PowerInterval hour) => (int)(hour.Start - fixture.From).TotalHours;
            var market = fixture.Market(end, actuals: h => h.Start < end ? hours[Index(h)].Price : null);
            var meter = fixture.Meter(h => h.Start < end ? hours[Index(h)].Mwh : null, end);
            // Scaling the per-MW valuation by the generator's full capacity recovers the metered MWh.
            var value = ValuePpa(fixture, market, instrument, end, capacityMw: "200", meter);
            Equal(8, value.Rows.Length, "payment rows");
            for (var i = 0; i < hours.Length; i++)
            {
                var expected = hours[i];
                var rows = value.Rows.Where(r => r.Interval.Start == fixture.From.AddHours(i)).ToArray();
                var floating = rows.Single(r => r.SideId == receive.Id);
                var strike = rows.Single(r => r.SideId == pay.Id);
                foreach (var row in rows)
                {
                    Equal(ComponentKind.Payment, row.Kind, "row kind");
                    Equal(VolumeState.Metered, row.QuantityState, "quantity source");
                    Equal(expected.Mwh, row.Quantity.ToExactString(), "metered MWh");
                    Equal(EconomicClass.Realised, row.Class, "payment class");
                }
                Equal(RowPriceState.Actual, floating.PriceComponents.Single().State, "index price source");
                Equal(expected.Floating, floating.Amount.ToExactString(), $"hour {i + 1} floating");
                Equal(expected.Fixed, strike.Amount.ToExactString(), $"hour {i + 1} strike");
                Equal(expected.Net, floating.Amount.Add(strike.Amount).ToExactString(), $"hour {i + 1} net");
            }
            Equal("700", value.RealisedCash.ToExactString(), "realised cash");
            Equal("700", value.ValueExcludingOverdue.ToExactString(), "contract value");
        });
    }
}
