using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using OpenEtrm.Api;

internal static class ProgrammaticApiChecks
{
    public static void Run()
    {
        CheckTokenFormatAndDigest();
        CheckBearerHeaderParsing();
        CheckPlainTextValidation();
        CheckScopeAllowlist();
        CheckContextInputValidation();
        CheckBearerFailureLimiter();
        CheckOpenApiSchemaContract();
        Console.WriteLine("PASS programmatic API unit checks (token format, bearer parsing, plain text, scopes, context validation, rate limiter, OpenAPI schema)");
    }

    private static void CheckTokenFormatAndDigest()
    {
        var first = ProgrammaticAccess.NewToken();
        var second = ProgrammaticAccess.NewToken();
        Require(first != second, "Generated tokens must be distinct.");
        Require(first.StartsWith("oet_", StringComparison.Ordinal) && first.Length == 68, "Token must be oet_ plus 64 hex characters.");
        Require(ProgrammaticAccess.TokenPrefix(first) == first[..12], "Prefix must be oet_ plus 8 hex characters.");

        var expectedDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(first)));
        Require(ProgrammaticAccess.TokenDigest(first) == expectedDigest, "Token digest must match independent SHA-256 of ASCII token.");

        foreach (var bad in new[]
        {
            "",
            "oet_",
            "oet_" + new string('a', 63),
            "oet_" + new string('a', 65),
            "oet_" + new string('A', 64),
            "oet_" + new string('g', 64),
            "tok_" + new string('a', 64),
            " " + first,
            first + " ",
            new string('a', 64)
        })
        {
            Reject<ArgumentException>(() => ProgrammaticAccess.TokenDigest(bad), $"bad digest input '{bad}'");
            Reject<ArgumentException>(() => ProgrammaticAccess.TokenPrefix(bad), $"bad prefix input '{bad}'");
        }
    }

    private static void CheckBearerHeaderParsing()
    {
        var token = ProgrammaticAccess.NewToken();

        var missing = new HeaderDictionary();
        Require(!ProgrammaticAccess.TryParseBearer(missing, out var parsed, out var code) && parsed is null && code == "api_token_required",
            "Missing Authorization header must report api_token_required.");

        var valid = new HeaderDictionary { ["Authorization"] = "Bearer " + token };
        Require(ProgrammaticAccess.TryParseBearer(valid, out parsed, out code) && parsed == token && code is null,
            "Valid Bearer token must parse.");

        var lower = new HeaderDictionary { ["Authorization"] = "bearer " + token };
        Require(ProgrammaticAccess.TryParseBearer(lower, out parsed, out code) && parsed == token && code is null,
            "Bearer scheme matching must be case-insensitive per RFC 6750.");

        foreach (var headerValue in new[]
        {
            "",
            "Basic dXNlcjpwYXNz",
            "Bearer",
            "Bearer  " + token,
            "Bearer " + token + " extra",
            "Bearer invalid",
            token
        })
        {
            var bad = new HeaderDictionary { ["Authorization"] = headerValue };
            Require(!ProgrammaticAccess.TryParseBearer(bad, out parsed, out code) && parsed is null && code == "api_token_invalid",
                $"Malformed Authorization header '{headerValue}' must report api_token_invalid.");
        }

        var duplicate = new HeaderDictionary { ["Authorization"] = new Microsoft.Extensions.Primitives.StringValues(["Bearer " + token, "Bearer " + token]) };
        Require(!ProgrammaticAccess.TryParseBearer(duplicate, out parsed, out code) && parsed is null && code == "api_token_invalid",
            "Duplicate Authorization headers must be rejected.");
    }

    private static void CheckPlainTextValidation()
    {
        Require(ProgrammaticAccess.IsPlainText("Nightly Risk Pipeline", 80), "Normal plain-text label must pass.");
        Require(ProgrammaticAccess.IsPlainText("  Trimmed Label  ", 13), "Trimmed length at exact limit must pass.");
        Require(!ProgrammaticAccess.IsPlainText(null, 80), "Null must fail.");
        Require(!ProgrammaticAccess.IsPlainText("", 80), "Empty string must fail.");
        Require(!ProgrammaticAccess.IsPlainText("   ", 80), "Whitespace-only string must fail.");
        Require(!ProgrammaticAccess.IsPlainText(new string('x', 81), 80), "Over-length label must fail.");
        Require(!ProgrammaticAccess.IsPlainText("Bad\0Name", 80), "NUL byte must fail.");
        Require(!ProgrammaticAccess.IsPlainText("Bad\nName", 80), "Newline must fail.");
        Require(!ProgrammaticAccess.IsPlainText("Bad\rName", 80), "Carriage return must fail.");
        Require(!ProgrammaticAccess.IsPlainText("Bad\tName", 80), "Tab control char must fail.");
        Require(!ProgrammaticAccess.IsPlainText("Bad\u007fName", 80), "DEL control char must fail.");
    }

    private static void CheckScopeAllowlist()
    {
        Require(ProgrammaticAccess.AllowedScopes.SequenceEqual(["ReadMarketData", "ReadTrades", "RunScenario"]),
            "v1 allowed scopes must be restricted to the exact three consumed scopes.");

        var canonical = ProgrammaticAccess.ValidateScopes(["RunScenario", "ReadMarketData", "ReadTrades"]);
        Require(canonical.SequenceEqual(["ReadMarketData", "ReadTrades", "RunScenario"]), "Valid scopes must normalize in sorted order.");

        foreach (var invalid in new ImmutableArray<string>[]
        {
            default,
            [],
            ["ReadMarketData", "ReadMarketData"],
            ["ReadJobs"],
            ["ReadTradeParties"],
            ["RunDealRisk"],
            ["RunValuation"],
            ["ReadGasOwnedHoldings"],
            ["ReadGasOperations"],
            ["BookTrade"],
            ["AmendTrade"],
            ["ManageAccess"],
            ["ManageIdentities"],
            ["ImportObservations"],
            ["WriteMarketDefinitions"],
            ["SealMarketDefinitions"],
            ["ReadMarketData", "ManageAccess"],
            [""],
            ["UnknownScope"]
        })
        {
            Reject<OpenEtrm.MarketData.MarketDataException>(() => ProgrammaticAccess.ValidateScopes(invalid), "disallowed scope list");
        }
    }

    private static void CheckContextInputValidation()
    {
        var current = new ApiContextInput("current");
        current.Validate();
        Require(current.IsCurrent, "current mode must be recognized.");

        var historical = new ApiContextInput("at", EffectiveOn: "2026-01-15", KnownAt: "2026-01-15T23:00:00.000000Z");
        historical.Validate();
        Require(!historical.IsCurrent, "at mode must not be current.");

        var eod = new ApiContextInput("end_of_day", EffectiveOn: "2026-01-15", TimeZone: "America/New_York");
        eod.Validate();

        foreach (var bad in new[]
        {
            new ApiContextInput(""),
            new ApiContextInput("latest"),
            new ApiContextInput("current", EffectiveOn: "2026-01-15"),
            new ApiContextInput("current", KnownAt: "2026-01-15T23:00:00Z"),
            new ApiContextInput("current", TimeZone: "UTC"),
            new ApiContextInput("current", KnownThrough: 1),
            new ApiContextInput("current", RestoreKey: new string('a', 64)),
            new ApiContextInput("at", EffectiveOn: "2026-01-15"),
            new ApiContextInput("at", KnownAt: "2026-01-15T23:00:00Z"),
            new ApiContextInput("at", EffectiveOn: "2026-01-15", KnownAt: "2026-01-15T23:00:00+02:00"),
            new ApiContextInput("at", EffectiveOn: "2026-01-15", KnownAt: "2026-01-15T23:00:00.1234567Z"),
            new ApiContextInput("at", EffectiveOn: "2026-01-15", KnownAt: "2026-01-15T23:00:00Z", TimeZone: "UTC"),
            new ApiContextInput("end_of_day", EffectiveOn: "2026-01-15"),
            new ApiContextInput("end_of_day", EffectiveOn: "2026-01-15", TimeZone: "America/New_York", KnownAt: "2026-01-15T23:00:00Z"),
            new ApiContextInput("at", EffectiveOn: "2026-01-15", KnownAt: "2026-01-15T23:00:00Z", KnownThrough: -1),
            new ApiContextInput("at", EffectiveOn: "2026-01-15", KnownAt: "2026-01-15T23:00:00Z", RestoreKey: "not-hex")
        })
        {
            Reject<Exception>(() => bad.Validate(), $"invalid context {bad}");
        }
    }

    private static void CheckBearerFailureLimiter()
    {
        // IPv6 /64 prefix normalization prevents per-host rotation bypass.
        var v6a = BearerFailureLimiter.NormalizeClientKey(IPAddress.Parse("2001:db8:abcd:0012::1"));
        var v6b = BearerFailureLimiter.NormalizeClientKey(IPAddress.Parse("2001:db8:abcd:0012:ffff:ffff:ffff:fffe"));
        var v6c = BearerFailureLimiter.NormalizeClientKey(IPAddress.Parse("2001:db8:abcd:0013::1"));
        Require(v6a == v6b, "IPv6 addresses in the same /64 must share one rate-limit key.");
        Require(v6a != v6c, "IPv6 addresses in different /64 prefixes must have distinct keys.");
        Require(BearerFailureLimiter.NormalizeClientKey(IPAddress.Parse("::ffff:192.0.2.10")) == "192.0.2.10",
            "IPv4-mapped IPv6 addresses must normalize to IPv4.");
        Require(BearerFailureLimiter.NormalizeClientKey(null) == "unknown", "Null IP must normalize to unknown.");

        // Sliding window prevents 2x boundary bursts across minute rollover.
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 55, TimeSpan.Zero);
        var limiter = new BearerFailureLimiter(4, () => now);
        for (var i = 0; i < 4; i++)
        {
            Require(!limiter.IsBlocked("192.0.2.1"), $"Attempt {i} should not be blocked yet.");
            limiter.RecordFailure("192.0.2.1");
        }
        Require(limiter.IsBlocked("192.0.2.1"), "Client must be blocked once limit is reached.");
        // Advance 5 seconds to exact minute rollover (12:01:00): previous weight is 1.0 -> still blocked!
        now = now.AddSeconds(5);
        Require(limiter.IsBlocked("192.0.2.1"), "Sliding window must remain blocked at minute rollover.");
        // Advance 5 more seconds (12:01:05): weight is 55/60 (3.67); a single failure immediately re-blocks (no 2x burst).
        now = now.AddSeconds(5);
        limiter.RecordFailure("192.0.2.1");
        Require(limiter.IsBlocked("192.0.2.1"), "Sliding window must re-block after 1 failure past boundary rather than allowing a full burst.");
        // Advance past full two-minute rollover: fully decayed.
        now = now.AddSeconds(120);
        Require(!limiter.IsBlocked("192.0.2.1"), "Client must unblock after full sliding window elapses.");

        // Overflow bucket fails closed when >4096 distinct keys attack concurrently, and global ceiling triggers.
        var overflowTime = new DateTimeOffset(2026, 6, 1, 13, 0, 0, TimeSpan.Zero);
        var overflowLimiter = new BearerFailureLimiter(2, () => overflowTime);
        for (var i = 0; i < 128; i++)
            overflowLimiter.RecordFailure($"203.0.113.{i}");
        Require(overflowLimiter.IsBlocked("198.51.100.99"), "Global failure ceiling (limit * 64) must fail closed for all clients.");

        // Verify distinct overflow key behavior before global ceiling: use higher limit so global ceiling isn't hit first.
        var tableTime = new DateTimeOffset(2026, 6, 1, 14, 0, 0, TimeSpan.Zero);
        var tableLimiter = new BearerFailureLimiter(100, () => tableTime);
        for (var i = 0; i < 4096; i++)
            tableLimiter.RecordFailure($"k{i}");
        Require(!tableLimiter.IsBlocked("unseen-client"), "Overflow bucket should start open before overflow failures accumulate.");
        for (var i = 0; i < 100; i++)
            tableLimiter.RecordFailure($"overflow-{i}");
        Require(tableLimiter.IsBlocked("brand-new-client"), "Saturated key table must fail closed via shared overflow bucket.");
    }

    private static void CheckOpenApiSchemaContract()
    {
        var doc = ProgrammaticSchema.Build();
        Require(doc["openapi"]?.GetValue<string>() == "3.1.0", "Schema must declare OpenAPI 3.1.0.");
        var bearer = doc["components"]?["securitySchemes"]?["bearerAuth"]?.AsObject();
        Require(bearer?["type"]?.GetValue<string>() == "http" && bearer?["scheme"]?.GetValue<string>() == "bearer",
            "Schema must declare HTTP bearer authentication.");

        var advertisedScopes = doc["x-contracts"]?["allowedScopes"]?.AsArray().Select(n => n!.GetValue<string>()).ToArray() ?? [];
        Require(advertisedScopes.SequenceEqual(["ReadMarketData", "ReadTrades", "RunScenario"]),
            "Schema x-contracts.allowedScopes must match exact 3 v1 scopes.");

        var pinnedContext = doc["components"]?["schemas"]?["ApiPinnedContextInput"]?.AsObject();
        Require(pinnedContext is not null, "Schema must define ApiPinnedContextInput.");
        var pinnedModes = pinnedContext!["properties"]?["mode"]?["enum"]?.AsArray().Select(n => n!.GetValue<string>()).ToArray() ?? [];
        Require(pinnedModes.SequenceEqual(["at"]), "ApiPinnedContextInput mode must allow only 'at'.");

        var paths = doc["paths"]?.AsObject() ?? throw new InvalidOperationException("Missing paths.");
        string[] expectedPaths =
        [
            "/api/v1/whoami",
            "/api/v1/schema",
            "/api/v1/contexts/resolve",
            "/api/v1/closes",
            "/api/v1/closes/history",
            "/api/v1/market/navigation",
            "/api/v1/curves/evaluate",
            "/api/v1/curves/shapes",
            "/api/v1/curves/history",
            "/api/v1/trading/directory",
            "/api/v1/trading/positions",
            "/api/v1/trading/blotter",
            "/api/v1/trading/swaps/read",
            "/api/v1/trading/futures/read",
            "/api/v1/risk/catalog",
            "/api/v1/risk/calculate",
            "/api/v1/risk/jobs",
            "/api/v1/risk/jobs/{id}",
            "/api/v1/risk/jobs/{id}/result/{digest}/{index}",
            "/api/v1/risk/jobs/{id}/cancel"
        ];
        foreach (var path in expectedPaths)
            Require(paths.ContainsKey(path), $"OpenAPI schema missing path '{path}'.");

        var listJobsSchemaType = paths["/api/v1/risk/jobs"]?["get"]?["responses"]?["200"]?["content"]?["application/json"]?["schema"]?["type"]?.GetValue<string>();
        Require(listJobsSchemaType == "array", "GET /api/v1/risk/jobs 200 schema must be 'array'.");

        var submitJobContextRef = paths["/api/v1/risk/jobs"]?["post"]?["requestBody"]?["content"]?["application/json"]?["schema"]?["properties"]?["context"]?["$ref"]?.GetValue<string>();
        Require(submitJobContextRef == "#/components/schemas/ApiPinnedContextInput",
            "POST /api/v1/risk/jobs must require ApiPinnedContextInput.");
        Require(paths["/api/v1/risk/jobs"]?["post"]?["responses"]?["503"] is not null,
            "POST /api/v1/risk/jobs must document 503 unknown admission outcome.");

        var allowed = ProgrammaticAccess.AllowedScopes.ToHashSet(StringComparer.Ordinal);
        foreach (var (path, itemNode) in paths)
        {
            foreach (var (method, opNode) in itemNode!.AsObject())
            {
                var op = opNode!.AsObject();
                Require(op["operationId"]?.GetValue<string>() is { Length: > 0 }, $"{method} {path} must have operationId.");
                var perms = op["x-required-permissions"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
                foreach (var perm in perms)
                    Require(allowed.Contains(perm), $"{method} {path} declares disallowed v1 permission '{perm}'.");
                var responses = op["responses"]?.AsObject() ?? throw new InvalidOperationException($"Missing responses for {method} {path}.");
                foreach (var code in new[] { "200", "400", "401", "403", "409", "422", "429" })
                    Require(responses.ContainsKey(code), $"{method} {path} must document HTTP {code}.");
                if (op["requestBody"] is JsonObject requestBody)
                {
                    var schema = requestBody["content"]?["application/json"]?["schema"]?.AsObject();
                    Require(schema is not null, $"{method} {path} must include JSON request schema.");
                    Require(schema!["additionalProperties"]?.GetValue<bool>() == false,
                        $"{method} {path} request schema must disallow unmapped properties.");
                }
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject<TException>(Action action, string label) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name} for {label}.");
    }
}
