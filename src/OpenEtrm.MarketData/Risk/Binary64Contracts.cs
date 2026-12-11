using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Risk;

public interface IBinary64CompilableInstrument
{
    Func<PreparedValuationEnvironment, CancellationToken, double> CompileBinary64(
        UnitPricingContract contract,
        UnitValuationContext unitContext,
        PreparedValuationEnvironment baseMarket);
}
