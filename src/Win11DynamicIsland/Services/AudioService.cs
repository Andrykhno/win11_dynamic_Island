using NAudio.CoreAudioApi;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

/// <summary>Уровень звука (для эквалайзера) и громкость устройства вывода по умолчанию.</summary>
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
                // Переспрашиваем устройство раз в 5 с: пользователь мог переключить наушники/колонки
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
                Log.Warn("Нет устройства вывода: " + ex.Message);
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

    public void Dispose()
    {
        _dev?.Dispose();
        _enum?.Dispose();
    }
}
