using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace GpuLens.Core
{
    /// <summary>
    /// Reads NVIDIA's own usage numbers through NVML (nvml.dll, installed with every NVIDIA driver;
    /// the same data nvidia-smi shows). Needed because on many PCs Windows' GPU counters report 0%
    /// for CUDA work (AI models, miners, renderers), even when the GPU is fully busy.
    /// </summary>
    public sealed class NvmlReader : IDisposable
    {
        const int Success = 0;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ShutdownFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetCountFn(out uint count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetHandleFn(uint index, out IntPtr device);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetNameFn(IntPtr device, [Out] byte[] name, uint length);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetUtilizationFn(IntPtr device, out Utilization utilization);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int GetProcessUtilizationFn(IntPtr device, [In, Out] ProcessSample[]? samples, ref uint count, ulong lastSeenTimeStamp);

        [StructLayout(LayoutKind.Sequential)]
        struct Utilization
        {
            public uint Gpu;
            public uint Memory;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ProcessSample
        {
            public uint Pid;
            public ulong TimeStamp;
            public uint SmUtil;
            public uint MemUtil;
            public uint EncUtil;
            public uint DecUtil;
        }

        readonly IntPtr _lib;
        readonly ShutdownFn _shutdown;
        readonly GetUtilizationFn _getUtilization;
        readonly GetProcessUtilizationFn? _getProcessUtilization;
        readonly IntPtr[] _devices;
        readonly ulong[] _lastSeen;
        readonly ProcessSample[] _buffer = new ProcessSample[256];

        public IReadOnlyList<string> DeviceNames { get; }

        NvmlReader(IntPtr lib, ShutdownFn shutdown, GetUtilizationFn util, GetProcessUtilizationFn? procUtil,
                   IntPtr[] devices, string[] names)
        {
            _lib = lib;
            _shutdown = shutdown;
            _getUtilization = util;
            _getProcessUtilization = procUtil;
            _devices = devices;
            _lastSeen = new ulong[devices.Length];
            DeviceNames = names;
        }

        /// <summary>Returns null when there's no NVIDIA GPU or driver.</summary>
        public static NvmlReader? TryCreate()
        {
            IntPtr lib = IntPtr.Zero;
            try
            {
                if (!NativeLibrary.TryLoad("nvml.dll", out lib))
                {
                    string alt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                              "NVIDIA Corporation", "NVSMI", "nvml.dll");
                    if (!File.Exists(alt) || !NativeLibrary.TryLoad(alt, out lib)) return null;
                }

                T Fn<T>(string name) where T : Delegate =>
                    Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));

                var init = Fn<InitFn>("nvmlInit_v2");
                if (init() != Success) { NativeLibrary.Free(lib); return null; }

                var shutdown = Fn<ShutdownFn>("nvmlShutdown");
                var getCount = Fn<GetCountFn>("nvmlDeviceGetCount_v2");
                var getHandle = Fn<GetHandleFn>("nvmlDeviceGetHandleByIndex_v2");
                var getName = Fn<GetNameFn>("nvmlDeviceGetName");
                var getUtil = Fn<GetUtilizationFn>("nvmlDeviceGetUtilizationRates");
                GetProcessUtilizationFn? getProcUtil = NativeLibrary.TryGetExport(lib, "nvmlDeviceGetProcessUtilization", out IntPtr p)
                    ? Marshal.GetDelegateForFunctionPointer<GetProcessUtilizationFn>(p)
                    : null;

                if (getCount(out uint count) != Success || count == 0)
                {
                    shutdown();
                    NativeLibrary.Free(lib);
                    return null;
                }

                var devices = new List<IntPtr>();
                var names = new List<string>();
                for (uint i = 0; i < count; i++)
                {
                    if (getHandle(i, out IntPtr device) != Success) continue;
                    var buf = new byte[96];
                    string name = getName(device, buf, (uint)buf.Length) == Success
                        ? Encoding.ASCII.GetString(buf).TrimEnd('\0').Trim()
                        : "NVIDIA GPU";
                    devices.Add(device);
                    names.Add(name);
                }
                return new NvmlReader(lib, shutdown, getUtil, getProcUtil, devices.ToArray(), names.ToArray());
            }
            catch
            {
                if (lib != IntPtr.Zero) NativeLibrary.Free(lib);
                return null;
            }
        }

        public int DeviceCount => _devices.Length;

        /// <summary>NVML return code of the last failed call (0 = none).</summary>
        public int LastError { get; private set; }

        /// <summary>Overall GPU % and per-process SM (compute) % since the last call.</summary>
        public bool TryRead(int index, out uint gpuPercent, out List<(int Pid, double Sm)> processes)
        {
            processes = new List<(int, double)>();
            gpuPercent = 0;
            IntPtr device = _devices[index];
            int urc = _getUtilization(device, out Utilization u);
            if (urc != Success)
            {
                LastError = urc;
                return false;
            }
            LastError = 0;
            gpuPercent = u.Gpu;

            if (_getProcessUtilization == null) return true;
            uint count = (uint)_buffer.Length;
            int rc = _getProcessUtilization(device, _buffer, ref count, _lastSeen[index]);
            if (rc != Success || count == 0) return true; // e.g. no new samples: nothing is computing

            var byPid = new Dictionary<int, (double Sum, int N)>();
            ulong newest = _lastSeen[index];
            for (int i = 0; i < count && i < _buffer.Length; i++)
            {
                ProcessSample s = _buffer[i];
                if (s.TimeStamp > newest) newest = s.TimeStamp;
                byPid.TryGetValue((int)s.Pid, out var cur);
                byPid[(int)s.Pid] = (cur.Sum + s.SmUtil, cur.N + 1);
            }
            _lastSeen[index] = newest;
            processes = byPid.Select(kv => (kv.Key, Math.Min(100.0, kv.Value.Sum / kv.Value.N))).ToList();
            return true;
        }

        public void Dispose()
        {
            try { _shutdown(); } catch { /* ignore */ }
            try { NativeLibrary.Free(_lib); } catch { /* ignore */ }
        }
    }
}
