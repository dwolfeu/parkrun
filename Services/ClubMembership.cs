using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ParkrunScraper.Models;

namespace ParkrunScraper.Services;

/// <summary>
/// Who was a member of the club on the report's date.
///
/// parkrun's club report for a date lists the finishers who were members on that date, so it is
/// decisive for everyone who ran. People who only volunteered aren't on it. The club on their
/// event page isn't enough either: it shows one club, but people can belong to several. They
/// count as members if an earlier club report lists them or their event page names the club.
/// </summary>
public sealed class ClubMembership
{
    private readonly string _clubName;
    private readonly HashSet<string> _finishers;
    private readonly HashSet<string> _earlierMembers;

    public ClubMembership(string clubId, string clubName, string eventDate, IEnumerable<ParkrunRecord> records)
    {
        _clubName = clubName;
        _finishers = records.Select(r => r.ParkrunnerId).Where(id => !string.IsNullOrEmpty(id)).ToHashSet();
        _earlierMembers = CachedClubReports(clubId, eventDate)
            .Where(c => c.Date != eventDate)
            .SelectMany(c => Regex.Matches(File.ReadAllText(c.Path), @"parkrunner/(\d+)"))
            .Select(m => m.Groups[1].Value)
            .ToHashSet();
    }

    /// <param name="ranThatDay">Whether they finished any event on the report's date.</param>
    /// <param name="clubOnEventPage">The club their event page shows for them.</param>
    public bool WasMember(string parkrunnerId, bool ranThatDay, string clubOnEventPage)
    {
        if (_finishers.Contains(parkrunnerId)) return true;
        if (ranThatDay) return false;
        return _earlierMembers.Contains(parkrunnerId) || ParkrunVolunteerService.IsClubMember(clubOnEventPage, _clubName);
    }

    /// <summary>The club's cached reports up to and including a date, oldest first.</summary>
    public static List<(string Path, string Date)> CachedClubReports(string clubId, string upToDate)
    {
        string dataDir = Path.Combine(Directory.GetCurrentDirectory(), "data");
        if (!Directory.Exists(dataDir)) return new List<(string, string)>();

        return Directory.GetFiles(dataDir, $"cache_{clubId}_*.html")
            .Select(path => (Path: path, Date: Regex.Match(path, @"_(\d{4}-\d{2}-\d{2})\.html$").Groups[1].Value))
            .Where(c => c.Date.Length > 0 && string.CompareOrdinal(c.Date, upToDate) <= 0)
            .OrderBy(c => c.Date, StringComparer.Ordinal)
            .ToList();
    }
}
