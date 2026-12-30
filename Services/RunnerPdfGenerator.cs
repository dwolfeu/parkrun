using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ParkrunScraper.Models;

namespace ParkrunScraper.Services;

/// <summary>
/// Renders the single-runner PDF: the runner's own record, then the people they've run
/// with, then the complete run history.
/// </summary>
public static class RunnerPdfGenerator
{
    private const int MaxEventRows = 10;

    static RunnerPdfGenerator()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public static void GeneratePdf(RunnerReport report, string outputPath)
    {
        string fullPath = ParkrunScraperService.ResolvePath(outputPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        BuildDocument(report).GeneratePdf(fullPath);
        Console.WriteLine($"[Success] Generated PDF report at: {fullPath}");
    }

    public static Document BuildDocument(RunnerReport report)
    {
        var profile = report.Profile;
        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.MarginHorizontal(18);
            page.MarginVertical(15);
            page.PageColor(Colors.White);
            page.DefaultTextStyle(x => x.FontSize(9).FontColor(Colors.Grey.Darken3));

            page.Header().Element(c => Header(c, profile));
            page.Content().PaddingTop(6).Column(col =>
            {
                col.Spacing(10);
                if (!report.IsComplete) col.Item().Element(c => IncompleteNotice(c, report));

                if (profile.Runs.Count > 0)
                {
                    col.Item().Element(c => RunningTiles(c, profile));
                    col.Item().Element(c => FinishTimes(c, profile));
                    col.Item().Row(row =>
                    {
                        row.Spacing(12);
                        row.RelativeItem().Element(c => YearTable(c, profile));
                        row.RelativeItem().Element(c => EventTable(c, profile));
                    });
                }
                col.Item().Row(row =>
                {
                    row.Spacing(12);
                    row.RelativeItem().Column(left =>
                    {
                        left.Spacing(10);
                        left.Item().Element(c => Milestones(c, profile));
                        if (profile.FreedomRuns.Count + profile.NotParkrunWeeks.Count > 0) left.Item().Element(c => SelfLoggedRuns(c, profile));
                    });
                    row.RelativeItem().Element(c => Volunteering(c, report));
                });

                if (report.AnalysedRuns > 0)
                {
                    col.Item().ShowEntire().Element(c => CrowdSection(c, report));
                    col.Item().ShowEntire().Element(c => Highlights(c, profile));
                    col.Item().ShowEntire().Element(c => FamiliarFaces(c, report));
                    col.Item().ShowEntire().Row(row =>
                    {
                        row.Spacing(12);
                        row.RelativeItem().Element(c => CloseFinishers(c, report));
                        row.RelativeItem().Element(c => FrequentVolunteers(c, report));
                    });
                }

                if (profile.Runs.Count > 0) col.Item().EnsureSpace(90).Element(c => RunHistory(c, profile));
            });
            page.Footer().Element(Footer);
        }));
    }

    // ---------------------------------------------------------------- Page furniture

    private static void Header(IContainer container, RunnerProfile profile) => container.Column(column =>
    {
        column.Item().Row(row =>
        {
            row.RelativeItem().Column(c =>
            {
                c.Item().Hyperlink(profile.ProfileUrl).Text(profile.Name).FontSize(17).Bold().FontColor(Colors.Indigo.Darken3);
                c.Item().PaddingTop(1).Text("Parkrun Runner Report").FontSize(10.5f).FontColor(Colors.Grey.Darken1);
            });
            row.AutoItem().Column(c =>
            {
                string category = profile.AgeCategory.Length > 0 ? $"  |  {profile.AgeCategory}" : "";
                c.Item().AlignRight().Text($"A{profile.Id}{category}").FontSize(9.5f).Bold();
                c.Item().AlignRight().Text($"Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC").FontSize(8).FontColor(Colors.Grey.Medium);
            });
        });
        column.Item().PaddingTop(4).LineHorizontal(1).LineColor(Colors.Grey.Lighten2);
    });

    private static void Footer(IContainer container) => container.Column(footer =>
    {
        footer.Item().LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten2);
        footer.Item().PaddingTop(4).AlignRight().Text(text =>
        {
            text.DefaultTextStyle(x => x.FontSize(7.5f).FontColor(Colors.Grey.Medium));
            text.Span("Page ");
            text.CurrentPageNumber().Bold();
            text.Span(" of ");
            text.TotalPages().Bold();
        });
    });

    private static void IncompleteNotice(IContainer container, RunnerReport report) =>
        container.Background(Colors.Amber.Lighten5).Border(1).BorderColor(Colors.Amber.Lighten2).Padding(6).Text(t =>
        {
            t.Span($"Incomplete: based on {report.AnalysedRuns:N0} of {report.Profile.Runs.Count:N0} event results. ").Bold().FontColor(Colors.Amber.Darken4);
            t.Span("The rest couldn't be downloaded, so the counts of other people are too low. Run the same command again to fill the gaps.");
        });

    // ---------------------------------------------------------------- The runner's own record

    private static void RunningTiles(IContainer container, RunnerProfile profile)
    {
        var runs = profile.Runs;
        var timed = runs.Where(r => r.Time != null).ToList();
        var fastest = timed.MinBy(r => r.Time);
        var bestGrade = runs.Where(r => r.AgeGrade != null).MaxBy(r => r.AgeGrade);

        container.Row(row =>
        {
            row.Spacing(8);
            Tile(row, "Finishes", $"{profile.TotalRuns:N0}", $"since {ShortDate(runs[^1].Date)}", Indigo);
            Tile(row, "Different locations", $"{runs.Select(r => r.EventName).Distinct().Count():N0}", "", Teal);
            Tile(row, "Fastest", Time(fastest?.Time), fastest == null ? "" : $"{fastest.EventName}, {ShortDate(fastest.Date)}", Orange);
            Tile(row, "Average", timed.Count == 0 ? "-" : Time(Average(timed.Select(r => r.Time!.Value))),
                timed.Count == 0 ? "" : $"slowest {Time(timed.Max(r => r.Time))}", Orange);
            Tile(row, "Best age grade", bestGrade == null ? "-" : $"{bestGrade.AgeGrade:0.00}%", 
                bestGrade == null ? "" : (bestGrade.AgeCategory.Length > 0 ? $"{bestGrade.AgeCategory}, " : "") + ShortDate(bestGrade.Date), Orange);
        });
    }

    private static void FinishTimes(IContainer container, RunnerProfile profile)
    {
        byte[]? chart = ParkrunChartGenerator.GenerateFinishTimeChart(profile.Runs);
        if (chart == null) return;

        bool hasTrend = ParkrunChartGenerator.ShowsTrendLine(profile.Runs.Count(r => r.Time != null));
        container.ShowEntire().Column(col =>
        {
            col.Item().Row(row =>
            {
                row.RelativeItem().Element(c => SectionTitle(c, "Finish Times", "Lower is faster", Colors.Indigo.Darken3));
                if (!hasTrend) return;
                row.AutoItem().AlignBottom().Text(t =>
                {
                    t.DefaultTextStyle(x => x.FontSize(8));
                    t.Span("● ").FontColor("#9FA8DA");
                    t.Span("One run     ");
                    t.Span("▬ ").FontColor("#00796B");
                    t.Span($"Average of last {ParkrunChartGenerator.TrendWindow} runs");
                });
            });
            col.Item().PaddingTop(3).Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3).Image(chart).FitWidth();
        });
    }

    private static void YearTable(IContainer container, RunnerProfile profile) => container.Column(col =>
    {
        col.Item().Element(c => SectionTitle(c, "Annual Summary", "", Colors.Indigo.Darken3));
        col.Item().PaddingTop(3).Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(0.8f); c.RelativeColumn(0.7f); c.RelativeColumn(1.1f); c.RelativeColumn(1.1f); c.RelativeColumn(1.5f); });
            table.Header(h => HeaderCells(h, Colors.Indigo.Darken3, 1, "Year", "Runs", "Best time", "Average", "Best age grade"));
            int i = 0;
            foreach (var year in profile.Runs.GroupBy(r => r.Date.Year).OrderByDescending(g => g.Key))
            {
                string bg = Stripe(i++);
                var times = year.Where(r => r.Time != null).Select(r => r.Time!.Value).ToList();
                Cell(table, bg).Text($"{year.Key}").SemiBold();
                Cell(table, bg).AlignRight().Text($"{year.Count()}");
                Cell(table, bg).AlignRight().Text(times.Count == 0 ? "-" : Time(times.Min())).SemiBold();
                Cell(table, bg).AlignRight().Text(times.Count == 0 ? "-" : Time(Average(times)));
                Cell(table, bg).AlignRight().Text(year.Max(r => r.AgeGrade) is { } ag ? $"{ag:0.00}%" : "-");
            }
        });
    });

    private static void EventTable(IContainer container, RunnerProfile profile)
    {
        var events = profile.Runs.GroupBy(r => r.EventName)
            .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(r => r.Date)).ToList();

        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, "Locations", events.Count > MaxEventRows ? $"Top {MaxEventRows} of {events.Count}" : "", Colors.Teal.Darken3));
            col.Item().PaddingTop(3).Table(table =>
            {
                table.ColumnsDefinition(c => { c.RelativeColumn(3); c.ConstantColumn(34); c.ConstantColumn(46); c.ConstantColumn(62); });
                table.Header(h => HeaderCells(h, Colors.Teal.Darken3, 1, "Location", "Runs", "Best", "Last run"));
                int i = 0;
                foreach (var ev in events.Take(MaxEventRows))
                {
                    string bg = Stripe(i++);
                    Cell(table, bg).Text(ev.Key).SemiBold();
                    Cell(table, bg).AlignRight().Text($"{ev.Count()}");
                    Cell(table, bg).AlignRight().Text(Time(ev.Min(r => r.Time)));
                    Cell(table, bg).AlignRight().Text(ShortDate(ev.Max(r => r.Date)));
                }
            });
        });
    }

    private static void Milestones(IContainer container, RunnerProfile profile)
    {
        // Dates can only be worked out if every run is listed.
        var reached = profile.Runs.Count == profile.TotalRuns
            ? profile.Runs
                .Where(r => r.RunIndex >= 25)
                .Select(r => (Run: r, Info: ParkrunMilestoneService.EvaluateRunMilestone(r.RunIndex, "")))
                .Where(x => x.Info != null).Reverse().ToList()
            : new();

        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, "Milestones", "", Colors.Pink.Darken3));
            foreach (var (run, info) in reached)
            {
                col.Item().PaddingTop(3).Row(row =>
                {
                    row.Spacing(6);
                    row.ConstantItem(76).Background(info!.Value.BgColor).PaddingVertical(1.5f).AlignCenter()
                        .Text(info.Value.Title).FontSize(8).Bold().FontColor(info.Value.TextColor);
                    row.RelativeItem().AlignMiddle().Text($"{run.EventName}, {ShortDate(run.Date)}");
                });
            }

            bool isJunior = profile.AgeCategory.StartsWith('J');
            string? nextRun = NextMilestone(profile.TotalRuns, isJunior, "run");
            if (nextRun != null) col.Item().PaddingTop(4).Text(nextRun);
            string? nextCredit = profile.VolunteerCredits > 0 ? NextMilestone(profile.VolunteerCredits, false, "volunteer credit") : null;
            if (nextCredit != null) col.Item().PaddingTop(2).Text(nextCredit);
        });
    }

    /// <summary>Runs the runner logged themselves, which parkrun doesn't count as parkruns.</summary>
    private static void SelfLoggedRuns(IContainer container, RunnerProfile profile) => container.Column(col =>
    {
        col.Item().Element(c => SectionTitle(c, "Freedom & (not)parkruns", "Self-logged, not in the totals", Colors.Teal.Darken3));

        if (profile.FreedomRuns.Count > 0)
        {
            var fastest = profile.FreedomRuns.Where(r => r.Time != null).MinBy(r => r.Time);
            col.Item().PaddingTop(3).Text(t =>
            {
                t.Span(Plural(profile.FreedomRuns.Count, "freedom parkrun")).Bold();
                t.Span($", latest on {ShortDate(profile.FreedomRuns.Max(r => r.Date))}.");
                if (fastest != null) t.Span($" Fastest: {Time(fastest.Time)} ({fastest.Location}, {ShortDate(fastest.Date)}).");
            });
        }

        if (profile.NotParkrunWeeks.Count > 0)
        {
            var weeks = profile.NotParkrunWeeks;
            col.Item().PaddingTop(3).Text(t =>
            {
                t.Span(Plural(weeks.Sum(w => w.Runs), "(not)parkrun")).Bold();
                t.Span($" in {Plural(weeks.Count, "week")}, {ShortDate(weeks.Min(w => w.Start))} to {ShortDate(weeks.Max(w => w.End))}.");
                if (weeks.Min(w => w.BestTime) is { } best) t.Span($" Fastest: {Time(best)}.");
            });
        }
    });

    private static string? NextMilestone(int current, bool isJunior, string unit)
    {
        var tiers = isJunior ? ParkrunMilestoneService.OfficialAdultMilestoneTiers.Prepend(10) : ParkrunMilestoneService.OfficialAdultMilestoneTiers;
        int next = tiers.FirstOrDefault(t => t > current);
        if (next == 0) return null;
        int toGo = next - current;
        return $"Next: {next} {unit}s ({toGo} to go)";
    }

    private static void Volunteering(IContainer container, RunnerReport report)
    {
        var profile = report.Profile;
        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, "Volunteering", "", Colors.Purple.Darken3));
            if (!profile.HasVolunteerData)
            {
                col.Item().PaddingTop(3).Text("The volunteer summary couldn't be downloaded.");
                return;
            }
            if (profile.VolunteerCredits == 0)
            {
                col.Item().PaddingTop(3).Text("No volunteer credits yet.");
                return;
            }

            string badge = ParkrunVolunteerService.GetHighestMilestoneFromCredits(profile.VolunteerCredits);
            col.Item().PaddingTop(3).Text(t =>
            {
                t.Span(Plural(profile.VolunteerCredits, "credit")).Bold().FontColor(Colors.Purple.Darken3);
                if (badge != "-") t.Span($" ({badge} club)");
            });
            col.Item().PaddingTop(3).Table(table =>
            {
                table.ColumnsDefinition(c => { c.RelativeColumn(); c.ConstantColumn(58); });
                table.Header(h => HeaderCells(h, Colors.Purple.Darken3, 1, "Role", "Occasions"));
                int i = 0;
                foreach (var (role, occasions) in profile.VolunteerRoles)
                {
                    string bg = Stripe(i++);
                    Cell(table, bg).Text(role);
                    Cell(table, bg).AlignRight().Text($"{occasions}").SemiBold();
                }
            });

            int onRoster = profile.Runs.Count(r => r.OwnVolunteerRoles.Count > 0);
            string rosterText = onRoster == 0
                ? ""
                : $"On the volunteer roster at {Plural(onRoster, "event")} they also ran (marked V in the run history). ";
            col.Item().PaddingTop(3).Text(rosterText + "Parkrun profiles don't say when or where credits were earned, so events with volunteering but no run aren't included in this report.")
                .FontSize(7.5f).FontColor(Colors.Grey.Darken1);
        });
    }

    // ---------------------------------------------------------------- Other people

    private static void CrowdSection(IContainer container, RunnerReport report) => container.Column(col =>
    {
        col.Item().Element(c => SectionTitle(c, "People at These Parkruns",
            $"Everyone else at {Plural(report.AnalysedRuns, "run")}. Each person counts once, however often they appear.", Colors.Indigo.Darken3));

        col.Item().PaddingTop(4).Row(row =>
        {
            row.Spacing(8);
            Tile(row, "Unique people", $"{report.UniquePeople:N0}", "finishers and volunteers combined", Indigo);
            Tile(row, "Unique finishers", $"{report.UniqueFinishers:N0}", "without unknown runners", Teal);
            Tile(row, "Unique volunteers", $"{report.UniqueVolunteers:N0}", "", Purple);
            Tile(row, "Seen as both", $"{report.UniqueBoth:N0}", "not always on the same day", Orange);
        });
        col.Item().PaddingTop(6).Text(t =>
        {
            t.Span("In total: ").Bold();
            t.Span($"{Plural(report.OtherFinishes, "finish", "finishes")} ({report.UnknownFinishes:N0} by unknown runners), "
                + $"{Plural(report.VolunteerAppearances, "volunteer appearance")}, {Plural(report.CrowdPbs, "PB")}, "
                + $"{Plural(report.CrowdFirstTimers, "first visit")} to an event and {Plural(report.ClubsRepresented, "club")}. "
                + $"Combined running time: {Duration(report.CombinedTime)}.");
        });
    });

    private static void Highlights(IContainer container, RunnerProfile profile)
    {
        var runs = profile.Runs.Where(r => r.HasEventData).ToList();
        var lines = new List<(string Label, string Value)>();
        void Add(string label, RunnerRun? run, Func<RunnerRun, string> value)
        {
            if (run != null) lines.Add((label, $"{value(run)} – {run.EventName}, {ShortDate(run.Date)}"));
        }

        Add("Best placing in the field", runs.MaxBy(r => r.AheadOfPercent ?? -1), r => $"{r.Position} of {r.Finishers}, ahead of {r.AheadOfPercent:0}%");
        Add("Best age-category placing", runs.Where(r => r.AgeGroupPosition != null && r.AgeGroupTotal > 1).OrderBy(r => r.AgeGroupPosition).ThenByDescending(r => r.AgeGroupTotal).FirstOrDefault(),
            r => $"{r.AgeGroupPosition} of {r.AgeGroupTotal}");
        Add("Best against the median time", runs.Where(r => r.GapToMedian != null).MinBy(r => r.GapToMedian), r => Gap(r.GapToMedian));
        if (runs.Count > 1)
        {
            Add("Biggest field", runs.MaxBy(r => r.Finishers), r => Plural(r.Finishers, "finisher"));
            Add("Smallest field", runs.MinBy(r => r.Finishers), r => Plural(r.Finishers, "finisher"));
        }

        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, "Highlights", "", Colors.Orange.Darken3));
            col.Item().PaddingTop(3).Table(table =>
            {
                table.ColumnsDefinition(c => { c.RelativeColumn(1); c.RelativeColumn(2.6f); });
                for (int i = 0; i < lines.Count; i++)
                {
                    Cell(table, Stripe(i)).Text(lines[i].Label);
                    Cell(table, Stripe(i)).Text(lines[i].Value).SemiBold();
                }
            });
        });
    }

    private static void FamiliarFaces(IContainer container, RunnerReport report) => container.Column(col =>
    {
        col.Item().Element(c => SectionTitle(c, "Familiar Faces", "Most runs finished together", Colors.Indigo.Darken3));
        if (report.FamiliarFaces.Count == 0)
        {
            col.Item().PaddingTop(3).Text("Nobody has finished more than one of these runs yet.");
            return;
        }

        string firstName = report.Profile.Name.Split(' ')[0];
        col.Item().PaddingTop(3).Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(1.2f); c.RelativeColumn(1.6f); c.RelativeColumn(1.6f); c.RelativeColumn(1.2f); c.RelativeColumn(1.4f); });
            table.Header(h => HeaderCells(h, Colors.Indigo.Darken3, 1, "Parkrunner", "Runs together", $"{firstName} ahead", $"{firstName} behind", "Volunteered", "Last seen"));
            for (int i = 0; i < report.FamiliarFaces.Count; i++)
            {
                var p = report.FamiliarFaces[i];
                string bg = Stripe(i);
                PersonCell(table, bg, p);
                Cell(table, bg).AlignRight().Text($"{p.SharedRuns}").Bold();
                Cell(table, bg).AlignRight().Text($"{p.RunnerAhead}");
                Cell(table, bg).AlignRight().Text($"{p.RunnerBehind}");
                Cell(table, bg).AlignRight().Text($"{p.TimesVolunteered}");
                Cell(table, bg).AlignRight().Text(ShortDate(p.LastSeen));
            }
        });
    });

    private static void CloseFinishers(IContainer container, RunnerReport report) => container.Column(col =>
    {
        col.Item().Element(c => SectionTitle(c, "Close Finishes", $"Within {RunnerStatsBuilder.CloseFinishSeconds} seconds of each other", Colors.Teal.Darken3));
        if (report.CloseFinishers.Count == 0)
        {
            col.Item().PaddingTop(3).Text("None yet.");
            return;
        }
        col.Item().PaddingTop(3).Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(1); c.RelativeColumn(1.6f); });
            table.Header(h => HeaderCells(h, Colors.Teal.Darken3, 1, "Parkrunner", "Close", "Runs together"));
            for (int i = 0; i < report.CloseFinishers.Count; i++)
            {
                var p = report.CloseFinishers[i];
                string bg = Stripe(i);
                PersonCell(table, bg, p);
                Cell(table, bg).AlignRight().Text($"{p.CloseFinishes}").Bold();
                Cell(table, bg).AlignRight().Text($"{p.SharedRuns}");
            }
        });
    });

    private static void FrequentVolunteers(IContainer container, RunnerReport report) => container.Column(col =>
    {
        col.Item().Element(c => SectionTitle(c, "Most-Seen Volunteers", "Made these runs possible", Colors.Purple.Darken3));
        if (report.FrequentVolunteers.Count == 0)
        {
            col.Item().PaddingTop(3).Text("Nobody has volunteered at more than one of these runs yet.");
            return;
        }
        col.Item().PaddingTop(3).Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(1.4f); c.RelativeColumn(1.4f); });
            table.Header(h => HeaderCells(h, Colors.Purple.Darken3, 1, "Volunteer", "Times", "Last seen"));
            for (int i = 0; i < report.FrequentVolunteers.Count; i++)
            {
                var p = report.FrequentVolunteers[i];
                string bg = Stripe(i);
                PersonCell(table, bg, p);
                Cell(table, bg).AlignRight().Text($"{p.TimesVolunteered}").Bold();
                Cell(table, bg).AlignRight().Text(ShortDate(p.LastSeen));
            }
        });
    });

    // ---------------------------------------------------------------- Run history

    private static void RunHistory(IContainer container, RunnerProfile profile) => container.Column(col =>
    {
        col.Item().Element(c => SectionTitle(c, "Run History", "Median = gap to the middle finisher (minus is faster). Category = age category on the day; In cat. = place in it. V = also volunteered.", Colors.Indigo.Darken3));
        col.Item().PaddingTop(3).Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                c.ConstantColumn(28);  // No.
                c.ConstantColumn(58);  // Date
                c.RelativeColumn();    // Event
                c.ConstantColumn(40);  // Time
                c.ConstantColumn(40);  // Median
                c.ConstantColumn(54);  // Place
                c.ConstantColumn(36);  // Ahead of
                c.ConstantColumn(50);  // Gender
                c.ConstantColumn(46);  // Category
                c.ConstantColumn(38);  // Place in category
                c.ConstantColumn(42);  // Age grade
            });
            table.Header(h => HeaderCells(h, Colors.Indigo.Darken3, 3, "No.", "Date", "Event", "Time", "Median", "Place", "Ahead", "Gender", "Category", "In cat.", "Age gr."));

            for (int i = 0; i < profile.Runs.Count; i++)
            {
                var r = profile.Runs[i];
                string bg = Stripe(i);
                Cell(table, bg).Text($"{r.RunIndex}").FontColor(Colors.Grey.Darken1);
                Cell(table, bg).Text(ShortDate(r.Date));
                var eventCell = Cell(table, bg);
                if (r.ResultUrl.Length > 0) eventCell = eventCell.Hyperlink(r.ResultUrl);
                eventCell.Text(t =>
                {
                    t.Span(r.EventName).SemiBold().FontColor(Colors.Indigo.Darken4);
                    t.Span($" #{r.EventNumber}").FontColor(Colors.Grey.Darken1);
                    if (r.IsPb) t.Span("  PB").Bold().FontColor(Colors.Green.Darken3);
                    if (r.OwnVolunteerRoles.Count > 0) t.Span("  V").Bold().FontColor(Colors.Purple.Darken2);
                });
                Cell(table, bg).AlignRight().Text(Time(r.Time)).SemiBold();
                Cell(table, bg).AlignRight().Text(Gap(r.GapToMedian));
                Cell(table, bg).AlignRight().Text(r.HasEventData ? $"{r.Position}/{r.Finishers}" : $"{r.Position}");
                Cell(table, bg).AlignRight().Text(r.AheadOfPercent is { } pct ? $"{pct:0}%" : "-");
                Cell(table, bg).AlignRight().Text(r.GenderPosition == null ? "-" : $"{r.GenderPosition}/{r.GenderTotal}");
                Cell(table, bg).AlignRight().Text(r.AgeCategory.Length > 0 ? r.AgeCategory : "-");
                Cell(table, bg).AlignRight().Text(r.AgeGroupPosition == null ? "-" : $"{r.AgeGroupPosition}/{r.AgeGroupTotal}");
                Cell(table, bg).AlignRight().Text(r.AgeGrade == null ? "-" : $"{r.AgeGrade:0.00}%");
            }
        });
    });

    // ---------------------------------------------------------------- Building blocks

    private sealed record Palette(string Background, string Border, string Label, string Value);
    private static readonly Palette Indigo = new(Colors.Indigo.Lighten5, Colors.Indigo.Lighten3, Colors.Indigo.Darken2, Colors.Indigo.Darken4);
    private static readonly Palette Teal = new(Colors.Teal.Lighten5, Colors.Teal.Lighten3, Colors.Teal.Darken2, Colors.Teal.Darken4);
    private static readonly Palette Orange = new(Colors.Orange.Lighten5, Colors.Orange.Lighten3, Colors.Orange.Darken2, Colors.Orange.Darken4);
    private static readonly Palette Purple = new(Colors.Purple.Lighten5, Colors.Purple.Lighten3, Colors.Purple.Darken2, Colors.Purple.Darken4);

    private static void Tile(RowDescriptor row, string label, string value, string note, Palette palette) =>
        row.RelativeItem().Background(palette.Background).Border(1).BorderColor(palette.Border).Padding(5).Column(c =>
        {
            c.Item().Text(label).FontSize(7.5f).SemiBold().FontColor(palette.Label);
            c.Item().Text(value).FontSize(14).Bold().FontColor(palette.Value);
            if (note.Length > 0) c.Item().Text(note).FontSize(7.5f).FontColor(palette.Label);
        });

    private static void SectionTitle(IContainer container, string title, string note, string color) => container.Text(t =>
    {
        t.Span(title).FontSize(11.5f).Bold().FontColor(color);
        if (note.Length > 0) t.Span($"   {note}").FontSize(8).FontColor(Colors.Grey.Darken1);
    });

    /// <summary>Column headings; the first <paramref name="leftAligned"/> are left-aligned, the rest right-aligned like their numbers.</summary>
    private static void HeaderCells(TableCellDescriptor header, string color, int leftAligned, params string[] titles)
    {
        for (int i = 0; i < titles.Length; i++)
        {
            var cell = header.Cell().Background(color).PaddingVertical(2.5f).PaddingHorizontal(3);
            if (i >= leftAligned) cell = cell.AlignRight();
            cell.Text(titles[i]).FontSize(8.5f).Bold().FontColor(Colors.White);
        }
    }

    private static IContainer Cell(TableDescriptor table, string background) =>
        table.Cell().Background(background).PaddingVertical(1.8f).PaddingHorizontal(3);

    private static void PersonCell(TableDescriptor table, string background, RunnerEncounter person) =>
        Cell(table, background).Hyperlink(person.ProfileUrl).Text(person.Name).SemiBold().FontColor(Colors.Indigo.Darken4);

    private static string Stripe(int index) => index % 2 == 0 ? Colors.White : Colors.Grey.Lighten4;

    private static string ShortDate(DateTime date) => date.ToString("yyyy-MM-dd");

    /// <summary>Mean, rounded to the nearest second as parkrun does.</summary>
    private static TimeSpan Average(IEnumerable<TimeSpan> times) => TimeSpan.FromSeconds(Math.Round(times.Average(t => t.TotalSeconds)));

    private static string Time(TimeSpan? time) => time is not { } t ? "-"
        : t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    private static string Gap(TimeSpan? gap) => gap is not { } g ? "-" : (g < TimeSpan.Zero ? "-" : "+") + Time(g.Duration());

    private static string Duration(TimeSpan t) => t.TotalDays >= 1 ? $"{Plural((int)t.TotalDays, "day")} {Plural(t.Hours, "hour")}" : $"{Plural(t.Hours, "hour")} {Plural(t.Minutes, "minute")}";

    private static string Plural(int count, string singular, string? plural = null) => $"{count:N0} {(count == 1 ? singular : plural ?? singular + "s")}";
}
