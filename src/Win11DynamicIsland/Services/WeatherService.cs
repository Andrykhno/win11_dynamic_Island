using Win11DynamicIsland.Ui;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

public static class Net
{
    /// <summary>The only HTTP client. Talks to open-meteo.com and lrclib.net only.</summary>
    public static readonly HttpClient Http = Create();

    private static HttpClient Create()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Win11DynamicIsland/0.2");
        return c;
    }
}

public sealed class HourForecast
{
    public DateTime Time { get; set; }
    public double Temp { get; set; }
    public int Code { get; set; }
}

public sealed class WeatherData
{
    public string City { get; set; } = "";
    public double Temp { get; set; }
    public double Feels { get; set; }
    public double Wind { get; set; }
    public int Code { get; set; }
    public bool IsDay { get; set; } = true;
    public List<HourForecast> Hours { get; set; } = new();
    public DateTimeOffset Fetched { get; set; }
}

/// <summary>Open-Meteo weather (no API key). Refreshes every 15 minutes.</summary>
public sealed class WeatherService
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(15) };
    private bool _busy;

    public WeatherData? Current { get; private set; }
    public event Action? Changed;

    public void Start()
    {
        LoadCache();
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        var s = SettingsStore.Current;
        if (!s.WeatherEnabled || _busy) return;
        _busy = true;
        try
        {
            var inv = CultureInfo.InvariantCulture;
            var url = "https://api.open-meteo.com/v1/forecast" +
                      $"?latitude={s.Latitude.ToString("0.####", inv)}&longitude={s.Longitude.ToString("0.####", inv)}" +
                      "&current=temperature_2m,apparent_temperature,weather_code,is_day,wind_speed_10m" +
                      "&hourly=temperature_2m,weather_code&forecast_hours=7&wind_speed_unit=ms&timezone=auto";
            var json = await Net.Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var cur = doc.RootElement.GetProperty("current");
            var d = new WeatherData
            {
                City = s.City,
                Temp = cur.GetProperty("temperature_2m").GetDouble(),
                Feels = cur.GetProperty("apparent_temperature").GetDouble(),
                Wind = cur.GetProperty("wind_speed_10m").GetDouble(),
                Code = cur.GetProperty("weather_code").GetInt32(),
                IsDay = cur.GetProperty("is_day").GetInt32() == 1,
                Fetched = DateTimeOffset.Now,
            };
            var hourly = doc.RootElement.GetProperty("hourly");
            var times = hourly.GetProperty("time").EnumerateArray().ToArray();
            var temps = hourly.GetProperty("temperature_2m").EnumerateArray().ToArray();
            var codes = hourly.GetProperty("weather_code").EnumerateArray().ToArray();
            for (var i = 1; i < times.Length && i < temps.Length && i < codes.Length; i++)
            {
                d.Hours.Add(new HourForecast
                {
                    Time = DateTime.Parse(times[i].GetString()!, inv),
                    Temp = temps[i].GetDouble(),
                    Code = codes[i].GetInt32(),
                });
            }
            Current = d;
            SaveCache(d);
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warn("Weather did not refresh: " + ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    public void Clear()
    {
        Current = null;
        Changed?.Invoke();
    }

    public static async Task<(string Name, double Lat, double Lon)?> GeocodeAsync(string city)
    {
        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city.Trim())}&count=1&language=ru&format=json";
        var json = await Net.Http.GetStringAsync(url);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var res) || res.GetArrayLength() == 0) return null;
        var r = res[0];
        return (r.GetProperty("name").GetString() ?? city, r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());
    }

    private void LoadCache()
    {
        try
        {
            if (!File.Exists(AppPaths.WeatherCache)) return;
            var d = JsonSerializer.Deserialize<WeatherData>(File.ReadAllText(AppPaths.WeatherCache));
            // Do not show stale data: a skeleton is better than wrong weather
            if (d != null && DateTimeOffset.Now - d.Fetched < TimeSpan.FromHours(2) && d.City == SettingsStore.Current.City)
                Current = d;
        }
        catch { }
    }

    private static void SaveCache(WeatherData d)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.CacheDir);
            File.WriteAllText(AppPaths.WeatherCache, JsonSerializer.Serialize(d));
        }
        catch { }
    }

    public static string Describe(int code) => code switch
    {
        0 => Loc.T("Ясно"),
        1 => Loc.T("Почти ясно"),
        2 => Loc.T("Переменная облачность"),
        3 => Loc.T("Пасмурно"),
        45 or 48 => Loc.T("Туман"),
        51 or 53 or 55 or 56 or 57 => Loc.T("Морось"),
        61 or 63 or 65 or 66 or 67 => Loc.T("Дождь"),
        71 or 73 or 75 or 77 => Loc.T("Снег"),
        80 or 81 or 82 => Loc.T("Ливень"),
        85 or 86 => Loc.T("Снегопад"),
        95 or 96 or 99 => Loc.T("Гроза"),
        _ => "",
    };

    public static string IconKey(int code, bool day) => code switch
    {
        0 or 1 => day ? "I.Sun" : "I.Moon",
        2 => day ? "I.Partly" : "I.Cloud",
        3 => "I.Cloud",
        45 or 48 => "I.Fog",
        71 or 73 or 75 or 77 or 85 or 86 => "I.Snow",
        95 or 96 or 99 => "I.Thunder",
        >= 51 and <= 82 => "I.Rain",
        _ => "I.Cloud",
    };

    public static string FormatTemp(double t)
    {
        var r = (int)Math.Round(t);
        return (r > 0 ? "+" : r < 0 ? "−" : "") + Math.Abs(r) + "°";
    }
}
