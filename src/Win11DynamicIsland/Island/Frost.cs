using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Win11DynamicIsland.Island;

/// <summary>
/// Матовое стекло без отдельных окон: остров снимает экран под собой (сам себя он на снимках
/// не видит — окно исключено из захвата), уменьшает картинку в 8 раз, размывает её и рисует
/// внутри своей формы. Поэтому размытие всегда совпадает с капсулой и есть с первого кадра.
/// </summary>
internal sealed class Frost
{
    public const int Down = 8;
    /// <summary>Средняя яркость стекла (0–255). Чем меньше, тем темнее и читаемее.</summary>
    public const double TargetLuma = 72;
    private int[] _px = Array.Empty<int>();
    private int[] _tmp = Array.Empty<int>();
    private int _bw, _bh;
    private long _hash;

    public WriteableBitmap? Bitmap { get; private set; }

    /// <summary>Убрать окно из любых снимков экрана (в том числе из нашего). Нужна Windows 10 2004+.</summary>
    public static bool ExcludeFromCapture(IntPtr hwnd) => SetWindowDisplayAffinity(hwnd, 0x11 /* WDA_EXCLUDEFROMCAPTURE */);

    public static void IncludeInCapture(IntPtr hwnd) => SetWindowDisplayAffinity(hwnd, 0);

    /// <summary>Снять область экрана (физические пиксели). true — картинка изменилась.</summary>
    public bool CaptureScreen(int x, int y, int w, int h)
    {
        var bw = Math.Max(4, w / Down);
        var bh = Math.Max(4, h / Down);
        Ensure(bw, bh);

        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var bi = new BITMAPINFO
        {
            biSize = Marshal.SizeOf<BITMAPINFO>(),
            biWidth = bw,
            biHeight = -bh, // сверху вниз
            biPlanes = 1,
            biBitCount = 32,
        };
        var dib = CreateDIBSection(mem, ref bi, 0, out var bits, IntPtr.Zero, 0);
        var old = SelectObject(mem, dib);
        try
        {
            SetStretchBltMode(mem, 4 /* HALFTONE: честное усреднение */);
            SetBrushOrgEx(mem, 0, 0, IntPtr.Zero);
            if (!StretchBlt(mem, 0, 0, bw, bh, screen, x, y, w, h, 0x00CC0020 /* SRCCOPY */ | 0x40000000 /* CAPTUREBLT */))
                return false;
            Marshal.Copy(bits, _px, 0, bw * bh);
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(dib);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
        return Finish();
    }

    /// <summary>То же из готовой картинки (режим --snapshot).</summary>
    public bool CaptureImage(BitmapSource src, Int32Rect rect)
    {
        var bw = Math.Max(4, rect.Width / Down);
        var bh = Math.Max(4, rect.Height / Down);
        Ensure(bw, bh);
        var crop = new CroppedBitmap(new FormatConvertedBitmap(src, PixelFormats.Bgr32, null, 0), rect);
        var small = new TransformedBitmap(crop, new ScaleTransform((double)bw / rect.Width, (double)bh / rect.Height));
        var tmp = new int[small.PixelWidth * small.PixelHeight];
        small.CopyPixels(tmp, small.PixelWidth * 4, 0);
        for (var yy = 0; yy < bh; yy++)
            for (var xx = 0; xx < bw; xx++)
                _px[yy * bw + xx] = tmp[Math.Min(yy, small.PixelHeight - 1) * small.PixelWidth + Math.Min(xx, small.PixelWidth - 1)];
        return Finish();
    }

    private void Ensure(int bw, int bh)
    {
        if (bw == _bw && bh == _bh) return;
        _bw = bw;
        _bh = bh;
        _px = new int[bw * bh];
        _tmp = new int[bw * bh];
        Bitmap = null;
        _hash = 0;
    }

    private bool Finish()
    {
        // Две пары проходов коробчатого размытия ≈ гауссово, радиус ~16 px на экране
        for (var pass = 0; pass < 2; pass++)
        {
            BoxBlur(_px, _tmp, _bw, _bh, 2, horizontal: true);
            BoxBlur(_tmp, _px, _bw, _bh, 2, horizontal: false);
        }
        // Дымчатое стекло: под любым фоном средняя яркость приводится к одной тёмной глубине.
        // Светлый фон сильно затемняется (без мутной серой плашки), тёмный почти не меняется.
        double sum = 0;
        foreach (var c in _px) sum += 0.299 * ((c >> 16) & 255) + 0.587 * ((c >> 8) & 255) + 0.114 * (c & 255);
        var mean = sum / Math.Max(1, _px.Length);
        // Без автозатемнения: стекло как раньше, только лёгкое приглушение (как при ползунке 45 %)
        // Как акрил Windows: фон приглушается сильнее и сжимается к тёмной середине, поэтому стекло матовое и на светлом фоне
        var k = 0.5;
        long hash = 17;
        for (var i = 0; i < _px.Length; i++)
        {
            var c = _px[i];
            double r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
            var l = 0.299 * r + 0.587 * g + 0.114 * b;
            // размытие сереет цвета: возвращаем насыщенность, затем затемняем
            r = (l + (r - l) * 1.4) * k + 8;
            g = (l + (g - l) * 1.4) * k + 8;
            b = (l + (b - l) * 1.4) * k + 8;
            var v = (255 << 24) | (Clamp(r) << 16) | (Clamp(g) << 8) | Clamp(b);
            _px[i] = v;
            hash = hash * 31 + (v & 0xF0F0F0); // мелкий шум не считаем изменением
        }
        if (Bitmap != null && hash == _hash) return false;
        _hash = hash;
        Bitmap ??= new WriteableBitmap(_bw, _bh, 96, 96, PixelFormats.Bgr32, null);
        Bitmap.WritePixels(new Int32Rect(0, 0, _bw, _bh), _px, _bw * 4, 0);
        return true;
    }

    private static int Clamp(double v) => v < 0 ? 0 : v > 255 ? 255 : (int)v;

    private static void BoxBlur(int[] src, int[] dst, int w, int h, int r, bool horizontal)
    {
        var outer = horizontal ? h : w;
        var inner = horizontal ? w : h;
        var div = 2 * r + 1;
        for (var o = 0; o < outer; o++)
        {
            for (var i = 0; i < inner; i++)
            {
                int sr = 0, sg = 0, sb = 0;
                for (var k = -r; k <= r; k++)
                {
                    var j = Math.Clamp(i + k, 0, inner - 1);
                    var c = horizontal ? src[o * w + j] : src[j * w + o];
                    sr += (c >> 16) & 255;
                    sg += (c >> 8) & 255;
                    sb += c & 255;
                }
                var idx = horizontal ? o * w + i : i * w + o;
                dst[idx] = (255 << 24) | ((sr / div) << 16) | ((sg / div) << 8) | (sb / div);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize; public int biWidth; public int biHeight; public short biPlanes; public short biBitCount;
        public int biCompression; public int biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter;
        public int biClrUsed; public int biClrImportant; public int bmiColors;
    }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dst, int dx, int dy, int dw, int dh, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
}
