using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SchedulerService.Api.Models;

/// <summary>
/// A Scheduler resource. Level 1, 2 and 3 map to ScheduleEvent.ResourceID1, ResourceID2 and ResourceID3.
/// </summary>
public class Resource
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    /// <summary>1, 2 or 3: which ResourceIDn field this resource belongs to.</summary>
    public int Level { get; set; }

    /// <summary>Display name (Scheduler textField).</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>Hex colour (Scheduler colorField).</summary>
    public string Color { get; set; } = "#7499e1";

    /// <summary>Parent resource Id on the level above (Scheduler groupIDField).</summary>
    public int? GroupId { get; set; }
}
