using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Crude;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

// The expected amounts are worked by hand from the trade terms, never read back from the implementation: buy 10,000 barrels at
// 70.00 with the price at 71.00, then sell 3,000 of them at 72.50.
internal static class CrudeHeldValueChecks
{
    private static readonly DateTimeOffset From = new(2041, 1, 10, 0, 0, 0, TimeSpan.Zero), To = new(2041, 1, 20, 0, 0, 0, TimeSpan.Zero);
    private static ExactDecimal D(string value) => ExactDecimal.Parse(value);

    internal static void Run()
    {
        PurchaseThenSale();
        ExpiredWindow();
        ReceiptAndReleaseShareOneQuantity();
        CashStaysAtFaceValue();
        RoundedInvoices();
        ExplicitHeldFacts();
        Console.WriteLine("PASS crude held value: each barrel counts once from booking to collection, an expired window leaves an incomplete subtotal and cash keeps its face value");
    }

    internal static void InspectSchedules(Action<SidedInstrument, SideValuationContext> inspect)
    {
        var market = new Market("71"); var booked = market.Booked("70", 1, "0.5"); var at = From.AddDays(2);
        Guid trade = Guid.NewGuid(), binding = Guid.NewGuid();
        var facts = market.Held("10000", "4000", "0", [market.Settled("200000"), market.Settled("-3")]);
        inspect(booked.Instrument, market.Held(booked.Instrument, at, new UndeliveredState(trade, binding, null, facts.Open)));
        var cash = booked.Instrument.AcceptedCash();
        inspect(cash, market.Held(cash, at, new AcceptedCashState(trade, binding, null, facts.Accepted, facts.Settled)));
        var stock = market.Stock();
        inspect(stock, market.Held(stock, at));
    }

    private static void PurchaseThenSale()
    {
        var market = new Market("71");
        var purchase = market.Booked("70", 1); var sale = market.Booked("72.5", -1);
        CrudeHeldQuantities Bought(string accepted, string paid = "0", string released = "0") =>
            market.Held("10000", accepted, released, [market.Settled(paid)]);
        var none = market.Held("3000", "0", "0", [market.Settled("0")]);

        market.Expect("before delivery", From.AddDays(-1), [(purchase, Bought("0"))], "0", "10000", "0", "0", "10000");
        market.Expect("4,000 received", From.AddDays(2), [(purchase, Bought("4000"))], "4000", "6000", "284000", "-280000", "10000");
        market.Expect("all received", From.AddDays(4), [(purchase, Bought("10000"))], "10000", "0", "710000", "-700000", "10000");
        market.Expect("purchase paid", From.AddDays(5), [(purchase, Bought("10000", "700000"))], "10000", "0", "710000", "0", "10000");
        market.Expect("sale booked", From.AddDays(6), [(purchase, Bought("10000", "700000")), (sale, none)], "10000", "4500", "710000", "0", "7000");
        market.Expect("sale dispatched", From.AddDays(7), [(purchase, Bought("10000", "700000")),
            (sale, market.Held("3000", "3000", "0", [market.Settled("0")]))], "7000", "0", "497000", "217500", "7000");
        market.Expect("sale collected", From.AddDays(8), [(purchase, Bought("10000", "700000")),
            (sale, market.Held("3000", "3000", "0", [market.Settled("-217500")]))], "7000", "0", "497000", "0", "7000");
    }

    // The last ten barrels are still due when the window ends. The contract part is unavailable, the rest stays visible.
    private static void ExpiredWindow()
    {
        foreach (var (mark, stock, subtotal, open) in new[] { ("69", "689310", "-9990", "-10"), ("70", "699300", "0", "0"), ("71", "709290", "9990", "10") })
        {
            var market = new Market(mark); var purchase = market.Booked("70", 1);
            var short10 = market.Held("10000", "9990", "0", [market.Settled("699300")]);
            var inside = market.Value(To.AddTicks(-10), [(purchase, short10)], "9990");
            Equal(inside.Contract, open); Equal(inside.Stock, stock); Equal(inside.Cash, "0");
            Equal(inside.Contract.Add(inside.Stock).Subtract(Amount("699300", market)), Sum(subtotal, open));
            Equal(inside.Exposure, "10000");
            Reject("crude_delivery_unresolved", () => market.Value(To, [(purchase, short10)], "9990"));
            Equal(market.Value(To, [], "9990").Stock, stock);
            Equal(market.Value(To, [(purchase, short10)], "9990", cashOnly: true).Cash, "0");
            var released = market.Held("10000", "9990", "10", [market.Settled("699300")]);
            var after = market.Value(To, [(purchase, released)], "9990");
            Equal(after.Contract, "0"); Equal(after.Stock.Subtract(Amount("699300", market)), subtotal); Equal(after.Exposure, "9990");
        }
        var late = new Market("71");
        var final = late.Value(To.AddDays(1), [(late.Booked("70", 1), late.Held("10000", "10000", "0", [late.Settled("699300")]))], "10000");
        Equal(final.Stock, "710000"); Equal(final.Cash, "-700"); Equal(final.Contract, "0");
    }

    private static void ReceiptAndReleaseShareOneQuantity()
    {
        var market = new Market("71");
        Reject("crude_held_quantity", () => market.Held("10000", "9991", "10", [market.Settled("0")]));
        Reject("crude_held_quantity", () => market.Held("10000", "0", "10001", [market.Settled("0")]));
        Reject("crude_held_quantity", () => market.Held("10000", "-1", "0", [market.Settled("0")]));
        if (market.Held("10000", "9990", "10", [market.Settled("0")]).Open.Amount != default)
            throw new Exception("Accepted and released barrels must close exactly the booked quantity.");
    }

    // The booked payment date is five days after the window. An unpaid amount is neither assumed paid nor refused after it.
    private static void CashStaysAtFaceValue()
    {
        var market = new Market("71"); var purchase = market.Booked("70", 1, "0.5");
        foreach (var at in new[] { To.AddDays(4), To.AddDays(5), To.AddDays(5).AddHours(3), To.AddDays(9) })
            Equal(market.Value(at, [(purchase, market.Held("10000", "10000", "0", [market.Settled("200000"), market.Settled("0")]))], "0").Cash, "-505000");
        var owed = market.Value(To.AddDays(9), [(purchase, market.Held("10000", "10000", "0", [market.Settled("0"), market.Settled("0")]))], "0");
        Equal(owed.Cash, "-705000"); Equal(owed.Exposure, "0");
    }

    // An issued invoice is owed at its rounded amount, so paying it in full leaves nothing behind.
    private static void RoundedInvoices()
    {
        var market = new Market("71"); var purchase = market.Booked("70.333", 1);
        var terms = market.CashTerms("70.333", "10000");
        var receipt = new CrudeAcceptedReceipt(Guid.NewGuid(), From, new(D("0.1"), market.Quantity), terms.Grade, terms.Location, CrudeReceiptTitle.Transferred);
        var invoice = new CrudeCashInvoice(Guid.NewGuid(), CrudeCashComponent.Consideration, receipt.Id, 1, null, From);
        CrudeHeldQuantities Held(ImmutableArray<CrudeCashInvoice> invoices, params CrudeCashPayment[] payments) =>
            CrudeHeldQuantities.From(CrudeReceiptCash.Reconcile(terms, [receipt], [], [], invoices, [..payments], From.AddDays(1)),
                terms.ContractQuantity, new(default, market.Quantity));
        Equal(market.Value(From.AddDays(1), [(purchase, Held([]))], "0").Cash, "-7.0333");
        Equal(market.Value(From.AddDays(1), [(purchase, Held([invoice]))], "0").Cash, "-7.03");
        Equal(market.Value(From.AddDays(1), [(purchase, Held([invoice], new CrudeCashPayment(Guid.NewGuid(), invoice.Id, new(D("-7"), market.Currency), From)))], "0").Cash, "-0.03");
        Equal(market.Value(From.AddDays(1), [(purchase, Held([invoice], new CrudeCashPayment(Guid.NewGuid(), invoice.Id, new(D("-7.03"), market.Currency), From)))], "0").Cash, "0");
    }

    private static void ExplicitHeldFacts()
    {
        var market = new Market("71"); var purchase = market.Booked("70", 1);
        Reject("crude_delivery_lifecycle", () => market.Value(From, [(purchase, null)], "0"));
        Equal(market.Value(From.AddTicks(-10), [(purchase, null)], "0").Contract, "10000");
        Reject("crude_held_cash", () => market.Value(From, [(purchase, market.Held("10000", "4000", "0", []))], "0"));
        Reject("crude_held_cash", () => market.Held("10000", "0", "0", [market.Settled("1")]));
    }

    private sealed record Booked(RetainedCrudeInstrument Instrument, string Quantity);
    private sealed record Result(ExactMoney Contract, ExactMoney Stock, ExactMoney Cash, ExactMoney Exposure);

    private sealed class Market
    {
        private readonly DefinitionRevision definitions = new(Guid.NewGuid(), Guid.NewGuid());
        private readonly ReferenceRevision reference = new(Guid.NewGuid(), Guid.NewGuid());
        private readonly CrudeValuationAssignment assignment;
        private readonly CurveModel model;
        private readonly MarketSeries series;
        private readonly string mark;
        private ReferenceKey R(string code) => new(reference, code);
        internal ReferenceKey Quantity => assignment.Quantity.Key;
        internal ReferenceKey Currency => assignment.Quote.Currency;

        internal Market(string mark)
        {
            this.mark = mark;
            var quantity = new QuantitySpecification(R("standard_barrels"), R("synthetic_crude"), R("standard_60f"), R("barrel"), R("volume"));
            var quote = new QuoteSpecification(R("quote"), QuoteKind.Outright, R("usd"), quantity.Key, D("1"), D("0.001"), D("0.001"), D("-1000"), D("1000"));
            var contract = new MarketContract(new(definitions, Guid.NewGuid()), ContractKind.Forward, new(2041, 1, 1), new(2041, 2, 1),
                new DateTimeOffset(2041, 2, 1, 0, 0, 0, TimeSpan.Zero), null);
            series = new(new(definitions, Guid.NewGuid()), contract.Key, quote.Key, null);
            var location = new CrudeDeliveryLocation(R("terminal"), R("tank"));
            var curve = new Curve(new(definitions, "grade"), quote.Key, location.CustodyPoint, R("uniform"), new(SettlementKind.Index, R("index"), null),
                CurveRule.Direct, [contract.Key], [], ObservationRole.TraderMark, R("source"), null);
            model = new(definitions, reference, [quantity], [quote], [contract], [curve], [], [], [series]);
            assignment = new(R("assignment"), quantity.Commodity, R("grade"), location, quantity, R("utc"), D("60"), "fahrenheit",
                PriceSettlementSelection.CurveTarget(R("index")), quote, new(new(curve.Key, contract.Key), contract),
                new(R("index"), quote.Key, contract.DeliveryFrom, contract.DeliveryTo, contract.Expiry, series.Key, R("source"), IndexFixing.SupportedImplementation));
        }

        internal ExactMoney Settled(string amount) => ExactMoney.Parse(amount, Currency);
        internal CrudeHeldQuantities Held(string booked, string accepted, string released, ImmutableArray<ExactMoney> settled) =>
            new(new(D(booked), Quantity), new(D(accepted), Quantity), new(D(released), Quantity), settled);

        internal CrudePhysicalCashTerms CashTerms(string price, string quantity) => new(CrudeReceiptCash.Implementation, Guid.NewGuid(), Guid.NewGuid(),
            assignment.Location, assignment.Grade, assignment.Quantity, D("60"), "fahrenheit", new(D(quantity), Quantity), new(From, To), To.AddDays(5),
            new(new UnitPrice(D(price), new PriceUnit(Currency, Quantity, D("1"))), D("-1")), null, new(CrudeReceiptCash.RoundingImplementation, 2, CashTieRule.ToEven));

        internal Booked Booked(string price, int direction, string? fee = null)
        {
            var physical = new PhysicalCrudeSide(Guid.NewGuid(), assignment, From, To, default, SyntheticSideCalendars.Physical());
            FixedSide Cash(string amount)
            {
                var period = new FixedSidePeriod(physical.DeliveryDateFrom, physical.DeliveryDateTo, To.AddDays(5), new(1, 1), null) { DeliveryCompletionAt = To };
                return new(Guid.NewGuid(), new FlatPrice(new UnitPrice(D(amount), assignment.Quote)), assignment.Quote, physical.UnitQuantity, [period],
                    SyntheticSideCalendars.FixedPeriods([period]));
            }
            var sign = D(direction == 1 ? "1" : "-1"); var opposite = D(direction == 1 ? "-1" : "1");
            var native = new PhysicalCrudeInstrument(Guid.NewGuid(), physical, Cash(price), fee is null ? null : Cash(fee), sign, opposite, fee is null ? null : D("-1"));
            return new(new(native.Id, assignment, [..native.Sides.Select(m =>
            {
                var program = BookedSideProgram.Compile(ScheduleDefinitionCompiler.Generate(m.Side)); var bytes = program.Write();
                return new RetainedCrudeMember(m.Side.Id, m.Coefficient, BookedSideProgram.Read(bytes, new(BookedSideProgram.Digest(bytes),
                    program.Document.ScheduleManifest, program.Document.Family, program.Document.EconomicIdentity, program.Document.PricingBindingIdentity)));
            })]), direction == 1 ? "10000" : "3000");
        }

        internal void Expect(string stage, DateTimeOffset at, ImmutableArray<(Booked, CrudeHeldQuantities?)> trades, string stock,
            string contract, string stockValue, string cash, string exposure)
        {
            var result = Value(at, trades, stock);
            foreach (var (name, actual, expected) in new[] { ("contract", result.Contract, contract), ("stock", result.Stock, stockValue),
                ("cash", result.Cash, cash), ("exposure", result.Exposure, exposure) })
                if (actual.ToExactString() != expected) throw new Exception($"{stage}: expected {name} {expected}, received {actual.ToExactString()}.");
        }

        internal OwnedStockInstrument Stock() => new(Guid.NewGuid(), assignment.Projection.Market, Quantity, Currency);
        private MarketSnapshot Snapshot(DateTimeOffset at) => new MarketSnapshot(Guid.NewGuid(), definitions, at, at,
            InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [new(new(series.Key, InputUse.Variable), new(new(definitions.CatalogId, Guid.NewGuid()),
                series.Key, R("source"), ObservationRole.TraderMark, PublicationState.Final, at, D(mark)))]).WithKnowledge(Guid.NewGuid(), at);
        private static ExplicitDiscounting Nominal => new(D("1"), DiscountFactorSource.Undiscounted);
        internal SideValuationContext Held(OwnedStockInstrument stock, DateTimeOffset at)
        {
            var portfolio = ValuationPortfolio.FromTrades([new(Guid.NewGuid(), Guid.NewGuid(), [new(Guid.NewGuid(), stock, stock.UnitQuantity)])],
                new(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, Nominal));
            var snapshot = Snapshot(at); var prepared = RiskEngine.Prepare(model, snapshot, [portfolio]);
            return new UnitValuationContext(snapshot, portfolio.Setup, prepared.Market.Pricing, prepared.Contracts[0][0]).SideContext();
        }
        internal SideValuationContext Held(RetainedProgramInstrument<RetainedCrudeMember> instrument, DateTimeOffset at, IBindingValuationState state)
        {
            var basis = model.Build(Snapshot(at), [assignment.Projection.Market]);
            return instrument.PrepareValuation(basis, basis, Nominal, state, default);
        }

        // One connected portfolio, so a price move reaches the contract, the stock and the cash through the ordinary risk engine.
        internal Result Value(DateTimeOffset at, ImmutableArray<(Booked Trade, CrudeHeldQuantities? Held)> trades, string stock, bool cashOnly = false)
        {
            var snapshot = Snapshot(at);
            var request = assignment.Projection.Market;
            var basis = model.Build(snapshot, [request]);
            var held = new List<Trade>(); var states = ImmutableDictionary.CreateBuilder<MeasureBinding, IBindingValuationState>();
            var contracts = new HashSet<Guid>(); var cash = new HashSet<Guid>(); var stocks = new HashSet<Guid>();
            void Add(Instrument instrument, Quantity quantity, HashSet<Guid> group, Func<Guid, Guid, Guid, IBindingValuationState?> state)
            {
                Guid trade = Guid.NewGuid(), binding = Guid.NewGuid(), book = Guid.NewGuid();
                held.Add(new(trade, book, [new(binding, instrument, quantity)])); group.Add(trade);
                if (state(trade, binding, book) is {} facts) states.Add(new(trade, binding), facts);
            }
            foreach (var (trade, facts) in trades)
            {
                if (facts is null) { Add(trade.Instrument, new(D(trade.Quantity), Quantity), contracts, (_, _, _) => null); continue; }
                if (!cashOnly && facts.Open.Amount != default)
                    Add(trade.Instrument, facts.Open, contracts, (t, i, b) => new UndeliveredState(t, i, b, facts.Open));
                if (facts.Accepted.Amount != default)
                    Add(trade.Instrument.AcceptedCash(), facts.Accepted, cash, (t, i, b) => new AcceptedCashState(t, i, b, facts.Accepted, facts.Settled));
            }
            if (D(stock) != default)
                Add(Stock(), new(D(stock), Quantity), stocks, (_, _, _) => null);
            if (held.Count == 0) return new(Settled("0"), Settled("0"), Settled("0"), Settled("0"));
            var portfolio = ValuationPortfolio.FromTrades([..held], new(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                Nominal) { BindingStates = states.ToImmutable() });
            var dependencies = portfolio.Declare(snapshot).SelectMany(c => c.Dependencies).Distinct().ToImmutableArray();
            var export = model.Compile(snapshot, [request], false, basis.Graph.Plan.Context);
            var bindings = dependencies.ToImmutableDictionary(r => r, r => export.Points[(r, InputUse.Variable)]);
            var prepared = RiskEngine.PrepareConnected(ConnectedValuation.Prepare(basis.Graph, snapshot), bindings, [portfolio], basis);
            var bump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(request.Curve, request.Contract),
                new PriceUnit(Currency, Quantity, D("1")), D("1"), ConnectedRiskBump.Convention);
            var group = RiskEngine.CalculateExact(prepared, [bump], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings).Groups.Single();
            ExactMoney Total(HashSet<Guid> selected) => group.BasePositions.Where(p => selected.Contains(p.TradeId)).Select(p => p.Value)
                .Aggregate(Settled("0"), (a, b) => a.Add(b));
            var totals = group.Factors.Single().Totals;
            var exposure = totals.IsEmpty ? Settled("0") : totals.Select(t => ExactMoney.Parse(t.Values.Delta.Value.ToExactString(), Currency)).Aggregate((a, b) => a.Add(b));
            return new(Total(contracts), Total(stocks), Total(cash), exposure);
        }
    }

    private static ExactMoney Amount(string value, Market market) => ExactMoney.Parse(value, market.Currency);
    private static string Sum(string a, string b) => (D(a) + D(b)).ToString();
    private static void Equal(ExactMoney value, string expected)
    { if (value.ToExactString() != expected) throw new Exception($"Expected {expected}, received {value.ToExactString()}."); }
    private static void Reject(string code, Action action)
    { try { action(); } catch (MarketDataException e) when (e.Code == code) { return; } throw new Exception("Expected " + code); }
}
