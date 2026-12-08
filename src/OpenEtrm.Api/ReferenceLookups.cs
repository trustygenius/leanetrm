using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Temporal;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CommandStatusRequest([property: JsonRequired] Guid RequestId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PpaPaymentInput(
    [property: JsonRequired] string Frequency,
    [property: JsonRequired] string Rule,
    [property: JsonRequired] int? Days,
    [property: JsonRequired] int? DayOfMonth,
    [property: JsonRequired] string? DayBasis,
    [property: JsonRequired] string? ShortMonth,
    [property: JsonRequired] string Adjustment,
    [property: JsonRequired] string? Calendar,
    [property: JsonRequired] string Implementation);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PriceSettlementInput(
    [property: JsonRequired] string Mode,
    [property: JsonRequired] string? Index,
    [property: JsonRequired] string? ProjectionPolicy);

internal static class TradingJson
{
    internal static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
}

internal static class BlotterUnavailableReasons
{
    internal const string NeedsRebooking = "needs_rebooking";

    internal static bool RequiresRebooking(string? code) =>
        code is "side_schedule_missing" or "side_schedule_unsupported";
}

// Shared reference, clock, interval-block and payment-rule lookups used across Core, Gas and Power.
internal static class ReferenceLookups
{
    private static readonly Regex ExplicitOffsetPattern = new(
        @"(?:Z|[+-](?:[01][0-9]|2[0-3]):[0-5][0-9])$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static DateTimeOffset ParseExplicitUtcInstant(string raw, string code)
    {
        var trimmed = raw.Trim();
        if (!ExplicitOffsetPattern.IsMatch(trimmed) ||
            !DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            throw new MarketDataException(code, $"Timestamp '{raw}' must include an explicit UTC offset or Z suffix.");
        return parsed.ToUniversalTime();
    }

    internal static QuantitySpecification Quantity(PreviewData data, string code)
    {
        var q = One(data.References["quantity_specifications"], code);
        var r = data.ReferenceRevision;
        return new(
            new(r, code),
            new(r, q.Text("commodity_code")),
            new(r, q.Text("basis_code")),
            new(r, q.Text("unit_code")),
            new(r, q.Text("dimension_code")));
    }

    internal static PowerClock Clock(PreviewData data, string code) =>
        PublishedClocks.Resolve(data, code);

    internal static string GasClockRules(PreviewData data, string code)
    {
        var rule = ReferenceClockJson.Read(One(data.References["clock_rules"], code));
        return rule.Kind switch
        {
            "fixed_offset" => PowerClock.FromRule(rule, TimeZoneDatabase.Installed()).Rules,
            "iana" => PublishedClocks.Resolve(data, code).Rules,
            _ => throw new MarketDataException(
                "gas_day_clock",
                "Select a fixed-offset or published captured IANA gas-day clock.")
        };
    }

    internal static BlockMembership Membership(string block) => block switch
    {
        "all" => BlockMembership.All,
        "peak" => BlockMembership.Peak,
        "off" => BlockMembership.OffPeak,
        _ => throw new MarketDataException("tou_grid", "Choose all hours, on-peak or off-peak.")
    };

    internal static DateOnly[] Holidays(PreviewData data, JsonElement calendar, DateOnly from, DateOnly to)
    {
        var code = calendar.Text("code");
        if (!data.CalendarDaysRead)
            throw new InvalidOperationException("Holidays need a read that includes calendar days.");
        if (DateWorkspace.Date(calendar.Text("coverage_from")) > from || DateWorkspace.Date(calendar.Text("coverage_to")) < to)
            throw new MarketDataException("power_calendar", $"Calendar {code} does not cover the whole delivery period.");
        return data.References["calendar_days"]
            .Where(d => d.Text("calendar_code") == code && d.Text("is_business_day") == "false")
            .Select(d => DateWorkspace.Date(d.Text("business_date")))
            .Where(d => d >= from && d < to)
            .Order()
            .ToArray();
    }

    internal static PaymentRule OperatingPayment(PpaPaymentInput input)
    {
        if (input.Frequency != "monthly" || input.Rule != "days_after_period_end" ||
            input.Days is not >= 0 or > 366 || input.DayOfMonth is not null ||
            input.DayBasis != "calendar_days" || input.ShortMonth is not null ||
            input.Adjustment != "unadjusted" || input.Calendar is not null ||
            input.Implementation != PaymentRule.Implementation)
            throw new MarketDataException(
                "structured_power_payment",
                "Select the supported explicit monthly calendar-day payment rule without holiday adjustment or an external calendar.");
        return new(
            PaymentFrequency.Monthly,
            PaymentDateRule.DaysAfterPeriodEnd,
            input.Days,
            null,
            PaymentDayBasis.CalendarDays,
            null,
            DateRoll.Unadjusted,
            null,
            input.Implementation);
    }

    private static JsonElement One(IEnumerable<JsonElement> rows, string code) =>
        rows.SingleOrDefault(r => r.Text("code") == code) is var row && row.ValueKind != JsonValueKind.Undefined
            ? row
            : throw new MarketDataException("ppa_definition", "Select a visible exact definition code.");
}
