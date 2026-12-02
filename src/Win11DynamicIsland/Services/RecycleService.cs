using Win11DynamicIsland.Ui;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

/// <summary>Recycle bin instead of the desktop icon: drop files on the island and they go to the bin (restorable).</summary>
public static class RecycleService
{
    private const string BinGuid = "{645FF040-5081-101B-9F08-00AA002F954E}";
    private const string HideKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";

    /// <summary>Send to the recycle bin. Returns how many items succeeded.</summary>
    public static int Recycle(IEnumerable<string> paths)
    {
        var ok = 0;
        foreach (var p in paths)
        {
            try
            {
                if (Directory.Exists(p))
                    FileSystem.DeleteDirectory(p, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
                else if (File.Exists(p))
                    FileSystem.DeleteFile(p, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
                else continue;
                ok++;
            }
            catch (Exception ex) { Log.Warn($"Not recycled: {p}: {ex.Message}"); }
        }
        return ok;
    }

    public static (long Count, long Bytes) Query()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? (info.i64NumItems, info.i64Size) : (0, 0);
    }

    public static bool Empty()
    {
        // no confirmation dialog: the second click on the island is the confirmation
        var r = SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4);
        return r == 0 || r == unchecked((int)0x8000FFFF); // E_UNEXPECTED = the bin is already empty
    }

    public static void Open()
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("Recycle bin did not open: " + ex.Message); }
    }

    public static bool DesktopIconHidden
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(HideKey);
            return (k?.GetValue(BinGuid) as int? ?? 0) == 1;
        }
        set
        {
            using (var k = Registry.CurrentUser.CreateSubKey(HideKey))
                k.SetValue(BinGuid, value ? 1 : 0, RegistryValueKind.DWord);
            RefreshDesktop();
        }
    }

    /// <summary>
    /// Make Explorer redraw the desktop icons (same as pressing F5 on the desktop);
    /// a change notification alone is not enough for the hide/show icon setting.
    /// </summary>
    public static void RefreshDesktop()
    {
        SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0x1000 /* SHCNF_FLUSH */, IntPtr.Zero, IntPtr.Zero);
        var view = IntPtr.Zero;
        var progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero) view = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        // with a wallpaper slideshow the icon view lives under one of the WorkerW windows
        var worker = IntPtr.Zero;
        while (view == IntPtr.Zero && (worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
            view = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (view != IntPtr.Zero) PostMessage(view, 0x0111 /* WM_COMMAND */, new IntPtr(0x7103) /* Refresh */, IntPtr.Zero);
    }

    public static string FormatSize(long bytes)
    {
        var ru = Loc.Culture;
        return bytes switch
        {
            >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", ru) + Loc.T(" ГБ"),
            >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0", ru) + Loc.T(" МБ"),
            >= 1L << 10 => (bytes / 1024.0).ToString("0", ru) + Loc.T(" КБ"),
            _ => bytes + Loc.T(" Б"),
        };
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? name);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
