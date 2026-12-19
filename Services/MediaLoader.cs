using System.Text;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace FileMaster.Services;

/// <summary>Image, PDF, thumbnail and text-head loading shared by the preview pane and the full viewer.</summary>
public static class MediaLoader
{
    public static async Task<BitmapImage> LoadBitmapAsync(string path, int decodeWidth = 0)
    {
        var bmp = new BitmapImage();
        if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ras = fs.AsRandomAccessStream();
        await bmp.SetSourceAsync(ras);
        return bmp;
    }

    public static async Task<PdfDocument> OpenPdfAsync(string path)
    {
        // Open with FILE_SHARE_DELETE: a StorageFile-based load keeps the handle without it, which made the
        // Recycle Bin move of a previewed PDF fail with "file in use".
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return await PdfDocument.LoadFromStreamAsync(fs.AsRandomAccessStream());
    }

    public static async Task<BitmapImage> RenderPdfPageAsync(PdfDocument doc, uint index, uint pixelWidth)
    {
        using var page = doc.GetPage(index);
        using var ms = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(ms, new PdfPageRenderOptions { DestinationWidth = pixelWidth });
        ms.Seek(0);
        var bmp = new BitmapImage();
        await bmp.SetSourceAsync(ms);
        return bmp;
    }

    /// <summary>Reads the first <paramref name="maxBytes"/> of a file (for the hex view).</summary>
    public static Task<byte[]> ReadHeadBytesAsync(string path, int maxBytes, CancellationToken ct) =>
        Task.Run(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
            var buf = new byte[(int)Math.Min(maxBytes, fs.Length)];
            int read = 0;
            while (read < buf.Length)
            {
                int n = fs.Read(buf, read, buf.Length - read);
                if (n <= 0) break;
                read += n;
            }

            ct.ThrowIfCancellationRequested();
            return read == buf.Length ? buf : buf[..read];
        }, ct);

    /// <param name="imageOnly">Return null when Windows only has a generic icon for the file (not a real thumbnail).</param>
    public static async Task<BitmapImage?> ThumbnailAsync(string path, uint size, bool imageOnly = false)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, size, ThumbnailOptions.UseCurrentScale);
            if (thumb is null) return null;
            if (imageOnly && thumb.Type != ThumbnailType.Image) return null;
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(thumb);
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reads up to <paramref name="maxBytes"/> as text. Returns null when the file looks binary.</summary>
    public static Task<string?> ReadTextHeadAsync(string path, int maxBytes, CancellationToken ct) =>
        Task.Run<string?>(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
            var buf = new byte[maxBytes];
            int n = fs.Read(buf, 0, maxBytes);
            ct.ThrowIfCancellationRequested();
            if (n == 0) return "";

            Encoding enc;
            int skip = 0;
            if (n >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF) { enc = Encoding.UTF8; skip = 3; }
            else if (n >= 2 && buf[0] == 0xFF && buf[1] == 0xFE) { enc = Encoding.Unicode; skip = 2; }
            else if (n >= 2 && buf[0] == 0xFE && buf[1] == 0xFF) { enc = Encoding.BigEndianUnicode; skip = 2; }
            else
            {
                int check = Math.Min(n, 8192);
                for (int i = 0; i < check; i++)
                    if (buf[i] == 0) return null;
                enc = Encoding.UTF8;
            }

            return enc.GetString(buf, skip, n - skip).Replace("\t", "    ").Replace("\r\n", "\n");
        }, ct);
}
