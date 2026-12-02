using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using Win11DynamicIsland.Core;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace Win11DynamicIsland.Services;

/// <summary>Control center toggles: Wi-Fi, Bluetooth, theme, microphone, power.</summary>
public sealed class SystemControls
{
    private Radio? _wifi, _bt;
    private bool _radiosReady;

    public bool HasWifi => _wifi != null;
    public bool HasBluetooth => _bt != null;
    public bool WifiOn => _wifi?.State == RadioState.On;
    public bool BluetoothOn => _bt?.State == RadioState.On;

    /// <summary>Something changed (radio, network). May be raised on any thread.</summary>
    public event Action? Changed;

    public async Task InitAsync()
    {
        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed) Log.Warn("No access to radios: " + access);
            foreach (var r in await Radio.GetRadiosAsync())
            {
                if (r.Kind == RadioKind.WiFi && _wifi == null) _wifi = r;
                if (r.Kind == RadioKind.Bluetooth && _bt == null) _bt = r;
            }
            if (_wifi != null) _wifi.StateChanged += (_, _) => Changed?.Invoke();
            if (_bt != null) _bt.StateChanged += (_, _) => Changed?.Invoke();
            NetworkInformation.NetworkStatusChanged += _ => Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warn("Radios unavailable: " + ex.Message);
        }
        _radiosReady = true;
        Changed?.Invoke();
    }

    public bool RadiosReady => _radiosReady;

    public string? WifiName
    {
        get
        {
            try
            {
                var p = NetworkInformation.GetInternetConnectionProfile();
                if (p?.IsWlanConnectionProfile == true) return p.WlanConnectionProfileDetails.GetConnectedSsid();
                if (p != null) return null;
            }
            catch { }
            return null;
        }
    }

    public bool WiredConnected
    {
        get
        {
            try
            {
                var p = NetworkInformation.GetInternetConnectionProfile();
                return p != null && !p.IsWlanConnectionProfile && !p.IsWwanConnectionProfile;
            }
            catch { return false; }
        }
    }

    public async Task<bool> ToggleWifiAsync() => await Toggle(_wifi);
    public async Task<bool> ToggleBluetoothAsync() => await Toggle(_bt);

    private static async Task<bool> Toggle(Radio? r)
    {
        if (r == null) return false;
        try
        {
            var res = await r.SetStateAsync(r.State == RadioState.On ? RadioState.Off : RadioState.On);
            return res == RadioAccessStatus.Allowed;
        }
        catch (Exception ex)
        {
            Log.Warn("Failed to toggle the radio: " + ex.Message);
            return false;
        }
    }

    // ── Theme ──
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public bool DarkTheme
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return (k?.GetValue("AppsUseLightTheme") as int? ?? 0) == 0;
        }
    }

    public void ToggleTheme()
    {
        var light = DarkTheme ? 1 : 0;
        using (var k = Registry.CurrentUser.CreateSubKey(PersonalizeKey))
        {
            k.SetValue("AppsUseLightTheme", light, RegistryValueKind.DWord);
            k.SetValue("SystemUsesLightTheme", light, RegistryValueKind.DWord);
        }
        Native.SendMessageTimeout(Native.HWND_BROADCAST, Native.WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 1000, out _);
    }

    // ── Windows night light (state in the user's CloudStore, no elevation) ──
    private const string NightKey = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    public bool? NightLightOn
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(NightKey);
                return k?.GetValue("Data") is byte[] d && d.Length > 18 ? d[18] == 0x15 : null;
            }
            catch { return null; }
        }
    }

    public bool ToggleNightLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(NightKey, true);
            if (k?.GetValue("Data") is not byte[] d || d.Length < 24) return false;
            var list = d.ToList();
            var on = d[18] == 0x15;
            if (on)
            {
                list[18] = 0x13;
                if (list[23] == 0x10 && list[24] == 0x00) list.RemoveRange(23, 2);
            }
            else
            {
                list[18] = 0x15;
                list.InsertRange(23, new byte[] { 0x10, 0x00 });
            }
            // Prologue timestamp: Windows uses it to detect that the state changed
            StampPrologue(list);
            k.SetValue("Data", list.ToArray(), RegistryValueKind.Binary);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Night light: " + ex.Message);
            return false;
        }
    }

    // Night light strength: in Windows settings this is a temperature from 6500 K (0%) to 1200 K (100%),
    // stored after the CF 28 marker as a zigzag VLQ (i.e. 2·K in LEB128) before the CA 32 block.
    private const string NightSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.settings\windows.data.bluelightreduction.settings";
    private const int MinK = 1200, MaxK = 6500, DefaultK = 4000;

    public int NightStrength
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(NightSettingsKey);
                if (k?.GetValue("Data") is not byte[] d) return KToStrength(DefaultK);
                var i = IndexOf(d, new byte[] { 0xCF, 0x28 });
                if (i < 0) return KToStrength(DefaultK);
                var (v, _) = ReadVlq(d, i + 2);
                return KToStrength((int)(v / 2));
            }
            catch { return KToStrength(DefaultK); }
        }
    }

    public bool SetNightStrength(int percent)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(NightSettingsKey, true);
            if (k?.GetValue("Data") is not byte[] d) return false;
            var kelvin = (int)Math.Round(MaxK - (MaxK - MinK) * Math.Clamp(percent, 0, 100) / 100.0);
            var value = WriteVlq((ulong)kelvin * 2);
            var list = d.ToList();
            int delta;
            var at = IndexOf(d, new byte[] { 0xCF, 0x28 });
            if (at >= 0)
            {
                var (_, len) = ReadVlq(d, at + 2);
                list.RemoveRange(at + 2, len);
                list.InsertRange(at + 2, value);
                delta = value.Length - len;
            }
            else
            {
                var ca32 = IndexOf(d, new byte[] { 0xCA, 0x32 });
                if (ca32 < 0) return false;
                list.InsertRange(ca32, new byte[] { 0xCF, 0x28 }.Concat(value));
                delta = 2 + value.Length;
            }
            // Body length in the prologue: 2A 2B 0E <len>
            var lenAt = IndexOf(list.ToArray(), new byte[] { 0x2A, 0x2B, 0x0E });
            if (lenAt < 0 || list[lenAt + 3] >= 0x80) return false;
            list[lenAt + 3] = (byte)(list[lenAt + 3] + delta);
            StampPrologue(list);
            k.SetValue("Data", list.ToArray(), RegistryValueKind.Binary);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Night light strength: " + ex.Message);
            return false;
        }
    }

    private static int KToStrength(int kelvin) =>
        (int)Math.Round(100.0 * (MaxK - Math.Clamp(kelvin, MinK, MaxK)) / (MaxK - MinK));

    /// <summary>Prologue timestamp (2A 06 + LEB128 Unix seconds, bytes 10-14): at least the previous value + 2.</summary>
    private static void StampPrologue(List<byte> list)
    {
        var (old, len) = ReadVlq(list.ToArray(), 10);
        if (len != 5) return;
        var ts = Math.Max((ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), old + 2);
        for (var i = 10; i < 15; i++)
        {
            list[i] = (byte)((ts & 0x7F) | (i < 14 ? 0x80UL : 0UL));
            ts >>= 7;
        }
    }

    private static (ulong Value, int Length) ReadVlq(byte[] d, int at)
    {
        ulong v = 0;
        var shift = 0;
        var i = at;
        while (i < d.Length)
        {
            var b = d[i++];
            v |= (ulong)(b & 0x7F) << shift;
            shift += 7;
            if ((b & 0x80) == 0) break;
        }
        return (v, i - at);
    }

    private static byte[] WriteVlq(ulong v)
    {
        var bytes = new List<byte>();
        do
        {
            var b = (byte)(v & 0x7F);
            v >>= 7;
            if (v != 0) b |= 0x80;
            bytes.Add(b);
        } while (v != 0);
        return bytes.ToArray();
    }

    private static int IndexOf(byte[] d, byte[] pat)
    {
        for (var i = 0; i + pat.Length <= d.Length; i++)
        {
            var ok = true;
            for (var j = 0; j < pat.Length && ok; j++) ok = d[i + j] == pat[j];
            if (ok) return i;
        }
        return -1;
    }

    // ── Microphone ──
    public bool? MicMuted
    {
        get
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                using var d = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                return d.AudioEndpointVolume.Mute;
            }
            catch { return null; }
        }
    }

    public void ToggleMic()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var d = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            d.AudioEndpointVolume.Mute = !d.AudioEndpointVolume.Mute;
        }
        catch (Exception ex) { Log.Warn("Microphone: " + ex.Message); }
    }

    // ── Power and settings ──
    public static void OpenSettings(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("Settings did not open: " + ex.Message); }
    }

    public static void Lock() => LockWorkStation();
    public static void Sleep() => SetSuspendState(false, false, false);
    public static void Restart() => Shutdown("/r /t 0");
    public static void PowerOff() => Shutdown("/s /t 0");

    private static void Shutdown(string args)
    {
        try { Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false }); }
        catch (Exception ex) { Log.Error("shutdown", ex); }
    }

    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll")]
    private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWakeEvent);
}
