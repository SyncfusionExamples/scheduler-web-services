using Microsoft.EntityFrameworkCore;
using SchedulerService.Api.Infrastructure;
using SchedulerService.Api.Models;

namespace SchedulerService.Api.Data;

/// <summary>
/// Sample data built relative to "today" (six weeks around the current week) so the visible week is never empty.
/// Times are laid out in business hours of <c>Seed:TimeZone</c> (default Asia/Kolkata) and stored in UTC.
/// </summary>
public static class SeedData
{
    private static readonly string[] Subjects =
    [
        "Customer escalation review", "Ticket triage", "Product demo", "Onboarding call", "SLA review",
        "Knowledge base update", "Renewal discussion", "Bug bash", "Training session", "Account health check",
    ];

    private static readonly string[] Locations = ["Room 1", "Room 2", "Zoom", "Teams", "Board room"];

    private const int InsertChunkSize = 20_000;

    /// <summary>Loads <paramref name="profile"/> into an empty database; does nothing if data already exists.</summary>
    public static async Task<SeedResult?> InitializeAsync(
        SchedulerDbContext db,
        PerfProfile profile,
        TimeZoneInfo zone,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        if (await db.ScheduleEvents.AnyAsync(cancellationToken) || await db.Resources.AnyAsync(cancellationToken))
        {
            return null;
        }
        return await LoadAsync(db, profile, zone, utcNow, cancellationToken);
    }

    /// <summary>Deletes all data and loads <paramref name="profile"/>.</summary>
    public static async Task<SeedResult> ReplaceAsync(
        SchedulerDbContext db,
        PerfProfile profile,
        TimeZoneInfo zone,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        if (IsSqlite(db))
        {
            // The shared in-memory SQLite database must stay open, so its rows are deleted instead of the database.
            await db.Database.ExecuteSqlRawAsync("DELETE FROM ScheduleEvents; DELETE FROM Resources;", cancellationToken);
        }
        else
        {
            await db.Database.EnsureDeletedAsync(cancellationToken);
            await db.Database.EnsureCreatedAsync(cancellationToken);
        }
        db.ChangeTracker.Clear();
        return await LoadAsync(db, profile, zone, utcNow, cancellationToken);
    }

    private static bool IsSqlite(SchedulerDbContext db)
        => string.Equals(db.Database.ProviderName, "Microsoft.EntityFrameworkCore.Sqlite", StringComparison.Ordinal);

    private static async Task<SeedResult> LoadAsync(
        SchedulerDbContext db,
        PerfProfile profile,
        TimeZoneInfo zone,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var demo = profile == PerfProfile.Demo;
        var resources = demo ? CreateResources() : PerfDataGenerator.CreateResources(profile);
        var events = demo ? CreateEvents(zone, utcNow) : PerfDataGenerator.CreateEvents(profile, zone, utcNow);

        // Insert in chunks with change detection off and the tracker cleared after each chunk,
        // so a large profile does not keep every row tracked twice.
        var autoDetect = db.ChangeTracker.AutoDetectChangesEnabled;
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        var eventCount = 0;
        var maxSpan = TimeSpan.Zero;
        try
        {
            db.Resources.AddRange(resources);
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();

            foreach (var chunk in events.Chunk(InsertChunkSize))
            {
                foreach (var item in chunk)
                {
                    if (item.StartTime is { } start && item.EndTime is { } end && end - start > maxSpan)
                    {
                        maxSpan = end - start;
                    }
                }
                db.ScheduleEvents.AddRange(chunk);
                await db.SaveChangesAsync(cancellationToken);
                db.ChangeTracker.Clear();
                eventCount += chunk.Length;
            }
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        }

        if (IsSqlite(db))
        {
            // Without statistics SQLite picks the RecurrenceRule index for range loads (about 3x slower
            // than the StartTime index on profile M).
            await db.Database.ExecuteSqlRawAsync("ANALYZE;", cancellationToken);
        }

        return new SeedResult(profile.Name, resources.Count, eventCount,
            System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds, maxSpan);
    }

    public static List<Resource> CreateResources() =>
    [
        // Level 1: departments (ResourceID1)
        new() { Id = 1, Level = 1, Text = "Support", Color = "#1aaa55" },
        new() { Id = 2, Level = 1, Text = "Sales", Color = "#357cd2" },
        // Level 2: teams (ResourceID2)
        new() { Id = 11, Level = 2, Text = "L1 Support", Color = "#7fa900", GroupId = 1 },
        new() { Id = 12, Level = 2, Text = "L2 Support", Color = "#ea7a57", GroupId = 1 },
        new() { Id = 21, Level = 2, Text = "Inside Sales", Color = "#5978ee", GroupId = 2 },
        new() { Id = 22, Level = 2, Text = "Field Sales", Color = "#df5286", GroupId = 2 },
        // Level 3: agents (ResourceID3)
        new() { Id = 101, Level = 3, Text = "Anitha", Color = "#00bdae", GroupId = 11 },
        new() { Id = 102, Level = 3, Text = "Karthik", Color = "#865fcf", GroupId = 11 },
        new() { Id = 103, Level = 3, Text = "Priya", Color = "#f57f17", GroupId = 12 },
        new() { Id = 104, Level = 3, Text = "Ravi", Color = "#1aaa55", GroupId = 12 },
        new() { Id = 105, Level = 3, Text = "Divya", Color = "#357cd2", GroupId = 21 },
        new() { Id = 106, Level = 3, Text = "Suresh", Color = "#7fa900", GroupId = 21 },
        new() { Id = 107, Level = 3, Text = "Meena", Color = "#ea7a57", GroupId = 22 },
        new() { Id = 108, Level = 3, Text = "Arjun", Color = "#df5286", GroupId = 22 },
    ];

    public static List<ScheduleEvent> CreateEvents(TimeZoneInfo zone, DateTime utcNow)
    {
        var today = TimeZoneInfo.ConvertTimeFromUtc(UtcDateTimeConverter.ToUtc(utcNow), zone).Date;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)); // Monday of this week
        var monthStart = new DateTime(today.Year, today.Month, 1);
        var monthEnd = monthStart.AddMonths(1);
        var zoneId = zone.Id;

        // Agent → (team, department) so the three resource levels always agree.
        (int Dept, int Team, int Agent)[] agents =
        [
            (1, 11, 101), (1, 11, 102), (1, 12, 103), (1, 12, 104),
            (2, 21, 105), (2, 21, 106), (2, 22, 107), (2, 22, 108),
        ];

        DateTime Utc(DateTime localDay, int hour, int minute = 0)
            => TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(localDay.Date.AddHours(hour).AddMinutes(minute), DateTimeKind.Unspecified), zone);

        var events = new List<ScheduleEvent>();
        var nextId = 1;

        ScheduleEvent Add(string subject, DateTime startUtc, DateTime endUtc, int agentIndex, Action<ScheduleEvent>? configure = null)
        {
            var (dept, team, agent) = agents[agentIndex % agents.Length];
            var item = new ScheduleEvent
            {
                Id = nextId++,
                Subject = subject,
                StartTime = startUtc,
                EndTime = endUtc,
                StartTimezone = zoneId,
                EndTimezone = zoneId,
                IsAllDay = false,
                IsBlock = false,
                IsReadOnly = false,
                ResourceID1 = dept,
                ResourceID2 = team,
                ResourceID3 = agent,
                CreatedAt = UtcDateTimeConverter.ToUtc(utcNow),
                UpdatedAt = UtcDateTimeConverter.ToUtc(utcNow),
            };
            configure?.Invoke(item);
            events.Add(item);
            return item;
        }

        // ---- Single events: two per weekday from two weeks before this week to four weeks after ------------
        var slot = 0;
        for (var day = weekStart.AddDays(-14); day < weekStart.AddDays(28); day = day.AddDays(1))
        {
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            var morningHour = 10 + slot % 3;      // 10:00, 11:00 or 12:00
            var afternoonHour = 14 + slot % 4;    // 14:00 to 17:00
            Add(Subjects[slot % Subjects.Length], Utc(day, morningHour), Utc(day, morningHour + 1), slot,
                e => e.Location = Locations[slot % Locations.Length]);
            Add(Subjects[(slot + 3) % Subjects.Length], Utc(day, afternoonHour, 30), Utc(day, afternoonHour + 1, 30), slot + 3,
                e => e.Location = Locations[(slot + 2) % Locations.Length]);
            slot++;
        }

        // ---- All-day and multi-day events ----------------------------------------------------------------
        Add("Quarterly planning offsite", Utc(weekStart.AddDays(2), 0), Utc(weekStart.AddDays(4), 0), 4,
            e => { e.IsAllDay = true; e.Location = "Chennai office"; });
        Add("Support conference", Utc(weekStart.AddDays(8), 0), Utc(weekStart.AddDays(11), 0), 2,
            e => { e.IsAllDay = true; e.Description = "Three-day event spanning midweek."; });
        Add("Release freeze", Utc(weekStart.AddDays(-3), 18), Utc(weekStart.AddDays(1), 9), 1,
            e => e.Description = "Multi-day timed event that starts before this week.");

        // ---- Read-only holiday ---------------------------------------------------------------------------
        Add("Company holiday", Utc(weekStart.AddDays(11), 0), Utc(weekStart.AddDays(12), 0), 0,
            e => { e.IsAllDay = true; e.IsReadOnly = true; e.Description = "Read-only: cannot be edited or deleted."; });

        // ---- Recurring series ----------------------------------------------------------------------------
        var standup = Add("Daily standup", Utc(weekStart.AddDays(-7), 9, 30), Utc(weekStart.AddDays(-7), 9, 45), 0,
            e => e.RecurrenceRule = "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR;INTERVAL=1;COUNT=40");

        Add("Weekly review", Utc(weekStart.AddDays(4), 16), Utc(weekStart.AddDays(4), 17), 4,
            e => e.RecurrenceRule = $"FREQ=WEEKLY;BYDAY=FR;INTERVAL=1;UNTIL={RecurrenceRuleHelper.ToRuleDate(Utc(monthEnd.AddDays(60), 0))}");

        Add("Monthly planning", Utc(monthStart, 11), Utc(monthStart, 12), 6,
            e => e.RecurrenceRule = "FREQ=MONTHLY;BYMONTHDAY=1;INTERVAL=1");

        Add("Lunch break", Utc(weekStart.AddDays(-7), 13), Utc(weekStart.AddDays(-7), 14), 0,
            e => { e.IsBlock = true; e.RecurrenceRule = "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR;INTERVAL=1"; });

        // ---- Edited occurrence: this Wednesday's standup moved 30 minutes later -----------------------
        var wednesday = weekStart.AddDays(2);
        standup.RecurrenceException = RecurrenceRuleHelper.ToRuleDate(Utc(wednesday, 9, 30));
        Add("Daily standup (moved)", Utc(wednesday, 10), Utc(wednesday, 10, 15), 0,
            e => e.RecurrenceID = standup.Id);

        // ---- Split series: "1:1 sync" edited from this Tuesday onward ----------------------------------
        var oldSeries = Add("1:1 sync", Utc(weekStart.AddDays(-27), 15), Utc(weekStart.AddDays(-27), 15, 30), 5,
            e => e.RecurrenceRule = $"FREQ=WEEKLY;BYDAY=TU;INTERVAL=1;UNTIL={RecurrenceRuleHelper.ToRuleDate(Utc(weekStart, 0))}");
        Add("1:1 sync (new time)", Utc(weekStart.AddDays(1), 16), Utc(weekStart.AddDays(1), 16, 30), 5,
            e => { e.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU;INTERVAL=1;COUNT=8"; e.FollowingID = oldSeries.Id; });

        return events;
    }
}

/// <param name="MaxEventSpan">Longest event loaded; used to bound range queries (see EventSpanTracker).</param>
public sealed record SeedResult(string Profile, int Resources, int Events, double Seconds, TimeSpan MaxEventSpan);
