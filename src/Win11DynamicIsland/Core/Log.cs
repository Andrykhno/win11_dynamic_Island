namespace Win11DynamicIsland.Core;

/// <summary>Простой журнал в %LOCALAPPDATA%\Win11DynamicIsland\logs. Хранится только на этом ПК.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private const long MaxSize = 512 * 1024;

    private static string File => Path.Combine(AppPaths.LogDir, "win11-dynamic-island.log");

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERROR", ex == null ? msg : $"{msg}: {ex}");

    private static void Write(string level, string msg)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogDir);
                var f = new FileInfo(File);
                if (f.Exists && f.Length > MaxSize)
                {
                    var old = File + ".1";
                    System.IO.File.Delete(old);
                    f.MoveTo(old);
                }
                System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}{Environment.NewLine}");
            }
        }
        catch
        {
            // журнал не должен ронять программу
        }
    }
}
