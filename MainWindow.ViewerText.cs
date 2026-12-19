using FileMaster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace FileMaster;

/// <summary>
/// Text, code and hex in the Space viewer, shown line by line in a virtualized <see cref="ItemsRepeater"/>: only the lines on screen
/// exist as elements, so scrolling costs the same for a 2 MB file as for a 2 KB one. (One giant TextBlock made every scroll step
/// re-lay-out the whole file, which is what made arrow keys sluggish in the 256 KB hex view.)
/// </summary>
public sealed partial class MainWindow
{
    private const int MaxLineChars = 3000; // a single minified line of megabytes would still be one slow element

    private sealed class ViewerDoc
    {
        public string Text = "";
        public int[] LineStart = Array.Empty<int>();
        public List<CodeSpan>? Spans;
        public int[]? FirstSpan;   // FirstSpan[k] = index of the first span that reaches line k
        public bool Hex;
    }

    private ViewerDoc? _vdoc;
    private double _vFont = 15, _vLineH = 22;

    /// <summary>Splits the text into lines and indexes the colour spans per line. Runs off the UI thread.</summary>
    private static ViewerDoc BuildViewerDoc(string text, List<CodeSpan>? spans, bool hex)
    {
        var starts = new List<int>(text.Length / 40 + 16) { 0 };
        for (int i = 0; i < text.Length - 1; i++)
            if (text[i] == '\n') starts.Add(i + 1);

        var doc = new ViewerDoc { Text = text, LineStart = starts.ToArray(), Spans = spans, Hex = hex };
        if (spans is not null)
        {
            var first = new int[doc.LineStart.Length];
            int sp = 0;
            for (int k = 0; k < first.Length; k++)
            {
                int s = doc.LineStart[k];
                while (sp < spans.Count && spans[sp].Start + spans[sp].Length <= s) sp++;
                first[k] = sp;
            }

            doc.FirstSpan = first;
        }

        return doc;
    }

    private void ShowViewerDoc(ViewerDoc doc, double fontSize)
    {
        _vdoc = doc;
        _vFont = fontSize;
        _vLineH = Math.Ceiling(fontSize * 1.5);
        ViewerLines.ItemsSource = Enumerable.Range(0, doc.LineStart.Length).ToList();
        ViewerTextScroll.Visibility = Visibility.Visible;
        ViewerTextScroll.ChangeView(0, 0, null, true);
    }

    /// <summary>A line scrolled into view: fill its TextBlock (the element is recycled, so everything is set every time).</summary>
    private void OnViewerLinePrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (_vdoc is not { } d || args.Element is not TextBlock tb) return;

        int k = args.Index;
        int s = d.LineStart[k];
        int e = k + 1 < d.LineStart.Length ? d.LineStart[k + 1] : d.Text.Length;
        while (e > s && (d.Text[e - 1] == '\n' || d.Text[e - 1] == '\r')) e--;
        bool cut = e - s > MaxLineChars;
        if (cut) e = s + MaxLineChars;

        tb.FontSize = _vFont;
        tb.Height = _vLineH;
        if (d.Hex) tb.Foreground = ViewerCaption.Foreground; // soft grey, same as the hex pane
        else tb.ClearValue(TextBlock.ForegroundProperty);

        if (d.Spans is null)
        {
            tb.Text = e > s ? d.Text.Substring(s, e - s) + (cut ? " …" : "") : "";
            return;
        }

        tb.Text = "";
        var inlines = tb.Inlines;
        for (int sp = d.FirstSpan![k]; sp < d.Spans.Count; sp++)
        {
            var span = d.Spans[sp];
            if (span.Start >= e) break;
            int a = Math.Max(span.Start, s), b = Math.Min(span.Start + span.Length, e);
            if (b <= a) continue;

            var run = new Run { Text = d.Text.Substring(a, b - a) };
            if (span.Kind != Tok.Plain)
            {
                run.Foreground = SyntaxBrush(span.Kind);
                if (span.Kind == Tok.Heading) run.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            }

            inlines.Add(run);
        }

        if (cut) inlines.Add(new Run { Text = " …" });
    }

    // ---------------------------------------------------------------- instant scrolling

    private long _lastScrollTick;
    private double _scrollTargetY;

    /// <summary>
    /// Scrolls without animation (a key press should move the content now, not start a glide), and accumulates from the last target
    /// while keys repeat, because the reported offset lags a frame behind and would otherwise swallow part of fast repeats.
    /// </summary>
    private void ScrollBy(ScrollViewer? sv, double dx, double dy)
    {
        if (sv is null) return;

        long now = Environment.TickCount64;
        double baseY = now - _lastScrollTick < 150 ? _scrollTargetY : sv.VerticalOffset;
        _lastScrollTick = now;
        _scrollTargetY = Math.Clamp(baseY + dy, 0, sv.ScrollableHeight);

        sv.ChangeView(dx == 0 ? null : sv.HorizontalOffset + dx, dy == 0 ? null : _scrollTargetY, null, true);
    }

    private double ScrollStep => _vk == VKind.Text ? _vLineH * 3 : 96;
}
