using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Crude;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

// Worked by hand: 10,000 barrels are received while 8 of 20 pricing days are published at 70.20 and 12 are still forecast at 71.00.
// The expected price is (8 x 70.20 + 12 x 71.00) / 20 = 70.68. The last 12 then publish at 72.00, which gives 71.28.
internal static class CrudeHeldFloatingChecks
{
    private const int Days = 20, Published = 8;
    private static readonly DateOnly Month = new(2041, 1, 1);
    private static ExactDecimal D(string value) => ExactDecimal.Parse(value);

    internal static void Run()
    {
        var market = new Market();
        market.Expect("price still open", Published, owned: true, [], [], "3200", "4000");
        market.Expect("price still open, cash alone", Published, owned: false, [], [], "-706800", "-6000");

        // A provisional invoice is not the final price, so paying it leaves the later price change on this trade.
        var receipt = new CrudeIndexedReceipt(Guid.NewGuid(), 1, new(D("10000"), market.Quantity), market.At(Published));
        var provisional = CrudeIndexedCash.Determine(market.Terms, receipt, CrudeDeterminationStage.Provisional, market.Terms.ProvisionalPrice,
            Guid.NewGuid(), [], Guid.NewGuid(), market.At(Published), market.Terms.ProvisionalDueAt);
        ImmutableArray<CrudeIndexedCashEvent> paid = [new CrudeIndexedDocument(Guid.NewGuid(), 1, market.At(Published), [provisional.Id], []),
            new CrudeIndexedPayment(Guid.NewGuid(), 2, market.At(Published), provisional.Id, new(D("-706800"), market.Currency))];
        market.Expect("provisional paid", Published, owned: false, [provisional], paid, "0", "-6000");
        market.Expect("last prices published", Days, owned: false, [provisional], paid, "-6000", "0");
        market.Expect("last prices published, barrels still owned", Days, owned: true, [provisional], paid, "704000", "10000");

        var final = CrudeIndexedCash.Determine(market.Terms, receipt, CrudeDeterminationStage.Final, ExactUnitPrice.Parse("71.28", market.Terms.Unit),
            Guid.NewGuid(), [provisional], Guid.NewGuid(), market.At(Days), market.Terms.FinalDueAt);
        market.Expect("final price determined", Days, owned: false, [provisional, final], paid, "-6000", "0");
        paid = [..paid, new CrudeIndexedDocument(Guid.NewGuid(), 3, market.At(Days), [final.Id], [paid[0].Id]),
            new CrudeIndexedPayment(Guid.NewGuid(), 4, market.At(Days), final.Id, new(D("-6000"), market.Currency))];
        market.Expect("final amount paid", Days, owned: false, [provisional, final], paid, "0", "0");
        Console.WriteLine("PASS crude held floating price: received barrels keep the open part of their price, and published days stop moving it");
    }

    private sealed class Market
    {
        private readonly DefinitionRevision definitions = new(Guid.NewGuid(), Guid.NewGuid());
        private readonly ReferenceRevision reference = new(Guid.NewGuid(), Guid.NewGuid());
        private readonly CrudeValuationAssignment assignment;
        private readonly CrudeAssessmentSide consideration;
        private readonly RetainedCrudeInstrument instrument;
        private readonly CurveModel model;
        private readonly SeriesKey mark;
        internal CrudeIndexedCashTerms Terms { get; }
        internal ReferenceKey Quantity => assignment.Quantity.Key;
        internal ReferenceKey Currency => assignment.Quote.Currency;
        internal DateTimeOffset At(int published) => consideration.Publication.At(Month.AddDays(published - 1));
        private ReferenceKey R(string code) => new(reference, code);

        internal Market()
        {
            var end = Month.AddMonths(1);
            var quantity = new QuantitySpecification(R("standard_barrels"), R("synthetic_crude"), R("standard_60f"), R("barrel"), R("volume"));
            var quote = new QuoteSpecification(R("quote"), QuoteKind.Outright, R("usd"), quantity.Key, D("1"), D("0.001"), D("0.001"), D("-1000"), D("1000"));
            var forward = new MarketContract(new(definitions, Guid.NewGuid()), ContractKind.Forward, Month, end, new(2041, 2, 1, 0, 0, 0, TimeSpan.Zero), null);
            var assessed = forward with { Key = new(definitions, Guid.NewGuid()) };
            mark = new(definitions, Guid.NewGuid()); var publication = new SeriesKey(definitions, Guid.NewGuid());
            var location = new CrudeDeliveryLocation(R("terminal"), R("tank"));
            Curve Direct(string code, MarketContract contract) => new(new(definitions, code), quote.Key, location.CustodyPoint, R("uniform"),
                new(SettlementKind.Index, R("index"), null), CurveRule.Direct, [contract.Key], [], ObservationRole.TraderMark, R("source"), null);
            var grade = Direct("grade", forward); var assessment = Direct("assessment", assessed);
            model = new(definitions, reference, [quantity], [quote], [forward, assessed], [grade, assessment], [], [],
                [new(mark, forward.Key, quote.Key, null), new(publication, assessed.Key, quote.Key, null)]);
            assignment = new(R("assignment"), quantity.Commodity, R("grade"), location, quantity, R("utc"), D("60"), "fahrenheit",
                PriceSettlementSelection.CurveTarget(R("index")), quote, new(new(grade.Key, forward.Key), forward),
                new(R("index"), quote.Key, Month, end, forward.Expiry, mark, R("source"), IndexFixing.SupportedImplementation));

            var clock = PowerClock.Capture(TimeZoneInfo.Utc).CaptureForDelivery(Month, end);
            var times = new AssessmentPublicationTime(R("publication_clock"), clock.Rules, clock.Fingerprint, new TimeOnly(12, 0));
            CalendarBinding Calendar(string code, DateOnly to, params CalendarException[] closed) =>
                CalendarBinding.Owned(new(R(code), Month, to, 0, [..closed], CalendarDefinition.Implementation));
            var calendars = new SideCalendarPolicy(Calendar("delivery_days", end),
                Calendar("assessment_days", end, [..Enumerable.Range(Days, 31 - Days).Select(n => new CalendarException(Month.AddDays(n), false))]),
                Calendar("payment_days", end.AddMonths(1)), SideCalendarPolicy.Implementation);
            ContractObservationLookup Source(int day, Curve curve, MarketContract contract, SeriesKey series) => new(new(curve.Key, contract.Key), contract, quote,
                new(day, Month.AddDays(day), Month.AddDays(day + 1), times.At(Month.AddDays(day))), times.At(Month.AddDays(day)), R("source"), series,
                ObservationRole.TraderMark, ContractObservationExpiry.RequireLive, ContractObservationLookup.SupportedImplementation);
            var lookups = Enumerable.Range(0, Days).Select(n => new AssessmentPriceLookup(Source(n, assessment, assessed, publication),
                Source(n, grade, forward, mark), AssessmentPriceLookup.Implementation)).ToImmutableArray();
            DateTimeOffset from = new(2041, 1, 5, 0, 0, 0, TimeSpan.Zero), to = new(2041, 1, 25, 0, 0, 0, TimeSpan.Zero);
            consideration = new(Guid.NewGuid(), quote, Month, times, lookups, new(default, quote), from, to, new(D("70.68"), quote), to.AddDays(1), to.AddDays(5), calendars);
            var delivery = new PhysicalCrudeSide(Guid.NewGuid(), assignment, from, to, default,
                new(calendars.Delivery, CalendarBinding.NotApplicable(), CalendarBinding.NotApplicable(), SideCalendarPolicy.Implementation));
            var purchase = new IndexedCrudePurchaseInstrument(Guid.NewGuid(), delivery, consideration, null, null);
            instrument = new(purchase.Id, assignment, [..purchase.Sides.Select(member => new RetainedCrudeMember(member.Side.Id, member.Coefficient,
                BookedSideProgram.Compile(ScheduleDefinitionCompiler.Generate(member.Side))))], lookups);
            var unit = PriceUnit.FromQuote(quote);
            Terms = new(Guid.NewGuid(), purchase.Id, 1, new(D("10000"), quantity.Key), unit, D("-1"), 2, ExactUnitPrice.Parse("70.68", unit),
                consideration.ProvisionalDueAt, consideration.FinalDueAt);
        }

        internal void Expect(string stage, int published, bool owned, ImmutableArray<CrudeIndexedDetermination> determinations,
            ImmutableArray<CrudeIndexedCashEvent> events, string value, string exposure)
        {
            var at = At(published); var context = new ResolvedCalculationContext(Guid.NewGuid(), "held-floating-test", at, at, at, at);
            var forecast = new MarketObservation(new(definitions.CatalogId, Guid.NewGuid()), mark, R("source"), ObservationRole.TraderMark, PublicationState.Final, at, D("71"));
            var samples = consideration.Observations.Select((lookup, day) =>
            {
                var selected = lookup.Select(at);
                var observation = day >= published ? forecast : new MarketObservation(new(definitions.CatalogId, Guid.NewGuid()), selected.Series, selected.Source,
                    selected.Role, PublicationState.Final, selected.FixingAt, D(day < Published ? "70.2" : "72"));
                var sampled = day < published ? selected.FixingAt : at;
                return new ContractObservationSample(selected, model, new MarketSnapshot(Guid.NewGuid(), definitions, sampled, sampled,
                    InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [new(new(selected.Series, InputUse.Variable), observation)]).WithKnowledge(context.ContextId, at));
            }).ToImmutableArray();
            var pricing = ContractObservationPricing.Compile(samples, context, new NoBindings());
            var snapshot = new MarketSnapshot(Guid.NewGuid(), definitions, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering,
                [new(new(mark, InputUse.Variable), forecast)]).WithKnowledge(context.ContextId, at);

            Guid trade = Guid.NewGuid(), binding = Guid.NewGuid(), book = Guid.NewGuid();
            var quantity = new Quantity(D("10000"), Quantity);
            var held = CrudeHeldQuantities.From(new CrudeReceiptQuantityState(quantity, new(default, Quantity)), quantity, new(default, Quantity),
                determinations, CrudeIndexedCash.Reconcile(Terms, determinations, events, at), null);
            var state = new AcceptedCashState(trade, binding, book, held.Accepted, held.Settled);
            var trades = ImmutableArray.Create(new Trade(trade, book, [new(binding, instrument.AcceptedCash(), held.Accepted)]));
            if (owned)
                trades = trades.Add(new(Guid.NewGuid(), book, [new(Guid.NewGuid(), new OwnedStockInstrument(Guid.NewGuid(), assignment.Projection.Market, Quantity, Currency), quantity)]));
            var portfolio = ValuationPortfolio.FromTrades(trades, new(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted)) { BindingStates = ImmutableDictionary<MeasureBinding, IBindingValuationState>.Empty.Add(new(trade, binding), state) });

            var request = assignment.Projection.Market; var export = model.Compile(snapshot, [request], false, context);
            var bindings = ImmutableDictionary<CurveRequest, CurvePointKey>.Empty.Add(request, export.Points[(request, InputUse.Variable)]);
            var plan = ConnectedCurves.Compile(ConnectedCurves.MergeDefinitions(export.Definitions.Concat(pricing.Definitions)),
                [..bindings.Values.Concat(pricing.Points.Values).Distinct()], context, new NoBindings());
            var connected = ConnectedValuation.Prepare(ConnectedScenario.Base(plan), snapshot, [..samples.Select(s => s.Snapshot)]).WithContractObservations(pricing);
            var prepared = RiskEngine.PrepareConnected(connected, bindings, [portfolio], model.Build(snapshot, [request]));
            var bump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(request.Curve, request.Contract),
                PriceUnit.FromQuote(assignment.Quote), D("1"), ConnectedRiskBump.Convention);
            var group = RiskEngine.CalculateExact(prepared, [bump], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings).Groups.Single();
            var total = group.BasePositions.Select(p => p.Value).Aggregate((a, b) => a.Add(b)).ToExactString();
            var totals = group.Factors.Single().Totals; var delta = totals.IsEmpty ? "0" : totals.Single().Values.Delta.Value.ToExactString();
            if (total != value || delta != exposure) throw new Exception($"{stage}: expected {value} with exposure {exposure}, received {total} with {delta}.");
        }
    }

    private sealed class NoBindings : ICurveBindingResolver
    {
        public CurveKey Resolve(LogicalCurveKey key, ResolvedCalculationContext context) => throw new Exception("Unexpected external binding.");
        public void RequireVisible(CurveKey curve, ResolvedCalculationContext context) { }
    }
}
