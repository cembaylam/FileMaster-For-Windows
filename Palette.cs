using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace FileMaster;

/// <summary>The macOS system colours (dark and light variants) used for row text, info columns, git marks and key chips, so
/// the Windows version reads the same as the Mac one. Static chrome colours live in MainWindow.xaml's theme dictionaries.</summary>
public sealed class Palette
{
    public required Brush Text, Text2, Text3, White, Blue, Teal, Green, Orange, Red, Yellow, Purple, Cyan, Indigo, Match;
    public required Color BlueC, TealC, GreenC, OrangeC, RedC, YellowC, PurpleC, CyanC, IndigoC;
    public bool IsDark { get; init; }

    private static SolidColorBrush B(Color c) => new(c);
    private static Color C(uint rgb) => ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public static readonly Palette Dark = Make(true);
    public static readonly Palette Light = Make(false);
    public static Palette For(ElementTheme theme) => theme == ElementTheme.Light ? Light : Dark;

    private static Palette Make(bool dark)
    {
        Color blue = C(dark ? 0x0A84FFu : 0x007AFFu), teal = C(dark ? 0x40C8E0u : 0x0E8FA6u), green = C(dark ? 0x32D74Bu : 0x1F9E36u),
            orange = C(dark ? 0xFF9F0Au : 0xD97A00u), red = C(dark ? 0xFF453Au : 0xE0352Bu), yellow = C(dark ? 0xFFD60Au : 0xB08900u),
            purple = C(dark ? 0xBF5AF2u : 0xA347D1u), cyan = C(dark ? 0x64D2FFu : 0x1E9AD6u), indigo = C(dark ? 0x5E5CE6u : 0x5856D6u);
        return new Palette
        {
            IsDark = dark,
            Text = B(C(dark ? 0xDFDFDFu : 0x1F1F1Fu)),
            Text2 = B(C(dark ? 0x98989Du : 0x6E6E73u)),
            Text3 = B(C(dark ? 0x636366u : 0xA1A1A6u)),
            White = B(Colors.White),
            Blue = B(blue), Teal = B(teal), Green = B(green), Orange = B(orange), Red = B(red), Yellow = B(yellow),
            Purple = B(purple), Cyan = B(cyan), Indigo = B(indigo),
            BlueC = blue, TealC = teal, GreenC = green, OrangeC = orange, RedC = red, YellowC = yellow, PurpleC = purple,
            CyanC = cyan, IndigoC = indigo,
            // Rider's search-match gold
            Match = B(dark ? C(0xB0873Du) : C(0xFCDB78u)),
        };
    }

    /// <summary>Key-chip colours (macOS command bar): translucent fill, brighter border, the key glyph lifted towards white in
    /// dark mode / deepened in light mode.</summary>
    public (Brush Fill, Brush Border, Brush Glyph, Brush FillHover) Chip(Color c)
    {
        static Color Mix(Color a, Color b, double t) => ColorHelper.FromArgb(255,
            (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        return (B(ColorHelper.FromArgb(51, c.R, c.G, c.B)), B(ColorHelper.FromArgb(140, c.R, c.G, c.B)),
            B(IsDark ? Mix(c, Colors.White, 0.35) : Mix(c, Colors.Black, 0.25)), B(ColorHelper.FromArgb(82, c.R, c.G, c.B)));
    }
}
