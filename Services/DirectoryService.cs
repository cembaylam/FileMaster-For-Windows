using System.Runtime.InteropServices;
using FileMaster.Models;

namespace FileMaster.Services;

public enum SortMode { Name, Size, Modified, Extension }

public static class DirectoryService
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    private sealed class EntryComparer : IComparer<FileEntry>
    {
        public int Compare(FileEntry? a, FileEntry? b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a is null) return -1;
            if (b is null) return 1;
            if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            return StrCmpLogicalW(a.Name, b.Name);
        }
    }

    private static readonly EntryComparer Comparer = new();

    /// <summary>The macOS sort keys (natural, alphabetical, modified, created, extension, size), optional folders-first.</summary>
    public static void Sort(List<FileEntry> list, Keys.SortBy by, bool reverse, bool dirsFirst) =>
        list.Sort((a, b) =>
        {
            if (dirsFirst && a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            int r = by switch
            {
                Keys.SortBy.Size => a.Size.CompareTo(b.Size),
                Keys.SortBy.Modified => a.Modified.CompareTo(b.Modified),
                Keys.SortBy.Created => a.Created.CompareTo(b.Created),
                Keys.SortBy.Extension => string.Compare(Path.GetExtension(a.Name), Path.GetExtension(b.Name), StringComparison.OrdinalIgnoreCase),
                Keys.SortBy.Alphabetical => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                _ => StrCmpLogicalW(a.Name, b.Name),
            };
            if (r == 0 && by != Keys.SortBy.Natural) r = StrCmpLogicalW(a.Name, b.Name);
            return reverse ? -r : r;
        });

    public static void Sort(List<FileEntry> list, SortMode mode, bool reverse) =>
        list.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            int r = mode switch
            {
                SortMode.Size => a.Size.CompareTo(b.Size),
                SortMode.Modified => a.Modified.CompareTo(b.Modified),
                SortMode.Extension => StrCmpLogicalW(Path.GetExtension(a.Name), Path.GetExtension(b.Name)),
                _ => StrCmpLogicalW(a.Name, b.Name),
            };
            if (reverse) r = -r;
            return r != 0 || mode == SortMode.Name ? r : StrCmpLogicalW(a.Name, b.Name);
        });

    public static Task<List<FileEntry>> ListAsync(string path, bool showHidden, CancellationToken ct) =>
        Task.Run(() =>
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = false,
                ReturnSpecialDirectories = false,
                AttributesToSkip = showHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
                BufferSize = 64 * 1024,
            };

            var list = new List<FileEntry>();
            foreach (var fi in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
            {
                ct.ThrowIfCancellationRequested();
                list.Add(FileEntry.From(fi));
            }

            list.Sort(Comparer);
            return list;
        }, ct);

    public static List<FileEntry> Drives()
    {
        var list = new List<FileEntry>();
        foreach (var d in DriveInfo.GetDrives())
        {
            string label = "";
            long size = 0;
            try
            {
                if (d.IsReady) { label = d.VolumeLabel; size = d.TotalSize; }
            }
            catch { }

            var root = d.Name.TrimEnd('\\');
            list.Add(new FileEntry
            {
                Name = string.IsNullOrEmpty(label) ? root : $"{root}  {label}",
                FullPath = d.Name,
                Kind = FileKind.Drive,
                Size = size,
            });
        }

        return list;
    }
}
