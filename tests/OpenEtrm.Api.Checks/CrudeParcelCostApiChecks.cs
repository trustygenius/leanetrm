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
        FreightRevisionCommands();
        WorkspaceAndAssistantContracts();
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

    private static void FreightRevisionCommands()
    {
        var baseRevision = new Dictionary<string, object?>
        {
            ["kind"] = "revise_freight",
            ["parcelId"] = Guid.NewGuid(),
            ["planId"] = Guid.NewGuid(),
            ["expectedHeadId"] = Guid.NewGuid(),
            ["sourceVersion"] = new string('A', 64),
            ["claimId"] = Guid.NewGuid(),
            ["previousRevisionId"] = Guid.NewGuid(),
            ["currencyCatalogId"] = Guid.NewGuid(),
            ["currencyRevisionId"] = Guid.NewGuid(),
            ["currencyCode"] = "usd",
            ["state"] = "actual",
            ["amount"] = "120000.00",
            ["cause"] = "actualization",
            ["reason"] = "  Final carrier invoice replacing estimate  ",
            ["documentKey"] = "SYNTHETIC-INV-120",
            ["documentRevision"] = "1",
            ["lineKey"] = "1",
            ["documentDate"] = "2021-01-14",
            ["evidence"] = "  Reviewed carrier invoice  "
        };
        var normalized = CrudeParcelCostCommands.Normalize(JsonSerializer.SerializeToElement(baseRevision));
        if (normalized.GetProperty("amount").GetString() != "120000" ||
            normalized.GetProperty("sourceVersion").GetString() != new string('a', 64) ||
            normalized.GetProperty("reason").GetString() != "Final carrier invoice replacing estimate" ||
            normalized.GetProperty("documentDate").GetString() != "2021-01-14")
            throw new InvalidOperationException("Freight revision canonicalization failed");
        var estimateRevision = new Dictionary<string, object?>(baseRevision)
        {
            ["state"] = "estimate", ["cause"] = "estimate_revision", ["amount"] = "0.00", ["documentDate"] = null
        };
        var normalizedEstimate = CrudeParcelCostCommands.Normalize(JsonSerializer.SerializeToElement(estimateRevision));
        if (normalizedEstimate.GetProperty("amount").GetString() != "0" ||
            normalizedEstimate.GetProperty("documentDate").ValueKind != JsonValueKind.Null)
            throw new InvalidOperationException("Estimate freight revision must allow zero total and null documentDate");
        var actualCorrection = new Dictionary<string, object?>(baseRevision)
        {
            ["state"] = "actual", ["cause"] = "actual_correction", ["amount"] = "80000.00", ["documentDate"] = "2021-01-15"
        };
        CrudeParcelCostCommands.Normalize(JsonSerializer.SerializeToElement(actualCorrection));
        var culture = CultureInfo.CurrentCulture;
        try
        {
            foreach (var name in new[] { "ar-SA", "th-TH" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
                var local = CrudeParcelCostCommands.Normalize(JsonSerializer.SerializeToElement(baseRevision));
                if (local.GetProperty("documentDate").GetString() != "2021-01-14")
                    throw new InvalidOperationException("Freight documentDate changed with the host calendar");
            }
        }
        finally { CultureInfo.CurrentCulture = culture; }
        foreach (var invalid in new[]
        {
            new Dictionary<string, object?>(baseRevision) { ["expectedHeadId"] = null },
            new Dictionary<string, object?>(baseRevision) { ["claimId"] = null },
            new Dictionary<string, object?>(baseRevision) { ["previousRevisionId"] = null },
            new Dictionary<string, object?>(baseRevision) { ["state"] = "estimate", ["cause"] = "actualization" },
            new Dictionary<string, object?>(baseRevision) { ["state"] = "estimate", ["cause"] = "actual_correction" },
            new Dictionary<string, object?>(baseRevision) { ["state"] = "actual", ["cause"] = "estimate_revision" },
            new Dictionary<string, object?>(baseRevision) { ["cause"] = "prior_period_restatement" },
            new Dictionary<string, object?>(baseRevision) { ["cause"] = "fiscal_posting" },
            new Dictionary<string, object?>(baseRevision) { ["amount"] = "-20000" },
            new Dictionary<string, object?>(baseRevision) { ["amount"] = "00100" },
            new Dictionary<string, object?>(baseRevision) { ["amount"] = "NaN" },
            new Dictionary<string, object?>(baseRevision) { ["amount"] = "1e24" },
            new Dictionary<string, object?>(baseRevision) { ["documentDate"] = null },
            new Dictionary<string, object?>(baseRevision) { ["documentDate"] = "2021-02-30" },
            new Dictionary<string, object?>(baseRevision) { ["documentDate"] = "2021-01-14T00:00:00Z" },
            new Dictionary<string, object?>(baseRevision) { ["delta"] = "20000" },
        })
        {
            try { CrudeParcelCostCommands.Normalize(JsonSerializer.SerializeToElement(invalid)); }
            catch (MarketDataException e) when (e.Code == "crude_cost_input") { continue; }
            throw new InvalidOperationException("Freight revision accepted invalid field, cause, state or date");
        }
        var refCat = Guid.NewGuid();
        var refRev = Guid.NewGuid();
        var claimId = Guid.NewGuid();
        var prevId = Guid.NewGuid();
        var replId = Guid.NewGuid();
        var d1 = Guid.NewGuid();
        var d2 = Guid.NewGuid();
        var s1 = Guid.NewGuid();
        var s2 = Guid.NewGuid();
        JsonElement BuildInput(string prevAmt, string replAmt, string receiptQty, (Guid id, Guid sale, int ord, string qty)[] dispatches) =>
            JsonSerializer.SerializeToElement(new
            {
                implementation = "crude_parcel_cost_v1",
                decimalPlaces = 2,
                rounding = "ties_to_even",
                currency = new { catalogId = refCat, revisionId = refRev, code = "usd" },
                quantitySpecification = new { catalogId = refCat, revisionId = refRev, code = "crude_bbl_60f" },
                receiptQuantity = receiptQty,
                reservedQuantity = "0",
                freightCoverage = "selected_claims",
                dispatches = dispatches.Select(d => new { dispatchId = d.id, saleTradeId = d.sale, saleRevision = 1, ordinal = d.ord, quantity = d.qty }),
                freightCorrection = new
                {
                    claimId,
                    previous = new { componentId = claimId, revisionId = prevId, kind = "freight", state = "estimate", amount = prevAmt },
                    replacement = new { componentId = claimId, revisionId = replId, predecessorId = prevId, kind = "freight", state = "actual", amount = replAmt }
                }
            });
        var increase = CrudeParcelCostSources.CorrectFreight(BuildInput("100000", "120000", "100000", [(d1, s1, 1, "40000"), (d2, s2, 2, "35000")]));
        if (increase.GetProperty("total").GetString() != "20000" ||
            increase.GetProperty("previousRemainingCost").GetString() != "25000" ||
            increase.GetProperty("remainingCost").GetString() != "30000" ||
            increase.GetProperty("remainingCostDelta").GetString() != "5000" ||
            increase.GetProperty("dispatches")[0].GetProperty("previousCost").GetString() != "40000" ||
            increase.GetProperty("dispatches")[0].GetProperty("cost").GetString() != "48000" ||
            increase.GetProperty("dispatches")[0].GetProperty("delta").GetString() != "8000" ||
            increase.GetProperty("dispatches")[1].GetProperty("delta").GetString() != "7000")
            throw new InvalidOperationException("Late freight increase bridge mismatch: " + increase.GetRawText());
        var decrease = CrudeParcelCostSources.CorrectFreight(BuildInput("100000", "80000", "100000", [(d1, s1, 1, "40000"), (d2, s2, 2, "35000")]));
        if (decrease.GetProperty("total").GetString() != "-20000" ||
            decrease.GetProperty("remainingCostDelta").GetString() != "-5000" ||
            decrease.GetProperty("dispatches")[0].GetProperty("delta").GetString() != "-8000" ||
            decrease.GetProperty("dispatches")[1].GetProperty("delta").GetString() != "-7000")
            throw new InvalidOperationException("Late freight reduction bridge mismatch");
        var d3 = Guid.NewGuid();
        var thirds = CrudeParcelCostSources.CorrectFreight(BuildInput("0.01", "0.02", "3", [(d1, s1, 1, "1"), (d2, s2, 2, "1"), (d3, s1, 3, "1")]));
        var thirdDeltas = string.Join(",", thirds.GetProperty("dispatches").EnumerateArray().Select(x => x.GetProperty("delta").GetString()));
        if (thirdDeltas != "0.01,-0.01,0.01" || thirds.GetProperty("remainingCostDelta").GetString() != "0")
            throw new InvalidOperationException("Predecessor rounding difference bridge mismatch: " + thirdDeltas);
        Console.WriteLine("PASS late freight revision schema, cause/date separation and adjustment bridge parity");
    }

    private static void WorkspaceAndAssistantContracts()
    {
        var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var parcelId = Guid.NewGuid();
        var req = JsonSerializer.Deserialize<CrudeParcelCostWorkspaceRequest>(
            $$"""{"context":{"effectiveOn":"2021-01-15","knowledgeMode":"current","retained":null,"convention":"facility_business_date_end_utc_v1"},"parcelId":"{{parcelId}}"}""",
            opts) ?? throw new InvalidOperationException("Workspace request must deserialize");
        if (req.ParcelId != parcelId || req.Context.EffectiveOn != "2021-01-15")
            throw new InvalidOperationException("Workspace request must preserve context and optional parcelId");
        var nullParcel = JsonSerializer.Deserialize<CrudeParcelCostWorkspaceRequest>(
            """{"context":{"effectiveOn":"2021-01-15","knowledgeMode":"current","retained":null,"convention":"facility_business_date_end_utc_v1"}}""",
            opts) ?? throw new InvalidOperationException("Workspace request must allow omitted parcelId");
        if (nullParcel.ParcelId is not null)
            throw new InvalidOperationException("Omitted parcelId must bind to null");
        try
        {
            JsonSerializer.Deserialize<CrudeParcelCostWorkspaceRequest>(
                """{"context":{"effectiveOn":"2021-01-15","knowledgeMode":"current","retained":null,"convention":"facility_business_date_end_utc_v1"},"extra":1}""",
                opts);
            throw new InvalidOperationException("Workspace request must reject unmapped members");
        }
        catch (JsonException) { }

        // Page report accepts businessDate and optional parcelId on crude_parcels, refuses extra/invalid selection keys
        var withParcel = JsonDocument.Parse($$"""{"panels":[{"panelId":"main","kind":"crude_parcels","selection":{"parcelId":"{{parcelId}}"},"businessDate":"2021-01-15"}],"focusedPanelId":"main"}""").RootElement;
        PageReports.Require(withParcel);
        if (PageReports.Dispatch(withParcel) is not { Page: "crude_parcels", Call.Operation.Id: "workspace.page_v1" })
            throw new InvalidOperationException("crude_parcels report must dispatch workspace.page_v1");
        foreach (var bad in new[]
        {
            """{"panels":[{"panelId":"main","kind":"crude_parcels","selection":{"parcelId":"not-a-guid"},"businessDate":"2021-01-15"}],"focusedPanelId":"main"}""",
            """{"panels":[{"panelId":"main","kind":"crude_parcels","selection":{"cost":100},"businessDate":"2021-01-15"}],"focusedPanelId":"main"}"""
        })
        {
            try { PageReports.Require(JsonDocument.Parse(bad).RootElement); throw new InvalidOperationException("Invalid crude_parcels selection accepted: " + bad); }
            catch (MarketDataException e) when (e.Code == "page_report_invalid") { }
        }

        // Assistant operations bind to the same typed native endpoints and permissions; page context confers no cost authority
        var ops = AssistantOperations.ForPage("crude_parcels").ToDictionary(o => o.Id);
        foreach (var required in new[]
        {
            "crude.parcels.directory_v1", "crude.parcels.read_v1", "crude.parcels.preview_v1", "crude.parcels.record_v1", "crude.parcels.status_v1",
            "crude.parcels.cost-scope.workspace_v1", "crude.parcels.cost-scope.read_v1", "crude.parcels.cost-scope.coverage_v1",
            "crude.parcels.cost-scope.assessment_v1", "crude.parcels.cost-scope.statement_v1",
            "crude.parcels.cost-scope.preview_v1", "crude.parcels.cost-scope.record_v1", "crude.parcels.cost-scope.status_v1"
        })
        {
            if (!ops.TryGetValue(required, out var op) || !op.NeedsFinancialContext)
                throw new InvalidOperationException("Missing or unpinned crude_parcels assistant operation: " + required);
        }
        if (ops["crude.parcels.cost-scope.record_v1"].RequiresApproval != true || !ops["crude.parcels.cost-scope.record_v1"].CurrentOnly ||
            ops["crude.parcels.record_v1"].RequiresApproval != true || !ops["crude.parcels.record_v1"].CurrentOnly ||
            ops["crude.parcels.cost-scope.preview_v1"].RequiresApproval != false || !ops["crude.parcels.cost-scope.preview_v1"].CurrentOnly)
            throw new InvalidOperationException("crude_parcels preview/record approval and current-only boundaries mismatch");
        foreach (var costOp in ops.Values.Where(o => o.Path.StartsWith("crude/parcels/cost-scope/", StringComparison.Ordinal)))
            if (!costOp.Permissions.Contains("ReadParcelCosts"))
                throw new InvalidOperationException("Cost assistant operation must require ReadParcelCosts: " + costOp.Id);
        if (!AssistantWorkspace.CanOpen("crude_parcels", ["ReadMarketData", "ReadTrades"]) ||
            AssistantWorkspace.CanOpen("crude_parcels", ["ReadMarketData"]))
            throw new InvalidOperationException("crude_parcels page eligibility must match ReadMarketData + ReadTrades");

        // Context pinning: reads require retained certificate; preview/record/cost-scope-status require current mode on same effectiveOn
        var cert = new ScheduleContext("2021-01-15", 1, "2021-01-15T12:00:00Z", Guid.NewGuid());
        var retainedBody = System.Text.Json.Nodes.JsonNode.Parse($$"""{"context":{"effectiveOn":"2021-01-15","knowledgeMode":"retained","retained":{{JsonSerializer.Serialize(cert, opts)}},"convention":"facility_business_date_end_utc_v1"},"parcelId":"{{parcelId}}"}""");
        var currentBody = System.Text.Json.Nodes.JsonNode.Parse($$"""{"context":{"effectiveOn":"2021-01-15","knowledgeMode":"current","retained":null,"convention":"facility_business_date_end_utc_v1"},"parcelId":"{{parcelId}}"}""");
        var wrongDayBody = System.Text.Json.Nodes.JsonNode.Parse($$"""{"context":{"effectiveOn":"2021-01-16","knowledgeMode":"current","retained":null,"convention":"facility_business_date_end_utc_v1"},"parcelId":"{{parcelId}}"}""");
        AssistantWorkspace.RequireFacilityContext(ops["crude.parcels.cost-scope.workspace_v1"], new(retainedBody, new()), cert, false);
        AssistantWorkspace.RequireFacilityContext(ops["crude.parcels.cost-scope.preview_v1"], new(currentBody, new()), cert, false);
        AssistantWorkspace.RequireFacilityContext(ops["crude.parcels.cost-scope.record_v1"], new(currentBody, new()), cert, true);
        foreach (var (opId, body, isCmd) in new[]
        {
            ("crude.parcels.cost-scope.workspace_v1", currentBody, false),
            ("crude.parcels.cost-scope.preview_v1", retainedBody, false),
            ("crude.parcels.cost-scope.record_v1", wrongDayBody, true),
        })
        {
            try
            {
                AssistantWorkspace.RequireFacilityContext(ops[opId], new(body, new()), cert, isCmd);
                throw new InvalidOperationException("Expected operation_context_mismatch for " + opId);
            }
            catch (ToolRefusal e) when (e.Code == "operation_context_mismatch") { }
        }
        // M5: Read-only ReadParcelCosts user cannot discover preview/record; each command kind enforces its exact write permission
        var readOnlyPerms = new[] { "ReadMarketData", "ReadTrades", "ReadParcelCosts" };
        if (!AssistantOperations.Permitted(ops["crude.parcels.cost-scope.workspace_v1"], readOnlyPerms) ||
            !AssistantOperations.Permitted(ops["crude.parcels.cost-scope.status_v1"], readOnlyPerms) ||
            AssistantOperations.Permitted(ops["crude.parcels.cost-scope.preview_v1"], readOnlyPerms) ||
            AssistantOperations.Permitted(ops["crude.parcels.cost-scope.record_v1"], readOnlyPerms))
            throw new InvalidOperationException("Read-only ReadParcelCosts must see reads/status only, never preview/record");
        var enrollPerms = new[] { "ReadMarketData", "ReadTrades", "ReadParcelCosts", "EnrollParcelCosts" };
        var enrollBody = System.Text.Json.Nodes.JsonNode.Parse("""{"command":{"kind":"enroll"}}""")!.AsObject();
        var reviseBody = System.Text.Json.Nodes.JsonNode.Parse("""{"command":{"kind":"revise_freight"}}""")!.AsObject();
        var approveBody = System.Text.Json.Nodes.JsonNode.Parse("""{"command":{"kind":"accept_book"}}""")!.AsObject();
        if (!AssistantOperations.Permitted(ops["crude.parcels.cost-scope.record_v1"], enrollPerms) ||
            !AssistantOperations.Permitted(ops["crude.parcels.cost-scope.record_v1"], enrollPerms, enrollBody) ||
            AssistantOperations.Permitted(ops["crude.parcels.cost-scope.record_v1"], enrollPerms, reviseBody) ||
            AssistantOperations.Permitted(ops["crude.parcels.cost-scope.record_v1"], enrollPerms, approveBody))
            throw new InvalidOperationException("Cost write proposals must match exact command kind permission");
        Console.WriteLine("PASS F5 crude parcel cost workspace and assistant operation contracts");
    }
}
