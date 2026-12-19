using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using FileMaster.Models;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FileMaster.Services;

/// <summary>
/// Shell file-type icons, the same ones Explorer shows. Icons are looked up per extension
/// (no disk access) and cached; .exe/.lnk/.ico and drives get per-file icons.
/// </summary>
public static class IconService
{
    internal sealed record RawIcon(byte[] Pixels, int Width, int Height);

    private static readonly Dictionary<string, ImageSource> Ready = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> PerFileExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".lnk", ".ico", ".url", ".scr", ".msi", ".appref-ms" };

    /// <summary>Assigns <see cref="FileEntry.Icon"/> for every entry. Call from the UI thread.</summary>
    public static async Task ApplyAsync(IReadOnlyList<FileEntry> entries, CancellationToken ct)
    {
        try
        {
            int sinceYield = 0;
            foreach (var e in entries)
            {
                ct.ThrowIfCancellationRequested();

                var (key, path, attrs, useAttrs) = Describe(e);
                if (!Ready.TryGetValue(key, out var source))
                {
                    var raw = await Task.Run(() => Extract(path, attrs, useAttrs), ct);
                    ct.ThrowIfCancellationRequested();
                    if (raw is null) continue;
                    source = ToBitmap(raw);
                    Ready[key] = source;
                }

                e.Icon = source;
                if (++sinceYield % 200 == 0) await Task.Yield();
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    /// <summary>Icon for a path that has no FileEntry (picker rows). Same per-type cache as the lists.</summary>
    public static async Task<ImageSource?> ForPathAsync(string path, bool isDirectory)
    {
        var probe = new FileEntry
        {
            Name = System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path,
            FullPath = path,
            Kind = isDirectory ? (path.TrimEnd('\\').Length == 2 ? FileKind.Drive : FileKind.Directory) : FileKinds.Classify(path),
        };
        var (key, p, attrs, useAttrs) = Describe(probe);
        if (Ready.TryGetValue(key, out var source)) return source;
        try
        {
            var raw = await Task.Run(() => Extract(p, attrs, useAttrs));
            if (raw is null) return null;
            return Ready[key] = ToBitmap(raw);
        }
        catch { return null; }
    }

    private static (string Key, string Path, uint Attrs, bool UseAttrs) Describe(FileEntry e)
    {
        if (e.Kind == FileKind.Drive) return ("drive:" + e.FullPath, e.FullPath, 0, false);
        if (e.Kind == FileKind.Directory) return ("dir", "folder", FileAttributeDirectory, true);

        var ext = System.IO.Path.GetExtension(e.Name);
        if (PerFileExtensions.Contains(ext)) return ("file:" + e.FullPath, e.FullPath, 0, false);
        return ("ext:" + ext, "file" + ext, FileAttributeNormal, true);
    }

    internal static BitmapSource ToBitmap(RawIcon raw)
    {
        var bmp = new WriteableBitmap(raw.Width, raw.Height);
        using var stream = bmp.PixelBuffer.AsStream();
        stream.Write(raw.Pixels, 0, raw.Pixels.Length);
        bmp.Invalidate();
        return bmp;
    }

    private static RawIcon? Extract(string path, uint attrs, bool useAttrs)
    {
        var info = new SHFILEINFO();
        uint flags = SHGFI_ICON | SHGFI_LARGEICON | (useAttrs ? SHGFI_USEFILEATTRIBUTES : 0);
        var result = SHGetFileInfo(path, attrs, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;

        try { return ToPixels(info.hIcon); }
        finally { DestroyIcon(info.hIcon); }
    }

    private static RawIcon? ToPixels(IntPtr hIcon)
    {
        if (!GetIconInfo(hIcon, out var ii) || ii.hbmColor == IntPtr.Zero) return null;
        try
        {
            if (GetObject(ii.hbmColor, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0) return null;
            int w = bm.bmWidth, h = bm.bmHeight;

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
                if (GetDIBits(hdc, ii.hbmColor, 0, (uint)h, px, ref bmi, 0) == 0) return null;

                bool hasAlpha = false;
                for (int i = 3; i < px.Length; i += 4)
                    if (px[i] != 0) { hasAlpha = true; break; }

                if (hasAlpha)
                {
                    // WriteableBitmap expects premultiplied BGRA.
                    for (int i = 0; i < px.Length; i += 4)
                    {
                        int a = px[i + 3];
                        if (a == 255) continue;
                        px[i] = (byte)(px[i] * a / 255);
                        px[i + 1] = (byte)(px[i + 1] * a / 255);
                        px[i + 2] = (byte)(px[i + 2] * a / 255);
                    }
                }
                else
                {
                    // Legacy icon without alpha: derive transparency from the AND mask.
                    var mask = new byte[w * h * 4];
                    var maskInfo = bmi;
                    GetDIBits(hdc, ii.hbmMask, 0, (uint)h, mask, ref maskInfo, 0);
                    for (int i = 0; i < px.Length; i += 4)
                        px[i + 3] = (byte)(mask[i] == 0 ? 255 : 0);
                }

                return new RawIcon(px, w, h);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, hdc);
            }
        }
        finally
        {
            DeleteObject(ii.hbmColor);
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
        }
    }

    // ---------------------------------------------------------------- native

    private const uint SHGFI_ICON = 0x100;
    private const uint SHGFI_LARGEICON = 0x0;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x10;
    private const uint FileAttributeNormal = 0x80;
    private const uint FileAttributeDirectory = 0x10;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO info, uint cb, uint flags);

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO info);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int cb, out BITMAP bm);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits,
        ref BITMAPINFOHEADER bmi, uint usage);
}
