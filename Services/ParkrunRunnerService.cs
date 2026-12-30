using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using HtmlAgilityPack;
using ParkrunScraper.Models;

namespace ParkrunScraper.Services;

/// <summary>
/// Builds the report for a single parkrunner: reads their two profile pages, then the
/// results page of every event they ran. Event pages use the same
/// <c>data/events_&lt;date&gt;/</c> cache as the club report, so either mode benefits from
/// pages the other has already downloaded.
/// </summary>
public class ParkrunRunnerService
{
    /// <summary>
    /// Stop asking a host after this many failures in a row. Each blocked event costs three
    /// spaced-out requests, so pushing on through hundreds of them would take hours and
    /// only keep the WAF block alive.
    /// </summary>
    private const int MaxConsecutiveBlocks = 5;

    private readonly HttpClient _httpClient;
    private readonly string _dataDir;

    public ParkrunRunnerService(HttpClient httpClient, string? dataDir = null)
    {
        _httpClient = httpClient;
        _dataDir = dataDir ?? Path.Combine(Directory.GetCurrentDirectory(), "data");
        Directory.CreateDirectory(_dataDir);
    }

    /// <summary>Accepts "12661710", "A12661710" or a profile URL. Returns null for anything else.</summary>
    // 12661710 is the author's own parkrun ID, used as the example on purpose.
    public static string? ParseRunnerId(string input)
    {
        input = input.Trim();
        var m = Regex.Match(input, @"^[Aa]?(\d+)$");
        if (!m.Success) m = Regex.Match(input, @"^(?:https?://)?[a-z.]*parkrun\.[a-z.]+/(?:[^/]+/)?parkrunner/(\d+)(?:[/?#].*)?$", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    public async Task<RunnerReport> BuildReportAsync(string runnerId)
    {
        var profile = await GetProfileAsync(runnerId);
        Console.WriteLine($"\nParkrunner:                      {profile.Name} (A{profile.Id})");
        Console.WriteLine($"Total parkruns:                  {profile.TotalRuns:N0}");
        if (profile.Runs.Count != profile.TotalRuns)
        {
            Console.WriteLine($"[Warning] The profile says {profile.TotalRuns} parkruns but lists {profile.Runs.Count}; the report covers the listed ones.");
        }

        var builder = new RunnerStatsBuilder(profile);
        await AddEventsAsync(profile, builder);
        return builder.Build();
    }

    private async Task<RunnerProfile> GetProfileAsync(string id)
    {
        string baseUrl = $"https://www.parkrun.org.uk/parkrunner/{id}/";
        bool IsThisProfile(string html) => html.Contains($"(A{id})", StringComparison.Ordinal);

        string? allHtml = await ParkrunFetchHelper.GetFreshHtmlAsync(
            _httpClient, "All results", baseUrl + "all/", Path.Combine(_dataDir, $"runner_{id}_all.html"), IsThisProfile);
        if (allHtml == null)
        {
            throw new InvalidOperationException($"Could not get the results list for parkrunner {id}. Check the ID, or try again later if parkrun is blocking requests.");
        }

        string? summaryHtml = await ParkrunFetchHelper.GetFreshHtmlAsync(
            _httpClient, "Profile summary", baseUrl, Path.Combine(_dataDir, $"runner_{id}.html"), IsThisProfile);
        if (summaryHtml == null)
        {
            Console.WriteLine("[Warning] Continuing without the volunteer summary and any freedom or (not)parkruns.");
        }

        return ParseProfile(id, allHtml, summaryHtml);
    }

    public static RunnerProfile ParseProfile(string id, string allHtml, string? summaryHtml)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(allHtml);
        var root = doc.DocumentNode;

        var profile = new RunnerProfile { Id = id };
        string heading = Clean(root.SelectSingleNode("//h2"));
        profile.Name = Regex.Replace(heading, @"\s*\(A\d+\)\s*$", "");

        string pageText = Clean(root);
        profile.AgeCategory = Regex.Match(pageText, @"age category was\s+([A-Z]+[\d\-+]*)").Groups[1].Value;

        var table = root.SelectNodes("//table")?.FirstOrDefault(t => t.SelectNodes(".//th")?.Any(th => Clean(th) == "Run Number") == true);
        foreach (var row in table?.SelectNodes(".//tr[td]") ?? Enumerable.Empty<HtmlNode>())
        {
            var cells = row.SelectNodes("td");
            if (cells.Count < 7) continue;

            string url = HtmlEntity.DeEntitize(cells[2].SelectSingleNode(".//a")?.GetAttributeValue("href", "") ?? "");
            if (!DateTime.TryParseExact(Clean(cells[1]), "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;

            profile.Runs.Add(new RunnerRun
            {
                EventName = Clean(cells[0]),
                Date = date,
                EventNumber = Clean(cells[2]),
                ResultUrl = url,
                Position = int.TryParse(Clean(cells[3]), NumberStyles.None, CultureInfo.InvariantCulture, out int pos) ? pos : 0,
                Time = ParkrunEventParser.ParseTime(Clean(cells[4])),
                AgeGrade = double.TryParse(Clean(cells[5]).TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out double ag) ? ag : null,
                IsPb = Clean(cells[6]).Contains("PB", StringComparison.OrdinalIgnoreCase)
            });
        }

        // OrderBy is stable, so reversing first keeps same-day doubles in the order they were run.
        profile.Runs = profile.Runs.AsEnumerable().Reverse().OrderBy(r => r.Date).ToList();
        for (int i = 0; i < profile.Runs.Count; i++) profile.Runs[i].RunIndex = i + 1;
        profile.Runs.Reverse();

        var total = Regex.Match(pageText, @"([\d,]+)\s+parkruns?\b[^.]*?\btotal", RegexOptions.IgnoreCase);
        profile.TotalRuns = total.Success
            ? int.Parse(total.Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture)
            : profile.Runs.Count;

        if (profile.TotalRuns > 0 && profile.Runs.Count == 0)
        {
            throw new InvalidOperationException($"The profile says {profile.TotalRuns} parkruns, but no results could be read from it. parkrun may have changed the page layout.");
        }

        if (summaryHtml != null) ReadSummaryPage(profile, summaryHtml);
        return profile;
    }

    private static void ReadSummaryPage(RunnerProfile profile, string summaryHtml)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(summaryHtml);
        profile.HasVolunteerData = true;

        // Each of these sections is simply absent for people it doesn't apply to.
        foreach (var cells in SectionRows(doc, "volunteer-summary"))
        {
            if (cells.Count < 2 || !int.TryParse(Clean(cells[1]), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out int count)) continue;

            string label = Clean(cells[0]);
            if (label.StartsWith("Total", StringComparison.OrdinalIgnoreCase)) profile.VolunteerCredits = count;
            else profile.VolunteerRoles.Add((label, count));
        }
        profile.VolunteerRoles = profile.VolunteerRoles.OrderByDescending(r => r.Occasions).ThenBy(r => r.Role, StringComparer.Ordinal).ToList();

        foreach (var cells in SectionRows(doc, "freedom-results"))
        {
            if (cells.Count >= 3 && TryReadDate(cells[0], out var date))
            {
                profile.FreedomRuns.Add(new FreedomRun(date, ParkrunEventParser.ParseTime(Clean(cells[1])), Clean(cells[2])));
            }
        }

        foreach (var cells in SectionRows(doc, "notparkrun-results"))
        {
            if (cells.Count >= 5 && TryReadDate(cells[1], out var start) && TryReadDate(cells[2], out var end) &&
                int.TryParse(Clean(cells[3]), NumberStyles.None, CultureInfo.InvariantCulture, out int runs))
            {
                profile.NotParkrunWeeks.Add(new NotParkrunWeek(start, end, runs, ParkrunEventParser.ParseTime(Clean(cells[4]))));
            }
        }
    }

    /// <summary>The cells of each data row in the table that follows the heading with this ID.</summary>
    private static IEnumerable<HtmlNodeCollection> SectionRows(HtmlDocument doc, string headingId) =>
        doc.DocumentNode.SelectSingleNode($"//*[@id='{headingId}']/following::table[1]")?.SelectNodes(".//tr[td]")?.Select(row => row.SelectNodes("td"))
        ?? Enumerable.Empty<HtmlNodeCollection>();

    private static bool TryReadDate(HtmlNode cell, out DateTime date) =>
        DateTime.TryParseExact(Clean(cell), "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private async Task AddEventsAsync(RunnerProfile profile, RunnerStatsBuilder builder)
    {
        var pages = profile.Runs.Select(run =>
        {
            string dir = Path.Combine(_dataDir, $"events_{run.Date:yyyy-MM-dd}");
            var (url, cachePath) = ParkrunFetchHelper.ResolveEvent(dir, run.EventName, run.ResultUrl);
            return (Run: run, Url: url, CachePath: cachePath);
        }).ToList();

        int total = pages.Count;
        int toFetch = pages.Count(p => !File.Exists(p.CachePath));
        Console.WriteLine($"[Info]     Event results: {total} runs — {total - toFetch} already cached, fetching up to {toFetch}.");
        if (toFetch > 0)
        {
            var minimum = TimeSpan.FromMilliseconds((double)ParkrunFetchHelper.RequestDelayMs * toFetch);
            Console.WriteLine($"[Info]     That takes at least {(minimum.TotalMinutes >= 1 ? $"{minimum.TotalMinutes:0} min" : $"{minimum.TotalSeconds:0}s")} at the current spacing. You can stop at any time; re-running picks up where it left off.");
        }

        int fetched = 0, cached = 0, blocked = 0, skipped = 0, index = 0;
        var failuresInARow = new Dictionary<string, int>();
        foreach (var (run, url, cachePath) in pages)
        {
            index++;
            string label = $"{run.EventName} #{run.EventNumber} ({run.Date:yyyy-MM-dd})";
            string host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "";

            if (!File.Exists(cachePath) && failuresInARow.GetValueOrDefault(host) >= MaxConsecutiveBlocks)
            {
                skipped++;
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var (html, outcome) = await ParkrunFetchHelper.GetEventHtmlAsync(_httpClient, label, url, cachePath, index, total);
            switch (outcome)
            {
                case EventFetchOutcome.FromCache:
                    cached++;
                    break;
                case EventFetchOutcome.Downloaded:
                    fetched++;
                    failuresInARow[host] = 0;
                    break;
                default:
                    blocked++;
                    failuresInARow[host] = failuresInARow.GetValueOrDefault(host) + 1;
                    if (failuresInARow[host] == MaxConsecutiveBlocks)
                    {
                        Console.WriteLine($"[Warning] {MaxConsecutiveBlocks} failures in a row from {host} — skipping its remaining uncached events for this run.");
                    }
                    break;
            }
            if (string.IsNullOrEmpty(html)) continue;

            var finishers = ParkrunEventParser.ParseFinishers(html);
            if (finishers.Count == 0)
            {
                Console.WriteLine($"[Warning] No finishers found on the page for {label}; leaving it out. Cached copy: {cachePath}");
                continue;
            }
            builder.AddEvent(run, finishers, ParkrunEventParser.ParseVolunteers(html));
        }

        Console.WriteLine($"[Summary]  Event results: {fetched} downloaded, {cached} from cache, {blocked} failed, {skipped} skipped.");
        if (blocked + skipped > 0)
        {
            Console.WriteLine("[Summary]  Re-run the same command later to fetch only the missing events. See the README on WAF tokens if parkrun keeps blocking.");
        }
    }

    private static string Clean(HtmlNode? node) =>
        node == null ? "" : Regex.Replace(HtmlEntity.DeEntitize(node.InnerText), @"\s+", " ").Trim();
}
