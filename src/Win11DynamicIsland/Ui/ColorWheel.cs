using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Win11DynamicIsland.Ui;

/// <summary>
/// Hue and saturation wheel: hue goes around, saturation grows from the white center to the rim.
/// Brightness is a separate slider. Press anywhere and drag; leaving the circle sticks to the rim.
/// </summary>
public sealed class ColorWheel : FrameworkElement
{
    private const int Pixels = 440; // twice the usual on-screen size, so it stays smooth on scaled displays
    private static BitmapSource? _wheel;

    private double _hue;
    private double _saturation;

    /// <summary>The color changed while dragging.</summary>
    public event Action<Color>? Picking;
    /// <summary>The mouse was released: this is the final color.</summary>
    public event Action<Color>? Picked;

    /// <summary>Off for the small swatch, where the marker would cover everything.</summary>
    public bool ShowMarker { get; set; } = true;

    public ColorWheel() => Cursor = Cursors.Cross;

    public Color Color => FromHsv(_hue, _saturation);

    /// <summary>Move the marker to a color without raising events.</summary>
    public void SetColor(Color c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B)), d = max - min;
        _saturation = max <= 0 ? 0 : d / max;
        if (d > 0)
        {
            var h = max == c.R ? (c.G - c.B) / d : max == c.G ? 2 + (c.B - c.R) / d : 4 + (c.R - c.G) / d;
            _hue = (h * 60 + 360) % 360;
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawImage(_wheel ??= Build(), new Rect(center.X - size / 2, center.Y - size / 2, size, size));

        if (!ShowMarker) return;
        var angle = _hue * Math.PI / 180;
        var reach = size / 2 * _saturation;
        var p = new Point(center.X + Math.Cos(angle) * reach, center.Y - Math.Sin(angle) * reach);
        // The dark outer ring keeps the marker visible on white, the light one on dark colors
        dc.DrawEllipse(null, new Pen(Brushes.Black, 1.5), p, 9, 9);
        dc.DrawEllipse(new SolidColorBrush(Color), new Pen(Brushes.White, 2), p, 7.5, 7.5);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        var p = e.GetPosition(this);
        if ((p - new Point(ActualWidth / 2, ActualHeight / 2)).Length > size / 2 + 6) return; // a corner, not the wheel
        CaptureMouse();
        Pick(p);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) Pick(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        Picked?.Invoke(Color);
        e.Handled = true;
    }

    private void Pick(Point p)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        double x = p.X - ActualWidth / 2, y = ActualHeight / 2 - p.Y;
        _saturation = Math.Min(1, Math.Sqrt(x * x + y * y) / (size / 2));
        _hue = (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
        InvalidateVisual();
        Picking?.Invoke(Color);
    }

    private static BitmapSource Build()
    {
        var data = new byte[Pixels * Pixels * 4];
        const double radius = Pixels / 2.0;
        for (var y = 0; y < Pixels; y++)
        for (var x = 0; x < Pixels; x++)
        {
            double dx = x + 0.5 - radius, dy = radius - y - 0.5;
            var distance = Math.Sqrt(dx * dx + dy * dy);
            var alpha = Math.Clamp(radius - distance, 0, 1); // smooth rim
            if (alpha <= 0) continue;
            var c = FromHsv((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, Math.Min(1, distance / radius));
            var i = (y * Pixels + x) * 4;
            data[i] = (byte)(c.B * alpha);
            data[i + 1] = (byte)(c.G * alpha);
            data[i + 2] = (byte)(c.R * alpha);
            data[i + 3] = (byte)(255 * alpha);
        }
        var bitmap = BitmapSource.Create(Pixels, Pixels, 96, 96, PixelFormats.Pbgra32, null, data, Pixels * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static Color FromHsv(double hue, double saturation)
    {
        byte Channel(double n)
        {
            var k = (n + hue / 60) % 6;
            return (byte)Math.Round(255 * (1 - saturation * Math.Clamp(Math.Min(k, 4 - k), 0, 1)));
        }
        return Color.FromRgb(Channel(5), Channel(3), Channel(1));
    }
}