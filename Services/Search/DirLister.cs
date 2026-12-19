using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FileMaster.Services.Search;

/// <summary>One listed entry; the name lives in <see cref="ListBuffer.Names"/>.</summary>
internal struct RawEntry
{
    public int Start;
    public int Len;
    public FileAttributes Attr;
    public uint Tag;
    public long Size;

    public readonly bool IsDirectory => (Attr & FileAttributes.Directory) != 0;
    public readonly bool IsSystem => (Attr & FileAttributes.System) != 0;

    /// Junctions and symlinks (name surrogates) are listed but never descended into: they loop (the profile's
    /// "Application Data" points back at AppData) or leave the indexed tree. Cloud placeholders (OneDrive, iCloud)
    /// are reparse points too, but not name surrogates, so they are still walked.
    public readonly bool IsLink => (Attr & FileAttributes.ReparsePoint) != 0 && (Tag & 0x20000000) != 0;
}

/// <summary>Per-thread reusable listing buffer, so listing a folder allocates nothing.</summary>
internal sealed class ListBuffer
{
    public char[] Names = new char[16 * 1024];
    public int NamesLen;
    public RawEntry[] Items = new RawEntry[512];
    public int Count;

    public ReadOnlySpan<char> Name(in RawEntry e) => Names.AsSpan(e.Start, e.Len);

    public void Clear() { NamesLen = 0; Count = 0; }

    public void Add(ReadOnlySpan<char> name, uint attr, uint tag, long size)
    {
        if (NamesLen + name.Length > Names.Length) Array.Resize(ref Names, Math.Max(Names.Length * 2, NamesLen + name.Length));
        if (Count == Items.Length) Array.Resize(ref Items, Items.Length * 2);
        name.CopyTo(Names.AsSpan(NamesLen));
        Items[Count++] = new RawEntry { Start = NamesLen, Len = name.Length, Attr = (FileAttributes)attr, Tag = tag, Size = size };
        NamesLen += name.Length;
    }
}

/// <summary>
/// Folder listing via FindFirstFileExW (FindExInfoBasic skips the 8.3 name, LARGE_FETCH asks for bigger batches).
/// Measured against FileSystemEnumerable in the search benchmark; also the only way to see reparse tags.
/// </summary>
internal static class DirLister
{
    [InlineArray(260)]
    private struct Name260 { private ushort _e; }

    [InlineArray(14)]
    private struct Name14 { private ushort _e; }

    // ushort (not char) arrays keep the struct blittable, so the marshaller pins it instead of copying.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Win32FindData
    {
        public uint Attributes;
        public ulong Created, Accessed, Written;
        public uint SizeHigh, SizeLow, Reserved0, Reserved1;
        public Name260 FileName;
        public Name14 AlternateName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = false, ExactSpelling = true)]
    private static extern nint FindFirstFileExW(string fileName, int infoLevel, ref Win32FindData data, int searchOp, nint filter, int flags);

    [DllImport("kernel32.dll", SetLastError = false, ExactSpelling = true)]
    private static extern int FindNextFileW(nint handle, ref Win32FindData data);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int FindClose(nint handle);

    private const int FindExInfoBasic = 1;
    private const int FindFirstExLargeFetch = 2;

    /// <summary>Lists <paramref name="dir"/> into <paramref name="buf"/> (cleared first). False if it can't be read.</summary>
    public static bool List(string dir, ListBuffer buf)
    {
        buf.Clear();
        var pattern = dir.EndsWith('\\') ? dir + "*" : dir + "\\*";
        if (pattern.Length >= 250 && !pattern.StartsWith(@"\\?\", StringComparison.Ordinal))
            pattern = pattern.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + pattern[2..] : @"\\?\" + pattern;

        var data = default(Win32FindData);
        var h = FindFirstFileExW(pattern, FindExInfoBasic, ref data, 0, 0, FindFirstExLargeFetch);
        if (h == -1) return false;
        try
        {
            do
            {
                var full = MemoryMarshal.Cast<ushort, char>(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<Name260, ushort>(ref data.FileName), 260));
                int n = full.IndexOf('\0');
                var name = n < 0 ? full : full[..n];
                if (name.Length == 0 || (name[0] == '.' && (name.Length == 1 || (name.Length == 2 && name[1] == '.')))) continue;
                buf.Add(name, data.Attributes, data.Reserved0, ((long)data.SizeHigh << 32) | data.SizeLow);
            } while (FindNextFileW(h, ref data) != 0);
        }
        finally { FindClose(h); }
        return true;
    }

    /// <summary>
    /// Work-queue walk on dedicated threads: no per-level barrier, so one slow folder never stalls the rest.
    /// <paramref name="visit"/> lists its folder with the thread's own buffer and calls enqueue for subfolders to walk.
    /// A folder is always visited after the visit that enqueued it, so parents precede children in anything appended.
    /// </summary>
    public static void ParallelWalk<T>(IEnumerable<T> start, Action<T, ListBuffer, Action<T>> visit, int threads,
                                       CancellationToken ct = default)
    {
        var queue = new ConcurrentQueue<T>(start);
        int outstanding = queue.Count;
        if (outstanding == 0) return;
        threads = Math.Max(1, threads);
        using var sem = new SemaphoreSlim(outstanding);
        int stopped = 0;

        void Stop()
        {
            if (Interlocked.Exchange(ref stopped, 1) == 0) sem.Release(threads);
        }

        using var reg = ct.Register(Stop);

        void Worker()
        {
            var buf = new ListBuffer();
            Action<T> enqueue = item =>
            {
                Interlocked.Increment(ref outstanding);
                queue.Enqueue(item);
                sem.Release();
            };
            while (true)
            {
                sem.Wait();
                if (Volatile.Read(ref stopped) != 0 || !queue.TryDequeue(out var item)) return;
                try { visit(item, buf, enqueue); }
                catch { /* an unreadable or vanished folder only loses its own subtree */ }
                if (Interlocked.Decrement(ref outstanding) == 0) Stop();
            }
        }

        if (threads == 1) { Worker(); return; }
        var pool = new Thread[threads - 1];
        for (int i = 0; i < pool.Length; i++)
        {
            pool[i] = new Thread(Worker) { IsBackground = true, Name = "fm-walk" };
            pool[i].Start();
        }
        Worker();
        foreach (var t in pool) t.Join();
    }

    public static int DefaultThreads => Math.Clamp(Environment.ProcessorCount, 4, 32);
}
