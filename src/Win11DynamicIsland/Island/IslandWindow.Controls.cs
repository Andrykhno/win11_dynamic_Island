using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Win11DynamicIsland.Core;
using Win11DynamicIsland.Services;
using Win11DynamicIsland.Ui;

namespace Win11DynamicIsland.Island;

/// <summary>Control center on the Home tab and the Light tab.</summary>
public partial class IslandWindow
{
    // ───────────────────────── Toggles ─

    private sealed class CtlRow
    {
        public Button Button = null!;
        public Glyph Icon = null!;
        public TextBlock State = null!;
    }

    private readonly Dictionary<string, CtlRow> _ctl = new();


    private void BuildControls()
    {
        ControlsList.Children.Clear();
        _ctl.Clear();
        AddCtl(ControlsList, "wifi", "I.Wifi", "Wi‑Fi", async () => { await App.Controls.ToggleWifiAsync(); RefreshControls(); }, "ms-settings:network-wifi");
        AddCtl(ControlsList, "bt", "I.Bluetooth", "Bluetooth", async () => { await App.Controls.ToggleBluetoothAsync(); RefreshControls(); }, "ms-settings:bluetooth");
        AddCtl(ControlsList, "theme", "I.Contrast", Loc.T("Тёмная тема"), () => { App.Controls.ToggleTheme(); RefreshControls(); return Task.CompletedTask; }, "ms-settings:colors");
        AddCtl(ControlsList, "mic", "I.Mic", Loc.T("Микрофон"), () => { App.Controls.ToggleMic(); RefreshControls(); return Task.CompletedTask; }, "ms-settings:sound");
        AddCtl(ControlsList, "night", "I.Night", Loc.T("Ночной свет"), () => { var on = !SettingsStore.Current.NightOn; SettingsStore.Update(s => s.NightOn = on); App.Gamma.SetNight(on, SettingsStore.Current.NightStrength); RefreshControls(); return Task.CompletedTask; }, "ms-settings:nightlight");
        BuildNightSlider();
        // divider between the toggles and the recycle bin, same style as the column dividers
        ControlsList.Children.Add(new Border { Height = 1, Margin = new Thickness(8, 6, 8, 6), Background = (Brush)FindResource("LineBrush") });
        AddCtl(ControlsList, "bin", "I.Trash", Loc.T("Корзина"), () => { RecycleService.Open(); return Task.CompletedTask; }, null);
        AddCtl(ControlsList, "bin-empty", "I.Trash", Loc.T("Очистить корзину"), EmptyBinAsync, null);
        RefreshControls();
    }

    // Night light strength slider: visible only while night light is on
    private FrameworkElement? _nightRow;
    private Slider? _nightSlider;
    private TextBlock? _nightValue;
    private readonly System.Windows.Threading.DispatcherTimer _nightApply = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private bool _binArmed;

    /// <summary>Emptying the recycle bin requires a second click.</summary>
    private async Task EmptyBinAsync()
    {
        if (!_binArmed)
        {
            _binArmed = true;
            SetCtl("bin-empty", Loc.T("Нажмите ещё раз"), true);
            await Task.Delay(4000);
            if (_binArmed) { _binArmed = false; RefreshControls(); }
            return;
        }
        _binArmed = false;
        SetCtl("bin-empty", Loc.T("Очищаю…"), false);
        await Task.Run(RecycleService.Empty);
        RefreshControls();
    }

    private void BuildNightSlider()
    {
        var g = new Grid { Margin = new Thickness(34, -2, 8, 8), Visibility = Visibility.Collapsed };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        var s = new Slider { Minimum = 0, Maximum = 100 };
        s.SetResourceReference(StyleProperty, "ThinSlider");
        var v = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        v.SetResourceReference(StyleProperty, "Caption");
        Grid.SetColumn(v, 1);
        g.Children.Add(s);
        g.Children.Add(v);
        s.ValueChanged += (_, e) =>
        {
            v.Text = $"{Math.Round(e.NewValue)}%";
            if (s.IsMouseCaptureWithin || s.IsMouseOver) { App.Gamma.SetNight(true, (int)Math.Round(e.NewValue)); _nightApply.Stop(); _nightApply.Start(); }
        };
        _nightApply.Tick += (_, _) =>
        {
            _nightApply.Stop();
            var p = (int)Math.Round(s.Value);
            App.Gamma.SetNight(true, p);
            SettingsStore.Update(st => st.NightStrength = p);
        };
        // row right below "Night light"
        var idx = ControlsList.Children.IndexOf(_ctl["night"].Button);
        ControlsList.Children.Insert(idx + 1, g);
        _nightRow = g;
        _nightSlider = s;
        _nightValue = v;
    }

    private void UpdateNightSlider(bool on)
    {
        if (_nightRow == null || _nightSlider == null) return;
        _nightRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on && !_nightSlider.IsMouseCaptureWithin)
        {
            var p = SettingsStore.Current.NightStrength;
            _nightSlider.Value = p;
            _nightValue!.Text = $"{p}%";
        }
    }

    private CtlRow AddCtl(Panel host, string key, string icon, string name, Func<Task> click, string? settingsUri)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ic = new Glyph { Data = Geo(icon), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = name, Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var state = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 96 };
        state.SetResourceReference(StyleProperty, "Caption");
        Grid.SetColumn(label, 1);
        Grid.SetColumn(state, 2);
        g.Children.Add(ic);
        g.Children.Add(label);
        g.Children.Add(state);
        var b = new Button
        {
            Content = g,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 2),
        };
        b.SetResourceReference(StyleProperty, "FlatButton");
        b.Click += async (_, _) => await click();
        if (settingsUri != null)
            b.MouseRightButtonUp += (_, e) => { SystemControls.OpenSettings(settingsUri); e.Handled = true; };
        host.Children.Add(b);
        var row = new CtlRow { Button = b, Icon = ic, State = state };
        _ctl[key] = row;
        return row;
    }

    private void SetCtl(string key, string state, bool on)
    {
        if (!_ctl.TryGetValue(key, out var r)) return;
        r.State.Text = state;
        r.State.SetResourceReference(TextBlock.ForegroundProperty, on ? "AccentBrush" : "MutedBrush");
        r.Icon.SetResourceReference(Glyph.StrokeProperty, on ? "AccentBrush" : "TextBrush");
    }

    private void RefreshControls()
    {
        if (_ctl.Count == 0) return;
        var c = App.Controls;
        if (!c.RadiosReady) SetCtl("wifi", "…", false);
        else if (c.HasWifi) SetCtl("wifi", c.WifiOn ? c.WifiName ?? Loc.T("Вкл") : Loc.T("Выкл"), c.WifiOn);
        else SetCtl("wifi", c.WiredConnected ? Loc.T("Кабель") : Loc.T("Нет сети"), false);

        if (!c.RadiosReady) SetCtl("bt", "…", false);
        else if (c.HasBluetooth) SetCtl("bt", c.BluetoothOn ? Loc.T("Вкл") : Loc.T("Выкл"), c.BluetoothOn);
        else SetCtl("bt", Loc.T("Нет адаптера"), false);

        SetCtl("theme", c.DarkTheme ? Loc.T("Вкл") : Loc.T("Выкл"), c.DarkTheme);
        var mic = c.MicMuted;
        SetCtl("mic", mic == null ? Loc.T("Нет") : mic.Value ? Loc.T("Выкл") : Loc.T("Вкл"), mic == false);
        var (binCount, binBytes) = RecycleService.Query();
        SetCtl("bin", binCount == 0 ? Loc.T("Пусто") : $"{binCount} · {RecycleService.FormatSize(binBytes)}", false);
        if (!_binArmed) SetCtl("bin-empty", "", false);
        var night = SettingsStore.Current.NightOn;
        SetCtl("night", night ? Loc.T("Вкл") : Loc.T("Выкл"), night);
        UpdateNightSlider(night);
    }

    private void ShowPower(bool show) { }

    // ───────────────────────── Light: PC lighting ─

    private static readonly string[] RgbPalette =
    {
        "#FFD6A0", "#FFFFFF", "#FF2A1A", "#FF7A00", "#FFC400", "#2BD96B", "#00D5FF", "#2F5BFF", "#9B3BFF", "#FF3FA4",
    };

    private bool _updatingRgb;

    private async Task LoadLightAsync()
    {
        RgbOffline.Visibility = Visibility.Collapsed;
        RgbPanel.Visibility = Visibility.Collapsed;
        RgbSkel.Visibility = Visibility.Visible;
        MonSkel.Visibility = Visibility.Visible;
        MonList.Children.Clear();

        var monitorsTask = App.Monitors.RefreshAsync();
        var ok = await App.Rgb.ConnectAsync();
        await monitorsTask; // monitor names are needed for the screen picker
        RgbSkel.Visibility = Visibility.Collapsed;
        if (ok) BuildRgb();
        else ShowRgbOffline();

        await monitorsTask;
        MonSkel.Visibility = Visibility.Collapsed;
        BuildMonitors();
    }

    private void ShowRgbOffline()
    {
        RgbOffline.Visibility = Visibility.Visible;
        var exe = RgbService.FindOpenRgbExe();
        RgbLaunch.Visibility = exe != null ? Visibility.Visible : Visibility.Collapsed;
        RgbOfflineText.Text = exe != null
            ? Loc.T("OpenRGB установлен, но не запущен. Запустите его, и остров подключится.")
            : Loc.T("Подсветкой управляет бесплатная программа OpenRGB. Установите её с openrgb.org, один раз запустите от администратора, чтобы она нашла плату MSI, и включите SDK Server. MSI Center при этом нужно закрыть.");
    }

    private void BuildRgb()
    {
        var s = SettingsStore.Current;
        RgbPanel.Visibility = Visibility.Visible;
        _updatingRgb = true;
        RgbPower.Content = s.RgbOn ? Loc.T("Выключить") : Loc.T("Включить");
        RgbBright.Value = s.RgbBrightness;
        RgbHex.Text = s.RgbColor;
        _updatingRgb = false;
        RgbBrightText.Text = $"{s.RgbBrightness}%";

        RgbSwatches.Children.Clear();
        // "Off" turns lighting off completely; "Screen" follows the screen color
        RgbSwatches.Children.Add(ModeSwatch("I.Off", Loc.T("Выключить подсветку"), !s.RgbOn, async () =>
        {
            SettingsStore.Update(st => { st.RgbOn = false; st.RgbScreen = false; st.RgbMusic = false; });
            BuildRgb();
            await ApplyRgbAsync();
        }));
        RgbSwatches.Children.Add(ModeSwatch("I.Monitor", Loc.T("Повторять цвет экрана"), s.RgbOn && s.RgbScreen, async () =>
        {
            SettingsStore.Update(st => { st.RgbOn = true; st.RgbScreen = true; st.RgbMusic = false; });
            BuildRgb();
            await ApplyRgbAsync();
        }));
        RgbSwatches.Children.Add(ModeSwatch("I.Music", "Пульсировать под музыку", s.RgbOn && s.RgbMusic, async () =>
        {
            SettingsStore.Update(st => { st.RgbOn = true; st.RgbMusic = !st.RgbMusic; st.RgbScreen = false; });
            BuildRgb();
            await ApplyRgbAsync();
        }));
        foreach (var hex in RgbPalette.Prepend(s.Accent).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var c = ThemeManager.ParseColor(hex) ?? Colors.White;
            var sw = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(c),
                BorderThickness = new Thickness(2),
            };
            if (s.RgbOn && !s.RgbScreen && string.Equals(hex, s.RgbColor, StringComparison.OrdinalIgnoreCase))
                sw.SetResourceReference(Border.BorderBrushProperty, "TextBrush");
            else sw.BorderBrush = Brushes.Transparent;
            var b = new Button { Content = sw, Padding = new Thickness(3), Margin = new Thickness(0, 0, 2, 2), ToolTip = hex };
            b.SetResourceReference(StyleProperty, "FlatButton");
            var captured = hex;
            b.Click += async (_, _) => await SetRgbColor(captured);
            RgbSwatches.Children.Add(b);
        }

        BuildScreenPick();

        RgbDevices.Children.Clear();
        if (App.Rgb.Devices.Count == 0)
        {
            var none = new TextBlock { Text = Loc.T("OpenRGB не нашёл устройств. Запустите его один раз от администратора."), TextWrapping = TextWrapping.Wrap };
            none.SetResourceReference(StyleProperty, "Muted");
            RgbDevices.Children.Add(none);
            return;
        }
        foreach (var d in App.Rgb.Devices)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = d.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            var sub = new TextBlock { Text = $"{DeviceType(d.Type)} · {d.LedCount} LED" };
            sub.SetResourceReference(StyleProperty, "Caption");
            info.Children.Add(sub);
            var tg = new ToggleButton { IsChecked = !s.RgbExcluded.Contains(d.Name), VerticalAlignment = VerticalAlignment.Center };
            tg.SetResourceReference(StyleProperty, "OnOff");
            var name = d.Name;
            tg.Click += async (_, _) =>
            {
                var on = tg.IsChecked == true;
                SettingsStore.Update(st =>
                {
                    st.RgbExcluded.Remove(name);
                    if (!on) st.RgbExcluded.Add(name);
                });
                await ApplyRgbAsync();
            };
            Grid.SetColumn(tg, 1);
            g.Children.Add(info);
            g.Children.Add(tg);
            RgbDevices.Children.Add(g);
        }
    }

    private static string DeviceType(string t) => t switch
    {
        "Motherboard" => Loc.T("Плата"),
        "Dram" => Loc.T("Память"),
        "Gpu" => Loc.T("Видеокарта"),
        "Cooler" => Loc.T("Охлаждение"),
        "LedStrip" => Loc.T("Лента"),
        "Keyboard" => Loc.T("Клавиатура"),
        "Mouse" => Loc.T("Мышь"),
        "Headset" => Loc.T("Гарнитура"),
        _ => Loc.T("Устройство"),
    };

    /// <summary>Monitor picker for Screen mode.</summary>
    private void BuildScreenPick()
    {
        var s = SettingsStore.Current;
        var mons = App.Monitors.Monitors.GroupBy(m => m.Device).Select(g => g.First()).ToList();
        RgbScreenRow.Visibility = s.RgbOn && s.RgbScreen && mons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RgbScreenPick.Children.Clear();
        var current = string.IsNullOrEmpty(s.RgbScreenDevice)
            ? mons.FirstOrDefault(m => m.IsPrimary)?.Device ?? mons.FirstOrDefault()?.Device
            : s.RgbScreenDevice;
        foreach (var m in mons)
        {
            var rb = new RadioButton { Content = new TextBlock { Text = m.Name }, GroupName = "rgbscreen", IsChecked = m.Device == current, Tag = m.Device };
            rb.SetResourceReference(StyleProperty, "TabButton");
            rb.Checked += (_, _) => SettingsStore.Update(st => st.RgbScreenDevice = (string)rb.Tag);
            RgbScreenPick.Children.Add(rb);
        }
    }

    private Button ModeSwatch(string icon, string tip, bool selected, Func<Task> click)
    {
        var sw = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(2),
            BorderThickness = new Thickness(2),
            Child = new Glyph { Data = Geo(icon), Width = 14, Height = 14 },
        };
        sw.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        if (selected) sw.SetResourceReference(Border.BorderBrushProperty, "TextBrush");
        else sw.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        var b = new Button { Content = sw, Padding = new Thickness(3), Margin = new Thickness(0, 0, 2, 2), ToolTip = tip };
        b.SetResourceReference(StyleProperty, "FlatButton");
        b.Click += async (_, _) => await click();
        return b;
    }

    private async Task SetRgbColor(string hex)
    {
        SettingsStore.Update(s => { s.RgbColor = hex; s.RgbOn = true; s.RgbScreen = false; });
        BuildRgb();
        await ApplyRgbAsync();
    }

    public async Task ApplyRgbAsync()
    {
        if (!App.Rgb.Connected) return;
        var s = SettingsStore.Current;
        App.Rgb.StopScreenSync();
        if (s.RgbOn && s.RgbMusic)
        {
            var ids = App.Rgb.Devices.Where(d => !s.RgbExcluded.Contains(d.Name)).Select(d => d.Index).ToList();
            var excluded = App.Rgb.Devices.Where(d => s.RgbExcluded.Contains(d.Name)).Select(d => d.Index).ToList();
            if (excluded.Count > 0) await App.Rgb.SetColorAsync(excluded, 0, 0, 0);
            var mc = ThemeManager.ParseColor(s.RgbColor) ?? Colors.White;
            App.Rgb.StartMusicSync(ids, Math.Clamp(s.RgbBrightness, 0, 100) / 100.0, mc.R, mc.G, mc.B);
            return;
        }
        if (s.RgbOn && s.RgbScreen)
        {
            var ids = App.Rgb.Devices.Where(d => !s.RgbExcluded.Contains(d.Name)).Select(d => d.Index).ToList();
            var excluded = App.Rgb.Devices.Where(d => s.RgbExcluded.Contains(d.Name)).Select(d => d.Index).ToList();
            if (excluded.Count > 0) await App.Rgb.SetColorAsync(excluded, 0, 0, 0);
            App.Rgb.StartScreenSync(ids, Math.Clamp(s.RgbBrightness, 0, 100) / 100.0, () => SettingsStore.Current.RgbScreenDevice);
            return;
        }
        var c = ThemeManager.ParseColor(s.RgbColor) ?? Colors.White;
        var k = s.RgbOn ? Math.Clamp(s.RgbBrightness, 0, 100) / 100.0 : 0;
        byte R(byte v) => (byte)Math.Round(v * k);
        var on = App.Rgb.Devices.Where(d => !s.RgbExcluded.Contains(d.Name)).Select(d => d.Index).ToList();
        var off = App.Rgb.Devices.Where(d => s.RgbExcluded.Contains(d.Name)).Select(d => d.Index).ToList();
        await App.Rgb.SetColorAsync(on, R(c.R), R(c.G), R(c.B));
        if (off.Count > 0) await App.Rgb.SetColorAsync(off, 0, 0, 0);
    }

    private async void RgbLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (!RgbService.LaunchOpenRgb()) return;
        RgbOfflineText.Text = Loc.T("Запускаю OpenRGB…");
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(1000);
            if (await App.Rgb.ConnectAsync())
            {
                RgbOffline.Visibility = Visibility.Collapsed;
                BuildRgb();
                return;
            }
        }
        ShowRgbOffline();
        RgbOfflineText.Text += Loc.T(" Если окно OpenRGB открылось, включите в нём SDK Server.");
    }

    private async void RgbRetry_Click(object sender, RoutedEventArgs e) => await LoadLightAsync();

    private async void RgbHex_Apply(object sender, RoutedEventArgs e)
    {
        var c = ThemeManager.ParseColor(RgbHex.Text);
        if (c == null) { RgbHex.Text = SettingsStore.Current.RgbColor; return; }
        await SetRgbColor($"#{c.Value.R:X2}{c.Value.G:X2}{c.Value.B:X2}");
    }

    /// <summary>A full HEX value was typed: apply immediately, no button needed.</summary>
    private async void RgbHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingRgb || !RgbHex.IsKeyboardFocused) return;
        var c = ThemeManager.ParseColor(RgbHex.Text);
        if (c == null) return;
        var hex = $"#{c.Value.R:X2}{c.Value.G:X2}{c.Value.B:X2}";
        if (string.Equals(hex, SettingsStore.Current.RgbColor, StringComparison.OrdinalIgnoreCase) && !SettingsStore.Current.RgbScreen) return;
        SettingsStore.Update(s => { s.RgbColor = hex; s.RgbOn = true; s.RgbScreen = false; });
        await ApplyRgbAsync();
    }

    private void RgbHex_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) RgbHex_Apply(sender, e);
    }

    private async void RgbPower_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Update(s => s.RgbOn = !s.RgbOn);
        RgbPower.Content = SettingsStore.Current.RgbOn ? Loc.T("Выключить") : Loc.T("Включить");
        BuildRgb();
        await ApplyRgbAsync();
    }

    private void RgbBright_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingRgb || !IsLoaded) return;
        RgbBrightText.Text = $"{Math.Round(e.NewValue)}%";
    }

    private async void RgbBright_Commit(object sender, MouseButtonEventArgs e)
    {
        var v = (int)Math.Round(RgbBright.Value);
        SettingsStore.Update(s => s.RgbBrightness = v);
        await ApplyRgbAsync();
    }

    // ───────────────────────── Light: monitor brightness ─────────────────────────
    // One slider per monitor, 0-100%: the upper 70% drive the monitor backlight (DDC/CI),
    // the lower 30% dim the picture further via the gamma ramp (below the monitor minimum).

    private const double HwPart = 30;
    private readonly List<(MonitorInfo Info, Slider Slider, TextBlock Value)> _monRows = new();

    private static int LevelOf(MonitorInfo m)
    {
        var dim = App.Gamma.GetDim(m.Device);
        var min = App.Gamma.MinDim;
        if (dim < 0.999) return (int)Math.Round((dim - min) / (1 - min) * HwPart);
        return m.Supported ? (int)Math.Round(HwPart + m.Percent * (100 - HwPart) / 100) : 100;
    }

    private static void SetLevel(MonitorInfo m, int level)
    {
        var min = App.Gamma.MinDim;
        if (!m.Supported)
        {
            // no DDC/CI: the whole slider range only dims the picture
            App.Gamma.SetDim(m.Device, min + (1 - min) * level / 100.0);
        }
        else if (level >= HwPart)
        {
            App.Gamma.SetDim(m.Device, 1);
            App.Monitors.SetPercent(m, (int)Math.Round((level - HwPart) / (100 - HwPart) * 100));
        }
        else
        {
            App.Monitors.SetPercent(m, 0);
            App.Gamma.SetDim(m.Device, min + (1 - min) * level / HwPart);
        }
        var d = App.Gamma.GetDim(m.Device);
        SettingsStore.Update(s => s.MonitorDim[m.Device] = d);
    }

    private void BuildMonitors()
    {
        MonList.Children.Clear();
        _monRows.Clear();
        var mons = App.Monitors.Monitors;
        if (mons.Count == 0)
        {
            var t = new TextBlock { Text = Loc.T("Мониторы не найдены.") };
            t.SetResourceReference(StyleProperty, "Muted");
            MonList.Children.Add(t);
            return;
        }
        if (mons.Count >= 2)
        {
            var all = MonitorRow(Loc.T("Все мониторы"), (int)mons.Average(LevelOf), true, null, v =>
            {
                foreach (var r in _monRows)
                {
                    SetLevel(r.Info, v);
                    r.Slider.Value = v;
                }
            }, out _, out _);
            MonList.Children.Add(all);
            MonList.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 4, 0, 12), Background = (Brush)FindResource("LineBrush") });
        }
        foreach (var m in mons)
        {
            var info = m;
            var hint = m.Supported ? null : Loc.T("Нет DDC/CI: меняется только яркость картинки");
            var row = MonitorRow(m.Name, LevelOf(m), false, hint, v => SetLevel(info, v), out var slider, out var value);
            _monRows.Add((m, slider, value));
            MonList.Children.Add(row);
        }
    }

    private FrameworkElement MonitorRow(string name, int level, bool bold, string? hint, Action<int> set, out Slider slider, out TextBlock value)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var head = new Grid();
        head.Children.Add(new TextBlock { Text = name, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 44, 0) });
        var val = new TextBlock { Text = $"{level}%", HorizontalAlignment = HorizontalAlignment.Right };
        val.SetResourceReference(StyleProperty, "Caption");
        head.Children.Add(val);
        sp.Children.Add(head);
        if (hint != null)
        {
            var h = new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap };
            h.SetResourceReference(StyleProperty, "Caption");
            sp.Children.Add(h);
        }
        var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new Glyph { Data = Geo("I.Sun"), VerticalAlignment = VerticalAlignment.Center });
        var s = new Slider { Minimum = 0, Maximum = 100, Value = level, Margin = new Thickness(10, 0, 0, 0) };
        s.SetResourceReference(StyleProperty, "ThinSlider");
        s.ValueChanged += (_, e) =>
        {
            var v = (int)Math.Round(e.NewValue);
            val.Text = $"{v}%";
            if (s.IsMouseCaptured) set(v);
        };
        Grid.SetColumn(s, 1);
        g.Children.Add(s);
        sp.Children.Add(g);
        slider = s;
        value = val;
        return sp;
    }
}