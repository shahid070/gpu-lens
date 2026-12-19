using System;
using System.Collections.Generic;
using System.Linq;

namespace GpuLens.Core
{
    public enum NvidiaState
    {
        /// <summary>No NVIDIA GPU in this PC.</summary>
        None,
        /// <summary>NVIDIA's driver data is being read.</summary>
        Live,
        /// <summary>The GPU is powered down to save battery; it reads as idle.</summary>
        Asleep,
        /// <summary>There is an NVIDIA GPU but its driver data can't be read.</summary>
        NoData,
    }

    /// <summary>
    /// Adds NVIDIA's own driver data (NVML) to a snapshot, so CUDA work that Windows' counters
    /// miss (AI models, miners, renderers) is still seen.
    ///
    /// Laptop NVIDIA GPUs power down when idle. While asleep NVML returns errors (e.g. 999), and
    /// after the GPU wakes an old connection can keep returning errors or silently report 0%.
    /// So the connection is refreshed whenever Windows shows NVIDIA memory jumping (something just
    /// started using the GPU, so it is awake anyway), with a rare timed retry as a backup.
    /// </summary>
    public sealed class NvidiaMonitor
    {
        const long MemoryJumpBytes = 64L * 1024 * 1024;
        static readonly TimeSpan MinRefreshGap = TimeSpan.FromSeconds(20);
        static readonly TimeSpan BackupRetry = TimeSpan.FromMinutes(5);

        NvmlReader? _nvml;
        readonly Dictionary<int, string> _luidByDevice = new();
        List<AdapterInfo> _adapters = new();
        int _failures;
        bool _asleep;
        long _memBaseline = long.MaxValue;
        DateTime _lastConnect = DateTime.MinValue;

        public NvidiaState State { get; private set; } = NvidiaState.None;
        public IReadOnlyCollection<string> Luids => _adapters.Select(a => a.Luid).ToList();

        public void Attach(IEnumerable<AdapterInfo> adapters)
        {
            _adapters = adapters.Where(a => a.VendorId == 0x10DE && !a.IsSoftware).ToList();
            Connect();
            State = _adapters.Count == 0 ? NvidiaState.None : _luidByDevice.Count > 0 ? NvidiaState.Live : NvidiaState.NoData;
        }

        void Connect()
        {
            _lastConnect = DateTime.UtcNow;
            _luidByDevice.Clear();
            _nvml?.Dispose();
            _nvml = null;
            if (_adapters.Count == 0) return;

            _nvml = NvmlReader.TryCreate();
            if (_nvml == null) return;
            for (int i = 0; i < _nvml.DeviceCount; i++)
            {
                string name = _nvml.DeviceNames[i];
                AdapterInfo? match = _adapters.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))
                                     ?? (_adapters.Count == 1 && _nvml.DeviceCount == 1 ? _adapters[0] : null);
                if (match != null) _luidByDevice[i] = match.Luid;
            }
        }

        public void Apply(GpuSnapshot snap)
        {
            if (_adapters.Count == 0)
            {
                State = NvidiaState.None;
                return;
            }

            long memory = _adapters.Sum(a => snap.Adapters.TryGetValue(a.Luid, out var u) ? u.DedicatedUsedBytes : 0);
            if (memory < _memBaseline) _memBaseline = memory;

            bool startedBeingUsed = memory > _memBaseline + MemoryJumpBytes;
            if (startedBeingUsed && DateTime.UtcNow - _lastConnect > MinRefreshGap)
            {
                _memBaseline = memory;
                Connect();
                _asleep = false;
                _failures = 0;
                Log.Write("nvidia.log", "NVIDIA GPU started being used: refreshed the connection to the NVIDIA driver" +
                                        (_luidByDevice.Count > 0 ? "." : " (not available)."));
            }

            if (_nvml == null || _luidByDevice.Count == 0)
            {
                if (DateTime.UtcNow - _lastConnect > BackupRetry) Connect();
                if (_nvml == null || _luidByDevice.Count == 0)
                {
                    State = NvidiaState.NoData;
                    return;
                }
            }

            bool anyRead = false;
            foreach (var (device, luid) in _luidByDevice)
            {
                if (!_nvml.TryRead(device, out uint gpuPercent, out var processes))
                {
                    if (!_asleep)
                    {
                        _asleep = true;
                        Log.Write("nvidia.log", $"NVIDIA GPU asleep or not answering (NVML error {_nvml.LastError}). Will reconnect when it wakes.");
                    }
                    continue;
                }
                anyRead = true;
                AddToSnapshot(snap, luid, gpuPercent, processes);
            }

            if (anyRead)
            {
                if (_asleep) Log.Write("nvidia.log", "NVIDIA driver data working again.");
                _asleep = false;
                _failures = 0;
                State = NvidiaState.Live;
                return;
            }

            State = NvidiaState.Asleep;
            if (++_failures >= 3 && DateTime.UtcNow - _lastConnect > BackupRetry)
            {
                Connect();
                _failures = 0;
            }
        }

        static void AddToSnapshot(GpuSnapshot snap, string luid, uint gpuPercent, List<(int Pid, double Sm)> processes)
        {
            if (!snap.Adapters.TryGetValue(luid, out var adapter))
            {
                adapter = new AdapterUsage { Luid = luid };
                snap.Adapters[luid] = adapter;
            }
            adapter.Utilization = Math.Max(adapter.Utilization, gpuPercent);

            double hiddenCompute = 0;
            foreach (var (pid, sm) in processes)
            {
                if (!snap.Processes.TryGetValue(pid, out var proc))
                {
                    proc = new ProcessGpuUsage { Pid = pid, Luid = luid };
                    snap.Processes[pid] = proc;
                }
                // Only step in where Windows clearly missed the work (CUDA), so games keep their "3D" label.
                if (sm <= proc.Utilization + 10) continue;
                proc.Utilization = sm;
                proc.TopEngine = "Compute";
                proc.Luid = luid;
                proc.ByEngineType.TryGetValue("Compute", out double prevCompute);
                proc.ByEngineType["Compute"] = Math.Max(prevCompute, sm);
                hiddenCompute += sm;
            }

            if (hiddenCompute > 0)
            {
                adapter.ByEngineType.TryGetValue("Compute", out double prev);
                adapter.ByEngineType["Compute"] = Math.Max(prev, Math.Min(100, hiddenCompute));
            }
        }
    }
}
