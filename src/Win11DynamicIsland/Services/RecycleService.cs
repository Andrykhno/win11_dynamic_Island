using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

/// <summary>Корзина вместо значка на рабочем столе: перетащить файлы на остров — они уходят в корзину (их можно восстановить).</summary>
public static class RecycleService
{
    private const string BinGuid = "{645FF040-5081-101B-9F08-00AA002F954E}";
    private const string HideKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";

    /// <summary>Отправить в корзину. Возвращает, сколько получилось.</summary>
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
            catch (Exception ex) { Log.Warn($"В корзину не ушло: {p}: {ex.Message}"); }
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
        // без окна подтверждения: подтверждение — второе нажатие в острове
        var r = SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4);
        return r == 0 || r == unchecked((int)0x8000FFFF); // E_UNEXPECTED = корзина и так пуста
    }

    public static void Open()
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("Корзина не открылась: " + ex.Message); }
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
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero); // обновить рабочий стол
        }
    }

    public static string FormatSize(long bytes)
    {
        var ru = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
        return bytes switch
        {
            >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", ru) + " ГБ",
            >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0", ru) + " МБ",
            >= 1L << 10 => (bytes / 1024.0).ToString("0", ru) + " КБ",
            _ => bytes + " Б",
        };
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
