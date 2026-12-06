using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Power;
using OpenEtrm.Shared.Numerics;

internal static class IsoTopologyChecks
{
    private static ExactDecimal D(string value) => ExactDecimal.Parse(value);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void RequireThrowsCode(Action action, string expectedCode, string message)
    {
        try
        {
            action();
        }
        catch (MarketDataException ex) when (ex.Code == expectedCode)
        {
            return;
        }
        catch (MarketDataException ex)
        {
            throw new InvalidOperationException($"{message}: expected {expectedCode}, got {ex.Code} ({ex.Message})");
        }
        throw new InvalidOperationException($"{message}: expected {expectedCode} exception");
    }

    private static IsoMarketContract MakeMarket(
        ReferenceRevision rev,
        string code,
        string name,
        string clockCode,
        int daMinutes,
        int rtPhysMinutes,
        int? rtFmmMinutes,
        IsoVirtualRtBasis virtualBasis,
        IsoLmpStructure lmpStructure,
        int congestionSign,
        IsoFtrSettlementMeasure ftrMeasure,
        bool supportsOptions,
        IsoFtrBillingStyle billingStyle,
        IsoCapacityMarketKind capacityKind) =>
        new(
            rev,
            code,
            name,
            new ReferenceKey(rev, clockCode),
            new ReferenceKey(rev, "usd"),
            new ReferenceKey(rev, "mwh"),
            new ReferenceKey(rev, "mw"),
            new ReferenceKey(rev, "nerc_holidays"),
            daMinutes,
            rtPhysMinutes,
            rtFmmMinutes,
            virtualBasis,
            lmpStructure,
            congestionSign,
            ftrMeasure,
            supportsOptions,
            billingStyle,
            capacityKind,
            D("0.01"));

    public static void Run()
    {
        var rev = new ReferenceRevision(Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var usd = new ReferenceKey(rev, "usd");
        var mwh = new ReferenceKey(rev, "mwh");
        var priceUnit = new PriceUnit(usd, mwh, D("1"));

        // 1. All 7 North American ISO market contracts validate cleanly
        var pjm = MakeMarket(rev, "pjm", "PJM Interconnection", "america_new_york", 60, 5, null,
            IsoVirtualRtBasis.HourlyIntegratedRtLmp, IsoLmpStructure.EnergyCongestionLoss, 1,
            IsoFtrSettlementMeasure.CongestionComponent, true, IsoFtrBillingStyle.ProRataMonthly, IsoCapacityMarketKind.Rpm);
        var ercot = MakeMarket(rev, "ercot", "ERCOT", "america_chicago", 60, 15, null,
            IsoVirtualRtBasis.HourlyMean15mSpp, IsoLmpStructure.SingleSpp, 1,
            IsoFtrSettlementMeasure.SettlementPointPrice, true, IsoFtrBillingStyle.UpfrontInvoice, IsoCapacityMarketKind.NotApplicable);
        var miso = MakeMarket(rev, "miso", "MISO", "miso_est_fixed", 60, 5, null,
            IsoVirtualRtBasis.HourlyIntegratedRtLmp, IsoLmpStructure.EnergyCongestionLoss, 1,
            IsoFtrSettlementMeasure.CongestionComponent, true, IsoFtrBillingStyle.ProRataMonthly, IsoCapacityMarketKind.Pra);
        var caiso = MakeMarket(rev, "caiso", "CAISO", "america_los_angeles", 60, 5, 15,
            IsoVirtualRtBasis.HourlyMean15mFmmLmp, IsoLmpStructure.EnergyCongestionLoss, 1,
            IsoFtrSettlementMeasure.CongestionComponent, true, IsoFtrBillingStyle.BpmInvoice, IsoCapacityMarketKind.ResourceAdequacy);
        var nyiso = MakeMarket(rev, "nyiso", "NYISO", "america_new_york", 60, 5, null,
            IsoVirtualRtBasis.HourlyIntegratedRtLmp, IsoLmpStructure.EnergyCongestionLoss, -1,
            IsoFtrSettlementMeasure.CongestionComponent, false, IsoFtrBillingStyle.UpfrontOrMultiYear, IsoCapacityMarketKind.Icap);
        var isone = MakeMarket(rev, "iso_ne", "ISO New England", "america_new_york", 60, 5, null,
            IsoVirtualRtBasis.HourlyIntegratedRtLmp, IsoLmpStructure.EnergyCongestionLoss, 1,
            IsoFtrSettlementMeasure.CongestionComponent, false, IsoFtrBillingStyle.ProRataMonthly, IsoCapacityMarketKind.Fcm);
        var spp = MakeMarket(rev, "spp", "Southwest Power Pool", "america_chicago", 60, 5, null,
            IsoVirtualRtBasis.HourlyIntegratedRtLmp, IsoLmpStructure.EnergyCongestionLoss, 1,
            IsoFtrSettlementMeasure.CongestionComponent, false, IsoFtrBillingStyle.UpfrontSeasonal, IsoCapacityMarketKind.BilateralSeasonalRa);

        Require(pjm.Code == "pjm" && ercot.CapacityMarketKind == IsoCapacityMarketKind.NotApplicable, "PJM/ERCOT contracts");
        Require(nyiso.CongestionPayoffSign == -1 && !nyiso.FtrSupportsOptions, "NYISO -1 sign and obligation-only");
        Require(caiso.RtFmmMinutes == 15 && caiso.RtPhysicalSettlementMinutes == 5, "CAISO FMM/RTD cadences");
        Require(miso.Code == "miso" && isone.Code == "iso_ne" && spp.Code == "spp", "MISO/ISO-NE/SPP contracts");

        // Cross-field market rule refusals
        RequireThrowsCode(() => MakeMarket(rev, "bad_ercot", "Bad ERCOT", "america_chicago", 60, 15, null,
            IsoVirtualRtBasis.HourlyMean15mSpp, IsoLmpStructure.SingleSpp, 1,
            IsoFtrSettlementMeasure.CongestionComponent, true, IsoFtrBillingStyle.UpfrontInvoice, IsoCapacityMarketKind.NotApplicable),
            "iso_market_contract", "SingleSpp must use SettlementPointPrice");
        RequireThrowsCode(() => MakeMarket(rev, "bad_sign", "Bad Sign", "america_new_york", 60, 5, null,
            IsoVirtualRtBasis.HourlyIntegratedRtLmp, IsoLmpStructure.EnergyCongestionLoss, 0,
            IsoFtrSettlementMeasure.CongestionComponent, true, IsoFtrBillingStyle.ProRataMonthly, IsoCapacityMarketKind.Rpm),
            "iso_market_contract", "Congestion sign must be +1 or -1");
        RequireThrowsCode(() => MakeMarket(rev, "bad_spp_sign", "Bad SPP Sign", "america_chicago", 60, 15, null,
            IsoVirtualRtBasis.HourlyMean15mSpp, IsoLmpStructure.SingleSpp, -1,
            IsoFtrSettlementMeasure.SettlementPointPrice, true, IsoFtrBillingStyle.UpfrontInvoice, IsoCapacityMarketKind.NotApplicable),
            "iso_market_contract", "SingleSpp requires +1 sign");

        // 2. Clocks and DST / Zero-DST interval grids (MISO fixed-EST, PJM 5m/60m, ERCOT 15m/60m)
        var tzSource = TimeZoneDatabase.Installed();
        var tzVersion = tzSource.Version();
        var easternClock = PowerClock.FromRule(new ClockRule("america_new_york", "iana", null, "America/New_York", tzVersion), tzSource);
        var centralClock = PowerClock.FromRule(new ClockRule("america_chicago", "iana", null, "America/Chicago", tzVersion), tzSource);
        var pacificClock = PowerClock.FromRule(new ClockRule("america_los_angeles", "iana", null, "America/Los_Angeles", tzVersion), tzSource);
        var misoFixedEstClock = PowerClock.FromRule(new ClockRule("miso_est_fixed", "fixed_offset", -18000, null, null), tzSource);

        var springDay = new DateOnly(2026, 3, 8);
        var fallDay = new DateOnly(2026, 11, 1);
        var normalDay = new DateOnly(2026, 7, 15);

        // MISO fixed EST (-18000): ALWAYS 24 hours & 288 5-min intervals even on US DST dates!
        Require(miso.CompileDayAheadIntervals(springDay, springDay.AddDays(1), misoFixedEstClock, TimeOfUse.All(60), []).Length == 24, "MISO spring DA 24h");
        Require(miso.CompileDayAheadIntervals(fallDay, fallDay.AddDays(1), misoFixedEstClock, TimeOfUse.All(60), []).Length == 24, "MISO fall DA 24h");
        Require(miso.CompileRealTimePhysicalIntervals(springDay, springDay.AddDays(1), misoFixedEstClock, []).Length == 288, "MISO spring RT 288x5m");
        Require(miso.CompileRealTimePhysicalIntervals(fallDay, fallDay.AddDays(1), misoFixedEstClock, []).Length == 288, "MISO fall RT 288x5m");

        // PJM: 23/24/25 DA hours and 276/288/300 5-min RT intervals
        Require(pjm.CompileDayAheadIntervals(springDay, springDay.AddDays(1), easternClock, TimeOfUse.All(60), []).Length == 23, "PJM spring DA 23h");
        Require(pjm.CompileDayAheadIntervals(normalDay, normalDay.AddDays(1), easternClock, TimeOfUse.All(60), []).Length == 24, "PJM normal DA 24h");
        var pjmFallDa = pjm.CompileDayAheadIntervals(fallDay, fallDay.AddDays(1), easternClock, TimeOfUse.All(60), []);
        Require(pjmFallDa.Length == 25, "PJM fall DA 25h");
        Require(pjmFallDa.Count(i => i.HourBeginning == 1 && i.Occurrence == 1) == 1 &&
                pjmFallDa.Count(i => i.HourBeginning == 1 && i.Occurrence == 2) == 1, "PJM fall repeated hour occurrences");
        Require(pjm.CompileRealTimePhysicalIntervals(springDay, springDay.AddDays(1), easternClock, []).Length == 276, "PJM spring RT 276x5m");
        Require(pjm.CompileRealTimePhysicalIntervals(normalDay, normalDay.AddDays(1), easternClock, []).Length == 288, "PJM normal RT 288x5m");
        Require(pjm.CompileRealTimePhysicalIntervals(fallDay, fallDay.AddDays(1), easternClock, []).Length == 300, "PJM fall RT 300x5m");

        // ERCOT: 23/24/25 DA hours and 92/96/100 15-min RT intervals
        Require(ercot.CompileDayAheadIntervals(springDay, springDay.AddDays(1), centralClock, TimeOfUse.All(60), []).Length == 23, "ERCOT spring DA 23h");
        Require(ercot.CompileRealTimePhysicalIntervals(springDay, springDay.AddDays(1), centralClock, []).Length == 92, "ERCOT spring RT 92x15m");
        Require(ercot.CompileRealTimePhysicalIntervals(normalDay, normalDay.AddDays(1), centralClock, []).Length == 96, "ERCOT normal RT 96x15m");
        Require(ercot.CompileRealTimePhysicalIntervals(fallDay, fallDay.AddDays(1), centralClock, []).Length == 100, "ERCOT fall RT 100x15m");

        // CAISO WECC 6x16 (Mon-Sat HE 07-22 = HB 06-22) vs PJM 5x16 (Mon-Fri HE 08-23 = HB 07-23) in July 2026
        // July 2026: 31 days (Wed Jul 1 .. Fri Jul 31): 23 weekdays, 4 Saturdays (4,11,18,25), 4 Sundays.
        // With July 3 (Fri, observed Independence Day holiday): PJM peak days = 22 -> 22*16 = 352 hours.
        // CAISO WECC 6x16 with July 4 (Sat) holiday: Mon-Fri (23) + 3 non-holiday Saturdays = 26 -> 26*16 = 416 hours.
        var julStart = new DateOnly(2026, 7, 1);
        var augStart = new DateOnly(2026, 8, 1);
        var pjmOnPeak = TimeOfUse.WeekdayBlock(60, 7, 23, saturday: false);
        var caisoOnPeak = TimeOfUse.WeekdayBlock(60, 6, 22, saturday: true);
        Require(pjm.CountEligibleTouHours(julStart, augStart, easternClock, pjmOnPeak, [new DateOnly(2026, 7, 3)]) == 352, "PJM July 2026 OnPeak = 352h");
        Require(caiso.CountEligibleTouHours(julStart, augStart, pacificClock, caisoOnPeak, [new DateOnly(2026, 7, 4)]) == 416, "CAISO July 2026 WECC 6x16 = 416h");

        // 3. Multi-component LMP identity validation & NYISO -1 sign & path spread evaluation
        var h0 = pjm.CompileDayAheadIntervals(normalDay, normalDay.AddDays(1), easternClock, TimeOfUse.All(60), [])[0];
        var pjmSrcLmp = new IsoLmpIntervalComponents(h0.Start, h0.End,
            new UnitPrice(D("39.35"), priceUnit),
            new UnitPrice(D("32.10"), priceUnit),
            new UnitPrice(D("5.50"), priceUnit),
            new UnitPrice(D("1.75"), priceUnit),
            null, 1);
        var pjmSinkLmp = new IsoLmpIntervalComponents(h0.Start, h0.End,
            new UnitPrice(D("51.85"), priceUnit),
            new UnitPrice(D("32.10"), priceUnit),
            new UnitPrice(D("18.00"), priceUnit),
            new UnitPrice(D("1.75"), priceUnit),
            null, 1);
        IsoLmpValidator.ValidateInterval(pjm, pjmSrcLmp);
        IsoLmpValidator.ValidateInterval(pjm, pjmSinkLmp);
        var pjmSpread = IsoLmpEvaluator.ComputeSignedPathSpread(pjm, pjmSrcLmp, pjmSinkLmp);
        Require(pjmSpread.ToExactString() == "12.5", $"PJM congestion spread expected 12.5 got {pjmSpread.ToExactString()}");

        // PJM 4-component sum mismatch must refuse atomically
        var pjmBadLmp = pjmSrcLmp with { TotalLmp = new UnitPrice(D("39.40"), priceUnit) };
        RequireThrowsCode(() => IsoLmpValidator.ValidateInterval(pjm, pjmBadLmp),
            "iso_lmp_component_mismatch", "PJM 4-component sum mismatch must refuse");

        // NYISO: LBMP = Energy - Congestion + Loss (congestion_payoff_sign = -1)
        var nySrc = new IsoLmpIntervalComponents(h0.Start, h0.End,
            new UnitPrice(D("26.00"), priceUnit), // 30.00 - 5.50 + 1.50 = 26.00
            new UnitPrice(D("30.00"), priceUnit),
            new UnitPrice(D("5.50"), priceUnit),
            new UnitPrice(D("1.50"), priceUnit),
            null, 1);
        var nySink = new IsoLmpIntervalComponents(h0.Start, h0.End,
            new UnitPrice(D("13.50"), priceUnit), // 30.00 - 18.00 + 1.50 = 13.50
            new UnitPrice(D("30.00"), priceUnit),
            new UnitPrice(D("18.00"), priceUnit),
            new UnitPrice(D("1.50"), priceUnit),
            null, 1);
        IsoLmpValidator.ValidateInterval(nyiso, nySrc);
        IsoLmpValidator.ValidateInterval(nyiso, nySink);
        // NYISO TCC payoff = -(Sink_Cong - Source_Cong) = -(18.00 - 5.50) = -12.50
        var nySpread = IsoLmpEvaluator.ComputeSignedPathSpread(nyiso, nySrc, nySink);
        Require(nySpread.ToExactString() == "-12.5", $"NYISO congestion spread expected -12.5 got {nySpread.ToExactString()}");
        // Using +1 sum for NYISO must refuse
        var nyWrongSign = nySrc with { TotalLmp = new UnitPrice(D("37.00"), priceUnit) };
        RequireThrowsCode(() => IsoLmpValidator.ValidateInterval(nyiso, nyWrongSign),
            "iso_lmp_component_mismatch", "NYISO +1 sum must fail -1 LBMP identity");

        // ERCOT SingleSpp validation & spread
        var ercotH0 = ercot.CompileDayAheadIntervals(normalDay, normalDay.AddDays(1), centralClock, TimeOfUse.All(60), [])[0];
        var ercotSrc = new IsoLmpIntervalComponents(ercotH0.Start, ercotH0.End, null, null, null, null, new UnitPrice(D("29.50"), priceUnit), null);
        var ercotSink = new IsoLmpIntervalComponents(ercotH0.Start, ercotH0.End, null, null, null, null, new UnitPrice(D("42.00"), priceUnit), null);
        IsoLmpValidator.ValidateInterval(ercot, ercotSrc);
        IsoLmpValidator.ValidateInterval(ercot, ercotSink);
        Require(IsoLmpEvaluator.ComputeSignedPathSpread(ercot, ercotSrc, ercotSink).ToExactString() == "12.5", "ERCOT SPP spread = 12.5");
        RequireThrowsCode(() => IsoLmpValidator.ValidateInterval(ercot, pjmSrcLmp),
            "iso_lmp_structure_mismatch", "ERCOT SingleSpp must refuse split LMP components");

        // 4. Subhourly-to-hourly aggregation (PJM 12x5m & ERCOT 4x15m) + varying-output distinction
        var pjmRtDay = pjm.CompileRealTimePhysicalIntervals(normalDay, normalDay.AddDays(1), easternClock, []);
        var pjmFirstHour5m = pjmRtDay.Take(12).Select((iv, idx) =>
            new IsoIntervalComponentPrice(iv.Start, iv.End, IsoPriceMeasure.TotalLmp, new UnitPrice(idx < 6 ? D("100") : D("-100"), priceUnit), 1)).ToImmutableArray();
        var pjmHourlyMeans = IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(pjm, pjmFirstHour5m, easternClock);
        Require(pjmHourlyMeans.Length == 1 && pjmHourlyMeans[0].MeanPrice.ToExactString() == "0", "PJM 12x5m flat hourly mean = 0");
        // Verify varying 5m physical output (2 MW first 30m @ +100, 0 MW second 30m @ -100) = +100 USD, distinct from hourly mean 0
        var paired5mValue = IsoLmpEvaluator.EvaluatePairedIntervals(
            pjmFirstHour5m,
            [..Enumerable.Range(0, 12).Select(idx => idx < 6 ? D("2") : D("0"))]);
        Require(paired5mValue.ToExactString() == "100", $"PJM native 5m paired settlement expected 100 got {paired5mValue.ToExactString()}");

        var ercotRtDay = ercot.CompileRealTimePhysicalIntervals(normalDay, normalDay.AddDays(1), centralClock, []);
        var ercotPrices = new[] { "20", "30", "50", "60" };
        var ercotFirstHour15m = ercotRtDay.Take(4).Select((iv, idx) =>
            new IsoIntervalComponentPrice(iv.Start, iv.End, IsoPriceMeasure.SettlementPointPrice, new UnitPrice(D(ercotPrices[idx]), priceUnit), null)).ToImmutableArray();
        var ercotHourlyMeans = IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(ercot, ercotFirstHour15m, centralClock);
        Require(ercotHourlyMeans.Length == 1 && ercotHourlyMeans[0].MeanPrice.ToExactString() == "40", "ERCOT 4x15m hourly mean = 40");
        RequireThrowsCode(() => IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(ercot, [..ercotFirstHour15m.Take(3)], centralClock),
            "iso_lmp_incomplete_hour", "Incomplete 15-min set must refuse");

        // 5. MTA price_unit_basis normalization (ERCOT per_mw_hour vs PJM per_mw_period vs per_mw_calendar_day)
        var nodeA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var nodeB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var ercotAuction = new IsoAuctionDefinition(Guid.Parse("33333333-3333-3333-3333-333333333333"), "ercot",
            IsoAuctionKind.Monthly, "ERCOT_2026_07_M", 1, julStart, augStart, new DateTimeOffset(2026, 6, 20, 18, 0, 0, TimeSpan.Zero), "cleared");
        var ercotPeakWd = IsoMarketContract.BuildTouMask("on_peak", 60, 6, 22, peakSaturday: false);
        var ercotPeakWe = IsoMarketContract.BuildTouMask("weekend_on_peak", 60, 6, 22, peakSaturday: false);
        var ercotNightOff = IsoMarketContract.BuildTouMask("night_off_peak", 60, 6, 22, peakSaturday: false);
        var ercotHolidays = new[] { new DateOnly(2026, 7, 3) };
        var wdHours = ercot.CompileDayAheadIntervals(julStart, augStart, centralClock, ercotPeakWd, ercotHolidays);
        var weHours = ercot.CompileDayAheadIntervals(julStart, augStart, centralClock, ercotPeakWe, ercotHolidays);
        var offHours = ercot.CompileDayAheadIntervals(julStart, augStart, centralClock, ercotNightOff, ercotHolidays);
        Require(wdHours.Length + weHours.Length + offHours.Length == 744, "ERCOT 3-way TOU split must partition all 744 July hours");
        Require(wdHours.Select(i => i.Start).Concat(weHours.Select(i => i.Start)).Concat(offHours.Select(i => i.Start)).Distinct().Count() == 744,
            "ERCOT PeakWD, PeakWE, and OffPeak must be strictly pairwise disjoint");
        Require(weHours.Any(i => i.OperatingDate == new DateOnly(2026, 7, 3)) && !wdHours.Any(i => i.OperatingDate == new DateOnly(2026, 7, 3)),
            "ERCOT July 3 NERC holiday HE 07-22 must belong to PeakWE, not PeakWD");

        // ERCOT Obligation per_mw_hour: $2/MW-hr stays $2/MWh; 100 eligible hours = $200, 40 remaining = $80
        var ercotObMark = new IsoAuctionClearingPrice(Guid.NewGuid(), ercotAuction.Id, "peak_wd", IsoRightType.Obligation,
            nodeB, null, null, D("2"), IsoPriceUnitBasis.PerMwHour, usd, "OperatorRetainedFile", new string('a', 64));
        var ercotObRate = IsoAuctionMarkNormalizer.NormalizeToHourlyRate(ercot, ercotObMark, ercotAuction, centralClock, ercotPeakWd, [new DateOnly(2026, 7, 3)], priceUnit);
        Require(ercotObRate.ToExactString() == "2", $"ERCOT per_mw_hour rate expected 2 got {ercotObRate.ToExactString()}");
        Require(IsoAuctionMarkNormalizer.ComputePeriodValue(ercotObRate, 100, D("1")).ToExactString() == "200", "ERCOT 100h = $200");
        Require(IsoAuctionMarkNormalizer.ComputePeriodValue(ercotObRate, 40, D("1")).ToExactString() == "80", "ERCOT 40h = $80");

        // ERCOT Option per_mw_hour: same exact hourly rate handling
        var ercotOptMark = new IsoAuctionClearingPrice(Guid.NewGuid(), ercotAuction.Id, "peak_wd", IsoRightType.Option,
            null, nodeA, nodeB, D("2"), IsoPriceUnitBasis.PerMwHour, usd, "OperatorRetainedFile", new string('b', 64));
        var ercotOptRate = IsoAuctionMarkNormalizer.NormalizeToHourlyRate(ercot, ercotOptMark, ercotAuction, centralClock, ercotPeakWd, [new DateOnly(2026, 7, 3)], priceUnit);
        Require(ercotOptRate.ToExactString() == "2" && IsoAuctionMarkNormalizer.ComputePeriodValue(ercotOptRate, 100, D("1")).ToExactString() == "200", "ERCOT Option per_mw_hour");

        // PJM per_mw_period: $3,520/MW-month / 352 eligible OnPeak hours = $10/MWh; 160 remaining = $1,600
        var pjmAuction = new IsoAuctionDefinition(Guid.Parse("44444444-4444-4444-4444-444444444444"), "pjm",
            IsoAuctionKind.Monthly, "PJM_2026_07_BOPP", 1, julStart, augStart, new DateTimeOffset(2026, 6, 25, 17, 0, 0, TimeSpan.Zero), "cleared");
        var pjmObMark = new IsoAuctionClearingPrice(Guid.NewGuid(), pjmAuction.Id, "on_peak", IsoRightType.Obligation,
            nodeB, null, null, D("3520"), IsoPriceUnitBasis.PerMwPeriod, usd, "OperatorRetainedFile", new string('c', 64));
        var pjmObRate = IsoAuctionMarkNormalizer.NormalizeToHourlyRate(pjm, pjmObMark, pjmAuction, easternClock, pjmOnPeak, [new DateOnly(2026, 7, 3)], priceUnit);
        Require(pjmObRate.ToExactString() == "10", $"PJM per_mw_period rate expected 10 got {pjmObRate.ToExactString()}");
        Require(IsoAuctionMarkNormalizer.ComputePeriodValue(pjmObRate, 160, D("1")).ToExactString() == "1600", "PJM 160h remaining = $1,600");

        // PJM Option per_mw_period
        var pjmOptMark = new IsoAuctionClearingPrice(Guid.NewGuid(), pjmAuction.Id, "on_peak", IsoRightType.Option,
            null, nodeA, nodeB, D("3520"), IsoPriceUnitBasis.PerMwPeriod, usd, "OperatorRetainedFile", new string('d', 64));
        var pjmOptRate = IsoAuctionMarkNormalizer.NormalizeToHourlyRate(pjm, pjmOptMark, pjmAuction, easternClock, pjmOnPeak, [new DateOnly(2026, 7, 3)], priceUnit);
        Require(pjmOptRate.ToExactString() == "10" && IsoAuctionMarkNormalizer.ComputePeriodValue(pjmOptRate, 160, D("1")).ToExactString() == "1600", "PJM Option per_mw_period");

        // per_mw_calendar_day: June 2026 (30 days, 22 weekdays = 352 OnPeak hours w/ no holiday): $176/MW-day * 30 / 352 = $15/MWh
        var junStart = new DateOnly(2026, 6, 1);
        var pjmJunAuction = new IsoAuctionDefinition(Guid.Parse("55555555-5555-5555-5555-555555555555"), "pjm",
            IsoAuctionKind.Monthly, "PJM_2026_06_M", 1, junStart, julStart, new DateTimeOffset(2026, 5, 25, 17, 0, 0, TimeSpan.Zero), "cleared");
        var pjmDayMark = new IsoAuctionClearingPrice(Guid.NewGuid(), pjmJunAuction.Id, "on_peak", IsoRightType.Obligation,
            nodeB, null, null, D("176"), IsoPriceUnitBasis.PerMwCalendarDay, usd, "OperatorRetainedFile", new string('e', 64));
        var pjmDayRate = IsoAuctionMarkNormalizer.NormalizeToHourlyRate(pjm, pjmDayMark, pjmJunAuction, easternClock, pjmOnPeak, [], priceUnit);
        Require(pjmDayRate.ToExactString() == "15", $"PJM per_mw_calendar_day rate expected 15 got {pjmDayRate.ToExactString()}");

        // Obligation path clearing spread & NYISO -1 sign
        var nyAuction = new IsoAuctionDefinition(Guid.Parse("66666666-6666-6666-6666-666666666666"), "nyiso",
            IsoAuctionKind.Monthly, "NYISO_2026_07_TCC", 1, julStart, augStart, new DateTimeOffset(2026, 6, 20, 17, 0, 0, TimeSpan.Zero), "cleared");
        var nyMarkA = new IsoAuctionClearingPrice(Guid.NewGuid(), nyAuction.Id, "24h", IsoRightType.Obligation,
            nodeA, null, null, D("744"), IsoPriceUnitBasis.PerMwPeriod, usd, "OperatorRetainedFile", new string('1', 64));
        var nyMarkB = new IsoAuctionClearingPrice(Guid.NewGuid(), nyAuction.Id, "24h", IsoRightType.Obligation,
            nodeB, null, null, D("2232"), IsoPriceUnitBasis.PerMwPeriod, usd, "OperatorRetainedFile", new string('2', 64));
        // Node A = $1/MWh, Node B = $3/MWh -> NYISO (-1) path spread = -(3 - 1) = -2 USD/MWh
        var nyPathRate = IsoAuctionMarkNormalizer.ComputeObligationPathClearingRate(nyiso, nyMarkA, nyMarkB, nyAuction, easternClock, TimeOfUse.All(60), [], priceUnit);
        Require(nyPathRate.ToExactString() == "-2", $"NYISO obligation path MTA expected -2 got {nyPathRate.ToExactString()}");

        // Option clearing price on obligation-only ISO (NYISO) must refuse
        var nyOptMark = new IsoAuctionClearingPrice(Guid.NewGuid(), nyAuction.Id, "24h", IsoRightType.Option,
            null, nodeA, nodeB, D("500"), IsoPriceUnitBasis.PerMwPeriod, usd, "OperatorRetainedFile", new string('3', 64));
        RequireThrowsCode(() => IsoAuctionMarkNormalizer.NormalizeToHourlyRate(nyiso, nyOptMark, nyAuction, easternClock, TimeOfUse.All(60), [], priceUnit),
            "iso_option_unsupported", "NYISO must refuse option clearing prices");
        // Invalid mark shapes must refuse
        RequireThrowsCode(() => new IsoAuctionClearingPrice(Guid.NewGuid(), pjmAuction.Id, "on_peak", IsoRightType.Obligation,
            null, nodeA, nodeB, D("10"), IsoPriceUnitBasis.PerMwHour, usd, "OperatorRetainedFile", new string('4', 64)),
            "iso_auction_mark", "Obligation mark must carry NodeId only");
        RequireThrowsCode(() => new IsoAuctionClearingPrice(Guid.NewGuid(), pjmAuction.Id, "on_peak", IsoRightType.Option,
            null, nodeA, nodeA, D("10"), IsoPriceUnitBasis.PerMwHour, usd, "OperatorRetainedFile", new string('5', 64)),
            "iso_auction_mark", "Option mark requires distinct SourceNodeId and SinkNodeId");

        // 6. Node remap resolution (exact rational splits, multi-hop chains, cycle, diamond DAG memoization, and non-unit weight refusals)
        var nodeC = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var nodeD = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
        var nodeE = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
        var t1 = new DateOnly(2026, 6, 1);
        var t2 = new DateOnly(2026, 7, 1);
        var grp1 = Guid.NewGuid();
        var grp2 = Guid.NewGuid();
        var remaps = ImmutableArray.Create(
            new IsoNodeRemap(Guid.NewGuid(), "pjm", grp1, nodeA, nodeB, new ExactRatio(1, 3), t1, "bus_split"),
            new IsoNodeRemap(Guid.NewGuid(), "pjm", grp1, nodeA, nodeC, new ExactRatio(2, 3), t1, "bus_split"),
            new IsoNodeRemap(Guid.NewGuid(), "pjm", grp2, nodeC, nodeD, new ExactRatio(1, 2), t2, "bus_split"),
            new IsoNodeRemap(Guid.NewGuid(), "pjm", grp2, nodeC, nodeE, new ExactRatio(1, 2), t2, "bus_split"));

        var atT1 = IsoNodeRemapResolver.Resolve(nodeA, t1, remaps);
        Require(atT1.Length == 2 && atT1.Single(x => x.NodeId == nodeB).Weight == new ExactRatio(1, 3) &&
                atT1.Single(x => x.NodeId == nodeC).Weight == new ExactRatio(2, 3), "Single-hop split at t1");
        var atT2 = IsoNodeRemapResolver.Resolve(nodeA, t2, remaps);
        Require(atT2.Length == 3 &&
                atT2.Single(x => x.NodeId == nodeB).Weight == new ExactRatio(1, 3) &&
                atT2.Single(x => x.NodeId == nodeD).Weight == new ExactRatio(1, 3) &&
                atT2.Single(x => x.NodeId == nodeE).Weight == new ExactRatio(1, 3), "Two-hop exact rational remap at t2");

        // 32-layer diamond DAG must resolve instantaneously via O(V+E) memoization and conserve total weight = 1
        var diamondEdges = ImmutableArray.CreateBuilder<IsoNodeRemap>();
        var layerPrevA = Guid.NewGuid();
        var layerPrevB = Guid.NewGuid();
        var rootDiamond = Guid.NewGuid();
        var rootGrp = Guid.NewGuid();
        diamondEdges.Add(new IsoNodeRemap(Guid.NewGuid(), "pjm", rootGrp, rootDiamond, layerPrevA, new ExactRatio(1, 2), t1, "diamond"));
        diamondEdges.Add(new IsoNodeRemap(Guid.NewGuid(), "pjm", rootGrp, rootDiamond, layerPrevB, new ExactRatio(1, 2), t1, "diamond"));
        for (var layer = 1; layer < 31; layer++)
        {
            var nextA = Guid.NewGuid();
            var nextB = Guid.NewGuid();
            var ga = Guid.NewGuid();
            var gb = Guid.NewGuid();
            diamondEdges.Add(new IsoNodeRemap(Guid.NewGuid(), "pjm", ga, layerPrevA, nextA, new ExactRatio(1, 2), t1, "diamond"));
            diamondEdges.Add(new IsoNodeRemap(Guid.NewGuid(), "pjm", ga, layerPrevA, nextB, new ExactRatio(1, 2), t1, "diamond"));
            diamondEdges.Add(new IsoNodeRemap(Guid.NewGuid(), "pjm", gb, layerPrevB, nextA, new ExactRatio(1, 2), t1, "diamond"));
            diamondEdges.Add(new IsoNodeRemap(Guid.NewGuid(), "pjm", gb, layerPrevB, nextB, new ExactRatio(1, 2), t1, "diamond"));
            layerPrevA = nextA;
            layerPrevB = nextB;
        }
        var terminalSink = Guid.NewGuid();
        diamondEdges.Add(new IsoNodeRemap(Guid.NewGuid(), "pjm", Guid.NewGuid(), layerPrevA, terminalSink, ExactRatio.One, t1, "diamond"));
        diamondEdges.Add(new IsoNodeRemap(Guid.NewGuid(), "pjm", Guid.NewGuid(), layerPrevB, terminalSink, ExactRatio.One, t1, "diamond"));
        var diamondResolved = IsoNodeRemapResolver.Resolve(rootDiamond, t1, diamondEdges.ToImmutable());
        Require(diamondResolved.Length == 1 && diamondResolved[0].NodeId == terminalSink && diamondResolved[0].Weight == ExactRatio.One,
            "32-layer diamond DAG resolves in O(V+E) with exact weight conservation 1/1");

        // Depth 33 chain must refuse with iso_node_remap_cycle
        var deepEdges = ImmutableArray.CreateBuilder<IsoNodeRemap>();
        var deepStart = Guid.NewGuid();
        var prevDeep = deepStart;
        for (var hop = 0; hop < 33; hop++)
        {
            var nextDeep = Guid.NewGuid();
            deepEdges.Add(new IsoNodeRemap(Guid.NewGuid(), "pjm", Guid.NewGuid(), prevDeep, nextDeep, ExactRatio.One, t1, "deep"));
            prevDeep = nextDeep;
        }
        RequireThrowsCode(() => IsoNodeRemapResolver.Resolve(deepStart, t1, deepEdges.ToImmutable()),
            "iso_node_remap_cycle", "Depth 33 remap chain must refuse");

        // Non-unit weight sum must refuse
        var badGrp = Guid.NewGuid();
        var badWeights = ImmutableArray.Create(
            new IsoNodeRemap(Guid.NewGuid(), "pjm", badGrp, nodeA, nodeB, new ExactRatio(1, 3), t1, "bus_split"),
            new IsoNodeRemap(Guid.NewGuid(), "pjm", badGrp, nodeA, nodeC, new ExactRatio(1, 2), t1, "bus_split"));
        RequireThrowsCode(() => IsoNodeRemapResolver.Resolve(nodeA, t1, badWeights),
            "iso_node_remap_weights", "Non-unit remap weight sum must refuse");

        // Cycle must refuse
        var cyc1 = Guid.NewGuid();
        var cyc2 = Guid.NewGuid();
        var cycle = ImmutableArray.Create(
            new IsoNodeRemap(Guid.NewGuid(), "pjm", cyc1, nodeA, nodeB, ExactRatio.One, t1, "rename"),
            new IsoNodeRemap(Guid.NewGuid(), "pjm", cyc2, nodeB, nodeA, ExactRatio.One, t1, "rename"));
        RequireThrowsCode(() => IsoNodeRemapResolver.Resolve(nodeA, t1, cycle),
            "iso_node_remap_cycle", "Remap cycle must refuse");

        // 7. Adversarial hardening checks: multi-year >366 holiday slicing, to<=from, misaligned subhourly, lone 2nd DST occurrence, multiplier!=1, canonical wire enums
        var manyHolidays = Enumerable.Range(0, 420).Select(i => new DateOnly(2026, 1, 1).AddDays(i * 3)).ToArray();
        var threeYearHours = pjm.CountEligibleTouHours(new DateOnly(2026, 1, 1), new DateOnly(2029, 1, 1), easternClock, TimeOfUse.All(60), manyHolidays);
        Require(threeYearHours > 26000, $"Multi-year holiday slicing should succeed across 3 years: got {threeYearHours}");
        RequireThrowsCode(() => pjm.CountEligibleTouHours(julStart, julStart, easternClock, pjmOnPeak, []),
            "iso_market_contract", "CountEligibleTouHours must refuse to <= from");

        // Misaligned 15-minute subhourly cells (14:07-14:22 etc.) must refuse
        var misalignedBase = new DateTimeOffset(2026, 7, 15, 14, 7, 0, TimeSpan.Zero);
        var misaligned15m = Enumerable.Range(0, 4).Select(k =>
            new IsoIntervalComponentPrice(misalignedBase.AddMinutes(k * 15), misalignedBase.AddMinutes((k + 1) * 15),
                IsoPriceMeasure.SettlementPointPrice, new UnitPrice(D("25"), priceUnit), 1)).ToImmutableArray();
        RequireThrowsCode(() => IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(ercot, misaligned15m, centralClock),
            "iso_lmp_interval", "Misaligned 15-minute intervals must refuse");

        // Lone second DST fall-back hour (2026-11-01 01:00 CST = 07:00Z..08:00Z) must label Occurrence == 2
        var fallback2ndStart = new DateTimeOffset(2026, 11, 1, 7, 0, 0, TimeSpan.Zero);
        var fallback2nd = Enumerable.Range(0, 4).Select(k =>
            new IsoIntervalComponentPrice(fallback2ndStart.AddMinutes(k * 15), fallback2ndStart.AddMinutes((k + 1) * 15),
                IsoPriceMeasure.SettlementPointPrice, new UnitPrice(D("30"), priceUnit), 1)).ToImmutableArray();
        var fallbackAgg = IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(ercot, fallback2nd, centralClock);
        Require(fallbackAgg.Length == 1 && fallbackAgg[0].HourBeginning == 1 && fallbackAgg[0].Occurrence == 2,
            $"Lone second DST fall-back hour must report Occurrence 2, got {fallbackAgg[0].Occurrence}");

        // Non-unit price multiplier (!= 1) must refuse in LMP validation and MTA normalization
        var scaledUnit = new PriceUnit(usd, mwh, D("10"));
        var scaledMarkRate = new IsoLmpIntervalComponents(
            new DateTimeOffset(2026, 7, 15, 14, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 7, 15, 15, 0, 0, TimeSpan.Zero),
            null, null, null, null, new UnitPrice(D("25"), scaledUnit), 1);
        RequireThrowsCode(() => IsoLmpValidator.ValidateInterval(ercot, scaledMarkRate),
            "iso_lmp_unit_mismatch", "LMP validation must refuse price unit multiplier != 1");
        RequireThrowsCode(() => IsoAuctionMarkNormalizer.NormalizeToHourlyRate(ercot, ercotObMark, ercotAuction, centralClock, ercotPeakWd, [], scaledUnit),
            "iso_auction_mark", "MTA normalization must refuse price unit multiplier != 1");

        // Canonical wire enums aligned with SQL/API/UI
        Require(IsoLmpValidator.Wire(IsoLmpValidator.ParseMeasure("loss_component")) == "loss_component", "loss_component wire");
        Require(IsoLmpValidator.Wire(IsoLmpValidator.ParseMeasure("ancillary_clearing_price")) == "ancillary_clearing_price", "ancillary_clearing_price wire");
        Require(IsoLmpValidator.Wire(IsoLmpValidator.ParseSeriesRole("da_hourly_lmp")) == "da_hourly_lmp", "da_hourly_lmp wire");
        Require(IsoLmpValidator.Wire(IsoLmpValidator.ParseSeriesRole("rt_physical_interval_lmp")) == "rt_physical_interval_lmp", "rt_physical_interval_lmp wire");
        Require(IsoLmpValidator.Wire(IsoLmpValidator.ParseSeriesRole("rt_virtual_hourly_lmp")) == "rt_virtual_hourly_lmp", "rt_virtual_hourly_lmp wire");
        Require(IsoLmpValidator.Wire(IsoLmpValidator.ParseSeriesRole("rt_fmm_lmp")) == "rt_fmm_lmp", "rt_fmm_lmp wire");

        // ERCOT Settlement Point Type classification
        Require(IsoPricingTopology.IsErcotHubOrLoadZone("HU") && IsoPricingTopology.IsErcotHubOrLoadZone("LZ") && !IsoPricingTopology.IsErcotHubOrLoadZone("RN"), "ERCOT Hub/LZ classification");
        Require(IsoPricingTopology.IsErcotResourceNode("RN") && IsoPricingTopology.IsErcotResourceNode("PUN") && !IsoPricingTopology.IsErcotResourceNode("HU"), "ERCOT RN classification");

        Console.WriteLine("PASS ISO topology, 7-ISO contracts, DST/5m/15m grids, 4-component LMPs, MTA normalization, and node remaps");
    }
}
