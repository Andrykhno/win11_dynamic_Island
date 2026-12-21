using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Win11DynamicIsland.Services;
using Win11DynamicIsland.Ui;

namespace Win11DynamicIsland.Island;

/// <summary>Mouse and gamepad battery on the Home tab, under the weather. Hidden while no device reports a level.</summary>
public partial class IslandWindow
{
    private (BatteryLevel? Mouse, BatteryLevel? Gamepad)? _batteryShown;

    private void OnBatteryUpdated() => Dispatcher.BeginInvoke(UpdateBattery);

    private void UpdateBattery()
    {
        var now = (App.Battery.Mouse, App.Battery.Gamepad);
        if (_batteryShown == now) return;
        _batteryShown = now;
        BatteryRows.Children.Clear();
        AddBatteryRow("I.Mouse", "Мышь", now.Mouse);
        AddBatteryRow("I.Gamepad", "Геймпад", now.Gamepad);
        BatteryPanel.Visibility = BatteryRows.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddBatteryRow(string icon, string name, BatteryLevel? level)
    {
        if (level == null) return;
        var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var glyph = new Glyph { Data = Geo(icon), Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
        if (level.Charging) glyph.SetResourceReference(Glyph.StrokeProperty, "AccentBrush");
        var label = new TextBlock { Text = Loc.T(name), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var value = new TextBlock { Text = $"{level.Percent}%", VerticalAlignment = VerticalAlignment.Center };
        if (level.Percent <= 20 && !level.Charging) value.Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0x5A, 0x4A));
        if (level.Charging) row.ToolTip = Loc.T("заряжается");
        Grid.SetColumn(label, 1);
        Grid.SetColumn(value, 2);
        row.Children.Add(glyph);
        row.Children.Add(label);
        row.Children.Add(value);
        BatteryRows.Children.Add(row);
    }
}