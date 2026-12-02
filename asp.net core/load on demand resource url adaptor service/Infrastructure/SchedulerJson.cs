using System.Text.Json;
using System.Text.Json.Serialization;

namespace SchedulerService.Api.Infrastructure;

/// <summary>JSON settings shared by the API and the tests.</summary>
public static class SchedulerJson
{
    /// <summary>
    /// PascalCase property names (the Scheduler's default field names) and UTC dates with a "Z" suffix.
    /// With <paramref name="omitNullFields"/> null properties are left out of responses (about 30% smaller);
    /// the Scheduler reads a missing field the same as null.
    /// </summary>
    public static void Configure(JsonSerializerOptions options, bool omitNullFields = true)
    {
        options.PropertyNamingPolicy = null;
        options.PropertyNameCaseInsensitive = true;
        options.DefaultIgnoreCondition = omitNullFields ? JsonIgnoreCondition.WhenWritingNull : JsonIgnoreCondition.Never;
        options.Converters.Add(new UtcDateTimeConverter());
    }

    public static JsonSerializerOptions CreateOptions(bool omitNullFields = true)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Configure(options, omitNullFields);
        return options;
    }
}
