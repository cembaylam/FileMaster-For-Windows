using System.Text;
using FileMaster.Models;
using SharpCompress.Archives;
using SharpCompress.Readers;

namespace FileMaster.Services;

/// <summary>
/// Lists the contents of archives (zip, 7z, rar, tar, tar.gz/tgz, tar.bz2, tar.xz, gz, bz2, xz, jar, nupkg...) without
/// extracting anything: as an indented folder tree (text, for the viewer) or as top-level items (for the preview grid).
/// cab/iso and encrypted-header archives are not listable.
/// </summary>
public static class ArchivePreview
{
    public sealed record Result(string Text, string Caption);

    /// <summary>Items for the preview grid. <see cref="Items"/> is null when <see cref="Message"/> explains why not.</summary>
    public sealed record ItemsResult(List<FileEntry>? Items, string Caption, string? Message);

    private const int MaxEntries = 50_000;
    private const long MaxStreamArchiveBytes = 300L * 1024 * 1024; // .tar.gz & co must be decompressed to be listed

    private sealed class Node
    {
        public string Name = "";
        public bool IsDir;
        public long Size;
        public readonly Dictionary<string, Node> Children = new(StringComparer.OrdinalIgnoreCase);
    }

    public static Task<Result?> ListAsync(string path, int maxLines, CancellationToken ct) =>
        Task.Run(() => List(path, maxLines, ct), ct);

    public static Task<ItemsResult?> ListItemsAsync(string path, int maxItems, CancellationToken ct) =>
        Task.Run(() => ListItems(path, maxItems, ct), ct);

    // ---------------------------------------------------------------- tree text (viewer)

    private static Result? List(string path, int maxLines, CancellationToken ct)
    {
        var kind = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        try
        {
            var root = Load(path, ct, out bool truncated);
            long total = Sum(root, out int files, out int folders);

            var sb = new StringBuilder();
            sb.Append($"{files:N0} file(s), {folders:N0} folder(s) · {Fmt.Size(total)} unpacked");
            if (truncated) sb.Append($" · first {MaxEntries:N0} entries only");
            sb.Append("\n\n");

            int width = Math.Min(64, Math.Max(20, Widest(root, 0) + 2));
            int lines = 0;
            Print(root, 0, sb, width, ref lines, maxLines, ct);
            if (lines >= maxLines) sb.Append("…  (listing cut off here, open it with Space to see more)\n");

            return new Result(sb.ToString(), $"{kind} archive · {files:N0} file(s) · {Fmt.Size(new FileInfo(path).Length)}");
        }
        catch (OperationCanceledException) { throw; }
        catch (NotSupportedException) { return null; }                       // cab, iso, unknown format
        catch (SharpCompress.Common.InvalidFormatException) { return null; }
        catch (Exception ex) { return new Result(Describe(ex), $"{kind} archive"); }
    }

    // ---------------------------------------------------------------- top-level items (preview grid)

    private static ItemsResult? ListItems(string path, int maxItems, CancellationToken ct)
    {
        var kind = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        try
        {
            var root = Load(path, ct, out _);
            long total = Sum(root, out int files, out int folders);

            var items = root.Children.Values
                .OrderByDescending(n => n.IsDir)
                .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                .Take(maxItems)
                .Select(n => new FileEntry
                {
                    Name = n.Name,
                    FullPath = path + "::" + n.Name,
                    Kind = n.IsDir ? FileKind.Directory : FileKinds.Classify(n.Name),
                    Size = n.Size,
                    IsVirtual = true,
                })
                .ToList();

            return new ItemsResult(items,
                $"{kind} archive · {files:N0} file(s), {folders:N0} folder(s) · {Fmt.Size(total)} unpacked", null);
        }
        catch (OperationCanceledException) { throw; }
        catch (NotSupportedException) { return null; }
        catch (SharpCompress.Common.InvalidFormatException) { return null; }
        catch (Exception ex) { return new ItemsResult(null, $"{kind} archive", Describe(ex)); }
    }

    private static string Describe(Exception ex) =>
        ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) || ex is System.Security.Cryptography.CryptographicException
            ? "This archive is password protected, its file list cannot be shown."
            : "Cannot list this archive: " + ex.Message;

    // ---------------------------------------------------------------- reading + tree

    private static Node Load(string path, CancellationToken ct, out bool truncated)
    {
        var entries = new List<(string Path, bool IsDir, long Size)>();
        truncated = false;
        Read(path, entries, ct, ref truncated);

        var root = new Node { IsDir = true };
        foreach (var (p, isDir, size) in entries)
        {
            var parts = p.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            var node = root;
            for (int i = 0; i < parts.Length; i++)
            {
                bool last = i == parts.Length - 1;
                if (!node.Children.TryGetValue(parts[i], out var child))
                    node.Children[parts[i]] = child = new Node { Name = parts[i], IsDir = !last || isDir };
                node = child;
            }

            if (!isDir && parts.Length > 0) node.Size = size;
        }

        return root;
    }

    private static void Read(string path, List<(string, bool, long)> entries, CancellationToken ct, ref bool truncated)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var name = Path.GetFileName(path).ToLowerInvariant();

        bool compressedStream = name.EndsWith(".tar.gz") || name.EndsWith(".tgz") || name.EndsWith(".tar.bz2") || name.EndsWith(".tbz2")
            || name.EndsWith(".tar.xz") || name.EndsWith(".txz") || name.EndsWith(".gz") || name.EndsWith(".bz2") || name.EndsWith(".xz");

        if (compressedStream)
        {
            if (fs.Length > MaxStreamArchiveBytes)
                throw new InvalidOperationException($"This compressed archive is larger than {MaxStreamArchiveBytes / 1024 / 1024} MB and would have to be fully decompressed to list it.");

            using var reader = ReaderFactory.OpenReader(fs);
            while (reader.MoveToNextEntry())
            {
                ct.ThrowIfCancellationRequested();
                var e = reader.Entry;
                entries.Add((e.Key ?? "", e.IsDirectory, e.Size));
                if (entries.Count >= MaxEntries) { truncated = true; break; }
            }

            return;
        }

        using var archive = ArchiveFactory.OpenArchive(fs);
        foreach (var e in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            entries.Add((e.Key ?? "", e.IsDirectory, e.Size));
            if (entries.Count >= MaxEntries) { truncated = true; break; }
        }
    }

    private static long Sum(Node n, out int files, out int folders)
    {
        files = 0; folders = 0;
        long total = 0;
        foreach (var c in n.Children.Values)
        {
            if (c.IsDir)
            {
                folders++;
                long sub = Sum(c, out int f, out int d);
                c.Size = sub; files += f; folders += d; total += sub;
            }
            else { files++; total += c.Size; }
        }

        return total;
    }

    private static int Widest(Node n, int depth)
    {
        int w = 0;
        foreach (var c in n.Children.Values)
        {
            w = Math.Max(w, depth * 2 + c.Name.Length + (c.IsDir ? 1 : 0));
            if (c.IsDir) w = Math.Max(w, Widest(c, depth + 1));
        }

        return w;
    }

    private static void Print(Node n, int depth, StringBuilder sb, int width, ref int lines, int maxLines, CancellationToken ct)
    {
        // folders first, then files, each alphabetical
        foreach (var c in n.Children.Values.OrderByDescending(x => x.IsDir).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (lines >= maxLines) return;
            ct.ThrowIfCancellationRequested();

            var label = new string(' ', depth * 2) + c.Name + (c.IsDir ? "\\" : "");
            if (label.Length > width) label = label[..(width - 1)] + "…";
            sb.Append(label.PadRight(width)).Append(Fmt.Size(c.Size).PadLeft(10)).Append('\n');
            lines++;

            if (c.IsDir) Print(c, depth + 1, sb, width, ref lines, maxLines, ct);
        }
    }
}
