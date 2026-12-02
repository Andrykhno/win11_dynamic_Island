namespace Ostrovok.Core;

public static class AppPaths
{
    public static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>%LOCALAPPDATA%\Ostrovok — все данные программы.</summary>
    public static string DataDir => Path.Combine(Local, "Ostrovok");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string SessionLock => Path.Combine(DataDir, "session.lock");
    public static string CacheDir => Path.Combine(DataDir, "cache");
    public static string LyricsDir => Path.Combine(CacheDir, "lyrics");
    public static string WeatherCache => Path.Combine(CacheDir, "weather.json");
    public static string LogDir => Path.Combine(DataDir, "logs");

    /// <summary>%LOCALAPPDATA%\Programs\Ostrovok — куда ставится программа.</summary>
    public static string InstallDir => Path.Combine(Local, "Programs", "Ostrovok");
    public static string InstalledExe => Path.Combine(InstallDir, "Ostrovok.exe");

    public static string CurrentExe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Ostrovok.exe");

    public static bool IsRunningInstalled =>
        string.Equals(Path.GetFullPath(CurrentExe), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

    public static void Ensure()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(LogDir);
    }
}
