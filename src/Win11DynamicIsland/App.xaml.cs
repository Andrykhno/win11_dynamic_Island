using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Win11DynamicIsland.Core;
using Win11DynamicIsland.Island;
using Win11DynamicIsland.Services;
using Win11DynamicIsland.Ui;

namespace Win11DynamicIsland;

public partial class App : Application
{
    private const string MutexName = @"Local\Win11DynamicIsland.SingleInstance";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent, _exitEvent;
    private RegisteredWaitHandle? _showWait, _exitWait;
    private MessageWindow? _messages;
    private TrayController? _tray;
    private BatteryLabel? _batteryLabel;
    private bool _exiting;

    public static MediaService Media { get; private set; } = null!;
    public static WeatherService Weather { get; private set; } = null!;
    public static LyricsService Lyrics { get; private set; } = null!;
    public static AudioService Audio { get; private set; } = null!;
    public static SystemStats Stats { get; private set; } = null!;
    public static SystemControls Controls { get; private set; } = null!;
    public static MonitorService Monitors { get; private set; } = null!;
    public static RgbService Rgb { get; private set; } = null!;
    private static bool SnapshotEnglish, SnapshotDemo;
    public static GpuSensors Gpu { get; private set; } = new();
    public static GammaService Gamma { get; } = new();
    public static BatteryService Battery { get; } = new();
    private readonly System.Windows.Threading.DispatcherTimer _gammaTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    public static IslandWindow? Island { get; private set; }
    public new static App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args.Select(a => a.ToLowerInvariant()).ToArray();

        // Service modes: install, uninstall, emergency restore
        if (args.Contains("--install")) { Shutdown(Installer.Install()); return; }
        if (args.Contains("--uninstall")) { Shutdown(Installer.Uninstall()); return; }
        if (args.Contains("--restore")) { ShellGuard.RestoreShell(); Shutdown(0); return; }
        if (args.Contains("--exit")) { Installer.StopRunningInstance(); Shutdown(0); return; }
        var adm = Array.IndexOf(args, "--admin-setup");
        if (adm >= 0) { AppPaths.Ensure(); Shutdown(AdminSetup.Run(e.Args.Length > adm + 1 ? e.Args[adm + 1] : Environment.UserName)); return; }
        var rgbArg = Array.IndexOf(args, "--rgb");
        if (rgbArg >= 0 && e.Args.Length > rgbArg + 1)
        {
            AppPaths.Ensure();
            var hex = e.Args[rgbArg + 1];
            Task.Run(async () =>
            {
                using var r = new RgbService();
                if (await r.ConnectAsync())
                {
                    var c = Win11DynamicIsland.Ui.ThemeManager.ParseColor(hex) ?? System.Windows.Media.Colors.White;
                    Log.Info("RGB test: " + string.Join("; ", r.Devices.Select(d => $"{d.Index}:{d.Name} LED={d.LedCount}")));
                    await r.SetColorAsync(r.Devices.Select(d => d.Index), c.R, c.G, c.B);
                }
                else Log.Info("RGB test: cannot reach OpenRGB");
            }).Wait();
            Shutdown(0);
            return;
        }        if (args.Contains("--probe-media"))
        {
            AppPaths.Ensure();
            Task.Run(async () =>
            {
                var mgr = await global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                var s = mgr.GetCurrentSession();
                if (s == null) { Log.Info("Media probe: no session"); return; }
                var i = s.GetPlaybackInfo();
                Log.Info($"Media probe: app={s.SourceAppUserModelId} shuffleEnabled={i.Controls.IsShuffleEnabled} shuffle={i.IsShuffleActive} repeatEnabled={i.Controls.IsRepeatEnabled} repeat={i.AutoRepeatMode}");
                var rBefore = i.AutoRepeatMode ?? global::Windows.Media.MediaPlaybackAutoRepeatMode.None;
                var rTarget = rBefore == global::Windows.Media.MediaPlaybackAutoRepeatMode.None ? global::Windows.Media.MediaPlaybackAutoRepeatMode.List : global::Windows.Media.MediaPlaybackAutoRepeatMode.None;
                var rOk = await s.TryChangeAutoRepeatModeAsync(rTarget);
                await Task.Delay(1200);
                Log.Info($"Media probe: repeat request accepted={rOk}, changed={s.GetPlaybackInfo().AutoRepeatMode != rBefore}");
                await s.TryChangeAutoRepeatModeAsync(rBefore);
                await Task.Delay(800);                var before = i.IsShuffleActive == true;
                var ok = await s.TryChangeShuffleActiveAsync(!before);
                await Task.Delay(1200);
                var after = s.GetPlaybackInfo().IsShuffleActive == true;
                Log.Info($"Media probe: shuffle request accepted={ok}, changed={after != before}");
                await s.TryChangeShuffleActiveAsync(before);
                await Task.Delay(800);
                Log.Info($"Media probe: restored={s.GetPlaybackInfo().IsShuffleActive == before}");
            }).Wait();
            Shutdown(0);
            return;
        }        if (args.Contains("--probe-gpu")) { AppPaths.Ensure(); using var g = new GpuSensors(); Log.Info("GPU probe:" + Environment.NewLine + g.Dump()); Shutdown(0); return; }
        var snap = Array.IndexOf(args, "--snapshot");
        if (snap >= 0)
        {
            var bg = Array.IndexOf(args, "--bg");
            if (bg >= 0 && e.Args.Length > bg + 1) IslandWindow.SnapshotBackground = e.Args[bg + 1];
            SnapshotEnglish = args.Contains("--en");
            SnapshotDemo = args.Contains("--demo");
            _ = RunSnapshotAsync(e.Args.Length > snap + 1 ? e.Args[snap + 1] : "snapshots");
            return;
        }

        // Single instance: launching again opens settings in the running copy
        _mutex = new Mutex(true, MutexName, out var isFirst);
        if (!isFirst)
        {
            // The autostart task fires every 5 minutes as a watchdog: if we are already running, do nothing
            if (!args.Contains("--autostart") && EventWaitHandle.TryOpenExisting(Installer.ShowEventName, out var ev)) { ev.Set(); ev.Dispose(); }
            _mutex.Dispose();
            _mutex = null;
            Shutdown(0);
            return;
        }

        AppPaths.Ensure();
        Log.Info($"Start {typeof(App).Assembly.GetName().Version} from {AppPaths.CurrentExe}");
        HookCrashHandlers();

        // Crash guard: if the previous run crashed, restore the Windows shell right away
        var crashed = ShellGuard.PreviousRunCrashed();
        if (crashed)
        {
            Log.Warn("Previous run crashed, restoring the Windows shell");
            ShellGuard.RestoreShell();
            GammaService.ResetAll();
        }
        ShellGuard.MarkRunning();

        SettingsStore.Load();
        ThemeManager.Apply(SettingsStore.Current);
        Loc.ApplyResources();
        SettingsStore.Changed += () => ThemeManager.Apply(SettingsStore.Current);

        Media = new MediaService();
        Weather = new WeatherService();
        Lyrics = new LyricsService();
        Audio = new AudioService();
        Stats = new SystemStats();
        Controls = new SystemControls();
        Monitors = new MonitorService();
        Rgb = new RgbService();
        Controls.Changed += () => Dispatcher.InvokeAsync(() => Island?.OnControlsChanged());

        _messages = new MessageWindow();
        _messages.RegisterHotkey(Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_SHIFT, 0x52 /* R */, EmergencyRestore);
        _messages.RegisterHotkey(Native.MOD_CONTROL | Native.MOD_ALT, 0x48 /* H */, ToggleIslandHidden);

        _tray = new TrayController();
        _tray.Create();

        if (SettingsStore.Current.IslandEnabled) ShowIsland();

        Weather.Start();
        _ = Media.InitAsync();
        _ = Controls.InitAsync();
        _ = StartRgbAsync();
        // The recycle bin lives on the island: hide the desktop icon (can be restored in settings)
        Task.Run(() =>
        {
            try { if (SettingsStore.Current.HideDesktopBin && !RecycleService.DesktopIconHidden) RecycleService.DesktopIconHidden = true; }
            catch (Exception ex) { Log.Warn("Recycle bin icon: " + ex.Message); }
        });
        foreach (var (dev, dim) in SettingsStore.Current.MonitorDim) Gamma.SetDim(dev, dim);
        Gamma.SetNight(SettingsStore.Current.NightOn, SettingsStore.Current.NightStrength);
        _gammaTimer.Tick += (_, _) => Gamma.Reapply();
        _gammaTimer.Start();

        ListenSignals();
        // Shutdown / sign-out. SystemEvents raises this on its own thread, so clear the marker right here
        // (Windows may kill us at any moment) and do the rest on the UI thread.
        SystemEvents.SessionEnding += (_, e) => OnWindowsShutdown("Windows session ending (" + e.Reason + ")");
        SystemEvents.SessionEnded += (_, e) => OnWindowsShutdown("Windows session ended (" + e.Reason + ")");
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.InvokeAsync(() => Island?.Reposition());
        SystemEvents.PowerModeChanged += (_, pe) =>
        {
            if (pe.Mode == PowerModes.Resume)
                Dispatcher.InvokeAsync(async () => { Island?.Reposition(); await Weather.RefreshAsync(); });
        };


        // Sync autostart in the background so startup is not delayed
        Task.Run(Autostart.RemoveLegacy);
        if (SettingsStore.Current.Autostart && AppPaths.IsRunningInstalled)
            Task.Run(() => Autostart.Enable(AppPaths.CurrentExe));
        // Mouse and gamepad battery on the taskbar
        _batteryLabel = new BatteryLabel(Battery);
        Battery.Start();

        // Release spare memory right after startup
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            Log.Info($"Ready in {(DateTime.Now - me.StartTime).TotalMilliseconds:0} ms");
            TrimMemory();
        });
    }

    /// <summary>Render the island to PNG without showing it on screen (visual check).</summary>
    private async Task RunSnapshotAsync(string dir)
    {
        try
        {
            SettingsStore.Load();
            if (SnapshotEnglish) SettingsStore.Current.Language = "en"; // not saved
            ThemeManager.Apply(SettingsStore.Current);
            Loc.ApplyResources();
            Media = new MediaService();
            Weather = new WeatherService();
            Lyrics = new LyricsService();
            Audio = new AudioService();
            Stats = new SystemStats();
            Controls = new SystemControls();
            Monitors = new MonitorService();
            Rgb = new RgbService();
            await Controls.InitAsync();
            Weather.Start();
            Battery.Start();
        if (!SnapshotDemo) await Media.InitAsync(); // --demo: screenshots without your own music
            await Task.Delay(2500);
            var w = new IslandWindow(snapshot: true) { Left = -6000, Top = -6000 };
            w.Show();
            await w.RenderSnapshotsAsync(Path.GetFullPath(dir));
            w.Close();
        }
        catch (Exception ex)
        {
            Log.Error("Snapshot failed", ex);
        }
        Shutdown(0);
    }

    /// <summary>Lighting: start the OpenRGB server (if installed and not running) and restore the last color.</summary>
    private async Task StartRgbAsync()
    {
        try
        {
            if (await Rgb.ConnectAsync()) { await ApplyRgb(); return; }
            if (RgbService.FindOpenRgbExe() == null) return;
            if (System.Diagnostics.Process.GetProcessesByName("OpenRGB").Length == 0) RgbService.LaunchOpenRgb();
            for (var i = 0; i < 20; i++)
            {
                await Task.Delay(1500);
                if (await Rgb.ConnectAsync()) { await ApplyRgb(); return; }
            }
            Log.Warn("OpenRGB did not respond within 30 s");
        }
        catch (Exception ex) { Log.Warn("Lighting at startup: " + ex.Message); }
    }

    private async Task ApplyRgb()
    {
        if (Island != null) await Island.ApplyRgbAsync();
    }

    /// <summary>Rebuild the island and the tray menu (after a language change).</summary>
    public void ReloadUi()
    {
        Loc.ApplyResources();
        HideIsland();
        ShowIsland();
        _tray?.Dispose();
        _tray = new TrayController();
        _tray.Create();
        RefreshBatteryLabel();
        Island?.Expand("settings");
    }

    public void RefreshBatteryLabel() => _batteryLabel?.Refresh();

    public void ShowIsland()
    {
        if (Island == null)
        {
            Island = new IslandWindow();
            Island.Show();
        }
        else Island.Show();
    }

    public void HideIsland()
    {
        Island?.Close();
        Island = null;
    }

    /// <summary>Ctrl+Alt+H: hide the island until pressed again (not saved; it comes back after a restart).</summary>
    public void ToggleIslandHidden()
    {
        if (Island != null) { HideIsland(); Log.Info("Island hidden by hotkey"); }
        else { ShowIsland(); Log.Info("Island shown by hotkey"); }
    }

    public void OpenSettings()
    {
        if (Island == null)
        {
            SettingsStore.Update(s => s.IslandEnabled = true);
            ShowIsland();
        }
        Island?.Expand("settings");
    }

    /// <summary>Ctrl+Alt+Shift+R: restore everything to stock Windows.</summary>
    public void EmergencyRestore()
    {
        Log.Warn("Emergency restore via hotkey");
        ShellGuard.RestoreShell();
        GammaService.ResetAll();
        _tray?.Notify("Dynamic Island", Loc.T("Вид Windows восстановлен."));
    }

    public void ExitApp() => ExitApp("tray menu");

    /// <summary>WPF's own end-of-session notification (WM_QUERYENDSESSION on any of our windows).</summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        OnWindowsShutdown("Windows session ending (" + e.ReasonSessionEnding + ")");
    }

    /// <summary>Safe from any thread: mark a clean exit at once, then close on the UI thread.</summary>
    private void OnWindowsShutdown(string reason)
    {
        ShellGuard.MarkClean();
        GammaService.ResetAll();
        Log.Info("Shutdown notice: " + reason);
        if (Dispatcher.CheckAccess()) ExitApp(reason);
        else Dispatcher.BeginInvoke(() => ExitApp(reason));
    }

    public void ExitApp(string reason)
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info("Exit: " + reason);
        // Restore the stock look and clear the session marker first: even if the exit is cut short,
        // the next start must not think we crashed.
        ShellGuard.RestoreShell();
        GammaService.ResetAll();
        ShellGuard.MarkClean();
        try
        {
            Island?.Close();
            _tray?.Dispose();
            _batteryLabel?.Dispose();
            Battery.Dispose();
            _messages?.Dispose();
            Audio?.Dispose();
            Monitors?.Dispose();
            Rgb?.Dispose();
            _showWait?.Unregister(null);
            _exitWait?.Unregister(null);
        }
        catch (Exception ex) { Log.Error("Error on exit", ex); }
        ShellGuard.RestoreShell();
        GammaService.ResetAll();
        ShellGuard.MarkClean();
        try { _mutex?.ReleaseMutex(); } catch { }
        Shutdown(0);
    }

    private void ListenSignals()
    {
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Installer.ShowEventName);
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Installer.ExitEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => Dispatcher.InvokeAsync(OpenSettings), null, -1, false);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent,
            (_, _) => Dispatcher.InvokeAsync(() => ExitApp("exit request from another process (--exit/--install/--uninstall)")), null, -1, true);
    }

    private void HookCrashHandlers()
    {
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error("Unhandled UI error", ex.Exception);
            // Do not crash the app because of a single UI error
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            Log.Error("Fatal error", ex.ExceptionObject as Exception);
            // The process will die anyway: restore the Windows shell right now
            ShellGuard.RestoreShell();
        };
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            Log.Warn("Background error: " + ex.Exception.GetBaseException().Message);
            ex.SetObserved();
        };
    }

    public static void TrimMemory()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, false, true);
            using var p = System.Diagnostics.Process.GetCurrentProcess();
            SetProcessWorkingSetSize(p.Handle, -1, -1);
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr proc, nint min, nint max);
}
