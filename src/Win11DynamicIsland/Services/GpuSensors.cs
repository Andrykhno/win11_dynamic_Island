using System.Runtime.InteropServices;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

public sealed record GpuReading(
    bool Valid, string Name,
    double? Load, double? Temp, double? Hotspot, double? MemTemp,
    double? FanRpm, double? FanPct, double? Power, double? ClockMhz,
    double? VramUsedGb, double? VramTotalGb);

/// <summary>
/// Датчики видеокарты AMD через драйвер (ADL, atiadlxx.dll) — без прав администратора.
/// Видеопамять — счётчики Windows «GPU Adapter Memory».
/// </summary>
public sealed class GpuSensors : IDisposable
{
    // ADLSensorType (Overdrive 8 PMLog)
    private const int CLK_GFX = 1, TEMP_EDGE = 8, TEMP_MEM = 9, FAN_RPM = 14, FAN_PCT = 15,
        ACTIVITY_GFX = 19, ASIC_POWER = 23, TEMP_HOTSPOT = 27, BOARD_POWER = 73; // 73 проверен на RX 9060 XT

    private IntPtr _ctx;
    private int _adapter = -1;
    private string _name = "";
    private bool _tried;
    private double? _vramTotal;
    private IntPtr _pdh, _vramCounter;

    private static readonly AdlMalloc Malloc = size => Marshal.AllocHGlobal(size);

    public GpuReading Read()
    {
        Init();
        double? load = null, temp = null, hot = null, mem = null, rpm = null, pct = null, power = null, clk = null;
        var valid = false;
        if (_ctx != IntPtr.Zero && _adapter >= 0)
        {
            try
            {
                var data = new ADLPMLogDataOutput { size = Marshal.SizeOf<ADLPMLogDataOutput>(), sensors = new ADLSingleSensorData[256] };
                if (ADL2_New_QueryPMLogData_Get(_ctx, _adapter, ref data) == 0)
                {
                    valid = true;
                    double? S(int i) => data.sensors[i].supported != 0 ? data.sensors[i].value : null;
                    load = S(ACTIVITY_GFX);
                    temp = S(TEMP_EDGE);
                    hot = S(TEMP_HOTSPOT);
                    mem = S(TEMP_MEM);
                    rpm = S(FAN_RPM);
                    pct = S(FAN_PCT);
                    power = S(BOARD_POWER) ?? S(ASIC_POWER);
                    clk = S(CLK_GFX);
                }
            }
            catch (Exception ex) { Log.Warn("ADL: " + ex.Message); }
        }
        var (used, total) = Vram();
        return new GpuReading(valid, _name, load, temp, hot, mem, rpm, pct, power, clk, used, total ?? _vramTotal);
    }

    /// <summary>Все поддерживаемые датчики (для отладки: --probe-gpu).</summary>
    public string Dump()
    {
        Init();
        if (_ctx == IntPtr.Zero || _adapter < 0) return "ADL недоступен";
        var data = new ADLPMLogDataOutput { size = Marshal.SizeOf<ADLPMLogDataOutput>(), sensors = new ADLSingleSensorData[256] };
        var r = ADL2_New_QueryPMLogData_Get(_ctx, _adapter, ref data);
        var lines = new List<string> { $"{_name} (adapter {_adapter}), ret={r}" };
        for (var i = 0; i < 256; i++)
            if (data.sensors[i].supported != 0) lines.Add($"{i}: {data.sensors[i].value}");
        return string.Join(Environment.NewLine, lines);
    }

    private void Init()
    {
        if (_tried) return;
        _tried = true;
        try
        {
            if (ADL2_Main_Control_Create(Malloc, 1, out _ctx) != 0) { _ctx = IntPtr.Zero; return; }
            if (ADL2_Adapter_NumberOfAdapters_Get(_ctx, out var n) != 0 || n <= 0) return;
            var size = Marshal.SizeOf<AdapterInfo>();
            var buf = Marshal.AllocHGlobal(size * n);
            try
            {
                if (ADL2_Adapter_AdapterInfo_Get(_ctx, buf, size * n) != 0) return;
                for (var i = 0; i < n; i++)
                {
                    var info = Marshal.PtrToStructure<AdapterInfo>(buf + i * size);
                    if (info.iVendorID != 1002) continue;
                    if (ADL2_Adapter_Active_Get(_ctx, info.iAdapterIndex, out var active) == 0 && active != 0)
                    {
                        _adapter = info.iAdapterIndex;
                        _name = info.strAdapterName.Trim();
                        break;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            if (_adapter >= 0 && ADL2_Adapter_MemoryInfo2_Get(_ctx, _adapter, out var mi) == 0)
            {
                var gb = mi.iMemorySize / 1073741824.0;
                if (gb is >= 1 and <= 64) _vramTotal = Math.Round(gb); // неправдоподобное значение не показываем
            }
        }
        catch (DllNotFoundException) { _ctx = IntPtr.Zero; }
        catch (Exception ex) { Log.Warn("ADL init: " + ex.Message); }
    }

    private (double? Used, double? Total) Vram()
    {
        try
        {
            if (_pdh == IntPtr.Zero)
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out _pdh) != 0) return (null, null);
                PdhAddEnglishCounter(_pdh, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _vramCounter);
            }
            if (PdhCollectQueryData(_pdh) != 0) return (null, null);
            uint size = 0;
            if (PdhGetFormattedCounterArray(_vramCounter, 0x200, ref size, out _, IntPtr.Zero) != unchecked((int)0x800007D2)) return (null, null);
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(_vramCounter, 0x200, ref size, out var count, buf) != 0) return (null, null);
                double max = 0;
                for (var i = 0; i < count; i++)
                {
                    var v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(buf, i * 24 + 16));
                    if (v > max) max = v; // самый занятый адаптер — дискретная видеокарта
                }
                return (max / 1073741824.0, null);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return (null, null); }
    }

    public void Dispose()
    {
        if (_ctx != IntPtr.Zero) ADL2_Main_Control_Destroy(_ctx);
        if (_pdh != IntPtr.Zero) PdhCloseQuery(_pdh);
        _ctx = _pdh = IntPtr.Zero;
    }

    private delegate IntPtr AdlMalloc(int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct ADLSingleSensorData { public int supported; public int value; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ADLPMLogDataOutput
    {
        public int size;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ADLSingleSensorData[] sensors;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct AdapterInfo
    {
        public int iSize; public int iAdapterIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strUDID;
        public int iBusNumber; public int iDeviceNumber; public int iFunctionNumber; public int iVendorID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAdapterName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDisplayName;
        public int iPresent; public int iExist;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDriverPath;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDriverPathExt;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strPNPString;
        public int iOSDisplayIndex;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct ADLMemoryInfo2
    {
        public long iMemorySize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strMemoryType;
        public long iMemoryBandwidth; public long iHyperMemorySize; public long iInvisibleMemorySize; public long iVisibleMemorySize;
    }

    [DllImport("atiadlxx.dll")] private static extern int ADL2_Main_Control_Create(AdlMalloc cb, int enumConnected, out IntPtr ctx);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Main_Control_Destroy(IntPtr ctx);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr ctx, out int n);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr ctx, IntPtr info, int size);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Adapter_Active_Get(IntPtr ctx, int idx, out int active);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Adapter_MemoryInfo2_Get(IntPtr ctx, int idx, out ADLMemoryInfo2 info);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_New_QueryPMLogData_Get(IntPtr ctx, int idx, ref ADLPMLogDataOutput data);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? src, IntPtr user, out IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr c);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArray(IntPtr c, uint fmt, ref uint size, out uint count, IntPtr buf);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr q);
}
