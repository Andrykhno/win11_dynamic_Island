using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Ostrovok.Core;
using Ostrovok.Island;
using Ostrovok.Services;
using Ostrovok.Ui;

namespace Ostrovok;

public partial class App : Application
{
    private const string MutexName = @"Local\Ostrovok.SingleInstance";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent, _exitEvent;
    private RegisteredWaitHandle? _showWait, _exitWait;
    private MessageWindow? _messages;
    private TrayController? _tray;
    private bool _exiting;

    public static MediaService Media { get; private set; } = null!;
    public static WeatherService Weather { get; private set; } = null!;
    public static LyricsService Lyrics { get; private set; } = null!;
    public static AudioService Audio { get; private set; } = null!;
    public static SystemStats Stats { get; private set; } = null!;
    public static SystemControls Controls { get; private set; } = null!;
    public static MonitorService Monitors { get; private set; } = null!;
    public static RgbService Rgb { get; private set; } = null!;
    public static GpuSensors Gpu { get; private set; } = new();
    public static GammaService Gamma { get; } = new();
    private readonly System.Windows.Threading.DispatcherTimer _gammaTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    public static IslandWindow? Island { get; private set; }
    public new static App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args.Select(a => a.ToLowerInvariant()).ToArray();

        // Служебные режимы: установка, удаление, аварийный возврат
        if (args.Contains("--install")) { Shutdown(Installer.Install()); return; }
        if (args.Contains("--uninstall")) { Shutdown(Installer.Uninstall()); return; }
        if (args.Contains("--restore")) { ShellGuard.RestoreShell(); Shutdown(0); return; }
        if (args.Contains("--exit")) { Installer.StopRunningInstance(); Shutdown(0); return; }
        if (args.Contains("--probe-gpu")) { AppPaths.Ensure(); using var g = new GpuSensors(); Log.Info("GPU probe:" + Environment.NewLine + g.Dump()); Shutdown(0); return; }
        var snap = Array.IndexOf(args, "--snapshot");
        if (snap >= 0)
        {
            var bg = Array.IndexOf(args, "--bg");
            if (bg >= 0 && e.Args.Length > bg + 1) IslandWindow.SnapshotBackground = e.Args[bg + 1];
            _ = RunSnapshotAsync(e.Args.Length > snap + 1 ? e.Args[snap + 1] : "snapshots");
            return;
        }

        // Одна копия: повторный запуск открывает настройки в уже работающей
        _mutex = new Mutex(true, MutexName, out var isFirst);
        if (!isFirst)
        {
            if (EventWaitHandle.TryOpenExisting(Installer.ShowEventName, out var ev)) { ev.Set(); ev.Dispose(); }
            _mutex.Dispose();
            _mutex = null;
            Shutdown(0);
            return;
        }

        AppPaths.Ensure();
        Log.Info($"Старт {typeof(App).Assembly.GetName().Version} из {AppPaths.CurrentExe}");
        HookCrashHandlers();

        // Защита от сбоев: если прошлый запуск упал, сразу вернуть системный вид
        var crashed = ShellGuard.PreviousRunCrashed();
        if (crashed)
        {
            Log.Warn("Прошлый запуск завершился аварийно, возвращаю вид Windows");
            ShellGuard.RestoreShell();
            GammaService.ResetAll();
        }
        ShellGuard.MarkRunning();

        SettingsStore.Load();
        ThemeManager.Apply(SettingsStore.Current);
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

        _tray = new TrayController();
        _tray.Create();

        if (SettingsStore.Current.IslandEnabled) ShowIsland();

        Weather.Start();
        _ = Media.InitAsync();
        _ = Controls.InitAsync();
        _ = StartRgbAsync();
        Gamma.SetNight(SettingsStore.Current.NightOn, SettingsStore.Current.NightStrength);
        _gammaTimer.Tick += (_, _) => Gamma.Reapply();
        _gammaTimer.Start();

        ListenSignals();
        SystemEvents.SessionEnding += (_, _) => ExitApp();
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.InvokeAsync(() => Island?.Reposition());
        SystemEvents.PowerModeChanged += (_, pe) =>
        {
            if (pe.Mode == PowerModes.Resume)
                Dispatcher.InvokeAsync(async () => { Island?.Reposition(); await Weather.RefreshAsync(); });
        };

        if (crashed)
            _tray.Notify("Островок", "Прошлый запуск завершился сбоем. Вид Windows восстановлен.");

        // Автозапуск синхронизируем в фоне, чтобы не тормозить старт
        if (SettingsStore.Current.Autostart && AppPaths.IsRunningInstalled)
            Task.Run(() => { if (!Autostart.Exists()) Autostart.Enable(AppPaths.CurrentExe); });

        // Сразу после старта отдать лишнюю память
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            Log.Info($"Готов за {(DateTime.Now - me.StartTime).TotalMilliseconds:0} мс");
            TrimMemory();
        });
    }

    /// <summary>Отрисовать остров в PNG без показа на экране (проверка вида).</summary>
    private async Task RunSnapshotAsync(string dir)
    {
        try
        {
            SettingsStore.Load();
            ThemeManager.Apply(SettingsStore.Current);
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
            await Media.InitAsync();
            await Task.Delay(2500);
            var w = new IslandWindow(snapshot: true) { Left = -6000, Top = -6000 };
            w.Show();
            await w.RenderSnapshotsAsync(Path.GetFullPath(dir));
            w.Close();
        }
        catch (Exception ex)
        {
            Log.Error("Снимок не удался", ex);
        }
        Shutdown(0);
    }

    /// <summary>Подсветка: запустить сервер OpenRGB (если установлен и не запущен) и вернуть последний цвет.</summary>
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
            Log.Warn("OpenRGB не ответил за 30 с");
        }
        catch (Exception ex) { Log.Warn("Подсветка при старте: " + ex.Message); }
    }

    private async Task ApplyRgb()
    {
        if (Island != null) await Island.ApplyRgbAsync();
    }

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

    public void OpenSettings()
    {
        if (Island == null)
        {
            SettingsStore.Update(s => s.IslandEnabled = true);
            ShowIsland();
        }
        Island?.Expand("settings");
    }

    /// <summary>Ctrl+Alt+Shift+R: вернуть всё как в обычной Windows.</summary>
    public void EmergencyRestore()
    {
        Log.Warn("Аварийный возврат по горячей клавише");
        ShellGuard.RestoreShell();
        GammaService.ResetAll();
        _tray?.Notify("Островок", "Вид Windows восстановлен.");
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info("Выход");
        try
        {
            Island?.Close();
            _tray?.Dispose();
            _messages?.Dispose();
            Audio?.Dispose();
            Monitors?.Dispose();
            Rgb?.Dispose();
            _showWait?.Unregister(null);
            _exitWait?.Unregister(null);
        }
        catch (Exception ex) { Log.Error("Ошибка при выходе", ex); }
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
            (_, _) => Dispatcher.InvokeAsync(ExitApp), null, -1, true);
    }

    private void HookCrashHandlers()
    {
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error("Необработанная ошибка UI", ex.Exception);
            // Не роняем программу из-за одной ошибки в интерфейсе
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            Log.Error("Фатальная ошибка", ex.ExceptionObject as Exception);
            // Процесс всё равно упадёт: возвращаем вид Windows прямо сейчас
            ShellGuard.RestoreShell();
        };
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            Log.Warn("Фоновая ошибка: " + ex.Exception.GetBaseException().Message);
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
