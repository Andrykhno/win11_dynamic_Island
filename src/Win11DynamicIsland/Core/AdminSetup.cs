using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;
using Win11DynamicIsland.Services;

namespace Win11DynamicIsland.Core;

/// <summary>
/// One-time setup with administrator rights (a single UAC prompt). Afterwards the app
/// still runs without elevation, but:
/// • the Windows gamma ramp limit is lifted (deep dimming, warm night light);
/// • the user is in the "Performance Log Users" group (in-game FPS without elevation);
/// • OpenRGB starts at logon with full rights and sees every device.
/// </summary>
public static class AdminSetup
{
    public const string OpenRgbTask = "Win11DynamicIslandOpenRGB";

    /// <summary>Ask for elevation (UAC prompt) and run the setup in a separate process.</summary>
    public static async Task<bool> RequestAsync()
    {
        var user = WindowsIdentity.GetCurrent().Name;
        try
        {
            var p = Process.Start(new ProcessStartInfo(AppPaths.CurrentExe, $"--admin-setup \"{user}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            if (p == null) return false;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch (Win32Exception) { return false; } // the user pressed "No" in the UAC prompt
    }

    /// <summary>Runs inside the elevated process.</summary>
    public static int Run(string user)
    {
        var errors = 0;
        try
        {
            using var k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM");
            k.SetValue("GdiIcmGammaRange", 256, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Log.Error("GdiIcmGammaRange", ex); errors++; }

        try
        {
            // The group name depends on the Windows language, so look it up by SID
            var group = new SecurityIdentifier("S-1-5-32-559").Translate(typeof(NTAccount)).Value.Split('\\').Last();
            var code = Exec("net.exe", $"localgroup \"{group}\" \"{user}\" /add");
            if (code != 0 && code != 2) Log.Warn($"net localgroup returned {code}"); // 2 = already a member
        }
        catch (Exception ex) { Log.Error("Performance Log Users", ex); errors++; }

        try
        {
            var exe = RgbService.FindOpenRgbExe();
            if (exe != null)
            {
                var code = Exec("schtasks.exe",
                    $"/Create /TN \"{OpenRgbTask}\" /TR \"\\\"{exe}\\\" --server --startminimized\" /SC ONLOGON /RL HIGHEST /RU \"{user}\" /IT /F");
                if (code != 0) { Log.Warn($"schtasks OpenRGB returned {code}"); errors++; }
            }
        }
        catch (Exception ex) { Log.Error("OpenRGB task", ex); errors++; }

        Log.Info($"One-time admin setup: {errors} error(s)");
        return errors == 0 ? 0 : 1;
    }

    public static bool Done => GammaService.Unlocked;

    private static int Exec(string file, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args) { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit(15000);
        return p.ExitCode;
    }
}
