using System;
using System.Collections.Generic;
using System.Linq;
using ParkrunScraper.Models;
using ScottPlot;

namespace ParkrunScraper.Services;

public class ParkrunChartGenerator
{
    public static byte[]? GenerateWeeklyTrendChart(List<WeeklyClubSnapshot> history, int width = 520, int height = 170)
    {
        if (history == null || history.Count < 2)
        {
            return null; // Not enough data points to render a meaningful trend chart
        }

        try
        {
            var plot = new Plot();

            // Background & Layout
            plot.FigureBackground.Color = Color.FromHex("#FFFFFF");
            plot.DataBackground.Color = Color.FromHex("#F8F9FA");

            double[] xs = Enumerable.Range(0, history.Count).Select(i => (double)i).ToArray();
            double[] runnerCounts = history.Select(h => (double)h.TotalRunners).ToArray();
            double[] eventCounts = history.Select(h => (double)h.DistinctEvents).ToArray();

            // Line 1: Runners
            var runnerLine = plot.Add.Scatter(xs, runnerCounts);
            runnerLine.Color = Color.FromHex("#283593"); // Deep Indigo
            runnerLine.LineWidth = 2.4f;
            runnerLine.MarkerSize = 6.5f;
            runnerLine.LegendText = "Runners";

            // Line 2: Events
            var eventLine = plot.Add.Scatter(xs, eventCounts);
            eventLine.Color = Color.FromHex("#00796B"); // Deep Teal
            eventLine.LineWidth = 2.4f;
            eventLine.MarkerSize = 6.5f;
            eventLine.LegendText = "Events";

            // Calculate range and generous headroom so numbers never touch or clip the top border
            double maxVal = Math.Max(runnerCounts.Max(), eventCounts.Max());
            double minVal = Math.Min(runnerCounts.Min(), eventCounts.Min());
            double ySpan = Math.Max(12, maxVal - minVal);

            // Generous headroom rounded up to clean multiple
            double rawMaxY = maxVal + Math.Max(12, ySpan * 0.35);
            double maxY = Math.Ceiling(rawMaxY / 5.0) * 5.0;
            if (maxY - maxVal < 10) maxY += 5;

            double rawMinY = Math.Max(0, minVal - Math.Max(4, ySpan * 0.15));
            double minY = Math.Floor(rawMinY / 5.0) * 5.0;

            // Add value markers on data points
            for (int i = 0; i < history.Count; i++)
            {
                double rVal = runnerCounts[i];
                double eVal = eventCounts[i];
                double labelOffset = Math.Max(0.8, ySpan * 0.035);

                var rText = plot.Add.Text($"{history[i].TotalRunners}", xs[i], rVal + labelOffset);
                rText.LabelFontColor = Color.FromHex("#283593");
                rText.LabelBold = true;
                rText.LabelFontSize = 8.5f;
                rText.LabelAlignment = Alignment.LowerCenter;

                // If runner and event counts are very close, position event label below to prevent collision
                bool tooClose = Math.Abs(rVal - eVal) < 3.0;
                double eY = tooClose ? (eVal - labelOffset) : (eVal + labelOffset);
                var eAlign = tooClose ? Alignment.UpperCenter : Alignment.LowerCenter;

                var eText = plot.Add.Text($"{history[i].DistinctEvents}", xs[i], eY);
                eText.LabelFontColor = Color.FromHex("#00796B");
                eText.LabelBold = true;
                eText.LabelFontSize = 8.5f;
                eText.LabelAlignment = eAlign;
            }

            // Format X Axis ticks
            Tick[] ticks = new Tick[history.Count];
            for (int i = 0; i < history.Count; i++)
            {
                string label = history[i].EventDate;
                if (DateTime.TryParse(history[i].EventDate, out var dt))
                {
                    label = dt.ToString("dd MMM");
                }
                ticks[i] = new Tick(i, label);
            }
            plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(ticks);
            plot.Axes.Bottom.TickLabelStyle.FontSize = 7.5f;
            plot.Axes.Bottom.TickLabelStyle.ForeColor = Color.FromHex("#424242");

            plot.Axes.Left.TickLabelStyle.FontSize = 7.5f;
            plot.Axes.Left.TickLabelStyle.ForeColor = Color.FromHex("#757575");

            // Expand Y limits with generous top headroom
            plot.Axes.SetLimitsY(minY, maxY);
            plot.Axes.SetLimitsX(-0.5, history.Count - 0.5);

            // Hide in-plot legend so it does not obstruct any lines/numbers
            plot.HideLegend();

            return plot.GetImageBytes(width, height, ImageFormat.Png);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Warning] Failed to generate trend chart: {ex.Message}");
            return null;
        }
    }

    /// <summary>Runs averaged by the trend line in <see cref="GenerateFinishTimeChart"/>.</summary>
    public const int TrendWindow = 10;
    private const int MaxTrendGapDays = 180;

    /// <summary>The trend line needs enough runs to say more than the dots already do.</summary>
    public static bool ShowsTrendLine(int timedRuns) => timedRuns >= 2 * TrendWindow;

    /// <summary>One dot per run over time, plus a rolling average once there are enough runs.</summary>
    public static byte[]? GenerateFinishTimeChart(IEnumerable<RunnerRun> runs, int width = 1120, int height = 340)
    {
        var timed = runs.Where(r => r.Time != null).OrderBy(r => r.RunIndex).ToList();
        if (timed.Count < 2) return null;

        try
        {
            var plot = new Plot();
            plot.FigureBackground.Color = Color.FromHex("#FFFFFF");
            plot.DataBackground.Color = Color.FromHex("#FFFFFF");

            double[] xs = timed.Select(r => r.Date.ToOADate()).ToArray();
            double[] ys = timed.Select(r => r.Time!.Value.TotalMinutes).ToArray();

            bool showTrend = ShowsTrendLine(timed.Count);
            var dots = plot.Add.ScatterPoints(xs, ys);
            dots.Color = Color.FromHex(showTrend ? "#9FA8DA" : "#283593");
            dots.MarkerSize = timed.Count > 100 ? 7 : 11;

            if (showTrend)
            {
                double[] trend = Enumerable.Range(TrendWindow - 1, ys.Length - TrendWindow + 1)
                    .Select(i => ys.Skip(i - TrendWindow + 1).Take(TrendWindow).Average()).ToArray();
                double[] trendXs = xs.Skip(TrendWindow - 1).ToArray();

                // Break the line at long pauses (e.g. 2020-21) rather than implying runs in between.
                for (int start = 0, i = 1; i <= trendXs.Length; i++)
                {
                    if (i < trendXs.Length && trendXs[i] - trendXs[i - 1] <= MaxTrendGapDays) continue;
                    var line = plot.Add.Scatter(trendXs[start..i], trend[start..i]);
                    line.Color = Color.FromHex("#00796B");
                    line.LineWidth = 4;
                    line.MarkerSize = 0;
                    start = i;
                }
            }

            // Gridlines at round times, about six at most.
            double span = Math.Max(1, ys.Max() - ys.Min());
            double step = new double[] { 0.25, 0.5, 1, 2, 5, 10, 15, 30, 60 }.FirstOrDefault(s => span / s <= 6, 60);
            double minY = Math.Floor((ys.Min() - step * 0.25) / step) * step;
            double maxY = Math.Ceiling((ys.Max() + step * 0.25) / step) * step;
            var ticks = Enumerable.Range(0, (int)Math.Round((maxY - minY) / step) + 1)
                .Select(i => minY + i * step)
                .Select(m => new Tick(m, $"{(int)m}:{(int)Math.Round((m - Math.Floor(m)) * 60):00}"))
                .ToArray();

            double days = xs[^1] - xs[0];
            string dateFormat = days > 3 * 365 ? "yyyy" : days > 300 ? "MMM yyyy" : "d MMM";
            plot.Axes.DateTimeTicksBottom().TickGenerator = new ScottPlot.TickGenerators.DateTimeAutomatic
            {
                LabelFormatter = d => d.ToString(dateFormat, System.Globalization.CultureInfo.InvariantCulture)
            };

            // Must come after DateTimeTicksBottom, which resets the limits.
            double padX = Math.Max(3, days * 0.02);
            plot.Axes.SetLimits(xs[0] - padX, xs[^1] + padX, minY, maxY);
            // Invisible ticks keep the labels clear of the axis lines; the fixed padding makes
            // room for them and for the topmost label.
            foreach (var axis in new IAxis[] { plot.Axes.Bottom, plot.Axes.Left })
            {
                axis.MajorTickStyle.Length = 8;
                axis.MajorTickStyle.Color = Colors.Transparent;
                axis.MinorTickStyle.Length = 0;
            }
            plot.Layout.Fixed(new PixelPadding(70, 14, 40, 14));
            plot.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericManual(ticks);

            plot.Axes.Bottom.TickLabelStyle.FontSize = 16;
            plot.Axes.Bottom.TickLabelStyle.ForeColor = Color.FromHex("#616161");
            plot.Axes.Left.TickLabelStyle.FontSize = 16;
            plot.Axes.Left.TickLabelStyle.ForeColor = Color.FromHex("#616161");
            plot.Axes.Top.IsVisible = false;
            plot.Axes.Right.IsVisible = false;
            plot.Grid.MajorLineColor = Color.FromHex("#E8EAED");
            plot.HideLegend();

            return plot.GetImageBytes(width, height, ImageFormat.Png);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Warning] Failed to generate finish time chart: {ex.Message}");
            return null;
        }
    }
}
