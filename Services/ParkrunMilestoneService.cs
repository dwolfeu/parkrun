using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using HtmlAgilityPack;
using ParkrunScraper.Models;

namespace ParkrunScraper.Services;

public class ParkrunMilestoneService
{
    private readonly HttpClient _httpClient;
    private readonly string _milestonesStorePath;

    public ParkrunMilestoneService(HttpClient? httpClient = null, string? milestonesStorePath = null)
    {
        // Only configure a self-built client; a caller-supplied (shared) client already has
        // its headers set, and re-adding them here would duplicate them per service.
        if (httpClient != null)
        {
            _httpClient = httpClient;
        }
        else
        {
            _httpClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true });
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(ParkrunHttpClient.DefaultUserAgent);
            _httpClient.DefaultRequestHeaders.Accept.ParseAdd(
                "text/html,application/xhtml+xml,application/xml;q=0.9,image/webp,*/*;q=0.8");
            _httpClient.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        }

        if (!string.IsNullOrEmpty(milestonesStorePath))
        {
            _milestonesStorePath = milestonesStorePath;
        }
        else
        {
            string projectDataDir = Path.Combine(Directory.GetCurrentDirectory(), "data");
            if (!Directory.Exists(projectDataDir))
            {
                Directory.CreateDirectory(projectDataDir);
            }
            _milestonesStorePath = Path.Combine(projectDataDir, "milestones.json");
        }
    }

    public async Task<List<ParkrunMilestone>> ProcessAndTrackMilestonesAsync(
        ConsolidatedReportMetadata meta,
        List<ParkrunRecord> records,
        string targetClubName,
        string eventDate,
        List<ParkrunVolunteerProfile>? volunteerProfiles = null)
    {
        string cacheBaseDir = Path.Combine(Directory.GetCurrentDirectory(), "data", $"events_{eventDate}");
        if (!Directory.Exists(cacheBaseDir))
        {
            Directory.CreateDirectory(cacheBaseDir);
        }

        // 1. Gather all event result HTMLs and extract runner row attributes
        var runnerEventMap = new Dictionary<string, (int Runs, int Vols, string AgeGroup, string Achievement, bool IsPb, bool IsFirstTimer, char Gender)>();

        int total = meta.EventResultUrls.Count;
        int index = 0, fetchedCount = 0, cachedCount = 0, blockedCount = 0;
        ParkrunFetchHelper.LogPassStart("Milestone analysis", meta.EventResultUrls, cacheBaseDir);
        foreach (var kvp in meta.EventResultUrls)
        {
            index++;
            string eventName = kvp.Key;
            var (eventUrl, cachePath) = ParkrunFetchHelper.ResolveEvent(cacheBaseDir, eventName, kvp.Value);

            var (eventHtml, outcome) = await ParkrunFetchHelper.GetEventHtmlAsync(_httpClient, eventName, eventUrl, cachePath, index, total);
            if (outcome == EventFetchOutcome.FromCache) cachedCount++;
            else if (outcome == EventFetchOutcome.Downloaded) fetchedCount++;
            else blockedCount++;

            if (string.IsNullOrEmpty(eventHtml)) continue;

            foreach (var f in ParkrunEventParser.ParseFinishers(eventHtml))
            {
                if (string.IsNullOrEmpty(f.Id)) continue;

                bool isPb = f.IsPb || f.Achievement.Contains("PB", StringComparison.OrdinalIgnoreCase) || f.Runs == 1;
                runnerEventMap[f.Id] = (f.Runs, f.Vols, f.AgeGroup, f.Achievement, isPb, f.IsFirstTimer, f.Gender);
            }
        }

        ParkrunFetchHelper.LogPassSummary("Milestone analysis", fetchedCount, cachedCount, blockedCount);

        // 2. Enrich records & identify running milestones
        var milestones = new List<ParkrunMilestone>();

        // Special Club Celebrations (e.g. C25K Graduation on 2026-11-07)
        var c25kGraduates = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "5982675",  // John VINCENT-BOND
            "12906742", // Neil SMITH
            "12853086", // Andrey FJELDSTAD
            "12850291"  // Andrea BOHN
        };

        foreach (var record in records)
        {
            if (string.IsNullOrEmpty(record.ParkrunnerId)) continue;

            if (runnerEventMap.TryGetValue(record.ParkrunnerId, out var stats))
            {
                record.TotalRuns = stats.Runs;
                record.TotalVols = stats.Vols;
                record.AgeGroup = stats.AgeGroup;
                record.Gender = stats.Gender;
                record.Achievement = stats.Achievement;
                record.IsPb = stats.IsPb;
                record.IsFirstTimer = stats.IsFirstTimer;

                var mInfo = EvaluateRunMilestone(record.TotalRuns, record.AgeGroup);
                if (mInfo == null && eventDate == "2026-11-07" && c25kGraduates.Contains(record.ParkrunnerId))
                {
                    mInfo = ("C25K Graduation", "C25K Graduate", "#00796B", "#FFFFFF");
                }

                if (mInfo != null)
                {
                    record.Milestone = mInfo.Value.Title;
                    record.MilestoneBadgeBg = mInfo.Value.BgColor;
                    record.MilestoneBadgeText = mInfo.Value.TextColor;

                    milestones.Add(new ParkrunMilestone
                    {
                        ParkrunnerName = record.Parkrunner,
                        ParkrunnerId = record.ParkrunnerId,
                        EventName = record.EventName,
                        MilestoneType = "Run",
                        MilestoneCount = record.TotalRuns,
                        MilestoneTitle = mInfo.Value.Title,
                        MilestoneClub = mInfo.Value.Club,
                        BadgeBgColor = mInfo.Value.BgColor,
                        BadgeTextColor = mInfo.Value.TextColor,
                        FinishTime = record.Time,
                        Achievement = record.Achievement,
                        ProfileUrl = record.ProfileUrl,
                        EventDate = eventDate
                    });
                }
            }
        }

        // 3. Track volunteer milestones
        if (volunteerProfiles != null)
        {
            var volunteerIds = volunteerProfiles.Select(v => v.ParkrunnerId).ToHashSet();
            // Members who only ran may have earned credits since they were last seen, at events this
            // tool doesn't look at (it only reads events where a member finished).
            var ranOnly = records
                .Where(r => !string.IsNullOrEmpty(r.ParkrunnerId) && !volunteerIds.Contains(r.ParkrunnerId))
                .DistinctBy(r => r.ParkrunnerId)
                .ToList();

            var previousCredits = GetPreviousVolunteerCredits(
                volunteerProfiles.Select(v => (v.ParkrunnerId, v.TotalCredits)).Concat(ranOnly.Select(r => (r.ParkrunnerId, r.TotalVols))),
                eventDate);
            var celebratedBefore = GetVolunteerTiersCelebratedBefore(eventDate);

            void Celebrate(string id, string name, int tier, string eventName, string detail)
            {
                if (celebratedBefore.Contains((id, tier))) return;
                if (EvaluateVolunteerMilestone(tier) is not { } vInfo) return;

                milestones.Add(new ParkrunMilestone
                {
                    ParkrunnerName = name,
                    ParkrunnerId = id,
                    EventName = eventName,
                    MilestoneType = "Volunteer",
                    MilestoneCount = tier,
                    MilestoneTitle = vInfo.Title,
                    MilestoneClub = vInfo.Club,
                    BadgeBgColor = vInfo.BgColor,
                    BadgeTextColor = vInfo.TextColor,
                    FinishTime = "",
                    Achievement = detail,
                    ProfileUrl = $"https://www.parkrun.org.uk/parkrunner/{id}/",
                    EventDate = eventDate
                });
            }

            foreach (var vp in volunteerProfiles)
            {
                // Someone who volunteered this week and is exactly on a milestone has just reached
                // it, even if an earlier page says the same: pages show the credits as of their
                // download, which can be after the following event.
                int tier = HighestTier(vp.TotalCredits);
                bool passed = previousCredits.TryGetValue(vp.ParkrunnerId, out var previous) && previous.Credits < tier;
                if (tier > 0 && (vp.TotalCredits == tier || passed))
                {
                    Celebrate(vp.ParkrunnerId, vp.ParkrunnerName, tier, vp.EventName, vp.RoleThisWeek);
                }
            }

            foreach (var r in ranOnly)
            {
                int tier = HighestTier(r.TotalVols);
                if (tier > 0 && previousCredits.TryGetValue(r.ParkrunnerId, out var previous) && previous.Credits < tier)
                {
                    Celebrate(r.ParkrunnerId, r.Parkrunner, tier, "", $"Reached since {previous.Date}");
                }
            }
        }

        // Sort milestones: highest count descending, then by name
        milestones = milestones
            .OrderByDescending(m => m.MilestoneCount)
            .ThenBy(m => m.ParkrunnerName)
            .ToList();

        // 4. Save to persistent milestones store
        SaveToMilestonesStore(milestones);

        return milestones;
    }

    /// <summary>The highest milestone at or below this number of credits; 0 if there is none.</summary>
    private static int HighestTier(int credits) => OfficialAdultMilestoneTiers.LastOrDefault(t => t <= credits);

    /// <summary>
    /// Each person's credits, and their date, from the most recent cached event pages before
    /// <paramref name="eventDate"/> that list them, whether they ran or volunteered there.
    /// </summary>
    private static Dictionary<string, (int Credits, string Date)> GetPreviousVolunteerCredits(
        IEnumerable<(string Id, int Credits)> people, string eventDate)
    {
        var result = new Dictionary<string, (int Credits, string Date)>();
        // Below the first milestone, the previous credits make no difference.
        var missing = people.Where(p => HighestTier(p.Credits) > 0).Select(p => p.Id).ToHashSet();

        string dataDir = Path.Combine(Directory.GetCurrentDirectory(), "data");
        var earlierDirs = Directory.GetDirectories(dataDir, "events_*")
            .Select(path => (Path: path, Date: Path.GetFileName(path)["events_".Length..]))
            .Where(d => string.CompareOrdinal(d.Date, eventDate) < 0)
            .OrderByDescending(d => d.Date, StringComparer.Ordinal);

        foreach (var (dir, date) in earlierDirs)
        {
            if (missing.Count == 0) break;

            foreach (string file in Directory.GetFiles(dir, "*.html"))
            {
                string html = File.ReadAllText(file);
                var seen = ParkrunEventParser.ParseFinishers(html, missing.Contains).Select(f => (f.Id, Credits: f.Vols))
                    .Concat(ParkrunEventParser.ParseVolunteers(html).Where(v => missing.Contains(v.Id)).Select(v => (v.Id, v.Credits)));
                foreach (var (id, credits) in seen)
                {
                    if (credits == 0) continue; // Not stated on the page
                    result[id] = (Math.Max(result.GetValueOrDefault(id).Credits, credits), date);
                }
            }

            missing.ExceptWith(result.Keys);
        }

        return result;
    }

    public static readonly int[] OfficialAdultMilestoneTiers = { 25, 50, 100, 200, 250, 300, 400, 500, 600, 700, 800, 900, 1000 };

    public static (string Title, string Club, string BgColor, string TextColor)? EvaluateRunMilestone(int runCount, string ageGroup)
    {
        return runCount switch
        {
            10 when ageGroup.StartsWith("J", StringComparison.OrdinalIgnoreCase) =>
                ("10th parkrun", "Junior 10 Club", "#1D1D1B", "#FFFFFF"),
            25 =>
                ("25th parkrun", "25 Club", "#6A5D9E", "#FFFFFF"),     // Official Purple
            50 =>
                ("50th parkrun", "50 Club", "#C81D31", "#FFFFFF"),     // Official Red
            100 =>
                ("100th parkrun", "100 Club", "#1D1D1B", "#FFFFFF"),   // Official Black
            200 =>
                ("200th parkrun", "200 Club", "#4FA4D9", "#2B233D"),   // Official Sky Blue
            250 =>
                ("250th parkrun", "250 Club", "#2C504A", "#FFFFFF"),   // Official Forest Green
            300 =>
                ("300th parkrun", "300 Club", "#E6612D", "#FFFFFF"),   // Official Burnt Orange
            400 =>
                ("400th parkrun", "400 Club", "#88002F", "#FFFFFF"),   // Official Burgundy
            500 =>
                ("500th parkrun", "500 Club", "#2E4DA7", "#FFFFFF"),   // Official Royal Blue
            600 =>
                ("600th parkrun", "600 Club", "#B1D600", "#2B233D"),   // Official Lime Green
            700 =>
                ("700th parkrun", "700 Club", "#252E5F", "#FFFFFF"),   // Official Dark Navy
            800 =>
                ("800th parkrun", "800 Club", "#7F217D", "#FFFFFF"),   // Official Plum/Magenta
            900 =>
                ("900th parkrun", "900 Club", "#5C8B30", "#FFFFFF"),   // Official Olive Green
            1000 =>
                ("1000th parkrun", "1000 Club", "#FFE049", "#1D1D1B"), // Official Gold
            _ => null
        };
    }

    public static bool IsVolunteerMilestone(int credits)
    {
        return credits is 25 or 50 or 100 or 200 or 250 or 300 or 400 or 500 or 600 or 700 or 800 or 900 or 1000;
    }

    public static (string Title, string Club, string BgColor, string TextColor)? EvaluateVolunteerMilestone(int credits)
    {
        return credits switch
        {
            10 => ("10th Volunteer Credit", "V10 Club", "#231F20", "#FFFFFF"),
            25 => ("25th Volunteer Credit", "V25 Club", "#6A5D9E", "#FFFFFF"),
            50 => ("50th Volunteer Credit", "V50 Club", "#C81D31", "#FFFFFF"),
            100 => ("100th Volunteer Credit", "V100 Club", "#1D1D1B", "#FFFFFF"),
            200 => ("200th Volunteer Credit", "V200 Club", "#4FA4D9", "#2B233D"),
            250 => ("250th Volunteer Credit", "V250 Club", "#2C504A", "#FFFFFF"),
            300 => ("300th Volunteer Credit", "V300 Club", "#E6612D", "#FFFFFF"),
            400 => ("400th Volunteer Credit", "V400 Club", "#88002F", "#FFFFFF"),
            500 => ("500th Volunteer Credit", "V500 Club", "#2E4DA7", "#FFFFFF"),
            600 => ("600th Volunteer Credit", "V600 Club", "#B1D600", "#2B233D"),
            700 => ("700th Volunteer Credit", "V700 Club", "#252E5F", "#FFFFFF"),
            800 => ("800th Volunteer Credit", "V800 Club", "#7F217D", "#FFFFFF"),
            900 => ("900th Volunteer Credit", "V900 Club", "#5C8B30", "#FFFFFF"),
            1000 => ("1000th Volunteer Credit", "V1000 Club", "#FFE049", "#1D1D1B"),
            _ => null
        };
    }

    /// <summary>
    /// Club members close to their next milestone. All counts come from pages cached for dates
    /// up to <paramref name="eventDate"/>, so re-running an old report doesn't show later totals.
    /// </summary>
    public List<UpcomingMilestone> GetUpcomingMilestones(
        List<ParkrunRecord> currentRecords,
        string clubNum,
        string clubName,
        string eventDate,
        int maxRemaining = 5)
    {
        string dataDir = Path.Combine(Directory.GetCurrentDirectory(), "data");
        var memberStats = new Dictionary<string, (string Name, int Runs, int Vols, string AgeGroup, string LastSeen)>();

        if (Directory.Exists(dataDir))
        {
            var clubCaches = ClubMembership.CachedClubReports(clubNum, eventDate);

            // Collect all members first, so that runs from before someone's first appearance in
            // the club report count too.
            foreach (var (cpath, edate) in clubCaches)
            {
                string html = File.ReadAllText(cpath);
                // Some names are in bold, i.e. wrapped in <strong>.
                var linkMatches = Regex.Matches(html, @"parkrunner/(\d+)[^>]*>(?:\s*<strong>)?([^<]+)<", RegexOptions.IgnoreCase);
                foreach (Match m in linkMatches)
                {
                    string pid = m.Groups[1].Value.Trim();
                    string name = HtmlEntity.DeEntitize(m.Groups[2].Value).Trim();
                    if (!memberStats.TryGetValue(pid, out var cur))
                    {
                        memberStats[pid] = (name, 0, 0, "", edate);
                    }
                    else
                    {
                        memberStats[pid] = (name, cur.Runs, cur.Vols, cur.AgeGroup, edate);
                    }
                }
            }

            foreach (var (_, edate) in clubCaches)
            {
                string evDir = Path.Combine(dataDir, $"events_{edate}");
                if (Directory.Exists(evDir))
                {
                    foreach (var efile in Directory.GetFiles(evDir, "*.html"))
                    {
                        string ehtml = File.ReadAllText(efile);
                        // Junior (2k) parkruns have their own run count, which must not be compared
                        // with the 5k milestones. Volunteer credits are shared between the two.
                        bool isJuniorEvent = Path.GetFileName(efile).Contains("-juniors_", StringComparison.OrdinalIgnoreCase);
                        foreach (var f in ParkrunEventParser.ParseFinishers(ehtml, memberStats.ContainsKey))
                        {
                            var cur = memberStats[f.Id];
                            int runs = isJuniorEvent ? cur.Runs : Math.Max(cur.Runs, f.Runs);
                            memberStats[f.Id] = (cur.Name, runs, Math.Max(cur.Vols, f.Vols), f.AgeGroup, Later(cur.LastSeen, edate));
                        }

                        // Members who only volunteered aren't in the club report, just on the roster.
                        foreach (var v in ParkrunEventParser.ParseVolunteers(ehtml))
                        {
                            if (v.Id.Length == 0) continue;
                            if (memberStats.TryGetValue(v.Id, out var cur))
                            {
                                memberStats[v.Id] = (cur.Name, cur.Runs, Math.Max(cur.Vols, v.Credits), cur.AgeGroup, Later(cur.LastSeen, edate));
                            }
                            else if (ParkrunVolunteerService.IsClubMember(v.Club, clubName))
                            {
                                memberStats[v.Id] = (v.Name, 0, v.Credits, "", edate);
                            }
                        }
                    }
                }
            }
        }

        // Overlay currentRecords
        foreach (var r in currentRecords)
        {
            if (string.IsNullOrEmpty(r.ParkrunnerId)) continue;
            int totalRuns = Regex.IsMatch(r.EventName, @"\bjuniors?\b", RegexOptions.IgnoreCase) ? 0 : r.TotalRuns;
            if (memberStats.TryGetValue(r.ParkrunnerId, out var cur))
            {
                memberStats[r.ParkrunnerId] = (
                    r.Parkrunner,
                    Math.Max(cur.Runs, totalRuns),
                    Math.Max(cur.Vols, r.TotalVols),
                    !string.IsNullOrEmpty(r.AgeGroup) ? r.AgeGroup : cur.AgeGroup,
                    eventDate
                );
            }
            else
            {
                memberStats[r.ParkrunnerId] = (r.Parkrunner, totalRuns, r.TotalVols, r.AgeGroup, eventDate);
            }
        }

        var upcoming = new List<UpcomingMilestone>();

        foreach (var kvp in memberStats)
        {
            string pid = kvp.Key;
            var (name, runs, vols, ageGroup, lastSeen) = kvp.Value;
            string profileUrl = $"https://www.parkrun.org.uk/parkrunner/{pid}/";

            // Check upcoming Run milestones
            if (runs > 0)
            {
                var runTiers = ageGroup.StartsWith("J", StringComparison.OrdinalIgnoreCase)
                    ? new[] { 10 }.Concat(OfficialAdultMilestoneTiers)
                    : OfficialAdultMilestoneTiers;

                foreach (int target in runTiers)
                {
                    int diff = target - runs;
                    if (diff >= 1 && diff <= maxRemaining)
                    {
                        var mInfo = EvaluateRunMilestone(target, ageGroup);
                        if (mInfo != null)
                        {
                            upcoming.Add(new UpcomingMilestone
                            {
                                ParkrunnerName = name,
                                ParkrunnerId = pid,
                                MilestoneType = "Run",
                                CurrentCount = runs,
                                TargetMilestone = target,
                                MilestoneTitle = mInfo.Value.Title,
                                MilestoneClub = mInfo.Value.Club,
                                BadgeBgColor = mInfo.Value.BgColor,
                                BadgeTextColor = mInfo.Value.TextColor,
                                LastSeenDate = lastSeen,
                                ProfileUrl = profileUrl
                            });
                        }
                        break;
                    }
                }
            }

            // Check upcoming Volunteer milestones
            if (vols > 0)
            {
                var volTiers = ageGroup.StartsWith("J", StringComparison.OrdinalIgnoreCase)
                    ? new[] { 10 }.Concat(OfficialAdultMilestoneTiers)
                    : OfficialAdultMilestoneTiers;

                foreach (int target in volTiers)
                {
                    int diff = target - vols;
                    if (diff >= 1 && diff <= maxRemaining)
                    {
                        var vInfo = EvaluateVolunteerMilestone(target);
                        if (vInfo != null)
                        {
                            upcoming.Add(new UpcomingMilestone
                            {
                                ParkrunnerName = name,
                                ParkrunnerId = pid,
                                MilestoneType = "Volunteer",
                                CurrentCount = vols,
                                TargetMilestone = target,
                                MilestoneTitle = vInfo.Value.Club,
                                MilestoneClub = vInfo.Value.Club,
                                BadgeBgColor = vInfo.Value.BgColor,
                                BadgeTextColor = vInfo.Value.TextColor,
                                LastSeenDate = lastSeen,
                                ProfileUrl = profileUrl
                            });
                        }
                        break;
                    }
                }
            }
        }

        return upcoming
            .OrderBy(u => u.MilestoneType == "Run" ? 0 : 1)
            .ThenBy(u => u.Remaining)
            .ThenByDescending(u => u.TargetMilestone)
            .ThenBy(u => u.ParkrunnerName)
            .ToList();
    }

    private static string Later(string dateA, string dateB) => string.CompareOrdinal(dateA, dateB) > 0 ? dateA : dateB;

    /// <summary>
    /// Volunteer milestones already shown in a report for an earlier date. Re-running the same
    /// date is not affected, so it shows the same milestones again.
    /// </summary>
    private HashSet<(string ParkrunnerId, int Tier)> GetVolunteerTiersCelebratedBefore(string eventDate)
    {
        try
        {
            return LoadMilestonesStore()
                .Where(m => m.MilestoneType == "Volunteer" && string.CompareOrdinal(m.EventDate, eventDate) < 0)
                .Select(m => (m.ParkrunnerId, m.MilestoneCount))
                .ToHashSet();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Warning] Failed to read earlier milestones from store: {ex.Message}");
            return new HashSet<(string, int)>();
        }
    }

    private List<ParkrunMilestone> LoadMilestonesStore()
    {
        if (!File.Exists(_milestonesStorePath)) return new List<ParkrunMilestone>();

        string json = File.ReadAllText(_milestonesStorePath);
        return JsonSerializer.Deserialize<List<ParkrunMilestone>>(json) ?? new List<ParkrunMilestone>();
    }

    private void SaveToMilestonesStore(List<ParkrunMilestone> newMilestones)
    {
        if (newMilestones == null || newMilestones.Count == 0) return;

        try
        {
            var existing = LoadMilestonesStore();

            bool addedAny = false;
            foreach (var m in newMilestones)
            {
                // Check if already in store (same date, runner id, count, and type)
                if (!existing.Any(e => e.EventDate == m.EventDate && e.ParkrunnerId == m.ParkrunnerId && e.MilestoneCount == m.MilestoneCount && e.MilestoneType == m.MilestoneType))
                {
                    existing.Add(m);
                    addedAny = true;
                }
            }

            if (addedAny)
            {
                string? dir = Path.GetDirectoryName(_milestonesStorePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string outJson = JsonSerializer.Serialize(existing, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_milestonesStorePath, outJson);

                // Synchronize with project directory if running from bin
                string projectDataDir = Path.Combine(Directory.GetCurrentDirectory(), "data", "milestones.json");
                if (File.Exists(projectDataDir) && !string.Equals(Path.GetFullPath(projectDataDir), Path.GetFullPath(_milestonesStorePath), StringComparison.OrdinalIgnoreCase))
                {
                    File.WriteAllText(projectDataDir, outJson);
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Warning] Failed to save milestones to store: {ex.Message}");
        }
    }
}
