using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;

internal static class CrudeParcelCostApiChecks
{
    private static JsonElement Json(object value) =>
        JsonSerializer.SerializeToElement(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void RequireThrowsCode(Action action, string code, string message)
    {
        try { action(); }
        catch (MarketDataException ex) when (ex.Code == code) { return; }
        catch (MarketDataException ex) { throw new InvalidOperationException($"{message}: expected {code}, got {ex.Code} ({ex.Message})"); }
        throw new InvalidOperationException($"{message}: expected {code}");
    }

    public static void Run()
    {
        var entityId = Guid.Parse("30000000-0000-0000-0000-000000000001");
        var refCat = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var refRev = Guid.Parse("20000000-0000-0000-0000-000000000001");
        var bookA = Guid.Parse("40000000-0000-0000-0000-000000000001");
        var bookB = Guid.Parse("40000000-0000-0000-0000-000000000002");
        var acctBook = Guid.Parse("50000000-0000-0000-0000-000000000001");
        var policyId = Guid.Parse("60000000-0000-0000-0000-000000000001");
        var parcelId = Guid.Parse("70000000-0000-0000-0000-000000000001");

        // 1. Accounting book creation normalization & closed schema
        var createBook = CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "create_accounting_book",
            code = "synth_accounting_usd",
            name = "  Synthetic Accounting USD ",
            legalEntityId = entityId,
            legalEntityRevision = 1,
            referenceCatalogId = refCat,
            referenceRevisionId = refRev,
            currencyCode = "usd",
            tradingBookIds = new[] { bookA },
            evidence = "  F0 synthetic book setup  "
        }));
        Require(createBook.Kind == "create_accounting_book", "create_accounting_book kind");
        Require(createBook.Command.Text("name") == "Synthetic Accounting USD", "name trimmed");
        Require(createBook.Command.Text("evidence") == "F0 synthetic book setup", "evidence trimmed");

        // Duplicate trading books or empty list refused
        RequireThrowsCode(() => CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "create_accounting_book",
            code = "synth_accounting_usd",
            name = "Synthetic",
            legalEntityId = entityId,
            legalEntityRevision = 1,
            referenceCatalogId = refCat,
            referenceRevisionId = refRev,
            currencyCode = "usd",
            tradingBookIds = Array.Empty<Guid>(),
            evidence = "ev"
        })), "crude_parcel_cost_input", "empty tradingBookIds refused");
        RequireThrowsCode(() => CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "create_accounting_book",
            code = "synth_accounting_usd",
            name = "Synthetic",
            legalEntityId = entityId,
            legalEntityRevision = 1,
            referenceCatalogId = refCat,
            referenceRevisionId = refRev,
            currencyCode = "usd",
            tradingBookIds = new[] { bookA, bookA },
            evidence = "ev"
        })), "crude_parcel_cost_input", "duplicate tradingBookIds refused");

        // 2. Coverage revision normalization sorts book IDs deterministically
        var revise = CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "revise_book_coverage",
            accountingBookId = acctBook,
            expectedCoverageRevision = 1,
            tradingBookIds = new[] { bookB, bookA },
            evidence = "Add book B"
        }));
        var sortedIds = revise.Command.GetProperty("tradingBookIds").EnumerateArray().Select(x => x.GetGuid()).ToArray();
        Require(sortedIds.SequenceEqual([bookA, bookB]), "tradingBookIds canonicalized in order");

        // 3. Policy proposal computes deterministic SHA-256 request digest bound to coverage revision
        var propose1 = CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "propose_cost_policy",
            policyCode = CrudeParcelCostLedger.SyntheticProfileCode,
            version = 1,
            accountingBookId = acctBook,
            expectedCoverageRevision = 1,
            referenceCatalogId = refCat,
            referenceRevisionId = refRev,
            currencyCode = "usd",
            quantityCode = "crude_bbl_60f",
            roundingPolicy = CrudeReceiptCash.RoundingImplementation,
            decimalPlaces = 2,
            maxLifetimeClaims = 100,
            maxAcceptedFreightRevisions = 10000,
            evidence = "F0 synthetic cost profile"
        }));
        var digest = propose1.Command.Text("requestDigest");
        Require(digest.Length == 64 && digest.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')), "64-hex request digest");
        var proposeCov2 = CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "propose_cost_policy",
            policyCode = CrudeParcelCostLedger.SyntheticProfileCode,
            version = 1,
            accountingBookId = acctBook,
            expectedCoverageRevision = 2,
            referenceCatalogId = refCat,
            referenceRevisionId = refRev,
            currencyCode = "usd",
            quantityCode = "crude_bbl_60f",
            roundingPolicy = CrudeReceiptCash.RoundingImplementation,
            decimalPlaces = 2,
            maxLifetimeClaims = 100,
            maxAcceptedFreightRevisions = 10000,
            evidence = "F0 synthetic cost profile"
        }));
        Require(proposeCov2.Command.Text("requestDigest") != digest, "changing expectedCoverageRevision changes requestDigest");

        // Invalid rounding policy, leading-digit code or trailing newline refused
        RequireThrowsCode(() => CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "propose_cost_policy",
            policyCode = CrudeParcelCostLedger.SyntheticProfileCode,
            version = 1,
            accountingBookId = acctBook,
            expectedCoverageRevision = 1,
            referenceCatalogId = refCat,
            referenceRevisionId = refRev,
            currencyCode = "usd",
            quantityCode = "crude_bbl_60f",
            roundingPolicy = "away_from_zero",
            decimalPlaces = 2,
            maxLifetimeClaims = 100,
            maxAcceptedFreightRevisions = 10000,
            evidence = "bad"
        })), "crude_parcel_cost_input", "unsupported rounding policy refused");
        RequireThrowsCode(() => CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "propose_cost_policy",
            policyCode = "1bad_code",
            version = 1,
            accountingBookId = acctBook,
            expectedCoverageRevision = 1,
            referenceCatalogId = refCat,
            referenceRevisionId = refRev,
            currencyCode = "usd",
            quantityCode = "crude_bbl_60f",
            roundingPolicy = CrudeReceiptCash.RoundingImplementation,
            decimalPlaces = 2,
            maxLifetimeClaims = 100,
            maxAcceptedFreightRevisions = 10000,
            evidence = "bad"
        })), "crude_parcel_cost_input", "leading digit policyCode refused");

        // 4. Policy approval requires exact 64-hex digest (no trailing newline) and publish/withdraw action
        var approve = CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "approve_cost_policy",
            policyProposalId = policyId,
            action = "publish",
            expectedApprovalRevision = 0,
            expectedDigest = digest,
            evidence = "Independent controller approval"
        }));
        Require(approve.Command.Text("action") == "publish", "approve action");
        RequireThrowsCode(() => CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "approve_cost_policy",
            policyProposalId = policyId,
            action = "publish",
            expectedApprovalRevision = 0,
            expectedDigest = digest + "\n",
            evidence = "trailing newline"
        })), "crude_parcel_cost_input", "trailing newline on expectedDigest refused");
        RequireThrowsCode(() => CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "approve_cost_policy",
            policyProposalId = policyId,
            action = "auto_approve",
            expectedApprovalRevision = 0,
            expectedDigest = digest,
            evidence = "bad"
        })), "crude_parcel_cost_input", "unknown approval action refused");

        // 5. Parcel cost enrollment normalization & extra-key rejection
        var enroll = CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "enroll_parcel_cost",
            parcelId,
            expectedParcelStateVersion = 4,
            accountingBookId = acctBook,
            expectedCoverageRevision = 1,
            policyProposalId = policyId,
            expectedPolicyApprovalRevision = 1,
            evidence = "Enroll whole received parcel before dispatch"
        }));
        Require(enroll.Kind == "enroll_parcel_cost", "enroll kind");
        RequireThrowsCode(() => CrudeParcelCostCommands.Normalize(Json(new
        {
            kind = "enroll_parcel_cost",
            parcelId,
            expectedParcelStateVersion = 4,
            accountingBookId = acctBook,
            expectedCoverageRevision = 1,
            policyProposalId = policyId,
            expectedPolicyApprovalRevision = 1,
            evidence = "Extra field",
            admittedCost = "7000000"
        })), "crude_parcel_cost_input", "unexpected extra field refused");

        // 6. Existing CrudeParcelCommands accepts optional expectedStructuralRevision without breaking omission
        var stageWithStruct = CrudeParcelCommands.Normalize(Json(new
        {
            kind = "stage",
            parcelId,
            expectedStateVersion = 2,
            expectedStageRevision = 1,
            expectedStructuralRevision = 1,
            stage = "scheduled",
            liftingFrom = "2026-06-01T00:00:00Z",
            liftingTo = "2026-06-03T00:00:00Z",
            quantity = "100000",
            carrierReference = "MT-1",
            discrepancyTolerancePercent = (string?)null,
            evidence = "Confirm schedule"
        }));
        Require(stageWithStruct.Command.GetProperty("expectedStructuralRevision").GetInt32() == 1, "expectedStructuralRevision preserved");
        RequireThrowsCode(() => CrudeParcelCommands.Normalize(Json(new
        {
            kind = "stage",
            parcelId,
            expectedStateVersion = 2,
            expectedStageRevision = 1,
            expectedStructuralRevision = -1,
            stage = "scheduled",
            liftingFrom = "2026-06-01T00:00:00Z",
            liftingTo = "2026-06-03T00:00:00Z",
            quantity = "100000",
            carrierReference = "MT-1",
            discrepancyTolerancePercent = (string?)null,
            evidence = "Bad rev"
        })), "crude_parcel_input", "negative expectedStructuralRevision refused");

        // 7. Governance read request rejects unmapped JSON fields
        var threw = false;
        try
        {
            _ = JsonSerializer.Deserialize<CrudeParcelCostGovernanceReadRequest>(
                """{"context":{"effectiveOn":"2021-01-15","knowledgeMode":"current","retained":null},"extra":1}""",
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            threw = true;
        }
        Require(threw, "CrudeParcelCostGovernanceReadRequest rejects unmapped field");

        Console.WriteLine("PASS crude parcel cost API command and structural revision checks (F2)");
    }
}
