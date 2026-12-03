using System.Text.Json;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Integrations.Synthetic;

if (args is not (["cme" or "ice" or "both", "original" or "corrected" or "both"]))
{
    Console.Error.WriteLine("Usage: OpenEtrm.ExchangeDemo <cme|ice|both> <original|corrected|both>");
    return 2;
}

var exchanges = new[] { SyntheticExchange.Cme, SyntheticExchange.Ice }
    .Where(exchange => args[0] == "both" || args[0].Equals(exchange.ToString(), StringComparison.OrdinalIgnoreCase));
DateTimeOffset[] cutoffs = args[1] switch
{
    "original" => [SyntheticExchangeDemo.OriginalCutoff],
    "corrected" => [SyntheticExchangeDemo.CorrectedCutoff],
    _ => [SyntheticExchangeDemo.OriginalCutoff, SyntheticExchangeDemo.CorrectedCutoff]
};
var reports = new List<object>();
try
{
    foreach (var exchange in exchanges)
    foreach (var cutoff in cutoffs)
    {
        var result = await SyntheticExchangeDemo.Run(exchange, cutoff, CancellationToken.None);
        var settlement = result.Settlement;
        var margin = result.Margin;
        reports.Add(new
        {
            exchange = $"Synthetic {exchange.ToString().ToUpperInvariant()}",
            businessDate = settlement.BusinessDate,
            knowledgeCutoff = cutoff,
            settlement = new
            {
                source = settlement.Source.Code,
                listing = settlement.Mapping.Listing,
                revision = settlement.SourceRevision,
                role = settlement.Mapping.Role.ToString(),
                publicationState = settlement.State.ToString(),
                price = settlement.Value.ToString(),
                settlement.ObservedAt,
                settlement.PublishedAt,
                settlement.KnownAt
            },
            signedLots = result.Request.Positions.Select(position => position.SignedLots),
            margin = new
            {
                method = margin.Run.Method.Code,
                margin.Run.EngineVersion,
                margin.Run.ParametersRevision,
                requirement = margin.Requirement.ToString(),
                estimate = margin.Total.Amount.ToString(),
                currency = margin.Total.Currency.Code,
                scenarioPv = margin.Components.ToDictionary(component => component.Code, component => component.Amount.Amount.ToString()),
                receiptId = margin.ResultId
            }
        });
    }
}
catch (MarketDataException error)
{
    Console.Error.WriteLine($"{error.Code}: {error.Message}");
    return 1;
}

Console.WriteLine(JsonSerializer.Serialize(reports, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
return 0;
