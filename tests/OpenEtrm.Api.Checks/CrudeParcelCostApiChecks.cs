using System.Text.Json;
using System.Globalization;
using OpenEtrm.Api;
using OpenEtrm.MarketData;

internal static class CrudeParcelCostApiChecks
{
    public static void Run()
    {
        SourceCommands();
        FreightCommands();
        var largest = new string('x', 16 * 1024 * 1024 - 2);
        CrudeParcelCostSources.Bounded(largest);
        try
        {
            CrudeParcelCostSources.Bounded(largest + "x");
            throw new InvalidOperationException("Oversized complete cost response accepted");
        }
        catch (MarketDataException e) when (e.Code == "crude_cost_limit") { }
        var id = Guid.NewGuid();
        var command = JsonSerializer.SerializeToElement(new { kind = "accept_book", coverageId = id, evidence = "  Synthetic approval  " });
        var normalized = CrudeParcelCostCommands.Normalize(command);
        if (normalized.GetProperty("evidence").GetString() != "Synthetic approval") throw new InvalidOperationException("Canonical evidence");
        foreach (var json in new[] {
            "{}", "null", "[]",
            "{\"kind\":\"accept_book\",\"coverageId\":null,\"evidence\":\"x\"}",
            "{\"kind\":\"accept_book\",\"coverageId\":\""+id+"\",\"evidence\":\"x\",\"actorId\":\""+id+"\"}",
            "{\"kind\":\"accept_book\",\"coverageId\":\""+id+"\",\"evidence\":\"x\",\"kind\":\"accept_book\"}"
        })
        {
            try { CrudeParcelCostCommands.Normalize(JsonDocument.Parse(json).RootElement); }
            catch (MarketDataException e) when (e.Code == "crude_cost_input") { continue; }
            throw new InvalidOperationException("Expected closed-schema refusal: " + json);
        }
        Console.WriteLine("PASS parcel cost API closed command schemas and authenticated identity boundary");
    }

    private static void SourceCommands()
    {
        var parcel = Guid.NewGuid();
        var command = JsonSerializer.SerializeToElement(new
        {
            kind = "adopt_acquisition", parcelId = parcel, planId = Guid.NewGuid(),
            expectedHeadId = (Guid?)null, sourceVersion = new string('a', 64),
            previousEvidenceId = (Guid?)null, sourceKind = "receipt", invoiceId = (Guid?)null,
            goodsCoverage = "goods_only_v1", evidence = "  Synthetic accepted goods receipt  "
        });
        var normalized = CrudeParcelCostCommands.Normalize(command);
        if (normalized.GetProperty("evidence").GetString() != "Synthetic accepted goods receipt" ||
            normalized.GetProperty("invoiceId").ValueKind != JsonValueKind.Null)
            throw new InvalidOperationException("Explicit receipt evidence must remain distinct from invoice evidence");
        foreach (var changed in new[]
        {
            command.GetRawText().Replace("goods_only_v1", "all_in"),
            command.GetRawText().Replace("\"sourceKind\":\"receipt\"", "\"sourceKind\":\"invoice\""),
            command.GetRawText().Replace("\"invoiceId\":null", "\"invoiceId\":\"" + Guid.NewGuid() + "\""),
            command.GetRawText().Replace("\"expectedHeadId\":null", "\"expectedHeadId\":null,\"amount\":\"7000000\"")
        })
        {
            try { CrudeParcelCostCommands.Normalize(JsonDocument.Parse(changed).RootElement); }
            catch (MarketDataException e) when (e.Code == "crude_cost_input") { continue; }
            throw new InvalidOperationException("Acquisition source selection accepted incompatible or caller-valued evidence");
        }
        Console.WriteLine("PASS parcel acquisition commands require explicit source and goods-only coverage");
    }

    private static void FreightCommands()
    {
        var claim = new Dictionary<string, object?>
        {
            ["claimId"] = Guid.NewGuid(), ["claimKey"] = "Synthetic freight", ["supplierId"] = Guid.NewGuid(),
            ["supplierRevision"] = 1, ["supplierRole"] = "service_vendor", ["serviceKey"] = "Synthetic leg",
            ["serviceFrom"] = "2021-01-14T00:00:00Z", ["serviceTo"] = "2021-01-15T00:00:00Z",
            ["scope"] = "incurred_inbound_owner_v1", ["state"] = "estimate", ["amount"] = "100000.00",
            ["documentKey"] = "Synthetic accrual", ["documentRevision"] = "1", ["lineKey"] = "1",
            ["liabilityEvidence"] = "Separately incurred inbound freight", ["evidence"] = "Synthetic service"
        };
        JsonElement Command(object[] claims, string coverage = "selected_claims") => JsonSerializer.SerializeToElement(new
        {
            kind = "adopt_freight", parcelId = Guid.NewGuid(), planId = Guid.NewGuid(), expectedHeadId = (Guid?)null,
            sourceVersion = new string('a', 64), evidence = "Synthetic reviewed coverage", coverage,
            currencyCatalogId = Guid.NewGuid(), currencyRevisionId = Guid.NewGuid(), currencyCode = "usd", claims
        });
        var canonical = CrudeParcelCostCommands.Normalize(Command([claim]));
        if (canonical.GetProperty("claims")[0].GetProperty("amount").GetString() != "100000")
            throw new InvalidOperationException("Freight amounts must use canonical exact decimals");
        var culture = CultureInfo.CurrentCulture;
        try
        {
            foreach (var name in new[] { "ar-SA", "th-TH" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
                var local = CrudeParcelCostCommands.Normalize(Command([claim]));
                if (local.GetProperty("claims")[0].GetProperty("serviceFrom").GetString() != "2021-01-14T00:00:00.0000000Z")
                    throw new InvalidOperationException("Freight service instants changed with the host calendar");
            }
        }
        finally { CultureInfo.CurrentCulture = culture; }
        CrudeParcelCostCommands.Normalize(Command([], "no_freight"));
        var maximum = Enumerable.Range(0, 100).Select(i => (object)new Dictionary<string, object?>(claim)
        { ["claimId"] = Guid.NewGuid(), ["claimKey"] = $"Synthetic {i}", ["serviceKey"] = $"Leg {i}" }).ToArray();
        CrudeParcelCostCommands.Normalize(Command(maximum));
        foreach (var invalid in new[]
        {
            Command([new Dictionary<string, object?>(claim) { ["supplierRevision"] = "1" }]),
            Command([new Dictionary<string, object?>(claim) { ["supplierRevision"] = null }]),
            Command([new Dictionary<string, object?>(claim) { ["state"] = "draft" }]),
            Command([new Dictionary<string, object?>(claim) { ["supplierRole"] = "buyer" }]),
            Command([new Dictionary<string, object?>(claim) { ["serviceTo"] = claim["serviceFrom"] }]),
            Command([new Dictionary<string, object?>(claim) { ["amount"] = "-1" }]),
            Command([claim, claim]), Command([claim], "no_freight"), Command([]), Command([..maximum, claim])
        })
        {
            try { CrudeParcelCostCommands.Normalize(invalid); }
            catch (MarketDataException e) when (e.Code == "crude_cost_input") { continue; }
            throw new InvalidOperationException("Freight source contract accepted invalid evidence or coverage");
        }
        Console.WriteLine("PASS explicit freight coverage, exact amounts, closed evidence and 100-claim boundary");
    }
}
