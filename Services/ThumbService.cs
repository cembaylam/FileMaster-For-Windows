using System.Runtime.InteropServices;
using FileMaster.Models;

namespace FileMaster.Services;

/// <summary>
/// Explorer-quality thumbnails and large icons through <c>IShellItemImageFactory</c>: the same call Explorer uses, so images,
/// videos, PDFs, Office files and folders (with their content peek) look exactly like in Explorer's large-icon view.
/// Runs on background threads, four at a time, and is cancelled as soon as the user moves on.
/// </summary>
public static class ThumbService
{
    private const int Parallelism = 4;

    public static async Task LoadAsync(IReadOnlyList<FileEntry> items, int pixelSize, CancellationToken ct)
    {
        var queue = new Queue<FileEntry>(items.Where(e => e.ThumbPx < pixelSize));

        async Task Worker()
        {
            while (true)
            {
                FileEntry? e;
                lock (queue) { if (!queue.TryDequeue(out e)) return; }
                ct.ThrowIfCancellationRequested();

                var raw = await Task.Run(() => Extract(e.FullPath, pixelSize), ct);
                ct.ThrowIfCancellationRequested();
                if (raw is null) continue;

                e.Thumb = IconService.ToBitmap(raw);   // back on the UI thread
                e.ThumbPx = pixelSize;
            }
        }

        await Task.WhenAll(Enumerable.Range(0, Parallelism).Select(_ => Worker()));
    }

    /// <summary>One thumbnail at up to <paramref name="px"/> x <paramref name="px"/> (aspect ratio kept), null if Windows has none.</summary>
    public static async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapSource?> GetAsync(string path, int px, CancellationToken ct)
    {
        var raw = await Task.Run(() => Extract(path, px), ct);
        ct.ThrowIfCancellationRequested();
        return raw is null ? null : IconService.ToBitmap(raw);   // after the await: back on the UI thread
    }

    private static IconService.RawIcon? Extract(string path, int px)
    {
        IShellItemImageFactory? factory = null;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
            int hr = factory.GetImage(new SIZE { cx = px, cy = px }, 0 /* resize to fit, thumbnail else icon */, out var hbm);
            if (hr != 0 || hbm == IntPtr.Zero) return null;
            try { return ToRaw(hbm); }
            finally { DeleteObject(hbm); }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    private static IconService.RawIcon? ToRaw(IntPtr hbm)
    {
        if (GetObject(hbm, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        if (w <= 0 || h <= 0) return null;

        var hdc = GetDC(IntPtr.Zero);
        try
        {
            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down
                biPlanes = 1,
                biBitCount = 32,
            };
            var px = new byte[w * h * 4];
            if (GetDIBits(hdc, hbm, 0, (uint)h, px, ref bmi, 0) == 0) return null;

            bool hasAlpha = false;
            for (int i = 3; i < px.Length; i += 4)
                if (px[i] != 0) { hasAlpha = true; break; }
            if (!hasAlpha)
                for (int i = 3; i < px.Length; i += 4) px[i] = 255;

            return new IconService.RawIcon(px, w, h);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage([In, MarshalAs(UnmanagedType.Struct)] SIZE size, [In] int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx; public int cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType; public int bmWidth; public int bmHeight; public int bmWidthBytes;
        public ushort bmPlanes; public ushort bmBitsPixel; public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes; public ushort biBitCount;
        public uint biCompression; public uint biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter;
        public uint biClrUsed; public uint biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int cb, out BITMAP bm);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bmi, uint usage);
}
