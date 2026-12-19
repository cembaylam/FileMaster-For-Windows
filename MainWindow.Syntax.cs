using FileMaster.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace FileMaster;

/// <summary>Turns tokenizer spans into coloured runs (VS Code "Light+" / "Dark+" style colours, picked from the current theme).</summary>
public sealed partial class MainWindow
{
    /// <summary>The Space viewer colours files up to this many characters (about 8,000 lines); bigger ones stay plain so they open instantly.</summary>
    private const int SyntaxViewerLimit = 300_000;

    private static readonly Dictionary<(bool Dark, Tok Kind), SolidColorBrush> SyntaxBrushes = new();

    private static readonly Dictionary<Tok, (string Light, string Dark)> SyntaxColors = new()
    {
        [Tok.Comment] = ("#008000", "#6A9955"),
        [Tok.String] = ("#A31515", "#CE9178"),
        [Tok.Number] = ("#098658", "#B5CEA8"),
        [Tok.Keyword] = ("#0000FF", "#569CD6"),
        [Tok.Type] = ("#267F99", "#4EC9B0"),
        [Tok.Tag] = ("#800000", "#569CD6"),
        [Tok.Attr] = ("#E50000", "#9CDCFE"),
        [Tok.AttrValue] = ("#0000FF", "#CE9178"),
        [Tok.Preproc] = ("#AF00DB", "#C586C0"),
        [Tok.Heading] = ("#0000FF", "#569CD6"),
    };

    private SolidColorBrush SyntaxBrush(Tok kind)
    {
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        if (!SyntaxBrushes.TryGetValue((dark, kind), out var brush))
        {
            var hex = dark ? SyntaxColors[kind].Dark : SyntaxColors[kind].Light;
            brush = new SolidColorBrush(ColorHelper.FromArgb(255, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16)));
            SyntaxBrushes[(dark, kind)] = brush;
        }

        return brush;
    }

    /// <summary>Fills <paramref name="block"/> with one run per span; plain text keeps the default colour.</summary>
    private void FillInlines(TextBlock block, string text, List<CodeSpan> spans)
    {
        block.Text = "";
        var inlines = block.Inlines;
        foreach (var s in spans)
        {
            var run = new Run { Text = text.Substring(s.Start, s.Length) };
            if (s.Kind != Tok.Plain)
            {
                run.Foreground = SyntaxBrush(s.Kind);
                if (s.Kind == Tok.Heading) run.FontWeight = FontWeights.SemiBold;
            }

            inlines.Add(run);
        }
    }
}
