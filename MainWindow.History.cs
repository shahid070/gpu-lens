using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using GpuLens.Core;
using GpuLens.Models;

namespace GpuLens
{
    public partial class MainWindow
    {
        HistoryReport? _report;
        DateTime _reportFrom, _reportTo;
        ReportFilter _reportFilter;
        

        void OnReportOptionChanged(object sender, RoutedEventArgs e)
        {
            if (!_loading) LoadReport();
        }

        void OnReportRefresh(object sender, RoutedEventArgs e) => LoadReport();

        void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => DrawChart();

        void LoadReport()
        {
            DateTime now = DateTime.Now;
            DateTime from = RangeHour.IsChecked == true ? now.AddHours(-1)
                          : RangeToday.IsChecked == true ? now.Date
                          : RangeWeek.IsChecked == true ? now.AddDays(-7)
                          : now.AddHours(-24);
            ReportFilter filter = FilterAway.IsChecked == true ? ReportFilter.Away
                                : FilterBattery.IsChecked == true ? ReportFilter.Battery
                                : ReportFilter.All;

            HistoryReport report;
            try
            {
                report = HistoryStore.BuildReport(from, now, filter);
            }
            catch (Exception ex)
            {
                ReportSummary.Text = "Couldn't read the history: " + ex.Message;
                return;
            }

            _report = report;
            _reportFrom = from;
            _reportTo = now;
            _reportFilter = filter;

            ReportSummary.Text = Summarise(report, filter, (now - from).TotalHours > 24.5);

            double maxWork = report.Apps.Count > 0 ? report.Apps.Max(a => a.GpuMinutes) : 0;
            ReportList.ItemsSource = report.Apps.Take(15).Select(a => new AppReportRow(
                a.Name,
                maxWork > 0 ? a.GpuMinutes / maxWork * 100 : 0,
                FormatGpuTime(a.GpuMinutes),
                FormatMinutes(a.ActiveMinutes),
                $"{a.Peak:0}%",
                string.IsNullOrEmpty(a.MainEngine) ? "—" : a.MainEngine)).ToList();

            bool empty = report.Apps.Count == 0;
            ReportEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            ReportEmpty.Text = report.Minutes == 0
                ? "Nothing recorded yet for this time. GPU Lens saves one line per minute while it's running, including from the tray."
                : "No app did noticeable GPU work in these minutes.";

            DrawChart();
        }

        static string Summarise(HistoryReport r, ReportFilter filter, bool showDay)
        {
            if (r.Minutes == 0) return "No history for this time yet.";
            string busiest = r.Busiest == null ? "" :
                $" Busiest minute: {r.Busiest.Time.ToString(showDay ? "ddd HH:mm" : "HH:mm")} at {r.Busiest.Avg:0}%.";
            string topApp = r.Apps.Count > 0 ? $" {r.Apps[0].Name} did the most GPU work." : "";

            switch (filter)
            {
                case ReportFilter.Away:
                    if (r.MatchingMinutes == 0)
                        return "You weren't away from the PC (5+ minutes without keyboard or mouse) during this time.";
                    if (r.Apps.Count == 0)
                        return $"You were away for {FormatMinutes(r.MatchingMinutes)} and nothing used your GPU in that time. 👍";
                    return $"While you were away ({FormatMinutes(r.MatchingMinutes)}), your GPU averaged {r.AverageGpu:0.#}%.{topApp}{busiest}";

                case ReportFilter.Battery:
                    if (r.MatchingMinutes == 0)
                        return "This PC wasn't running on battery during this time.";
                    return $"On battery for {FormatMinutes(r.MatchingMinutes)}, your GPU averaged {r.AverageGpu:0.#}%. " +
                           "More GPU work means more battery drain, so the apps at the top likely cost you the most battery (an estimate)." + topApp;

                default:
                    return $"Your GPU averaged {r.AverageGpu:0.#}% over {FormatMinutes(r.MatchingMinutes)} recorded.{busiest}{topApp}";
            }
        }

        static string FormatMinutes(int minutes) =>
            minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60} min";

        static string FormatGpuTime(double gpuMinutes) =>
            gpuMinutes < 1 ? $"{gpuMinutes * 60:0} s"
            : gpuMinutes < 60 ? $"{gpuMinutes:0.#} min"
            : $"{gpuMinutes / 60:0.#} h";

        void DrawChart()
        {
            ChartCanvas.Children.Clear();
            double w = ChartCanvas.ActualWidth, h = ChartCanvas.ActualHeight;
            if (w < 20 || h < 20 || _report == null) return;
            double spanMinutes = (_reportTo - _reportFrom).TotalMinutes;
            if (spanMinutes <= 0) return;

            double X(DateTime t) => Math.Clamp((t - _reportFrom).TotalMinutes / spanMinutes * w, 0, w);
            double Y(double pct) => h - Math.Clamp(pct, 0, 100) / 100.0 * h;

            // Grid lines and % labels
            foreach (int pct in new[] { 0, 25, 50, 75, 100 })
            {
                ChartCanvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = Y(pct), Y2 = Y(pct), Stroke = _line, StrokeThickness = 1 });
                var label = new TextBlock { Text = pct + "%", FontSize = 10, Foreground = _muted };
                Canvas.SetLeft(label, -38);
                Canvas.SetTop(label, Y(pct) - 7);
                ChartCanvas.Children.Add(label);
            }

            var points = _report.Timeline;

            // Shade the minutes that match "away" / "on battery"
            if (_reportFilter != ReportFilter.All)
            {
                DateTime? bandStart = null, last = null;
                void CloseBand()
                {
                    if (bandStart == null || last == null) return;
                    double x1 = X(bandStart.Value), x2 = Math.Max(x1 + 1, X(last.Value.AddMinutes(1)));
                    var rect = new Rectangle { Width = x2 - x1, Height = h, Fill = _band };
                    Canvas.SetLeft(rect, x1);
                    ChartCanvas.Children.Add(rect);
                    bandStart = null;
                }
                foreach (TotalPoint p in points)
                {
                    bool match = _reportFilter == ReportFilter.Away ? p.Away : p.OnBattery;
                    bool contiguous = last != null && (p.Time - last.Value).TotalMinutes <= 1.5;
                    if (!match || !contiguous) CloseBand();
                    if (match && bandStart == null) bandStart = p.Time;
                    last = match ? p.Time : (DateTime?)null;
                }
                CloseBand();
            }

            // Usage line: one value per pixel column (the busiest minute in it), split where nothing was recorded.
            int cols = Math.Max(1, (int)w);
            var value = new double[cols];
            var has = new bool[cols];
            foreach (TotalPoint p in points)
            {
                int c = Math.Min(cols - 1, (int)X(p.Time));
                value[c] = has[c] ? Math.Max(value[c], p.Avg) : p.Avg;
                has[c] = true;
            }
            double gapColumns = Math.Max(2, 3.0 / spanMinutes * w); // > 3 minutes without data = gap

            var segment = new List<Point>();
            int lastCol = -1;
            void FlushSegment()
            {
                if (segment.Count == 0) return;
                if (segment.Count <= 2)
                {
                    foreach (Point pt in segment)
                    {
                        var dot = new Ellipse { Width = 6, Height = 6, Fill = _chartLine };
                        Canvas.SetLeft(dot, pt.X - 3);
                        Canvas.SetTop(dot, pt.Y - 3);
                        ChartCanvas.Children.Add(dot);
                    }
                    if (segment.Count == 1) { segment.Clear(); return; }
                }
                var fill = new PointCollection { new Point(segment[0].X, h) };
                foreach (Point pt in segment) fill.Add(pt);
                fill.Add(new Point(segment[^1].X, h));
                ChartCanvas.Children.Add(new Polygon { Points = fill, Fill = _chartFill });
                ChartCanvas.Children.Add(new Polyline
                {
                    Points = new PointCollection(segment),
                    Stroke = _chartLine,
                    StrokeThickness = 1.5,
                    StrokeLineJoin = PenLineJoin.Round,
                });
                segment.Clear();
            }
            for (int c = 0; c < cols; c++)
            {
                if (!has[c]) continue;
                if (lastCol >= 0 && c - lastCol > gapColumns) FlushSegment();
                segment.Add(new Point(c, Y(value[c])));
                lastCol = c;
            }
            FlushSegment();

            // Time labels
            string format = spanMinutes > 24.5 * 60 ? "ddd HH:mm" : "HH:mm";
            for (int i = 0; i <= 4; i++)
            {
                DateTime t = _reportFrom.AddMinutes(spanMinutes * i / 4);
                var label = new TextBlock { Text = t.ToString(format), FontSize = 10, Foreground = _muted };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double x = w * i / 4 - label.DesiredSize.Width / 2;
                Canvas.SetLeft(label, Math.Max(-10, Math.Min(x, w - label.DesiredSize.Width + 10)));
                Canvas.SetTop(label, h + 6);
                ChartCanvas.Children.Add(label);
            }

            if (points.Count == 0)
            {
                var empty = new TextBlock { Text = "No data recorded in this time range", Foreground = _muted };
                empty.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(empty, (w - empty.DesiredSize.Width) / 2);
                Canvas.SetTop(empty, h / 2 - 10);
                ChartCanvas.Children.Add(empty);
            }
        }
    }
}
