using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

/// <summary>Audio level (for the equalizer) and volume of the default output device.</summary>
public sealed class AudioService : IDisposable
{
    private MMDeviceEnumerator? _enum;
    private MMDevice? _dev;
    private DateTime _devAt;

    private MMDevice? Device
    {
        get
        {
            try
            {
                // Re-query the device every 5 s: the user may have switched headphones/speakers
                if (_dev == null || DateTime.UtcNow - _devAt > TimeSpan.FromSeconds(5))
                {
                    _enum ??= new MMDeviceEnumerator();
                    var d = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    if (_dev == null || _dev.ID != d.ID)
                    {
                        _dev?.Dispose();
                        _dev = d;
                    }
                    else d.Dispose();
                    _devAt = DateTime.UtcNow;
                }
                return _dev;
            }
            catch (Exception ex)
            {
                Log.Warn("No output device: " + ex.Message);
                _dev = null;
                return null;
            }
        }
    }

    public float Peak()
    {
        try { return Device?.AudioMeterInformation.MasterPeakValue ?? 0; }
        catch { _dev = null; return 0; }
    }

    public float Volume
    {
        get
        {
            try { return Device?.AudioEndpointVolume.MasterVolumeLevelScalar ?? 0; }
            catch { return 0; }
        }
        set
        {
            try
            {
                var d = Device;
                if (d == null) return;
                d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(value, 0f, 1f);
                if (value > 0 && d.AudioEndpointVolume.Mute) d.AudioEndpointVolume.Mute = false;
            }
            catch { }
        }
    }

    public string DeviceName
    {
        get
        {
            try { return Device?.FriendlyName ?? ""; }
            catch { return ""; }
        }
    }

    public sealed record OutputDevice(string Id, string Name, bool IsDefault);

    /// <summary>Active output devices (speakers, headphones, monitors with audio).</summary>
    public List<OutputDevice> Outputs()
    {
        var list = new List<OutputDevice>();
        try
        {
            _enum ??= new MMDeviceEnumerator();
            string? def = null;
            try { using var d = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); def = d.ID; } catch { }
            foreach (var d in _enum.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (d) list.Add(new OutputDevice(d.ID, d.FriendlyName, d.ID == def));
            }
        }
        catch (Exception ex) { Log.Warn("Output devices: " + ex.Message); }
        return list;
    }

    /// <summary>Make a device the Windows default for every role (same as the Windows sound flyout).</summary>
    public bool SetDefaultOutput(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new CPolicyConfigClient();
            for (var role = 0; role < 3; role++) policy.SetDefaultEndpoint(id, role); // console, multimedia, communications
            _dev?.Dispose();
            _dev = null; // re-read on next use
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Switching the output device failed: " + ex.Message);
            return false;
        }
    }

    public void Dispose()
    {
        _dev?.Dispose();
        _enum?.Dispose();
    }

    // Undocumented but stable since Windows 7: the interface the Windows sound settings use.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string id, IntPtr format);
        [PreserveSig] int GetDeviceFormat(string id, bool def, IntPtr format);
        [PreserveSig] int ResetDeviceFormat(string id);
        [PreserveSig] int SetDeviceFormat(string id, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod(string id, bool def, IntPtr defPeriod, IntPtr minPeriod);
        [PreserveSig] int SetProcessingPeriod(string id, IntPtr period);
        [PreserveSig] int GetShareMode(string id, IntPtr mode);
        [PreserveSig] int SetShareMode(string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue(string id, bool fxStore, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue(string id, bool fxStore, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility(string id, bool visible);
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class CPolicyConfigClient { }
}
