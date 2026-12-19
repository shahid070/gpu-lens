using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GpuLens.Core;
using GpuLens.Models;

namespace GpuLens
{
    /// <summary>Window lifecycle and the once-a-second sampling loop. Tabs live in the other partial files.</summary>
    public partial class MainWindow : Window
    {
        const double IdleThreshold = 0.5;      // % below which an app counts as idle
        const double HeavyComputePercent = 15; // Compute engine % that counts as busy
        static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(5);

        sealed record ProcInfo(string Name, string? Path);
        sealed record TickResult(
            GpuSnapshot Snap, Dictionary<int, ProcInfo> Infos, HashSet<int> PidsWithWindows, HashSet<string> NamesWithWindows,
            int ForegroundPid, TimeSpan IdleTime, bool OnBattery);

        readonly AppSettings _settings = AppSettings.Load();
        readonly GpuSampler _sampler = new();
        readonly HistoryStore _history = new();
        readonly ProfileManager _profiles;
        readonly TrayService _tray;

        readonly ObservableCollection<ProcessRow> _rows = new();
        readonly ObservableCollection<AdapterCard> _cards = new();
        readonly Dictionary<int, ProcessRow> _rowByPid = new();
        readonly Dictionary<string, AdapterInfo> _adapters = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int, ProcInfo> _procCache = new(); // only touched inside Collect()
        readonly HashSet<int> _alerted = new();
        readonly DispatcherTimer _timer;
        readonly DispatcherTimer _noticeTimer;
        readonly ICollectionView _view;
        readonly ICollectionViewLiveShaping? _live;
        readonly int _hardwareAdapterCount;
        readonly Brush _text, _muted, _danger, _line, _chartLine, _chartFill, _band;
        readonly Brush _amd, _nvidia, _intel, _otherGpu;

        bool _loading = true; // true while the window is being built: event handlers ignore changes
        bool _busy, _paused, _exiting, _cleanedUp;
        int _lastAlertPid;

        public MainWindow()
        {
            InitializeComponent();

            _text = Res("TextBrush");
            _muted = Res("MutedBrush");
            _danger = Res("DangerBrush");
            _line = Res("LineBrush");
            _chartLine = Res("ChartLineBrush");
            _chartFill = Res("ChartFillBrush");
            _band = Res("BandBrush");
            _amd = Res("AmdBrush");
            _nvidia = Res("NvidiaBrush");
            _intel = Res("IntelBrush");
            _otherGpu = Res("OtherGpuBrush");

            foreach (var a in DxgiAdapters.Enumerate()) _adapters[a.Luid] = a;
            var hardware = _adapters.Values.Where(a => !a.IsSoftware).ToList();
            _hardwareAdapterCount = hardware.Count;
            _sampler.AttachNvidia(hardware);
            foreach (var a in hardware)
                _cards.Add(new AdapterCard(a.Luid, a.Name, a.DedicatedVideoMemory, a.VendorName,
                    BrushForVendor(a.VendorId), _muted, a.VendorId == 0x10DE));
            CardsList.ItemsSource = _cards;

            _view = CollectionViewSource.GetDefaultView(_rows);
            _view.SortDescriptions.Add(new SortDescription(nameof(ProcessRow.Gpu), ListSortDirection.Descending));
            _view.SortDescriptions.Add(new SortDescription(nameof(ProcessRow.DedicatedBytes), ListSortDirection.Descending));
            _live = _view as ICollectionViewLiveShaping;
            if (_live != null)
            {
                _live.IsLiveSorting = true;
                foreach (var p in new[] { nameof(ProcessRow.Gpu), nameof(ProcessRow.DedicatedBytes), nameof(ProcessRow.What), nameof(ProcessRow.AdapterShort) })
                    _live.LiveSortingProperties.Add(p);
                _live.IsLiveFiltering = true;
                _live.LiveFilteringProperties.Add(nameof(ProcessRow.Gpu));
                _live.LiveFilteringProperties.Add(nameof(ProcessRow.BackgroundBusySeconds));
            }
            _view.Filter = FilterRow;
            ProcessGrid.ItemsSource = _view;

            _profiles = new ProfileManager(_settings);
            _tray = new TrayService();
            _tray.OpenRequested += ShowFromTray;
            _tray.ExitRequested += ExitApp;
            _tray.ProfileRequested += kind => SwitchProfile(kind);
            _tray.AlertClicked += OpenFromAlert;
            HistoryStore.Prune(_settings.KeepHistoryDays);

            LoadSettingsIntoUi();
            SyncProfileUi();
            RangeToday.IsChecked = true;
            FilterAll.IsChecked = true;

            _loading = false;

            _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
            _noticeTimer.Tick += (_, _) => HideNotice();

            // Started here, not on Loaded, so the watchdog also runs when started hidden in the tray.
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += OnTick;
            _timer.Start();
            OnTick(null, EventArgs.Empty);
        }

        Brush Res(string key) => (Brush)FindResource(key);

        Brush BrushForVendor(uint vendorId) => vendorId switch
        {
            0x1002 or 0x1022 => _amd,
            0x10DE => _nvidia,
            0x8086 => _intel,
            _ => _otherGpu,
        };

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            int on = 1; // dark title bar on Windows 10 20H1+ and 11; ignored elsewhere
            NativeMethods.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,
                NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
        }

        // ---------- Window and tray ----------

        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_exiting && _settings.CloseToTray)
            {
                e.Cancel = true;
                Hide();
                if (!_settings.ShownTrayHint)
                {
                    _tray.ShowAlert("GPU Lens is still running",
                        "It keeps watching your GPU from the tray. Right-click the tray icon to exit.", false);
                    _settings.ShownTrayHint = true;
                    _settings.Save();
                }
                return;
            }
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            CleanUp();
            Application.Current.Shutdown();
        }

        void ExitApp()
        {
            _exiting = true;
            CleanUp();
            Application.Current.Shutdown();
        }

        void CleanUp()
        {
            if (_cleanedUp) return;
            _cleanedUp = true;
            _timer.Stop();
            _profiles.RestorePriorities(); // don't leave apps slowed down after we exit
            _history.Flush();
            _tray.Dispose();
        }

        /// <summary>Opens GPU Lens on the Live tab with the app from the last alert selected.</summary>
        public void OpenFromAlert()
        {
            ShowFromTray();
            Tabs.SelectedItem = LiveTab;
            if (!_rowByPid.TryGetValue(_lastAlertPid, out ProcessRow? row)) return;
            if (!_view.Contains(row)) ShowIdleBox.IsChecked = true; // it may have gone quiet since the alert
            ProcessGrid.SelectedItem = row;
            ProcessGrid.ScrollIntoView(row);
            ShowDetails(row);
        }

        // ---------- Sampling loop ----------

        async void OnTick(object? sender, EventArgs e)
        {
            if (_busy || _paused) return;
            _busy = true;
            try
            {
                TickResult result = await Task.Run(() => Collect());
                if (!_cleanedUp) Apply(result);
            }
            catch (Exception ex)
            {
                Log.Warn("update loop", ex);
                StatusText.Text = "Update failed: " + ex.Message;
            }
            finally
            {
                _busy = false;
            }
        }

        /// <summary>Background thread: counters, windows, process names, idle and power state.</summary>
        TickResult Collect()
        {
            GpuSnapshot snap = _sampler.Sample();
            Dictionary<int, IntPtr> windows = NativeMethods.GetTopLevelWindows();
            int foreground = NativeMethods.GetForegroundPid();

            var needed = new HashSet<int>(snap.Processes.Keys);
            needed.UnionWith(windows.Keys);
            if (foreground != 0) needed.Add(foreground);
            foreach (int pid in _procCache.Keys.Where(k => !needed.Contains(k)).ToList())
                _procCache.Remove(pid);

            var infos = new Dictionary<int, ProcInfo>();
            foreach (int pid in needed)
            {
                if (!_procCache.TryGetValue(pid, out ProcInfo? info))
                {
                    info = Lookup(pid);
                    if (info == null) continue;
                    _procCache[pid] = info;
                }
                infos[pid] = info;
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int pid in windows.Keys)
                if (infos.TryGetValue(pid, out ProcInfo? info)) names.Add(info.Name);

            return new TickResult(snap, infos, new HashSet<int>(windows.Keys), names,
                foreground, NativeMethods.GetIdleTime(), NativeMethods.IsOnBattery());
        }

        static ProcInfo? Lookup(int pid)
        {
            if (pid == 0) return null;
            try
            {
                using var p = Process.GetProcessById(pid);
                return new ProcInfo(p.ProcessName, NativeMethods.GetProcessPath(pid));
            }
            catch (ArgumentException) { return null; }          // exited
            catch (InvalidOperationException) { return null; }  // exited while reading
        }

        /// <summary>UI thread: updates GPU tiles, rows, watchdog, modes, history and the headline.</summary>
        void Apply(TickResult r)
        {
            GpuSnapshot snap = r.Snap;

            ErrorBanner.Visibility = snap.CountersAvailable ? Visibility.Collapsed : Visibility.Visible;
            if (!snap.CountersAvailable)
                ErrorText.Text = "Windows isn't giving GPU usage data on this PC (" + snap.Error + "). " +
                                 "This needs Windows 10 1709 or newer and an up-to-date graphics driver. Virtual machines often don't have it.";

            if (_cards.Count == 0)
                foreach (string luid in snap.Adapters.Keys)
                    _cards.Add(new AdapterCard(luid, "GPU " + (_cards.Count + 1), 0, "GPU", _otherGpu, _muted, false));
            foreach (AdapterCard card in _cards)
            {
                snap.Adapters.TryGetValue(card.Luid, out AdapterUsage? usage);
                card.Update(usage, snap.NvidiaState);
            }

            string? foregroundName = r.Infos.TryGetValue(r.ForegroundPid, out ProcInfo? fg) ? fg.Name : null;
            double busyGpuPercent = _profiles.Current == ProfileKind.Battery ? 10 : 40; // Battery mode warns about smaller loads
            int warnAfter = _settings.AlertAfterSeconds;

            var alive = new HashSet<int>();
            foreach (var (pid, usage) in snap.Processes)
            {
                if (!r.Infos.TryGetValue(pid, out ProcInfo? info)) continue;
                alive.Add(pid);

                bool isNew = !_rowByPid.TryGetValue(pid, out ProcessRow? row);
                if (isNew)
                {
                    row = new ProcessRow(pid, info.Name, info.Path, IconFor(info.Path),
                        ProcessTools.IsBrowser(info.Name), ProcessTools.IsProtected(pid, info.Name));
                    _rowByPid[pid] = row;
                    _rows.Add(row);
                }

                bool hasWindow = r.PidsWithWindows.Contains(pid) || r.NamesWithWindows.Contains(info.Name);
                row!.HasWindow = hasWindow;
                row.IsForeground = foregroundName != null && string.Equals(info.Name, foregroundName, StringComparison.OrdinalIgnoreCase);
                row.Engines = usage.ByEngineType;
                double smoothed = isNew ? usage.Utilization : row.Gpu * 0.5 + usage.Utilization * 0.5;
                row.Gpu = usage.Utilization < IdleThreshold && smoothed < 1 ? 0 : Math.Round(smoothed, 1);
                row.Engine = usage.Utilization >= IdleThreshold && usage.TopEngine.Length > 0 ? usage.TopEngine : "Idle";
                row.DedicatedBytes = usage.DedicatedBytes;
                row.SharedBytes = usage.SharedBytes;
                SetAdapter(row, usage.Luid);

                usage.ByEngineType.TryGetValue("Compute", out double compute);
                bool busyInBackground = !hasWindow && !row.IsProtected && !row.IsBrowser &&
                                        (compute >= HeavyComputePercent || usage.Utilization >= busyGpuPercent);
                row.BackgroundBusySeconds = busyInBackground ? row.BackgroundBusySeconds + 1 : 0;

                Explanation explanation = Insights.Explain(new AppActivity(
                    row.Name, row.IsBrowser, row.IsProtected, hasWindow, row.IsForeground, usage.Utilization,
                    row.Engines, row.DedicatedBytes, row.BackgroundBusySeconds), warnAfter);
                row.SetExplanation(explanation, explanation.Severity == Severity.Warning ? _danger : _text);

                // Watchdog: one alert per process, the moment it crosses the limit.
                if (_settings.AlertsEnabled && row.BackgroundBusySeconds == warnAfter && _alerted.Add(pid))
                {
                    _lastAlertPid = pid;
                    _tray.ShowAlert($"{row.Name} is using your GPU in the background",
                        $"{explanation.Short}. Click to see it in GPU Lens.", warning: true);
                    LogAlert($"{row.Name} (PID {pid}) busy in the background for {row.BackgroundBusySeconds}s at {Fmt.Percent(usage.Utilization)}: {explanation.Short}");
                }
            }

            foreach (int pid in _rowByPid.Keys.Where(k => !alive.Contains(k)).ToList())
            {
                ProcessRow gone = _rowByPid[pid];
                _rows.Remove(gone);
                _rowByPid.Remove(pid);
                _alerted.Remove(pid);
                if (ReferenceEquals(gone, _detailsRow))
                {
                    gone.IsGone = true;
                    RefreshDetailsControls(gone);
                }
            }

            _profiles.Enforce(_rows.ToList(), foregroundName);

            if (_settings.RecordHistory)
            {
                double total = snap.Adapters.Count > 0 ? snap.Adapters.Values.Max(a => a.Utilization) : 0;
                var apps = _rows
                    .Where(x => x.Gpu > 0)
                    .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(g => (g.Key, Math.Min(100.0, g.Sum(x => x.Gpu)), g.OrderByDescending(x => x.Gpu).First().Engine))
                    .ToList();
                _history.Add(DateTime.Now, total, apps, r.IdleTime >= AwayAfter, r.OnBattery);
            }

            UpdateHeadline();
            UpdateEmptyState();
            UpdateStatus(snap.NvidiaState);
            UpdateTrayTooltip();
        }

        void SetAdapter(ProcessRow row, string luid)
        {
            if (_adapters.TryGetValue(luid, out AdapterInfo? a))
            {
                row.AdapterName = a.Name;
                row.AdapterShort = a.VendorName;
                row.GpuBrush = BrushForVendor(a.VendorId);
            }
            else
            {
                row.AdapterName = "";
                row.AdapterShort = "";
                row.GpuBrush = _otherGpu;
            }
        }

        /// <summary>One line on the most important thing right now, plus one useful tip.</summary>
        void UpdateHeadline()
        {
            ProcessRow? warning = _rows.Where(x => x.IsWarning).OrderByDescending(x => x.Gpu).FirstOrDefault();
            ProcessRow? top = _rows.Where(x => !x.IsProtected && x.Gpu >= 2).OrderByDescending(x => x.Gpu).FirstOrDefault();
            ProcessRow? tipRow = _rows.Where(x => x.HasTip && x.Gpu >= IdleThreshold).OrderByDescending(x => x.Gpu).FirstOrDefault();

            ProcessRow? lead = warning ?? top;
            HeadlineText.Text = lead == null
                ? "All quiet. Nothing is doing real work on your GPUs."
                : $"{lead.Name}: {lead.What} · {lead.GpuText}{(lead.AdapterShort.Length > 0 ? " of " + lead.AdapterShort : "")}";
            HeadlineText.Foreground = warning != null ? _danger : _text;

            SubLineText.Text = warning != null
                ? "It has no window. Select it below to see where it lives and what you can do."
                : tipRow != null ? $"Tip for {tipRow.Name}: {tipRow.Tip}" : "";
            SubLineText.Visibility = SubLineText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        void UpdateStatus(NvidiaState nvidia)
        {
            int active = _rows.Count(x => x.Gpu >= IdleThreshold);
            string mode = _profiles.Current == ProfileKind.Normal ? "" : $" · {_profiles.Current} mode";
            StatusText.Text = (active == 0 ? "No app is using a GPU right now" : $"{active} app{(active == 1 ? "" : "s")} using a GPU") + mode;
            NvidiaStatusText.Text = nvidia switch
            {
                NvidiaState.Live => "NVIDIA driver data: live",
                NvidiaState.Asleep => "NVIDIA GPU asleep",
                NvidiaState.NoData => "NVIDIA driver not answering · using Windows data",
                _ => "",
            };
        }

        void UpdateTrayTooltip()
        {
            string gpus = string.Join(" · ", _cards.Select(c => $"{c.Vendor} {c.UtilText}"));
            string mode = _profiles.Current == ProfileKind.Normal ? "" : $" · {_profiles.Current}";
            _tray.SetTooltip($"GPU Lens · {gpus}{mode}");
        }

        ImageSource? IconFor(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (!_icons.TryGetValue(path, out ImageSource? icon))
            {
                icon = ProcessTools.GetIcon(path);
                _icons[path] = icon;
            }
            return icon;
        }

        // ---------- Notices: float over the content, so nothing moves ----------

        void ShowNotice(string text)
        {
            NoticeText.Text = text;
            _noticeTimer.Stop();
            _noticeTimer.Start();
            if (NoticeToast.Visibility != Visibility.Visible)
                SlideIn(NoticeToast, NoticeShift, TranslateTransform.YProperty, 12);
        }

        void HideNotice()
        {
            _noticeTimer.Stop();
            FadeOut(NoticeToast, () => NoticeToast.Visibility = Visibility.Collapsed);
        }

        void OnNoticeClose(object sender, RoutedEventArgs e) => HideNotice();

        static bool MotionAllowed => SystemParameters.ClientAreaAnimation;

        static void SlideIn(UIElement element, TranslateTransform shift, DependencyProperty axis, double distance)
        {
            element.Visibility = Visibility.Visible;
            if (!MotionAllowed)
            {
                element.BeginAnimation(OpacityProperty, null);
                element.Opacity = 1;
                return;
            }
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(200);
            shift.BeginAnimation(axis, new DoubleAnimation(distance, 0, duration) { EasingFunction = ease });
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        }

        static void FadeOut(UIElement element, Action done)
        {
            if (!MotionAllowed)
            {
                done();
                return;
            }
            var fade = new DoubleAnimation(element.Opacity, 0, TimeSpan.FromMilliseconds(140));
            fade.Completed += (_, _) =>
            {
                done();
                element.BeginAnimation(OpacityProperty, null);
                element.Opacity = 1;
            };
            element.BeginAnimation(OpacityProperty, fade);
        }

        void Info(string message) =>
            MessageBox.Show(this, message, "GPU Lens", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
