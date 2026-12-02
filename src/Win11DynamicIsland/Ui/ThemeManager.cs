using System.Windows;
using System.Windows.Media;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Ui;

public static class ThemeManager
{
    public static readonly (string Name, string Hex)[] Accents =
    {
        ("Янтарь", "#E8A33D"),
        ("Киноварь", "#E2553A"),
        ("Ультрамарин", "#3A5BD9"),
        ("Оливковый", "#8A9A3B"),
    };

    public static bool ReduceMotion => !SystemParameters.ClientAreaAnimation;

    public static void Apply(AppSettings s)
    {
        var res = Application.Current.Resources;
        var accent = ParseColor(s.Accent) ?? Color.FromRgb(0xE8, 0xA3, 0x3D);
        res["AccentBrush"] = Frozen(accent);
        // Текст на акценте: тёмный на светлых акцентах, светлый на тёмных
        var lum = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255;
        res["OnAccentBrush"] = Frozen(lum > 0.5 ? Color.FromRgb(0x11, 0x12, 0x14) : Color.FromRgb(0xEC, 0xEA, 0xE6));

        var a = (byte)Math.Round(Math.Clamp(s.CapsuleOpacity, 0.5, 1.0) * 255);
        res["CapsuleBrush"] = Frozen(Color.FromArgb(a, 0x11, 0x12, 0x14));
    }

    public static Color? ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try
        {
            var h = hex.Trim();
            if (!h.StartsWith('#')) h = "#" + h;
            if (h.Length != 7) return null;
            return (Color)ColorConverter.ConvertFromString(h);
        }
        catch { return null; }
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
