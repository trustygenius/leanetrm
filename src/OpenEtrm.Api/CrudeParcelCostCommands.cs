using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;

namespace OpenEtrm.Api;

public sealed record NormalizedCrudeParcelCostCommand(
    string Kind,
    JsonElement Command);

// Closed-schema validation and canonicalization for F2 shared accounting-book coverage,
// four-eyes cost-policy publication and parcel cost-scope enrollment commands.
public static class CrudeParcelCostCommands
{
    private static readonly Regex CodePattern = new(@"^[a-z][a-z0-9_.-]{0,63}\z", RegexOptions.CultureInvariant);
    private static readonly Regex DigestPattern = new(@"^[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static MarketDataException Invalid(string message = "Supply complete explicit accounting-book, cost-policy or parcel enrollment fields and evidence.") =>
        new("crude_parcel_cost_input", message);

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

    private static int RequiredInt(JsonElement value, string key, int min, int max)
    {
        var field = value.GetProperty(key);
        if (field.ValueKind != JsonValueKind.Number || !field.TryGetInt32(out var n) || n < min || n > max ||
            field.GetRawText() != n.ToString(CultureInfo.InvariantCulture))
            throw Invalid($"Supply an integer in [{min}, {max}] for {key}.");
        return n;
    }

    private static string RequiredCode(JsonElement value, string key)
    {
        var field = value.GetProperty(key);
        if (field.ValueKind != JsonValueKind.String) throw Invalid($"Supply an explicit reference code for {key}.");
        var text = field.GetString()!;
        if (!CodePattern.IsMatch(text)) throw Invalid($"Invalid reference code syntax for {key}.");
        return text;
    }

    private static string RequiredText(JsonElement value, string key, int maxLength)
    {
        var field = value.GetProperty(key);
        if (field.ValueKind != JsonValueKind.String) throw Invalid($"Supply explicit text for {key}.");
        var text = GasOperationText.Evidence(field.GetString()!, "crude_parcel_cost_input");
        if (text.Length > maxLength) throw Invalid($"{key} cannot exceed {maxLength} characters.");
        return text;
    }

    private static string[] RequiredTradingBooks(JsonElement value)
    {
        var field = value.GetProperty("tradingBookIds");
        if (field.ValueKind != JsonValueKind.Array || field.GetArrayLength() is < 1 or > 64)
            throw Invalid("Select between 1 and 64 distinct trading books.");
        var set = new HashSet<Guid>();
        var list = new List<Guid>(field.GetArrayLength());
        foreach (var item in field.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !Guid.TryParseExact(item.GetString(), "D", out var id) ||
                id == Guid.Empty || !set.Add(id))
                throw Invalid("Trading book identities must be distinct non-empty UUIDs.");
            list.Add(id);
        }
        list.Sort();
        return list.Select(id => id.ToString("D")).ToArray();
    }

    public static string PolicyDigest(
        string policyCode, int version, Guid accountingBookId, int coverageRevision,
        Guid referenceCatalogId, Guid referenceRevisionId,
        string currencyCode, string quantityCode, string roundingPolicy, int decimalPlaces,
        int maxLifetimeClaims, int maxAcceptedFreightRevisions)
    {
        var canonical = string.Join('|',
            policyCode,
            version.ToString(CultureInfo.InvariantCulture),
            accountingBookId.ToString("D").ToLowerInvariant(),
            coverageRevision.ToString(CultureInfo.InvariantCulture),
            referenceCatalogId.ToString("D").ToLowerInvariant(),
            referenceRevisionId.ToString("D").ToLowerInvariant(),
            currencyCode,
            quantityCode,
            roundingPolicy,
            decimalPlaces.ToString(CultureInfo.InvariantCulture),
            maxLifetimeClaims.ToString(CultureInfo.InvariantCulture),
            maxAcceptedFreightRevisions.ToString(CultureInfo.InvariantCulture));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public static NormalizedCrudeParcelCostCommand Normalize(JsonElement command)
    {
        if (command.ValueKind != JsonValueKind.Object || !command.TryGetProperty("kind", out var kindProp) ||
            kindProp.ValueKind != JsonValueKind.String)
            throw Invalid("Choose an explicit crude parcel cost command kind.");
        var kind = kindProp.GetString()!;
        return kind switch
        {
            "create_accounting_book" => NormalizeCreateAccountingBook(command),
            "revise_book_coverage" => NormalizeReviseBookCoverage(command),
            "propose_cost_policy" => NormalizeProposeCostPolicy(command),
            "approve_cost_policy" => NormalizeApproveCostPolicy(command),
            "enroll_parcel_cost" => NormalizeEnrollParcelCost(command),
            _ => throw Invalid("Choose a supported crude parcel cost command kind.")
        };
    }

    private static NormalizedCrudeParcelCostCommand NormalizeCreateAccountingBook(JsonElement command)
    {
        RequireKeys(command,
            "kind", "code", "name", "legalEntityId", "legalEntityRevision",
            "referenceCatalogId", "referenceRevisionId", "currencyCode", "tradingBookIds", "evidence");
        var canonical = JsonSerializer.SerializeToElement(new
        {
            kind = "create_accounting_book",
            code = RequiredCode(command, "code"),
            name = RequiredText(command, "name", 120),
            legalEntityId = RequiredId(command, "legalEntityId").ToString("D"),
            legalEntityRevision = RequiredInt(command, "legalEntityRevision", 1, 1000000),
            referenceCatalogId = RequiredId(command, "referenceCatalogId").ToString("D"),
            referenceRevisionId = RequiredId(command, "referenceRevisionId").ToString("D"),
            currencyCode = RequiredCode(command, "currencyCode"),
            tradingBookIds = RequiredTradingBooks(command),
            evidence = RequiredText(command, "evidence", 500)
        }, Json);
        return new("create_accounting_book", canonical);
    }

    private static NormalizedCrudeParcelCostCommand NormalizeReviseBookCoverage(JsonElement command)
    {
        RequireKeys(command,
            "kind", "accountingBookId", "expectedCoverageRevision", "tradingBookIds", "evidence");
        var canonical = JsonSerializer.SerializeToElement(new
        {
            kind = "revise_book_coverage",
            accountingBookId = RequiredId(command, "accountingBookId").ToString("D"),
            expectedCoverageRevision = RequiredInt(command, "expectedCoverageRevision", 1, 1000000),
            tradingBookIds = RequiredTradingBooks(command),
            evidence = RequiredText(command, "evidence", 500)
        }, Json);
        return new("revise_book_coverage", canonical);
    }

    private static NormalizedCrudeParcelCostCommand NormalizeProposeCostPolicy(JsonElement command)
    {
        RequireKeys(command,
            "kind", "policyCode", "version", "accountingBookId", "expectedCoverageRevision",
            "referenceCatalogId", "referenceRevisionId", "currencyCode", "quantityCode",
            "roundingPolicy", "decimalPlaces", "maxLifetimeClaims", "maxAcceptedFreightRevisions", "evidence");
        var policyCode = RequiredCode(command, "policyCode");
        var version = RequiredInt(command, "version", 1, 1000000);
        var accountingBookId = RequiredId(command, "accountingBookId");
        var expectedCoverageRevision = RequiredInt(command, "expectedCoverageRevision", 1, 1000000);
        var referenceCatalogId = RequiredId(command, "referenceCatalogId");
        var referenceRevisionId = RequiredId(command, "referenceRevisionId");
        var currencyCode = RequiredCode(command, "currencyCode");
        var quantityCode = RequiredCode(command, "quantityCode");
        var roundingField = command.GetProperty("roundingPolicy");
        if (roundingField.ValueKind != JsonValueKind.String ||
            roundingField.GetString() != CrudeReceiptCash.RoundingImplementation)
            throw Invalid("Select the explicit currency_minor_units_to_even_v1 rounding policy.");
        var decimalPlaces = RequiredInt(command, "decimalPlaces", 0, 12);
        var maxClaims = RequiredInt(command, "maxLifetimeClaims", 1, 1000);
        var maxRevs = RequiredInt(command, "maxAcceptedFreightRevisions", 1, 100000);
        var digest = PolicyDigest(
            policyCode, version, accountingBookId, expectedCoverageRevision,
            referenceCatalogId, referenceRevisionId,
            currencyCode, quantityCode, CrudeReceiptCash.RoundingImplementation, decimalPlaces,
            maxClaims, maxRevs);
        var canonical = JsonSerializer.SerializeToElement(new
        {
            kind = "propose_cost_policy",
            policyCode,
            version,
            accountingBookId = accountingBookId.ToString("D"),
            expectedCoverageRevision,
            referenceCatalogId = referenceCatalogId.ToString("D"),
            referenceRevisionId = referenceRevisionId.ToString("D"),
            currencyCode,
            quantityCode,
            roundingPolicy = CrudeReceiptCash.RoundingImplementation,
            decimalPlaces,
            maxLifetimeClaims = maxClaims,
            maxAcceptedFreightRevisions = maxRevs,
            requestDigest = digest,
            evidence = RequiredText(command, "evidence", 500)
        }, Json);
        return new("propose_cost_policy", canonical);
    }

    private static NormalizedCrudeParcelCostCommand NormalizeApproveCostPolicy(JsonElement command)
    {
        RequireKeys(command,
            "kind", "policyProposalId", "action", "expectedApprovalRevision", "expectedDigest", "evidence");
        var actionField = command.GetProperty("action");
        if (actionField.ValueKind != JsonValueKind.String ||
            actionField.GetString() is not ("publish" or "withdraw"))
            throw Invalid("Select an explicit publish or withdraw policy approval action.");
        var digestField = command.GetProperty("expectedDigest");
        if (digestField.ValueKind != JsonValueKind.String || !DigestPattern.IsMatch(digestField.GetString()!))
            throw Invalid("Supply the exact 64-character lowercase SHA-256 requestDigest.");
        var canonical = JsonSerializer.SerializeToElement(new
        {
            kind = "approve_cost_policy",
            policyProposalId = RequiredId(command, "policyProposalId").ToString("D"),
            action = actionField.GetString()!,
            expectedApprovalRevision = RequiredInt(command, "expectedApprovalRevision", 0, 1000000),
            expectedDigest = digestField.GetString()!,
            evidence = RequiredText(command, "evidence", 500)
        }, Json);
        return new("approve_cost_policy", canonical);
    }

    private static NormalizedCrudeParcelCostCommand NormalizeEnrollParcelCost(JsonElement command)
    {
        RequireKeys(command,
            "kind", "parcelId", "expectedParcelStateVersion", "accountingBookId",
            "expectedCoverageRevision", "policyProposalId", "expectedPolicyApprovalRevision", "evidence");
        var canonical = JsonSerializer.SerializeToElement(new
        {
            kind = "enroll_parcel_cost",
            parcelId = RequiredId(command, "parcelId").ToString("D"),
            expectedParcelStateVersion = RequiredInt(command, "expectedParcelStateVersion", 0, 10000000),
            accountingBookId = RequiredId(command, "accountingBookId").ToString("D"),
            expectedCoverageRevision = RequiredInt(command, "expectedCoverageRevision", 1, 1000000),
            policyProposalId = RequiredId(command, "policyProposalId").ToString("D"),
            expectedPolicyApprovalRevision = RequiredInt(command, "expectedPolicyApprovalRevision", 1, 1000000),
            evidence = RequiredText(command, "evidence", 500)
        }, Json);
        return new("enroll_parcel_cost", canonical);
    }
}
