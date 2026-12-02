using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SchedulerService.Api.Contracts;

/// <summary>
/// An event as the client sends it in insert / update / remove / batch requests.
/// Id, RecurrenceID and FollowingID accept numbers or strings, because the client may give new events a
/// temporary key such as a GUID. Saved events always have numeric Ids assigned by the server; responses use
/// <see cref="Models.ScheduleEvent"/>.
/// </summary>
public sealed class EventInput
{
    /// <summary>Numeric Id of a saved event, or any temporary key (e.g. a GUID) for a new one.</summary>
    [JsonConverter(typeof(ClientIdConverter))]
    public string? Id { get; set; }

    public string? Subject { get; set; }
    public string? Location { get; set; }
    public DateTime? StartTime { get; set; }
    public DateTime? EndTime { get; set; }
    public string? StartTimezone { get; set; }
    public string? EndTimezone { get; set; }
    public bool? IsAllDay { get; set; }
    public bool? IsBlock { get; set; }
    public bool? IsReadOnly { get; set; }

    /// <summary>Numeric Id of a saved series, or the temporary key of a series added in the same batch.</summary>
    [JsonConverter(typeof(ClientIdConverter))]
    public string? FollowingID { get; set; }

    public string? RecurrenceRule { get; set; }

    /// <summary>Numeric Id of a saved series, or the temporary key of a series added in the same batch.</summary>
    [JsonConverter(typeof(ClientIdConverter))]
    public string? RecurrenceID { get; set; }

    public string? RecurrenceException { get; set; }
    public string? Description { get; set; }
    public int? ResourceID1 { get; set; }
    public int? ResourceID2 { get; set; }
    public int? ResourceID3 { get; set; }

    /// <summary>The Id as a server Id, when it is a number.</summary>
    public bool TryGetServerId(out int id) => TryParseServerId(Id, out id);

    /// <summary>True for "12" style keys; false for GUIDs, empty values and anything else.</summary>
    public static bool TryParseServerId(string? key, out int id)
        => int.TryParse(key, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out id);

    /// <summary>Label for error messages.</summary>
    public string Describe() => string.IsNullOrWhiteSpace(Id) ? "New event" : $"Event '{Id}'";
}

/// <summary>Reads an id given as a JSON number or string (e.g. a GUID) into a string; writes it back as a string.</summary>
public sealed class ClientIdConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType switch
        {
            JsonTokenType.Null => null,
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => Encoding.UTF8.GetString(reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan.ToArray()),
            _ => throw new JsonException("An id must be a number or a string."),
        };

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(value);
        }
    }
}
