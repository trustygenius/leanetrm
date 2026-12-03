using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Integrations.Synthetic;

internal sealed class SyntheticMarginProxy(
    ClearingMarginRequest pinned, FuturesMarketBinding binding, CurveModel model, MarketSnapshot snapshot,
    InputKey input, FuturesSettlementFact settlement) : IClearingMarginCalculator
{
    internal const string MethodCode = "synthetic-two-scenario-loss-v1";
    internal const string EngineVersion = "synthetic-native-futures-pv-v1";
    public ReferenceKey Connection => pinned.Connection;
    public ReferenceKey Method => pinned.Run.Method;

    public Task<ClearingMarginReceipt> Calculate(ClearingMarginRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((request with { Positions = pinned.Positions }) != pinned || !request.Positions.SequenceEqual(pinned.Positions) ||
            request.Requirement != ClearingMarginRequirement.Initial ||
            request.Positions.Any(position => position.Contract != binding.Contract.Key))
            throw new MarketDataException("synthetic_margin_scope", "The proxy requires its exact synthetic account, initial margin run and venue positions.");

        var book = ContractIdentity.FromCanonical($"synthetic-exchange-demo-v1:{request.Account.Revision.CatalogId:D}:book");
        var trades = ImmutableArray.CreateBuilder<Trade>(request.Positions.Length);
        var states = ImmutableDictionary.CreateBuilder<MeasureBinding, IBindingValuationState>();
        var executedAt = settlement.EffectiveAt.AddDays(-1);
        var executionPrice = new UnitPrice(ExactDecimal.Parse("40"), binding.Quote);
        foreach (var position in request.Positions)
        {
            var lots = ExactDecimal.Parse(position.SignedLots.ToString(CultureInfo.InvariantCulture));
            var holding = FuturesExecution.Bind(position.PositionId, binding, lots, executionPrice,
                executedAt, FuturesSettlementState.Unprocessed);
            trades.Add(new(position.PositionId, book, [holding]));
            // Use the selected settlement as the fictional account's accepted basis for this assessment.
            states.Add(new(position.PositionId, holding.Id), new FuturesMarginState(position.PositionId, holding.Id, book,
                holding.Quantity, binding.Instrument.SeriesKey, settlement.Price, settlement.EffectiveAt, settlement.KnownAt,
                FuturesMarginState.Version, FuturesMarginStatus.Open, settlement, request.Knowledge.ContextId,
                request.Knowledge.KnownAt, 1, 1));
        }

        var setup = new ValuationSetup(ValuationMeasure.PresentValue,
            ImmutableDictionary<Guid, FuturesMarketBinding>.Empty.Add(binding.Instrument.Id, binding), null)
        {
            BindingStates = states.ToImmutable()
        };
        var portfolio = ValuationPortfolio.FromTrades(trades.MoveToImmutable(), setup);
        var prepared = RiskEngine.Prepare(model, snapshot, [portfolio], cancellationToken);
        var shock = settlement.NativeObservation.Value * ExactDecimal.Parse("0.1");
        var bump = new QuoteBump(input, binding.Quote.Key, PriceUnit.FromQuote(binding.Quote), shock, QuoteBump.Convention);
        var scenarios = RiskEngine.CalculateExact(prepared, [bump], RiskEngine.ExactNumericalPolicy, cancellationToken)
            .Groups.Single().Factors.Single().Totals.Single().Values;
        var upLoss = scenarios.Base.Subtract(scenarios.Up);
        var downLoss = scenarios.Base.Subtract(scenarios.Down);
        var worstLoss = upLoss.CompareTo(downLoss) > 0 ? upLoss : downLoss;
        var zero = ExactMoney.Parse("0", request.Currency);
        var total = worstLoss.CompareTo(zero) > 0 ? worstLoss : zero;
        return Task.FromResult(new ClearingMarginReceipt(request.RequestId, Connection, request.Run,
            $"synthetic-{request.RequestId:N}", request.Requirement, total.ToMoney(),
            [new("base-pv", scenarios.Base.ToMoney()), new("down-pv", scenarios.Down.ToMoney()), new("up-pv", scenarios.Up.ToMoney())]));
    }
}
