using System.Text.Json;
using System.Text.Json.Serialization;
using SchedulerService.Api.Infrastructure;

namespace SchedulerService.Api.Contracts;

/// <summary>
/// Body that DataManager + UrlAdaptor POSTs to the read url. The Scheduler sends the active view range as
/// StartDate / EndDate, both at the top level and inside "params"; anything added with Query.addParams is in "params".
/// </summary>
public sealed class LoadRequest
{
    public DateTime? StartDate { get; set; }

    public DateTime? EndDate { get; set; }

    public Dictionary<string, JsonElement>? Params { get; set; }

    /// <summary>When true the response is { result, count } instead of a plain array.</summary>
    public bool RequiresCounts { get; set; }

    /// <summary>
    /// Every other top-level key. With enableLazyLoading the Scheduler sends ResourceId, ResourceStartIndex and
    /// ResourceEndIndex here (all as strings), not inside "params".
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }

    /// <summary>
    /// The range to load, as [start, end) = [StartDate - 1 day, EndDate + 1 day).
    /// The Pure React Scheduler sends the first and last visible days carrying the current time of day in the user's
    /// time zone (a week from Sunday 29 Nov opened at 16:47 IST arrives as StartDate 2026-11-29T11:17:00Z), and Day view
    /// sends StartDate == EndDate. The server does not know the user's time zone, so it widens by a day on each side:
    /// that always covers the visible days for any time zone and time of day. The extra events are ignored by the
    /// Scheduler. A client that sends local midnights gets one extra day before the view.
    /// </summary>
    public (DateTime Start, DateTime End) ResolveRange()
    {
        var start = ResolveStartDate() ?? throw new SchedulerValidationException("StartDate is required.");
        var end = ResolveEndDate() ?? throw new SchedulerValidationException("EndDate is required.");
        if (end < start)
        {
            throw new SchedulerValidationException("EndDate must not be before StartDate.");
        }

        var widenedStart = start < DateTime.MinValue.AddDays(1) ? DateTime.MinValue : start.AddDays(-1);
        var exclusiveEnd = end > DateTime.MaxValue.AddDays(-1) ? DateTime.MaxValue : end.AddDays(1);
        return (DateTime.SpecifyKind(widenedStart, DateTimeKind.Utc), DateTime.SpecifyKind(exclusiveEnd, DateTimeKind.Utc));
    }

    /// <summary>The range start: the top-level value, falling back to params.StartDate.</summary>
    public DateTime? ResolveStartDate() => StartDate ?? ReadDateParam("StartDate");

    /// <summary>The range end: the top-level value, falling back to params.EndDate.</summary>
    public DateTime? ResolveEndDate() => EndDate ?? ReadDateParam("EndDate");

    /// <summary>
    /// Optional resource filter. Read from "ResourceId" (what the Scheduler sends with enableLazyLoading: the Ids of
    /// the rendered resources of the last grouped level, e.g. "101,102,103") or "ResourceIds", at the top level or
    /// inside "params". Accepts "1,2", a number, or an array of numbers / numeric strings. Empty means no filter.
    /// </summary>
    public IReadOnlyCollection<int>? ResolveResourceIds()
    {
        if (!TryGetValue("ResourceId", out var element) && !TryGetValue("ResourceIds", out element))
        {
            return null;
        }

        var ids = new List<int>();
        switch (element.ValueKind)
        {
            case JsonValueKind.Number when element.TryGetInt32(out var single):
                ids.Add(single);
                break;
            case JsonValueKind.String:
                foreach (var part in (element.GetString() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    ids.Add(ParseResourceId(part));
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var id))
                    {
                        ids.Add(id);
                    }
                    else if (item.ValueKind == JsonValueKind.String)
                    {
                        ids.Add(ParseResourceId(item.GetString()?.Trim() ?? string.Empty));
                    }
                    else
                    {
                        throw new SchedulerValidationException("ResourceId must contain only numbers.");
                    }
                }
                break;
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            default:
                throw new SchedulerValidationException("ResourceId must be a comma-separated string, a number or an array of numbers.");
        }

        return ids.Count == 0 ? null : ids.Distinct().ToList();
    }

    private static int ParseResourceId(string text)
        => int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var id)
            ? id
            : throw new SchedulerValidationException($"ResourceId value '{text}' is not a number.");

    private DateTime? ReadDateParam(string name)
    {
        if (!TryGetParam(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = element.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return UtcDateTimeConverter.TryParseUtc(text, out var value)
            ? value
            : throw new SchedulerValidationException($"params.{name} '{text}' is not a valid ISO 8601 date.");
    }

    /// <summary>A value sent at the top level (UrlAdaptor copies addParams there) or, failing that, inside "params".</summary>
    private bool TryGetValue(string name, out JsonElement element)
        => TryFind(AdditionalData, name, out element) || TryFind(Params, name, out element);

    private bool TryGetParam(string name, out JsonElement element) => TryFind(Params, name, out element);

    private static bool TryFind(Dictionary<string, JsonElement>? values, string name, out JsonElement element)
    {
        element = default;
        if (values is null)
        {
            return false;
        }

        foreach (var (key, value) in values)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                element = value;
                return true;
            }
        }

        return false;
    }
}
