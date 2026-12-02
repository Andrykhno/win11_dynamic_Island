using System.Diagnostics;
using OpenRGB.NET;
using Ostrovok.Core;

namespace Ostrovok.Services;

public sealed record RgbDevice(int Index, string Name, string Type, int LedCount);

/// <summary>
/// Подсветка ПК через OpenRGB (SDK-сервер на 127.0.0.1:6742). Драйверы подсветки не пишем:
/// OpenRGB сам работает с MSI Mystic Light, памятью, видеокартой и лентами.
/// </summary>
public sealed class RgbService : IDisposable
{
    private OpenRgbClient? _client;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public bool Connected => _client?.Connected == true;
    public IReadOnlyList<RgbDevice> Devices { get; private set; } = Array.Empty<RgbDevice>();

    public static string? FindOpenRgbExe()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenRGB", "OpenRGB.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "OpenRGB", "OpenRGB.exe"),
            Path.Combine(AppPaths.Local, "Programs", "OpenRGB", "OpenRGB.exe"),
            Path.Combine(AppPaths.Local, "OpenRGB", "OpenRGB.exe"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Подключиться (если OpenRGB запущен) и прочитать устройства.</summary>
    public async Task<bool> ConnectAsync()
    {
        await _lock.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                try
                {
                    if (_client?.Connected != true)
                    {
                        _client?.Dispose();
                        _client = new OpenRgbClient("127.0.0.1", 6742, "Ostrovok", false, 800);
                        _client.Connect();
                    }
                    Devices = _client.GetAllControllerData()
                        .Select(d => new RgbDevice(d.Index, d.Name, d.Type.ToString(), d.Leds.Length))
                        .ToList();
                    return true;
                }
                catch (Exception ex)
                {
                    Log.Info("OpenRGB недоступен: " + ex.Message);
                    _client?.Dispose();
                    _client = null;
                    Devices = Array.Empty<RgbDevice>();
                    return false;
                }
            });
        }
        finally { _lock.Release(); }
    }

    /// <summary>Один цвет на выбранные устройства (статичный, через «Direct/Custom»).</summary>
    public async Task SetColorAsync(IEnumerable<int> devices, byte r, byte g, byte b)
    {
        var ids = devices.ToArray();
        await _lock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (_client?.Connected != true) return;
                foreach (var i in ids)
                {
                    var dev = Devices.FirstOrDefault(d => d.Index == i);
                    if (dev == null || dev.LedCount == 0) continue;
                    try
                    {
                        _client.SetCustomMode(i);
                        var colors = Enumerable.Repeat(new Color(r, g, b), dev.LedCount).ToArray();
                        _client.UpdateLeds(i, colors);
                    }
                    catch (Exception ex) { Log.Warn($"OpenRGB: {dev.Name}: {ex.Message}"); }
                }
            });
        }
        finally { _lock.Release(); }
    }

    public static bool LaunchOpenRgb()
    {
        var exe = FindOpenRgbExe();
        if (exe == null) return false;
        try
        {
            // Как просит ТЗ: сервер SDK, свёрнутым. Без повышения прав.
            Process.Start(new ProcessStartInfo(exe, "--server --startminimized") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("OpenRGB не запустился: " + ex.Message);
            return false;
        }
    }

    public void Dispose() => _client?.Dispose();
}
