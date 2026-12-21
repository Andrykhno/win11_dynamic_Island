using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Win11DynamicIsland.Core;
using Win11DynamicIsland.Ui;

namespace Win11DynamicIsland.Island;

/// <summary>Color wheel over the Light tab: any lighting color by hand.</summary>
public partial class IslandWindow
{
    private bool _wheelOpen;
    private bool _wheelBusy;
    private Color? _wheelPending;

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>The last swatch of the palette. Marked as selected when the current color is not one of the presets.</summary>
    private Button WheelSwatch(bool selected)
    {
        var wheel = new ColorWheel { Width = 18, Height = 18, IsHitTestVisible = false };
        var sw = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(2), Child = wheel };
        wheel.SetColor(ThemeManager.ParseColor(SettingsStore.Current.RgbColor) ?? Colors.White);
        wheel.ShowMarker = false;
        sw.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        sw.SetResourceReference(Border.BorderBrushProperty, selected ? "TextBrush" : "LineBrush");
        var b = new Button { Content = sw, Padding = new Thickness(3), Margin = new Thickness(0, 0, 2, 2), ToolTip = Loc.T("Свой цвет") };
        b.SetResourceReference(StyleProperty, "FlatButton");
        b.Click += (_, _) => OpenWheel();
        return b;
    }

    private void OpenWheel()
    {
        _wheelOpen = true;
        LightTab.Visibility = Visibility.Collapsed;
        WheelPanel.Visibility = Visibility.Visible;
        var c = ThemeManager.ParseColor(SettingsStore.Current.RgbColor) ?? Colors.White;
        Wheel.SetColor(c);
        ShowWheelColor(c);
        WheelBright.Value = SettingsStore.Current.RgbBrightness;
        WheelBrightText.Text = $"{SettingsStore.Current.RgbBrightness}%";
    }

    /// <summary>Close the wheel; <paramref name="showTab"/> is false when another tab is about to be shown anyway.</summary>
    private void CloseWheel(bool showTab = true)
    {
        if (!_wheelOpen) return;
        _wheelOpen = false;
        WheelPanel.Visibility = Visibility.Collapsed;
        if (showTab) ShowTab(_tab);
    }

    private void WheelDone_Click(object sender, RoutedEventArgs e) => CloseWheel();

    private void ShowWheelColor(Color c)
    {
        WheelPreview.Background = new SolidColorBrush(c);
        WheelHex.Text = Hex(c);
    }

    /// <summary>
    /// Live preview on the hardware while dragging. The mouse is faster than OpenRGB, so only the newest color
    /// is sent, one request at a time; nothing is saved until the button is released.
    /// </summary>
    private async void Wheel_Picking(Color c)
    {
        ShowWheelColor(c);
        _wheelPending = c;
        if (_wheelBusy) return;
        _wheelBusy = true;
        try
        {
            while (_wheelPending is { } next)
            {
                _wheelPending = null;
                await SendRgbAsync(next, on: true);
                await Task.Delay(60);
            }
        }
        catch (Exception ex) { Log.Warn("Color wheel: " + ex.Message); }
        finally { _wheelBusy = false; }
    }

    private async void Wheel_Picked(Color c)
    {
        _wheelPending = null;
        ShowWheelColor(c);
        await SetRgbColor(Hex(c));
    }

    private void WheelBright_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (WheelBrightText != null) WheelBrightText.Text = $"{Math.Round(e.NewValue)}%";
    }

    private async void WheelBright_Commit(object sender, MouseButtonEventArgs e)
    {
        var v = (int)Math.Round(WheelBright.Value);
        SettingsStore.Update(s => s.RgbBrightness = v);
        await ApplyRgbAsync();
    }
}