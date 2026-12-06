using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Power;

static class IsoTopologyApiChecks
{
    public static void Run()
    {
        var rev = new ReferenceRevision(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Guid.Parse("22222222-2222-2222-2222-222222222222"));
        ReferenceKey Key(string code) => new(rev, code);
        var usd = Key("usd");
        var mwh = Key("power_mwh");
        var mw = Key("power_mw");
        var nerc = Key("nerc_holidays");
        var priceUnit = new PriceUnit(usd, mwh, ExactDecimal.Parse("1"));

        var pjm = new IsoMarketContract(rev, "pjm", "PJM Interconnection", Key("america_new_york"), usd, mwh, mw, nerc,
            60, 5, null, IsoVirtualRtBasis.HourlyIntegratedRtLmp, IsoLmpStructure.EnergyCongestionLoss, +1,
            IsoFtrSettlementMeasure.CongestionComponent, true, IsoFtrBillingStyle.ProRataMonthly,
            IsoCapacityMarketKind.Rpm, ExactDecimal.Parse("0.01"));
        var nyiso = new IsoMarketContract(rev, "nyiso", "NYISO", Key("america_new_york"), usd, mwh, mw, nerc,
            60, 5, null, IsoVirtualRtBasis.HourlyIntegratedRtLmp, IsoLmpStructure.EnergyCongestionLoss, -1,
            IsoFtrSettlementMeasure.CongestionComponent, false, IsoFtrBillingStyle.UpfrontOrMultiYear,
            IsoCapacityMarketKind.Icap, ExactDecimal.Parse("0.01"));
        var ercot = new IsoMarketContract(rev, "ercot", "ERCOT", Key("america_chicago"), usd, mwh, mw, nerc,
            60, 15, null, IsoVirtualRtBasis.HourlyMean15mSpp, IsoLmpStructure.SingleSpp, +1,
            IsoFtrSettlementMeasure.SettlementPointPrice, true, IsoFtrBillingStyle.UpfrontInvoice,
            IsoCapacityMarketKind.NotApplicable, ExactDecimal.Parse("0.01"));

        // 1. PJM multi-component parser (60m DA + 5m RT + sum mismatch rejection)
        using (var doc = JsonDocument.Parse("""
            {"pnode_id":"51288","datetime_beginning_utc":"2026-07-15T14:00:00Z","total_lmp_da":"42.50","system_energy_price_da":"30.00","congestion_price_da":"11.25","marginal_loss_price_da":"1.25","version_nbr":1}
            """))
        {
            var row = PowerImportProtocol.PjmComponents(doc.RootElement, pjm, "DA", "51288", 60, priceUnit);
            Require(row.TotalLmp!.Value.ToString() == "42.5", "PJM DA total LMP");
            Require(row.CongestionComponent!.Value.ToString() == "11.25", "PJM DA congestion component");
            Require(row.End - row.Start == TimeSpan.FromMinutes(60), "PJM DA 60-minute interval");
        }
        using (var doc5 = JsonDocument.Parse("""
            {"pnode_id":"51288","datetime_beginning_utc":"2026-07-15T14:05:00Z","total_lmp_rt":"39.00","system_energy_price_rt":"28.00","congestion_price_rt":"10.00","marginal_loss_price_rt":"1.00","version_nbr":2}
            """))
        {
            var row5 = PowerImportProtocol.PjmComponents(doc5.RootElement, pjm, "RT", "51288", 5, priceUnit);
            Require(row5.End - row5.Start == TimeSpan.FromMinutes(5), "PJM RT 5-minute interval");
            Require(row5.ProviderRevision == 2, "PJM RT provider revision");
        }
        using (var docBad = JsonDocument.Parse("""
            {"pnode_id":"51288","datetime_beginning_utc":"2026-07-15T14:00:00Z","total_lmp_da":"99.00","system_energy_price_da":"30.00","congestion_price_da":"11.25","marginal_loss_price_da":"1.25","version_nbr":1}
            """))
        {
            RequireThrowsCode(() => PowerImportProtocol.PjmComponents(docBad.RootElement, pjm, "DA", "51288", 60, priceUnit),
                "iso_lmp_component_mismatch", "PJM 4-component mismatch must refuse");
        }

        // 2. ERCOT SPP multi-component wrapper (15m RT including DSTFlag & LZEW skip)
        var tz = TimeZoneDatabase.Installed();
        var central = PowerClock.FromRule(new ClockRule("america_chicago", "iana", null, "America/Chicago", tz.Version()), tz);
        var ercotWindow = PowerImportProtocol.Window(new DateOnly(2026, 7, 15), new DateOnly(2026, 7, 15), central, 15);
        using (var ercotDoc = JsonDocument.Parse("""
            {
              "fields": [{"name":"deliveryDate"},{"name":"deliveryHour"},{"name":"deliveryInterval"},{"name":"settlementPoint"},{"name":"settlementPointType"},{"name":"settlementPointPrice"},{"name":"DSTFlag"}],
              "data": [
                ["2026-07-15", 1, 1, "HB_NORTH", "HU", 24.50, false],
                ["2026-07-15", 1, 1, "HB_NORTH", "LZEW", 99.99, false],
                ["2026-07-15", 1, 2, "HB_NORTH", "HU", 26.25, false]
              ]
            }
            """))
        {
            var rows = PowerImportProtocol.ErcotSppComponents(ercotDoc.RootElement, ercot, "RT", "HB_NORTH", ercotWindow, priceUnit, providerRevision: 3);
            Require(rows.Length == 2, "ERCOT SPP skips LZEW and parses 2 15-min intervals");
            Require(rows[0].SettlementPointPrice!.Value.ToString() == "24.5", "ERCOT interval 1 SPP");
            Require(rows[1].SettlementPointPrice!.Value.ToString() == "26.25", "ERCOT interval 2 SPP");
            Require(rows[0].ProviderRevision == 3 && rows[1].ProviderRevision == 3, "ERCOT SPP preserves explicit providerRevision");
            RequireThrowsCode(() => PowerImportProtocol.ErcotSppComponents(ercotDoc.RootElement, ercot, "RT", "HB_NORTH", ercotWindow, priceUnit, providerRevision: 0),
                "power_import", "ERCOT SPP must refuse non-positive provider revision");
        }

        // 3. Hosted-safe CSV & JSON LMP file parsers (PJM +1, NYISO -1, ERCOT SPP, SHA-256, >1 MB refusal, strict schemas)
        var pjmCsv = """
            starts_at_utc,ends_at_utc,total_lmp,energy_component,congestion_component,loss_component,provider_revision
            2026-07-15T14:00:00Z,2026-07-15T15:00:00Z,42.50,30.00,11.25,1.25,1
            2026-07-15T15:00:00Z,2026-07-15T16:00:00Z,45.00,31.00,12.50,1.50,1
            """;
        var parsedPjmCsv = IsoIntakeParsers.ParseComponentLmpFile("csv", pjmCsv, pjm, 60, priceUnit);
        Require(parsedPjmCsv.Rows.Length == 2, "PJM CSV parsed 2 rows");
        Require(parsedPjmCsv.DocumentSha256 == IsoIntakeParsers.ComputeUtf8Sha256(pjmCsv), "Exact UTF-8 SHA-256 digest");

        var nyJson = """
            [{"starts_at_utc":"2026-07-15T14:00:00Z","ends_at_utc":"2026-07-15T15:00:00Z","total_lmp":"26.00","energy_component":"30.00","congestion_component":"5.50","loss_component":"1.50","provider_revision":1}]
            """;
        var parsedNy = IsoIntakeParsers.ParseComponentLmpFile("json", nyJson, nyiso, 60, priceUnit);
        Require(parsedNy.Rows.Length == 1 && parsedNy.Rows[0].CongestionComponent!.Value.ToString() == "5.5", "NYISO -1 LBMP parsed");

        var ercotCsv = """
            starts_at_utc,ends_at_utc,settlement_point_price,provider_revision
            2026-07-15T14:00:00Z,2026-07-15T14:15:00Z,31.25,1
            """;
        var parsedErcot = IsoIntakeParsers.ParseComponentLmpFile("csv", ercotCsv, ercot, 15, priceUnit);
        Require(parsedErcot.Rows.Length == 1 && parsedErcot.Rows[0].SettlementPointPrice!.Value.ToString() == "31.25", "ERCOT SPP CSV parsed");

        RequireThrowsCode(() => IsoIntakeParsers.ParseComponentLmpFile("csv", new string('a', IsoIntakeParsers.MaxFileBytes + 1), pjm, 60, priceUnit),
            "iso_lmp_file", "Over-1-MB LMP file must refuse");
        RequireThrowsCode(() => IsoIntakeParsers.ParseComponentLmpFile("csv",
            "starts_at_utc,ends_at_utc,total_lmp,energy_component,congestion_component,loss_component\n2026-07-15T14:00:00Z,2026-07-15T15:00:00Z,42.50,30.00,11.25,1.25", pjm, 60, priceUnit),
            "iso_lmp_file", "Missing provider_revision must refuse");
        RequireThrowsCode(() => IsoIntakeParsers.ParseComponentLmpFile("csv",
            "starts_at_utc,ends_at_utc,settlement_point_price,provider_revision,unexpected_col\n2026-07-15T14:00:00Z,2026-07-15T14:15:00Z,31.25,1,foo", ercot, 15, priceUnit),
            "iso_lmp_file", "Unknown CSV column must refuse");
        RequireThrowsCode(() => IsoIntakeParsers.ParseComponentLmpFile("json",
            """{"rows":[{"starts_at_utc":"2026-07-15T14:00:00Z","ends_at_utc":"2026-07-15T14:15:00Z","settlement_point_price":"31.25","provider_revision":1}],"extra":true}""",
            ercot, 15, priceUnit),
            "iso_lmp_file", "Extra JSON root property must refuse");
        RequireThrowsCode(() => IsoIntakeParsers.ParseComponentLmpFile("json",
            """[{"starts_at_utc":"2026-07-15T14:00:00Z","ends_at_utc":"2026-07-15T14:15:00Z","settlement_point_price":"31.25","settlement_point_price":"99.00","provider_revision":1}]""",
            ercot, 15, priceUnit),
            "iso_lmp_file", "Duplicate JSON object key must refuse");
        RequireThrowsCode(() => IsoIntakeParsers.ParseComponentLmpFile("csv",
            "starts_at_utc,ends_at_utc,settlement_point_price,provider_revision\n2026-07-15T14:00:00,2026-07-15T14:15:00,31.25,1", ercot, 15, priceUnit),
            "iso_lmp_file", "Offset-less timestamp must refuse");
        RequireThrowsCode(() => IsoIntakeParsers.ParseComponentLmpFile("csv",
            "starts_at_utc,ends_at_utc,settlement_point_price,provider_revision\n2026-07-15T14:07:00Z,2026-07-15T14:22:00Z,31.25,1", ercot, 15, priceUnit),
            "iso_lmp_interval", "Misaligned 15-minute cell boundary must refuse");

        // 4. Hosted-safe CSV & JSON auction clearing mark parsers
        var nodeA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var nodeB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var nodes = new Dictionary<string, Guid> { ["WEST_HUB"] = nodeA, ["EAST_HUB"] = nodeB };
        var touSet = new HashSet<string> { "on_peak", "peak_wd" };

        var pjmAucCsv = """
            tou_class_code,right_type,node_code,source_node_code,sink_node_code,clearing_price,price_unit_basis,currency_code
            on_peak,obligation,WEST_HUB,,,1250.00,per_mw_period,usd
            on_peak,option,,WEST_HUB,EAST_HUB,480.00,per_mw_period,usd
            """;
        var parsedAuc = IsoIntakeParsers.ParseAuctionClearingFile("csv", pjmAucCsv, pjm, nodes, touSet);
        Require(parsedAuc.Rows.Length == 2, "PJM auction CSV parsed obligation + option");
        Require(parsedAuc.Rows[0].PriceUnitBasis == IsoPriceUnitBasis.PerMwPeriod, "PJM per_mw_period preserved");
        Require(parsedAuc.Rows[1].SourceNodeId == nodeA && parsedAuc.Rows[1].SinkNodeId == nodeB, "Option source/sink resolved");

        // Ambiguous node code across network models must refuse
        RequireThrowsCode(() => IsoIntakeParsers.ParseAuctionClearingFile("csv", pjmAucCsv, pjm, nodes, touSet,
            ambiguousNodeCodes: new HashSet<string> { "WEST_HUB" }),
            "iso_auction_mark_input", "Ambiguous node code across network models must refuse");

        // Unknown CSV column on auction clearing file must refuse
        RequireThrowsCode(() => IsoIntakeParsers.ParseAuctionClearingFile("csv",
            "tou_class_code,right_type,node_code,clearing_price,price_unit_basis,currency_code,bogus\non_peak,obligation,WEST_HUB,1250.00,per_mw_period,usd,x",
            pjm, nodes, touSet),
            "iso_auction_file", "Unknown auction CSV column must refuse");

        // NYISO must refuse option rows in clearing files
        RequireThrowsCode(() => IsoIntakeParsers.ParseAuctionClearingFile("csv", pjmAucCsv, nyiso, nodes, touSet),
            "iso_option_unsupported", "NYISO clearing import must refuse option marks");

        // Unknown node must refuse
        var badNodeCsv = """
            tou_class_code,right_type,node_code,source_node_code,sink_node_code,clearing_price,price_unit_basis,currency_code
            peak_wd,obligation,UNKNOWN_NODE,,,2.00,per_mw_hour,usd
            """;
        RequireThrowsCode(() => IsoIntakeParsers.ParseAuctionClearingFile("csv", badNodeCsv, ercot, nodes, touSet),
            "iso_node_missing", "Unknown node code must refuse");

        // 5. Closed JSON contracts reject unmapped fields
        var jsonOpts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        RequireThrows<JsonException>(() => JsonSerializer.Deserialize<SaveIsoNetworkModelRequest>(
            """{"requestId":"11111111-1111-1111-1111-111111111111","isoMarketCode":"pjm","modelCode":"M1","effectiveFrom":"2026-06-01","sourceCode":"pjm_src","extraUnexpected":true}""",
            jsonOpts), "Closed ISO request record must reject unmapped JSON fields");

        // 6. PageReports registers iso_markets & iso_auctions
        Require(PageReports.NotSupported.Contains("iso_markets") && PageReports.NotSupported.Contains("iso_auctions"),
            "iso_markets and iso_auctions must be registered in PageReports");

        Console.WriteLine("PASS ISO API protocol, 1 MB file parsers, closed contracts, and page report classification");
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
