using System.Text.Json;
using System.Text.Json.Serialization;

namespace Win11DynamicIsland.Core;

public sealed class AppSettings
{
    public int Version { get; set; } = 4;

    // Общее
    public bool Autostart { get; set; } = true;

    // Остров
    public bool IslandEnabled { get; set; } = true;
    public bool DoNotDisturb { get; set; }
    /// <summary>true — прятать остров в полноэкранных; false — игровой режим (маленькая полупрозрачная капсула).</summary>
    public bool HideInFullscreen { get; set; }
    public double GameOpacity { get; set; } = 0.35;
    public bool LyricsEnabled { get; set; } = true;
    public bool WeatherEnabled { get; set; } = true;

    // Погода
    public string City { get; set; } = "Лондон";
    public double Latitude { get; set; } = 51.5074;
    public double Longitude { get; set; } = -0.1278;

    // Стиль
    public string Accent { get; set; } = "#E8A33D";
    public double CapsuleOpacity { get; set; } = 0.3;
    /// <summary>Остров полупрозрачный с акриловым (матовым) размытием.</summary>
    public bool ExpandedAcrylic { get; set; } = true;
    /// <summary>Непрозрачность фона раскрытого острова.</summary>
    public double ExpandedOpacity { get; set; } = 0.25;

    // Подсветка ПК (OpenRGB)
    public string RgbColor { get; set; } = "#E8A33D";
    public int RgbBrightness { get; set; } = 100;
    public bool RgbOn { get; set; } = true;
    /// <summary>Устройства, у которых подсветка выключена (по имени из OpenRGB).</summary>
    public List<string> RgbExcluded { get; set; } = new();
    /// <summary>Подсветка повторяет цвет экрана.</summary>
    public bool RgbScreen { get; set; }
    /// <summary>С какого монитора брать цвет (\\.\DISPLAYn). Пусто — основной.</summary>
    public string RgbScreenDevice { get; set; } = "";

    // Свой ночной свет (цветовая кривая)
    public bool NightOn { get; set; }
    /// <summary>Корзина живёт на острове, значок на рабочем столе спрятан.</summary>
    public bool HideDesktopBin { get; set; } = true;
    /// <summary>Затемнение картинки по мониторам (устройство → 1 = без затемнения).</summary>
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

    /// <summary>Вызывается на UI-потоке после любого изменения.</summary>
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
                    // v2: вместо скрытия в играх — игровой режим
                    Current.HideInFullscreen = false;
                    Current.Version = 2;
                    Save();
                }
                if (Current.Version < 3)
                {
                    // v3: матовая полупрозрачная капсула всегда
                    Current.CapsuleOpacity = 0.5;
                    Current.ExpandedAcrylic = true;
                    Current.Version = 3;
                    Save();
                }
                if (Current.Version < 4)
                {
                    // v4: прозрачнее
                    Current.CapsuleOpacity = 0.3;
                    Current.ExpandedOpacity = 0.25;
                    Current.Version = 4;
                    Save();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Настройки повреждены, используются значения по умолчанию", ex);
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
            Log.Error("Не удалось сохранить настройки", ex);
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
