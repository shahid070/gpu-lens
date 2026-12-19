using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using GpuLens.Core;

namespace GpuLens.Models
{
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }

        protected void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public static class Fmt
    {
        public static string Bytes(long bytes, bool zeroAsDash = true)
        {
            if (bytes <= 0) return zeroAsDash ? "—" : "0 MB";
            double mb = bytes / 1048576.0;
            if (mb < 1) return "<1 MB";
            if (mb < 1024) return $"{mb:0} MB";
            return $"{mb / 1024:0.0} GB";
        }

        /// <summary>Whole percentages: decimals only add flicker.</summary>
        public static string Percent(double v) => v < 0.5 ? "0%" : $"{Math.Round(v):0}%";
    }

    /// <summary>One app in the list.</summary>
    public sealed class ProcessRow : Observable
    {
        public ProcessRow(int pid, string name, string? path, ImageSource? icon, bool isBrowser, bool isProtected)
        {
            Pid = pid;
            Name = name;
            Path = path;
            Icon = icon;
            IsBrowser = isBrowser;
            IsProtected = isProtected;
        }

        public int Pid { get; }
        public string Name { get; }
        public string? Path { get; }
        public string PathText => Path ?? "Location hidden (Windows or admin process)";
        public ImageSource? Icon { get; }
        public bool IsBrowser { get; }
        public bool IsProtected { get; }
        public bool HasWindow { get; set; }
        public bool IsForeground { get; set; }
        public IReadOnlyDictionary<string, double> Engines { get; set; } = new Dictionary<string, double>();

        double _gpu;
        /// <summary>Smoothed GPU use for display and sorting.</summary>
        public double Gpu
        {
            get => _gpu;
            set { if (Set(ref _gpu, value)) Raise(nameof(GpuText)); }
        }
        public string GpuText => Fmt.Percent(Gpu);

        string _engine = "Idle";
        public string Engine { get => _engine; set => Set(ref _engine, value); }

        long _dedicated;
        public long DedicatedBytes
        {
            get => _dedicated;
            set { if (Set(ref _dedicated, value)) Raise(nameof(DedicatedText)); }
        }
        public string DedicatedText => Fmt.Bytes(DedicatedBytes);

        long _shared;
        public long SharedBytes
        {
            get => _shared;
            set { if (Set(ref _shared, value)) Raise(nameof(SharedText)); }
        }
        public string SharedText => Fmt.Bytes(SharedBytes);

        string _adapterName = "";
        public string AdapterName { get => _adapterName; set => Set(ref _adapterName, value); }

        string _adapterShort = "";
        /// <summary>"NVIDIA", "AMD", "Intel": shown in the list, in the GPU's colour.</summary>
        public string AdapterShort { get => _adapterShort; set => Set(ref _adapterShort, value); }

        Brush? _gpuBrush;
        public Brush? GpuBrush { get => _gpuBrush; set => Set(ref _gpuBrush, value); }

        int _backgroundBusySeconds;
        /// <summary>Seconds in a row this window-less app kept the GPU busy.</summary>
        public int BackgroundBusySeconds { get => _backgroundBusySeconds; set => Set(ref _backgroundBusySeconds, value); }

        bool _isGone;
        /// <summary>The process has exited; kept only while it is open in the details panel.</summary>
        public bool IsGone { get => _isGone; set => Set(ref _isGone, value); }

        public Explanation? Explanation { get; private set; }

        string _what = "";
        public string What { get => _what; private set => Set(ref _what, value); }

        string _detail = "";
        public string Detail { get => _detail; private set => Set(ref _detail, value); }

        string? _tip;
        public string? Tip
        {
            get => _tip;
            private set { if (Set(ref _tip, value)) Raise(nameof(HasTip)); }
        }
        public bool HasTip => !string.IsNullOrEmpty(Tip);

        Brush? _whatBrush;
        public Brush? WhatBrush { get => _whatBrush; private set => Set(ref _whatBrush, value); }

        bool _isWarning;
        public bool IsWarning { get => _isWarning; private set => Set(ref _isWarning, value); }

        public void SetExplanation(Explanation e, Brush brush)
        {
            Explanation = e;
            What = e.Short;
            Detail = e.Detail;
            Tip = e.Tip;
            WhatBrush = brush;
            IsWarning = e.Severity == Severity.Warning;
        }
    }

    /// <summary>One app in the history report.</summary>
    public sealed record AppReportRow(string Name, double BarValue, string GpuTimeText, string ActiveText, string PeakText, string Engine);

    /// <summary>One GPU tile: name, state, live %, the last minute as a graph, engines and memory.</summary>
    public sealed class AdapterCard : Observable
    {
        const int HistoryLength = 60;
        const double GraphWidth = 326;
        const double GraphHeight = 54;
        const long HalfGb = 512L * 1024 * 1024;

        static readonly string[] EngineOrder = { "3D", "Compute", "Video Decode", "Video Encode", "Copy", "Video Processing" };

        readonly Queue<double> _history = new();
        readonly long _totalDedicated;
        readonly Brush _mutedBrush;
        double _smoothed;

        public AdapterCard(string luid, string name, long totalDedicated, string vendor, Brush brush, Brush mutedBrush, bool isNvidia)
        {
            Luid = luid;
            Name = name;
            Vendor = vendor;
            Brush = brush;
            _mutedBrush = mutedBrush;
            IsNvidia = isNvidia;
            _totalDedicated = totalDedicated;
            _utilBrush = brush;
            for (int i = 0; i < HistoryLength; i++) _history.Enqueue(0);
            BuildGraph();
        }

        public string Luid { get; }
        public string Name { get; }
        public string Vendor { get; }
        public Brush Brush { get; }
        public bool IsNvidia { get; }

        string _utilText = "0%";
        public string UtilText { get => _utilText; private set => Set(ref _utilText, value); }

        Brush _utilBrush;
        public Brush UtilBrush { get => _utilBrush; private set => Set(ref _utilBrush, value); }

        string _stateText = "";
        public string StateText { get => _stateText; private set => Set(ref _stateText, value); }

        string _enginesText = "Waiting for data…";
        public string EnginesText { get => _enginesText; private set => Set(ref _enginesText, value); }

        string _memoryText = "";
        public string MemoryText { get => _memoryText; private set => Set(ref _memoryText, value); }

        PointCollection _linePoints = new();
        public PointCollection LinePoints { get => _linePoints; private set => Set(ref _linePoints, value); }

        PointCollection _fillPoints = new();
        public PointCollection FillPoints { get => _fillPoints; private set => Set(ref _fillPoints, value); }

        public double Utilization => _smoothed;

        public void Update(AdapterUsage? usage, NvidiaState nvidia)
        {
            double util = usage?.Utilization ?? 0;
            _smoothed = util < 0.5 && _smoothed < 1 ? 0 : _smoothed * 0.5 + util * 0.5;

            bool asleep = IsNvidia && nvidia == NvidiaState.Asleep && util < 0.5;
            bool noData = IsNvidia && nvidia == NvidiaState.NoData;
            UtilText = Fmt.Percent(_smoothed);
            UtilBrush = asleep ? _mutedBrush : Brush;
            StateText = asleep ? "Asleep · powered down to save battery"
                      : noData ? "Windows data only · NVIDIA driver not answering"
                      : _totalDedicated >= HalfGb ? $"{Fmt.Bytes(_totalDedicated)} of its own memory"
                      : "Shares system memory";

            _history.Enqueue(util);
            while (_history.Count > HistoryLength) _history.Dequeue();
            BuildGraph();

            var busy = usage?.ByEngineType
                .Where(kv => kv.Value >= 1)
                .OrderBy(kv => { int i = Array.IndexOf(EngineOrder, kv.Key); return i < 0 ? 99 : i; })
                .Take(4)
                .Select(kv => $"{kv.Key} {Fmt.Percent(kv.Value)}")
                .ToList();
            EnginesText = busy == null || busy.Count == 0 ? "Idle" : string.Join("  ·  ", busy);

            long used = _totalDedicated >= HalfGb ? usage?.DedicatedUsedBytes ?? 0 : usage?.SharedUsedBytes ?? 0;
            MemoryText = _totalDedicated >= HalfGb
                ? $"{Fmt.Bytes(used, false)} of {Fmt.Bytes(_totalDedicated)} memory in use"
                : $"{Fmt.Bytes(used, false)} memory in use";
        }

        void BuildGraph()
        {
            var line = new PointCollection(HistoryLength);
            var fill = new PointCollection(HistoryLength + 2);
            double step = GraphWidth / (HistoryLength - 1);
            fill.Add(new Point(0, GraphHeight));
            int i = 0;
            foreach (double v in _history)
            {
                var p = new Point(i * step, GraphHeight - 1 - Math.Clamp(v, 0, 100) / 100.0 * (GraphHeight - 2));
                line.Add(p);
                fill.Add(p);
                i++;
            }
            fill.Add(new Point((i - 1) * step, GraphHeight));
            line.Freeze();
            fill.Freeze();
            LinePoints = line;
            FillPoints = fill;
        }
    }
}
