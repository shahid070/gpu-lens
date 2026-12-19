using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace GpuLens.Core
{
    public sealed record TotalPoint(DateTime Time, double Avg, double Max, bool Away, bool OnBattery);
    public sealed record AppPoint(DateTime Time, string Name, double Avg, double Max, string Engine);

    public enum ReportFilter { All, Away, Battery }

    public sealed record AppSummary(string Name, double GpuMinutes, int ActiveMinutes, double Peak, string MainEngine);

    public sealed record HistoryReport(
        List<TotalPoint> Timeline, List<AppSummary> Apps, int Minutes, int MatchingMinutes, double AverageGpu, TotalPoint? Busiest);

    /// <summary>
    /// Saves one line per minute (plus one per busy app) to %LocalAppData%\GpuLens\history\yyyy-MM-dd.csv.
    /// Lines: T,time,avg,max,away,battery  and  P,time,app,avg,max,engine
    /// </summary>
    public sealed class HistoryStore
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const string TimeFormat = "yyyy-MM-ddTHH:mm";

        public static string Folder => Path.Combine(AppSettings.Folder, "history");

        DateTime _minute = Truncate(DateTime.Now);
        double _totalSum, _totalMax;
        int _samples, _awaySamples, _batterySamples;
        readonly Dictionary<string, (double Sum, double Max, string Engine)> _apps = new(StringComparer.OrdinalIgnoreCase);

        static DateTime Truncate(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, t.Kind);

        /// <summary>Call once per sample (every second).</summary>
        public void Add(DateTime now, double totalGpu, IEnumerable<(string Name, double Gpu, string Engine)> apps, bool away, bool onBattery)
        {
            DateTime minute = Truncate(now);
            if (minute != _minute)
            {
                Flush();
                _minute = minute;
            }

            _samples++;
            _totalSum += totalGpu;
            _totalMax = Math.Max(_totalMax, totalGpu);
            if (away) _awaySamples++;
            if (onBattery) _batterySamples++;

            foreach (var (name, gpu, engine) in apps)
            {
                if (gpu <= 0) continue;
                _apps.TryGetValue(name, out var cur);
                string topEngine = gpu >= cur.Max || string.IsNullOrEmpty(cur.Engine) ? engine : cur.Engine;
                _apps[name] = (cur.Sum + gpu, Math.Max(cur.Max, gpu), topEngine);
            }
        }

        /// <summary>Writes the current minute to disk. Called automatically each minute and on exit.</summary>
        public void Flush()
        {
            if (_samples == 0) return;
            try
            {
                Directory.CreateDirectory(Folder);
                string t = _minute.ToString(TimeFormat, Inv);
                var sb = new StringBuilder();
                sb.Append("T,").Append(t).Append(',')
                  .Append((_totalSum / _samples).ToString("0.##", Inv)).Append(',')
                  .Append(_totalMax.ToString("0.##", Inv)).Append(',')
                  .Append(_awaySamples * 2 > _samples ? '1' : '0').Append(',')
                  .Append(_batterySamples * 2 > _samples ? '1' : '0').Append('\n');

                foreach (var (name, v) in _apps)
                {
                    double avg = v.Sum / _samples;
                    if (avg < 0.2 && v.Max < 3) continue;
                    sb.Append("P,").Append(t).Append(',').Append(Clean(name)).Append(',')
                      .Append(avg.ToString("0.##", Inv)).Append(',')
                      .Append(v.Max.ToString("0.##", Inv)).Append(',')
                      .Append(Clean(v.Engine)).Append('\n');
                }
                File.AppendAllText(Path.Combine(Folder, _minute.ToString("yyyy-MM-dd", Inv) + ".csv"), sb.ToString());
            }
            catch (Exception ex) { Log.Warn("history save", ex); }

            _samples = _awaySamples = _batterySamples = 0;
            _totalSum = _totalMax = 0;
            _apps.Clear();
        }

        static string Clean(string s) => s.Replace(',', ' ').Replace('\n', ' ').Replace('\r', ' ');

        public static void Prune(int keepDays)
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                DateTime cutoff = DateTime.Today.AddDays(-keepDays);
                foreach (string file in Directory.GetFiles(Folder, "*.csv"))
                {
                    if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyy-MM-dd", Inv, DateTimeStyles.None, out DateTime day)
                        && day < cutoff)
                        File.Delete(file);
                }
            }
            catch { /* ignore */ }
        }

        public static void DeleteAll()
        {
            if (!Directory.Exists(Folder)) return;
            foreach (string file in Directory.GetFiles(Folder, "*.csv")) File.Delete(file);
        }

        public static HistoryReport BuildReport(DateTime from, DateTime to, ReportFilter filter)
        {
            var totals = new List<TotalPoint>();
            var apps = new List<AppPoint>();

            for (DateTime day = from.Date; day <= to.Date; day = day.AddDays(1))
            {
                string file = Path.Combine(Folder, day.ToString("yyyy-MM-dd", Inv) + ".csv");
                if (!File.Exists(file)) continue;
                IEnumerable<string> lines;
                try { lines = File.ReadAllLines(file); } catch { continue; }

                foreach (string line in lines)
                {
                    string[] f = line.Split(',');
                    if (f.Length < 6) continue;
                    if (!DateTime.TryParseExact(f[1], TimeFormat, Inv, DateTimeStyles.None, out DateTime time)) continue;
                    if (time < from || time > to) continue;

                    if (f[0] == "T" &&
                        double.TryParse(f[2], NumberStyles.Float, Inv, out double avg) &&
                        double.TryParse(f[3], NumberStyles.Float, Inv, out double max))
                    {
                        totals.Add(new TotalPoint(time, avg, max, f[4] == "1", f[5] == "1"));
                    }
                    else if (f[0] == "P" &&
                             double.TryParse(f[3], NumberStyles.Float, Inv, out double pAvg) &&
                             double.TryParse(f[4], NumberStyles.Float, Inv, out double pMax))
                    {
                        apps.Add(new AppPoint(time, f[2], pAvg, pMax, f[5]));
                    }
                }
            }

            totals.Sort((a, b) => a.Time.CompareTo(b.Time));

            var matching = new HashSet<DateTime>(totals
                .Where(p => filter == ReportFilter.All
                         || (filter == ReportFilter.Away && p.Away)
                         || (filter == ReportFilter.Battery && p.OnBattery))
                .Select(p => p.Time));

            var summaries = apps
                .Where(p => matching.Contains(p.Time))
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => new AppSummary(
                    g.Key,
                    g.Sum(p => p.Avg) / 100.0,
                    g.Count(p => p.Avg >= 1),
                    g.Max(p => p.Max),
                    g.GroupBy(p => p.Engine).OrderByDescending(e => e.Count()).First().Key))
                .Where(s => s.GpuMinutes > 0.01 || s.Peak >= 5)
                .OrderByDescending(s => s.GpuMinutes)
                .ToList();

            var matchingTotals = totals.Where(p => matching.Contains(p.Time)).ToList();
            double average = matchingTotals.Count > 0 ? matchingTotals.Average(p => p.Avg) : 0;
            TotalPoint? busiest = matchingTotals.Count > 0 ? matchingTotals.OrderByDescending(p => p.Avg).First() : null;

            return new HistoryReport(totals, summaries, totals.Count, matchingTotals.Count, average, busiest);
        }
    }
}
