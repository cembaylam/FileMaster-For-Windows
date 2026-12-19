using FileMaster.Models;
using FileMaster.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.System;

namespace FileMaster;

public sealed partial class MainWindow
{
    private enum VKind { None, Image, Pdf, Media, Text, Html }

    private enum VAct
    {
        None, Close, NextFile, PrevFile, Up, Down, Left, Right, PageUp, PageDown, NextPage, PrevPage,
        ZoomIn, ZoomOut, ZoomReset, PlayPause, SeekBack, SeekFwd, VolUp, VolDown, Mute, Fullscreen, Top, Bottom,
    }

    private VKind _vk = VKind.None;
    private PdfDocument? _pdf;
    private int _viewToken;
    private int _pageToken;
    private bool _fullscreen;

    private ScrollViewer? Scroller => _vk switch
    {
        VKind.Text => ViewerTextScroll,
        VKind.Image => ViewerScroll,
        VKind.Pdf => ViewerPdfScroll,
        _ => null,
    };

    // ---------------------------------------------------------------- open / close

    private async Task OpenViewerAsync(FileEntry e)
    {
        if (e.IsDirectory) return;

        int token = ++_viewToken;
        ResetViewerContent();
        _mode = Mode.Viewer;
        HideWhichKey();
        _engine.Reset();
        ViewerTitle.Text = e.Name;
        ViewerCaption.Text = "Loading…";
        ShowViewer(true);
        UpdateChrome();
        CurrentList.Focus(FocusState.Programmatic); // a focused ScrollViewer inside the viewer swallows the character keys (q, n, f, m ...)
        Viewer.UpdateLayout();

        try
        {
            switch (e.Kind)
            {
                case FileKind.Image: await ShowImageViewerAsync(e, token); break;
                case FileKind.Pdf: await ShowPdfViewerAsync(e, token); break;
                case FileKind.Video:
                case FileKind.Audio: await PlayVideoAsync(e, token); break;
                default: await ShowFallbackViewerAsync(e, token); break;
            }

            if (token == _viewToken) ApplyViewerChrome();
        }
        catch (Exception ex)
        {
            if (token == _viewToken) ViewerCaption.Text = "Error: " + ex.Message;
        }
    }

    private void ResetViewerContent()
    {
        StopVideo();

        _pdf = null;
        _vk = VKind.None;
        ViewerScroll.Visibility = Visibility.Collapsed;
        ViewerTextScroll.Visibility = Visibility.Collapsed;
        ViewerImage.Source = null;
        ViewerLines.ItemsSource = null;
        _vdoc = null;
        HideViewerHtml();
    }

    // The viewer is hidden with opacity, never Visibility.Collapsed: LibVLC's swap-chain video surface does not
    // come back (audio plays, picture stays blank) once its parent has been collapsed and shown again.
    private void ShowViewer(bool show)
    {
        Viewer.Opacity = show ? 1 : 0;
        Viewer.IsHitTestVisible = show;
    }

    private void CloseViewer()
    {
        _viewToken++;
        ResetViewerContent();
        if (_fullscreen) ToggleFullscreen();
        ShowViewer(false);
        _mode = Mode.Normal;
        UpdateChrome();
        CurrentList.Focus(FocusState.Programmatic);
    }

    // ---------------------------------------------------------------- per-kind viewers

    private async Task ShowImageViewerAsync(FileEntry e, int token)
    {
        var bmp = await MediaLoader.LoadBitmapAsync(e.FullPath);
        if (token != _viewToken) return;
        _vk = VKind.Image;
        ViewerImage.Source = bmp;
        ViewerScroll.Visibility = Visibility.Visible;
        ApplyFit(widthOnly: false);
        ViewerCaption.Text = $"{bmp.PixelWidth} × {bmp.PixelHeight} · {e.SizeText}";
        ViewerHints.Text = "Esc/q close · + − 0 zoom · arrows pan · f full screen · j/k next/prev file";
    }

    private async Task ShowFallbackViewerAsync(FileEntry e, int token)
    {
        if (e.Kind is FileKind.Text or FileKind.Other && IsRenderable(e.Name))
        {
            await ShowHtmlViewerAsync(e, token);
            return;
        }

        string? text;
        if (e.Kind == FileKind.Office)
        {
            var doc = await OfficePreview.ExtractAsync(e.FullPath, 5000, CancellationToken.None);
            text = doc?.Text;
            if (doc is not null && token == _viewToken) ViewerCaption.Text = doc.Caption;
        }
        else if (e.Kind == FileKind.Archive)
        {
            var arc = await ArchivePreview.ListAsync(e.FullPath, 20000, CancellationToken.None);
            text = arc?.Text;
            if (arc is not null && token == _viewToken) ViewerCaption.Text = arc.Caption;
        }
        else
        {
            text = await MediaLoader.ReadTextHeadAsync(e.FullPath, 2_000_000, CancellationToken.None);
        }

        if (token != _viewToken) return;

        if (text is not null)
        {
            _vk = VKind.Text;
            var content = text;

            // syntax colours for known types (tokenized off the UI thread; very large files stay plain so opening stays instant)
            List<CodeSpan>? spans = null;
            if (e.Kind is FileKind.Text or FileKind.Other && content.Length <= SyntaxViewerLimit && SyntaxHighlighter.LanguageFor(e.Name) is { } lang)
                spans = await Task.Run(() => SyntaxHighlighter.Tokenize(content, lang));

            // shown line by line in a virtualized list: scrolling costs the same for a 2 MB file as for a 2 KB one
            var doc = await Task.Run(() => BuildViewerDoc(content, spans, hex: false));
            if (token != _viewToken) return;
            ShowViewerDoc(doc, 15);
            if (e.Kind is not (FileKind.Office or FileKind.Archive)) ViewerCaption.Text = e.SizeText;
            ViewerHints.Text = "Esc/q close · ↑/↓ J/K scroll · PgUp/PgDn · g/G top/bottom · Ctrl+C copy all · f full screen · j/k next/prev file";
            return;
        }

        var thumb = await MediaLoader.ThumbnailAsync(e.FullPath, 1024, imageOnly: true);
        if (token != _viewToken) return;
        if (thumb is null)
        {
            // unknown or binary file with no real thumbnail: hex view like a hex editor (first 256 KB)
            var bytes = await MediaLoader.ReadHeadBytesAsync(e.FullPath, 256 * 1024, CancellationToken.None);
            if (token != _viewToken) return;
            _vk = VKind.Text;
            var hexDoc = await Task.Run(() => BuildViewerDoc(HexDump.Format(bytes), null, hex: true));
            if (token != _viewToken) return;
            ShowViewerDoc(hexDoc, 16);   // same size cap as the pane, see ApplyHexLayout
            ViewerCaption.Text = $"Hex view · {Fmt.Size(bytes.Length)} of {e.SizeText}";
            ViewerHints.Text = "Esc/q close · ↑/↓ J/K scroll · PgUp/PgDn · g/G top/bottom · f full screen · j/k next/prev file";
            return;
        }

        _vk = VKind.Image;
        ViewerImage.Source = thumb;
        ViewerScroll.Visibility = Visibility.Visible;
        ApplyFit(widthOnly: false);
        ViewerCaption.Text = e.SizeText;
        ViewerHints.Text = "Esc/q close · f full screen · j/k next/prev file";
    }

    private void ApplyFit(bool widthOnly)
    {
        double w = ViewerHost.ActualWidth, h = ViewerHost.ActualHeight;

        // The canvas is at least viewport-sized and the picture sits centred in it. The picture's own size is
        // computed from its pixel size: a WinUI Image with Width set but a non-stretch alignment is arranged at its
        // content size, which is why the picture used to hug the left edge.
        ViewerCanvas.Width = w;
        ViewerCanvas.MinHeight = h;
        if (ViewerImage.Source is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 } bmp)
        {
            double scale = widthOnly
                ? Math.Min(w - 24, 1100) / bmp.PixelWidth
                : Math.Min((w - 8) / bmp.PixelWidth, (h - 8) / bmp.PixelHeight);
            ViewerImage.Width = bmp.PixelWidth * scale;
            ViewerImage.Height = bmp.PixelHeight * scale;
        }
        else
        {
            ViewerImage.Width = Math.Max(100, w - 8);
            ViewerImage.Height = widthOnly ? double.NaN : Math.Max(100, h - 8);
        }

        ViewerScroll.ChangeView(0, 0, 1f, true);
    }

    // ---------------------------------------------------------------- keys

    private bool ViewerKey(VirtualKey key)
    {
        var act = key switch
        {
            VirtualKey.Escape => VAct.Close,
            VirtualKey.Space => _vk == VKind.Media ? VAct.PlayPause : VAct.Close,
            VirtualKey.Left => _vk switch { VKind.Media => VAct.SeekBack, _ => VAct.Left },
            VirtualKey.Right => _vk switch { VKind.Media => VAct.SeekFwd, _ => VAct.Right },
            VirtualKey.Up => _vk == VKind.Media ? VAct.VolUp : VAct.Up,
            VirtualKey.Down => _vk == VKind.Media ? VAct.VolDown : VAct.Down,
            VirtualKey.PageUp => VAct.PageUp,
            VirtualKey.PageDown => VAct.PageDown,
            VirtualKey.Home => VAct.Top,
            VirtualKey.End => VAct.Bottom,
            _ => VAct.None,
        };

        if (act == VAct.None) return false;
        Perform(act);
        return true;
    }

    private void ViewerChar(char c)
    {
        // YouTube-style: 0-9 jump to 0%-90% of the video
        if (_vk == VKind.Media && c is >= '0' and <= '9')
        {
            SeekToPercent((c - '0') * 10);
            return;
        }

        var act = c switch
        {
            'q' => VAct.Close,
            'n' => VAct.NextFile,
            'p' => VAct.PrevFile,
            // h/l seeks in video are handled from the key-down event (see OnPreviewKeyDown)
            'h' => _vk switch { VKind.Media => VAct.None, _ => VAct.Left },
            'l' => _vk switch { VKind.Media => VAct.None, _ => VAct.Right },
            'k' => _vk == VKind.Media ? VAct.VolUp : VAct.Up,
            'j' => _vk == VKind.Media ? VAct.VolDown : VAct.Down,
            '+' or '=' => VAct.ZoomIn,
            '-' => VAct.ZoomOut,
            '0' => VAct.ZoomReset,
            'f' => VAct.Fullscreen,
            'm' => VAct.Mute,
            'g' => VAct.Top,
            'G' => VAct.Bottom,
            _ => VAct.None,
        };

        if (act != VAct.None) Perform(act);
    }

    private void Perform(VAct act)
    {
        var sv = Scroller;
        if (_vk == VKind.Html && HtmlViewerAct(act)) return;

        switch (act)
        {
            case VAct.Close: CloseViewer(); break;
            case VAct.NextFile: _ = StepFileAsync(+1); break;
            case VAct.PrevFile: _ = StepFileAsync(-1); break;
            // f: full screen for every viewer (macOS ADR-020): only the content is shown, the first Esc leaves it
            case VAct.Fullscreen: ToggleFullscreen(); break;

            // every scroll is instant (no animation) and cheap: text/hex are virtualized, images/PDF are a single bitmap
            case VAct.Up: ScrollBy(sv, 0, -ScrollStep); break;
            case VAct.Down: ScrollBy(sv, 0, ScrollStep); break;
            case VAct.Left: ScrollBy(sv, -96, 0); break;
            case VAct.Right: ScrollBy(sv, 96, 0); break;
            case VAct.PageUp: if (sv is not null) ScrollBy(sv, 0, -sv.ViewportHeight * 0.9); break;
            case VAct.PageDown: if (sv is not null) ScrollBy(sv, 0, sv.ViewportHeight * 0.9); break;
            case VAct.Top: sv?.ChangeView(null, 0, null, true); _lastScrollTick = 0; break;
            case VAct.Bottom: sv?.ChangeView(null, sv.ScrollableHeight, null, true); _lastScrollTick = 0; break;

            case VAct.ZoomIn when _vk == VKind.Pdf: PdfZoom(1.25); break;
            case VAct.ZoomOut when _vk == VKind.Pdf: PdfZoom(1 / 1.25); break;
            case VAct.ZoomReset when _vk == VKind.Pdf: PdfZoom(0); break;
            case VAct.ZoomIn when _vk == VKind.Image:
                ViewerScroll.ChangeView(null, null, ViewerScroll.ZoomFactor * 1.25f, true); break;
            case VAct.ZoomOut when _vk == VKind.Image:
                ViewerScroll.ChangeView(null, null, ViewerScroll.ZoomFactor / 1.25f, true); break;
            case VAct.ZoomReset when _vk == VKind.Image:
                ViewerScroll.ChangeView(0, 0, 1f, true); break;


            case VAct.PlayPause when _vk == VKind.Media: TogglePause(); break;
            case VAct.SeekBack when _vk == VKind.Media: Seek(-SeekStep()); break;
            case VAct.SeekFwd when _vk == VKind.Media: Seek(SeekStep()); break;
            case VAct.VolUp when _vk == VKind.Media: AdjustVolume(+5); break;
            case VAct.VolDown when _vk == VKind.Media: AdjustVolume(-5); break;
            case VAct.Mute when _vk == VKind.Media: ToggleMute(); break;
        }
    }

    // 10s per press, Shift = 30s, Ctrl = 60s, Ctrl+Shift = 5 min
    private static double SeekStep() =>
        (IsDown(VirtualKey.Control), IsDown(VirtualKey.Shift)) switch
        {
            (true, true) => 300,
            (true, false) => 60,
            (false, true) => 30,
            _ => 10,
        };

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _seekTimer;
    private VirtualKey _seekKey;
    private VAct _seekAct;

    private void StartSeekRepeat(VirtualKey key, VAct act)
    {
        _seekKey = key;
        _seekAct = act;
        if (_seekTimer is null)
        {
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(110);
            timer.IsRepeating = true;
            timer.Tick += (t, _) =>
            {
                if (_vk != VKind.Media || !IsDown(_seekKey)) { t.Stop(); return; }
                Perform(_seekAct);
            };
            _seekTimer = timer;
        }

        _seekTimer.Start();
    }

    private async Task StepFileAsync(int dir)
    {
        for (int i = _index + dir; i >= 0 && i < _view.Count; i += dir)
        {
            if (_view[i].IsDirectory) continue;
            SetIndex(i);
            await OpenViewerAsync(_view[i]);
            return;
        }
    }

    private void ToggleFullscreen()
    {
        _fullscreen = !_fullscreen;
        AppWindow.SetPresenter(_fullscreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
        // full screen shows only the content: the viewer covers the title bar, command bar and status line too
        Grid.SetRow(Viewer, _fullscreen ? 0 : 1);
        Grid.SetRowSpan(Viewer, _fullscreen ? 4 : 2);
        ApplyViewerChrome();
    }
}
