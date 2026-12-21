using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using H.NotifyIcon;
using Win11DynamicIsland.Core;
using Win11DynamicIsland.Services;

namespace Win11DynamicIsland.Ui;

/// <summary>
/// Battery percentages next to the clock: one tray icon per connected device, a small device glyph above the number.
/// An icon exists only while its device is connected and its level is known.
/// </summary>
public sealed class BatteryTray : IDisposable
{
    // Hand-drawn for a 16x16 icon: text rendering turns three digits into mush at this size
    private static readonly string[] MouseGlyph =
        [".....##.##......", "....###.###.....", "....###.###.....", "....#######.....", "....#######.....", ".....#####......"];
    private static readonly string[] GamepadGlyph =
        ["...###....###...", "..############..", "..#.########.#..", "..############..", "..####....####..", "..##........##.."];
    private static readonly string[][] Digits =
    [
        [".###.", "##.##", "##.##", "##.##", "##.##", "##.##", "##.##", ".###."],
        [".##", "###", ".##", ".##", ".##", ".##", ".##", ".##"],
        [".###.", "##.##", "...##", "...##", "..##.", ".##..", "##...", "#####"],
        [".###.", "##.##", "...##", "..##.", "...##", "...##", "##.##", ".###."],
        ["...##", "..###", ".####", "##.##", "#####", "...##", "...##", "...##"],
        ["#####", "##...", "##...", "####.", "...##", "...##", "##.##", ".###."],
        [".###.", "##.##", "##...", "####.", "##.##", "##.##", "##.##", ".###."],
        ["#####", "...##", "...##", "..##.", "..##.", ".##..", ".##..", ".##.."],
        [".###.", "##.##", "##.##", ".###.", "##.##", "##.##", "##.##", ".###."],
        [".###.", "##.##", "##.##", "##.##", ".####", "...##", "##.##", ".###."],
    ];

    private readonly BatteryService _service;
    private readonly Slot _mouse = new("battery-mouse", "Мышь", MouseGlyph);
    private readonly Slot _gamepad = new("battery-gamepad", "Геймпад", GamepadGlyph);
    private bool _disposed;

    public BatteryTray(BatteryService service)
    {
        _service = service;
        _service.Updated += OnUpdated;
        Refresh();
    }

    private void OnUpdated() => App.Current.Dispatcher.BeginInvoke(Refresh);

    /// <summary>Apply the current levels (UI thread only).</summary>
    public void Refresh()
    {
        if (_disposed) return;
        var on = SettingsStore.Current.BatteryTray;
        try
        {
            _mouse.Show(on ? _service.Mouse : null);
            _gamepad.Show(on ? _service.Gamepad : null);
        }
        catch (Exception ex) { Log.Error("Battery icons", ex); }
    }

    public void Dispose()
    {
        _disposed = true;
        _service.Updated -= OnUpdated;
        _mouse.Show(null);
        _gamepad.Show(null);
    }

    private sealed class Slot(string key, string name, string[] glyph)
    {
        // Windows ties a tray GUID to the exe path, so the path is part of it
        private readonly Guid _id = new(MD5.HashData(Encoding.UTF8.GetBytes(key + "|" + AppPaths.CurrentExe.ToLowerInvariant())));
        private TaskbarIcon? _tray;
        private Icon? _icon;
        private (BatteryLevel Level, bool Light, string Tip, int Size)? _shown;

        public void Show(BatteryLevel? level)
        {
            if (level == null)
            {
                _tray?.Dispose();
                _tray = null;
                Release(_icon);
                _icon = null;
                _shown = null;
                return;
            }

            var light = LightTaskbar();
            var tip = $"{Loc.T(name)}: {level.Percent}%" + (level.Charging ? " · " + Loc.T("заряжается") : "");
            var next = (level, light, tip, Math.Max(16, GetSystemMetrics(49 /* SM_CXSMICON */)));
            if (_shown == next) return;
            _shown = next;

            var old = _icon;
            _icon = Draw(level, light, next.Item4);
            if (_tray == null)
            {
                _tray = new TaskbarIcon { Id = _id, Icon = _icon, ToolTipText = tip, NoLeftClickDelay = true };
                _tray.TrayLeftMouseUp += (_, _) => TrayController.ToggleIsland();
                _tray.ForceCreate(false);
                _ = TrayController.SetPromoted(_id, true);
            }
            else
            {
                _tray.Icon = _icon;
                _tray.ToolTipText = tip;
            }
            Release(old);
        }

        private Icon Draw(BatteryLevel level, bool light, int size)
        {
            var text = light ? Color.FromArgb(0x1A, 0x1A, 0x1A) : Color.FromArgb(0xF4, 0xF2, 0xEE);
            if (level.Percent <= 20 && !level.Charging) text = Color.FromArgb(0xE8, 0x5A, 0x4A);
            var accent = light ? Color.FromArgb(0xA8, 0x68, 0x10) : Color.FromArgb(0xF0, 0xA8, 0x3C);

            using var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.ScaleTransform(size / 16f, size / 16f);
                Pixels(g, glyph, 0, 0, level.Charging ? accent : text);
                var number = level.Percent.ToString();
                var width = number.Sum(c => Digits[c - '0'][0].Length) + number.Length - 1;
                var x = (16 - width) / 2;
                foreach (var c in number)
                {
                    var digit = Digits[c - '0'];
                    Pixels(g, digit, x, 8, text);
                    x += digit[0].Length + 1;
                }
            }
            return Icon.FromHandle(bitmap.GetHicon());
        }

        private static void Pixels(Graphics g, string[] rows, int left, int top, Color color)
        {
            using var brush = new SolidBrush(color);
            for (var y = 0; y < rows.Length; y++)
                for (var x = 0; x < rows[y].Length; x++)
                    if (rows[y][x] == '#') g.FillRectangle(brush, left + x, top + y, 1, 1);
        }

        private static bool LightTaskbar()
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }

        private static void Release(Icon? icon)
        {
            if (icon == null) return;
            DestroyIcon(icon.Handle); // Icon.FromHandle does not own the handle
            icon.Dispose();
        }
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}