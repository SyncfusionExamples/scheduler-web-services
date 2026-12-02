using SchedulerService.Api.Infrastructure;
using SchedulerService.Api.Models;

namespace SchedulerService.Api.Data;

/// <summary>Size of a generated data set. Demo is the small hand-made sample from <see cref="SeedData"/>.</summary>
public sealed record PerfProfile(string Name, int Departments, int Teams, int Agents)
{
    public static readonly PerfProfile Demo = new("Demo", 2, 4, 8);
    public static readonly PerfProfile S = new("S", 3, 10, 50);
    public static readonly PerfProfile M = new("M", 5, 50, 500);
    public static readonly PerfProfile L = new("L", 10, 200, 2000);

    public static IReadOnlyList<PerfProfile> All { get; } = [Demo, S, M, L];

    /// <summary>Rough event count: about 1,008 per agent for one year (four a workday plus series and extras).</summary>
    public int ApproximateEvents => this == Demo ? 70 : Agents * 1008;

    public static PerfProfile Parse(string? name) => (name ?? "Demo").Trim().ToUpperInvariant() switch
    {
        "DEMO" or "" => Demo,
        "S" or "SMALL" => S,
        "M" or "MEDIUM" => M,
        "L" or "LARGE" => L,
        _ => throw new SchedulerValidationException($"Unknown profile '{name}'. Use Demo, S, M or L."),
    };
}

/// <summary>
/// Deterministic large data sets for performance tests: one year (26 weeks either side of the current week)
/// of events for every agent, laid out in business hours of the given time zone and stored in UTC.
/// The same profile, zone and week always produce the same rows.
/// </summary>
public static class PerfDataGenerator
{
    public const int RandomSeed = 20261130;

    // Resource Id ranges keep the three levels apart: departments 1.., teams 1001.., agents 100001..
    private const int TeamIdBase = 1000;
    private const int AgentIdBase = 100000;

    private static readonly string[] Subjects =
    [
        "Customer escalation review", "Ticket triage", "Product demo", "Onboarding call", "SLA review",
        "Knowledge base update", "Renewal discussion", "Bug bash", "Training session", "Account health check",
        "Sprint planning", "Customer interview", "Design review", "Release sync", "Support shadowing",
    ];

    private static readonly string[] Locations = ["Room 1", "Room 2", "Room 3", "Zoom", "Teams", "Board room", "Phone"];
    private static readonly int[] DurationsMinutes = [15, 30, 30, 45, 60, 60, 60, 90, 120, 180];
    private static readonly string[] Weekdays = ["MO", "TU", "WE", "TH", "FR"];
    private static readonly string[] Colors =
        ["#1aaa55", "#357cd2", "#7fa900", "#ea7a57", "#5978ee", "#df5286", "#00bdae", "#865fcf", "#f57f17", "#00897b"];

    public static List<Resource> CreateResources(PerfProfile profile)
    {
        var resources = new List<Resource>(profile.Departments + profile.Teams + profile.Agents);
        for (var d = 1; d <= profile.Departments; d++)
        {
            resources.Add(new Resource { Id = d, Level = 1, Text = $"Department {d}", Color = Colors[(d - 1) % Colors.Length] });
        }
        for (var t = 1; t <= profile.Teams; t++)
        {
            resources.Add(new Resource
            {
                Id = TeamIdBase + t, Level = 2, Text = $"Team {t}", Color = Colors[(t - 1) % Colors.Length],
                GroupId = DepartmentOfTeam(profile, t),
            });
        }
        for (var a = 1; a <= profile.Agents; a++)
        {
            resources.Add(new Resource
            {
                Id = AgentIdBase + a, Level = 3, Text = $"Agent {a}", Color = Colors[(a - 1) % Colors.Length],
                GroupId = TeamIdBase + TeamOfAgent(profile, a),
            });
        }
        return resources;
    }

    /// <summary>Streams the events so a large profile never needs every row in a list at once.</summary>
    public static IEnumerable<ScheduleEvent> CreateEvents(PerfProfile profile, TimeZoneInfo zone, DateTime utcNow)
    {
        var random = new Random(RandomSeed);
        var now = UtcDateTimeConverter.ToUtc(utcNow);
        var today = TimeZoneInfo.ConvertTimeFromUtc(now, zone).Date;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var first = weekStart.AddDays(-26 * 7);
        var last = weekStart.AddDays(26 * 7); // exclusive
        var zoneId = zone.Id;
        var nextId = 1;

        DateTime Utc(DateTime localDay, int minutesFromMidnight)
            => TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(localDay.Date.AddMinutes(minutesFromMidnight), DateTimeKind.Unspecified), zone);

        ScheduleEvent New(string subject, DateTime startUtc, DateTime endUtc, int? dept, int? team, int? agent) => new()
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
            CreatedAt = now,
            UpdatedAt = now,
        };

        // ---- Organisation-wide read-only holidays (about 10 a year) ----------------------------------------
        for (var day = first.AddDays(17); day < last; day = day.AddDays(36))
        {
            var holiday = New("Company holiday", Utc(day, 0), Utc(day.AddDays(1), 0), null, null, null);
            holiday.IsAllDay = true;
            holiday.IsReadOnly = true;
            yield return holiday;
        }

        // ---- Team lunch blocks: recurring, weekdays 13:00-14:00 ---------------------------------------------
        for (var t = 1; t <= profile.Teams; t++)
        {
            var block = New("Lunch break", Utc(first, 13 * 60), Utc(first, 14 * 60),
                DepartmentOfTeam(profile, t), TeamIdBase + t, null);
            block.IsBlock = true;
            block.RecurrenceRule = "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR;INTERVAL=1";
            yield return block;
        }

        // ---- Per agent ------------------------------------------------------------------------------------
        for (var a = 1; a <= profile.Agents; a++)
        {
            var team = TeamOfAgent(profile, a);
            var dept = DepartmentOfTeam(profile, team);
            var (r1, r2, r3) = (dept, TeamIdBase + team, AgentIdBase + a);

            // Weekday standup, ends after a COUNT (some already finished, some still running).
            var standupStart = 9 * 60 + 30;
            var standup = New("Daily standup", Utc(first, standupStart), Utc(first, standupStart + 15), r1, r2, r3);
            var standupCount = random.Next(60, 261);
            standup.RecurrenceRule = $"FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR;INTERVAL=1;COUNT={standupCount}";

            // One in five agents moved one standup 30 minutes later (edited occurrence).
            ScheduleEvent? movedStandup = null;
            if (random.Next(5) == 0)
            {
                var movedDay = first.AddDays(7 * random.Next(0, Math.Min(26, standupCount / 5)) + random.Next(0, 5));
                standup.RecurrenceException = RecurrenceRuleHelper.ToRuleDate(Utc(movedDay, standupStart));
                movedStandup = New("Daily standup (moved)", Utc(movedDay, standupStart + 30), Utc(movedDay, standupStart + 45), r1, r2, r3);
            }
            yield return standup;
            if (movedStandup is not null)
            {
                movedStandup.RecurrenceID = standup.Id;
                yield return movedStandup;
            }

            // Weekly 1:1 with an UNTIL; one in ten agents split it ("edit this and following").
            var oneOnOneDay = random.Next(0, 5);
            var oneOnOneMinute = (10 + random.Next(0, 7)) * 60;
            var oneOnOneFirst = first.AddDays(7 * random.Next(0, 4) + oneOnOneDay);
            var oneOnOneWeeks = random.Next(8, 53);
            var oneOnOne = New("1:1 sync", Utc(oneOnOneFirst, oneOnOneMinute), Utc(oneOnOneFirst, oneOnOneMinute + 30), r1, r2, r3);
            var byDay = Weekdays[oneOnOneDay];
            if (random.Next(10) == 0)
            {
                var splitDay = oneOnOneFirst.AddDays(7 * (oneOnOneWeeks / 2));
                oneOnOne.RecurrenceRule = $"FREQ=WEEKLY;BYDAY={byDay};INTERVAL=1;UNTIL={RecurrenceRuleHelper.ToRuleDate(Utc(splitDay, 0))}";
                yield return oneOnOne;
                var following = New("1:1 sync (new time)", Utc(splitDay, oneOnOneMinute + 60), Utc(splitDay, oneOnOneMinute + 90), r1, r2, r3);
                following.RecurrenceRule = $"FREQ=WEEKLY;BYDAY={byDay};INTERVAL=1;COUNT={oneOnOneWeeks - oneOnOneWeeks / 2}";
                following.FollowingID = oneOnOne.Id;
                yield return following;
            }
            else
            {
                var until = Utc(oneOnOneFirst.AddDays(7 * (oneOnOneWeeks - 1)), oneOnOneMinute);
                oneOnOne.RecurrenceRule = $"FREQ=WEEKLY;BYDAY={byDay};INTERVAL=1;UNTIL={RecurrenceRuleHelper.ToRuleDate(until)}";
                yield return oneOnOne;
            }

            // Monthly review with no end.
            var reviewDay = random.Next(1, 29);
            var reviewFirst = new DateTime(first.Year, first.Month, reviewDay);
            var review = New("Monthly review", Utc(reviewFirst, 16 * 60), Utc(reviewFirst, 17 * 60), r1, r2, r3);
            review.RecurrenceRule = $"FREQ=MONTHLY;BYMONTHDAY={reviewDay};INTERVAL=1";
            yield return review;

            // Single events on every workday, an occasional all-day or multi-day event.
            var slot = 0;
            for (var day = first; day < last; day = day.AddDays(1))
            {
                if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                {
                    continue;
                }

                if (random.Next(20) == 0)
                {
                    var allDay = New("Out of office", Utc(day, 0), Utc(day.AddDays(1), 0), r1, r2, r3);
                    allDay.IsAllDay = true;
                    yield return allDay;
                    continue;
                }

                if (random.Next(150) == 0)
                {
                    var days = random.Next(2, 4);
                    var trip = New("Customer visit", Utc(day, 9 * 60), Utc(day.AddDays(days - 1), 18 * 60), r1, r2, r3);
                    trip.Location = "On site";
                    yield return trip;
                }

                var count = random.Next(2, 7); // 2-6, average 4
                for (var i = 0; i < count; i++)
                {
                    var startMinute = 9 * 60 + 15 * random.Next(0, 36); // 09:00-17:45
                    var duration = DurationsMinutes[random.Next(DurationsMinutes.Length)];
                    var endMinute = Math.Min(startMinute + duration, 19 * 60);
                    var item = New(Subjects[(slot + i) % Subjects.Length], Utc(day, startMinute), Utc(day, endMinute), r1, r2, r3);
                    item.Location = Locations[random.Next(Locations.Length)];
                    yield return item;
                }
                slot++;
            }
        }
    }

    private static int TeamOfAgent(PerfProfile profile, int agent) => (agent - 1) % profile.Teams + 1;

    private static int DepartmentOfTeam(PerfProfile profile, int team) => (team - 1) % profile.Departments + 1;
}
