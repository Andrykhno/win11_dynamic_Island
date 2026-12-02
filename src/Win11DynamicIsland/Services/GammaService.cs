using System.Runtime.InteropServices;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

/// <summary>
/// Свой ночной свет и глубокое затемнение через цветовую кривую монитора (как f.lux).
/// Работает без прав администратора; Windows без них разрешает примерно до 3400 K и до 60 % яркости картинки.
/// Если Windows отклоняет кривую, она ослабляется ступенями до допустимой.
/// </summary>
public sealed class GammaService
{
    private readonly Dictionary<string, double> _dim = new(StringComparer.OrdinalIgnoreCase); // устройство → множитель 0.6..1
    private bool _nightOn;
    private int _nightStrength = 50;
    private bool _dirty;

    /// <summary>Разрешён ли полный диапазон кривой (разовая настройка с правами администратора).</summary>
    public static bool Unlocked
    {
        get
        {
            try
            {
                return Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM", "GdiIcmGammaRange", 0) is int v && v >= 256;
            }
            catch { return false; }
        }
    }

    /// <summary>Самая тёмная картинка: без разблокировки Windows не даёт ниже ~60 %.</summary>
    public double MinDim { get; } = Unlocked ? 0.25 : 0.6;

    public bool NightOn => _nightOn;
    public int NightStrength => _nightStrength;

    public void SetNight(bool on, int strength)
    {
        _nightOn = on;
        _nightStrength = Math.Clamp(strength, 0, 100);
        Apply();
    }

    /// <summary>Программное затемнение экрана: 1 — без затемнения, 0.6 — минимум, который позволяет Windows.</summary>
    public void SetDim(string device, double factor)
    {
        _dim[device] = Math.Clamp(factor, MinDim, 1.0);
        Apply(device);
    }

    public double GetDim(string device) => _dim.TryGetValue(device, out var d) ? d : 1.0;

    public bool IsActive => _nightOn || _dim.Values.Any(v => v < 0.999);

    /// <summary>Применить ко всем экранам (или к одному).</summary>
    public void Apply(string? only = null)
    {
        foreach (var dev in Devices())
        {
            if (only != null && !string.Equals(dev, only, StringComparison.OrdinalIgnoreCase)) continue;
            var (r, g, b) = _nightOn ? KelvinToRgb(StrengthToKelvin(_nightStrength)) : (1.0, 1.0, 1.0);
            var dim = GetDim(dev);
            SetRamp(dev, r * dim, g * dim, b * dim);
        }
        _dirty = IsActive;
    }

    /// <summary>Периодически: игры и драйвер иногда сбрасывают кривую.</summary>
    public void Reapply()
    {
        if (_dirty) Apply();
    }

    /// <summary>Вернуть всем экранам обычные цвета (выход, авария, Ctrl+Alt+Shift+R).</summary>
    public static void ResetAll()
    {
        foreach (var dev in Devices()) SetRamp(dev, 1, 1, 1);
    }

    public static int StrengthToKelvin(int s) => (int)Math.Round(6500 - (6500 - (Unlocked ? 1900 : 3400)) * Math.Clamp(s, 0, 100) / 100.0);

    /// <summary>Цвет «белого» для температуры (приближение Таннера Хелланда), нормированный к 1.</summary>
    private static (double R, double G, double B) KelvinToRgb(int kelvin)
    {
        var t = kelvin / 100.0;
        double r, g, b;
        if (t <= 66)
        {
            r = 255;
            g = 99.4708025861 * Math.Log(t) - 161.1195681661;
            b = t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
        }
        else
        {
            r = 329.698727446 * Math.Pow(t - 60, -0.1332047592);
            g = 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
            b = 255;
        }
        static double N(double v) => Math.Clamp(v, 0, 255) / 255.0;
        return (N(r), N(g), N(b));
    }

    private static void SetRamp(string device, double r, double g, double b)
    {
        var dc = CreateDC(device, null, null, IntPtr.Zero);
        if (dc == IntPtr.Zero) return;
        try
        {
            // Если Windows не принимает кривую, ослабляем её к обычной ступенями по 10 %
            for (var k = 1.0; k >= -0.001; k -= 0.1)
            {
                double M(double v) => 1 - (1 - v) * k;
                if (SetDeviceGammaRamp(dc, Ramp(M(r), M(g), M(b)))) return;
            }
            Log.Warn($"Цветовая кривая не принята: {device}");
        }
        finally { DeleteDC(dc); }
    }

    private static ushort[] Ramp(double r, double g, double b)
    {
        var a = new ushort[768];
        for (var i = 0; i < 256; i++)
        {
            a[i] = (ushort)Math.Min(65535, i * 257 * r);
            a[256 + i] = (ushort)Math.Min(65535, i * 257 * g);
            a[512 + i] = (ushort)Math.Min(65535, i * 257 * b);
        }
        return a;
    }

    public static List<string> Devices()
    {
        var list = new List<string>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(h, ref mi)) list.Add(mi.szDevice);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize; public Native.RECT rcMonitor; public Native.RECT rcWork; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFOEX mi);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDC(string driver, string? device, string? output, IntPtr init);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);
}
