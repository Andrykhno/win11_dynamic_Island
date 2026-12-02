using System.Windows;
using System.Windows.Threading;
using Win11DynamicIsland.Core;
using Win11DynamicIsland.Services;

namespace Win11DynamicIsland.Island;

/// <summary>Остров вместо корзины на рабочем столе: перетащили файлы — они в корзине.</summary>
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
        DropText.Text = "Отпустите, чтобы удалить в корзину";
        Reevaluate();
    }

    private void Capsule_DragLeave(object sender, DragEventArgs e)
    {
        // DragLeave приходит и при переходе между частями капсулы: ждём, не вернулся ли курсор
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
        DropText.Text = "Удаляю…";
        _dropMsgUntil = DateTime.Now.AddSeconds(30);
        Reevaluate();
        var n = await Task.Run(() => RecycleService.Recycle(files));
        DropText.Text = n == files.Length
            ? (n == 1 ? "В корзине: " + Path.GetFileName(files[0].TrimEnd('\\')) : $"В корзине: {n} шт.")
            : $"Удалено {n} из {files.Length}";
        _dropMsgUntil = DateTime.Now.AddSeconds(1.25);
        Reevaluate();
        if (_expanded && _tab == "home") RefreshControls();
    }

    private async void Admin_Click(object sender, RoutedEventArgs e)
    {
        AdminButton.IsEnabled = false;
        AdminText.Text = "Подтвердите окно Windows…";
        var ok = await AdminSetup.RequestAsync();
        AdminButton.IsEnabled = true;
        AdminText.Text = ok
            ? "Готово. Выйдите из Windows и войдите снова, чтобы заработало глубокое затемнение."
            : "Не получилось или отменено. Подробности в журнале.";
        if (ok) AdminButton.Content = "Повторить настройку";
    }

    private void SetDesktopBin_Click(object sender, RoutedEventArgs e)
    {
        var show = SetDesktopBin.IsChecked == true;
        SettingsStore.Update(s => s.HideDesktopBin = !show);
        RecycleService.DesktopIconHidden = !show;
    }
}
