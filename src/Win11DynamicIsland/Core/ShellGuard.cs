namespace Win11DynamicIsland.Core;

/// <summary>
/// Crash guard: an on-disk session marker and restoring the stock Windows shell
/// (taskbar shown, work area reset).
/// </summary>
public static class ShellGuard
{
    /// <summary>The previous run crashed (the session marker was not removed).</summary>
    public static bool PreviousRunCrashed()
    {
        try { return File.Exists(AppPaths.SessionLock); }
        catch { return false; }
    }

    public static void MarkRunning()
    {
        try
        {
            AppPaths.Ensure();
            File.WriteAllText(AppPaths.SessionLock, $"{Environment.ProcessId} {DateTime.Now:O}");
        }
        catch (Exception ex) { Log.Error("Failed to write the session marker", ex); }
    }

    public static void MarkClean()
    {
        try { File.Delete(AppPaths.SessionLock); }
        catch (Exception ex) { Log.Error("Failed to remove the session marker", ex); }
    }

    /// <summary>Restore the system taskbar on every monitor. Safe to call any number of times.</summary>
    public static void RestoreShell()
    {
        try
        {
            var tray = Native.FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero && !Native.IsWindowVisible(tray))
                Native.ShowWindow(tray, Native.SW_SHOW);

            var h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            {
                if (!Native.IsWindowVisible(h)) Native.ShowWindow(h, Native.SW_SHOW);
            }

            // Ask the system to recalculate the work area
            Native.SendMessageTimeout(Native.HWND_BROADCAST, Native.WM_SETTINGCHANGE,
                new IntPtr(Native.SPI_SETWORKAREA), "", 0x0002 /* SMTO_ABORTIFHUNG */, 1000, out _);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to restore the Windows shell", ex);
        }
    }
}
