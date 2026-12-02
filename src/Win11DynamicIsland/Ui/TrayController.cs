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
