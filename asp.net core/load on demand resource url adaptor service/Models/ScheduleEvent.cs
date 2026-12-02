using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SchedulerService.Api.Models;

/// <summary>
/// A Syncfusion Scheduler event. Property names match the Scheduler's default field names,
/// so the JSON is sent and received in PascalCase without any field mapping on the client.
/// All DateTime values are stored in UTC.
/// The index attributes are ignored by the in-memory provider; they are ready for a relational database
/// (range load, recurring-series lookups on delete, resource filters).
/// </summary>
[Index(nameof(StartTime), nameof(EndTime))]
[Index(nameof(RecurrenceRule))]
[Index(nameof(RecurrenceID))]
[Index(nameof(FollowingID))]
[Index(nameof(ResourceID1))]
[Index(nameof(ResourceID2))]
[Index(nameof(ResourceID3))]
public class ScheduleEvent
{
    /// <summary>Event key. Assigned by the server on insert; any Id sent for a new event is a placeholder.</summary>
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    public string? Subject { get; set; }
    public string? Location { get; set; }
    public DateTime? StartTime { get; set; }
    public DateTime? EndTime { get; set; }

    /// <summary>IANA time zone of the start, e.g. "Asia/Kolkata". Stored and returned unchanged.</summary>
    public string? StartTimezone { get; set; }

    /// <summary>IANA time zone of the end. Stored and returned unchanged.</summary>
    public string? EndTimezone { get; set; }

    public bool? IsAllDay { get; set; }
    public bool? IsBlock { get; set; }
    public bool? IsReadOnly { get; set; }

    /// <summary>Id of the original series after an "edit this and following events" split.</summary>
    public int? FollowingID { get; set; }

    /// <summary>RRULE string, e.g. "FREQ=WEEKLY;BYDAY=MO;INTERVAL=1;COUNT=10". Set only on a series master.</summary>
    public string? RecurrenceRule { get; set; }

    /// <summary>Parent series Id of an edited occurrence.</summary>
    public int? RecurrenceID { get; set; }

    /// <summary>Comma-separated excluded occurrence dates on a series master, e.g. "20261202T040000Z".</summary>
    public string? RecurrenceException { get; set; }

    public string? Description { get; set; }
    public int? ResourceID1 { get; set; }
    public int? ResourceID2 { get; set; }
    public int? ResourceID3 { get; set; }

    /// <summary>Set by the server on insert (UTC). Ignored when sent by the client.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Set by the server on every insert and update (UTC). Ignored when sent by the client.</summary>
    public DateTime UpdatedAt { get; set; }
}
