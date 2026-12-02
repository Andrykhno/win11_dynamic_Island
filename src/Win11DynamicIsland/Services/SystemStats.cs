using System.Runtime.InteropServices;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

public readonly record struct StatsSample(bool Valid, double Cpu, double Gpu, double RamPercent, double RamUsedGb, double RamTotalGb);

/// <summary>
/// Нагрузка ПК: ЦП (GetSystemTimes), ГП (счётчики PDH «GPU Engine», 3D), ОЗУ (GlobalMemoryStatusEx).
/// Считается только когда спрашивают, фоновых опросов нет.
/// </summary>
public sealed class SystemStats : IDisposable
{
    private IntPtr _query, _gpuCounter;
    private long _idle, _kernel, _user;
    private DateTime _last = DateTime.MinValue;

    /// <summary>Снять замер. Первый замер (или после долгой паузы) только «заряжает» счётчики и возвращает Valid=false.</summary>
    public StatsSample Sample()
    {
        var now = DateTime.UtcNow;
        var fresh = now - _last < TimeSpan.FromSeconds(5);
        _last = now;

        // ЦП
        double cpu = 0;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var dIdle = idle - _idle;
            var dTotal = kernel - _kernel + (user - _user); // kernel включает idle
            if (dTotal > 0) cpu = Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
            _idle = idle; _kernel = kernel; _user = user;
        }

        // ГП
        var gpu = SampleGpu();

        // ОЗУ
        var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        double ramPct = 0, used = 0, total = 0;
        if (GlobalMemoryStatusEx(ref ms))
        {
            total = ms.ullTotalPhys / 1073741824.0;
            used = (ms.ullTotalPhys - ms.ullAvailPhys) / 1073741824.0;
            ramPct = ms.dwMemoryLoad;
        }

        return new StatsSample(fresh, cpu, gpu ?? 0, ramPct, used, total);
    }

    private double? SampleGpu()
    {
        try
        {
            if (_query == IntPtr.Zero)
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return null; }
                if (PdhAddEnglishCounter(_query, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out _gpuCounter) != 0)
                {
                    Log.Warn("Счётчик нагрузки видеокарты недоступен");
                    PdhCloseQuery(_query);
                    _query = IntPtr.Zero;
                    return null;
                }
            }
            if (PdhCollectQueryData(_query) != 0) return null;

            uint size = 0;
            var r = PdhGetFormattedCounterArray(_gpuCounter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out _, IntPtr.Zero);
            if (r != PDH_MORE_DATA || size == 0) return 0;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(_gpuCounter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out var count, buf) != 0) return null;
                double sum = 0;
                var item = 8 + 16; // указатель на имя + PDH_FMT_COUNTERVALUE
                for (var i = 0; i < count; i++)
                {
                    var off = i * item;
                    var status = Marshal.ReadInt32(buf, off + 8);
                    if (status != 0) continue;
                    sum += BitConverter.Int64BitsToDouble(Marshal.ReadInt64(buf, off + 16));
                }
                return Math.Clamp(sum, 0, 100);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Ошибка чтения нагрузки ГП: " + ex.Message);
            return null;
        }
    }

    /// <summary>Пересоздать счётчики ГП (новые процессы появляются как новые экземпляры).</summary>
    public void Reset()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = _gpuCounter = IntPtr.Zero;
        _last = DateTime.MinValue;
    }

    public void Dispose() => Reset();

    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_FMT_NOCAP100 = 0x00008000;
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX ms);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint count, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);
}
