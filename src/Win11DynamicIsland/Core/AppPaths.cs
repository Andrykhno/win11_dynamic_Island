namespace Win11DynamicIsland.Core;

public static class AppPaths
{
    public static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>%LOCALAPPDATA%\Win11DynamicIsland — все данные программы.</summary>
    public static string DataDir => Path.Combine(Local, "Win11DynamicIsland");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string SessionLock => Path.Combine(DataDir, "session.lock");
    public static string CacheDir => Path.Combine(DataDir, "cache");
    public static string LyricsDir => Path.Combine(CacheDir, "lyrics");
    public static string WeatherCache => Path.Combine(CacheDir, "weather.json");
    public static string LogDir => Path.Combine(DataDir, "logs");

    /// <summary>%LOCALAPPDATA%\Programs\Win11DynamicIsland — куда ставится программа.</summary>
    public static string InstallDir => Path.Combine(Local, "Programs", "Win11DynamicIsland");
    public static string InstalledExe => Path.Combine(InstallDir, "Win11DynamicIsland.exe");

    public static string CurrentExe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Win11DynamicIsland.exe");

    public static bool IsRunningInstalled =>
        string.Equals(Path.GetFullPath(CurrentExe), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

    /// <summary>Старое имя проекта: данные оттуда переносятся при первом запуске.</summary>
    private static string LegacyDataDir => Path.Combine(Local, "Ost" + "rovok");

    /// <summary>Перенести данные из папки со старым именем (докопировать недостающее, старую удалить).</summary>
    private static void MigrateLegacy()
    {
        try
        {
            if (!Directory.Exists(LegacyDataDir)) return;
            foreach (var src in Directory.EnumerateFiles(LegacyDataDir, "*", SearchOption.AllDirectories))
            {
                if (src.EndsWith("session.lock", StringComparison.OrdinalIgnoreCase)) continue;
                var dst = Path.Combine(DataDir, Path.GetRelativePath(LegacyDataDir, src));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                if (!File.Exists(dst) || dst.EndsWith("settings.json", StringComparison.OrdinalIgnoreCase) && new FileInfo(dst).Length < 50)
                    File.Copy(src, dst, true);
            }
            Directory.Delete(LegacyDataDir, true);
        }
        catch { /* перенос не обязателен */ }
    }

    public static void Ensure()
    {
        MigrateLegacy();
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(LogDir);
    }
}
