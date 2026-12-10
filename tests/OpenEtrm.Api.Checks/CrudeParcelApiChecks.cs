using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;

internal static class CrudeParcelApiChecks
{
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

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
        var parcelId = Guid.Parse("40000000-0000-0000-0000-000000000001");
        var tradeA = Guid.Parse("50000000-0000-0000-0000-000000000001");
        var tradeB = Guid.Parse("50000000-0000-0000-0000-000000000002");

        // 1. Create command normalization & strict closed keys
        var create = CrudeParcelCommands.Normalize(Json(new
        {
            kind = "create",
            parcelKey = "  CARGO-2026-01 ",
            transportMode = "marine_vessel",
            legalEntityId = entityId,
            legalEntityRevision = 1,
            deliveryReferenceCatalogId = refCat,
            deliveryReferenceRevisionId = refRev,
            commodityCode = "synthetic_crude",
            gradeCode = "synthetic_grade_a",
            originFacilityCode = "test_facility_a",
            originCustodyPointCode = "test_delivery_point_a",
            destinationFacilityCode = "test_facility_a",
            destinationCustodyPointCode = "test_delivery_point_a",
            stage = "planned",
            liftingFrom = "2026-06-01T00:00:00Z",
            liftingTo = "2026-06-03T00:00:00Z",
            quantity = "100000.00",
            carrierReference = " MT-SYNTH-01 ",
            discrepancyTolerancePercent = "0.250",
            evidence = "  Voyage nomination schedule  "
        }));
        Require(create.Kind == "create", "create kind");
        Require(create.Command.Text("parcelKey") == "CARGO-2026-01", "parcelKey trimmed");
        Require(create.Command.Text("quantity") == "100000", "quantity canonical decimal");
        Require(create.Command.Text("discrepancyTolerancePercent") == "0.25", "tolerance canonical decimal");
        Require(create.Measurement is null, "create has no measurement");

        // Reject creating in cancelled stage or with extra fields or non-UTC lifting window
        RequireThrowsCode(() => CrudeParcelCommands.Normalize(Json(new
        {
            kind = "create", parcelKey = "X", transportMode = "pipeline",
            legalEntityId = entityId, legalEntityRevision = 1,
            deliveryReferenceCatalogId = refCat, deliveryReferenceRevisionId = refRev,
            commodityCode = "synthetic_crude", gradeCode = "synthetic_grade_a",
            originFacilityCode = "test_facility_a", originCustodyPointCode = "test_delivery_point_a",
            destinationFacilityCode = "test_facility_a", destinationCustodyPointCode = "test_delivery_point_a",
            stage = "cancelled", liftingFrom = "2026-06-01T00:00:00Z", liftingTo = "2026-06-02T00:00:00Z",
            quantity = "1000", carrierReference = "BATCH-1", discrepancyTolerancePercent = (string?)null, evidence = "ev"
        })), "crude_parcel_stage", "cannot create cancelled parcel");

        RequireThrowsCode(() => CrudeParcelCommands.Normalize(Json(new
        {
            kind = "create", parcelKey = "X", transportMode = "pipeline",
            legalEntityId = entityId, legalEntityRevision = 1,
            deliveryReferenceCatalogId = refCat, deliveryReferenceRevisionId = refRev,
            commodityCode = "synthetic_crude", gradeCode = "synthetic_grade_a",
            originFacilityCode = "test_facility_a", originCustodyPointCode = "test_delivery_point_a",
            destinationFacilityCode = "test_facility_a", destinationCustodyPointCode = "test_delivery_point_a",
            stage = "planned", liftingFrom = "2026-06-01T00:00:00+02:00", liftingTo = "2026-06-02T00:00:00Z",
            quantity = "1000", carrierReference = "BATCH-1", discrepancyTolerancePercent = (string?)null, evidence = "ev"
        })), "crude_parcel_input", "non-UTC Z instant refused");

        // 2. Measure command (API MPMS 11.1) computes exact VCF/GSV/NSV and rejects client-supplied computed values
        var measure = CrudeParcelCommands.Normalize(Json(new
        {
            kind = "measure",
            parcelId,
            expectedStateVersion = 1,
            role = "load_shore",
            ticketKey = "BL-001",
            expectedPreviousMeasurementId = (Guid?)null,
            observedAt = "2026-06-02T10:00:00Z",
            method = PetroleumMeasurement.ApiMpms111Method,
            commodityGroup = "crude_oil",
            grossObservedVolume = "10000",
            observedTemperature = "85",
            temperatureScale = "fahrenheit",
            gaugePressurePsi = "100",
            densityBasis = "api_60f",
            densityInput = "35",
            glassHydrometerCorrection = false,
            bswPercent = "0.25",
            meterFactor = "1.0012",
            vcfDecimalPlaces = 5,
            volumeDecimalPlaces = 2,
            obqRobVolume = (string?)null,
            evidence = "LACT prover ticket 44"
        }));
        Require(measure.Measurement is not null, "measure computes PetroleumMeasurementResult");
        Require(measure.Measurement!.Vcf!.Value == ExactDecimal.Parse("0.98866"), "measure VCF 0.98866");
        Require(measure.Measurement.GrossStandardVolume == ExactDecimal.Parse("9898.46"), "measure GSV 9898.46");
        Require(measure.Measurement.NetStandardVolume == ExactDecimal.Parse("9873.71"), "measure NSV 9873.71");

        // Extra computed field on API MPMS 11.1 request must be refused
        RequireThrowsCode(() => CrudeParcelCommands.Normalize(Json(new
        {
            kind = "measure", parcelId, expectedStateVersion = 1, role = "load_shore", ticketKey = "BL-001",
            expectedPreviousMeasurementId = (Guid?)null, observedAt = "2026-06-02T10:00:00Z",
            method = PetroleumMeasurement.ApiMpms111Method, commodityGroup = "crude_oil",
            grossObservedVolume = "10000", observedTemperature = "85", temperatureScale = "fahrenheit",
            gaugePressurePsi = "0", densityBasis = "api_60f", densityInput = "35",
            glassHydrometerCorrection = false, bswPercent = "0", meterFactor = "1",
            vcfDecimalPlaces = 5, volumeDecimalPlaces = 2, obqRobVolume = (string?)null,
            netStandardVolume = "9999", evidence = "spoofed NSV"
        })), "crude_parcel_input", "client-supplied NSV on API MPMS 11.1 refused");

        // 3. Allocate command canonicalizes line order & refuses duplicates / malformed lines
        var alloc1 = CrudeParcelCommands.Normalize(Json(new
        {
            kind = "allocate",
            parcelId,
            expectedStateVersion = 3,
            expectedAllocationPlanId = (Guid?)null,
            lines = new object[]
            {
                new { role = "owned_inventory", custodySide = "destination", tradeId = (Guid?)null, tradeRevision = (int?)null, quantity = "25000.0" },
                new { role = "sale", custodySide = "destination", tradeId = tradeB, tradeRevision = 1, quantity = "35000" },
                new { role = "supply", custodySide = "origin", tradeId = tradeA, tradeRevision = 1, quantity = "100000" }
            },
            evidence = "Commercial allocation"
        }));
        var alloc2 = CrudeParcelCommands.Normalize(Json(new
        {
            kind = "allocate",
            parcelId,
            expectedStateVersion = 3,
            expectedAllocationPlanId = (Guid?)null,
            lines = new object[]
            {
                new { role = "supply", custodySide = "origin", tradeId = tradeA, tradeRevision = 1, quantity = "100000.00" },
                new { role = "owned_inventory", custodySide = "destination", tradeId = (Guid?)null, tradeRevision = (int?)null, quantity = "25000" },
                new { role = "sale", custodySide = "destination", tradeId = tradeB, tradeRevision = 1, quantity = "35000.0" }
            },
            evidence = "  Commercial allocation "
        }));
        Require(alloc1.Command.GetRawText() == alloc2.Command.GetRawText(), "allocate canonicalizes line order and decimals identically");

        RequireThrowsCode(() => CrudeParcelCommands.Normalize(Json(new
        {
            kind = "allocate", parcelId, expectedStateVersion = 3, expectedAllocationPlanId = (Guid?)null,
            lines = new object[]
            {
                new { role = "sale", custodySide = "destination", tradeId = tradeB, tradeRevision = 1, quantity = "10000" },
                new { role = "sale", custodySide = "destination", tradeId = tradeB, tradeRevision = 1, quantity = "15000" }
            },
            evidence = "Duplicate target"
        })), "crude_parcel_allocation", "duplicate allocation target refused");

        // 4. PageReports admits crude_parcels as a supported non-navigable workspace page
        Require(PageReports.All.Contains("crude_parcels"), "crude_parcels in PageReports.All");
        Require(PageReports.Supported.Contains("crude_parcels"), "crude_parcels supported for assistant workspace reads");
        Require(!PageReports.Navigable.Contains("crude_parcels"), "crude_parcels stays non-navigable like facility_quantities");
        var report = Json(new { panels = new[] { new { panelId = "main", kind = "crude_parcels", selection = new { parcelId }, businessDate = "2021-01-15" } }, focusedPanelId = "main" });
        PageReports.Require(report);
        Require(PageReports.Dispatch(report) is { Page: "crude_parcels", Call.Operation.Id: "workspace.page_v1" }, "crude_parcels dispatches workspace.page_v1");
        Require(PageReports.BusinessDate(report) == new DateOnly(2021, 1, 15), "crude_parcels preserves operating businessDate");

        // 5. M5/H5/C3 adversarial regressions: >500 char evidence refused; direct NSV null GSV preserved; all 7 computed fields verified
        RequireThrowsCode(() => CrudeParcelCommands.Normalize(Json(new
        {
            kind = "release", parcelId, expectedStateVersion = 3, expectedAllocationPlanId = Guid.NewGuid(),
            evidence = new string('x', 501)
        })), "crude_parcel_input", "M5 evidence exceeding 500 chars refused");

        var directNsvOnly = CrudeParcelCommands.Normalize(Json(new
        {
            kind = "measure", parcelId, expectedStateVersion = 1, role = "load_shore", ticketKey = "DIR-1",
            expectedPreviousMeasurementId = (Guid?)null, observedAt = "2026-06-02T10:00:00Z",
            method = PetroleumMeasurement.DirectMethod, netStandardVolume = "50000",
            grossStandardVolume = (string?)null, bswPercent = (string?)null, obqRobVolume = (string?)null,
            evidence = "Pipeline certified NSV-only meter ticket"
        }));
        Require(directNsvOnly.Measurement!.GrossStandardVolume is null, "H5 direct NSV-only has null GSV");
        Require(directNsvOnly.Command.GetProperty("grossStandardVolume").ValueKind == JsonValueKind.Null,
            "H5 canonical direct command keeps grossStandardVolume null");
        var serializedDirect = CrudeParcelCommands.SerializeMeasurementComputation(directNsvOnly.Measurement);
        Require(serializedDirect.GetProperty("grossStandardVolume").ValueKind == JsonValueKind.Null,
            "H5 serialized computation keeps grossStandardVolume null");

        var stageId = Guid.NewGuid();
        var govId = Guid.NewGuid();
        var measId = Guid.NewGuid();
        var tamperedFacts = Json(new
        {
            parcel = new
            {
                id = parcelId, parcelKey = "TAMPER-1", parentParcelId = (Guid?)null, parentSplitId = (Guid?)null,
                transportMode = "marine_vessel", legalEntityId = entityId, legalEntityRevision = 1,
                deliveryReferenceCatalogId = refCat, deliveryReferenceRevisionId = refRev,
                commodityCode = "synthetic_crude", gradeCode = "synthetic_grade_a",
                quantityCode = "crude_bbl_60f", quantityBasis = "standard_volume_60f",
                quantityUnit = "bbl", quantityDimension = "volume", unitSymbol = "bbl",
                originFacilityCode = "fac_a", originCustodyPointCode = "pt_a",
                destinationFacilityCode = "fac_b", destinationCustodyPointCode = "pt_b"
            },
            stages = new[]
            {
                new
                {
                    id = stageId, revision = 1, previousId = (Guid?)null, stage = "planned",
                    liftingFrom = "2026-06-01T00:00:00Z", liftingTo = "2026-06-05T00:00:00Z",
                    quantity = "10000", carrierReference = "MT SYNTH", discrepancyTolerancePercent = (string?)null,
                    effectiveAt = "2026-05-20T00:00:00Z", evidence = "Init"
                }
            },
            splits = Array.Empty<object>(),
            measurements = new[]
            {
                new
                {
                    id = measId, role = "load_shore", ticketKey = "BL-001", revision = 1, previousId = (Guid?)null,
                    method = PetroleumMeasurement.ApiMpms111Method, observedAt = "2026-06-02T10:00:00Z",
                    commodityGroup = "crude_oil", grossObservedVolume = "10000", observedTemperature = "85",
                    temperatureScale = "fahrenheit", gaugePressurePsi = "100", densityBasis = "api_60f",
                    densityInput = "35", glassHydrometerCorrection = false, bswPercent = "0.25",
                    meterFactor = "1.0012", vcfDecimalPlaces = 5, volumeDecimalPlaces = 2, obqRobVolume = (string?)null,
                    density60 = measure.Measurement!.Density60KgM3!.Value.ToString(),
                    api60 = "39.999999", // tampered api60 with untouched vcf/gsv/nsv!
                    ctl = measure.Measurement.Ctl!.Value.ToString(),
                    cpl = measure.Measurement.Cpl!.Value.ToString(),
                    vcf = measure.Measurement.Vcf!.Value.ToString(),
                    grossStandardVolume = measure.Measurement.GrossStandardVolume!.Value.ToString(),
                    netStandardVolume = measure.Measurement.NetStandardVolume.ToString(),
                    effectiveAt = "2026-06-02T12:00:00Z", evidence = "Tampered API60"
                }
            },
            governingSelections = new[]
            {
                new
                {
                    id = govId, revision = 1, previousId = (Guid?)null,
                    supplyBasisKind = "planned_schedule", supplyMeasurementId = (Guid?)null,
                    dispositionBasisKind = "planned_schedule", dispositionMeasurementId = (Guid?)null,
                    effectiveAt = "2026-05-20T00:00:00Z", evidence = "Init"
                }
            },
            allocationPlans = Array.Empty<object>(),
            compatibleTrades = Array.Empty<object>()
        });
        RequireThrowsCode(() => CrudeParcelStore.AssessManaged(tamperedFacts, DateTimeOffset.Parse("2026-06-15T00:00:00Z")),
            "crude_parcel_integrity", "C3 AssessManaged must reject tampered api60 even when vcf/gsv/nsv match");

        Console.WriteLine("PASS crude parcel API command and page report checks");
    }
}
