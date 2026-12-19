using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace FileMaster.Services.Search;

/// <summary>One line found by <see cref="ContentSearch"/>; <see cref="Path"/> is relative to the search root.</summary>
public readonly record struct ContentHit(string Path, int Line, string Text);

public enum ContentEngine { Auto, Ripgrep, BuiltIn }

/// <summary>
/// Text search in a subtree. Uses ripgrep when it is installed (respects .gitignore, smart case, regex); otherwise a
/// built-in parallel search with the same contract: literal or regex (linear-time NonBacktracking), smart case,
/// binary files and files over <see cref="MaxFileBytes"/> skipped, at most 20 hits per file.
/// </summary>
public static class ContentSearch
{
    public const int MaxHitsPerFile = 20;
    public const int MaxLineChars = 300;
    public const long MaxFileBytes = 16 << 20;

    /// <summary>Full path of rg.exe, or null to always use the built-in search. Detected once; settable.</summary>
    public static string? RipgrepPath { get; set; } = FindRipgrep();

    private static string? FindRipgrep()
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // Package-manager shim folders that are not always on PATH for GUI apps started before an install.
        dirs.Add(Path.Combine(local, @"Microsoft\WinGet\Links"));
        dirs.Add(Path.Combine(profile, @"scoop\shims"));
        dirs.Add(Path.Combine(profile, @".cargo\bin"));
        dirs.Add(@"C:\ProgramData\chocolatey\bin");
        foreach (var d in dirs)
        {
            try
            {
                var p = Path.Combine(d, "rg.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// Streams hits in batches (a batch per ~16 ms of results). Cancelling stops the search and kills rg.
    /// </summary>
    public static IAsyncEnumerable<ContentHit[]> SearchAsync(string query, string root, bool showHidden,
                                                              CancellationToken ct = default, int limit = 2000,
                                                              ContentEngine engine = ContentEngine.Auto)
    {
        var ch = Channel.CreateUnbounded<ContentHit>(new UnboundedChannelOptions { SingleReader = true });
        var rg = engine == ContentEngine.BuiltIn ? null : RipgrepPath;
        if (engine == ContentEngine.Ripgrep && rg == null) throw new InvalidOperationException("ripgrep not found");
        _ = Task.Run(async () =>
        {
            try
            {
                if (query.Length == 0) return;
                if (rg != null) await RunRipgrep(rg, query, root, showHidden, ch.Writer, limit, ct).ConfigureAwait(false);
                else RunBuiltIn(query, root, showHidden, ch.Writer, limit, ct);
            }
            catch (OperationCanceledException) { }
            finally { ch.Writer.TryComplete(); }
        }, CancellationToken.None);
        return Batches(ch.Reader, ct);
    }

    private static async IAsyncEnumerable<ContentHit[]> Batches(ChannelReader<ContentHit> reader,
                                                                [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        bool first = true;
        var list = new List<ContentHit>();
        while (true)
        {
            try
            {
                if (!await reader.WaitToReadAsync(ct).ConfigureAwait(true)) yield break;
            }
            catch (OperationCanceledException) { yield break; }
            // The first hits show at once; after that, coalesce so a fast search does not flood the UI.
            if (!first)
            {
                try { await Task.Delay(16, ct).ConfigureAwait(true); }
                catch (OperationCanceledException) { yield break; }
            }
            first = false;
            while (reader.TryRead(out var hit)) list.Add(hit);
            yield return list.ToArray();
            list.Clear();
        }
    }

    private static async Task RunRipgrep(string rg, string query, string root, bool showHidden, ChannelWriter<ContentHit> outp,
                                         int limit, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(rg)
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in new[] { "--line-number", "--no-heading", "--color=never", "--smart-case", "--no-messages",
                                  $"--max-count={MaxHitsPerFile}", $"--max-columns={MaxLineChars}", "--max-columns-preview",
                                  "--glob=!.git" })
            psi.ArgumentList.Add(a);
        if (showHidden) psi.ArgumentList.Add("--hidden");
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(query);
        // An explicit path: without one rg searches stdin whenever it is a pipe.
        psi.ArgumentList.Add(".");

        using var p = Process.Start(psi);
        if (p == null) return;
        p.ErrorDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        try
        {
            int count = 0;
            while (count < limit && await p.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                // Relative paths can't contain ':' on Windows, so "path:line:text" splits unambiguously.
                int a = line.IndexOf(':');
                if (a <= 0) continue;
                int b = line.IndexOf(':', a + 1);
                if (b < 0 || !int.TryParse(line.AsSpan(a + 1, b - a - 1), out int n)) continue;
                var path = line[..a];
                if (path.StartsWith(@".\", StringComparison.Ordinal)) path = path[2..];
                outp.TryWrite(new ContentHit(path, n, Clip(line.AsSpan(b + 1))));
                count++;
            }
        }
        finally
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
            catch { }
        }
    }

    private static string Clip(ReadOnlySpan<char> line)
    {
        line = line.Trim();
        if (line.Length > MaxLineChars) line = line[..MaxLineChars];
        return line.IsEmpty ? " " : new string(line);
    }

    /// <summary>Literal unless the query has regex metacharacters and compiles; smart case like rg.</summary>
    private static (string? Literal, Regex? Regex, StringComparison Cmp) Compile(string query)
    {
        bool ignoreCase = !query.Any(char.IsUpper);
        var cmp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (query.AsSpan().IndexOfAny(@"\^$.|?*+()[]{}") >= 0)
        {
            try
            {
                var opts = RegexOptions.NonBacktracking | RegexOptions.Multiline | RegexOptions.CultureInvariant;
                if (ignoreCase) opts |= RegexOptions.IgnoreCase;
                return (null, new Regex(query, opts), cmp);
            }
            catch (ArgumentException) { }
        }
        return (query, null, cmp);
    }

    private static void RunBuiltIn(string query, string root, bool showHidden, ChannelWriter<ContentHit> outp, int limit,
                                   CancellationToken ct)
    {
        var (literal, regex, cmp) = Compile(query);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int count = 0;

        DirLister.ParallelWalk<string>([""], (rel, buf, enqueue) =>
        {
            if (cts.IsCancellationRequested) return;
            if (!DirLister.List(rel.Length == 0 ? root : Path.Join(root, rel), buf)) return;
            var files = new List<string>();
            for (int k = 0; k < buf.Count; k++)
            {
                ref var e = ref buf.Items[k];
                if (Walker.Skips(buf, e, showHidden)) continue;
                var path = rel.Length == 0 ? new string(buf.Name(e)) : string.Concat(rel, "\\", buf.Name(e));
                if (e.IsDirectory)
                {
                    // No .gitignore support here: skip the usual build output instead.
                    if (!e.IsLink && !FileIndex.NoDescendNames.Contains(path[(path.LastIndexOf('\\') + 1)..])) enqueue(path);
                }
                else if (e.Size > 0 && e.Size <= MaxFileBytes) files.Add(path);
            }
            foreach (var f in files)
            {
                if (cts.IsCancellationRequested) return;
                var hits = SearchFile(Path.Join(root, f), f, literal, regex, cmp);
                if (hits == null) continue;
                foreach (var h in hits)
                {
                    int c = Interlocked.Increment(ref count);
                    if (c > limit) { cts.Cancel(); return; }
                    outp.TryWrite(h);
                }
            }
        }, DirLister.DefaultThreads, cts.Token);
    }

    private static List<ContentHit>? SearchFile(string full, string rel, string? literal, Regex? regex, StringComparison cmp)
    {
        byte[]? bytes = null;
        char[]? chars = null;
        try
        {
            using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            long len = fs.Length;
            if (len == 0 || len > MaxFileBytes) return null;
            bytes = ArrayPool<byte>.Shared.Rent((int)len);
            int n = 0;
            // Binary check on the first 8 KB before reading the rest.
            int head = (int)Math.Min(len, 8192);
            while (n < head) { int r = fs.Read(bytes, n, head - n); if (r <= 0) break; n += r; }
            var span = bytes.AsSpan(0, n);
            Encoding enc;
            int skip = 0;
            if (span.Length >= 2 && span[0] == 0xFF && span[1] == 0xFE) { enc = Encoding.Unicode; skip = 2; }
            else if (span.Length >= 2 && span[0] == 0xFE && span[1] == 0xFF) { enc = Encoding.BigEndianUnicode; skip = 2; }
            else
            {
                if (span.IndexOf((byte)0) >= 0) return null;
                enc = Encoding.UTF8;
                if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF) skip = 3;
            }
            while (n < len) { int r = fs.Read(bytes, n, (int)len - n); if (r <= 0) break; n += r; }
            chars = ArrayPool<char>.Shared.Rent(enc.GetMaxCharCount(n - skip));
            int cn = enc.GetChars(bytes, skip, n - skip, chars, 0);
            return Scan(chars.AsSpan(0, cn), rel, literal, regex, cmp);
        }
        catch { return null; }
        finally
        {
            if (bytes != null) ArrayPool<byte>.Shared.Return(bytes);
            if (chars != null) ArrayPool<char>.Shared.Return(chars);
        }
    }

    /// <summary>Whole-buffer search (vectorized IndexOf), line numbers counted only between hits.</summary>
    private static List<ContentHit>? Scan(ReadOnlySpan<char> text, string rel, string? literal, Regex? regex, StringComparison cmp)
    {
        List<ContentHit>? hits = null;
        int line = 1, counted = 0, pos = 0;
        while (pos < text.Length)
        {
            int at;
            if (literal != null)
            {
                int i = text[pos..].IndexOf(literal, cmp);
                if (i < 0) break;
                at = pos + i;
            }
            else
            {
                at = -1;
                foreach (var m in regex!.EnumerateMatches(text[pos..])) { at = pos + m.Index; break; }
                if (at < 0) break;
            }
            int ls = text[..at].LastIndexOf('\n') + 1;
            int le = text[at..].IndexOf('\n');
            le = le < 0 ? text.Length : at + le;
            line += text[counted..ls].Count('\n');
            counted = ls;
            (hits ??= []).Add(new ContentHit(rel, line, Clip(text[ls..le].TrimEnd('\r'))));
            if (hits.Count >= MaxHitsPerFile) break;
            pos = le + 1;
        }
        return hits;
    }
}
