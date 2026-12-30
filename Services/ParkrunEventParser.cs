using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using ParkrunScraper.Models;

namespace ParkrunScraper.Services;

/// <summary>
/// Parses the finisher and volunteer rows of an event results page, so that everything
/// using them reads the markup the same way.
/// </summary>
public static partial class ParkrunEventParser
{
    [GeneratedRegex(@"data-([a-z]+)=(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase)]
    private static partial Regex DataAttribute();

    [GeneratedRegex(@"parkrunner/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ParkrunnerId();

    // The time cell's extra class marks PBs (--pb) and first visits (--ft) in every language.
    [GeneratedRegex(@"Results-table-td--time([^'"">]*)['""][^>]*>\s*<div class=['""]compact['""][^>]*>([^<]*)<", RegexOptions.IgnoreCase)]
    private static partial Regex TimeCell();

    [GeneratedRegex(@"(\d+)\s*/\s*<span class=['""]Results-table--genderCount['""]>(\d+)<", RegexOptions.IgnoreCase)]
    private static partial Regex GenderPosition();

    // Both the gender label and the age-group letters are localised, and the letters even clash
    // (Lithuanian M is female, V is male; Dutch V is female). This CSS class is the same everywhere.
    [GeneratedRegex(@"class=['""]Results-table--([MW])['""]")]
    private static partial Regex GenderClass();

    /// <param name="idFilter">When given, only rows with a matching parkrunner ID are parsed, which is much faster.</param>
    public static List<EventFinisher> ParseFinishers(string html, Func<string, bool>? idFilter = null)
    {
        var finishers = new List<EventFinisher>();
        foreach (string content in Rows(html, "Results-table-row"))
        {
            var id = ParkrunnerId().Match(content);
            if (idFilter != null && !(id.Success && idFilter(id.Groups[1].Value))) continue;

            var data = ReadDataAttributes(content);
            var time = TimeCell().Match(content);
            var gender = GenderPosition().Match(content);

            finishers.Add(new EventFinisher
            {
                Id = id.Success ? id.Groups[1].Value : "",
                Name = data.GetValueOrDefault("name", ""),
                AgeGroup = data.GetValueOrDefault("agegroup", ""),
                Club = data.GetValueOrDefault("club", ""),
                Position = ReadInt(data, "position"),
                Runs = ReadInt(data, "runs"),
                Vols = ReadInt(data, "vols"),
                Achievement = data.GetValueOrDefault("achievement", ""),
                IsPb = time.Groups[1].Value.Contains("--pb", StringComparison.OrdinalIgnoreCase),
                IsFirstTimer = time.Groups[1].Value.Contains("--ft", StringComparison.OrdinalIgnoreCase),
                Time = ParseTime(time.Groups[2].Value),
                Gender = GenderClass().Match(content).Groups[1].Value switch { "M" => 'M', "W" => 'F', _ => '\0' },
                GenderPosition = gender.Success ? int.Parse(gender.Groups[1].Value, CultureInfo.InvariantCulture) : null,
                GenderTotal = gender.Success ? int.Parse(gender.Groups[2].Value, CultureInfo.InvariantCulture) : null
            });
        }
        return finishers;
    }

    public static List<EventVolunteer> ParseVolunteers(string html)
    {
        var volunteers = new List<EventVolunteer>();
        foreach (string content in Rows(html, "Volunteers-table-row"))
        {
            var data = ReadDataAttributes(content);
            var id = ParkrunnerId().Match(content);

            volunteers.Add(new EventVolunteer
            {
                Id = id.Success ? id.Groups[1].Value : "",
                Name = data.GetValueOrDefault("name", ""),
                Club = data.GetValueOrDefault("club", ""),
                Roles = data.GetValueOrDefault("role", "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                Credits = ReadInt(data, "volunteercredits")
            });
        }
        return volunteers;
    }

    /// <summary>Parses parkrun's "25:46", "1:04:24" and "01:04:24" formats; null if blank or malformed.</summary>
    public static TimeSpan? ParseTime(string? text)
    {
        string[] parts = (text ?? "").Trim().Split(':');
        if (parts.Length is < 2 or > 3) return null;

        int seconds = 0;
        foreach (string part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int value)) return null;
            seconds = seconds * 60 + value;
        }
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>
    /// Yields the inside of each table row with exactly this class. A plain text scan, because
    /// a report can read thousands of pages and a regex over each whole page is far slower.
    /// </summary>
    private static IEnumerable<string> Rows(string html, string cssClass)
    {
        const string rowStart = "<tr class=";
        int at = 0;
        while ((at = html.IndexOf(rowStart, at, StringComparison.Ordinal)) >= 0)
        {
            int nameStart = at + rowStart.Length + 1; // skip the quote
            int contentStart = nameStart + cssClass.Length + 1;
            at = nameStart;
            if (contentStart > html.Length ||
                string.CompareOrdinal(html, nameStart, cssClass, 0, cssClass.Length) != 0 ||
                html[contentStart - 1] is not ('"' or '\'')) continue;

            int end = html.IndexOf("</tr>", contentStart, StringComparison.Ordinal);
            if (end < 0) yield break;
            yield return html[contentStart..end];
            at = end;
        }
    }

    /// <summary>Reads the data-* attributes of the row's own tag, HTML-decoded.</summary>
    private static Dictionary<string, string> ReadDataAttributes(string rowContent)
    {
        int firstCell = rowContent.IndexOf("<td", StringComparison.OrdinalIgnoreCase);
        string tag = firstCell >= 0 ? rowContent[..firstCell] : rowContent;

        var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in DataAttribute().Matches(tag))
        {
            string raw = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            data[m.Groups[1].Value] = WebUtility.HtmlDecode(raw).Trim();
        }
        return data;
    }

    private static int ReadInt(Dictionary<string, string> data, string key) =>
        int.TryParse(data.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
}
