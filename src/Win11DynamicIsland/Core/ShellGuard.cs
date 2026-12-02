namespace Win11DynamicIsland.Core;

/// <summary>
/// Защита от сбоев: метка сеанса на диске и возврат системного вида Windows
/// (панель задач показана, рабочая область сброшена).
/// </summary>
public static class ShellGuard
{
    /// <summary>Прошлый запуск завершился аварийно (метка сеанса не была снята).</summary>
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
        catch (Exception ex) { Log.Error("Не удалось записать метку сеанса", ex); }
    }

    public static void MarkClean()
    {
        try { File.Delete(AppPaths.SessionLock); }
        catch (Exception ex) { Log.Error("Не удалось снять метку сеанса", ex); }
    }

    /// <summary>Вернуть системную панель задач на всех мониторах. Безопасно вызывать сколько угодно раз.</summary>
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

            // Попросить систему пересчитать рабочую область
            Native.SendMessageTimeout(Native.HWND_BROADCAST, Native.WM_SETTINGCHANGE,
                new IntPtr(Native.SPI_SETWORKAREA), "", 0x0002 /* SMTO_ABORTIFHUNG */, 1000, out _);
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка при возврате системного вида", ex);
        }
    }
}
