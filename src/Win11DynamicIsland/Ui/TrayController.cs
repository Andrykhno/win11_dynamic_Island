using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using H.NotifyIcon;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Ui;

/// <summary>Tray icon and its menu.</summary>
public sealed class TrayController : IDisposable
{
    private TaskbarIcon? _icon;

    public void Create()
    {
        var menu = new ContextMenu();
        menu.SetResourceReference(FrameworkElement.StyleProperty, "DarkMenu");
        menu.Items.Add(Item(Loc.T("Открыть остров"), () => { if (App.Island == null) App.Current.ShowIsland(); App.Island?.Expand("home"); }));
        var toggle = Item(Loc.T("Скрыть / показать остров"), () => App.Current.ToggleIslandHidden());
        toggle.InputGestureText = "Ctrl+Alt+H";
        menu.Items.Add(toggle);
        menu.Items.Add(Item(Loc.T("Настройки"), () => App.Current.OpenSettings()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Loc.T("Вернуть вид Windows"), () => App.Current.EmergencyRestore()));
        menu.Items.Add(Item(Loc.T("Выход"), () => App.Current.ExitApp()));

        _icon = new TaskbarIcon
        {
            ToolTipText = "Dynamic Island",
            IconSource = new BitmapImage(new Uri("pack://application:,,,/Assets/win11-dynamic-island.ico")),
            ContextMenu = menu,
            MenuActivation = H.NotifyIcon.Core.PopupActivationMode.RightClick,
            NoLeftClickDelay = true,
        };
        _icon.TrayLeftMouseUp += (_, _) =>
        {
            if (App.Island == null) App.Current.OpenSettings();
            else App.Island.ToggleExpand();
        };
        _icon.ForceCreate(false);
    }

    /// <summary>
    /// Show the icon next to the clock rather than in the hidden-icons flyout.
    /// Windows 11 keeps this per app in HKCU\Control Panel\NotifyIconSettings (IsPromoted);
    /// Explorer creates the entry a moment after the icon first appears, so retry for a while.
    /// </summary>
    public static async Task PromoteIcon()
    {
        var exe = AppPaths.CurrentExe;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            await Task.Delay(3000);
            try
            {
                using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
                if (root == null) return;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(name, writable: true);
                    if (k?.GetValue("ExecutablePath") is not string path) continue;
                    if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase)) continue;
                    if (k.GetValue("IsPromoted") is int v && v == 1) return;
                    k.SetValue("IsPromoted", 1, Microsoft.Win32.RegistryValueKind.DWord);
                    Log.Info("Tray icon pinned next to the clock");
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Tray icon promotion: " + ex.Message);
                return;
            }
        }
    }
    public void Notify(string title, string text)
    {
        try { _icon?.ShowNotification(title, text); }
        catch (Exception ex) { Log.Warn("Notification not shown: " + ex.Message); }
    }

    private static MenuItem Item(string header, Action action)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => action();
        return mi;
    }

    public void Dispose()
    {
        _icon?.Dispose();
        _icon = null;
    }
}
