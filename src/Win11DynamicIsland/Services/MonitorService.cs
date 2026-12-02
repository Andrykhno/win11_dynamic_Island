using System.Runtime.InteropServices;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

public sealed class MonitorInfo
{
    public string Name { get; init; } = "";
    public IntPtr Physical { get; init; }
    /// <summary>Windows device name (\\.\DISPLAY1), used for the gamma ramp.</summary>
    public string Device { get; init; } = "";
    public bool IsPrimary { get; init; }
    public bool Supported { get; set; }
    public int Min { get; set; }
    public int Max { get; set; } = 100;
    public int Current { get; set; }
    public int Percent => Max > Min ? (int)Math.Round(100.0 * (Current - Min) / (Max - Min)) : 0;
}

/// <summary>
/// Monitor brightness over DDC/CI (dxva2). Calls are slow (tens of ms), so everything runs in the background
/// and slider changes are coalesced into the latest value.
/// </summary>
public sealed class MonitorService : IDisposable
{
    private readonly List<MonitorInfo> _monitors = new();
    private readonly object _gate = new();
    private readonly Dictionary<IntPtr, int> _pending = new();
    private Task? _worker;

    public IReadOnlyList<MonitorInfo> Monitors { get { lock (_gate) return _monitors.ToList(); } }

    /// <summary>Re-read the monitors (in the background).</summary>
    public Task RefreshAsync() => Task.Run(() =>
    {
        var list = new List<MonitorInfo>();
        var names = FriendlyNames();
        var index = 0;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMon, _, _, _) =>
        {
            index++;
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            GetMonitorInfo(hMon, ref mi);
            names.TryGetValue(mi.szDevice, out var friendly);
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out var count) || count == 0) return true;
            var arr = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, arr)) return true;
            for (var i = 0; i < arr.Length; i++)
            {
                var m = new MonitorInfo
                {
                    Name = !string.IsNullOrWhiteSpace(friendly) ? friendly! : Win11DynamicIsland.Ui.Loc.F("Монитор {0}", index),
                    Physical = arr[i].hPhysicalMonitor,
                    Device = mi.szDevice,
                    IsPrimary = (mi.dwFlags & 1) != 0,
                };
                if (GetMonitorBrightness(m.Physical, out var min, out var cur, out var max))
                {
                    m.Supported = true;
                    m.Min = (int)min; m.Max = (int)max; m.Current = (int)cur;
                }
                list.Add(m);
            }
            return true;
        }, IntPtr.Zero);

        lock (_gate)
        {
            foreach (var old in _monitors) DestroyPhysicalMonitor(old.Physical);
            _monitors.Clear();
            _monitors.AddRange(list);
        }
    });

    /// <summary>Set brightness in percent. Rapid repeats are coalesced into one value.</summary>
    public void SetPercent(MonitorInfo m, int percent)
    {
        if (!m.Supported) return;
        var value = m.Min + (int)Math.Round((m.Max - m.Min) * Math.Clamp(percent, 0, 100) / 100.0);
        m.Current = value;
        lock (_gate)
        {
            _pending[m.Physical] = value;
            if (_worker == null || _worker.IsCompleted) _worker = Task.Run(Flush);
        }
    }

    private void Flush()
    {
        while (true)
        {
            KeyValuePair<IntPtr, int>[] batch;
            lock (_gate)
            {
                if (_pending.Count == 0) return;
                batch = _pending.ToArray();
                _pending.Clear();
            }
            foreach (var (h, v) in batch)
            {
                if (!SetMonitorBrightness(h, (uint)v)) Log.Warn("Monitor rejected the brightness value");
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var m in _monitors) DestroyPhysicalMonitor(m.Physical);
            _monitors.Clear();
        }
    }

    // ── Monitor names (as shown in Settings): QueryDisplayConfig ──
    private static Dictionary<string, string> FriendlyNames()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pc, out var mc) != 0) return map;
            var paths = new DISPLAYCONFIG_PATH_INFO[pc];
            var modes = new DISPLAYCONFIG_MODE_INFO[mc];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pc, paths, ref mc, modes, IntPtr.Zero) != 0) return map;
            for (var i = 0; i < pc; i++)
            {
                var src = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                src.header.type = 1; // GET_SOURCE_NAME
                src.header.size = Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
                src.header.adapterId = paths[i].sourceInfo.adapterId;
                src.header.id = paths[i].sourceInfo.id;
                if (DisplayConfigGetDeviceInfo(ref src) != 0) continue;

                var tgt = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                tgt.header.type = 2; // GET_TARGET_NAME
                tgt.header.size = Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                tgt.header.adapterId = paths[i].targetInfo.adapterId;
                tgt.header.id = paths[i].targetInfo.id;
                if (DisplayConfigGetDeviceInfo(ref tgt) != 0) continue;
                if (!string.IsNullOrWhiteSpace(tgt.monitorFriendlyDeviceName))
                    map[src.viewGdiDeviceName] = tgt.monitorFriendlyDeviceName;
            }
        }
        catch (Exception ex) { Log.Warn("Monitor names: " + ex.Message); }
        return map;
    }

    private const uint QDC_ONLY_ACTIVE_PATHS = 2;

    [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation;
        public uint scaling; public uint refreshNum; public uint refreshDen; public uint scanLineOrdering; public int targetAvailable; public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO { public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo; public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo; public uint flags; }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO { }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER { public int type; public int size; public LUID adapterId; public uint id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags; public uint outputTechnology; public ushort edidManufactureId; public ushort edidProductCodeId; public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint pc, [Out] DISPLAYCONFIG_PATH_INFO[] paths, ref uint mc, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME req);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME req);

    // ── DDC/CI ──
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR { public IntPtr hPhysicalMonitor; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string description; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize; public Native.RECT rcMonitor; public Native.RECT rcWork; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFOEX mi);
    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMon, out uint count);
    [DllImport("dxva2.dll")] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMon, uint count, [Out] PHYSICAL_MONITOR[] arr);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitor(IntPtr h);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(IntPtr h, out uint min, out uint cur, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(IntPtr h, uint value);
}
