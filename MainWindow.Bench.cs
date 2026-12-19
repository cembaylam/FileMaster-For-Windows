using System.Diagnostics;
using System.Text;
using FileMaster.Models;
using FileMaster.Services;
using Microsoft.UI.Windowing;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace FileMaster;

/// <summary>
/// Developer benchmark: set FILEMASTER_BENCH=&lt;folder&gt; and the app times previews, viewer loads and video
/// seeks for the files in that folder, writes %TEMP%\filemaster-bench.txt and exits.
/// </summary>
public sealed partial class MainWindow
{
    private async Task RunBenchAsync(string dir)
    {
        var report = new StringBuilder();
        void Log(string s) => report.AppendLine(s);

        try
        {
            var items = await DirectoryService.ListAsync(dir, false, CancellationToken.None);
            var files = items.Where(f => !f.IsDirectory).ToList();
            Log($"bench folder: {dir}  ({files.Count} files)");

            Log("\n== preview build (ms) — first run, then cached-decode second run ==");
            foreach (var f in files.GroupBy(x => x.Kind).SelectMany(g => g.Take(4)))
            {
                var sw = Stopwatch.StartNew();
                string status = "ok";
                try { await BuildPreviewAsync(f, 900, CancellationToken.None); }
                catch (Exception ex) { status = ex.GetType().Name; }
                long first = sw.ElapsedMilliseconds;
                sw.Restart();
                try { await BuildPreviewAsync(f, 900, CancellationToken.None); } catch { }
                Log($"{f.Kind,-9} {first,6} ms  {sw.ElapsedMilliseconds,6} ms  {status,-10} {f.SizeText,9}  {f.Name}");
            }

            Log("\n== viewer full load (ms) ==");
            foreach (var f in files.Where(x => x.Kind is FileKind.Image or FileKind.Pdf).GroupBy(x => x.Kind).SelectMany(g => g.Take(3)))
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    if (f.Kind == FileKind.Image) await MediaLoader.LoadBitmapAsync(f.FullPath);
                    else
                    {
                        var doc = await MediaLoader.OpenPdfAsync(f.FullPath);
                        await MediaLoader.RenderPdfPageAsync(doc, 0, 1650);
                    }

                    Log($"{f.Kind,-9} {sw.ElapsedMilliseconds,6} ms  {f.Name}");
                }
                catch (Exception ex) { Log($"{f.Kind,-9} FAILED {ex.Message}  {f.Name}"); }
            }

            Log("\n== directory listing ==");
            {
                var sw = Stopwatch.StartNew();
                var again = await DirectoryService.ListAsync(dir, false, CancellationToken.None);
                Log($"list {again.Count} entries: {sw.ElapsedMilliseconds} ms");
            }

            Log("\n== video open + seek (ms) ==");
            foreach (var v in files.Where(x => x.Kind == FileKind.Video).OrderByDescending(x => x.Size).Take(5))
                Log(await BenchVideoAsync(v));
        }
        catch (Exception ex)
        {
            Log("BENCH ERROR: " + ex);
        }

        File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-bench.txt"), report.ToString());
    }

    /// <summary>FILEMASTER_BENCH_OPS=&lt;scratch folder&gt;: exercises the in-place list edits and checks them against the disk.</summary>
    /// <summary>FILEMASTER_BENCH_KEYS=&lt;big folder&gt;: latency of the macOS-port interactions (key dispatch, cached folder
    /// switch, live filter, picker open, Search Everywhere query) measured to the next rendered frame.</summary>
    private async Task RunKeysBenchAsync(string dir)
    {
        var log = new StringBuilder();
        async Task<double> Frame(Action act)
        {
            var sw = Stopwatch.StartNew();
            act();
            var tcs = new TaskCompletionSource();
            void OnRender(object? s2, object e2) { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRender; tcs.TrySetResult(); }
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRender;
            await tcs.Task;
            return sw.Elapsed.TotalMilliseconds;
        }
        try
        {
            var parent = Path.GetDirectoryName(dir.TrimEnd('\\'))!;
            var sw = Stopwatch.StartNew();
            await NavigateAsync(dir);
            log.AppendLine($"enter {dir} ({_all.Count} items), first visit: {sw.Elapsed.TotalMilliseconds:0.0} ms");
            await Task.Delay(500);
            await NavigateAsync(parent, dir);
            await Task.Delay(300);
            sw.Restart();
            await NavigateAsync(dir);
            log.AppendLine($"enter again (listing cache): {sw.Elapsed.TotalMilliseconds:0.0} ms");
            await Task.Delay(500);

            var t = new List<double>();
            for (int i = 0; i < 100; i++) t.Add(await Frame(() => HandleToken("j")));
            t.Sort();
            log.AppendLine($"j (move + repaint + status), to next frame: median {t[50]:0.0} ms, p95 {t[95]:0.0} ms, max {t[^1]:0.0} ms");

            t.Clear();
            for (int i = 0; i < 20; i++) t.Add(await Frame(() => HandleToken("<C-d>")));
            t.Sort();
            log.AppendLine($"Ctrl+D half page: median {t[10]:0.0} ms, max {t[^1]:0.0} ms");

            t.Clear();
            foreach (var q in new[] { "a", "ap", "app", "appx", "app", "ap", "a", "" })
                t.Add(await Frame(() => SetFilter(q)));
            log.AppendLine($"live filter over {_all.Count} items, per keystroke: {string.Join(" ", t.Select(x => x.ToString("0")))} ms");
            log.AppendLine($"which-key open: {await Frame(() => { HandleToken("g"); ShowWhichKey(); }):0.0} ms");
            HandleToken("<Esc>");
            HideWhichKey();
            log.AppendLine($"help picker open ({_bindings.Count} bindings): {await Frame(ShowHelp):0.0} ms");
            log.AppendLine($"help picker query 'sort': {await Frame(() => PickerInput.Text = "sort"):0.0} ms");
            ClosePicker();
            log.AppendLine($"info picker open: {await Frame(ShowInfo):0.0} ms");
            ClosePicker();

            StartIndex();
            sw.Restart();
            while (Services.Search.FileIndex.Shared.Current is null && sw.ElapsedMilliseconds < 120000) await Task.Delay(50);
            log.AppendLine($"index available after {sw.ElapsedMilliseconds} ms ({Services.Search.FileIndex.Shared.Current?.LiveCount:N0} items)");
            SearchEverywhere();
            foreach (var q in new[] { "d", "de", "dec", "deci", "decisions", "x" })
                log.AppendLine($"search everywhere '{q}': {await Frame(() => PickerInput.Text = q):0.0} ms  ({PickerCount.Text})");
            ClosePicker();
        }
        catch (Exception ex)
        {
            log.AppendLine("KEYS BENCH ERROR: " + ex);
        }
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-keys.txt"), log.ToString());
    }

    private async Task RunOpsBenchAsync(string dir)
    {
        var log = new StringBuilder();
        string Names() => string.Join(", ", _view.Select(e => e.Name));

        try
        {
            await NavigateAsync(dir);
            int nav0 = _navCount;
            var collection = _view;
            log.AppendLine($"start    : {Names()}   (index {_index})");

            // delete the 2nd item
            SetIndex(1);
            var victim = Current!.FullPath;
            _permanentDelete = true;
            var sw = Stopwatch.StartNew();
            await DoDeleteAsync();
            log.AppendLine($"delete   : {Names()}   (index {_index}, current {Current?.Name}) {sw.ElapsedMilliseconds} ms");
            log.AppendLine($"           same list instance: {ReferenceEquals(collection, _view)}, folder re-reads: {_navCount - nav0}, still on disk: {File.Exists(victim)}");

            // create a file
            var created = Path.Combine(dir, "zz-new.txt");
            File.WriteAllText(created, "x");
            AddEntries(new[] { created }, created);
            log.AppendLine($"create   : {Names()}   (index {_index}, current {Current?.Name})");

            // rename it
            var renamed = Path.Combine(dir, "aa-renamed.txt");
            File.Move(created, renamed);
            RemoveEntries(new[] { created });
            AddEntries(new[] { renamed }, renamed);
            log.AppendLine($"rename   : {Names()}   (index {_index}, current {Current?.Name})");

            // paste (copy) it
            var pasted = await FileOps.PasteAsync(new[] { renamed }, dir, false);
            AddEntries(pasted, pasted.LastOrDefault());
            log.AppendLine($"paste    : {Names()}   (index {_index}, current {Current?.Name})");

            log.AppendLine($"folder re-reads during all operations: {_navCount - nav0}");

            // the in-place list must equal a fresh read of the folder
            var fresh = (await DirectoryService.ListAsync(dir, false, CancellationToken.None)).Select(e => e.Name).ToList();
            var shown = _view.Select(e => e.Name).ToList();
            log.AppendLine($"matches disk: {fresh.SequenceEqual(shown)}");
            if (!fresh.SequenceEqual(shown)) log.AppendLine("  disk: " + string.Join(", ", fresh));

            // A PDF that was just previewed must be recyclable (the preview used to keep the file open).
            if (Environment.GetEnvironmentVariable("FILEMASTER_BENCH_PDF") is { Length: > 0 } pdfSrc && File.Exists(pdfSrc))
            {
                var pdf = Path.Combine(dir, "preview-me.pdf");
                File.Copy(pdfSrc, pdf, true);
                AddEntries(new[] { pdf }, pdf);
                await Task.Delay(2000); // let the PDF preview load, i.e. open the file
                log.AppendLine($"pdf preview shown: '{PreviewCaption.Text}'");
                _permanentDelete = false;
                await DoDeleteAsync();
                log.AppendLine($"recycle previewed PDF -> still on disk: {File.Exists(pdf)}, in list: {_view.Any(e => e.FullPath == pdf)}, toast: '{ToastTitle.Text}'");
            }

            // Copy + paste through the Windows clipboard, and the "nothing to paste" feedback.
            var copySrc = Path.Combine(dir, "clip-src.txt");
            File.WriteAllText(copySrc, "clipboard test");
            AddEntries(new[] { copySrc }, copySrc);
            Yank(cut: false);
            await Task.Delay(500);
            bool onSystemClipboard = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent()
                .Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems);
            _yankClipboardSeq = 0;                            // force the paste to read the *Windows* clipboard
            await PasteAsync();
            log.AppendLine($"copy -> Windows clipboard has files: {onSystemClipboard}; paste from it -> toast '{ToastTitle.Text}' ({ToastDetail.Text}); list has copy: {_view.Any(e => e.Name.StartsWith("clip-src (2)"))}");
            try { Windows.ApplicationModel.DataTransfer.Clipboard.Clear(); } catch { }
            _yanked = null;
            await PasteAsync();
            log.AppendLine($"paste with empty clipboard -> toast '{ToastTitle.Text}' / '{ToastDetail.Text}'");

            // A file that is locked by another program must fail cleanly: no shell dialog, an error toast, and no stale mark.
            var locked = Path.Combine(dir, "locked.txt");
            File.WriteAllText(locked, "x");
            AddEntries(new[] { locked }, locked);
            using (var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var entry = Current!;
                entry.IsMarked = true;
                _marks.Add(locked);
                _permanentDelete = false;
                var sw2 = Stopwatch.StartNew();
                await DoDeleteAsync();
                log.AppendLine($"recycle locked file -> {sw2.ElapsedMilliseconds} ms, still on disk: {File.Exists(locked)}, toast: '{ToastTitle.Text}' / '{ToastDetail.Text}'");
                log.AppendLine($"           marks left: {_marks.Count}, entry still marked: {entry.IsMarked}");
            }
        }
        catch (Exception ex)
        {
            log.AppendLine("OPS BENCH ERROR: " + ex);
        }

        File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-ops.txt"), log.ToString());
    }

    /// <summary>
    /// FILEMASTER_BENCH_SCROLL=&lt;file&gt;: opens the file in the Space viewer, then presses Down 300 times, PageDown 100 times and Up
    /// 300 times, forcing a layout after every press, and logs the time per press (%TEMP%\filemaster-scroll.txt).
    /// </summary>
    private async Task RunScrollBenchAsync(string file)
    {
        var log = new StringBuilder();
        if (AppWindow.Presenter is OverlappedPresenter op) op.IsAlwaysOnTop = true;
        Activate();
        await Task.Delay(800);

        var entry = FileEntry.From(new FileInfo(file));
        var sw = Stopwatch.StartNew();
        await OpenViewerAsync(entry);
        await Task.Delay(300);
        log.AppendLine($"{entry.Name}  open viewer: {sw.ElapsedMilliseconds} ms (incl. 300 ms wait), lines in view model: {_vdoc?.LineStart.Length}, kind {_vk}");

        async Task<(double Avg, double Max)> Run(string name, VAct act, int n)
        {
            double total = 0, max = 0;
            for (int i = 0; i < n; i++)
            {
                var t0 = Stopwatch.GetTimestamp();
                Perform(act);
                ViewerTextScroll.UpdateLayout();
                double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                total += ms; if (ms > max) max = ms;
                if (i % 20 == 19) await Task.Delay(1); // let the compositor breathe like real key repeat would
            }

            log.AppendLine($"{name,-10} x{n}: avg {total / n:0.00} ms, worst {max:0.00} ms per press, offset now {ViewerTextScroll.VerticalOffset:0}/{ViewerTextScroll.ScrollableHeight:0}");
            return (total / n, max);
        }

        await Run("Down", VAct.Down, 300);
        await Run("PageDown", VAct.PageDown, 100);
        await Run("Up", VAct.Up, 300);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-scroll.txt"), log.ToString());
    }

    /// <summary>
    /// FILEMASTER_BENCH_SYNTAX=&lt;folder&gt;: tokenizes every file with a known language (up to 400 KB), checks that the spans cover the
    /// whole text without gaps, and times tokenizing and building the coloured runs (%TEMP%\filemaster-syntax.txt).
    /// </summary>
    private async Task RunSyntaxBenchAsync(string folder)
    {
        var log = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(folder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var lang = SyntaxHighlighter.LanguageFor(file);
            if (lang is null) continue;
            var fi = new FileInfo(file);
            if (fi.Length > 400_000) { log.AppendLine($"{fi.Name,-34} {lang,-10} skipped (>400 KB)"); continue; }

            var text = await File.ReadAllTextAsync(file);
            var sw = Stopwatch.StartNew();
            var spans = SyntaxHighlighter.Tokenize(text, lang);
            long tokenizeMs = sw.ElapsedMilliseconds;

            long covered = 0;
            int expected = 0, gaps = 0;
            foreach (var s in spans) { if (s.Start != expected) gaps++; expected = s.Start + s.Length; covered += s.Length; }
            bool ok = gaps == 0 && covered == text.Length;

            sw.Restart();
            var block = new Microsoft.UI.Xaml.Controls.TextBlock();
            FillInlines(block, text, spans);
            long runsMs = sw.ElapsedMilliseconds;

            // the preview pane only ever shows the first 300 lines / 16 KB
            var head = text.Length > 16 * 1024 ? text[..(16 * 1024)] : text;
            sw.Restart();
            var headSpans = SyntaxHighlighter.Tokenize(head, lang);
            var headBlock = new Microsoft.UI.Xaml.Controls.TextBlock();
            FillInlines(headBlock, head, headSpans);
            long previewMs = sw.ElapsedMilliseconds;

            log.AppendLine($"{fi.Name,-34} {lang,-10} {text.Length / 1024,5} KB  spans {spans.Count,6}  tokenize {tokenizeMs,3} ms  runs {runsMs,4} ms  | preview(16KB) {previewMs,3} ms  | coverage {(ok ? "OK" : $"BROKEN gaps={gaps} covered={covered}/{text.Length}")}");
        }

        File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-syntax.txt"), log.ToString());
    }

    /// <summary>FILEMASTER_BENCH_ARCHIVE=&lt;archive&gt;: writes the archive listing and its time to %TEMP%\filemaster-archive.txt.</summary>
    private static async Task RunArchiveBenchAsync(string path)
    {
        var sw = Stopwatch.StartNew();
        string text;
        try
        {
            var r = await ArchivePreview.ListAsync(path, 400, CancellationToken.None);
            text = r is null ? "(not listable, falls back to thumbnail)" : $"{r.Caption}\n{r.Text}";
        }
        catch (Exception ex) { text = "ERROR: " + ex; }

        File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-archive.txt"), $"{Path.GetFileName(path)}  ({sw.ElapsedMilliseconds} ms)\n{text}");
    }

    private static async Task<string> BenchVideoAsync(FileEntry v)
    {
        var sb = new StringBuilder($"{v.Name} ({v.SizeText})\n");
        MediaPlayer? mp = null;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(v.FullPath);
            try
            {
                var vp = await file.Properties.GetVideoPropertiesAsync();
                sb.AppendLine($"  {vp.Width}x{vp.Height}, {vp.Bitrate / 1000} kbps, {Fmt.Duration(vp.Duration)}");
            }
            catch { }

            mp = new MediaPlayer { AutoPlay = true, Source = MediaSource.CreateFromStorageFile(file) };

            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            mp.MediaOpened += (_, _) => opened.TrySetResult();
            mp.MediaFailed += (_, a) => opened.TrySetException(new Exception(a.ErrorMessage));

            var sw = Stopwatch.StartNew();
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(20));
            sb.AppendLine($"  open: {sw.ElapsedMilliseconds} ms, duration {Fmt.Duration(mp.PlaybackSession.NaturalDuration)}");
            await Task.Delay(1500);

            var total = mp.PlaybackSession.NaturalDuration.TotalSeconds;
            // forward +10s x4, back -10s x2, then far jumps to 25% / 50% / 75% (the slow cases for long-GOP files)
            var plan = new (string Label, double Target)[]
            {
                ("+10s", 10), ("+10s", 20), ("+10s", 30), ("+10s", 40), ("-10s", 30), ("-10s", 20),
                ("to 25%", total * 0.25), ("to 50%", total * 0.50), ("to 75%", total * 0.75),
            };

            foreach (var (label, target) in plan)
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Handler(MediaPlaybackSession s, object o) => done.TrySetResult();
                mp.PlaybackSession.SeekCompleted += Handler;
                sw.Restart();
                mp.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Min(target, Math.Max(0, total - 2)));
                try
                {
                    await done.Task.WaitAsync(TimeSpan.FromSeconds(8));
                    sb.AppendLine($"  seek {label,-7}: {sw.ElapsedMilliseconds} ms");
                }
                catch (TimeoutException) { sb.AppendLine($"  seek {label,-7}: no SeekCompleted in 8000 ms"); }
                finally { mp.PlaybackSession.SeekCompleted -= Handler; }

                await Task.Delay(400);
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("  FAILED: " + ex.Message);
        }
        finally
        {
            mp?.Dispose();
        }

        return sb.ToString();
    }
}
