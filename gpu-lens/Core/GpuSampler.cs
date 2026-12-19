using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace GpuLens.Core
{
    /// <summary>GPU usage of one process during the last sample interval.</summary>
    public sealed class ProcessGpuUsage
    {
        public int Pid { get; init; }
        /// <summary>The adapter (GPU) this process is busiest on.</summary>
        public string Luid { get; set; } = "";
        /// <summary>0-100. Same rule as Task Manager: the busiest single engine.</summary>
        public double Utilization { get; set; }
        /// <summary>Engine type doing the most work, e.g. "3D", "Video Decode", "Compute".</summary>
        public string TopEngine { get; set; } = "";
        public Dictionary<string, double> ByEngineType { get; } = new(StringComparer.OrdinalIgnoreCase);
        public long DedicatedBytes { get; set; }
        public long SharedBytes { get; set; }
        /// <summary>Most memory seen on one adapter; used to pick Luid for idle processes.</summary>
        internal long BestAdapterMemory { get; set; }
    }

    /// <summary>Usage of one physical GPU (adapter) across all processes.</summary>
    public sealed class AdapterUsage
    {
        public string Luid { get; init; } = "";
        public double Utilization { get; set; }
        public Dictionary<string, double> ByEngineType { get; } = new(StringComparer.OrdinalIgnoreCase);
        public long DedicatedUsedBytes { get; set; }
        public long SharedUsedBytes { get; set; }
    }

    public sealed class GpuSnapshot
    {
        public Dictionary<int, ProcessGpuUsage> Processes { get; } = new();
        public Dictionary<string, AdapterUsage> Adapters { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool CountersAvailable { get; set; } = true;
        public NvidiaState NvidiaState { get; set; }
        public string? Error { get; set; }
    }

    /// <summary>
    /// Reads the Windows "GPU Engine", "GPU Process Memory" and "GPU Adapter Memory"
    /// performance counters (the same data Task Manager uses). Call Sample() about once per second.
    /// Not thread-safe: call from one thread at a time.
    /// </summary>
    public sealed class GpuSampler
    {
        // pid_1234_luid_0x00000000_0x0000D1B1_phys_0_eng_3_engtype_VideoDecode
        static readonly Regex EngineRx = new(
            @"^pid_(\d+)_luid_(0x[0-9a-f]+)_(0x[0-9a-f]+)_phys_(\d+)_eng_(\d+)_engtype_(.*)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // pid_1234_luid_0x00000000_0x0000D1B1_phys_0
        static readonly Regex ProcMemRx = new(
            @"^pid_(\d+)_luid_(0x[0-9a-f]+)_(0x[0-9a-f]+)_phys_(\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // luid_0x00000000_0x0000D1B1_phys_0
        static readonly Regex AdapterMemRx = new(
            @"^luid_(0x[0-9a-f]+)_(0x[0-9a-f]+)_phys_(\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

        readonly Dictionary<string, (long Raw, long Ts)> _prev = new(StringComparer.Ordinal);
        long _prevWallTicks;

        readonly NvidiaMonitor _nvidia = new();

        public NvidiaState NvidiaState => _nvidia.State;

        /// <summary>Adds NVIDIA's own driver data, so CUDA work Windows' counters miss is still seen.</summary>
        public void AttachNvidia(IEnumerable<AdapterInfo> adapters) => _nvidia.Attach(adapters);

        public static string MakeLuidKey(uint high, uint low) => $"0x{high:X8}_0x{low:X8}";

        static string LuidFromHex(string highHex, string lowHex) =>
            MakeLuidKey(ParseHex(highHex), ParseHex(lowHex));

        static uint ParseHex(string s) =>
            uint.Parse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        public GpuSnapshot Sample()
        {
            var snap = new GpuSnapshot();
            long now = DateTime.UtcNow.Ticks;
            long wallElapsed = _prevWallTicks == 0 ? 0 : now - _prevWallTicks;
            _prevWallTicks = now;

            try { ReadEngines(snap, wallElapsed); }
            catch (Exception ex)
            {
                snap.CountersAvailable = false;
                snap.Error = ex.Message;
            }
            try { ReadProcessMemory(snap); } catch (Exception ex) { Log.Warn("process memory counters", ex); }
            try { ReadAdapterMemory(snap); } catch (Exception ex) { Log.Warn("adapter memory counters", ex); }
            try { _nvidia.Apply(snap); } catch (Exception ex) { Log.Warn("NVIDIA driver data", ex); }
            snap.NvidiaState = _nvidia.State;
            return snap;
        }

        void ReadEngines(GpuSnapshot snap, long wallElapsed)
        {
            var category = new PerformanceCounterCategory("GPU Engine");
            InstanceDataCollectionCollection all = category.ReadCategory();
            InstanceDataCollection? util = all["Utilization Percentage"];
            if (util == null)
                throw new InvalidOperationException("The 'GPU Engine' counters are missing on this PC.");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var engineSum = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var engineInfo = new Dictionary<string, (string Luid, string Type)>(StringComparer.OrdinalIgnoreCase);

            foreach (InstanceData inst in util.Values)
            {
                string name = inst.InstanceName;
                Match m = EngineRx.Match(name);
                if (!m.Success) continue;
                seen.Add(name);

                int pid = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                string luid = LuidFromHex(m.Groups[2].Value, m.Groups[3].Value);
                string engineId = $"{luid}|{m.Groups[4].Value}|{m.Groups[5].Value}";
                string type = FriendlyEngine(m.Groups[6].Value);

                CounterSample s = inst.Sample;
                double pct = 0;
                if (_prev.TryGetValue(name, out var p))
                {
                    long dRaw = s.RawValue - p.Raw;
                    long dT = (s.TimeStamp100nSec > 0 && p.Ts > 0) ? s.TimeStamp100nSec - p.Ts : wallElapsed;
                    if (dRaw > 0 && dT > 0) pct = Math.Min(100.0, dRaw * 100.0 / dT);
                }
                _prev[name] = (s.RawValue, s.TimeStamp100nSec);

                // Per process: keep the busiest engine (Task Manager's rule).
                if (!snap.Processes.TryGetValue(pid, out var proc))
                {
                    proc = new ProcessGpuUsage { Pid = pid, Luid = luid };
                    snap.Processes[pid] = proc;
                }
                if (pct > proc.Utilization)
                {
                    proc.Utilization = pct;
                    proc.TopEngine = type;
                    proc.Luid = luid;
                }
                proc.ByEngineType.TryGetValue(type, out double prevType);
                proc.ByEngineType[type] = Math.Max(prevType, pct);

                // Per adapter engine: add up every process using it.
                engineSum.TryGetValue(engineId, out double sum);
                engineSum[engineId] = sum + pct;
                engineInfo[engineId] = (luid, type);
            }

            foreach (var (engineId, sum) in engineSum)
            {
                var (luid, type) = engineInfo[engineId];
                if (!snap.Adapters.TryGetValue(luid, out var adapter))
                {
                    adapter = new AdapterUsage { Luid = luid };
                    snap.Adapters[luid] = adapter;
                }
                double v = Math.Min(100.0, sum);
                adapter.ByEngineType.TryGetValue(type, out double prevType);
                adapter.ByEngineType[type] = Math.Max(prevType, v);
                if (v > adapter.Utilization) adapter.Utilization = v;
            }

            // Forget counters of processes that have exited.
            foreach (var key in _prev.Keys.Where(k => !seen.Contains(k)).ToList())
                _prev.Remove(key);
        }

        static void ReadProcessMemory(GpuSnapshot snap)
        {
            var category = new PerformanceCounterCategory("GPU Process Memory");
            InstanceDataCollectionCollection all = category.ReadCategory();
            AddProcessMemory(snap, all["Dedicated Usage"], dedicated: true);
            AddProcessMemory(snap, all["Shared Usage"], dedicated: false);
        }

        static void AddProcessMemory(GpuSnapshot snap, InstanceDataCollection? data, bool dedicated)
        {
            if (data == null) return;
            foreach (InstanceData inst in data.Values)
            {
                Match m = ProcMemRx.Match(inst.InstanceName);
                if (!m.Success) continue;
                int pid = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                string luid = LuidFromHex(m.Groups[2].Value, m.Groups[3].Value);
                if (!snap.Processes.TryGetValue(pid, out var proc))
                {
                    proc = new ProcessGpuUsage { Pid = pid, Luid = luid };
                    snap.Processes[pid] = proc;
                }
                if (dedicated) proc.DedicatedBytes += inst.RawValue;
                else proc.SharedBytes += inst.RawValue;

                // An idle process has no busiest engine, so show it on the GPU holding most of its memory.
                if (proc.Utilization <= 0 && inst.RawValue > proc.BestAdapterMemory)
                {
                    proc.BestAdapterMemory = inst.RawValue;
                    proc.Luid = luid;
                }
            }
        }

        static void ReadAdapterMemory(GpuSnapshot snap)
        {
            var category = new PerformanceCounterCategory("GPU Adapter Memory");
            InstanceDataCollectionCollection all = category.ReadCategory();
            AddAdapterMemory(snap, all["Dedicated Usage"], dedicated: true);
            AddAdapterMemory(snap, all["Shared Usage"], dedicated: false);
        }

        static void AddAdapterMemory(GpuSnapshot snap, InstanceDataCollection? data, bool dedicated)
        {
            if (data == null) return;
            foreach (InstanceData inst in data.Values)
            {
                Match m = AdapterMemRx.Match(inst.InstanceName);
                if (!m.Success) continue;
                string luid = LuidFromHex(m.Groups[1].Value, m.Groups[2].Value);
                if (!snap.Adapters.TryGetValue(luid, out var adapter))
                {
                    adapter = new AdapterUsage { Luid = luid };
                    snap.Adapters[luid] = adapter;
                }
                if (dedicated) adapter.DedicatedUsedBytes += inst.RawValue;
                else adapter.SharedUsedBytes += inst.RawValue;
            }
        }

        static string FriendlyEngine(string raw)
        {
            string t = raw.Trim();
            if (t.Length == 0) return "Other";
            string s = t.Replace(" ", "");
            if (s.StartsWith("3D", StringComparison.OrdinalIgnoreCase)) return "3D";
            if (s.StartsWith("VideoDecode", StringComparison.OrdinalIgnoreCase)) return "Video Decode";
            if (s.StartsWith("VideoEncode", StringComparison.OrdinalIgnoreCase)) return "Video Encode";
            if (s.StartsWith("VideoProcessing", StringComparison.OrdinalIgnoreCase)) return "Video Processing";
            if (s.StartsWith("Compute", StringComparison.OrdinalIgnoreCase)) return "Compute";
            if (s.StartsWith("Copy", StringComparison.OrdinalIgnoreCase)) return "Copy";
            if (s.StartsWith("Graphics", StringComparison.OrdinalIgnoreCase)) return "3D";
            return t;
        }
    }
}
