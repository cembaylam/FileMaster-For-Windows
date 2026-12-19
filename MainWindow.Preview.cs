using System.Text;
using FileMaster.Models;
using FileMaster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;

namespace FileMaster;

public sealed partial class MainWindow
{
    private sealed record PreviewData(string? Text, ImageSource? Image, string Caption, string? InfoDetail, ImageSource? Thumb,
        List<FileEntry>? Items = null, byte[]? HexBytes = null, List<CodeSpan>? Spans = null, string? HtmlPath = null, string? HtmlText = null);

    private const int PreviewCacheMax = 48;
    private const int DirectoryItemCap = 500;
    private static readonly Dictionary<string, PreviewData> PreviewCache = new();
    private static readonly Queue<string> PreviewCacheOrder = new();

    private CancellationTokenSource? _previewCts;
    private long _lastPreviewSchedule;
    private (int, int) _builtPx;   // render size the cached previews were built for

    private static string CacheKey(FileEntry e) => $"{e.FullPath}|{e.Modified.Ticks}|{e.Size}";

    private static void ClearPreviewCache()
    {
        PreviewCache.Clear();
        PreviewCacheOrder.Clear();
    }

    private int PreviewPixelWidth()
    {
        double w = PreviewHost.ActualWidth > 100 ? PreviewHost.ActualWidth : 800;
        return (int)Math.Clamp(w * Root.XamlRoot.RasterizationScale, 400, 2000);
    }

    /// <summary>Largest pane dimension in pixels: a thumbnail of this size fills the pane whatever the video's orientation.</summary>
    private int PreviewPixelMax()
    {
        double side = Math.Max(PreviewHost.ActualWidth, PreviewHost.ActualHeight);
        return (int)Math.Clamp((side > 100 ? side : 800) * Root.XamlRoot.RasterizationScale, 512, 1600);
    }

    // ---------------------------------------------------------------- live resize

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _resizeTimer;
    private byte[]? _hexBytes;   // the bytes of the hex dump currently in the pane (re-laid-out when the pane is resized)

    /// <summary>
    /// While the window is dragged the panes already resize live (star columns) and images/video frames scale with the pane
    /// (Uniform); the hex font is re-fitted at once. A moment after the resize stops, previews that were rendered for the old
    /// pane size are rebuilt at the new size so they stay sharp.
    /// </summary>
    private void OnPreviewHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_hexBytes is not null && PreviewTextScroll.Visibility == Visibility.Visible) ApplyHexLayout();

        if (_resizeTimer is null)
        {
            var timer = DispatcherQueue.CreateTimer();
            timer.IsRepeating = false;
            timer.Interval = TimeSpan.FromMilliseconds(150);
            timer.Tick += (_, _) =>
            {
                // the folder toolbar appearing/disappearing also changes the host height: only a real change of the render size counts
                var px = (PreviewPixelWidth(), PreviewPixelMax());
                if (px == _builtPx) return;
                ClearPreviewCache(); // everything cached was built for the old pane size
                if (Current is { Kind: FileKind.Image or FileKind.Pdf or FileKind.Video } && PreviewImage.Visibility == Visibility.Visible)
                    SchedulePreview(resize: true);
            };
            _resizeTimer = timer;
        }

        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    private void SchedulePreview(bool resize = false)
    {
        _previewCts?.Cancel();
        var cts = _previewCts = new CancellationTokenSource();
        var e = Current;

        // The old preview must never linger while the new one is built: the pane is cleared in the same frame as the selection
        // change (no stand-in icon or text, that only flickers), then the real preview appears. Cached previews skip the
        // clearing and show at once. (After a resize the current preview stays until its sharper replacement is ready.)
        if (!resize && e is not null && !PreviewCache.ContainsKey(CacheKey(e))) ClearPreview();

        _ = PreviewAsync(e, _index, cts.Token);
    }

    /// <summary>Empties the preview pane (no I/O): used the moment the selection changes, before the new preview is ready.</summary>
    private void ClearPreview()
    {
        HideGrid();
        PreviewCaption.Text = "";
        PreviewTextScroll.Visibility = Visibility.Collapsed;
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewInfo.Visibility = Visibility.Collapsed;
    }

    private async Task PreviewAsync(FileEntry? e, int index, CancellationToken ct)
    {
        try
        {
            if (e is null)
            {
                ClearPreview();
                return;
            }

            // Navigation comes first: while keys are repeating, previews are not even started (debounce), and the UI work of a
            // finished preview runs at Low priority, so a pending key press always goes before it and the stale preview is dropped.
            long now = Environment.TickCount64;
            bool repeating = now - _lastPreviewSchedule < 160;
            _lastPreviewSchedule = now;
            if (!PreviewCache.ContainsKey(CacheKey(e))) await Task.Delay(repeating ? 90 : 15, ct);

            var data = await GetPreviewAsync(e, ct);
            ct.ThrowIfCancellationRequested();
            var shown = new TaskCompletionSource();
            if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    try { if (!ct.IsCancellationRequested) Show(e, data); }
                    catch (Exception ex) { shown.TrySetException(ex); return; }
                    shown.TrySetResult();
                })) return;
            await shown.Task;
            ct.ThrowIfCancellationRequested();

            _ = PrefetchAsync(index, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) { ShowInfo(e, ex.Message); PreviewCaption.Text = ""; }
        }
    }

    private void Show(FileEntry e, PreviewData d)
    {
        if (d.Items is not null) { ShowItems(d.Items, d.Caption); return; }

        PreviewCaption.Text = d.Caption;
        if (d.HtmlPath is not null || d.HtmlText is not null) ShowHtml(d.HtmlPath, d.HtmlText);
        else if (d.HexBytes is not null) ShowHex(d.HexBytes);
        else if (d.Text is not null) ShowText(d.Text, d.Spans);
        else if (d.Image is not null)
        {
            ShowImage(d.Image);
            PreviewPlay.Visibility = e.Kind == FileKind.Video ? Visibility.Visible : Visibility.Collapsed; // play badge on video frames
        }
        else ShowInfo(e, d.InfoDetail ?? "", d.Thumb);
    }

    /// <summary>Warms the cache for the neighbouring entries so the next j/k press renders instantly.</summary>
    private async Task PrefetchAsync(int index, CancellationToken ct)
    {
        foreach (int d in new[] { 1, -1, 2 })
        {
            int i = index + d;
            if (i < 0 || i >= _view.Count) continue;
            var n = _view[i];
            if (n.Kind is not (FileKind.Image or FileKind.Text or FileKind.Other)) continue;
            try { await GetPreviewAsync(n, ct); }
            catch (OperationCanceledException) { return; }
            catch { }
        }
    }

    private async Task<PreviewData> GetPreviewAsync(FileEntry e, CancellationToken ct)
    {
        var key = CacheKey(e);
        if (PreviewCache.TryGetValue(key, out var cached)) return cached;

        _builtPx = (PreviewPixelWidth(), PreviewPixelMax());
        var data = await BuildPreviewAsync(e, _builtPx.Item1, ct, _showHidden, _builtPx.Item2);
        ct.ThrowIfCancellationRequested();

        if (PreviewCache.TryAdd(key, data))
        {
            PreviewCacheOrder.Enqueue(key);
            while (PreviewCacheOrder.Count > PreviewCacheMax) PreviewCache.Remove(PreviewCacheOrder.Dequeue());
        }

        return data;
    }

    private static async Task<PreviewData> BuildPreviewAsync(FileEntry e, int pixelWidth, CancellationToken ct, bool showHidden = false, int pixelMax = 0)
    {
        switch (e.Kind)
        {
            case FileKind.Directory:
            {
                var items = await DirectoryItemsAsync(e.FullPath, showHidden, ct);
                if (items.Count == 0) return new PreviewData("(empty folder)", null, "", null, null);
                return new PreviewData(null, null, items.Count >= DirectoryItemCap ? $"first {DirectoryItemCap} items" : $"{items.Count} item(s)", null, null, items);
            }
            case FileKind.Drive:
                return new PreviewData(null, null, "", $"{Fmt.Size(e.Size)} total", null);

            case FileKind.Image:
            {
                var bmp = await MediaLoader.LoadBitmapAsync(e.FullPath, pixelWidth);
                return new PreviewData(null, bmp, $"Image · {e.SizeText}", null, null);
            }
            case FileKind.Pdf:
            {
                var doc = await MediaLoader.OpenPdfAsync(e.FullPath);
                ct.ThrowIfCancellationRequested();
                var page = await MediaLoader.RenderPdfPageAsync(doc, 0, (uint)pixelWidth);
                return new PreviewData(null, page, $"PDF · {doc.PageCount} page(s) · Space to open", null, null);
            }
            case FileKind.Video:
            {
                // a frame as big as the pane, shown with its own aspect ratio (the pane scales it to fill); details go in the caption
                var frameTask = ThumbService.GetAsync(e.FullPath, pixelMax > 0 ? pixelMax : 800, ct);
                var info = await MediaDetailAsync(e);
                var frame = await frameTask;
                if (frame is not null)
                    return new PreviewData(null, frame, info.Replace("\n", " · ") + " · Space to play", null, null);

                return new PreviewData(null, null, "", info + "\n\nPress Space to play", null); // no thumbnail available
            }
            case FileKind.Audio:
            {
                var thumbTask = MediaLoader.ThumbnailAsync(e.FullPath, 512);
                var detail = await MediaDetailAsync(e);
                var thumb = await thumbTask;
                return new PreviewData(null, null, "", detail + "\n\nPress Space to play", thumb);
            }
            case FileKind.Archive:
            {
                var arc = await ArchivePreview.ListItemsAsync(e.FullPath, DirectoryItemCap, ct);
                if (arc?.Items is { Count: > 0 } items)
                    return new PreviewData(null, null, arc.Caption + " · Space for the full list", null, null, items);
                if (arc?.Message is not null) return new PreviewData(arc.Message, null, arc.Caption, null, null);
                if (arc?.Items is { Count: 0 }) return new PreviewData("(empty archive)", null, arc.Caption, null, null);

                return await BinaryFallbackAsync(e, ct); // cab / iso / unknown format
            }
            case FileKind.Office:
            {
                var doc = await OfficePreview.ExtractAsync(e.FullPath, 300, ct);
                if (doc is not null) return new PreviewData(doc.Text, null, doc.Caption, null, null);

                return await BinaryFallbackAsync(e, ct); // legacy .doc/.xls/.ppt or unreadable package
            }
            default:
            {
                if (e.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                    return new PreviewData(null, null, $"HTML · {e.SizeText} · rendered", null, null, HtmlPath: e.FullPath);

                if (e.Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase))
                {
                    var md = await MediaLoader.ReadTextHeadAsync(e.FullPath, 512 * 1024, ct);
                    if (md is not null)
                    {
                        var html = await Task.Run(() => MarkdownHtml.Render(md), ct);
                        return new PreviewData(null, null, $"Markdown · {e.SizeText} · rendered", null, null, HtmlText: html);
                    }
                }

                var text = await MediaLoader.ReadTextHeadAsync(e.FullPath, 16 * 1024, ct);
                ct.ThrowIfCancellationRequested();
                if (text is not null)
                {
                    var shown = HeadLines(text, 300);
                    // syntax colours for known code / markup / config types; the tokenizer is a single linear pass, run off the UI thread
                    var lang = SyntaxHighlighter.LanguageFor(e.Name);
                    var spans = lang is null ? null : await Task.Run(() => SyntaxHighlighter.Tokenize(shown, lang), ct);
                    return new PreviewData(shown, null, $"{e.SizeText} · Space to open", null, null, Spans: spans);
                }

                return await BinaryFallbackAsync(e, ct);
            }
        }
    }

    /// <summary>Unknown / binary file: a real Windows thumbnail if there is one, otherwise a hex-editor style dump.</summary>
    private static async Task<PreviewData> BinaryFallbackAsync(FileEntry e, CancellationToken ct)
    {
        var thumb = await MediaLoader.ThumbnailAsync(e.FullPath, 512, imageOnly: true);
        ct.ThrowIfCancellationRequested();
        if (thumb is not null)
            return new PreviewData(null, null, "", $"{e.SizeText}\nModified {e.ModifiedText}", thumb);

        var bytes = await MediaLoader.ReadHeadBytesAsync(e.FullPath, 4096, ct);
        if (bytes.Length == 0) return new PreviewData("(empty file)", null, "", null, null);

        // the dump itself is formatted when it is shown, so it can adapt to the pane width
        return new PreviewData(null, null, $"{e.SizeText} · hex view of the first {Fmt.Size(bytes.Length)} · Space for more", null, null, HexBytes: bytes);
    }

    private static Task<List<FileEntry>> DirectoryItemsAsync(string path, bool showHidden, CancellationToken ct) =>
        Task.Run(() =>
        {
            var opts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = showHidden ? 0 : System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System,
            };

            var list = new List<FileEntry>();
            foreach (var fi in new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                list.Add(FileEntry.From(fi));
                if (list.Count >= DirectoryItemCap) break;
            }

            DirectoryService.Sort(list, SortMode.Name, false);
            return list;
        }, ct);

    private static string HeadLines(string text, int maxLines)
    {
        int idx = 0;
        for (int i = 0; i < maxLines; i++)
        {
            idx = text.IndexOf('\n', idx);
            if (idx < 0) return text;
            idx++;
        }

        return text[..idx] + "…";
    }

    private static async Task<string> MediaDetailAsync(FileEntry e)
    {
        var sb = new StringBuilder();
        sb.Append(e.SizeText);
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(e.FullPath);
            if (e.Kind == FileKind.Video)
            {
                var p = await file.Properties.GetVideoPropertiesAsync();
                if (p.Width > 0) sb.Append($" · {p.Width}×{p.Height}");
                if (p.Duration > TimeSpan.Zero) sb.Append($" · {Fmt.Duration(p.Duration)}");
            }
            else
            {
                var p = await file.Properties.GetMusicPropertiesAsync();
                if (!string.IsNullOrEmpty(p.Artist)) sb.Append($"\n{p.Artist}");
                if (!string.IsNullOrEmpty(p.Title)) sb.Append($" — {p.Title}");
                if (p.Duration > TimeSpan.Zero) sb.Append($"\n{Fmt.Duration(p.Duration)}");
            }
        }
        catch { }

        return sb.ToString();
    }

    /// <summary>
    /// Lays the hex dump out for the current pane width: 16 bytes per row (80 columns) if that fits at a readable size, else 8 bytes
    /// per row (46 columns); the largest whole-pixel Fira Code size that fits, capped at 16 (bigger looks heavy next to the Segoe UI
    /// lists). The softer secondary text colour keeps the visual weight in line with the rest of the UI.
    /// </summary>
    private void ApplyHexLayout()
    {
        if (_hexBytes is null) return;

        double width = Math.Max(120, PreviewHost.ActualWidth - 30);
        const double charWidth = 0.6; // Fira Code advance as a fraction of the font size (Consolas, the fallback, is narrower)
        int perRow = width / (80 * charWidth) >= 13 ? 16 : 8;
        double columns = perRow == 16 ? 80 : 46;

        PreviewText.FontSize = Math.Clamp(Math.Floor(width / (columns * charWidth)), 12, 16);
        PreviewText.Foreground = PreviewCaption.Foreground;
        PreviewText.Text = HexDump.Format(_hexBytes, 0, perRow);
    }

    private void ShowHex(byte[] bytes)
    {
        HideGrid();
        _hexBytes = bytes;
        ApplyHexLayout();
        PreviewTextScroll.ChangeView(0, 0, null, true);
        PreviewTextScroll.Visibility = Visibility.Visible;
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewInfo.Visibility = Visibility.Collapsed;
    }

    private void ShowText(string text, List<CodeSpan>? spans = null)
    {
        HideGrid();
        _hexBytes = null;
        PreviewText.FontSize = 14;
        PreviewText.ClearValue(Microsoft.UI.Xaml.Controls.TextBlock.ForegroundProperty); // back to the default text colour
        if (spans is null) PreviewText.Text = text;
        else FillInlines(PreviewText, text, spans);
        PreviewTextScroll.ChangeView(0, 0, null, true);
        PreviewTextScroll.Visibility = Visibility.Visible;
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewInfo.Visibility = Visibility.Collapsed;
    }

    private void ShowImage(ImageSource source)
    {
        HideGrid();
        PreviewImage.Source = source;
        PreviewImage.Visibility = Visibility.Visible;
        PreviewTextScroll.Visibility = Visibility.Collapsed;
        PreviewInfo.Visibility = Visibility.Collapsed;
    }

    private void ShowInfo(FileEntry? e, string detail, ImageSource? thumb = null)
    {
        HideGrid();
        InfoGlyph.Glyph = e?.Glyph ?? "";
        InfoGlyph.Visibility = thumb is null ? Visibility.Visible : Visibility.Collapsed;
        InfoThumb.Source = thumb;
        InfoThumb.Visibility = thumb is null ? Visibility.Collapsed : Visibility.Visible;
        InfoTitle.Text = e?.Name ?? "";
        InfoDetail.Text = detail;
        PreviewInfo.Visibility = Visibility.Visible;
        PreviewTextScroll.Visibility = Visibility.Collapsed;
        PreviewImage.Visibility = Visibility.Collapsed;
    }
}
