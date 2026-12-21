using System.Drawing;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using H.NotifyIcon;
using Win11DynamicIsland.Core;
using Win11DynamicIsland.Services;

namespace Win11DynamicIsland.Ui;

/// <summary>
/// Battery percentages next to the clock. Each connected device takes two neighboring tray icons:
/// the Windows 11 system glyph and the number, because both do not fit legibly into one 16x16 icon.
/// They exist only while the device is connected and its level is known.
/// </summary>
public sealed class BatteryTray : IDisposable
{
    private readonly BatteryService _service;
    private readonly Device _mouse = new("battery-mouse", "Мышь", "\uE962");
    private readonly Device _gamepad = new("battery-gamepad", "Геймпад", "\uE7FC");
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

    private sealed class Device(string key, string name, string glyph)
    {
        private readonly Slot _number = new(key + "-percent");
        private readonly Slot _glyph = new(key + "-symbol");
        private (BatteryLevel Level, bool Light, string Tip, int Size)? _shown;

        public void Show(BatteryLevel? level)
        {
            if (level == null)
            {
                _glyph.Hide();
                _number.Hide();
                _shown = null;
                return;
            }

            var light = LightTaskbar();
            var size = Math.Max(16, GetSystemMetrics(49 /* SM_CXSMICON */));
            var tip = $"{Loc.T(name)}: {level.Percent}%" + (level.Charging ? " · " + Loc.T("заряжается") : "");
            var next = (level, light, tip, size);
            if (_shown == next) return;
            _shown = next;

            var text = light ? Color.FromArgb(0x1A, 0x1A, 0x1A) : Color.White;
            if (level.Percent <= 20 && !level.Charging) text = Color.FromArgb(0xFF, 0x6B, 0x5A);
            var accent = light ? Color.FromArgb(0xA8, 0x68, 0x10) : Color.FromArgb(0xF0, 0xA8, 0x3C);

            // Windows adds a new icon to the left of the existing ones: the number first, then its glyph
            _number.Show(DrawText(level.Percent.ToString(), "Tahoma", 11, text, size), tip);
            _glyph.Show(DrawText(glyph, "Segoe Fluent Icons", 16, level.Charging ? accent : text, size), tip);
        }

        /// <summary>Text centered by its actual pixels; font metrics would leave it a pixel or two off.</summary>
        private static Icon DrawText(string s, string font, float px, Color color, int size)
        {
            using var wide = new Bitmap(size * 2, size * 2);
            using (var g = Graphics.FromImage(wide))
            using (var f = new Font(font, px * size / 16f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(color))
            {
                // Small digits are only sharp without smoothing; the glyph and larger sizes need it
                g.TextRenderingHint = size == 16 && px < 16 ? TextRenderingHint.SingleBitPerPixelGridFit : TextRenderingHint.AntiAliasGridFit;
                g.DrawString(s, f, brush, size / 2, size / 2, StringFormat.GenericTypographic);
            }

            int left = wide.Width, top = wide.Height, right = 0, bottom = 0;
            for (var y = 0; y < wide.Height; y++)
                for (var x = 0; x < wide.Width; x++)
                    if (wide.GetPixel(x, y).A > 40)
                    {
                        left = Math.Min(left, x); right = Math.Max(right, x + 1);
                        top = Math.Min(top, y); bottom = Math.Max(bottom, y + 1);
                    }

            using var icon = new Bitmap(size, size);
            using (var g = Graphics.FromImage(icon))
                g.DrawImageUnscaled(wide, (size - (right - left)) / 2 - left, (size - (bottom - top)) / 2 - top);
            return Icon.FromHandle(icon.GetHicon());
        }

        private static bool LightTaskbar()
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
    }

    /// <summary>One tray icon.</summary>
    private sealed class Slot(string key)
    {
        // Windows ties a tray GUID to the exe path, so the path is part of it
        private readonly Guid _id = new(MD5.HashData(Encoding.UTF8.GetBytes(key + "|" + AppPaths.CurrentExe.ToLowerInvariant())));
        private TaskbarIcon? _tray;
        private Icon? _icon;

        public void Show(Icon icon, string tip)
        {
            var old = _icon;
            _icon = icon;
            if (_tray == null)
            {
                _tray = new TaskbarIcon { Id = _id, Icon = icon, ToolTipText = tip, NoLeftClickDelay = true };
                _tray.TrayLeftMouseUp += (_, _) => TrayController.ToggleIsland();
                _tray.ForceCreate(false);
                _ = TrayController.SetPromoted(_id, true);
            }
            else
            {
                _tray.Icon = icon;
                _tray.ToolTipText = tip;
            }
            Release(old);
        }

        public void Hide()
        {
            _tray?.Dispose();
            _tray = null;
            Release(_icon);
            _icon = null;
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