using System.Runtime.InteropServices;

namespace MipmapManager.Server;

/// <summary>Finds the hardware GPU with the most dedicated VRAM through DXGI (same method as the client plugin).</summary>
internal sealed record GpuInfo(string Name, float VramMb)
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLowPart;
        public int LuidHighPart;
        public uint Flags;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(IntPtr self, uint index, out IntPtr adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1Delegate(IntPtr self, out DXGI_ADAPTER_DESC1 desc);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    public static GpuInfo? Detect()
    {
        if (!OperatingSystem.IsWindows()) return null;
        IntPtr factory = IntPtr.Zero;
        try
        {
            Guid iid = new("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iid, out factory) != 0 || factory == IntPtr.Zero) return null;
            var enumAdapters = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(
                Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory), 12 * IntPtr.Size));

            GpuInfo? best = null;
            for (uint i = 0; i < 16; i++)
            {
                if (enumAdapters(factory, i, out IntPtr adapter) != 0 || adapter == IntPtr.Zero) break;
                try
                {
                    var getDesc = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(
                        Marshal.ReadIntPtr(Marshal.ReadIntPtr(adapter), 10 * IntPtr.Size));
                    if (getDesc(adapter, out var d) == 0 && (d.Flags & 2) == 0)
                    {
                        float mb = d.DedicatedVideoMemory / (1024f * 1024f);
                        if (best == null || mb > best.VramMb) best = new GpuInfo((d.Description ?? "GPU").Trim(), mb);
                    }
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
            return best;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (factory != IntPtr.Zero) Marshal.Release(factory);
        }
    }
}
