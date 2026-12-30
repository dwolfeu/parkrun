using System;
using System.Collections.Generic;
using System.Linq;
using ParkrunScraper.Models;

namespace ParkrunScraper.Services;

/// <summary>
/// Collates event results pages into a <see cref="RunnerReport"/>. Feed it one event at a
/// time (so pages needn't all be held in memory), then call <see cref="Build"/>.
/// </summary>
public class RunnerStatsBuilder
{
    /// <summary>Finish times at most this far apart count as a close finish.</summary>
    public const int CloseFinishSeconds = 30;
    private const int TopListSize = 10;

    private readonly RunnerProfile _profile;
    private readonly RunnerReport _report;
    private readonly Dictionary<string, RunnerEncounter> _people = new();
    private readonly HashSet<string> _clubs = new(StringComparer.OrdinalIgnoreCase);

    public RunnerStatsBuilder(RunnerProfile profile)
    {
        _profile = profile;
        _report = new RunnerReport { Profile = profile };
    }

    public void AddEvent(RunnerRun run, List<EventFinisher> finishers, List<EventVolunteer> volunteers)
    {
        var self = finishers.FirstOrDefault(f => f.Id == _profile.Id);
        AddRunContext(run, self, finishers, volunteers);

        var seen = new HashSet<string>();
        foreach (var f in finishers)
        {
            if (f.Id == _profile.Id) continue;

            _report.OtherFinishes++;
            if (f.IsUnknown)
            {
                _report.UnknownFinishes++;
                continue;
            }

            if (f.IsPb) _report.CrowdPbs++;
            if (f.IsFirstTimer) _report.CrowdFirstTimers++;
            if (f.Club.Length > 0) _clubs.Add(f.Club);
            if (f.Time is { } t) _report.CombinedTime += t;

            if (!seen.Add(f.Id)) continue;
            var person = GetPerson(f.Id, f.Name, run.Date);
            person.SharedRuns++;
            if (run.Position > 0 && f.Position > 0)
            {
                if (run.Position < f.Position) person.RunnerAhead++;
                else person.RunnerBehind++;
            }
            if (f.Time is { } theirs && run.Time is { } own)
            {
                double gap = Math.Abs((theirs - own).TotalSeconds);
                person.TimedRuns++;
                person.TotalGapSeconds += gap;
                if (gap <= CloseFinishSeconds) person.CloseFinishes++;
            }
        }

        seen.Clear();
        foreach (var v in volunteers)
        {
            if (v.Id.Length == 0 || v.Id == EventFinisher.UnknownRunnerId || v.Id == _profile.Id) continue;
            if (!seen.Add(v.Id)) continue;

            _report.VolunteerAppearances++;
            GetPerson(v.Id, v.Name, run.Date).TimesVolunteered++;
        }
    }

    public RunnerReport Build()
    {
        var people = _people.Values;
        _report.UniqueFinishers = people.Count(p => p.SharedRuns > 0);
        _report.UniqueVolunteers = people.Count(p => p.TimesVolunteered > 0);
        _report.UniqueBoth = people.Count(p => p.SharedRuns > 0 && p.TimesVolunteered > 0);
        _report.ClubsRepresented = _clubs.Count;

        _report.FamiliarFaces = people
            .Where(p => p.SharedRuns > 1)
            .OrderByDescending(p => p.SharedRuns).ThenByDescending(p => p.LastSeen).ThenBy(p => p.Name, StringComparer.Ordinal)
            .Take(TopListSize).ToList();

        _report.CloseFinishers = people
            .Where(p => p.CloseFinishes > 0)
            .OrderByDescending(p => p.CloseFinishes).ThenBy(p => p.AverageGapSeconds).ThenBy(p => p.Name, StringComparer.Ordinal)
            .Take(TopListSize).ToList();

        _report.FrequentVolunteers = people
            .Where(p => p.TimesVolunteered > 1)
            .OrderByDescending(p => p.TimesVolunteered).ThenByDescending(p => p.LastSeen).ThenBy(p => p.Name, StringComparer.Ordinal)
            .Take(TopListSize).ToList();

        return _report;
    }

    private void AddRunContext(RunnerRun run, EventFinisher? self, List<EventFinisher> finishers, List<EventVolunteer> volunteers)
    {
        run.HasEventData = true;
        run.Finishers = finishers.Count;
        run.Volunteers = volunteers.Select(v => v.Id).Distinct().Count();
        run.OwnVolunteerRoles = volunteers.Where(v => v.Id == _profile.Id).SelectMany(v => v.Roles).Distinct().ToList();

        var times = finishers.Where(f => f.Time != null).Select(f => f.Time!.Value).Order().ToList();
        if (times.Count > 0)
        {
            int mid = times.Count / 2;
            run.MedianTime = times.Count % 2 == 1 ? times[mid] : (times[mid - 1] + times[mid]) / 2;
        }

        if (self == null) return;
        run.GenderPosition = self.GenderPosition;
        run.GenderTotal = self.GenderTotal;
        run.AgeCategory = self.AgeGroup;
        if (self.AgeGroup.Length > 0)
        {
            var peers = finishers.Where(f => f.AgeGroup == self.AgeGroup).ToList();
            run.AgeGroupTotal = peers.Count;
            run.AgeGroupPosition = peers.Count(f => f.Position < self.Position) + 1;
        }
    }

    private RunnerEncounter GetPerson(string id, string name, DateTime date)
    {
        if (name.Length == 0) name = $"A{id}"; // a few profiles have no name
        if (!_people.TryGetValue(id, out var person))
        {
            _people[id] = person = new RunnerEncounter { Id = id, Name = name, LastSeen = date };
        }
        else if (date > person.LastSeen)
        {
            person.LastSeen = date;
            person.Name = name;
        }
        return person;
    }
}
