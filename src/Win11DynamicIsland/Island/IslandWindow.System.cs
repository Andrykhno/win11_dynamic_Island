using Win11DynamicIsland.Ui;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Win11DynamicIsland.Services;

namespace Win11DynamicIsland.Island;

/// <summary>System tab: load and temperatures (instead of the laggy Alt+R overlay).</summary>
public partial class IslandWindow
{
    private readonly DispatcherTimer _sysTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Queue<double> _cpuHistory = new();
    private bool _sysInit;

    private void StartSystem()
    {
        if (!_sysInit)
        {
            _sysInit = true;
            _sysTimer.Tick += (_, _) => SystemTick();
            SysCpuName.Text = CpuName();
            SysCpuTemp.Text = Loc.T("нужны права администратора");
            SysCpuTemp.ToolTip = Loc.T("Windows не отдаёт температуру процессора обычным программам");
        }
        App.Stats.Sample(); // prime the counters; first numbers arrive after a second
        SystemTick();
        _sysTimer.Start();
    }

    private void SystemTick()
    {
        var s = App.Stats.Sample();
        if (s.Valid)
        {
            SysCpu.Text = $"{s.Cpu:0}%";
            _cpuHistory.Enqueue(s.Cpu);
            while (_cpuHistory.Count > 60) _cpuHistory.Dequeue();
            DrawCpuGraph();
        }
        var ru = Loc.Culture;
        SysRam.Text = $"{s.RamUsedGb.ToString("0.0", ru)} / {s.RamTotalGb:0}{Loc.T(" ГБ")}";
        if (s.RamTotalGb > 0 && SysRamBar.Parent is Border track)
            SysRamBar.Width = track.ActualWidth * Math.Clamp(s.RamUsedGb / s.RamTotalGb, 0, 1);

        var g = App.Gpu.Read();
        SysGpuName.Text = string.IsNullOrEmpty(g.Name) ? "" : g.Name;
        if (!g.Valid)
        {
            SysGpu.Text = "—";
            SysGpuTemp.Text = "";
            SysGpuGrid.Children.Clear();
            SysGpuMsg.Visibility = Visibility.Visible;
            SysGpuMsg.Text = Loc.T("Драйвер видеокарты не отдаёт датчики (нужна видеокарта AMD с драйвером Adrenalin).");
            return;
        }
        SysGpuMsg.Visibility = Visibility.Collapsed;
        SysGpu.Text = g.Load is { } l ? $"{l:0}%" : "—";
        SysGpuTemp.Text = g.Temp is { } t ? $"{t:0}°" : "";
        SysGpuGrid.Children.Clear();
        Stat(Loc.T("Хотспот"), g.Hotspot is { } h ? $"{h:0}°" : null);
        Stat(Loc.T("Память"), g.MemTemp is { } m ? $"{m:0}°" : null);
        Stat(Loc.T("Видеопамять"), g.VramUsedGb is { } u
            ? (g.VramTotalGb is { } vt ? $"{u.ToString("0.0", ru)} / {vt:0}{Loc.T(" ГБ")}" : $"{u.ToString("0.0", ru)}{Loc.T(" ГБ")}")
            : null);
        Stat(Loc.T("Мощность"), g.Power is { } p ? $"{p:0}{Loc.T(" Вт")}" : null);
        Stat(Loc.T("Вентилятор"), g.FanRpm is { } r ? (g.FanPct is { } fp ? $"{r:0}{Loc.T(" об/мин")} · {fp:0}%" : $"{r:0}{Loc.T(" об/мин")}") : null);
        Stat(Loc.T("Частота"), g.ClockMhz is { } c ? $"{c:0}{Loc.T(" МГц")}" : null);
    }

    private void Stat(string name, string? value)
    {
        if (value == null) return;
        var sp = new StackPanel { Margin = new Thickness(0, 0, 12, 12) };
        var n = new TextBlock { Text = name };
        n.SetResourceReference(StyleProperty, "Caption");
        sp.Children.Add(n);
        sp.Children.Add(new TextBlock { Text = value, FontSize = 15, Margin = new Thickness(0, 2, 0, 0) });
        SysGpuGrid.Children.Add(sp);
    }

    private void DrawCpuGraph()
    {
        var w = SysCpuGraph.ActualWidth;
        var h = SysCpuGraph.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var pts = new PointCollection();
        var arr = _cpuHistory.ToArray();
        var step = w / 59.0;
        var x0 = w - (arr.Length - 1) * step;
        for (var i = 0; i < arr.Length; i++)
            pts.Add(new Point(x0 + i * step, h - 1 - (h - 2) * Math.Clamp(arr[i], 0, 100) / 100));
        SysCpuLine.Points = pts;
    }

    private static string CpuName()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (k?.GetValue("ProcessorNameString") as string)?.Trim() ?? "";
        }
        catch { return ""; }
    }
}
