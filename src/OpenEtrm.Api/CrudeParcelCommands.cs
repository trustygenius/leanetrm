using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

public sealed record NormalizedCrudeParcelCommand(
    string Kind,
    JsonElement Command,
    PetroleumMeasurementResult? Measurement);

// Closed-schema validation and canonicalization for physical crude/liquids
// parcel commands. Evaluates petroleum measurements strictly in managed code
// and rejects client-fabricated computed quantities or implicit defaults.
public static class CrudeParcelCommands
{
    public const string Profile = CrudeParcelLedger.Implementation;
    private static readonly Regex PlainNumber = new(@"^-?(0|[1-9][0-9]*)([.][0-9]{1,18})?$", RegexOptions.CultureInvariant);
    private static readonly Regex UtcInstant = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.(\d{1,6}|\d{6}0))?Z$", RegexOptions.CultureInvariant);
    private static readonly Regex CodePattern = new(@"^[a-z0-9][a-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant);

    internal static MarketDataException Invalid(string message = "Supply complete explicit crude parcel terms, UTC timestamps, quantities and evidence.") =>
        new("crude_parcel_input", message);

    private static void RequireKeys(JsonElement value, params string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object ||
            value.EnumerateObject().Count() != names.Length ||
            value.EnumerateObject().Any(p => !names.Contains(p.Name, StringComparer.Ordinal)) ||
            names.Any(n => !value.TryGetProperty(n, out _)))
            throw Invalid();
    }

    private static Guid RequiredId(JsonElement value, string key)
    {
        var field = value.GetProperty(key);
        if (field.ValueKind != JsonValueKind.String || !Guid.TryParseExact(field.GetString(), "D", out var id) || id == Guid.Empty)
            throw Invalid($"Supply a valid non-empty UUID for {key}.");
        return id;
    }

    private static Guid? OptionalId(JsonElement value, string key)
    {
        var field = value.GetProperty(key);
        return field.ValueKind == JsonValueKind.Null ? null : RequiredId(value, key);
    }

    private static int RequiredInt(JsonElement value, string key, int min, int max)
    {
        var field = value.GetProperty(key);
        if (field.ValueKind != JsonValueKind.Number || !field.TryGetInt32(out var n) || n < min || n > max ||
            field.GetRawText() != n.ToString(CultureInfo.InvariantCulture))
            throw Invalid($"Supply an integer in [{min}, {max}] for {key}.");
        return n;
    }

    private static int? OptionalInt(JsonElement value, string key, int min, int max)
    {
        var field = value.GetProperty(key);
        return field.ValueKind == JsonValueKind.Null ? null : RequiredInt(value, key, min, max);
    }

    private static bool RequiredBool(JsonElement value, string key)
    {
        var field = value.GetProperty(key);
        if (field.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw Invalid($"Supply an explicit boolean for {key}.");
        return field.GetBoolean();
    }

    private static string RequiredCode(JsonElement value, string key)
    {
        var field = value.GetProperty(key);
        if (field.ValueKind != JsonValueKind.String) throw Invalid($"Supply an explicit reference code for {key}.");
        var text = field.GetString()!;
        if (!CodePattern.IsMatch(text)) throw Invalid($"Invalid reference code syntax for {key}.");
        return text;
    }

    private static string RequiredKey(JsonElement value, string key)
    {
        var field = value.GetProperty(key);
        if (field.ValueKind != JsonValueKind.String) throw Invalid($"Supply explicit text for {key}.");
        return GasOperationText.Key(field.GetString()!, "crude_parcel_input");
    }

    private static string RequiredEvidence(JsonElement value, string key = "evidence")
    {
        var field = value.GetProperty(key);
        if (field.ValueKind != JsonValueKind.String) throw Invalid("Supply explicit operational evidence.");
        var text = GasOperationText.Evidence(field.GetString()!, "crude_parcel_input");
        if (text.Length > 500) throw Invalid("Operational evidence cannot exceed 500 characters.");
        return text;
    }

    private static (string Canonical, DateTimeOffset Instant) RequiredUtc(JsonElement value, string key)
    {
        var field = value.GetProperty(key);
        if (field.ValueKind != JsonValueKind.String) throw Invalid($"Supply an explicit UTC instant for {key}.");
        var text = field.GetString()!;
        if (!UtcInstant.IsMatch(text)) throw Invalid($"Use an explicit UTC instant ending in Z for {key}.");
        var instant = TradingInstant.Parse(text, "crude_parcel_input");
        return (FormatUtc(instant), instant);
    }

    internal static string FormatUtc(DateTimeOffset instant) =>
        instant.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFF'Z'", CultureInfo.InvariantCulture);

    private static ExactDecimal RequiredDecimal(JsonElement value, string key)
    {
        var field = value.GetProperty(key);
        if (field.ValueKind != JsonValueKind.String) throw Invalid($"Supply a decimal string for {key}.");
        var text = field.GetString()!;
        if (text.Length > 45 || !PlainNumber.IsMatch(text)) throw Invalid($"Invalid decimal syntax for {key}.");
        return ExactDecimal.Parse(text);
    }

    private static ExactDecimal? OptionalDecimal(JsonElement value, string key)
    {
        var field = value.GetProperty(key);
        return field.ValueKind == JsonValueKind.Null ? null : RequiredDecimal(value, key);
    }

    private static ExactDecimal PositiveDecimal(JsonElement value, string key)
    {
        var n = RequiredDecimal(value, key);
        if (n.CompareTo(default) <= 0) throw Invalid($"{key} must be strictly positive.");
        return n;
    }

    private static string? OptionalTolerance(JsonElement value)
    {
        var tol = OptionalDecimal(value, "discrepancyTolerancePercent");
        if (tol is null) return null;
        if (tol.Value.CompareTo(default) < 0 || tol.Value.CompareTo(ExactDecimal.Parse("100")) > 0)
            throw new MarketDataException("crude_parcel_stage", "Discrepancy tolerance percentage must lie in [0, 100].");
        return tol.Value.ToString();
    }

    private static JsonElement Serialize(object value) =>
        JsonSerializer.SerializeToElement(value, GasOwnedOperations.Json);

    public static NormalizedCrudeParcelCommand Normalize(JsonElement body)
    {
        try
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("kind", out var kindField) ||
                kindField.ValueKind != JsonValueKind.String)
                throw Invalid();
            var kind = kindField.GetString()!;
            int? expectedStructuralRevision = null;
            var stripped = body;
            if (body.TryGetProperty("expectedStructuralRevision", out _))
            {
                if (kind == "create") throw Invalid("Create commands do not take expectedStructuralRevision.");
                expectedStructuralRevision = RequiredInt(body, "expectedStructuralRevision", 0, 1000000);
                var obj = System.Text.Json.Nodes.JsonNode.Parse(body.GetRawText())!.AsObject();
                obj.Remove("expectedStructuralRevision");
                stripped = JsonSerializer.SerializeToElement(obj, GasOwnedOperations.Json);
            }
            var normalized = kind switch
            {
                "create" => NormalizeCreate(stripped),
                "stage" => NormalizeStage(stripped),
                "split" => NormalizeSplit(stripped),
                "measure" => NormalizeMeasure(stripped),
                "governing" => NormalizeGoverning(stripped),
                "allocate" => NormalizeAllocate(stripped),
                "release" => NormalizeRelease(stripped),
                _ => throw Invalid("Choose a supported crude parcel command: create, stage, split, measure, governing, allocate, or release.")
            };
            if (expectedStructuralRevision is { } rev)
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(normalized.Command.GetRawText())!.AsObject();
                node["expectedStructuralRevision"] = rev;
                normalized = normalized with { Command = JsonSerializer.SerializeToElement(node, GasOwnedOperations.Json) };
            }
            return normalized;
        }
        catch (MarketDataException error) when (error.Code is "numeric_range" or "numeric_format")
        {
            throw Invalid();
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or OverflowException)
        {
            throw Invalid();
        }
    }

    private static NormalizedCrudeParcelCommand NormalizeCreate(JsonElement body)
    {
        RequireKeys(body, "kind", "parcelKey", "transportMode", "legalEntityId", "legalEntityRevision",
            "deliveryReferenceCatalogId", "deliveryReferenceRevisionId", "commodityCode", "gradeCode",
            "originFacilityCode", "originCustodyPointCode", "destinationFacilityCode", "destinationCustodyPointCode",
            "stage", "liftingFrom", "liftingTo", "quantity", "carrierReference", "discrepancyTolerancePercent", "evidence");
        var mode = CrudeParcelLedger.ParseTransportMode(body.Text("transportMode"));
        var stage = CrudeParcelLedger.ParseStage(body.Text("stage"));
        if (stage == CrudeParcelStageKind.Cancelled)
            throw new MarketDataException("crude_parcel_stage", "A new parcel cannot be created directly in the cancelled stage.");
        var (liftingFromText, liftingFrom) = RequiredUtc(body, "liftingFrom");
        var (liftingToText, liftingTo) = RequiredUtc(body, "liftingTo");
        if (liftingFrom >= liftingTo)
            throw new MarketDataException("crude_parcel_stage", "Lifting window end must be strictly after lifting window start.");
        var quantity = PositiveDecimal(body, "quantity");
        var canonical = Serialize(new
        {
            kind = "create",
            parcelKey = RequiredKey(body, "parcelKey"),
            transportMode = CrudeParcelLedger.FormatTransportMode(mode),
            legalEntityId = RequiredId(body, "legalEntityId"),
            legalEntityRevision = RequiredInt(body, "legalEntityRevision", 1, 999999999),
            deliveryReferenceCatalogId = RequiredId(body, "deliveryReferenceCatalogId"),
            deliveryReferenceRevisionId = RequiredId(body, "deliveryReferenceRevisionId"),
            commodityCode = RequiredCode(body, "commodityCode"),
            gradeCode = RequiredCode(body, "gradeCode"),
            originFacilityCode = RequiredCode(body, "originFacilityCode"),
            originCustodyPointCode = RequiredCode(body, "originCustodyPointCode"),
            destinationFacilityCode = RequiredCode(body, "destinationFacilityCode"),
            destinationCustodyPointCode = RequiredCode(body, "destinationCustodyPointCode"),
            stage = CrudeParcelLedger.FormatStage(stage),
            liftingFrom = liftingFromText,
            liftingTo = liftingToText,
            quantity = quantity.ToString(),
            carrierReference = RequiredKey(body, "carrierReference"),
            discrepancyTolerancePercent = OptionalTolerance(body),
            evidence = RequiredEvidence(body)
        });
        return new("create", canonical, null);
    }

    private static NormalizedCrudeParcelCommand NormalizeStage(JsonElement body)
    {
        RequireKeys(body, "kind", "parcelId", "expectedStateVersion", "expectedStageRevision",
            "stage", "liftingFrom", "liftingTo", "quantity", "carrierReference", "discrepancyTolerancePercent", "evidence");
        var stage = CrudeParcelLedger.ParseStage(body.Text("stage"));
        var (liftingFromText, liftingFrom) = RequiredUtc(body, "liftingFrom");
        var (liftingToText, liftingTo) = RequiredUtc(body, "liftingTo");
        if (liftingFrom >= liftingTo)
            throw new MarketDataException("crude_parcel_stage", "Lifting window end must be strictly after lifting window start.");
        var quantity = PositiveDecimal(body, "quantity");
        var canonical = Serialize(new
        {
            kind = "stage",
            parcelId = RequiredId(body, "parcelId"),
            expectedStateVersion = RequiredInt(body, "expectedStateVersion", 1, 999999999),
            expectedStageRevision = RequiredInt(body, "expectedStageRevision", 1, 10000),
            stage = CrudeParcelLedger.FormatStage(stage),
            liftingFrom = liftingFromText,
            liftingTo = liftingToText,
            quantity = quantity.ToString(),
            carrierReference = RequiredKey(body, "carrierReference"),
            discrepancyTolerancePercent = OptionalTolerance(body),
            evidence = RequiredEvidence(body)
        });
        return new("stage", canonical, null);
    }

    private static NormalizedCrudeParcelCommand NormalizeSplit(JsonElement body)
    {
        RequireKeys(body, "kind", "parcelId", "expectedStateVersion", "childParcelKey", "childTransportMode",
            "childOriginFacilityCode", "childOriginCustodyPointCode", "childDestinationFacilityCode", "childDestinationCustodyPointCode",
            "childLiftingFrom", "childLiftingTo", "quantity", "carrierReference", "discrepancyTolerancePercent", "evidence");
        var mode = CrudeParcelLedger.ParseTransportMode(body.Text("childTransportMode"));
        var (liftingFromText, liftingFrom) = RequiredUtc(body, "childLiftingFrom");
        var (liftingToText, liftingTo) = RequiredUtc(body, "childLiftingTo");
        if (liftingFrom >= liftingTo)
            throw new MarketDataException("crude_parcel_stage", "Child lifting window end must be strictly after start.");
        var quantity = PositiveDecimal(body, "quantity");
        var canonical = Serialize(new
        {
            kind = "split",
            parcelId = RequiredId(body, "parcelId"),
            expectedStateVersion = RequiredInt(body, "expectedStateVersion", 1, 999999999),
            childParcelKey = RequiredKey(body, "childParcelKey"),
            childTransportMode = CrudeParcelLedger.FormatTransportMode(mode),
            childOriginFacilityCode = RequiredCode(body, "childOriginFacilityCode"),
            childOriginCustodyPointCode = RequiredCode(body, "childOriginCustodyPointCode"),
            childDestinationFacilityCode = RequiredCode(body, "childDestinationFacilityCode"),
            childDestinationCustodyPointCode = RequiredCode(body, "childDestinationCustodyPointCode"),
            childLiftingFrom = liftingFromText,
            childLiftingTo = liftingToText,
            quantity = quantity.ToString(),
            carrierReference = RequiredKey(body, "carrierReference"),
            discrepancyTolerancePercent = OptionalTolerance(body),
            evidence = RequiredEvidence(body)
        });
        return new("split", canonical, null);
    }

    private static NormalizedCrudeParcelCommand NormalizeMeasure(JsonElement body)
    {
        if (!body.TryGetProperty("method", out var methodField) || methodField.ValueKind != JsonValueKind.String)
            throw Invalid("Choose an explicit petroleum measurement method.");
        var method = methodField.GetString()!;
        var parcelId = RequiredId(body, "parcelId");
        var expectedStateVersion = RequiredInt(body, "expectedStateVersion", 1, 999999999);
        var role = CrudeParcelLedger.ParseMeasurementRole(body.Text("role"));
        var ticketKey = RequiredKey(body, "ticketKey");
        var expectedPrevious = OptionalId(body, "expectedPreviousMeasurementId");
        var (observedAtText, _) = RequiredUtc(body, "observedAt");
        var obqRob = OptionalDecimal(body, "obqRobVolume");
        var evidence = RequiredEvidence(body);

        if (method == PetroleumMeasurement.DirectMethod)
        {
            RequireKeys(body, "kind", "parcelId", "expectedStateVersion", "role", "ticketKey",
                "expectedPreviousMeasurementId", "observedAt", "method", "netStandardVolume",
                "grossStandardVolume", "bswPercent", "obqRobVolume", "evidence");
            var nsv = RequiredDecimal(body, "netStandardVolume");
            var gsv = OptionalDecimal(body, "grossStandardVolume");
            var bsw = OptionalDecimal(body, "bswPercent");
            var result = PetroleumMeasurement.EvaluateDirect(new(nsv, gsv, bsw, obqRob));
            var canonical = Serialize(new
            {
                kind = "measure",
                parcelId,
                expectedStateVersion,
                role = CrudeParcelLedger.FormatMeasurementRole(role),
                ticketKey,
                expectedPreviousMeasurementId = expectedPrevious,
                observedAt = observedAtText,
                method = PetroleumMeasurement.DirectMethod,
                netStandardVolume = result.NetStandardVolume.ToString(),
                grossStandardVolume = result.GrossStandardVolume?.ToString(),
                bswPercent = result.BswPercent?.ToString(),
                obqRobVolume = result.ObqRobVolume?.ToString(),
                evidence
            });
            return new("measure", canonical, result);
        }

        if (method == PetroleumMeasurement.ApiMpms111Method)
        {
            RequireKeys(body, "kind", "parcelId", "expectedStateVersion", "role", "ticketKey",
                "expectedPreviousMeasurementId", "observedAt", "method", "commodityGroup",
                "grossObservedVolume", "observedTemperature", "temperatureScale", "gaugePressurePsi",
                "densityBasis", "densityInput", "glassHydrometerCorrection", "bswPercent", "meterFactor",
                "vcfDecimalPlaces", "volumeDecimalPlaces", "obqRobVolume", "evidence");
            var group = PetroleumMeasurement.ParseCommodityGroup(body.Text("commodityGroup"));
            var gov = RequiredDecimal(body, "grossObservedVolume");
            var temp = RequiredDecimal(body, "observedTemperature");
            var scale = PetroleumMeasurement.ParseTemperatureScale(body.Text("temperatureScale"));
            var pressure = RequiredDecimal(body, "gaugePressurePsi");
            var densityBasis = PetroleumMeasurement.ParseDensityBasis(body.Text("densityBasis"));
            var densityInput = RequiredDecimal(body, "densityInput");
            var hydrometer = RequiredBool(body, "glassHydrometerCorrection");
            var bsw = RequiredDecimal(body, "bswPercent");
            var mf = RequiredDecimal(body, "meterFactor");
            var vcfDp = RequiredInt(body, "vcfDecimalPlaces", 4, 8);
            var volDp = RequiredInt(body, "volumeDecimalPlaces", 0, 6);
            var result = PetroleumMeasurement.EvaluateApiMpms111(new(
                group, gov, temp, scale, pressure, densityBasis, densityInput, hydrometer, bsw, mf, vcfDp, volDp, obqRob));
            var canonical = Serialize(new
            {
                kind = "measure",
                parcelId,
                expectedStateVersion,
                role = CrudeParcelLedger.FormatMeasurementRole(role),
                ticketKey,
                expectedPreviousMeasurementId = expectedPrevious,
                observedAt = observedAtText,
                method = PetroleumMeasurement.ApiMpms111Method,
                commodityGroup = PetroleumMeasurement.FormatCommodityGroup(group),
                grossObservedVolume = gov.ToString(),
                observedTemperature = temp.ToString(),
                temperatureScale = PetroleumMeasurement.FormatTemperatureScale(scale),
                gaugePressurePsi = pressure.ToString(),
                densityBasis = PetroleumMeasurement.FormatDensityBasis(densityBasis),
                densityInput = densityInput.ToString(),
                glassHydrometerCorrection = hydrometer,
                bswPercent = bsw.ToString(),
                meterFactor = mf.ToString(),
                vcfDecimalPlaces = vcfDp,
                volumeDecimalPlaces = volDp,
                obqRobVolume = obqRob?.ToString(),
                evidence
            });
            return new("measure", canonical, result);
        }

        throw new MarketDataException("petroleum_measurement_input",
            "Choose an explicit petroleum measurement method: direct_certified_nsv_v1 or api_mpms_11_1_2004_ad2_v1.");
    }

    private static NormalizedCrudeParcelCommand NormalizeGoverning(JsonElement body)
    {
        RequireKeys(body, "kind", "parcelId", "expectedStateVersion", "expectedGoverningRevision",
            "supplyBasisKind", "supplyMeasurementId", "dispositionBasisKind", "dispositionMeasurementId", "evidence");
        var supplyKind = CrudeParcelLedger.ParseGoverningBasis(body.Text("supplyBasisKind"));
        var supplyId = OptionalId(body, "supplyMeasurementId");
        var dispKind = CrudeParcelLedger.ParseGoverningBasis(body.Text("dispositionBasisKind"));
        var dispId = OptionalId(body, "dispositionMeasurementId");
        if ((supplyKind == CrudeGoverningBasisKind.PlannedSchedule) != (supplyId is null) ||
            (dispKind == CrudeGoverningBasisKind.PlannedSchedule) != (dispId is null))
            throw new MarketDataException("crude_parcel_governing",
                "Pin an exact measurement ticket identity if and only if measurement_ticket basis is selected.");
        var canonical = Serialize(new
        {
            kind = "governing",
            parcelId = RequiredId(body, "parcelId"),
            expectedStateVersion = RequiredInt(body, "expectedStateVersion", 1, 999999999),
            expectedGoverningRevision = RequiredInt(body, "expectedGoverningRevision", 1, 10000),
            supplyBasisKind = CrudeParcelLedger.FormatGoverningBasis(supplyKind),
            supplyMeasurementId = supplyId,
            dispositionBasisKind = CrudeParcelLedger.FormatGoverningBasis(dispKind),
            dispositionMeasurementId = dispId,
            evidence = RequiredEvidence(body)
        });
        return new("governing", canonical, null);
    }

    private sealed record CanonicalAllocationLine(string Role, string CustodySide, Guid? TradeId, int? TradeRevision, string Quantity, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? NativeEventId);

    private static NormalizedCrudeParcelCommand NormalizeAllocate(JsonElement body)
    {
        RequireKeys(body, "kind", "parcelId", "expectedStateVersion", "expectedAllocationPlanId", "lines", "evidence");
        var rows = body.GetProperty("lines");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() is < 1 or > 256)
            throw new MarketDataException("crude_parcel_allocation", "Supply between 1 and 256 explicit allocation lines.");
        var parsed = rows.EnumerateArray().Select(row =>
        {
            RequireKeys(row, row.TryGetProperty("nativeEventId", out _) ?
                ["role", "custodySide", "tradeId", "tradeRevision", "quantity", "nativeEventId"] :
                ["role", "custodySide", "tradeId", "tradeRevision", "quantity"]);
            var nativeEvent = row.TryGetProperty("nativeEventId", out _) ? OptionalId(row, "nativeEventId") : null;
            var role = CrudeParcelLedger.ParseAllocationRole(row.Text("role"));
            var side = CrudeParcelLedger.ParseCustodySide(row.Text("custodySide"));
            var tradeId = OptionalId(row, "tradeId");
            var tradeRevision = OptionalInt(row, "tradeRevision", 1, 999999999);
            var quantity = PositiveDecimal(row, "quantity");
            if (role == CrudeAllocationRole.OwnedInventory)
            {
                if (tradeId is not null || tradeRevision is not null || nativeEvent is not null)
                    throw new MarketDataException("crude_parcel_allocation", "Owned inventory lines must not reference a trade.");
            }
            else if (tradeId is null || tradeRevision is null)
            {
                throw new MarketDataException("crude_parcel_allocation", "Supply and sale allocation lines require an exact booked trade revision.");
            }
            return new CanonicalAllocationLine(
                CrudeParcelLedger.FormatAllocationRole(role),
                CrudeParcelLedger.FormatCustodySide(side),
                tradeId, tradeRevision, quantity.ToString(), nativeEvent);
        })
        .OrderBy(l => l.Role, StringComparer.Ordinal)
        .ThenBy(l => l.CustodySide, StringComparer.Ordinal)
        .ThenBy(l => l.TradeId?.ToString("D") ?? "", StringComparer.Ordinal)
        .ThenBy(l => l.TradeRevision ?? 0)
        .ToArray();

        if (parsed.Select(l => (l.Role, l.CustodySide, l.TradeId, l.TradeRevision)).Distinct().Count() != parsed.Length)
            throw new MarketDataException("crude_parcel_allocation", "Duplicate allocation target lines are not permitted.");

        var canonical = Serialize(new
        {
            kind = "allocate",
            parcelId = RequiredId(body, "parcelId"),
            expectedStateVersion = RequiredInt(body, "expectedStateVersion", 1, 999999999),
            expectedAllocationPlanId = OptionalId(body, "expectedAllocationPlanId"),
            lines = parsed,
            evidence = RequiredEvidence(body)
        });
        return new("allocate", canonical, null);
    }

    private static NormalizedCrudeParcelCommand NormalizeRelease(JsonElement body)
    {
        RequireKeys(body, "kind", "parcelId", "expectedStateVersion", "expectedAllocationPlanId", "evidence");
        var canonical = Serialize(new
        {
            kind = "release",
            parcelId = RequiredId(body, "parcelId"),
            expectedStateVersion = RequiredInt(body, "expectedStateVersion", 1, 999999999),
            expectedAllocationPlanId = RequiredId(body, "expectedAllocationPlanId"),
            evidence = RequiredEvidence(body)
        });
        return new("release", canonical, null);
    }

    internal static JsonElement SerializeMeasurementComputation(PetroleumMeasurementResult result) => Serialize(new
    {
        density60 = result.Density60KgM3?.ToString(),
        api60 = result.Api60?.ToString(),
        ctl = result.Ctl?.ToString(),
        cpl = result.Cpl?.ToString(),
        vcf = result.Vcf?.ToString(),
        grossStandardVolume = result.GrossStandardVolume?.ToString(),
        netStandardVolume = result.NetStandardVolume.ToString()
    });
}
