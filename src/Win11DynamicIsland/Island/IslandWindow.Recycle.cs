using Win11DynamicIsland.Ui;
using System.Windows;
using System.Windows.Threading;
using Win11DynamicIsland.Core;
using Win11DynamicIsland.Services;

namespace Win11DynamicIsland.Island;

/// <summary>The island replaces the desktop recycle bin: drop files on it and they go to the bin.</summary>
public partial class IslandWindow
{
    private bool _dropActive;
    private DateTime _dropMsgUntil;
    private DispatcherTimer? _dropLeave;

    private void Capsule_DragEnter(object sender, DragEventArgs e) => DragHover(e);
    private void Capsule_DragOver(object sender, DragEventArgs e) => DragHover(e);

    private void DragHover(DragEventArgs e)
    {
        var files = !_expanded && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = files ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        if (!files) return;
        _dropLeave?.Stop();
        if (_dropActive) return;
        _dropActive = true;
        DropText.Text = Loc.T("Отпустите, чтобы удалить в корзину");
        Reevaluate();
    }

    private void Capsule_DragLeave(object sender, DragEventArgs e)
    {
        // DragLeave also fires when moving between parts of the capsule: wait to see if the cursor comes back
        _dropLeave ??= new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Normal, (_, _) =>
        {
            _dropLeave!.Stop();
            _dropActive = false;
            Reevaluate();
        }, Dispatcher);
        _dropLeave.Stop();
        _dropLeave.Start();
    }

    private async void Capsule_Drop(object sender, DragEventArgs e)
    {
        _dropLeave?.Stop();
        _dropActive = false;
        if (_expanded || e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) { Reevaluate(); return; }
        e.Handled = true;
        DropText.Text = Loc.T("Удаляю…");
        _dropMsgUntil = DateTime.Now.AddSeconds(30);
        Reevaluate();
        var n = await Task.Run(() => RecycleService.Recycle(files));
        DropText.Text = n == files.Length
            ? (n == 1 ? Loc.T("В корзине: ") + Path.GetFileName(files[0].TrimEnd('\\')) : Loc.F("В корзине: {0} шт.", n))
            : Loc.F("Удалено {0} из {1}", n, files.Length);
        _dropMsgUntil = DateTime.Now.AddSeconds(1.25);
        Reevaluate();
        if (_expanded && _tab == "home") RefreshControls();
    }

    private async void Admin_Click(object sender, RoutedEventArgs e)
    {
        AdminButton.IsEnabled = false;
        AdminText.Text = Loc.T("Подтвердите окно Windows…");
        var ok = await AdminSetup.RequestAsync();
        AdminButton.IsEnabled = true;
        AdminText.Text = ok
            ? Loc.T("Готово. Выйдите из Windows и войдите снова, чтобы заработало глубокое затемнение.")
            : Loc.T("Не получилось или отменено. Подробности в журнале.");
        if (ok) AdminButton.Content = Loc.T("Повторить настройку");
    }

    private void Lang_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingSettings || !IsLoaded) return;
        var lang = (string)((FrameworkElement)sender).Tag;
        if (lang == SettingsStore.Current.Language) return;
        SettingsStore.Update(s => s.Language = lang);
        // rebuild the island and tray menu in the new language
        Dispatcher.BeginInvoke(() => App.Current.ReloadUi());
    }

    private void SetBattery_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Update(s => s.BatteryTray = SetBattery.IsChecked == true);
        App.Current.RefreshBatteryLabel();
    }

    private void SetDesktopBin_Click(object sender, RoutedEventArgs e)
    {
        var show = SetDesktopBin.IsChecked == true;
        SettingsStore.Update(s => s.HideDesktopBin = !show);
        RecycleService.DesktopIconHidden = !show;
    }
}
