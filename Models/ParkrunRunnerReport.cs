using System;
using System.Collections.Generic;
using System.Linq;

namespace ParkrunScraper.Models;

/// <summary>What the two profile pages (<c>/parkrunner/ID/</c> and <c>/parkrunner/ID/all/</c>) tell us.</summary>
public class RunnerProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string AgeCategory { get; set; } = "";
    public int TotalRuns { get; set; }

    /// <summary>All results, newest first.</summary>
    public List<RunnerRun> Runs { get; set; } = new();

    /// <summary>False when the summary page couldn't be obtained, i.e. credits are unknown rather than zero.</summary>
    public bool HasVolunteerData { get; set; }
    public int VolunteerCredits { get; set; }

    /// <summary>
    /// Occasions per volunteer role. Can add up to more than <see cref="VolunteerCredits"/>,
    /// because several roles on one day earn a single credit.
    /// </summary>
    public List<(string Role, int Occasions)> VolunteerRoles { get; set; } = new();

    /// <summary>Runs the runner logged themselves. parkrun lists them but doesn't count them as parkruns.</summary>
    public List<FreedomRun> FreedomRuns { get; set; } = new();
    public List<NotParkrunWeek> NotParkrunWeeks { get; set; } = new();

    public string ProfileUrl => $"https://www.parkrun.org.uk/parkrunner/{Id}/";
}

/// <summary>A self-logged run on a parkrun course, outside an event.</summary>
public sealed record FreedomRun(DateTime Date, TimeSpan? Time, string Location);

/// <summary>One week of (not)parkruns: self-logged 5k runs anywhere, which parkrun lists per week.</summary>
public sealed record NotParkrunWeek(DateTime Start, DateTime End, int Runs, TimeSpan? BestTime);

/// <summary>One of the runner's own results, plus the context added from that event's results page.</summary>
public class RunnerRun
{
    // From the runner's profile
    public string EventName { get; set; } = "";
    public string EventNumber { get; set; } = "";
    public string ResultUrl { get; set; } = "";
    public DateTime Date { get; set; }
    public int Position { get; set; }
    public TimeSpan? Time { get; set; }
    public double? AgeGrade { get; set; }
    public bool IsPb { get; set; }

    /// <summary>1 for the runner's first ever parkrun, 2 for the second, and so on.</summary>
    public int RunIndex { get; set; }

    // From the event results page (only when HasEventData)
    public bool HasEventData { get; set; }
    public int Finishers { get; set; }
    public int Volunteers { get; set; }
    public int? GenderPosition { get; set; }
    public int? GenderTotal { get; set; }
    /// <summary>The runner's age category on the day; it changes as they get older.</summary>
    public string AgeCategory { get; set; } = "";
    public int? AgeGroupPosition { get; set; }
    public int? AgeGroupTotal { get; set; }
    public TimeSpan? MedianTime { get; set; }

    /// <summary>The runner's own volunteer roles at this event (empty if they weren't on the roster).</summary>
    public IReadOnlyList<string> OwnVolunteerRoles { get; set; } = Array.Empty<string>();

    /// <summary>Share of the field that finished behind the runner, 0–100.</summary>
    public double? AheadOfPercent =>
        HasEventData && Finishers > 0 && Position > 0 ? 100.0 * (Finishers - Position) / Finishers : null;

    /// <summary>Negative = faster than the median finisher.</summary>
    public TimeSpan? GapToMedian => Time - MedianTime;
}

/// <summary>Another parkrunner, and how often they crossed paths with the report's runner.</summary>
public class RunnerEncounter
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime LastSeen { get; set; }

    /// <summary>Runs both people finished.</summary>
    public int SharedRuns { get; set; }
    /// <summary>The report's runner's runs at which this person volunteered.</summary>
    public int TimesVolunteered { get; set; }

    /// <summary>Head-to-head: shared runs the report's runner finished ahead / behind.</summary>
    public int RunnerAhead { get; set; }
    public int RunnerBehind { get; set; }

    /// <summary>Shared runs with finish times within the "close finish" threshold.</summary>
    public int CloseFinishes { get; set; }
    public int TimedRuns { get; set; }
    public double TotalGapSeconds { get; set; }
    public double AverageGapSeconds => TimedRuns > 0 ? TotalGapSeconds / TimedRuns : 0;

    public string ProfileUrl => $"https://www.parkrun.org.uk/parkrunner/{Id}/";
}

/// <summary>
/// Everything the runner report shows. All "other people" figures exclude the runner, and
/// unique counts also exclude unknown finishers, who can't be told apart.
/// </summary>
public class RunnerReport
{
    public RunnerProfile Profile { get; set; } = new();

    public int AnalysedRuns => Profile.Runs.Count(r => r.HasEventData);
    public bool IsComplete => AnalysedRuns == Profile.Runs.Count;

    public int UniqueFinishers { get; set; }
    public int UniqueVolunteers { get; set; }
    /// <summary>Seen as a finisher and as a volunteer, not necessarily on the same day.</summary>
    public int UniqueBoth { get; set; }
    public int UniquePeople => UniqueFinishers + UniqueVolunteers - UniqueBoth;

    public int OtherFinishes { get; set; }
    public int UnknownFinishes { get; set; }
    public int VolunteerAppearances { get; set; }
    public int CrowdPbs { get; set; }
    public int CrowdFirstTimers { get; set; }
    public int ClubsRepresented { get; set; }
    public TimeSpan CombinedTime { get; set; }

    public List<RunnerEncounter> FamiliarFaces { get; set; } = new();
    public List<RunnerEncounter> CloseFinishers { get; set; } = new();
    public List<RunnerEncounter> FrequentVolunteers { get; set; } = new();
}
