using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace FileMaster.Services.Search;

/// <summary>One entry found by <see cref="Walker"/>; <see cref="Path"/> is relative to the walk root.</summary>
public readonly record struct WalkHit(string Path, bool IsDirectory, long Size);

/// <summary>
/// Recursive listing for name search and fuzzy find in a subtree. Folders are listed on all cores from a FIFO work
/// queue, so shallow results arrive first. Skips node_modules and .git, never follows junctions/symlinks and,
/// unless showHidden, skips hidden/system entries (dot-names count as hidden).
/// </summary>
public static class Walker
{
    internal static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase) { "node_modules", ".git", "$RECYCLE.BIN" };
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SkipSpan = SkipNames.GetAlternateLookup<ReadOnlySpan<char>>();

    internal static bool Skips(ListBuffer buf, in RawEntry e, bool showHidden)
    {
        var name = buf.Name(e);
        if (SkipSpan.Contains(name)) return true;
        return !showHidden && ((e.Attr & (FileAttributes.Hidden | FileAttributes.System)) != 0 || name[0] == '.');
    }

    /// <summary>
    /// Calls <paramref name="onBatch"/> (serialized, from worker threads) every <paramref name="batch"/> hits or
    /// 50 ms, whichever comes first. Stops at <paramref name="limit"/> hits or on cancellation.
    /// </summary>
    public static void Walk(string root, bool showHidden, Action<WalkHit[]> onBatch, CancellationToken ct = default,
                            int limit = 500_000, int batch = 2000)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var gate = new object();
        var pending = new List<WalkHit>(batch);
        var clock = Stopwatch.StartNew();
        long lastFlush = 0;
        int count = 0;

        void FlushLocked()
        {
            if (pending.Count == 0) return;
            onBatch(pending.ToArray());
            pending.Clear();
            lastFlush = clock.ElapsedMilliseconds;
        }

        DirLister.ParallelWalk<string>([""], (rel, buf, enqueue) =>
        {
            if (cts.IsCancellationRequested) return;
            if (!DirLister.List(rel.Length == 0 ? root : Path.Join(root, rel), buf)) return;
            var hits = new List<WalkHit>(buf.Count);
            for (int k = 0; k < buf.Count; k++)
            {
                ref var e = ref buf.Items[k];
                if (Skips(buf, e, showHidden)) continue;
                var path = rel.Length == 0 ? new string(buf.Name(e)) : string.Concat(rel, "\\", buf.Name(e));
                hits.Add(new WalkHit(path, e.IsDirectory, e.Size));
                if (e.IsDirectory && !e.IsLink) enqueue(path);
            }
            lock (gate)
            {
                if (cts.IsCancellationRequested) return;
                int room = limit - count;
                if (hits.Count > room) hits.RemoveRange(room, hits.Count - room);
                pending.AddRange(hits);
                count += hits.Count;
                if (count >= limit) { FlushLocked(); cts.Cancel(); return; }
                if (pending.Count >= batch || clock.ElapsedMilliseconds - lastFlush >= 50) FlushLocked();
            }
        }, DirLister.DefaultThreads, cts.Token);

        lock (gate)
            if (!ct.IsCancellationRequested) FlushLocked();
    }

    /// <summary><see cref="Walk"/> as an async stream; consume with await foreach on the UI thread.</summary>
    public static IAsyncEnumerable<WalkHit[]> WalkAsync(string root, bool showHidden, CancellationToken ct = default,
                                                         int limit = 500_000, int batch = 2000)
    {
        var ch = Channel.CreateUnbounded<WalkHit[]>(new UnboundedChannelOptions { SingleReader = true });
        _ = Task.Run(() =>
        {
            try { Walk(root, showHidden, b => ch.Writer.TryWrite(b), ct, limit, batch); }
            finally { ch.Writer.TryComplete(); }
        }, CancellationToken.None);
        return ReadAll(ch.Reader, ct);
    }

    /// <summary>Cancellation ends the stream quietly (no exception), like <see cref="ContentSearch.SearchAsync"/>.</summary>
    private static async IAsyncEnumerable<T> ReadAll<T>(ChannelReader<T> reader, [EnumeratorCancellation] CancellationToken ct)
    {
        while (true)
        {
            try
            {
                if (!await reader.WaitToReadAsync(ct).ConfigureAwait(true)) yield break;
            }
            catch (OperationCanceledException) { yield break; }
            while (!ct.IsCancellationRequested && reader.TryRead(out var item)) yield return item;
        }
    }

    /// <summary>Total size and count of regular files under <paramref name="root"/>. Follows no junctions/symlinks.</summary>
    public static (long Bytes, int Files) TotalSize(string root, CancellationToken ct = default)
    {
        long bytes = 0;
        int files = 0;
        DirLister.ParallelWalk<string>([root], (dir, buf, enqueue) =>
        {
            if (!DirLister.List(dir, buf)) return;
            long b = 0;
            int f = 0;
            for (int k = 0; k < buf.Count; k++)
            {
                ref var e = ref buf.Items[k];
                if (!e.IsDirectory) { b += e.Size; f++; }
                else if (!e.IsLink) enqueue(Path.Join(dir, buf.Name(e)));
            }
            Interlocked.Add(ref bytes, b);
            Interlocked.Add(ref files, f);
        }, DirLister.DefaultThreads, ct);
        return (bytes, files);
    }
}
