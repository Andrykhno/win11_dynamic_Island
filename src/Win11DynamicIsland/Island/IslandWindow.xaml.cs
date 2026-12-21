using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Rectangle = System.Windows.Shapes.Rectangle;
using System.Windows.Threading;
using Win11DynamicIsland.Core;
using Win11DynamicIsland.Services;
using Win11DynamicIsland.Ui;

namespace Win11DynamicIsland.Island;

public partial class IslandWindow : Window
{
    private enum Mode { Idle, Music, Expanded, Game, GameStats, Drop }

    // Window size: compact for the collapsed island, large only while expanded
    // Window width is constant: a layered window draws the island shifted for a couple of frames when its width changes
    private const double CompactW = 780, CompactH = 120, LargeW = 780, LargeH = 420, TopGap = 8;
    private const double MarqueeWidth = 215;
    private static CultureInfo Ru => Loc.Culture;

    private readonly Spring _w = new(210), _h = new(36), _dx = new(0), _dy = new(0);
    private readonly Spring _sx = new(1, 0.0005), _sy = new(1, 0.0005);
    private readonly RectangleGeometry _clip = new();

    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _proximity = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _eq = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(66) };
    private readonly DispatcherTimer _fullscreen = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _progress = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _wipeDisarm = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly double[] _eqLevels = new double[4];
    private readonly Random _rnd = new();

    private IntPtr _hwnd;
    private double _winW = CompactW, _winH = CompactH;
    private Mode _mode = Mode.Idle;
    private bool _expanded, _animating, _hiddenForFullscreen, _seeking, _updatingVolume, _updatingSettings, _wipeArmed;
    private TimeSpan _lastFrame;
    private string _tab = "home";
    private FrameworkElement _currentView;
    private string _marqueeText = "";

    // Game mode
    private bool _game, _gameHover, _statsPrimed;
    private const int GameStatsEveryMin = 10;
    private const double GameOpacity = 1.0; // the island no longer fades in games: one look everywhere

    // Music capsule: shows the time; the title slides in briefly when a track changes or starts
    private bool _musicTitle, _wasPlaying;
    private DateTime _titleUntil;
    private string? _lastTrackKey;

    private int _winX, _winY;
    private double _scale = 1;
    private DateTime _nextStats, _statsUntil;

    private string? _lyricsKey;
    private Lyrics? _lyrics;
    private int _lyricIndex = -1;
    private readonly List<TextBlock> _lyricBlocks = new();

    /// <summary>Check mode: off-screen window, no animations, never takes focus.</summary>
    private readonly bool _snapshot;

    private bool Instant => _snapshot || ThemeManager.ReduceMotion;

    /// <summary>Background image for --snapshot (wallpaper by default).</summary>
    public static string? SnapshotBackground { get; set; }

    public IslandWindow(bool snapshot = false)
    {
        _snapshot = snapshot;
        InitializeComponent();
        Loc.Apply(this);
        _currentView = IdleView;
        Capsule.Clip = _clip;

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            Reposition();
            UpdateClock();
            UpdateWeather();
            UpdateMedia();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Reposition, DispatcherPriority.Background);
        Wheel.Picking += Wheel_Picking;
        Wheel.Picked += Wheel_Picked;
        Deactivated += (_, _) => { if (_expanded) Collapse(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _wheelOpen)
            {
                CloseWheel();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && _outputOpen)
            {
                CloseOutputPanel();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && _expanded)
            {
                Collapse();
                e.Handled = true;
            }
        };

        _clock.Tick += (_, _) => UpdateClock();
        _proximity.Tick += (_, _) => Proximity();
        _eq.Tick += (_, _) => EqTick();
        _fullscreen.Tick += (_, _) => CheckFullscreen();
        _progress.Tick += (_, _) => ProgressTick();
        _wipeDisarm.Tick += (_, _) => DisarmWipe();
        _clock.Start();
        _proximity.Start();
        _fullscreen.Start();

        App.Weather.Changed += UpdateWeather;
        App.Media.Changed += UpdateMedia;
        App.Battery.Updated += OnBatteryUpdated;
        UpdateBattery();
        SettingsStore.Changed += OnSettingsChanged;

        Closed += (_, _) =>
        {
            foreach (var t in new[] { _clock, _proximity, _eq, _fullscreen, _progress, _wipeDisarm }) t.Stop();
            if (_animating) CompositionTarget.Rendering -= OnRendering;
            App.Weather.Changed -= UpdateWeather;
            App.Media.Changed -= UpdateMedia;
            App.Battery.Updated -= OnBatteryUpdated;
            SettingsStore.Changed -= OnSettingsChanged;
            _frostTimer.Stop();
        };

        BuildAccentRow();
        BuildControls();
    }

    public void OnControlsChanged()
    {
        if (_expanded && _tab == "home") RefreshControls();
    }

    // ───────────────────────── Window and position ─

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        // Hidden from Alt+Tab and the taskbar; clicks do not steal focus
        Native.AddExStyle(_hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
        if (_snapshot) return;
        // Island
        _frostOk = Frost.ExcludeFromCapture(_hwnd);
        if (!_frostOk) Log.Warn("Capture exclusion unavailable: frosted glass disabled");
        _frostTimer.Tick += (_, _) => CaptureFrost();
        _frostTimer.Start();
        ApplyCapsuleBackground();
    }

    public void Reposition() => SetWindowSize(_expanded ? LargeW : CompactW, _expanded ? LargeH : CompactH);

    /// <summary>Place the window at the top center of the primary monitor in a single call.</summary>
    private void SetWindowSize(double w, double h)
    {
        if (_hwnd == IntPtr.Zero) return;
        _winW = w;
        _winH = h;
        if (_snapshot)
        {
            Width = w;
            Height = h;
            Root.Width = w;
            Root.Height = h;
            Apply();
            CaptureFrost();
            return;
        }
        var mi = Native.PrimaryMonitor();
        var scale = Native.PrimaryScale();
        var pw = (int)Math.Ceiling(w * scale);
        var ph = (int)Math.Ceiling(h * scale);
        var x = mi.rcMonitor.Left + (mi.rcMonitor.Width - pw) / 2;
        var y = mi.rcMonitor.Top;
        Root.Width = w;
        Root.Height = h;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, pw, ph, Native.SWP_NOACTIVATE);
        _winX = x; _winY = y; _scale = scale;
        CaptureFrost();
        Apply();
    }

    private void CheckFullscreen()
    {
        if (_expanded || _snapshot) return;
        var full = Native.IsForegroundFullscreen(_hwnd);
        const bool hide = false; // games always use game mode
        SetGame(full && !hide);
        var fs = full && hide;
        if (fs && !_hiddenForFullscreen)
        {
            _hiddenForFullscreen = true;
            _proximity.Stop();
            _eq.Stop();
            StopMarquee();
            Hide();
            UpdateBackdrop();
        }
        else if (!fs && _hiddenForFullscreen)
        {
            _hiddenForFullscreen = false;
            Show();
            Reposition();
            _proximity.Start();
            if (_currentView == MusicView && _musicTitle) StartMarquee();
            UpdateMedia();
            UpdateBackdrop();
        }
    }

    // ───────────────────────── Animation ─

    private IEnumerable<Spring> Springs { get { yield return _w; yield return _h; yield return _dx; yield return _dy; yield return _sx; yield return _sy; } }

    private void Kick()
    {
        if (Instant)
        {
            foreach (var s in Springs) s.Snap();
            Apply();
            OnSettled();
            return;
        }
        if (_animating) return;
        _animating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        if (t == _lastFrame) return;
        var dt = _lastFrame == TimeSpan.Zero ? 1 / 60.0 : (t - _lastFrame).TotalSeconds;
        _lastFrame = t;
        dt = Math.Min(dt, 1 / 20.0);

        var moving = false;
        const int sub = 3;
        foreach (var s in Springs)
        {
            var m = false;
            for (var i = 0; i < sub; i++) m |= s.Step(dt / sub);
            moving |= m;
        }
        Apply();
        if (!moving)
        {
            CompositionTarget.Rendering -= OnRendering;
            _animating = false;
            OnSettled();
        }
    }

    private void Apply()
    {
        double w = _w.Value, h = _h.Value;
        if (w < 1 || h < 1) return;
        Capsule.Width = w;
        Capsule.Height = h;
        Canvas.SetLeft(Capsule, (_winW - w) / 2);
        Canvas.SetTop(Capsule, TopGap);
        var r = Math.Min(h / 2, 24);
        Capsule.CornerRadius = new CornerRadius(r);
        Edge.CornerRadius = new CornerRadius(r);
        _clip.Rect = new Rect(0, 0, w, h);
        _clip.RadiusX = _clip.RadiusY = r;
        CapScale.ScaleX = _sx.Value;
        CapScale.ScaleY = _sy.Value;
        CapShift.X = _dx.Value;
        CapShift.Y = _dy.Value;
        MusicView.Width = Math.Max(150, w);
        foreach (var v in new FrameworkElement[] { IdleView, MusicView, ExpandedView, GameView, DropView })
        {
            Canvas.SetLeft(v, Math.Round((w - v.Width) / 2));
            Canvas.SetTop(v, 0);
        }
        UpdateBackdrop();
    }

    private void OnSettled()
    {
        // Shrink the window only once the island has collapsed
        if (!_expanded && _winH > CompactH) SetWindowSize(CompactW, CompactH);
    }

    private void SetTargets()
    {
        var (tw, th) = _mode switch
        {
            Mode.Expanded => (720.0, 380.0),
            Mode.Music => (_musicTitle ? 300.0 : 190.0, 36.0),
            Mode.Game => (App.Media.HasTrack ? 116.0 : 66.0, 28.0),
            Mode.GameStats => (290.0, 28.0),
            Mode.Drop => (300.0, 44.0),
            _ => (210.0, 36.0),
        };
        _w.Aim(tw);
        _h.Aim(th);
        Kick();
    }

    private void ChangeMode(Mode m)
    {
        if (m == _mode) return;
        _mode = m;
        SetTargets();
        ShowView(m switch
        {
            Mode.Expanded => ExpandedView,
            Mode.Music => MusicView,
            Mode.Game or Mode.GameStats => GameView,
            Mode.Drop => DropView,
            _ => IdleView,
        });
        UpdateGameView();
        UpdateCapsuleOpacity();
        ApplyCapsuleBackground();
        UpdateBackdrop();
    }

    /// <summary>Crossfade the capsule content.</summary>
    private void ShowView(FrameworkElement target)
    {
        if (_currentView == target) return;
        var old = _currentView;
        _currentView = target;
        var reduce = Instant;

        old.IsHitTestVisible = false;
        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(reduce ? 0 : 120));
        fadeOut.Completed += (_, _) => { if (_currentView != old) old.Visibility = Visibility.Collapsed; };
        old.BeginAnimation(OpacityProperty, fadeOut);

        target.Visibility = Visibility.Visible;
        target.IsHitTestVisible = true;
        var fadeIn = new DoubleAnimation(1, TimeSpan.FromMilliseconds(reduce ? 0 : 200))
        {
            BeginTime = TimeSpan.FromMilliseconds(reduce ? 0 : 70),
        };
        target.BeginAnimation(OpacityProperty, fadeIn);

        if (target == MusicView)
        {
            if (_musicTitle) StartMarquee();
            if (App.Media.IsPlaying) _eq.Start();
        }
        else
        {
            StopMarquee();
            _eq.Stop();
        }
    }

    /// <summary>"Alive" island: leans toward the cursor and grows slightly on hover.</summary>
    private void Proximity()
    {
        if (_expanded || !IsVisible || (Instant && !_game)) return;
        if (!Native.GetCursorPos(out var p)) return;
        Point pt;
        try { pt = Root.PointFromScreen(new Point(p.X, p.Y)); }
        catch { return; }

        double w = _w.Target, h = _h.Target;
        double cx = _winW / 2, cy = TopGap + h / 2;
        var ex = Math.Max(0, Math.Abs(pt.X - cx) - w / 2);
        var ey = Math.Max(0, Math.Abs(pt.Y - cy) - h / 2);
        var d = Math.Sqrt(ex * ex + ey * ey);
        var k = d >= 150 ? 0 : 1 - d / 150;
        var hover = d < 0.5;

        if (_game)
        {
            // No motion in games: hover only reveals the load stats
            _proximity.Interval = TimeSpan.FromMilliseconds(100);
            if (hover != _gameHover)
            {
                _gameHover = hover;
                if (hover) { App.Stats.Sample(); UpdateStats(); }
                Reevaluate();
                UpdateCapsuleOpacity();
            }
            return;
        }

        _proximity.Interval = TimeSpan.FromMilliseconds(k > 0 ? 33 : 150);

        var tdx = Math.Clamp((pt.X - cx) * 0.04, -6, 6) * k;
        var tdy = Math.Clamp((pt.Y - cy) * 0.04, -2, 6) * k;
        var tsx = hover ? 1.03 : 1 + 0.04 * k * k;
        var tsy = hover ? 1.03 : 1 + 0.015 * k * k;

        var changed = _dx.Aim(tdx) | _dy.Aim(tdy) | _sx.Aim(tsx) | _sy.Aim(tsy);
        if (changed) Kick();
    }

    // ───────────────────────── Expand ─

    public void Expand(string? tab = null)
    {
        if (tab != null) SelectTab(tab);
        if (_hiddenForFullscreen)
        {
            _hiddenForFullscreen = false;
            Show();
        }
        if (_expanded)
        {
            Activate();
            return;
        }
        _expanded = true;
        ApplyCapsuleBackground();
        SetWindowSize(LargeW, LargeH);
        CaptureFrost();
        _frostTimer.Interval = TimeSpan.FromMilliseconds(150);
        Native.AddExStyle(_hwnd, 0, Native.WS_EX_NOACTIVATE);
        _dx.Aim(0); _dy.Aim(0); _sx.Aim(1); _sy.Aim(1);
        RefreshExpanded();
        ChangeMode(Mode.Expanded);
        _progress.Start();
        if (_snapshot) return;
        Activate();
        Focus();
    }

    /// <summary>Render every island state to PNG (for checks without showing anything on screen).</summary>
    public async Task RenderSnapshotsAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        _snapWall = LoadWallpaper();
        CaptureFrost();
        await Task.Delay(300);
        Save(Path.Combine(dir, "1-idle.png"));
        foreach (var (tab, name) in new[] { ("home", "2-home"), ("music", "3-music"), ("light", "4-light"), ("system", "5-system"), ("settings", "6-settings") })
        {
            Expand(tab);
            await Task.Delay(tab is "music" or "light" or "system" ? 3000 : 400);
            Save(Path.Combine(dir, name + ".png"));
        }
        Expand("light");
        OpenWheel();
        await Task.Delay(400);
        Save(Path.Combine(dir, "4b-wheel.png"));
        CloseWheel(showTab: false);
        Expand("home");
        OpenOutputPanel();
        await Task.Delay(400);
        Save(Path.Combine(dir, "6b-output.png"));
        CloseOutputPanel();
        Collapse();
        _mode = Mode.Expanded; // force the music capsule
        ChangeMode(Mode.Music);
        await Task.Delay(300);
        Save(Path.Combine(dir, "7-music-capsule.png"));
        SetGame(true);
        GameTime.Text = DateTime.Now.ToString("HH:mm", Ru);
        await Task.Delay(300);
        Save(Path.Combine(dir, "8-game.png"));
        App.Stats.Sample();
        await Task.Delay(1100);
        _statsUntil = DateTime.Now.AddSeconds(8);
        UpdateStats();
        Reevaluate();
        await Task.Delay(300);
        Save(Path.Combine(dir, "9-game-stats.png"));
    }

    private static System.Windows.Media.Imaging.BitmapSource? LoadWallpaper()
    {
        try
        {
            var path = SnapshotBackground ?? Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", null) as string;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            if (!File.Exists(path)) return null;
            var bi = new System.Windows.Media.Imaging.BitmapImage();
            bi.BeginInit();
            bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }

    private void Save(string file)
    {
        UpdateLayout();
        var scale = 1.5;
        var w = _winW;
        var h = _expanded ? LargeH : 60;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x5A, 0x60, 0x68)), null, new Rect(0, 0, w, h));
            if (_snapWall != null)
            {
                var k = _snapWall.PixelWidth / 1920.0;
                var rw = (int)(w * k);
                var rh = Math.Min(_snapWall.PixelHeight, (int)(h * k));
                dc.DrawImage(new System.Windows.Media.Imaging.CroppedBitmap(_snapWall, new Int32Rect((_snapWall.PixelWidth - rw) / 2, 0, rw, rh)), new Rect(0, 0, w, h));
            }
            dc.DrawRectangle(new VisualBrush(Root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h) }, null, new Rect(0, 0, w, h));
        }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    public void Collapse()
    {
        if (!_expanded) return;
        _expanded = false;
        ShowPower(false);
        if (_outputOpen) CloseOutputPanel();
        CloseWheel();
        ApplyCapsuleBackground();
        _frostTimer.Interval = TimeSpan.FromMilliseconds(500);
        Native.AddExStyle(_hwnd, Native.WS_EX_NOACTIVATE);
        _progress.Stop();
        _sysTimer.Stop();
        DisarmWipe();
        Reevaluate();
    }

    public void ToggleExpand()
    {
        if (_expanded) Collapse();
        else Expand();
    }

    private void Capsule_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_expanded) return;
        Expand();
        e.Handled = true;
    }

    private void Reevaluate()
    {
        if (_expanded)
        {
            ChangeMode(Mode.Expanded);
            return;
        }
        if (_dropActive || DateTime.Now < _dropMsgUntil)
        {
            ChangeMode(Mode.Drop);
            return;
        }
        if (_game)
        {
            ChangeMode(_gameHover || DateTime.Now < _statsUntil ? Mode.GameStats : Mode.Game);
            return;
        }
        var m = App.Media;
        var music = m.HasTrack && (m.IsPlaying || DateTime.Now - m.LastPlayingAt < TimeSpan.FromSeconds(8));
        ChangeMode(music ? Mode.Music : Mode.Idle);
    }

    private void RefreshExpanded()
    {
        UpdateGreeting();
        UpdateWeather();
        UpdateMedia();
        SyncVolume(force: true);
        ShowTab(_tab);
    }

    // ───────────────────────── Tabs ─

    private void SelectTab(string tab)
    {
        var rb = tab switch
        {
            "music" => TabMusic,
            "settings" => TabSettings,
            "light" => TabLight,
            "system" => TabSystem,
            _ => TabHome,
        };
        if (rb.IsChecked == true) ShowTab(tab);
        else rb.IsChecked = true;
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (HomeTab == null) return; // InitializeComponent is still running
        if (_outputOpen) { _outputOpen = false; OutputPanel.Visibility = Visibility.Collapsed; }
        CloseWheel(showTab: false);
        ShowTab((string)((RadioButton)sender).Tag);
    }

    private void ShowTab(string tab)
    {
        _tab = tab;
        HomeTab.Visibility = tab == "home" ? Visibility.Visible : Visibility.Collapsed;
        MusicTab.Visibility = tab == "music" ? Visibility.Visible : Visibility.Collapsed;
        SettingsTab.Visibility = tab == "settings" ? Visibility.Visible : Visibility.Collapsed;
        LightTab.Visibility = tab == "light" ? Visibility.Visible : Visibility.Collapsed;
        SystemTab.Visibility = tab == "system" ? Visibility.Visible : Visibility.Collapsed;
        if (tab == "system") StartSystem(); else _sysTimer.Stop();
        if (tab != "home") ShowPower(false);
        switch (tab)
        {
            case "home": UpdateGreeting(); RefreshControls(); break;
            case "music": _ = LoadLyricsAsync(); ProgressTick(); break;
            case "settings": FillSettings(); UpdateStyleTab(); break;
            case "light": _ = LoadLightAsync(); break;
        }
    }

    // ───────────────────────── Clock and date ─

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var t = now.ToString("HH:mm", Ru);
        IdleTime.Text = t;
        HeaderTime.Text = now.ToString("ddd, d MMMM", Ru) + "  ·  " + t;
        GameTime.Text = t;
        MusicTime.Text = t;
        SetMusicTitle(now < _titleUntil);
        if (_game) GameTick(now);
        if (_expanded && _tab == "home" && now.Second == 0) UpdateGreeting();
        Reevaluate();
    }

    private void UpdateGreeting()
    {
        var now = DateTime.Now;
        var h = now.Hour;
        var g = h switch
        {
            >= 5 and < 12 => Loc.T("Доброе утро"),
            >= 12 and < 17 => Loc.T("Добрый день"),
            >= 17 and < 23 => Loc.T("Добрый вечер"),
            _ => Loc.T("Доброй ночи"),
        };
        _ = g;
    }

    // ───────────────────────── Weather ─

    private Geometry Geo(string key) => (Geometry)FindResource(key);

    private void UpdateWeather()
    {
        var s = SettingsStore.Current;
        var d = App.Weather.Current;
        if (!s.WeatherEnabled)
        {
            IdleWeatherIcon.Visibility = IdleTemp.Visibility = IdleWeatherSkel.Visibility = Visibility.Collapsed;
            WeatherPanel.Visibility = WeatherSkel.Visibility = Visibility.Collapsed;
            WeatherOff.Visibility = Visibility.Visible;
            return;
        }
        WeatherOff.Visibility = Visibility.Collapsed;
        var has = d != null;
        IdleWeatherSkel.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        IdleWeatherIcon.Visibility = IdleTemp.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        WeatherPanel.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        WeatherSkel.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        if (d == null) return;

        var icon = Geo(WeatherService.IconKey(d.Code, d.IsDay));
        IdleWeatherIcon.Data = icon;
        IdleTemp.Text = WeatherService.FormatTemp(d.Temp);
        WCity.Text = d.City;
        WIcon.Data = icon;
        WTemp.Text = WeatherService.FormatTemp(d.Temp);
        WDesc.Text = WeatherService.Describe(d.Code);
        WMore.Text = Loc.F("Ощущается {0} · {1} м/с", WeatherService.FormatTemp(d.Feels), Math.Round(d.Wind));

        WHours.Children.Clear();
        foreach (var hr in d.Hours.Take(3))
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var time = new TextBlock { Text = hr.Time.ToString("HH:mm", Ru), HorizontalAlignment = HorizontalAlignment.Center };
            time.SetResourceReference(StyleProperty, "Caption");
            var isDay = hr.Time.Hour is >= 7 and < 20;
            var g = new Glyph { Data = Geo(WeatherService.IconKey(hr.Code, isDay)), Margin = new Thickness(0, 6, 0, 6) };
            var temp = new TextBlock { Text = WeatherService.FormatTemp(hr.Temp), HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(time);
            sp.Children.Add(g);
            sp.Children.Add(temp);
            WHours.Children.Add(sp);
        }
    }

    // ───────────────────────── Music ─

    private void UpdateMedia()
    {
        var m = App.Media;
        MiniCoverBrush.ImageSource = m.Cover;
        MiniCover.Visibility = m.Cover != null ? Visibility.Visible : Visibility.Collapsed;

        var text = m.Artist.Length > 0 ? $"{m.Title} · {m.Artist}" : m.Title;
        if (text != _marqueeText)
        {
            _marqueeText = text;
            MarqueeA.Text = MarqueeB.Text = text;
            if (_currentView == MusicView && _musicTitle) StartMarquee();
        }
        // The title slides in for 3 s only when the track changes or starts playing
        var started = m.IsPlaying && !_wasPlaying;
        _wasPlaying = m.IsPlaying;
        if (m.HasTrack && (m.TrackKey != _lastTrackKey || started))
        {
            _lastTrackKey = m.TrackKey;
            _titleUntil = DateTime.Now.AddSeconds(3);
            SetMusicTitle(true);
        }

        UpdateShuffleRepeat();
        var play = Geo(m.IsPlaying ? "I.Pause" : "I.Play");
        HomePlayIcon.Data = play;
        MusPlayIcon.Data = play;
        // In the game capsule the icon shows the state: playing or paused
        GamePlay.Data = Geo(m.IsPlaying ? "I.Play" : "I.Pause");
        GameCoverBrush.ImageSource = m.Cover;
        GameCoverBox.Visibility = m.HasTrack ? Visibility.Visible : Visibility.Collapsed;
        GamePlay.Visibility = m.HasTrack ? Visibility.Visible : Visibility.Collapsed;
        if (_mode == Mode.Game) SetTargets();

        HomeNow.Visibility = m.HasTrack ? Visibility.Visible : Visibility.Collapsed;
        HomeNothing.Visibility = m.HasTrack ? Visibility.Collapsed : Visibility.Visible;
        HomeCover.Source = m.Cover;
        HomeTitle.Text = m.Title;
        HomeArtist.Text = m.Artist;

        MusicPanel.Visibility = m.HasTrack ? Visibility.Visible : Visibility.Collapsed;
        MusNothing.Visibility = m.HasTrack ? Visibility.Collapsed : Visibility.Visible;
        MusCover.Source = m.Cover;
        MusTitle.Text = m.Title;
        MusArtist.Text = m.Artist;
        MusAlbum.Text = m.Album == m.Title ? "" : m.Album;

        if (_currentView == MusicView && m.IsPlaying && !_hiddenForFullscreen) _eq.Start();
        Reevaluate();
        if (_expanded && _tab == "music") _ = LoadLyricsAsync();
        UpdateLyricsHint();
    }

    private void EqTick()
    {
        var playing = App.Media.IsPlaying;
        var peak = playing ? App.Audio.Peak() : 0;
        var t = Environment.TickCount64 / 1000.0;
        var settled = true;
        for (var i = 0; i < 4; i++)
        {
            var target = peak <= 0.002
                ? 0
                : Math.Clamp(peak * 1.7 * (0.55 + 0.45 * Math.Sin(t * (5 + i * 1.7) + i * 1.3)) + _rnd.NextDouble() * 0.12 * peak, 0, 1);
            _eqLevels[i] += (target - _eqLevels[i]) * 0.5;
            if (_eqLevels[i] > 0.01) settled = false;
            ((Rectangle)Eq.Children[i]).Height = 3 + 13 * _eqLevels[i];
        }
        if (!playing && settled) _eq.Stop();
    }

    private void StartMarquee()
    {
        StopMarquee();
        MarqueeA.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var tw = MarqueeA.DesiredSize.Width;
        if (tw <= MarqueeWidth || ThemeManager.ReduceMotion)
        {
            MarqueeB.Visibility = Visibility.Collapsed;
            return;
        }
        MarqueeB.Visibility = Visibility.Visible;
        var dist = tw + 32;
        var run = TimeSpan.FromSeconds(dist / 30.0);
        var pause = TimeSpan.FromSeconds(2.5);
        var a = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(pause)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(-dist, KeyTime.FromTimeSpan(pause + run)));
        Timeline.SetDesiredFrameRate(a, 60);
        MarqueeShift.BeginAnimation(TranslateTransform.XProperty, a);
    }

    private void StopMarquee()
    {
        MarqueeShift.BeginAnimation(TranslateTransform.XProperty, null);
        MarqueeShift.X = 0;
    }

    private async void PlayPause_Click(object sender, RoutedEventArgs e) => await App.Media.PlayPauseAsync();
    private async void Repeat_Click(object sender, RoutedEventArgs e) => await App.Media.CycleRepeatAsync();
    private async void Repeat_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        await App.Media.CycleRepeatAsync(backward: true);
    }

    /// <summary>Repeat buttons: accent when active, hidden if the player does not support repeat.
    /// (Shuffle was removed: Spotify accepts the request through Windows but ignores it.)</summary>
    private void UpdateShuffleRepeat()
    {
        var m = App.Media;
        var mode = m.Repeat;
        foreach (var (btn, icon) in new[] { (HomeRepeat, HomeRepeatIcon), (MusRepeat, MusRepeatIcon) })
        {
            btn.Visibility = m.CanRepeat ? Visibility.Visible : Visibility.Hidden;
            icon.Data = Geo(mode == Windows.Media.MediaPlaybackAutoRepeatMode.Track ? "I.RepeatOne" : "I.Repeat");
            icon.SetResourceReference(Glyph.StrokeProperty, mode == Windows.Media.MediaPlaybackAutoRepeatMode.None ? "MutedBrush" : "AccentBrush");
            btn.ToolTip = mode switch
            {
                Windows.Media.MediaPlaybackAutoRepeatMode.List => Loc.T("Повтор: плейлист"),
                Windows.Media.MediaPlaybackAutoRepeatMode.Track => Loc.T("Повтор: песня"),
                _ => Loc.T("Повтор: выкл"),
            };
        }
    }
    private async void Next_Click(object sender, RoutedEventArgs e) => await App.Media.NextAsync();
    private async void Prev_Click(object sender, RoutedEventArgs e) => await App.Media.PrevAsync();

    private void OpenPlayer_Click(object sender, RoutedEventArgs e)
    {
        Collapse();
        App.Media.OpenPlayer();
    }

    private void Seek_Down(object sender, MouseButtonEventArgs e) => _seeking = true;

    private async void Seek_Up(object sender, MouseButtonEventArgs e)
    {
        var to = TimeSpan.FromSeconds(MusSeek.Value);
        await App.Media.SeekAsync(to);
        _seeking = false;
    }

    private void ProgressTick()
    {
        if (!_expanded) return;
        var m = App.Media;
        if (_tab == "music" && m.HasTrack)
        {
            var dur = Math.Max(1, m.Duration.TotalSeconds);
            if (!_seeking && !MusSeek.IsMouseCaptured)
            {
                MusSeek.Maximum = dur;
                MusSeek.Value = Math.Min(m.Position.TotalSeconds, dur);
            }
            MusPos.Text = Fmt(_seeking || MusSeek.IsMouseCaptured ? TimeSpan.FromSeconds(MusSeek.Value) : m.Position);
            MusDur.Text = m.Duration > TimeSpan.Zero ? Fmt(m.Duration) : "";
            UpdateLyricHighlight();
        }
        SyncVolume(force: false);
    }

    private static string Fmt(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    // ───────────────────────── Volume ─

    private void SyncVolume(bool force)
    {
        if (!force && (HomeVol.IsMouseCaptured || MusVol.IsMouseCaptured)) return;
        var v = Math.Round(App.Audio.Volume * 100);
        _updatingVolume = true;
        if (force || Math.Abs(HomeVol.Value - v) > 0.5) HomeVol.Value = v;
        if (force || Math.Abs(MusVol.Value - v) > 0.5) MusVol.Value = v;
        if (force || Math.Abs(OutVol.Value - v) > 0.5) OutVol.Value = v;
        _updatingVolume = false;
        HomeVolText.Text = MusVolText.Text = OutVolText.Text = $"{v:0}%";
        if (force)
        {
            var name = App.Audio.DeviceName.Trim('\u200b', ' ', '\u00a0');
            if (name.StartsWith('(') && name.EndsWith(')')) name = name[1..^1];
            HomeOutputText.Text = MusOutputText.Text = name;
            HomeVol.ToolTip = MusVol.ToolTip = name;
        }
    }

    // ───────────────────────── Output device picker ─────────────────────────

    private bool _outputOpen;

    private void Output_Click(object sender, RoutedEventArgs e) => OpenOutputPanel();

    private void OutputDone_Click(object sender, RoutedEventArgs e) => CloseOutputPanel();

    /// <summary>Full-size picker over the tab content: big rows, icon by device type, the current one marked.</summary>
    private void OpenOutputPanel()
    {
        _outputOpen = true;
        foreach (var tab in new FrameworkElement[] { HomeTab, MusicTab, LightTab, SystemTab, SettingsTab }) tab.Visibility = Visibility.Collapsed;
        OutputPanel.Visibility = Visibility.Visible;
        BuildOutputList();
        SyncVolume(force: true);
    }

    private void CloseOutputPanel()
    {
        if (!_outputOpen) return;
        _outputOpen = false;
        OutputPanel.Visibility = Visibility.Collapsed;
        ShowTab(_tab);
    }

    private void BuildOutputList()
    {
        OutputList.Children.Clear();
        foreach (var d in App.Audio.Outputs())
        {
            // "Speakers (Realtek(R) Audio)" → name "Speakers", driver "Realtek(R) Audio"
            var name = d.Name;
            var driver = "";
            var p = d.Name.IndexOf(" (", StringComparison.Ordinal);
            if (p > 0 && d.Name.EndsWith(')')) { name = d.Name[..p]; driver = d.Name[(p + 2)..^1]; }
            else if (d.Name.StartsWith('(') && d.Name.EndsWith(')')) name = d.Name[1..^1];
            name = name.Trim(' ', '\u200b', '\u00a0');
            if (name.Length == 0) { name = driver.Length > 0 ? driver : Loc.T("Динамики"); driver = ""; }

            var lower = d.Name.ToLowerInvariant();
            var icon = lower.Contains("head") || lower.Contains("науш") || lower.Contains("buds") || lower.Contains("airpods") ? "I.Headphones"
                : lower.Contains("hdmi") || lower.Contains("display") || lower.Contains("monitor") || lower.Contains("high definition audio") || lower.Contains("nvidia") || lower.Contains("amd") ? "I.Monitor"
                : "I.Volume";

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var glyph = new Glyph { Data = Geo(icon), Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Center };
            if (d.IsDefault) glyph.SetResourceReference(Glyph.StrokeProperty, "AccentBrush");
            var texts = new StackPanel { Margin = new Thickness(14, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = name, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis };
            if (d.IsDefault) title.FontWeight = FontWeights.SemiBold;
            texts.Children.Add(title);
            if (driver.Length > 0)
            {
                var sub = new TextBlock { Text = driver, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
                sub.SetResourceReference(StyleProperty, "Caption");
                texts.Children.Add(sub);
            }
            var state = new TextBlock { Text = d.IsDefault ? Loc.T("Сейчас") : "", VerticalAlignment = VerticalAlignment.Center };
            state.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            Grid.SetColumn(texts, 1);
            Grid.SetColumn(state, 2);
            g.Children.Add(glyph);
            g.Children.Add(texts);
            g.Children.Add(state);

            var b = new Button
            {
                Content = g,
                Height = 64,
                Padding = new Thickness(14, 0, 14, 0),
                Margin = new Thickness(0, 0, 8, 8),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            b.SetResourceReference(StyleProperty, d.IsDefault ? "SurfaceButton" : "FlatButton");
            if (d.IsDefault) b.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
            var id = d.Id;
            b.Click += (_, _) =>
            {
                App.Audio.SetDefaultOutput(id);
                BuildOutputList();
                SyncVolume(force: true);
            };
            OutputList.Children.Add(b);
        }
        if (OutputList.Children.Count == 0)
        {
            var none = new TextBlock { Text = Loc.T("Устройства вывода не найдены.") };
            none.SetResourceReference(StyleProperty, "Muted");
            OutputList.Children.Add(none);
        }
    }

    private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingVolume || !IsLoaded) return;
        var v = ((Slider)sender).Value;
        App.Audio.Volume = (float)(v / 100);
        _updatingVolume = true;
        HomeVol.Value = v;
        MusVol.Value = v;
        OutVol.Value = v;
        _updatingVolume = false;
        HomeVolText.Text = MusVolText.Text = OutVolText.Text = $"{v:0}%";
    }

    // ───────────────────────── Lyrics ─

    /// <summary>No lyrics: the player takes the whole tab.</summary>
    private void SetLyricsColumn(bool show)
    {
        LyricsCol.Width = show ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        LyricsDividerCol.Width = new GridLength(show ? 1 : 0);
        PlayerCol.Width = show ? new GridLength(300) : new GridLength(1, GridUnitType.Star);
        MusicPanel.Margin = show ? new Thickness(0, 0, 16, 0) : new Thickness(0);
    }

    private void ShowLyricsMessage(string text)
    {
        SetLyricsColumn(false);
        LyricsSkel.Visibility = Visibility.Collapsed;
        LyricsScroll.Visibility = Visibility.Collapsed;
        LyricsMsg.Text = text;
        LyricsMsg.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task LoadLyricsAsync()
    {
        var m = App.Media;
        if (!SettingsStore.Current.LyricsEnabled)
        {
            _lyricsKey = null;
            ShowLyricsMessage(Loc.T("Тексты песен выключены в настройках."));
            return;
        }
        if (!m.HasTrack)
        {
            _lyricsKey = null;
            ShowLyricsMessage("");
            return;
        }
        var key = m.TrackKey;
        if (key == _lyricsKey) return;
        _lyricsKey = key;
        _lyrics = null;
        _lyricIndex = -1;
        _lyricBlocks.Clear();
        LyricsPanel.Children.Clear();
        LyricsMsg.Visibility = Visibility.Collapsed;
        LyricsScroll.Visibility = Visibility.Collapsed;
        LyricsSkel.Visibility = Visibility.Visible;
        SetLyricsColumn(true);

        // Right after a track change the duration may not be known yet
        if (m.Duration <= TimeSpan.Zero) await Task.Delay(600);
        if (key != _lyricsKey) return;

        var l = await App.Lyrics.GetAsync(m.Artist, m.Title, m.Album, m.Duration);
        if (key != _lyricsKey) return;
        if (l == null || l.Lines.Count == 0)
        {
            ShowLyricsMessage(Loc.T("Текст не найден."));
            return;
        }

        _lyrics = l;
        foreach (var line in l.Lines)
        {
            var tb = new TextBlock
            {
                Text = line.Text,
                TextWrapping = TextWrapping.Wrap,
                FontSize = l.Synced ? 15 : 13,
                Margin = new Thickness(0, 0, 0, l.Synced ? 10 : 2),
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, l.Synced ? "MutedBrush" : "TextBrush");
            _lyricBlocks.Add(tb);
            if (l.Synced && line.Time is { } at)
            {
                tb.Margin = new Thickness(0);
                var b = new Button
                {
                    Content = tb,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(6, 4, 6, 4),
                    Margin = new Thickness(-6, 0, 0, 4),
                };
                b.SetResourceReference(StyleProperty, "FlatButton");
                b.Click += async (_, _) => await SeekToLyric(at);
                LyricsPanel.Children.Add(b);
            }
            else LyricsPanel.Children.Add(tb);
        }
        LyricsPanel.Margin = l.Synced ? new Thickness(0, 100, 0, 130) : new Thickness(0);
        UpdateLyricsHint();
        LyricsSkel.Visibility = Visibility.Collapsed;
        LyricsScroll.Visibility = Visibility.Visible;
        LyricsScroll.ScrollToTop();
        UpdateLyricHighlight();
        UpdateLyricsHint();
    }

    private void UpdateLyricHighlight()
    {
        var l = _lyrics;
        if (l == null || !l.Synced) return;
        var pos = App.Media.Position + TimeSpan.FromMilliseconds(300);
        var idx = -1;
        for (var i = 0; i < l.Lines.Count; i++)
        {
            if (l.Lines[i].Time <= pos) idx = i;
            else break;
        }
        if (idx == _lyricIndex) return;
        if (_lyricIndex >= 0 && _lyricIndex < _lyricBlocks.Count)
        {
            var prev = _lyricBlocks[_lyricIndex];
            prev.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            prev.FontWeight = FontWeights.Normal;
        }
        _lyricIndex = idx;
        if (idx < 0 || idx >= _lyricBlocks.Count) return;
        var tb = _lyricBlocks[idx];
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        tb.FontWeight = FontWeights.SemiBold;
        LyricsPanel.UpdateLayout();
        var y = tb.TranslatePoint(new Point(0, 0), LyricsPanel).Y + LyricsPanel.Margin.Top;
        var target = y - LyricsScroll.ViewportHeight / 2 + tb.ActualHeight / 2;
        ScrollAnim.To(LyricsScroll, target, ThemeManager.ReduceMotion ? 0 : 250);
    }

    private async Task SeekToLyric(TimeSpan at)
    {
        if (!App.Media.CanSeek) return;
        await App.Media.SeekAsync(at);
        UpdateLyricHighlight();
    }

    private void UpdateLyricsHint()
    {
        var synced = _lyrics?.Synced == true && LyricsScroll.Visibility == Visibility.Visible && !App.Media.CanSeek;
        LyricsHeader.Visibility = synced ? Visibility.Visible : Visibility.Collapsed;
        if (!synced) return;
        if (App.Media.CanSeek)
        {
            LyricsSeekIcon.Data = Geo("I.Seek");
            LyricsHint.Text = Loc.T("Нажмите строку, чтобы перейти к ней");
        }
        else
        {
            LyricsSeekIcon.Data = Geo("I.NoSeek");
            LyricsHint.Text = Loc.T("Этот плеер не даёт перематывать");
        }
    }

    // ───────────────────────── Frosted glass ─

    private readonly Frost _frost = new();
    private readonly DispatcherTimer _frostTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _frostOk;
    private BitmapSource? _snapWall;

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>Glass tint of the collapsed island.</summary>
    private const double GlassTint = 0.30;
    /// <summary>The expanded island is 10% darker.</summary>
    private const double GlassTintExpanded = 0.40;

    // Glass and tint are the same everywhere: on the desktop and in games
    private bool FrostWanted => _frostOk && !_hiddenForFullscreen;

    /// <summary>Place the blurred capture under the capsule (cheap, runs every animation frame).</summary>
    private void UpdateBackdrop()
    {
        var show = FrostWanted || _snapshot;
        FrostHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        FrostImage.Width = _winW;
        FrostImage.Height = _winH;
        Canvas.SetLeft(FrostImage, -(_winW - _w.Value) / 2);
        Canvas.SetTop(FrostImage, -TopGap);
    }

    /// <summary>Capture the screen under the window and blur it. Redraws only if the image changed.</summary>
    private void CaptureFrost()
    {
        if (_snapshot)
        {
            if (_snapWall == null) return;
            var k = _snapWall.PixelWidth / 1920.0;
            var rw = (int)(_winW * k);
            var rh = Math.Min(_snapWall.PixelHeight, (int)(_winH * k));
            if (_frost.CaptureImage(_snapWall, new Int32Rect((_snapWall.PixelWidth - rw) / 2, 0, rw, rh)))
                FrostImage.Source = _frost.Bitmap;
            return;
        }
        if (!FrostWanted || !IsVisible) return;
        if (_frost.CaptureScreen(_winX, _winY, (int)Math.Round(_winW * _scale), (int)Math.Round(_winH * _scale)))
            FrostImage.Source = _frost.Bitmap;
    }

    /// <summary>Tint over the blur: collapsed and expanded islands each have their own opacity.</summary>
    private void ApplyCapsuleBackground()
    {
        double a;
        if (false) a = 0.96;
        else if (!_frostOk && !_snapshot) a = 0.96; // no blur: a transparent background would be unreadable
        else a = _expanded ? GlassTintExpanded : GlassTint;
        Tint.Background = Frozen(Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0.1, 1) * 255), 0x11, 0x12, 0x14));
    }
    // ───────────────────────── Style ─

    private void BuildAccentRow()
    {
        AccentRow.Children.Clear();
        foreach (var (name, hex) in ThemeManager.Accents)
        {
            var color = ThemeManager.ParseColor(hex)!.Value;
            var sw = new Border { Width = 56, Height = 28, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(color) };
            var label = new TextBlock { Text = Loc.T(name), Margin = new Thickness(0, 6, 0, 0), FontSize = 11.5 };
            var state = new TextBlock { FontSize = 11.5, Tag = hex };
            state.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            var sp = new StackPanel();
            sp.Children.Add(sw);
            sp.Children.Add(label);
            sp.Children.Add(state);
            var b = new Button { Content = sp, Padding = new Thickness(6), Margin = new Thickness(0, 0, 6, 0), HorizontalContentAlignment = HorizontalAlignment.Left };
            b.SetResourceReference(StyleProperty, "FlatButton");
            b.Click += (_, _) => SettingsStore.Update(s => s.Accent = hex);
            AccentRow.Children.Add(b);
        }
    }

    private void UpdateStyleTab()
    {
        var s = SettingsStore.Current;
        foreach (Button b in AccentRow.Children)
        {
            var state = (TextBlock)((StackPanel)b.Content).Children[2];
            state.Text = string.Equals((string)state.Tag, s.Accent, StringComparison.OrdinalIgnoreCase) ? Loc.T("Выбран") : "";
        }
        if (!AccentHex.IsKeyboardFocused) AccentHex.Text = s.Accent;
    }

    private void AccentHex_Apply(object sender, RoutedEventArgs e)
    {
        var c = ThemeManager.ParseColor(AccentHex.Text);
        if (c == null)
        {
            AccentHex.Text = SettingsStore.Current.Accent;
            return;
        }
        var hex = $"#{c.Value.R:X2}{c.Value.G:X2}{c.Value.B:X2}";
        SettingsStore.Update(s => s.Accent = hex);
    }

    private void AccentHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!AccentHex.IsKeyboardFocused) return;
        var c = ThemeManager.ParseColor(AccentHex.Text);
        if (c == null) return;
        var hex = $"#{c.Value.R:X2}{c.Value.G:X2}{c.Value.B:X2}";
        if (!string.Equals(hex, SettingsStore.Current.Accent, StringComparison.OrdinalIgnoreCase))
            SettingsStore.Update(s => s.Accent = hex);
    }

    private void AccentHex_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AccentHex_Apply(sender, e);
    }

    private void SetMusicTitle(bool on)
    {
        if (on == _musicTitle) return;
        _musicTitle = on;
        var d = TimeSpan.FromMilliseconds(Instant ? 0 : 180);
        MarqueeHost.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, d));
        MusicTime.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 0 : 1, d));
        if (on && _currentView == MusicView) StartMarquee();
        else if (!on) StopMarquee();
        if (_mode == Mode.Music) SetTargets();
    }
    // ───────────────────────── Game mode ─

    private void SetGame(bool on)
    {
        if (on == _game) return;
        _game = on;
        _gameHover = false;
        _statsUntil = DateTime.MinValue;
        _dx.Aim(0); _dy.Aim(0); _sx.Aim(1); _sy.Aim(1);
        ApplyCapsuleBackground();
        UpdateBackdrop();
        if (on)
        {
            App.Stats.Reset();
            ScheduleStats(DateTime.Now, first: true);
        }
        Reevaluate();
        UpdateCapsuleOpacity();
    }

    private void ScheduleStats(DateTime now, bool first)
    {
        var every = GameStatsEveryMin;
        _statsPrimed = false;
        _nextStats = every <= 0
            ? DateTime.MaxValue
            : now.AddMinutes(every); // strictly every 10 minutes, plus on hover
    }

    private void GameTick(DateTime now)
    {
        if (!_statsPrimed && now >= _nextStats.AddSeconds(-1.5))
        {
            App.Stats.Sample(); // prime the counters so the first numbers are accurate
            _statsPrimed = true;
        }
        if (now >= _nextStats)
        {
            _statsUntil = now.AddSeconds(8);
            ScheduleStats(now, first: false);
        }
        if (_gameHover || now < _statsUntil) UpdateStats();
    }

    private void UpdateStats()
    {
        var s = App.Stats.Sample();
        GameStatsSkel.Visibility = s.Valid ? Visibility.Collapsed : Visibility.Visible;
        GameStatsText.Visibility = s.Valid ? Visibility.Visible : Visibility.Hidden;
        if (s.Valid)
        {
            var g = App.Gpu.Read();
            var gpu = g.Valid && g.Load is { } gl ? gl : s.Gpu;
            var temp = g.Valid && g.Temp is { } gt ? $" {gt:0}°" : "";
            GameStatsText.Text = Loc.F("ЦП {0}%  ·  ГП {1}%{2}  ·  ОЗУ {3}/{4} ГБ", s.Cpu.ToString("0"), gpu.ToString("0"), temp, s.RamUsedGb.ToString("0.0", Ru), s.RamTotalGb.ToString("0"));
        }
    }

    private void UpdateGameView()
    {
        var stats = _mode == Mode.GameStats;
        GameStatsPanel.Visibility = stats ? Visibility.Visible : Visibility.Collapsed;
        GameIdlePanel.Visibility = stats ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Capsule opacity in games (hover, load stats and expanding make it fully visible).</summary>
    private void UpdateCapsuleOpacity()
    {
        var target = _mode == Mode.Game && !_gameHover ? GameOpacity : 1.0;
        var a = new DoubleAnimation(target, TimeSpan.FromMilliseconds(Instant ? 0 : 200));
        Capsule.BeginAnimation(OpacityProperty, a);
    }

    // ───────────────────────── Settings ─

    private void OnSettingsChanged()
    {
        UpdateWeather();
        UpdateCapsuleOpacity();
        ApplyCapsuleBackground();
        if (_expanded && _tab == "settings") FillSettings();
        if (_expanded && _tab == "settings") UpdateStyleTab();
    }

    private void FillSettings()
    {
        var s = SettingsStore.Current;
        _updatingSettings = true;
        SetAutostart.IsChecked = s.Autostart;
        SetWeather.IsChecked = s.WeatherEnabled;
        SetLyrics.IsChecked = s.LyricsEnabled;
        SetDesktopBin.IsChecked = !s.HideDesktopBin;
        SetBattery.IsChecked = s.BatteryTray;
        LangRu.IsChecked = s.Language != "en";
        LangEn.IsChecked = s.Language == "en";
        if (AdminSetup.Done) { AdminButton.Content = Loc.T("Повторить настройку"); AdminText.Text = Loc.T("Сделано: глубокое затемнение, FPS и OpenRGB с полными правами включены."); }
        if (!CityBox.IsKeyboardFocused) CityBox.Text = s.City;
        _updatingSettings = false;
    }

    private void SetAutostart_Click(object sender, RoutedEventArgs e)
    {
        var on = SetAutostart.IsChecked == true;
        SettingsStore.Update(s => s.Autostart = on);
        var exe = AppPaths.IsRunningInstalled || !File.Exists(AppPaths.InstalledExe) ? AppPaths.CurrentExe : AppPaths.InstalledExe;
        Task.Run(() => { if (on) Autostart.Enable(exe); else Autostart.Disable(); });
    }



    private async void SetWeather_Click(object sender, RoutedEventArgs e)
    {
        var on = SetWeather.IsChecked == true;
        SettingsStore.Update(s => s.WeatherEnabled = on);
        if (on) await App.Weather.RefreshAsync();
    }

    private void SetLyrics_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Update(s => s.LyricsEnabled = SetLyrics.IsChecked == true);
        _lyricsKey = null;
    }

    private void CityBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) CitySave_Click(sender, e);
    }

    private async void CitySave_Click(object sender, RoutedEventArgs e)
    {
        var name = CityBox.Text.Trim();
        if (name.Length == 0) return;
        CityStatus.Text = Loc.T("Ищу город…");
        try
        {
            var r = await WeatherService.GeocodeAsync(name);
            if (r == null)
            {
                CityStatus.Text = Loc.T("Город не найден.");
                return;
            }
            SettingsStore.Update(s =>
            {
                s.City = r.Value.Name;
                s.Latitude = r.Value.Lat;
                s.Longitude = r.Value.Lon;
            });
            CityBox.Text = r.Value.Name;
            CityStatus.Text = Loc.T("Сохранено: ") + r.Value.Name;
            App.Weather.Clear();
            await App.Weather.RefreshAsync();
        }
        catch
        {
            CityStatus.Text = Loc.T("Нет связи с сервером погоды.");
        }
    }



    private void DisarmWipe()
    {
        _wipeDisarm.Stop();
        _wipeArmed = false;
        WipeButton.Content = Loc.T("Удалить все данные");
    }

    private void Wipe_Click(object sender, RoutedEventArgs e)
    {
        if (!_wipeArmed)
        {
            _wipeArmed = true;
            WipeButton.Content = Loc.T("Нажмите ещё раз для удаления");
            WipeStatus.Text = Loc.T("Удалятся настройки, кэш погоды и текстов, журнал и автозапуск.");
            _wipeDisarm.Start();
            return;
        }
        DisarmWipe();
        try
        {
            Autostart.Disable();
            TryDelete(() => File.Delete(AppPaths.SettingsFile));
            TryDelete(() => Directory.Delete(AppPaths.CacheDir, true));
            TryDelete(() => Directory.Delete(AppPaths.LogDir, true));
            _lyricsKey = null;
            SettingsStore.ResetInMemory(new AppSettings { Autostart = false });
            App.Weather.Clear();
            WipeStatus.Text = Loc.T("Данные удалены, настройки сброшены.");
            FillSettings();
        }
        catch (Exception ex)
        {
            WipeStatus.Text = Loc.T("Не всё удалилось: ") + ex.Message;
        }
    }

    private static void TryDelete(Action a)
    {
        try { a(); } catch (DirectoryNotFoundException) { } catch (FileNotFoundException) { }
    }
}
