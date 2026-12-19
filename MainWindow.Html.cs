using FileMaster.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileMaster;

public sealed partial class MainWindow
{
    // One WebView2 for the whole session, created the first time an .html file is selected and then only navigated / hidden.
    private WebView2? _html;
    private bool _htmlReady;
    private int _htmlToken;

    private async void ShowHtml(string? path, string? html)
    {
        HideGrid();                 // also invalidates any older pending render
        int token = _htmlToken;
        _hexBytes = null;
        PreviewTextScroll.Visibility = Visibility.Collapsed;
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewInfo.Visibility = Visibility.Collapsed;

        try
        {
            if (_html is null)
            {
                // the default data folder would sit next to the exe (read-only under Program Files)
                Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER",
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileMaster", "webview2"));
                _html = new WebView2 { Visibility = Visibility.Collapsed, IsHitTestVisible = false, IsTabStop = false };
                PreviewHost.Children.Insert(0, _html);
            }

            if (!_htmlReady)
            {
                _html.Visibility = Visibility.Visible;   // a collapsed WebView2 has no window to initialise in
                await _html.EnsureCoreWebView2Async();
                var s = _html.CoreWebView2.Settings;
                s.IsScriptEnabled = false;   // a preview must not run the page's code
                s.AreDefaultContextMenusEnabled = false;
                s.IsStatusBarEnabled = false;
                s.AreDevToolsEnabled = false;
                s.IsZoomControlEnabled = false;
                _htmlReady = true;
            }

                if (token != _htmlToken) return;
            if (html is not null) _html.NavigateToString(html);
            else _html.Source = new Uri(path!);
            _html.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (token == _htmlToken) ShowInfo(Current, "Cannot render HTML: " + ex.Message);
        }
    }

    private void HideHtml()
    {
        _htmlToken++;
        if (_html is not null) _html.Visibility = Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- Space viewer

    private WebView2? _vhtml;
    private bool _vhtmlReady;
    private double _vzoom = 1;

    private static bool IsRenderable(string name) =>
        name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase);

    private async Task ShowHtmlViewerAsync(FileEntry e, int token)
    {
        bool md = !(e.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".htm", StringComparison.OrdinalIgnoreCase));
        string? html = null;
        if (md)
        {
            var text = await Services.MediaLoader.ReadTextHeadAsync(e.FullPath, 2_000_000, CancellationToken.None) ?? "";
            html = await Task.Run(() => Services.MarkdownHtml.Render(text));
            if (token != _viewToken) return;
        }

        if (_vhtml is null)
        {
            _vhtml = new WebView2 { Visibility = Visibility.Collapsed, IsHitTestVisible = false, IsTabStop = false };
            ViewerHost.Children.Add(_vhtml);
        }

        _vhtml.Visibility = Visibility.Visible;
        if (!_vhtmlReady)
        {
            await _vhtml.EnsureCoreWebView2Async();
            var s = _vhtml.CoreWebView2.Settings;
            s.IsScriptEnabled = true;   // needed to drive scrolling from the keys; the page was opened on purpose with Space
            s.AreDefaultContextMenusEnabled = false;
            s.AreDevToolsEnabled = false;
            s.IsStatusBarEnabled = false;
            _vhtmlReady = true;
        }

        if (token != _viewToken) { _vhtml.Visibility = Visibility.Collapsed; return; }
        _vk = VKind.Html;
        _vzoom = 1;
        if (html is not null) _vhtml.NavigateToString(html); else _vhtml.Source = new Uri(e.FullPath);
        ViewerCaption.Text = (md ? "Markdown · " : "HTML · ") + e.SizeText;
        ViewerHints.Text = "Esc/q close · ↑/↓ J/K scroll · PgUp/PgDn · g/G top/bottom · + − 0 zoom · f full screen · j/k next/prev file";
    }

    private void HideViewerHtml()
    {
        if (_vhtml is not null) _vhtml.Visibility = Visibility.Collapsed;
    }

    private bool HtmlViewerAct(VAct act)
    {
        string? js = act switch
        {
            VAct.Up => "scrollBy(0,-96)",
            VAct.Down => "scrollBy(0,96)",
            VAct.Left => "scrollBy(-96,0)",
            VAct.Right => "scrollBy(96,0)",
            VAct.PageUp => "scrollBy(0,-innerHeight*0.9)",
            VAct.PageDown => "scrollBy(0,innerHeight*0.9)",
            VAct.Top => "scrollTo(0,0)",
            VAct.Bottom => "scrollTo(0,document.documentElement.scrollHeight)",
            _ => null,
        };

        if (act is VAct.ZoomIn or VAct.ZoomOut or VAct.ZoomReset)
        {
            // CSS zoom on the page (the XAML WebView2 has no ZoomFactor); a new page starts at 100 % again
            _vzoom = act == VAct.ZoomReset ? 1 : Math.Clamp(_vzoom * (act == VAct.ZoomIn ? 1.1 : 1 / 1.1), 0.25, 5);
            if (_vhtmlReady) _ = _vhtml!.CoreWebView2.ExecuteScriptAsync($"document.documentElement.style.zoom={_vzoom.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            return true;
        }

        if (js is null) return false;
        if (_vhtmlReady) _ = _vhtml!.CoreWebView2.ExecuteScriptAsync(js);
        return true;
    }
}
