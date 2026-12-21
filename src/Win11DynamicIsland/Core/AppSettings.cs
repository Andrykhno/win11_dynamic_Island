using System.Text.Json;
using System.Text.Json.Serialization;

namespace Win11DynamicIsland.Core;

public sealed class AppSettings
{
    public int Version { get; set; } = 4;
    /// <summary>Interface language: "ru" or "en".</summary>
    public string Language { get; set; } = "ru";

    // General
    public bool Autostart { get; set; } = true;

    // Island
    public bool IslandEnabled { get; set; } = true;
    public bool DoNotDisturb { get; set; }
    /// <summary>true: hide the island in fullscreen apps; false: game mode (small compact capsule).</summary>
    public bool HideInFullscreen { get; set; }
    public double GameOpacity { get; set; } = 0.35;
    public bool LyricsEnabled { get; set; } = true;
    public bool WeatherEnabled { get; set; } = true;

    // Weather
    public string City { get; set; } = "Лондон";
    public double Latitude { get; set; } = 51.5074;
    public double Longitude { get; set; } = -0.1278;

    // Style
    public string Accent { get; set; } = "#E8A33D";
    public double CapsuleOpacity { get; set; } = 0.3;
    /// <summary>Island is translucent with an acrylic (frosted) blur.</summary>
    public bool ExpandedAcrylic { get; set; } = true;
    /// <summary>Background opacity of the expanded island.</summary>
    public double ExpandedOpacity { get; set; } = 0.25;

    // PC lighting (OpenRGB)
    public string RgbColor { get; set; } = "#E8A33D";
    public int RgbBrightness { get; set; } = 100;
    public bool RgbOn { get; set; } = true;
    /// <summary>Devices with lighting turned off (by OpenRGB device name).</summary>
    public List<string> RgbExcluded { get; set; } = new();
    /// <summary>Lighting follows the screen color.</summary>
    public bool RgbScreen { get; set; }
    /// <summary>Monitor to sample the color from (\\.\DISPLAYn). Empty = primary.</summary>
    public string RgbScreenDevice { get; set; } = "";

    // Own night light (gamma ramp)
    public bool NightOn { get; set; }
    /// <summary>The recycle bin lives on the island; the desktop icon is hidden.</summary>
    public bool HideDesktopBin { get; set; } = true;

    /// <summary>Show the mouse and gamepad battery next to the clock.</summary>
    public bool BatteryTray { get; set; } = true;
    /// <summary>Per-monitor picture dimming (device → 1 = no dimming).</summary>
    public Dictionary<string, double> MonitorDim { get; set; } = new();
    public int NightStrength { get; set; } = 50;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static AppSettings Current { get; private set; } = new();

    /// <summary>Raised on the UI thread after any change.</summary>
    public static event Action? Changed;

    public static void Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var text = File.ReadAllText(AppPaths.SettingsFile);
                Current = JsonSerializer.Deserialize<AppSettings>(text, Json) ?? new AppSettings();
                if (Current.Version < 2)
                {
                    // v2: game mode instead of hiding in games
                    Current.HideInFullscreen = false;
                    Current.Version = 2;
                    Save();
                }
                if (Current.Version < 3)
                {
                    // v3: always a frosted translucent capsule
                    Current.CapsuleOpacity = 0.5;
                    Current.ExpandedAcrylic = true;
                    Current.Version = 3;
                    Save();
                }
                if (Current.Version < 4)
                {
                    // v4: more transparent
                    Current.CapsuleOpacity = 0.3;
                    Current.ExpandedOpacity = 0.25;
                    Current.Version = 4;
                    Save();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Settings are corrupted, using defaults", ex);
            try { File.Copy(AppPaths.SettingsFile, AppPaths.SettingsFile + ".bad", true); } catch { }
            Current = new AppSettings();
        }
    }

    public static void Save()
    {
        try
        {
            AppPaths.Ensure();
            var tmp = AppPaths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
            File.Move(tmp, AppPaths.SettingsFile, true);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to save settings", ex);
        }
    }

    public static void Update(Action<AppSettings> change)
    {
        change(Current);
        Save();
        Changed?.Invoke();
    }

    public static void ResetInMemory(AppSettings fresh)
    {
        Current = fresh;
        Changed?.Invoke();
    }
}
