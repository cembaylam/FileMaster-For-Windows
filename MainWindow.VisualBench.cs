using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FileMaster.Models;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileMaster;

/// <summary>
/// Developer benchmark: FILEMASTER_BENCH_VISUAL=&lt;video file&gt; opens the real viewer, triggers seeks and measures
/// the time until the on-screen picture actually changes (screen capture), writing %TEMP%\filemaster-visual.txt.
/// </summary>
public sealed partial class MainWindow
{
    private async Task RunVisualBenchAsync(string videoPath)
    {
        var log = new StringBuilder();
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter op) { op.IsAlwaysOnTop = true; op.Maximize(); }
            Activate();
            await Task.Delay(1000);

            await OpenViewerAsync(FileEntry.From(new FileInfo(videoPath)));
            await Task.Delay(3000);
            var vp = _vp ?? throw new InvalidOperationException("no LibVLC player");

            var pos = AppWindow.Position;
            var size = AppWindow.Size;
            using var grab = new ScreenGrabber(pos.X + size.Width / 2 - 96, pos.Y + size.Height / 2 - 96, 192, 192);
            var fast = Environment.GetEnvironmentVariable("FILEMASTER_VLC_FASTSEEK") != "0";
            log.AppendLine($"LibVLC, fast-seek={fast}, video: {Path.GetFileName(videoPath)}  window {size.Width}x{size.Height}  duration {Fmt.Duration(TimeSpan.FromMilliseconds(vp.Length))}");

            await MeasureAsync("playing, Time = X", grab, log, paused: false,
                setPaused: p => vp.SetPause(p), seekTo: s => vp.Time = (long)(s * 1000));
            await MeasureAsync("paused,  Time = X", grab, log, paused: true,
                setPaused: p => vp.SetPause(p), seekTo: s => vp.Time = (long)(s * 1000));
        }
        catch (Exception ex)
        {
            log.AppendLine("VISUAL BENCH ERROR: " + ex);
        }

        File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-visual.txt"), log.ToString());
    }

    /// <summary>FILEMASTER_BENCH_REOPEN=&lt;video&gt;: opens, closes and reopens the viewer (screenshots are taken externally).</summary>
    /// <summary>FILEMASTER_BENCH_FULLSCREEN=&lt;video&gt;: fullscreen video; presses 5 then Right; screenshots are taken externally.</summary>
    private async Task RunFullscreenBenchAsync(string videoPath)
    {
        Activate();
        await Task.Delay(1000);
        await OpenViewerAsync(FileEntry.From(new FileInfo(videoPath)));   // t ~ 1 s
        await Task.Delay(1500);
        ToggleFullscreen();             // t ~ 2.5 s  -> only the video, bar hidden
        await Task.Delay(2500);
        ViewerChar('5');                // t ~ 5 s    -> bar shows at once at 50%
        await Task.Delay(300);
        Perform(VAct.SeekFwd);          // t ~ 5.3 s
        await Task.Delay(4500);         // bar fades out ~1.1 s after the last seek
        ToggleFullscreen();             // t ~ 9.8 s  -> normal chrome again
        await Task.Delay(2500);
    }

    /// <summary>
    /// FILEMASTER_BENCH_RESIZE=&lt;file&gt;: selects the file, then resizes the window through several sizes, logging the preview
    /// pane size, the hex font and the decoded image width after each (%TEMP%\filemaster-resize.txt); screenshots externally.
    /// </summary>
    private async Task RunResizeBenchAsync(string file)
    {
        var log = new StringBuilder();
        if (AppWindow.Presenter is OverlappedPresenter op) op.IsAlwaysOnTop = true;
        Activate();
        await Task.Delay(800);
        await NavigateAsync(Path.GetDirectoryName(file), file);
        await Task.Delay(1500);

        void Snapshot(string label) => log.AppendLine(
            $"{label,-18} pane {PreviewHost.ActualWidth:0}x{PreviewHost.ActualHeight:0} DIP | text font {PreviewText.FontSize} (hex: {_hexBytes is not null}, first line {(_hexBytes is not null ? PreviewText.Text.Split('\n')[0].Length : 0)} chars) | " +
            $"image source #{(PreviewImage.Source is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(PreviewImage.Source))}, visible: {PreviewImage.Visibility}");

        Snapshot("start");
        foreach (var (w, h) in new[] { (1500, 900), (1000, 700), (2300, 1200), (1300, 800) })
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(w, h));
            await Task.Delay(120);
            Snapshot($"{w}x{h} +120ms");     // right after the resize: live layout, content not yet re-rendered
            await Task.Delay(1500);
            Snapshot($"{w}x{h} settled");    // after the debounce: content re-rendered at the new size
        }

        File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-resize.txt"), log.ToString());
    }

    /// <summary>FILEMASTER_BENCH_FONTS=1: replaces the window content with the same sample text in many fonts/sizes (screenshot externally).</summary>
    private async Task RunFontBenchAsync()
    {
        if (AppWindow.Presenter is OverlappedPresenter op) op.IsAlwaysOnTop = true;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1500, 980));
        Activate();

        // code sample (with ligature-prone operators) and hex rows; compared against the list text (Segoe UI 16) on the first row
        const string code = "if (a != b && x >= 0) { return items.Select(i => i.Id).ToList(); }  // -> == <= !== ===\nvar n = await Task.Run(() => Load(path)); foreach (var f in files) Console.WriteLine($\"{f}\");";
        const string hex = "00000050  69 73 20 70 72 6F 67 72  61 6D 20 63 61 6E 6E 6F  is program canno\n00000060  74 20 62 65 20 72 75 6E  20 69 6E 20 44 4F 53 20  t be run in DOS ";
        var variants = new (string Family, double Size, string Color, bool Hex)[]
        {
            ("Segoe UI", 16, "#000000", false),     // reference: how file names look
            ("Consolas", 14, "#000000", false),     // current code/text preview
            ("Fira Code", 13, "#000000", false),
            ("Fira Code", 14, "#000000", false),
            ("Fira Code", 15, "#000000", false),
            ("Fira Code Retina", 14, "#000000", false),
            ("Fira Code Light", 14, "#000000", false),
            ("Fira Code Medium", 14, "#000000", false),
            ("Fira Code", 14, "#000000", false),  // the installed copy (reference)
            ("ms-appx:///Assets/Fonts/FiraCode-Regular.ttf#Fira Code, Consolas", 14, "#000000", false),          // bundled copy, regular
            ("ms-appx:///Assets/Fonts/FiraCode-Bold-TEST.ttf#Fira Code", 14, "#000000", false),                  // proof: must look BOLD if the file is really loaded
            ("ms-appx:///Assets/Fonts/DoesNotExist.ttf#Nope, Consolas", 14, "#000000", false),                   // fallback proof: must look like Consolas
            ("Fira Code", 16, "#404040", true),
        };

        var panel = new StackPanel { Padding = new Thickness(20, 14, 20, 10), Spacing = 2 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Rasterization scale {Root.XamlRoot.RasterizationScale}   |   window {AppWindow.Size.Width}x{AppWindow.Size.Height}",
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), FontSize = 12,
        });
        foreach (var (family, size, color, isHex) in variants)
        {
            var row = new Grid { ColumnSpacing = 14, Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = $"{family} {size} {color}", FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var c = Microsoft.UI.ColorHelper.FromArgb(255, Convert.ToByte(color.Substring(1, 2), 16), Convert.ToByte(color.Substring(3, 2), 16), Convert.ToByte(color.Substring(5, 2), 16));
            var t = new TextBlock
            {
                Text = family == "Segoe UI" ? "idman641build3.exe      appverifUI.dll      DumpStack.log      Windows" : isHex ? hex : code,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(family),
                FontSize = size,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(c),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(t, 1);
            row.Children.Add(t);
            panel.Children.Add(row);
        }

        Content = panel;
        await Task.Delay(5000);
    }

    /// <summary>
    /// FILEMASTER_BENCH_GRID=&lt;folder or archive&gt;: selects it, times the grid and its thumbnails (log in %TEMP%\filemaster-grid.txt),
    /// then cycles the view modes every 2.6 s (screenshots are taken externally; the saved view mode is not touched).
    /// </summary>
    private async Task RunGridBenchAsync(string target)
    {
        var log = new StringBuilder();
        if (AppWindow.Presenter is OverlappedPresenter op) op.IsAlwaysOnTop = true;
        Activate();
        await Task.Delay(800);

        var sw = Stopwatch.StartNew();
        await NavigateAsync(Path.GetDirectoryName(target.TrimEnd('\\')), target);
        log.AppendLine($"navigate + list parent: {sw.ElapsedMilliseconds} ms");

        sw.Restart();
        while (_gridItems is null && sw.ElapsedMilliseconds < 8000) await Task.Delay(5);
        log.AppendLine($"selection -> grid items on screen: {sw.ElapsedMilliseconds} ms ({_gridItems?.Count} items)");

        sw.Restart();
        var shown = _gridItems?.Take(Spec(_viewMode).Cap).Where(e => !e.IsVirtual).ToList() ?? new List<FileEntry>();
        while (shown.Any(e => e.Thumb is null) && sw.ElapsedMilliseconds < 15000) await Task.Delay(20);
        log.AppendLine($"all {shown.Count} thumbnails loaded ({_viewMode}): {sw.ElapsedMilliseconds} ms (still missing: {shown.Count(e => e.Thumb is null)})");
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-grid.txt"), log.ToString());

        foreach (var m in new[] { ViewMode.Large, ViewMode.ExtraLarge, ViewMode.Medium, ViewMode.Small, ViewMode.List, ViewMode.Details, ViewMode.Tiles })
        {
            _viewMode = m; UpdateViewModeUi(); RenderGrid();
            await Task.Delay(2600);
        }
    }

    /// <summary>FILEMASTER_BENCH_OPEN=&lt;file&gt;: selects the file (right-pane preview at ~3 s), opens the viewer at ~4 s.</summary>
    private async Task RunOpenBenchAsync(string filePath)
    {
        if (AppWindow.Presenter is OverlappedPresenter op) op.IsAlwaysOnTop = true;
        Activate();
        await Task.Delay(800);
        await NavigateAsync(Path.GetDirectoryName(filePath), filePath);
        await Task.Delay(2500);                       // t ~ 3.3 s: preview pane
        await OpenViewerAsync(_view[Math.Max(0, _index)]);
        await Task.Delay(int.TryParse(Environment.GetEnvironmentVariable("FILEMASTER_BENCH_HOLD"), out var hold) ? hold : 1500);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "filemaster-layout.txt"),
            $"host {ViewerHost.ActualWidth:0}x{ViewerHost.ActualHeight:0}; scroll viewport {ViewerScroll.ViewportWidth:0}x{ViewerScroll.ViewportHeight:0} " +
            $"extent {ViewerScroll.ExtentWidth:0}x{ViewerScroll.ExtentHeight:0} offset {ViewerScroll.HorizontalOffset:0},{ViewerScroll.VerticalOffset:0} zoom {ViewerScroll.ZoomFactor}; " +
            $"canvas {ViewerCanvas.ActualWidth:0}x{ViewerCanvas.ActualHeight:0} image set {ViewerImage.Width:0}x{ViewerImage.Height:0} actual {ViewerImage.ActualWidth:0}x{ViewerImage.ActualHeight:0} " +
            $"hAlign {ViewerImage.HorizontalAlignment} stretch {ViewerImage.Stretch}");
        await Task.Delay(2000);                       // t ~ 4 s onwards: viewer
    }

    private async Task RunReopenBenchAsync(string videoPath)
    {
        if (AppWindow.Presenter is OverlappedPresenter op) op.IsAlwaysOnTop = true;
        Activate();
        await Task.Delay(1000);
        var entry = FileEntry.From(new FileInfo(videoPath));
        await OpenViewerAsync(entry);   // t ~ 1 s
        await Task.Delay(2500);
        ViewerChar('5');                // t ~ 3.5 s: should jump to 50%
        await Task.Delay(3500);
        CloseViewer();                  // t ~ 7 s
        await Task.Delay(1500);
        await OpenViewerAsync(entry);   // t ~ 8.5 s
        await Task.Delay(7000);
    }

    private async Task MeasureAsync(string name, ScreenGrabber grab, StringBuilder log, bool paused,
        Action<bool> setPaused, Action<double> seekTo)
    {
        log.AppendLine($"\n== {name} (ms from setting Position to the picture changing) ==");
        var results = new List<string>();

        for (int i = 0; i < 6; i++)
        {
            setPaused(paused);
            await Task.Delay(800);

            var samples = new List<(long Ts, double Diff)>();
            using var cts = new CancellationTokenSource();
            var worker = Task.Run(() =>
            {
                var prev = new byte[grab.Length];
                bool have = false;
                while (!cts.IsCancellationRequested)
                {
                    var buf = grab.Grab();
                    long ts = Stopwatch.GetTimestamp();
                    if (have)
                    {
                        long sum = 0;
                        for (int k = 0; k < buf.Length; k += 4) sum += Math.Abs(buf[k] - prev[k]) + Math.Abs(buf[k + 1] - prev[k + 1]) + Math.Abs(buf[k + 2] - prev[k + 2]);
                        samples.Add((ts, sum / (buf.Length / 4 * 3.0)));
                    }

                    Buffer.BlockCopy(buf, 0, prev, 0, buf.Length);
                    have = true;
                    Thread.Sleep(1);
                }
            });

            await Task.Delay(500);
            long t0 = Stopwatch.GetTimestamp();
            seekTo(40 + i * 97);
            await Task.Delay(1500);
            cts.Cancel();
            await worker;

            double baseMax = samples.Where(s => s.Ts < t0).Select(s => s.Diff).DefaultIfEmpty(0).Max();
            double thr = paused ? 4 : Math.Max(baseMax * 3, 10);
            var hit = samples.Where(s => s.Ts > t0 && s.Diff > thr).Select(s => ((long Ts, double Diff)?)s).FirstOrDefault();
            double maxAfter = samples.Where(s => s.Ts > t0).Select(s => s.Diff).DefaultIfEmpty(0).Max();
            results.Add(hit is { } h
                ? $"  #{i + 1}: {(h.Ts - t0) * 1000.0 / Stopwatch.Frequency:0} ms  (frames sampled: {samples.Count}, threshold {thr:0.0})"
                : $"  #{i + 1}: no visible change (baseline max {baseMax:0.0}, max after {maxAfter:0.0}, samples {samples.Count})");
        }

        foreach (var r in results) log.AppendLine(r);
    }

    private sealed class ScreenGrabber : IDisposable
    {
        private readonly int _x, _y, _w, _h;
        private readonly IntPtr _screen, _mem, _bmp, _old;
        private readonly byte[] _buffer;

        public int Length => _buffer.Length;

        public ScreenGrabber(int x, int y, int w, int h)
        {
            _x = x; _y = y; _w = w; _h = h;
            _screen = GetDC(IntPtr.Zero);
            _mem = CreateCompatibleDC(_screen);
            _bmp = CreateCompatibleBitmap(_screen, w, h);
            _old = SelectObject(_mem, _bmp);
            _buffer = new byte[w * h * 4];
        }

        public byte[] Grab()
        {
            BitBlt(_mem, 0, 0, _w, _h, _screen, _x, _y, 0x00CC0020);
            SelectObject(_mem, _old);
            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = _w,
                biHeight = -_h,
                biPlanes = 1,
                biBitCount = 32,
            };
            GetDIBits(_mem, _bmp, 0, (uint)_h, _buffer, ref bmi, 0);
            SelectObject(_mem, _bmp);
            return _buffer;
        }

        public void Dispose()
        {
            SelectObject(_mem, _old);
            DeleteObject(_bmp);
            DeleteDC(_mem);
            ReleaseDC(IntPtr.Zero, _screen);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes; public ushort biBitCount;
            public uint biCompression; public uint biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter;
            public uint biClrUsed; public uint biClrImportant;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bmi, uint usage);
    }
}
