using System.Runtime.InteropServices;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

/// <summary>Средний «живой» цвет основного монитора: снимок 32×18, яркие насыщенные пиксели весят больше.</summary>
public static class ScreenColor
{
    private const int W = 32, H = 18;
    private static readonly int[] Px = new int[W * H];

    public static (byte R, byte G, byte B) Sample(string? device = null)
    {
        var r = MonitorRect(device);
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var bi = new BITMAPINFO { biSize = Marshal.SizeOf<BITMAPINFO>(), biWidth = W, biHeight = -H, biPlanes = 1, biBitCount = 32 };
        var dib = CreateDIBSection(mem, ref bi, 0, out var bits, IntPtr.Zero, 0);
        var old = SelectObject(mem, dib);
        try
        {
            SetStretchBltMode(mem, 4);
            SetBrushOrgEx(mem, 0, 0, IntPtr.Zero);
            if (!StretchBlt(mem, 0, 0, W, H, screen, r.Left, r.Top, r.Width, r.Height, 0x00CC0020 | 0x40000000)) return (0, 0, 0);
            Marshal.Copy(bits, Px, 0, Px.Length);
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(dib);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }

        double sr = 0, sg = 0, sb = 0, sw = 0;
        foreach (var c in Px)
        {
            double pr = (c >> 16) & 255, pg = (c >> 8) & 255, pb = c & 255;
            var max = Math.Max(pr, Math.Max(pg, pb));
            var min = Math.Min(pr, Math.Min(pg, pb));
            var sat = max <= 0 ? 0 : (max - min) / max;
            var w = 0.05 + sat * sat * (max / 255.0) * 4; // цвет, а не серость, определяет подсветку
            sr += pr * w; sg += pg * w; sb += pb * w; sw += w;
        }
        if (sw <= 0) return (0, 0, 0);
        double ar = sr / sw, ag = sg / sw, ab = sb / sw;
        // приподнять насыщенность: подсветка не должна быть блёклой
        var l = 0.299 * ar + 0.587 * ag + 0.114 * ab;
        ar = l + (ar - l) * 1.5; ag = l + (ag - l) * 1.5; ab = l + (ab - l) * 1.5;
        static byte C(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
        return (C(ar), C(ag), C(ab));
    }

    /// <summary>Прямоугольник монитора по имени устройства (\\.\DISPLAY1); если не найден — основной.</summary>
    private static Native.RECT MonitorRect(string? device)
    {
        Native.RECT? found = null;
        if (!string.IsNullOrEmpty(device))
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) =>
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(h, ref mi) && string.Equals(mi.szDevice, device, StringComparison.OrdinalIgnoreCase))
                {
                    found = mi.rcMonitor;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
        }
        return found ?? Native.PrimaryMonitor().rcMonitor;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize; public int biWidth; public int biHeight; public short biPlanes; public short biBitCount;
        public int biCompression; public int biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter;
        public int biClrUsed; public int biClrImportant; public int bmiColors;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dst, int dx, int dy, int dw, int dh, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
}
