using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Win11DynamicIsland.Ui;

/// <summary>
/// Proper slider behavior: press anywhere on the track and the thumb jumps there and can be dragged
/// while the button is held, even if the cursor leaves the track vertically.
/// </summary>
public static class SliderDrag
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SliderDrag), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool v) => d.SetValue(EnabledProperty, v);

    /// <summary>The slider is being dragged with the mouse.</summary>
    public static bool IsDragging(Slider s) => s.IsMouseCaptured;

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider s) return;
        if ((bool)e.NewValue)
        {
            s.PreviewMouseLeftButtonDown += Down;
            s.PreviewMouseMove += Move;
            s.PreviewMouseLeftButtonUp += Up;
            s.LostMouseCapture += Lost;
        }
        else
        {
            s.PreviewMouseLeftButtonDown -= Down;
            s.PreviewMouseMove -= Move;
            s.PreviewMouseLeftButtonUp -= Up;
            s.LostMouseCapture -= Lost;
        }
    }

    private static void Down(object sender, MouseButtonEventArgs e)
    {
        var s = (Slider)sender;
        if (!s.IsEnabled) return;
        s.CaptureMouse();
        SetFromMouse(s, e);
        e.Handled = true; // handle track and thumb ourselves, no click "jumps"
    }

    private static void Move(object sender, MouseEventArgs e)
    {
        var s = (Slider)sender;
        if (s.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) SetFromMouse(s, e);
    }

    private static void Up(object sender, MouseButtonEventArgs e)
    {
        var s = (Slider)sender;
        if (!s.IsMouseCaptured) return;
        SetFromMouse(s, e);
        // Do not set Handled: per-slider "released" handlers must still run
        s.Dispatcher.BeginInvoke(() => s.ReleaseMouseCapture());
    }

    private static void Lost(object sender, MouseEventArgs e) { }

    private static void SetFromMouse(Slider s, MouseEventArgs e)
    {
        if (s.Template?.FindName("PART_Track", s) is not Track track || track.ActualWidth <= 0) return;
        var thumb = track.Thumb?.ActualWidth ?? 0;
        var x = e.GetPosition(track).X;
        var ratio = Math.Clamp((x - thumb / 2) / Math.Max(1, track.ActualWidth - thumb), 0, 1);
        s.Value = s.Minimum + ratio * (s.Maximum - s.Minimum);
    }
}
