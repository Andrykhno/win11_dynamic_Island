using System.Diagnostics;
using System.Threading;
using Microsoft.Win32;

namespace Win11DynamicIsland.Core;

/// <summary>
/// Install without elevation: Win11DynamicIsland.exe --install copies itself to
/// %LOCALAPPDATA%\Programs\Win11DynamicIsland, adds a Start menu shortcut, an Apps entry and autostart.
/// </summary>
public static class Installer
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Win11DynamicIsland";
    public const string ExitEventName = @"Local\Win11DynamicIsland.Exit";
    public const string ShowEventName = @"Local\Win11DynamicIsland.Show";

    private static string ShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Dynamic Island.lnk");

    public static int Install()
    {
        try
        {
            StopRunningInstance();
            Directory.CreateDirectory(AppPaths.InstallDir);
            if (!AppPaths.IsRunningInstalled)
                File.Copy(AppPaths.CurrentExe, AppPaths.InstalledExe, overwrite: true);

            // Claude Code hook script, if it sits next to the exe
            var hookSrc = Path.Combine(Path.GetDirectoryName(AppPaths.CurrentExe)!, "claude-hook.ps1");
            if (File.Exists(hookSrc) && !AppPaths.IsRunningInstalled)
                File.Copy(hookSrc, Path.Combine(AppPaths.InstallDir, "claude-hook.ps1"), true);

            RegisterUninstall();
            CreateShortcut();
            Autostart.Enable(AppPaths.InstalledExe);

            Process.Start(new ProcessStartInfo(AppPaths.InstalledExe) { UseShellExecute = true, WorkingDirectory = AppPaths.InstallDir });
            Log.Info("Installation complete");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Installation failed", ex);
            System.Windows.MessageBox.Show("Не удалось установить: " + ex.Message, "Dynamic Island");
            return 1;
        }
    }

    public static int Uninstall()
    {
        var removeData = System.Windows.MessageBox.Show(
            "Удалить также настройки и кэш (%LOCALAPPDATA%\\Win11DynamicIsland)?", "Удаление Dynamic Island",
            System.Windows.MessageBoxButton.YesNoCancel) ;
        if (removeData == System.Windows.MessageBoxResult.Cancel) return 1;

        StopRunningInstance();
        ShellGuard.RestoreShell();
        Autostart.Disable();
        try { File.Delete(ShortcutPath); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }

        var dirs = $"\"{AppPaths.InstallDir}\"";
        if (removeData == System.Windows.MessageBoxResult.Yes) dirs += $" \"{AppPaths.DataDir}\"";
        // An exe cannot delete itself, so the folder is cleaned up after exit
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q {dirs}")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(),
        });
        return 0;
    }

    /// <summary>Ask the running copy to exit (cleanly, restoring the Windows shell).</summary>
    public static void StopRunningInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ExitEventName, out var ev))
            {
                ev.Set();
                ev.Dispose();
            }
            var deadline = DateTime.UtcNow.AddSeconds(4);
            while (DateTime.UtcNow < deadline)
            {
                if (!Process.GetProcessesByName("Win11DynamicIsland").Any(p => p.Id != Environment.ProcessId)) return;
                Thread.Sleep(100);
            }
            foreach (var p in Process.GetProcessesByName("Win11DynamicIsland").Where(p => p.Id != Environment.ProcessId))
            {
                try { p.Kill(); p.WaitForExit(2000); } catch { }
            }
        }
        catch (Exception ex) { Log.Warn("Could not stop the running copy: " + ex.Message); }
    }

    private static void RegisterUninstall()
    {
        using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
        var ver = typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        k.SetValue("DisplayName", "Dynamic Island");
        k.SetValue("DisplayVersion", ver);
        k.SetValue("Publisher", "Dynamic Island");
        k.SetValue("DisplayIcon", AppPaths.InstalledExe);
        k.SetValue("InstallLocation", AppPaths.InstallDir);
        k.SetValue("UninstallString", $"\"{AppPaths.InstalledExe}\" --uninstall");
        k.SetValue("NoModify", 1, RegistryValueKind.DWord);
        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        try
        {
            var size = new FileInfo(AppPaths.InstalledExe).Length / 1024;
            k.SetValue("EstimatedSize", (int)size, RegistryValueKind.DWord);
        }
        catch { }
    }

    private static void CreateShortcut()
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return;
            dynamic shell = Activator.CreateInstance(t)!;
            dynamic lnk = shell.CreateShortcut(ShortcutPath);
            lnk.TargetPath = AppPaths.InstalledExe;
            lnk.WorkingDirectory = AppPaths.InstallDir;
            lnk.Description = "Dynamic Island";
            lnk.IconLocation = AppPaths.InstalledExe + ",0";
            lnk.Save();
        }
        catch (Exception ex) { Log.Warn("Shortcut not created: " + ex.Message); }
    }
}
