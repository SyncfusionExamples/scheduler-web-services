using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SchedulerService.Api.Infrastructure;

/// <summary>
/// Reads any ISO 8601 date (with "Z", an offset, or no offset) as UTC and always writes UTC with a "Z" suffix.
/// Values without an offset are treated as UTC. This keeps the server independent of its own time zone.
/// </summary>
public sealed class UtcDateTimeConverter : JsonConverter<DateTime>
{
    private const string OutputFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        if (string.IsNullOrWhiteSpace(text) || !TryParseUtc(text, out var value))
        {
            throw new JsonException($"'{text}' is not a valid ISO 8601 date.");
        }
        return value;
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        => writer.WriteStringValue(ToUtc(value).ToString(OutputFormat, CultureInfo.InvariantCulture));

    /// <summary>Parses an ISO 8601 string to a UTC DateTime. Strings without an offset are assumed to be UTC.</summary>
    public static bool TryParseUtc(string text, out DateTime value)
    {
        if (DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            value = parsed.UtcDateTime;
            return true;
        }
        value = default;
        return false;
    }

    /// <summary>Converts a DateTime to UTC; Unspecified values are treated as already UTC.</summary>
    public static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
