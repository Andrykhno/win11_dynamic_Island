using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Controls;

namespace Win11DynamicIsland.Ui;

/// <summary>Outline icon on a 24x24 grid; the stroke is always 1.5 px on screen.</summary>
public sealed class Glyph : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(Geometry), typeof(Glyph),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(Glyph),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public Geometry? Data { get => (Geometry?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    public Glyph()
    {
        Width = 16;
        Height = 16;
        SetResourceReference(StrokeProperty, "TextBrush");
    }

    protected override void OnRender(DrawingContext dc)
    {
        var data = Data;
        if (data == null) return;
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var s = size / 24.0;
        dc.PushTransform(new TranslateTransform((ActualWidth - size) / 2, (ActualHeight - size) / 2));
        dc.PushTransform(new ScaleTransform(s, s));
        var pen = new Pen(Stroke, 1.5 / s)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        dc.DrawGeometry(null, pen, data);
        dc.Pop();
        dc.Pop();
    }
}

/// <summary>Smooth animated ScrollViewer scrolling.</summary>
public static class ScrollAnim
{
    public static readonly DependencyProperty OffsetProperty = DependencyProperty.RegisterAttached(
        "Offset", typeof(double), typeof(ScrollAnim),
        new PropertyMetadata(0.0, (d, e) => ((ScrollViewer)d).ScrollToVerticalOffset((double)e.NewValue)));

    public static void To(ScrollViewer sv, double offset, int ms)
    {
        offset = Math.Max(0, Math.Min(offset, sv.ScrollableHeight));
        sv.BeginAnimation(OffsetProperty, null);
        sv.SetValue(OffsetProperty, sv.VerticalOffset);
        if (ms <= 0)
        {
            sv.ScrollToVerticalOffset(offset);
            return;
        }
        var a = new DoubleAnimation(offset, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        sv.BeginAnimation(OffsetProperty, a);
    }
}
