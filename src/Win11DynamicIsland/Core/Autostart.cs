using System.Diagnostics;
using System.Security;
using System.Text;

namespace Win11DynamicIsland.Core;

/// <summary>
/// Автозапуск задачей Планировщика «При входе в систему»: без задержки, обычный приоритет,
/// без прав администратора, перезапуск при сбое 3 раза.
/// </summary>
public static class Autostart
{
    public const string TaskName = "Win11DynamicIsland";

    /// <summary>Удалить задачу автозапуска со старым именем проекта.</summary>
    public static void RemoveLegacy()
    {
        const string legacy = "Ost" + "rovok";
        if (RunSchtasks($"/Query /TN \"{legacy}\"", out _) == 0)
            RunSchtasks($"/Delete /TN \"{legacy}\" /F", out _);
    }

    public static bool Exists() => RunSchtasks($"/Query /TN \"{TaskName}\"", out _) == 0;

    public static bool Enable(string exePath)
    {
        var user = Environment.UserDomainName + "\\" + Environment.UserName;
        var xml = $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>Dynamic Island: запуск при входе в Windows</Description>
    <URI>\{TaskName}</URI>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{SecurityElement.Escape(user)}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{SecurityElement.Escape(user)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>LeastPrivilege</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <DisallowStartOnRemoteAppSession>false</DisallowStartOnRemoteAppSession>
    <UseUnifiedSchedulingEngine>true</UseUnifiedSchedulingEngine>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>4</Priority>
    <RestartOnFailure>
      <Interval>PT1M</Interval>
      <Count>3</Count>
    </RestartOnFailure>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>{SecurityElement.Escape(exePath)}</Command>
      <Arguments>--autostart</Arguments>
      <WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(exePath) ?? "")}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
""";
        var tmp = Path.Combine(Path.GetTempPath(), $"win11-dynamic-island-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            var code = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{tmp}\" /F", out var output);
            if (code != 0) Log.Error($"schtasks /Create вернул {code}: {output}");
            else Log.Info($"Автозапуск включён: {exePath}");
            return code == 0;
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    public static bool Disable()
    {
        if (!Exists()) return true;
        var code = RunSchtasks($"/Delete /TN \"{TaskName}\" /F", out var output);
        if (code != 0) Log.Error($"schtasks /Delete вернул {code}: {output}");
        else Log.Info("Автозапуск выключен");
        return code == 0;
    }

    private static int RunSchtasks(string args, out string output)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(10000);
            return p.ExitCode;
        }
        catch (Exception ex)
        {
            output = ex.Message;
            return -1;
        }
    }
}
