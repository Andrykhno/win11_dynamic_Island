using System.Diagnostics;
using OpenRGB.NET;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

public sealed record RgbDevice(int Index, string Name, string Type, int LedCount);

/// <summary>
/// Подсветка ПК через OpenRGB (SDK-сервер на 127.0.0.1:6742). Драйверы подсветки не пишем:
/// OpenRGB сам работает с MSI Mystic Light, памятью, видеокартой и лентами.
/// </summary>
public sealed class RgbService : IDisposable
{
    /// <summary>Сколько светодиодов задать пустой адресной зоне (JRAINBOW): лишние просто не горят.</summary>
    private const int DefaultArgbLeds = 60;

    private OpenRgbClient? _client;
    private Device[] _raw = Array.Empty<Device>();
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
                        _client = new OpenRgbClient("127.0.0.1", 6742, "Win11DynamicIsland", false, 800);
                        _client.Connect();
                    }
                    Refresh(resizeEmptyZones: true);
                    return true;
                }
                catch (Exception ex)
                {
                    Log.Info("OpenRGB недоступен: " + ex.Message);
                    _client?.Dispose();
                    _client = null;
                    _raw = Array.Empty<Device>();
                    Devices = Array.Empty<RgbDevice>();
                    return false;
                }
            });
        }
        finally { _lock.Release(); }
    }

    private void Refresh(bool resizeEmptyZones)
    {
        _raw = _client!.GetAllControllerData();
        if (resizeEmptyZones)
        {
            var resized = false;
            foreach (var d in _raw)
                foreach (var z in d.Zones)
                {
                    // Адресный разъём (JRAINBOW) приходит пустым: OpenRGB не знает, сколько там светодиодов
                    if (z.Type == ZoneType.Linear && z.LedCount == 0 && z.LedsMax > 0)
                    {
                        var size = (int)Math.Clamp(DefaultArgbLeds, z.LedsMin, z.LedsMax);
                        try
                        {
                            _client.ResizeZone(d.Index, z.Index, size);
                            resized = true;
                            Log.Info($"OpenRGB: зона «{z.Name}» на «{d.Name}» → {size} LED");
                        }
                        catch (Exception ex) { Log.Warn("ResizeZone: " + ex.Message); }
                    }
                }
            if (resized) _raw = _client.GetAllControllerData();
        }
        Devices = _raw.Select(d => new RgbDevice(d.Index, d.Name, d.Type.ToString(), d.Leds.Length)).ToList();
    }

    /// <summary>Один цвет на устройства. Сначала режим «Static» (на платах MSI работает надёжно), иначе «Direct».</summary>
    public async Task SetColorAsync(IEnumerable<int> devices, byte r, byte g, byte b)
    {
        var ids = devices.ToArray();
        await _lock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (_client?.Connected != true) return;
                var c = new Color(r, g, b);
                foreach (var i in ids)
                {
                    var dev = _raw.FirstOrDefault(d => d.Index == i);
                    if (dev == null) continue;
                    try
                    {
                        if (r == 0 && g == 0 && b == 0 && TryMode(dev, "Off")) continue;
                        var stat = FindMode(dev, "Static");
                        if (stat != null)
                        {
                            if (stat.ColorMode == ColorMode.ModeSpecific)
                            {
                                var n = Math.Max(1, stat.Colors.Length);
                                _client.UpdateMode(i, stat.Index, null, null, Enumerable.Repeat(c, n).ToArray());
                            }
                            else
                            {
                                _client.UpdateMode(i, stat.Index, null, null, stat.Colors);
                                if (dev.Leds.Length > 0) _client.UpdateLeds(i, Enumerable.Repeat(c, dev.Leds.Length).ToArray());
                            }
                            continue;
                        }
                        // Запасной путь: прямое управление светодиодами
                        _client.SetCustomMode(i);
                        if (dev.Leds.Length > 0) _client.UpdateLeds(i, Enumerable.Repeat(c, dev.Leds.Length).ToArray());
                    }
                    catch (Exception ex) { Log.Warn($"OpenRGB: {dev.Name}: {ex.Message}"); }
                }
            });
        }
        finally { _lock.Release(); }
    }

    /// <summary>Выключить подсветку (режим «Off», если устройство его знает, иначе чёрный цвет).</summary>
    public Task TurnOffAsync(IEnumerable<int> devices) => SetColorAsync(devices, 0, 0, 0);

    private static Mode? FindMode(Device d, string name) =>
        d.Modes.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

    private bool TryMode(Device d, string name)
    {
        var m = FindMode(d, name);
        if (m == null) return false;
        _client!.UpdateMode(d.Index, m.Index, null, null, m.Colors);
        return true;
    }

    // ── Режим «Экран»: подсветка повторяет цвет экрана ──
    private CancellationTokenSource? _sync;

    public bool ScreenSyncRunning => _sync != null;

    public void StartScreenSync(IReadOnlyList<int> devices, double brightness, Func<string?> monitor)
    {
        StopScreenSync();
        var cts = new CancellationTokenSource();
        _sync = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await _lock.WaitAsync(cts.Token);
                try
                {
                    // Прямое управление светодиодами: быстро, без записи режима в память платы на каждом кадре
                    foreach (var i in devices) _client?.SetCustomMode(i);
                }
                finally { _lock.Release(); }

                double cr = 0, cg = 0, cb = 0;
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
                while (await timer.WaitForNextTickAsync(cts.Token))
                {
                    if (_client?.Connected != true) continue;
                    var (r, g, b) = ScreenColor.Sample(monitor());
                    // плавно, без мигания
                    cr += (r - cr) * 0.35; cg += (g - cg) * 0.35; cb += (b - cb) * 0.35;
                    var c = new Color((byte)(cr * brightness), (byte)(cg * brightness), (byte)(cb * brightness));
                    await _lock.WaitAsync(cts.Token);
                    try
                    {
                        foreach (var i in devices)
                        {
                            var dev = _raw.FirstOrDefault(d => d.Index == i);
                            if (dev == null || dev.Leds.Length == 0) continue;
                            _client.UpdateLeds(i, Enumerable.Repeat(c, dev.Leds.Length).ToArray());
                        }
                    }
                    catch (Exception ex) { Log.Warn("Экран → подсветка: " + ex.Message); }
                    finally { _lock.Release(); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Warn("Режим «Экран» остановлен: " + ex.Message); }
        });
    }

    public void StopScreenSync()
    {
        _sync?.Cancel();
        _sync = null;
    }

    public static bool LaunchOpenRgb()
    {
        var exe = FindOpenRgbExe();
        if (exe == null) return false;
        try
        {
            Process.Start(new ProcessStartInfo(exe, "--server --startminimized") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("OpenRGB не запустился: " + ex.Message);
            return false;
        }
    }

    public void Dispose()
    {
        StopScreenSync();
        _client?.Dispose();
    }
}
