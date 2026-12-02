using System.Globalization;

namespace SchedulerService.Api.Infrastructure;

/// <summary>
/// Minimal RRULE reading for range filtering. The server never expands occurrences; the Scheduler does that
/// on the client. Every estimate here errs late: returning a date that is too late only sends an extra series,
/// returning one that is too early would hide events.
/// </summary>
public static class RecurrenceRuleHelper
{
    private static readonly string[] DateTimeFormats = ["yyyyMMdd'T'HHmmss'Z'", "yyyyMMdd'T'HHmmss"];

    /// <summary>Parts that can make periods produce no occurrence; COUNT is not estimated when any is present.</summary>
    private static readonly string[] UnsupportedCountParts = ["BYWEEKNO", "BYYEARDAY"];

    /// <summary>
    /// Latest possible start of the series' last occurrence, from UNTIL and/or COUNT, or null when the series has
    /// no end or its end cannot be estimated safely. Add the event duration and a margin before comparing.
    /// </summary>
    public static DateTime? EstimateLastOccurrenceStart(string? rule, DateTime seriesStartUtc)
    {
        var parts = Parse(rule);
        if (parts.Count == 0)
        {
            return null;
        }

        var start = UtcDateTimeConverter.ToUtc(seriesStartUtc);
        DateTime? untilBound = TryGetUntil(parts, out var until) ? until : null;
        DateTime? countBound = parts.TryGetValue("COUNT", out var countText)
                               && int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                               && count > 0
            ? EstimateCountBound(parts, start, count)
            : null;

        return (untilBound, countBound) switch
        {
            ({ } u, { } c) => u < c ? u : c,
            ({ } u, null) => u,
            (null, { } c) => c,
            _ => null,
        };
    }

    /// <summary>
    /// Reads the UNTIL part of an RRULE as UTC. A date-only UNTIL ("20261231") is treated as the end of that UTC day;
    /// callers add a margin to cover users in time zones behind UTC.
    /// </summary>
    public static bool TryGetUntil(string? rule, out DateTime untilUtc) => TryGetUntil(Parse(rule), out untilUtc);

    /// <summary>Formats a UTC time the way RRULE UNTIL and RecurrenceException values are written.</summary>
    public static string ToRuleDate(DateTime utc)
        => UtcDateTimeConverter.ToUtc(utc).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static Dictionary<string, string> Parse(string? rule)
    {
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rule))
        {
            return parts;
        }

        var text = rule.Trim();
        if (text.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase))
        {
            text = text[6..];
        }

        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length == 2 && pair[0].Length > 0)
            {
                parts[pair[0]] = pair[1];
            }
        }

        return parts;
    }

    private static bool TryGetUntil(Dictionary<string, string> parts, out DateTime untilUtc)
    {
        untilUtc = default;
        if (!parts.TryGetValue("UNTIL", out var value))
        {
            return false;
        }

        if (DateTime.TryParseExact(value, DateTimeFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dateTime))
        {
            untilUtc = DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
            return true;
        }

        if (DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
        {
            untilUtc = DateTime.SpecifyKind(date.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Upper bound for the start of occurrence number <paramref name="count"/>, or null when the rule can skip
    /// whole periods (31st of the month, 5th Monday, Feb 29, BYSETPOS, ...) and no safe bound exists.
    /// </summary>
    private static DateTime? EstimateCountBound(Dictionary<string, string> parts, DateTime start, int count)
    {
        if (UnsupportedCountParts.Any(parts.ContainsKey))
        {
            return null;
        }

        var interval = 1;
        if (parts.TryGetValue("INTERVAL", out var intervalText)
            && (!int.TryParse(intervalText, NumberStyles.None, CultureInfo.InvariantCulture, out interval) || interval < 1))
        {
            return null;
        }

        var byDay = SplitList(parts, "BYDAY");
        var byMonthDay = SplitList(parts, "BYMONTHDAY");
        var hasByMonth = parts.ContainsKey("BYMONTH");
        var bySetPos = SplitList(parts, "BYSETPOS");
        var hasOrdinalByDay = byDay.Any(d => d.Length > 2);
        var weekdays = byDay.Select(d => d[^Math.Min(2, d.Length)..].ToUpperInvariant()).Distinct().Count();
        var freq = parts.GetValueOrDefault("FREQ")?.ToUpperInvariant();

        // Weekday AND month-day together ("Friday the 13th") can skip any number of periods.
        if (byDay.Count > 0 && byMonthDay.Count > 0)
        {
            return null;
        }

        // BYSETPOS is only safe as "n-th listed weekday of the month/year" with n in 1..4 or -1..-4
        // (e.g. Syncfusion's "second Monday": BYDAY=MO;BYSETPOS=2). Each month holds at least 4 of every weekday.
        if (bySetPos.Count > 0 && (freq is not ("MONTHLY" or "YEARLY") || byDay.Count == 0 || hasOrdinalByDay
                                   || bySetPos.Any(p => !IsOrdinalUpTo4(p))))
        {
            return null;
        }

        try
        {
            switch (freq)
            {
                case "DAILY":
                    if (hasByMonth || byMonthDay.Count > 0 || hasOrdinalByDay)
                    {
                        return null;
                    }
                    if (weekdays == 0)
                    {
                        return start.AddDays((double)(count - 1) * interval);
                    }
                    // Every 2nd day on Mondays only can never match, so filtered daily rules are only
                    // estimated for INTERVAL=1: each week then holds exactly one match per listed weekday.
                    return interval == 1
                        ? start.AddDays((CeilDiv(count, weekdays) + 1) * 7.0)
                        : null;

                case "WEEKLY":
                    if (hasByMonth || byMonthDay.Count > 0 || hasOrdinalByDay)
                    {
                        return null;
                    }
                    // Every active week holds each listed weekday once; the first week may hold none because the
                    // series can start after its listed days, hence one extra week.
                    return start.AddDays(((double)CeilDiv(count, Math.Max(1, weekdays)) * interval + 1) * 7);

                case "MONTHLY":
                    if (hasByMonth || byMonthDay.Any(d => !IsDayThatAlwaysExists(d))
                        || byDay.Any(d => !IsMonthlyByDayThatAlwaysExists(d))
                        || (byMonthDay.Count == 0 && byDay.Count == 0 && start.Day > 28))
                    {
                        return null;
                    }
                    // At least one occurrence per active month; the first may fall in the next active month.
                    return start.AddMonths(checked(count * interval + 1));

                case "YEARLY":
                    // Ordinal weekdays in a year ("20MO") and month days past 28 can skip years; so can a series
                    // that repeats its own day in a month that may not have it (Feb 29, or BYMONTH=2 from the 30th).
                    if (byMonthDay.Any(d => !IsDayThatAlwaysExists(d)) || hasOrdinalByDay
                        || (byMonthDay.Count == 0 && byDay.Count == 0
                            && (start is { Month: 2, Day: 29 } || (hasByMonth && start.Day > 28))))
                    {
                        return null;
                    }
                    return start.AddYears(checked(count * interval + 1));

                default:
                    // SECONDLY / MINUTELY / HOURLY or missing FREQ: treated as having no end.
                    return null;
            }
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
        {
            return null; // Past DateTime.MaxValue: no useful bound.
        }
    }

    private static List<string> SplitList(Dictionary<string, string> parts, string key)
        => parts.TryGetValue(key, out var value)
            ? value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
            : [];

    /// <summary>BYMONTHDAY values 1..28 and -1..-28 exist in every month.</summary>
    private static bool IsDayThatAlwaysExists(string value)
        => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var day)
           && day != 0 && Math.Abs(day) <= 28;

    /// <summary>Monthly BYDAY: "MO" (every Monday) and ordinals 1..4 / -1..-4 exist in every month; "5MO" does not.</summary>
    private static bool IsMonthlyByDayThatAlwaysExists(string value)
        => value.Length <= 2 || IsOrdinalUpTo4(value[..^2]);

    private static bool IsOrdinalUpTo4(string value)
        => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var ordinal)
           && ordinal != 0 && Math.Abs(ordinal) <= 4;

    private static int CeilDiv(int value, int divisor) => (value + divisor - 1) / divisor;
}
