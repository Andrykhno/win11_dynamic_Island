using System.Diagnostics;
using NAudio.CoreAudioApi;
using OpenRGB.NET;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

public sealed record RgbDevice(int Index, string Name, string Type, int LedCount);

/// <summary>
/// PC lighting through OpenRGB (SDK server on 127.0.0.1:6742). We do not write lighting drivers:
/// OpenRGB itself handles MSI Mystic Light, RAM, GPUs and LED strips.
/// </summary>
public sealed class RgbService : IDisposable
{
    /// <summary>How many LEDs to assign to an empty addressable zone (JRAINBOW); extra ones simply stay dark.</summary>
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

    /// <summary>Connect (if OpenRGB is running) and read the devices.</summary>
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
                    Log.Info("OpenRGB unavailable: " + ex.Message);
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
                    // Addressable headers (JRAINBOW) arrive empty: OpenRGB does not know how many LEDs are attached
                    if (z.Type == ZoneType.Linear && z.LedCount == 0 && z.LedsMax > 0)
                    {
                        var size = (int)Math.Clamp(DefaultArgbLeds, z.LedsMin, z.LedsMax);
                        try
                        {
                            _client.ResizeZone(d.Index, z.Index, size);
                            resized = true;
                            Log.Info($"OpenRGB: zone \"{z.Name}\" on \"{d.Name}\" -> {size} LEDs");
                        }
                        catch (Exception ex) { Log.Warn("ResizeZone: " + ex.Message); }
                    }
                }
            if (resized) _raw = _client.GetAllControllerData();
        }
        Devices = _raw.Select(d => new RgbDevice(d.Index, d.Name, d.Type.ToString(), d.Leds.Length)).ToList();
    }

    /// <summary>One color for the devices. Prefer the "Static" mode (reliable on MSI boards), otherwise "Direct".</summary>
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
                        // Fallback: direct per-LED control
                        _client.SetCustomMode(i);
                        if (dev.Leds.Length > 0) _client.UpdateLeds(i, Enumerable.Repeat(c, dev.Leds.Length).ToArray());
                    }
                    catch (Exception ex) { Log.Warn($"OpenRGB: {dev.Name}: {ex.Message}"); }
                }
            });
        }
        finally { _lock.Release(); }
    }

    /// <summary>Turn lighting off ("Off" mode if the device has it, otherwise black).</summary>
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

    // ── Screen mode: lighting follows the screen color ──
    private CancellationTokenSource? _sync;

    public bool ScreenSyncRunning => _sync != null;

    public void StartScreenSync(IReadOnlyList<int> devices, double brightness, Func<string?> monitor) =>
        StartLoop(devices, brightness, 100, 0.35, () => ScreenColor.Sample(monitor()));

    /// <summary>Music mode: the chosen color pulses with the sound that is playing.</summary>
    public void StartMusicSync(IReadOnlyList<int> devices, double brightness, byte r, byte g, byte b)
    {
        MMDeviceEnumerator? en = null;
        MMDevice? dev = null;
        var devAt = DateTime.MinValue;
        double avg = 0, flash = 0;
        // Beats always flash at full brightness; between beats the glow is a quarter of the brightness slider.
        var floor = Math.Clamp(brightness * 0.25, 0.02, 0.25); // between beats: a quarter of the slider
        StartLoop(devices, 1.0, 25, 0.85, () =>
        {
            float peak = 0;
            try
            {
                // own meter on this background thread (COM objects are per thread)
                if (dev == null || DateTime.UtcNow - devAt > TimeSpan.FromSeconds(5))
                {
                    en ??= new MMDeviceEnumerator();
                    dev?.Dispose();
                    dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    devAt = DateTime.UtcNow;
                }
                peak = dev.AudioMeterInformation.MasterPeakValue;
            }
            catch { dev = null; }
            // Onsets: how far the current peak jumps above the recent average loudness.
            avg += (peak - avg) * 0.04;
            var onset = Math.Max(0, peak - avg * 1.15);
            // A jump fires a full flash that fades quickly; steady sound only gives a soft glow.
            flash = Math.Max(Math.Min(1, onset * 5), flash * 0.72);
            var glow = Math.Min(1, peak * 1.2) * 0.35;
            var k = floor + (1 - floor) * Math.Min(1, Math.Max(flash, glow));
            return ((byte)(r * k), (byte)(g * k), (byte)(b * k));
        });
    }

    private void StartLoop(IReadOnlyList<int> devices, double brightness, int intervalMs, double smoothing, Func<(byte R, byte G, byte B)> source)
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
                    // Direct per-LED control: fast, and the mode is not written to the board memory on every frame
                    foreach (var i in devices) _client?.SetCustomMode(i);
                }
                finally { _lock.Release(); }

                double cr = 0, cg = 0, cb = 0;
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));
                while (await timer.WaitForNextTickAsync(cts.Token))
                {
                    if (_client?.Connected != true) continue;
                    var (r, g, b) = source();
                    // smooth, no flicker
                    cr += (r - cr) * smoothing; cg += (g - cg) * smoothing; cb += (b - cb) * smoothing;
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
                    catch (Exception ex) { Log.Warn("Screen -> lighting: " + ex.Message); }
                    finally { _lock.Release(); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Warn("Screen mode stopped: " + ex.Message); }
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
            Log.Warn("OpenRGB failed to start: " + ex.Message);
            return false;
        }
    }

    public void Dispose()
    {
        StopScreenSync();
        _client?.Dispose();
    }
}
