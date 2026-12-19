using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using FileMaster.Models;
using FileMaster.Services;

namespace FileMaster;

/// <summary>
/// Continuous PDF viewer: every page is an item of a virtualized <see cref="ItemsRepeater"/>, so scrolling with the arrow keys / mouse
/// wheel flows from page to page. Only the pages that are (nearly) on screen exist, each is rendered when it appears and released
/// when it scrolls away, so a 1000-page PDF opens as fast as a 2-page one.
/// </summary>
public sealed partial class MainWindow
{
    private double _pdfZoom = 1;
    private double _pdfCssWidth;
    private int _pdfGen;
    private readonly HashSet<Grid> _pdfLive = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _pdfResizeTimer;

    private double PdfBaseWidth() => Math.Clamp(Math.Min(ViewerHost.ActualWidth - 40, 1100), 200, 1100);

    private async Task ShowPdfViewerAsync(FileEntry e, int token)
    {
        var doc = await MediaLoader.OpenPdfAsync(e.FullPath);
        if (token != _viewToken) return;
        _pdf = doc;
        _pdfZoom = 1;
        _vk = VKind.Pdf;
        ViewerPdfScroll.Visibility = Visibility.Visible;
        ViewerHints.Text = "Esc/q close · ↑/↓ J/K scroll · PgUp/PgDn · g/G first/last page · + − 0 zoom · f full screen · j/k next/prev file";
        BuildPdfPages();
        ViewerPdfScroll.ViewChanged -= OnPdfViewChanged;
        ViewerPdfScroll.ViewChanged += OnPdfViewChanged;
        ViewerCaption.Text = $"{doc.PageCount} page(s)";
    }

    /// <summary>(Re)creates the page list for the current width and zoom; every visible page is rendered again.</summary>
    private void BuildPdfPages()
    {
        if (_pdf is null) return;
        _pdfGen++;
        _pdfCssWidth = PdfBaseWidth() * _pdfZoom;
        double pad = Math.Max(12, (ViewerHost.ActualWidth - _pdfCssWidth) / 2);
        ViewerPages.Margin = new Thickness(pad, 8, pad, 8);
        ViewerPages.ItemsSource = null;
        ViewerPages.ItemsSource = Enumerable.Range(0, (int)_pdf.PageCount).ToList();
    }

    private void OnPdfPagePrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (_pdf is null || args.Element is not Grid g || g.Children[0] is not Image img) return;

        int index = args.Index;
        using (var page = _pdf.GetPage((uint)index))
        {
            var s = page.Size;
            g.Width = _pdfCssWidth;
            g.Height = Math.Max(50, _pdfCssWidth * s.Height / s.Width);
        }

        img.Source = null;
        g.Tag = index;
        _pdfLive.Add(g);
        _ = RenderPdfPageAsync(g, img, index, _viewToken, _pdfGen);
    }

    private void OnPdfPageClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is not Grid g) return;
        g.Tag = null;
        _pdfLive.Remove(g);
        if (g.Children[0] is Image img) img.Source = null;
    }

    private async Task RenderPdfPageAsync(Grid g, Image img, int index, int token, int gen)
    {
        try
        {
            await Task.Delay(25); // pages flying past during a fast scroll are released before they cost anything
            if (g.Tag is not int i || i != index || token != _viewToken || gen != _pdfGen || _pdf is null) return;

            uint px = (uint)Math.Clamp(_pdfCssWidth * Root.XamlRoot.RasterizationScale * 1.5, 300, 4000);
            var bmp = await MediaLoader.RenderPdfPageAsync(_pdf, (uint)index, px);
            if (g.Tag is not int j || j != index || token != _viewToken || gen != _pdfGen) return;
            img.Source = bmp;
        }
        catch { }
    }

    /// <summary>Caption shows the page in the middle of the viewport.</summary>
    private void OnPdfViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_pdf is null) return;
        double mid = ViewerPdfScroll.ViewportHeight / 2;
        foreach (var g in _pdfLive)
        {
            if (g.Tag is not int i) continue;
            double top = g.TransformToVisual(ViewerPdfScroll).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            if (top <= mid && top + g.Height > mid)
            {
                ViewerCaption.Text = $"Page {i + 1} / {_pdf.PageCount}";
                return;
            }
        }
    }

    private void PdfZoom(double factor)
    {
        if (_pdf is null) return;
        double newZoom = factor == 0 ? 1 : Math.Clamp(_pdfZoom * factor, 0.4, 4);
        if (Math.Abs(newZoom - _pdfZoom) < 0.001) return;
        _pdfZoom = newZoom;
        RebuildPdfKeepingPosition();
    }

    private void RebuildPdfKeepingPosition()
    {
        double frac = ViewerPdfScroll.ExtentHeight > 0 ? ViewerPdfScroll.VerticalOffset / ViewerPdfScroll.ExtentHeight : 0;
        BuildPdfPages();
        ViewerPdfScroll.UpdateLayout();
        ViewerPdfScroll.ChangeView(null, frac * ViewerPdfScroll.ExtentHeight, null, true);
    }

    /// <summary>Window / pane resize: pages are re-fitted to the new width a moment after the resizing stops.</summary>
    private void OnViewerHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_vk != VKind.Pdf || _pdf is null) return;
        if (_pdfResizeTimer is null)
        {
            var t = DispatcherQueue.CreateTimer();
            t.IsRepeating = false;
            t.Interval = TimeSpan.FromMilliseconds(200);
            t.Tick += (_, _) =>
            {
                if (_vk == VKind.Pdf && _pdf is not null && Math.Abs(PdfBaseWidth() * _pdfZoom - _pdfCssWidth) > 1) RebuildPdfKeepingPosition();
            };
            _pdfResizeTimer = t;
        }

        _pdfResizeTimer.Stop();
        _pdfResizeTimer.Start();
    }
}
