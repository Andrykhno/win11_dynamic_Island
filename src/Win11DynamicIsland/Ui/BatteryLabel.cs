using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Win11DynamicIsland.Core;
using Win11DynamicIsland.Services;

namespace Win11DynamicIsland.Ui;

/// <summary>
/// Mouse and gamepad battery on the taskbar, just left of the tray: two short lines like the time and the date.
/// Tray icons are limited to 16x16 pixels and take a wide cell each, so this is our own small transparent window.
/// It is owned by the taskbar window, which keeps it above the taskbar without touching explorer.exe.
/// </summary>
public sealed class BatteryLabel : IDisposable
{
    private const int GapToTray = 2;

    private readonly BatteryService _service;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Window? _window;
    private Grid? _grid;
    private IntPtr _hwnd, _taskbar;
    private (BatteryLevel? Mouse, BatteryLevel? Gamepad, bool Light)? _shown;
    private (int X, int Y) _position;

    public BatteryLabel(BatteryService service)
    {
        _service = service;
        _service.Updated += OnUpdated;
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    private void OnUpdated() => App.Current.Dispatcher.BeginInvoke(Refresh);

    /// <summary>Follow the levels, the tray width, the theme and fullscreen apps (UI thread only).</summary>
    public void Refresh()
    {
        if (!_timer.IsEnabled) return;
        try
        {
            var taskbar = Native.FindWindow("Shell_TrayWnd", null);
            // Windows destroys an owned window together with its owner, so start over when Explorer restarts
            if (taskbar != _taskbar) Close();

            var on = SettingsStore.Current.BatteryTray;
            var mouse = on ? _service.Mouse : null;
            var gamepad = on ? _service.Gamepad : null;
            if (taskbar == IntPtr.Zero || (mouse == null && gamepad == null)) { Close(); return; }

            if (_window == null) Create(taskbar);
            var next = (mouse, gamepad, LightTaskbar());
            if (_shown != next)
            {
                _shown = next;
                Build(mouse, gamepad, next.Item3);
            }

            var show = Native.IsWindowVisible(taskbar) && !Native.IsForegroundFullscreen();
            if (show != _window!.IsVisible)
            {
                if (show) _window.Show(); else _window.Hide();
                _position = default;
            }
            if (show) Place();
        }
        catch (Exception ex)
        {
            Log.Error("Battery label", ex);
            Close();
        }
    }

    private void Create(IntPtr taskbar)
    {
        _taskbar = taskbar;
        _grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _window = new Window
        {
            Title = "Dynamic Island battery",
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), // invisible, but the whole area takes the click
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            SizeToContent = SizeToContent.WidthAndHeight,
            UseLayoutRounding = true,
            Left = -10000,
            Top = -10000,
            Content = new Border { Padding = new Thickness(6, 4, 6, 4), Child = _grid },
        };
        TextOptions.SetTextRenderingMode(_window, TextRenderingMode.Grayscale); // like the clock
        _window.MouseLeftButtonUp += (_, _) => TrayController.ToggleIsland();
        var helper = new WindowInteropHelper(_window) { Owner = taskbar };
        _hwnd = helper.EnsureHandle();
        Native.AddExStyle(_hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
    }

    private void Build(BatteryLevel? mouse, BatteryLevel? gamepad, bool light)
    {
        _grid!.Children.Clear();
        _grid.RowDefinitions.Clear();
        AddRow("\uE962", mouse, light);
        AddRow("\uE7FC", gamepad, light);
        _window!.UpdateLayout();
        _position = default;
    }

    private void AddRow(string glyph, BatteryLevel? level, bool light)
    {
        if (level == null) return;
        var row = _grid!.RowDefinitions.Count;
        _grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });

        var color = light ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White;
        if (level.Percent <= 20 && !level.Charging) color = light ? Color.FromRgb(0xC4, 0x2B, 0x1C) : Color.FromRgb(0xFF, 0x7B, 0x6B);
        var text = new SolidColorBrush(color);
        var accent = new SolidColorBrush(light ? Color.FromRgb(0xA8, 0x68, 0x10) : Color.FromRgb(0xF0, 0xA8, 0x3C));

        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 13,
            Foreground = level.Charging ? accent : text,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var value = new TextBlock
        {
            Text = level.Percent + "%",
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12, // the size of the clock
            Foreground = text,
            Margin = new Thickness(5, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetRow(icon, row);
        Grid.SetRow(value, row);
        Grid.SetColumn(value, 1);
        _grid.Children.Add(icon);
        _grid.Children.Add(value);
    }

    /// <summary>Right edge at the tray, vertically centered on the taskbar. In physical pixels.</summary>
    private void Place()
    {
        var tray = Native.FindWindowEx(_taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (!Native.GetWindowRect(_taskbar, out var bar) || !Native.GetWindowRect(tray, out var notify) || !Native.GetWindowRect(_hwnd, out var me)) return;
        var target = (X: notify.Left - me.Width - GapToTray, Y: bar.Top + (bar.Height - me.Height) / 2);
        if (target == _position && me.Left == target.X && me.Top == target.Y) return;
        _position = target;
        const uint noSizeNoActivate = 0x0001 | 0x0010;
        Native.SetWindowPos(_hwnd, new IntPtr(-1) /* HWND_TOPMOST */, target.X, target.Y, 0, 0, noSizeNoActivate);
    }

    private static bool LightTaskbar()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
    }

    private void Close()
    {
        var w = _window;
        _window = null;
        _grid = null;
        _hwnd = _taskbar = IntPtr.Zero;
        _shown = null;
        _position = default;
        try { w?.Close(); } catch (InvalidOperationException) { } // already gone together with Explorer
    }

    public void Dispose()
    {
        _timer.Stop();
        _service.Updated -= OnUpdated;
        Close();
    }
}