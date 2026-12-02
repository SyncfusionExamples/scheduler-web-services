using System.Text.Json;
using SchedulerService.Api.Infrastructure;

namespace SchedulerService.Api.Contracts;

/// <summary>
/// Body that DataManager + UrlAdaptor POSTs to crudUrl.
/// insert: value · update: value (+ key) · remove: key · batch: added, changed, deleted.
/// </summary>
public sealed class CrudRequest
{
    /// <summary>insert, update, remove or batch.</summary>
    public string? Action { get; set; }

    /// <summary>Key of the record for update / remove; a number or a string.</summary>
    public JsonElement? Key { get; set; }

    public string? KeyColumn { get; set; }

    public EventInput? Value { get; set; }

    public List<EventInput>? Added { get; set; }

    public List<EventInput>? Changed { get; set; }

    public List<EventInput>? Deleted { get; set; }

    public Dictionary<string, JsonElement>? Params { get; set; }

    public CrudAction ResolveAction() => (Action ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "insert" => CrudAction.Insert,
        "update" => CrudAction.Update,
        "remove" => CrudAction.Remove,
        "batch" => CrudAction.Batch,
        _ => throw new SchedulerValidationException($"Unknown action '{Action}'. Expected insert, update, remove or batch."),
    };

    /// <summary>Normalises every action into one set of batch changes.</summary>
    public BatchChanges ToChanges() => ResolveAction() switch
    {
        CrudAction.Insert => new BatchChanges(
            [Value ?? throw new SchedulerValidationException("insert requires 'value'.")], [], []),
        CrudAction.Update => new BatchChanges(
            [], [Value ?? throw new SchedulerValidationException("update requires 'value'.")], []),
        CrudAction.Remove => new BatchChanges([], [], [ResolveRemoveKey()]),
        _ => new BatchChanges(
            Added ?? [],
            Changed ?? [],
            (Deleted ?? []).Select(ToServerId).ToList()),
    };

    /// <summary>A deleted event must already be saved, so its Id must be a server Id.</summary>
    private static int ToServerId(EventInput item)
        => item.TryGetServerId(out var id) ? id : throw new EventNotFoundException(item.Id ?? "(none)");

    private int ResolveRemoveKey()
    {
        if (Key is { } key)
        {
            if (key.ValueKind == JsonValueKind.Number && key.TryGetInt32(out var number))
            {
                return number;
            }
            if (key.ValueKind == JsonValueKind.String)
            {
                var text = key.GetString();
                return EventInput.TryParseServerId(text, out var parsed)
                    ? parsed
                    : throw new EventNotFoundException(text ?? "(none)"); // e.g. a GUID of an event never saved
            }
        }

        if (Value is not null)
        {
            return ToServerId(Value);
        }

        throw new SchedulerValidationException("remove requires 'key'.");
    }
}

public enum CrudAction
{
    Insert,
    Update,
    Remove,
    Batch,
}
