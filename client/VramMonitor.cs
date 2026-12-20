using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace MipmapManager
{
    /// <summary>
    /// Reads VRAM on a background thread once a second, so the game thread never waits on Windows.
    /// - SystemUsedMb: all processes' dedicated GPU memory on the game's adapter (same as Task Manager),
    ///   from the "GPU Adapter Memory\Dedicated Usage" performance counter.
    /// - ProcessUsedMb / ProcessBudgetMb: Tarkov's own usage and the budget Windows gives it (DXGI).
    /// - TotalMb: the card's physical dedicated VRAM.
    /// </summary>
    internal sealed class VramMonitor : IDisposable
    {
        public volatile float SystemUsedMb;
        public volatile float ProcessUsedMb;
        public volatile float ProcessBudgetMb;
        public volatile bool HasSystem;
        public volatile bool HasProcess;
        public float TotalMb { get; private set; }
        public string AdapterName { get; private set; } = "Unknown GPU";
        public string LastError { get; private set; }

        private IntPtr _adapter3 = IntPtr.Zero;
        private QueryVideoMemoryInfoDelegate _queryVideoMemoryInfo;
        private string _luidPrefix;
        private IntPtr _pdhQuery = IntPtr.Zero;
        private IntPtr _pdhCounter = IntPtr.Zero;
        private IntPtr _pdhBuffer = IntPtr.Zero;
        private uint _pdhBufferSize;

        private Thread _thread;
        private volatile bool _running;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);

        #region Native

        [StructLayout(LayoutKind.Sequential)]
        private struct DXGI_QUERY_VIDEO_MEMORY_INFO
        {
            public ulong Budget;
            public ulong CurrentUsage;
            public ulong AvailableForReservation;
            public ulong CurrentReservation;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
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
            public uint LuidLowPart;
            public int LuidHighPart;
            public uint Flags;
        }

        private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters1Delegate(IntPtr self, uint index, out IntPtr adapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc1Delegate(IntPtr self, out DXGI_ADAPTER_DESC1 desc);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryVideoMemoryInfoDelegate(IntPtr self, uint nodeIndex, int segmentGroup, out DXGI_QUERY_VIDEO_MEMORY_INFO info);

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQueryW(string dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);

        private const uint PDH_FMT_LARGE = 0x00000400;
        private const uint PDH_MORE_DATA = 0x800007D2;

        #endregion

        public void Start()
        {
            InitDxgi();
            InitPdh();

            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "MipmapManager VRAM", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        private void InitDxgi()
        {
            IntPtr factory = IntPtr.Zero;
            try
            {
                Guid iidFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                if (CreateDXGIFactory1(ref iidFactory1, out factory) != 0 || factory == IntPtr.Zero)
                {
                    LastError = "CreateDXGIFactory1 failed";
                    return;
                }

                var enumAdapters1 = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(
                    Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory), 12 * IntPtr.Size));

                // Pick the hardware adapter with the most dedicated VRAM (the gaming GPU, not an iGPU).
                IntPtr best = IntPtr.Zero;
                DXGI_ADAPTER_DESC1 bestDesc = default;
                for (uint i = 0; i < 16; i++)
                {
                    if (enumAdapters1(factory, i, out IntPtr adapter) != 0 || adapter == IntPtr.Zero)
                        break;

                    var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(
                        Marshal.ReadIntPtr(Marshal.ReadIntPtr(adapter), 10 * IntPtr.Size));

                    if (getDesc1(adapter, out DXGI_ADAPTER_DESC1 desc) == 0 &&
                        (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) == 0 &&
                        (best == IntPtr.Zero || desc.DedicatedVideoMemory.ToUInt64() > bestDesc.DedicatedVideoMemory.ToUInt64()))
                    {
                        if (best != IntPtr.Zero) Marshal.Release(best);
                        best = adapter;
                        bestDesc = desc;
                    }
                    else
                    {
                        Marshal.Release(adapter);
                    }
                }

                if (best == IntPtr.Zero)
                {
                    LastError = "No hardware GPU adapter found";
                    return;
                }

                TotalMb = bestDesc.DedicatedVideoMemory.ToUInt64() / (1024f * 1024f);
                AdapterName = (bestDesc.Description ?? "GPU").Trim();
                _luidPrefix = string.Format("luid_0x{0:X8}_0x{1:X8}", bestDesc.LuidHighPart, bestDesc.LuidLowPart);

                Guid iidAdapter3 = new Guid("645967A4-1392-4310-A798-8053CE3E93FD");
                Marshal.QueryInterface(best, ref iidAdapter3, out _adapter3);
                Marshal.Release(best);

                if (_adapter3 != IntPtr.Zero)
                {
                    _queryVideoMemoryInfo = Marshal.GetDelegateForFunctionPointer<QueryVideoMemoryInfoDelegate>(
                        Marshal.ReadIntPtr(Marshal.ReadIntPtr(_adapter3), 14 * IntPtr.Size));
                }
            }
            catch (Exception ex)
            {
                LastError = "DXGI: " + ex.Message;
            }
            finally
            {
                if (factory != IntPtr.Zero) Marshal.Release(factory);
            }
        }

        private void InitPdh()
        {
            try
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery) != 0)
                {
                    _pdhQuery = IntPtr.Zero;
                    LastError = "PdhOpenQuery failed";
                    return;
                }

                if (PdhAddEnglishCounterW(_pdhQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _pdhCounter) != 0)
                {
                    LastError = "GPU Adapter Memory counter unavailable";
                    PdhCloseQuery(_pdhQuery);
                    _pdhQuery = IntPtr.Zero;
                    _pdhCounter = IntPtr.Zero;
                    return;
                }

                PdhCollectQueryData(_pdhQuery);
            }
            catch (Exception ex)
            {
                LastError = "PDH: " + ex.Message;
                _pdhQuery = IntPtr.Zero;
                _pdhCounter = IntPtr.Zero;
            }
        }

        /// <summary>Ask the thread to sample right away instead of waiting for the next second.</summary>
        public void Poke() => _wake.Set();

        private void Loop()
        {
            while (_running)
            {
                try
                {
                    SampleDxgi();
                    SamplePdh();
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                }
                _wake.WaitOne(1000);
            }
        }

        private void SampleDxgi()
        {
            if (_adapter3 == IntPtr.Zero || _queryVideoMemoryInfo == null) return;
            if (_queryVideoMemoryInfo(_adapter3, 0, 0, out DXGI_QUERY_VIDEO_MEMORY_INFO info) == 0)
            {
                ProcessUsedMb = info.CurrentUsage / (1024f * 1024f);
                ProcessBudgetMb = info.Budget / (1024f * 1024f);
                HasProcess = true;
            }
        }

        private void SamplePdh()
        {
            if (_pdhQuery == IntPtr.Zero) return;
            if (PdhCollectQueryData(_pdhQuery) != 0) return;

            uint size = _pdhBufferSize;
            uint status = PdhGetFormattedCounterArrayW(_pdhCounter, PDH_FMT_LARGE, ref size, out uint count, _pdhBuffer);
            if (status == PDH_MORE_DATA)
            {
                if (_pdhBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_pdhBuffer);
                _pdhBufferSize = size + 256;
                _pdhBuffer = Marshal.AllocHGlobal((int)_pdhBufferSize);
                size = _pdhBufferSize;
                status = PdhGetFormattedCounterArrayW(_pdhCounter, PDH_FMT_LARGE, ref size, out count, _pdhBuffer);
            }
            if (status != 0 || _pdhBuffer == IntPtr.Zero) return;

            // PDH_FMT_COUNTERVALUE_ITEM_W: { LPWSTR szName; { DWORD CStatus; union { LONG; double; LONGLONG; ... } } }
            int itemSize = IntPtr.Size == 8 ? 24 : 16;
            int valueOffset = IntPtr.Size == 8 ? 16 : 8;
            long matched = 0, largest = 0;
            bool anyMatch = false;

            for (int i = 0; i < count; i++)
            {
                IntPtr item = new IntPtr(_pdhBuffer.ToInt64() + (long)i * itemSize);
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                long value = Marshal.ReadInt64(item, valueOffset);
                if (value > largest) largest = value;
                if (_luidPrefix != null && name != null && name.StartsWith(_luidPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    matched += value;
                    anyMatch = true;
                }
            }

            SystemUsedMb = (anyMatch ? matched : largest) / (1024f * 1024f);
            HasSystem = true;
        }

        public void Dispose()
        {
            _running = false;
            _wake.Set();
            try { _thread?.Join(2000); } catch { }

            if (_adapter3 != IntPtr.Zero) { Marshal.Release(_adapter3); _adapter3 = IntPtr.Zero; }
            if (_pdhQuery != IntPtr.Zero) { PdhCloseQuery(_pdhQuery); _pdhQuery = IntPtr.Zero; }
            if (_pdhBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(_pdhBuffer); _pdhBuffer = IntPtr.Zero; }
        }
    }
}
