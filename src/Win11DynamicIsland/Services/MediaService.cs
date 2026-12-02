using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Win11DynamicIsland.Core;
using Windows.Foundation;
using Windows.Media.Control;

namespace Win11DynamicIsland.Services;

/// <summary>Now playing: any player that reports to Windows (Spotify, browsers and so on).</summary>
public sealed class MediaService
{
    private readonly Dispatcher _ui = Application.Current.Dispatcher;
    private GlobalSystemMediaTransportControlsSessionManager? _mgr;
    private GlobalSystemMediaTransportControlsSession? _session;
    private TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs>? _onProps;
    private TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs>? _onPlayback;
    private TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs>? _onTimeline;
    private int _propsVersion;
    private TimeSpan _pos;
    private DateTimeOffset _posAt;

    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public string Album { get; private set; } = "";
    public ImageSource? Cover { get; private set; }
    public bool IsPlaying { get; private set; }
    public TimeSpan Duration { get; private set; }
    public string? AppId { get; private set; }
    public DateTime LastPlayingAt { get; private set; }
    /// <summary>The player allows seeking through Windows.</summary>
    public bool CanSeek { get; private set; }
    public bool CanShuffle { get; private set; }
    public bool CanRepeat { get; private set; }
    public bool Shuffle { get; private set; }
    /// <summary>None, List (playlist) or Track (one song).</summary>
    public Windows.Media.MediaPlaybackAutoRepeatMode Repeat { get; private set; }

    public bool HasTrack => _session != null && Title.Length > 0;
    public string TrackKey => Artist + "\u0001" + Title;

    public TimeSpan Position
    {
        get
        {
            var p = _pos;
            if (IsPlaying) p += DateTimeOffset.Now - _posAt;
            if (Duration > TimeSpan.Zero && p > Duration) p = Duration;
            return p < TimeSpan.Zero ? TimeSpan.Zero : p;
        }
    }

    /// <summary>Track, cover or playback state changed.</summary>
    public event Action? Changed;

    public async Task InitAsync()
    {
        try
        {
            _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _mgr.CurrentSessionChanged += (_, _) => _ui.InvokeAsync(PickSession);
            _mgr.SessionsChanged += (_, _) => _ui.InvokeAsync(PickSession);
            PickSession();
        }
        catch (Exception ex)
        {
            Log.Error("Media service unavailable", ex);
        }
    }

    private void PickSession()
    {
        if (_mgr == null) return;
        try
        {
            var cur = _mgr.GetCurrentSession();
            if (cur == null)
            {
                var all = _mgr.GetSessions();
                cur = all.FirstOrDefault(s => s.GetPlaybackInfo()?.PlaybackStatus ==
                                              GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                      ?? all.FirstOrDefault();
            }
            Attach(cur);
        }
        catch (Exception ex)
        {
            Log.Warn("Media session selection error: " + ex.Message);
        }
    }

    private void Attach(GlobalSystemMediaTransportControlsSession? s)
    {
        if (_session != null && s != null && _session.SourceAppUserModelId == s.SourceAppUserModelId) return;

        if (_session != null)
        {
            try
            {
                if (_onProps != null) _session.MediaPropertiesChanged -= _onProps;
                if (_onPlayback != null) _session.PlaybackInfoChanged -= _onPlayback;
                if (_onTimeline != null) _session.TimelinePropertiesChanged -= _onTimeline;
            }
            catch { }
        }

        _session = s;
        AppId = s?.SourceAppUserModelId;
        if (s == null)
        {
            Title = Artist = Album = "";
            Cover = null;
            IsPlaying = false;
            Duration = TimeSpan.Zero;
            _pos = TimeSpan.Zero;
            Changed?.Invoke();
            return;
        }

        _onProps = (_, _) => _ui.InvokeAsync(() => _ = UpdatePropsAsync());
        _onPlayback = (_, _) => _ui.InvokeAsync(UpdatePlayback);
        _onTimeline = (_, _) => _ui.InvokeAsync(UpdateTimeline);
        s.MediaPropertiesChanged += _onProps;
        s.PlaybackInfoChanged += _onPlayback;
        s.TimelinePropertiesChanged += _onTimeline;

        UpdatePlayback();
        UpdateTimeline();
        _ = UpdatePropsAsync();
    }

    private async Task UpdatePropsAsync()
    {
        var s = _session;
        if (s == null) return;
        var ver = ++_propsVersion;
        try
        {
            var p = await s.TryGetMediaPropertiesAsync();
            if (ver != _propsVersion || p == null) return;
            var newTitle = p.Title ?? "";
            var newArtist = string.IsNullOrEmpty(p.Artist) ? p.AlbumArtist ?? "" : p.Artist;
            var trackChanged = newTitle != Title || newArtist != Artist;
            Title = newTitle;
            Artist = newArtist;
            Album = p.AlbumTitle ?? "";
            if (trackChanged) Cover = null;

            if (p.Thumbnail != null)
            {
                using var ras = await p.Thumbnail.OpenReadAsync();
                using var stream = ras.AsStreamForRead();
                var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                if (ver != _propsVersion) return;
                ms.Position = 0;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 256;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                Cover = bi;
            }
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warn("Failed to read the track: " + ex.Message);
            Changed?.Invoke();
        }
    }

    private void UpdatePlayback()
    {
        try
        {
            var info = _session?.GetPlaybackInfo();
            var playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            if (IsPlaying && !playing) _pos = Position; // freeze the position on pause
            if (playing && !IsPlaying) _posAt = DateTimeOffset.Now;
            if (playing || IsPlaying) LastPlayingAt = DateTime.Now;
            IsPlaying = playing;
            CanSeek = info?.Controls?.IsPlaybackPositionEnabled == true;
            CanShuffle = info?.Controls?.IsShuffleEnabled == true;
            CanRepeat = info?.Controls?.IsRepeatEnabled == true;
            Shuffle = info?.IsShuffleActive == true;
            Repeat = info?.AutoRepeatMode ?? Windows.Media.MediaPlaybackAutoRepeatMode.None;
            Changed?.Invoke();
        }
        catch { }
    }

    private void UpdateTimeline()
    {
        try
        {
            var t = _session?.GetTimelineProperties();
            if (t == null) return;
            Duration = t.EndTime - t.StartTime;
            _pos = t.Position;
            _posAt = t.LastUpdatedTime == default ? DateTimeOffset.Now : t.LastUpdatedTime;
            // Some players send a stale LastUpdatedTime while paused
            if (!IsPlaying) _posAt = DateTimeOffset.Now;
        }
        catch { }
    }

    public async Task PlayPauseAsync() { try { if (_session != null) await _session.TryTogglePlayPauseAsync(); } catch { } }
    public async Task NextAsync() { try { if (_session != null) await _session.TrySkipNextAsync(); } catch { } }
    public async Task PrevAsync() { try { if (_session != null) await _session.TrySkipPreviousAsync(); } catch { } }

    public async Task ToggleShuffleAsync()
    {
        try { if (_session != null) await _session.TryChangeShuffleActiveAsync(!Shuffle); } catch { }
    }

    /// <summary>
    /// Forward: off → repeat playlist → repeat one song → off (like Spotify).
    /// Backward: repeat one song → repeat playlist → off → repeat one song.
    /// </summary>
    public async Task CycleRepeatAsync(bool backward = false)
    {
        var next = (Repeat, backward) switch
        {
            (Windows.Media.MediaPlaybackAutoRepeatMode.None, false) => Windows.Media.MediaPlaybackAutoRepeatMode.List,
            (Windows.Media.MediaPlaybackAutoRepeatMode.List, false) => Windows.Media.MediaPlaybackAutoRepeatMode.Track,
            (_, false) => Windows.Media.MediaPlaybackAutoRepeatMode.None,
            (Windows.Media.MediaPlaybackAutoRepeatMode.Track, true) => Windows.Media.MediaPlaybackAutoRepeatMode.List,
            (Windows.Media.MediaPlaybackAutoRepeatMode.List, true) => Windows.Media.MediaPlaybackAutoRepeatMode.None,
            (_, true) => Windows.Media.MediaPlaybackAutoRepeatMode.Track,
        };
        try { if (_session != null) await _session.TryChangeAutoRepeatModeAsync(next); } catch { }
    }

    public async Task SeekAsync(TimeSpan to)
    {
        try
        {
            if (_session == null) return;
            if (await _session.TryChangePlaybackPositionAsync(to.Ticks))
            {
                _pos = to;
                _posAt = DateTimeOffset.Now;
            }
        }
        catch { }
    }

    /// <summary>Show the player window. Always launched as the regular user.</summary>
    public void OpenPlayer()
    {
        var id = AppId;
        if (string.IsNullOrEmpty(id)) return;
        try
        {
            var name = Path.GetFileNameWithoutExtension(id);
            var proc = Process.GetProcessesByName(name).FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
            if (proc != null)
            {
                var h = proc.MainWindowHandle;
                if (Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);
                Native.SetForegroundWindow(h);
                return;
            }
            if (id.Contains('!'))
                Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{id}") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Failed to open the player: " + ex.Message);
        }
    }
}
