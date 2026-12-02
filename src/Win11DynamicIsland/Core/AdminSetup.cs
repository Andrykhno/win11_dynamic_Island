using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;
using Win11DynamicIsland.Services;

namespace Win11DynamicIsland.Core;

/// <summary>
/// Разовая настройка с правами администратора (одно подтверждение UAC). После неё программа
/// по-прежнему работает без прав, но:
/// • снято ограничение Windows на цветовую кривую (глубокое затемнение, тёплый ночной свет);
/// • пользователь в группе «Пользователи журналов производительности» (FPS в играх без прав);
/// • OpenRGB стартует при входе с полными правами и видит все устройства.
/// </summary>
public static class AdminSetup
{
    public const string OpenRgbTask = "Win11DynamicIslandOpenRGB";

    /// <summary>Запросить права (окно UAC) и выполнить настройку в отдельном процессе.</summary>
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
        catch (Win32Exception) { return false; } // нажали «Нет» в окне UAC
    }

    /// <summary>Выполняется в процессе с правами администратора.</summary>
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
            // Имя группы зависит от языка Windows, поэтому ищем её по SID
            var group = new SecurityIdentifier("S-1-5-32-559").Translate(typeof(NTAccount)).Value.Split('\\').Last();
            var code = Exec("net.exe", $"localgroup \"{group}\" \"{user}\" /add");
            if (code != 0 && code != 2) Log.Warn($"net localgroup вернул {code}"); // 2 — уже в группе
        }
        catch (Exception ex) { Log.Error("Performance Log Users", ex); errors++; }

        try
        {
            var exe = RgbService.FindOpenRgbExe();
            if (exe != null)
            {
                var code = Exec("schtasks.exe",
                    $"/Create /TN \"{OpenRgbTask}\" /TR \"\\\"{exe}\\\" --server --startminimized\" /SC ONLOGON /RL HIGHEST /RU \"{user}\" /IT /F");
                if (code != 0) { Log.Warn($"schtasks OpenRGB вернул {code}"); errors++; }
            }
        }
        catch (Exception ex) { Log.Error("Задача OpenRGB", ex); errors++; }

        Log.Info($"Разовая настройка администратора: ошибок {errors}");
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
