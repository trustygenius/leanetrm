using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;

static class IsoFtrApiChecks
{
    public static void Run()
    {
        // 1. Valid CSV award intake file (primary auction + ARR zero-cost + negative counterflow clearing price)
        var validCsv = """
            external_award_id,external_account_id,source_node_code,sink_node_code,tou_class_code,delivery_from,delivery_to,mw_quantity,clearing_price,price_unit_basis,billing_schedule_policy,valuation_policy,acquisition_kind,currency_code
            AWD-PJM-001,PJM-ACCT-01,WEST_HUB,EAST_HUB,on_peak,2026-06-01,2026-06-30,25.5,1450.25,per_mw_period,pro_rata_monthly_installment_v1,nodal_congestion_curve_v1,primary_auction,usd
            AWD-PJM-002,PJM-ACCT-01,EAST_HUB,WEST_HUB,on_peak,2026-06-01,2026-06-30,10,0,per_mw_period,pro_rata_monthly_installment_v1,mark_to_auction_nodal_v1,arr_self_schedule_zero_cost,usd
            AWD-PJM-003,PJM-ACCT-01,EAST_HUB,WEST_HUB,off_peak,2026-06-01,2026-06-30,15,-320.50,per_mw_period,pro_rata_monthly_installment_v1,path_spread_curve_v1,primary_auction,usd
            """;
        var expectedSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(validCsv)));
        var parsedCsv = IsoFtrAwardIntakeParser.ParseFile("csv", validCsv, expectedSha);
        Require(parsedCsv.Rows.Length == 3, "Valid CSV award file parses 3 rows");
        Require(parsedCsv.DocumentSha256 == expectedSha, "CSV award parser computes exact UTF-8 SHA-256 digest");
        Require(parsedCsv.Rows[0].ExternalAwardId == "AWD-PJM-001" && parsedCsv.Rows[0].MwQuantity == "25.5", "CSV preserves award ID and MW quantity");
        Require(parsedCsv.Rows[2].ClearingPrice == "-320.50", "CSV permits negative counterflow clearing price");

        // 2. Valid JSON award intake file (both root array and {"rows":[...]} object)
        var validJson = """
            {
              "rows": [
                {
                  "external_award_id": "ERCOT-CRR-101",
                  "external_account_id": "ERCOT-CRRAH-01",
                  "source_node_code": "HB_WEST",
                  "sink_node_code": "HB_HOUSTON",
                  "tou_class_code": "peak_wd",
                  "delivery_from": "2026-07-01",
                  "delivery_to": "2026-07-31",
                  "mw_quantity": "50",
                  "clearing_price": "2.45",
                  "price_unit_basis": "per_mw_hour",
                  "billing_schedule_policy": "upfront_auction_invoice_v1",
                  "valuation_policy": "mark_to_auction_nodal_v1",
                  "acquisition_kind": "primary_auction",
                  "currency_code": "usd"
                }
              ]
            }
            """;
        var parsedJson = IsoFtrAwardIntakeParser.ParseFile("json", validJson);
        Require(parsedJson.Rows.Length == 1 && parsedJson.Rows[0].ExternalAwardId == "ERCOT-CRR-101", "Valid JSON object root parses 1 row");

        // 3. Refusal tests: size cap, SHA-256 mismatch, extra/missing CSV column, duplicate JSON key, extra JSON root key
        RequireThrowsCode(() => IsoFtrAwardIntakeParser.ParseFile("csv", new string('x', IsoFtrAwardIntakeParser.MaxRawBytes + 1)),
            "iso_ftr_award_size", "Over-1-MB award file must refuse");
        RequireThrowsCode(() => IsoFtrAwardIntakeParser.ParseFile("csv", validCsv, new string('0', 64)),
            "iso_ftr_sha_mismatch", "Mismatched documentSha256 must refuse");
        RequireThrowsCode(() => IsoFtrAwardIntakeParser.ParseFile("csv",
            "external_award_id,external_account_id,source_node_code,sink_node_code,tou_class_code,delivery_from,delivery_to,mw_quantity,clearing_price,price_unit_basis,billing_schedule_policy,valuation_policy,acquisition_kind,currency_code,extra_col\n" +
            "A1,ACC1,N1,N2,on_peak,2026-06-01,2026-06-30,10,100,per_mw_period,pro_rata_monthly_installment_v1,nodal_congestion_curve_v1,primary_auction,usd,oops"),
            "iso_ftr_award_schema", "Unknown CSV column must refuse");
        RequireThrowsCode(() => IsoFtrAwardIntakeParser.ParseFile("csv",
            "external_award_id,external_account_id,source_node_code,sink_node_code,tou_class_code,delivery_from,delivery_to,mw_quantity,clearing_price,price_unit_basis,billing_schedule_policy,valuation_policy,acquisition_kind\n" +
            "A1,ACC1,N1,N2,on_peak,2026-06-01,2026-06-30,10,100,per_mw_period,pro_rata_monthly_installment_v1,nodal_congestion_curve_v1,primary_auction"),
            "iso_ftr_award_schema", "Missing currency_code column must refuse");
        RequireThrowsCode(() => IsoFtrAwardIntakeParser.ParseFile("json",
            """{"rows":[],"extra":true}"""),
            "iso_ftr_award_schema", "Extra JSON root property must refuse");
        RequireThrowsCode(() => IsoFtrAwardIntakeParser.ParseFile("json",
            """[{"external_award_id":"A1","external_award_id":"A2","external_account_id":"ACC1","source_node_code":"N1","sink_node_code":"N2","tou_class_code":"on_peak","delivery_from":"2026-06-01","delivery_to":"2026-06-30","mw_quantity":"10","clearing_price":"100","price_unit_basis":"per_mw_period","billing_schedule_policy":"pro_rata_monthly_installment_v1","valuation_policy":"nodal_congestion_curve_v1","acquisition_kind":"primary_auction","currency_code":"usd"}]"""),
            "iso_ftr_award_schema", "Duplicate JSON object key must refuse");

        // 4. Domain invariants enforced in parser: primary MW must be > 0, ARR cost must be 0, secondary not allowed in primary award intake, source != sink
        RequireThrowsCode(() => IsoFtrAwardIntakeParser.ParseFile("csv",
            "external_award_id,external_account_id,source_node_code,sink_node_code,tou_class_code,delivery_from,delivery_to,mw_quantity,clearing_price,price_unit_basis,billing_schedule_policy,valuation_policy,acquisition_kind,currency_code\n" +
            "A1,ACC1,N1,N2,on_peak,2026-06-01,2026-06-30,-10,100,per_mw_period,pro_rata_monthly_installment_v1,nodal_congestion_curve_v1,primary_auction,usd"),
            "iso_ftr_primary_quantity", "Negative MW on primary auction award must refuse");
        RequireThrowsCode(() => IsoFtrAwardIntakeParser.ParseFile("csv",
            "external_award_id,external_account_id,source_node_code,sink_node_code,tou_class_code,delivery_from,delivery_to,mw_quantity,clearing_price,price_unit_basis,billing_schedule_policy,valuation_policy,acquisition_kind,currency_code\n" +
            "A1,ACC1,N1,N2,on_peak,2026-06-01,2026-06-30,10,5.00,per_mw_period,pro_rata_monthly_installment_v1,nodal_congestion_curve_v1,arr_self_schedule_zero_cost,usd"),
            "iso_ftr_arr_cost", "Non-zero clearing price on ARR self-schedule must refuse");
        RequireThrowsCode(() => IsoFtrAwardIntakeParser.ParseFile("csv",
            "external_award_id,external_account_id,source_node_code,sink_node_code,tou_class_code,delivery_from,delivery_to,mw_quantity,clearing_price,price_unit_basis,billing_schedule_policy,valuation_policy,acquisition_kind,currency_code\n" +
            "A1,ACC1,N1,N1,on_peak,2026-06-01,2026-06-30,10,100,per_mw_period,pro_rata_monthly_installment_v1,nodal_congestion_curve_v1,primary_auction,usd"),
            "iso_ftr_award_row", "Identical source and sink node must refuse");

        // 5. Structured JSON award trimming & secondary_bilateral_v1 refusal on auction awards
        var paddedJson = """
            [{"external_award_id":"  AWD-TRIM-1  ","external_account_id":"  ACC-1 ","source_node_code":" N1 ","sink_node_code":" N2 ","tou_class_code":" on_peak ","delivery_from":" 2026-06-01 ","delivery_to":" 2026-06-30 ","mw_quantity":" 10 ","clearing_price":" 100 ","price_unit_basis":" per_mw_period ","billing_schedule_policy":" pro_rata_monthly_installment_v1 ","valuation_policy":" nodal_congestion_curve_v1 ","acquisition_kind":" primary_auction ","currency_code":" usd "}]
            """;
        var parsedTrimmed = IsoFtrAwardIntakeParser.ParseFile("json", paddedJson);
        Require(parsedTrimmed.Rows[0].ExternalAwardId == "AWD-TRIM-1"
            && parsedTrimmed.Rows[0].ExternalAccountId == "ACC-1"
            && parsedTrimmed.Rows[0].SourceNodeCode == "N1"
            && parsedTrimmed.Rows[0].CurrencyCode == "usd",
            "Structured award intake must trim surrounding whitespace on every field");
        RequireThrowsCode(() => IsoFtrAwardIntakeParser.ParseFile("csv",
            "external_award_id,external_account_id,source_node_code,sink_node_code,tou_class_code,delivery_from,delivery_to,mw_quantity,clearing_price,price_unit_basis,billing_schedule_policy,valuation_policy,acquisition_kind,currency_code\n" +
            "A1,ACC1,N1,N2,on_peak,2026-06-01,2026-06-30,10,100,per_mw_period,secondary_bilateral_v1,nodal_congestion_curve_v1,primary_auction,usd"),
            "iso_ftr_billing_schedule", "secondary_bilateral_v1 must be rejected on primary auction award intake");

        // 6. Closed JSON DTOs reject unmapped fields (including removed funding override fields)
        var jsonOpts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<SaveIsoAccountRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","isoMarketCode":"pjm","legalEntityId":"22222222-2222-2222-2222-222222222222","legalEntityRevision":1,"externalAccountId":"PJM-1","displayName":"PJM Account","accountRole":"ftr_participant","effectiveFrom":"2026-06-01","extraUnexpected":true}""",
            jsonOpts), "Closed ISO FTR request DTO must reject unmapped JSON fields");
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<DetermineIsoFtrAccountHourFundingRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","isoAccountId":"22222222-2222-2222-2222-222222222222","hourStartUtc":"2026-07-06T12:00:00Z","verifiedHourlyPayoffs":[]}""",
            jsonOpts), "DetermineIsoFtrAccountHourFundingRequest must reject removed verifiedHourlyPayoffs override field");
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<DetermineIsoFtrAccountHourFundingRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","isoAccountId":"22222222-2222-2222-2222-222222222222","hourStartUtc":"2026-07-06T12:00:00Z","snapshotId":"33333333-3333-3333-3333-333333333333"}""",
            jsonOpts), "DetermineIsoFtrAccountHourFundingRequest must reject removed snapshotId field");

        // 7. Slice 3 closed JSON DTOs reject unmapped fields and margin registry lists ISO credit methodologies
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<BookIsoFtrOptionRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","extraField":1}""", jsonOpts),
            "BookIsoFtrOptionRequest must reject unmapped JSON fields");
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<RecordIsoBillingDeterminantsRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","extraField":1}""", jsonOpts),
            "RecordIsoBillingDeterminantsRequest must reject unmapped JSON fields");
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<AllocateIsoArrRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","extraField":1}""", jsonOpts),
            "AllocateIsoArrRequest must reject unmapped JSON fields");
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<ConvertIsoArrToFtrRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","extraField":1}""", jsonOpts),
            "ConvertIsoArrToFtrRequest must reject unmapped JSON fields");
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<SaveIsoAuctionBidPortfolioRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","extraField":1}""", jsonOpts),
            "SaveIsoAuctionBidPortfolioRequest must reject unmapped JSON fields");
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<EvaluateIsoFtrCreditRequest>(
            """{"methodology":"IsoPjmFtrCredit","extraField":1}""", jsonOpts),
            "EvaluateIsoFtrCreditRequest must reject unmapped JSON fields");
        Require(MarginAnalyticsStore.SupportedMethodologies.Any(m => m.MethodFamily == "IsoPjmFtrCredit" && m.MethodVersion == "pjm_ftr_credit_v1"),
            "MarginAnalyticsStore must expose IsoPjmFtrCredit (pjm_ftr_credit_v1)");
        Require(MarginAnalyticsStore.SupportedMethodologies.Any(m => m.MethodFamily == "IsoErcotCrrCredit" && m.MethodVersion == "ercot_crr_credit_v1"),
            "MarginAnalyticsStore must expose IsoErcotCrrCredit (ercot_crr_credit_v1)");

        // 8. PageReports registers blotter_new_ftr and blotter_iso_ftr
        Require(PageReports.NotSupported.Contains("blotter_new_ftr") && PageReports.NotSupported.Contains("blotter_iso_ftr"),
            "blotter_new_ftr and blotter_iso_ftr must be registered in PageReports");

        // 9. Slice 4 closed JSON DTOs reject unmapped fields
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<BookIsoVirtualRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","extraField":1}""", jsonOpts),
            "BookIsoVirtualRequest must reject unmapped JSON fields");
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<ImportIsoVirtualAwardsRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","extraField":1}""", jsonOpts),
            "ImportIsoVirtualAwardsRequest must reject unmapped JSON fields");
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<BookStagedIsoVirtualAwardsRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","extraField":1}""", jsonOpts),
            "BookStagedIsoVirtualAwardsRequest must reject unmapped JSON fields");
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<RecordIsoVirtualDeterminationRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","extraField":1}""", jsonOpts),
            "RecordIsoVirtualDeterminationRequest must reject unmapped JSON fields");

        // 10. Staged virtual external_strip_id bounding (<= 128 chars while preserving trailing 16-hex hash)
        var shortKey = "PJM-VIRT-01|2020-11-01|virtual_supply|NODE_A||energy_da_rt_spread_v1|intraday_rt_forward_mark_v1|15eb0cde44defd21";
        Require(IsoVirtualStore.BoundExternalStripId($"  {shortKey}  ") == shortKey,
            "Strip keys <= 128 chars must pass through trimmed and unchanged");
        var longErcot = "ERCOT-DEMO-VRT-01|2026-11-01|dam_ptp_obligation|HB_WEST|HB_HOUSTON|ercot_dam_ptp_spp_v1|intraday_rt_forward_mark_v1|6ca1804e568cf5f8";
        var longPjmCong = "PJM-DEMO-VRT-01|2026-11-01|up_to_congestion|PJM_WESTERN_HUB|PJM_EASTERN_HUB|pjm_utc_congestion_only_v1|intraday_rt_forward_mark_v1|1e9d1f12866756ea";
        var longPjmLoss = "PJM-DEMO-VRT-01|2026-11-01|up_to_congestion|PJM_WESTERN_HUB|PJM_EASTERN_HUB|pjm_utc_congestion_plus_loss_v1|intraday_rt_forward_mark_v1|9c19af50d6ae03f9";
        var longCaiso = "CAISO-DEMO-VRT-01|2026-11-01|virtual_demand|TH_NP15_GEN-APND||energy_da_rt_spread_v1|intraday_rt_forward_mark_v1|5926345b84a3d67d";
        foreach (var k in new[] { longErcot, longPjmCong, longPjmLoss, longCaiso })
        {
            Require(k.Length > IsoVirtualStore.MaxExternalStripIdLength, $"Test fixture key must exceed 128 chars: {k.Length}");
            var bounded = IsoVirtualStore.BoundExternalStripId(k);
            Require(bounded.Length is >= 1 and <= IsoVirtualStore.MaxExternalStripIdLength, $"Bounded key must fit 1..128 chars (got {bounded.Length})");
            Require(bounded == bounded.Trim(), "Bounded external_strip_id must have no leading or trailing whitespace");
            Require(bounded.EndsWith(k[^17..], StringComparison.Ordinal), "Bounded external_strip_id must preserve trailing |16-hex intake hash");
            Require(IsoVirtualStore.BoundExternalStripId(k) == bounded, "BoundExternalStripId must be deterministic");
        }
        var sharedPrefixA = new string('x', 120) + "|a|0123456789abcdef";
        var sharedPrefixB = new string('x', 120) + "|b|fedcba9876543210";
        Require(IsoVirtualStore.BoundExternalStripId(sharedPrefixA) != IsoVirtualStore.BoundExternalStripId(sharedPrefixB),
            "Overlong strip keys sharing a 111-char prefix must remain distinct via their trailing hash");
        var customOverlong = new string('z', 200);
        var boundedCustom = IsoVirtualStore.BoundExternalStripId(customOverlong);
        Require(boundedCustom.Length == IsoVirtualStore.MaxExternalStripIdLength && boundedCustom[111] == '|',
            "Overlong keys without an intake hash suffix must hash deterministically to 128 chars");

        Console.WriteLine("PASS ISO FTR API intake parser, trimming, billing guard, 1 MB cap, Slice 2/3/4 closed DTO contracts, external_strip_id bounding, ISO credit registration, and page report classification");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Check failed: {message}");
    }

    private static void RequireThrowsCode(Action action, string expectedCode, string message)
    {
        try { action(); }
        catch (MarketDataException ex) when (ex.Code == expectedCode) { return; }
        catch (MarketDataException ex) { throw new InvalidOperationException($"{message}: expected code '{expectedCode}', got '{ex.Code}' ({ex.Message})"); }
        throw new InvalidOperationException($"{message}: expected MarketDataException '{expectedCode}' but no exception was thrown.");
    }

    private static void RequireThrows<TException>(Action action, string message) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"{message}: expected {typeof(TException).Name}.");
    }
}
