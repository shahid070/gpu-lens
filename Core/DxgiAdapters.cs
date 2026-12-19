using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GpuLens.Core
{
    public sealed record AdapterInfo(
        string Luid, string Name, long DedicatedVideoMemory, long SharedSystemMemory, uint VendorId, bool IsSoftware)
    {
        public string VendorName => VendorId switch
        {
            0x10DE => "NVIDIA",
            0x1002 or 0x1022 => "AMD",
            0x8086 => "Intel",
            0x1414 => "Microsoft",
            0x5143 => "Qualcomm",
            _ => "GPU",
        };
    }

    /// <summary>
    /// Lists the PC's GPUs through DXGI, so counter LUIDs can be shown as real names
    /// ("NVIDIA GeForce RTX 3050") instead of hex IDs.
    /// </summary>
    public static class DxgiAdapters
    {
        public static List<AdapterInfo> Enumerate()
        {
            var list = new List<AdapterInfo>();
            object? factoryObj = null;
            try
            {
                Guid iid = typeof(IDXGIFactory1).GUID;
                if (CreateDXGIFactory1(ref iid, out factoryObj) != 0 || factoryObj is not IDXGIFactory1 factory)
                    return list;

                for (uint i = 0; i < 16; i++)
                {
                    if (factory.EnumAdapters1(i, out IDXGIAdapter1? adapter) != 0 || adapter == null) break;
                    try
                    {
                        if (adapter.GetDesc1(out DXGI_ADAPTER_DESC1 d) == 0)
                        {
                            string luid = GpuSampler.MakeLuidKey(unchecked((uint)d.AdapterLuidHigh), d.AdapterLuidLow);
                            if (!list.Exists(a => a.Luid == luid))
                            {
                                list.Add(new AdapterInfo(
                                    luid,
                                    (d.Description ?? "GPU").Trim(),
                                    (long)d.DedicatedVideoMemory,
                                    (long)d.SharedSystemMemory,
                                    d.VendorId,
                                    (d.Flags & 2) != 0)); // DXGI_ADAPTER_FLAG_SOFTWARE
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(adapter);
                    }
                }
            }
            catch
            {
                // No DXGI (very unusual). The app still works, just with generic GPU names.
            }
            finally
            {
                if (factoryObj != null && Marshal.IsComObject(factoryObj)) Marshal.ReleaseComObject(factoryObj);
            }
            return list;
        }

        [DllImport("dxgi.dll")]
        static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public uint AdapterLuidLow;
            public int AdapterLuidHigh;
            public uint Flags;
        }

        // Only the vtable order matters for the placeholder methods; they are never called.
        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIFactory1
        {
            void SetPrivateData();
            void SetPrivateDataInterface();
            void GetPrivateData();
            void GetParent();
            void EnumAdapters();
            void MakeWindowAssociation();
            void GetWindowAssociation();
            void CreateSwapChain();
            void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1? adapter);
            [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool IsCurrent();
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIAdapter1
        {
            void SetPrivateData();
            void SetPrivateDataInterface();
            void GetPrivateData();
            void GetParent();
            void EnumOutputs();
            void GetDesc();
            void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
        }
    }
}
