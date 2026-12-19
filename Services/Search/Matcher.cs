using System.Runtime.CompilerServices;

namespace FileMaster.Services.Search;

/// <summary>
/// Rider-style name matching: exact > prefix > substring (word start beats middle) > word/camel-hump initials
/// ("mwx" → MainWindow.xaml, "fun bar" → function_bar) > plain subsequence. Within a tier, shorter names and tighter
/// matches win. Case-insensitive (invariant lower-casing per UTF-16 char). Queries go through <see cref="Prepare"/>.
/// </summary>
public static class Matcher
{
    private static readonly char[] FoldTable = BuildFold();

    private static char[] BuildFold()
    {
        var t = new char[65536];
        for (int c = 0; c < t.Length; c++) t[c] = char.ToLowerInvariant((char)c);
        // Turkish keyboard: "istanbul" should find İstanbul and "kirmizi" Kırmızı (invariant casing leaves both alone).
        t['\u0130'] = 'i';
        t['\u0131'] = 'i';
        return t;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static char Lower(char c) => c < 128 ? ((uint)(c - 'A') <= 'Z' - 'A' ? (char)(c | 0x20) : c) : FoldTable[c];

    /// <summary>Lower-cased query without spaces ("fun bar" matches function_bar by humps).</summary>
    public static string Prepare(string q)
    {
        var sb = new System.Text.StringBuilder(q.Length);
        foreach (var c in q)
            if (c != ' ') sb.Append(Lower(c));
        return sb.ToString();
    }

    /// Bit per character class of an already lower-cased char: lets the index reject most names with one AND.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Bit(char l)
    {
        if ((uint)(l - 'a') <= 25) return 1UL << (l - 'a');
        if ((uint)(l - '0') <= 9) return 1UL << (26 + l - '0');
        return l switch
        {
            '.' => 1UL << 36,
            '_' => 1UL << 37,
            '-' => 1UL << 38,
            _ => l >= 128 ? 1UL << 40 : 1UL << 39,
        };
    }

    /// <summary>Set when the raw name has a non-ASCII char ('İ' folds to ASCII 'i' but still sets it).</summary>
    internal const ulong NonAsciiBit = 1UL << 40;

    internal static ulong Mask(ReadOnlySpan<char> s)
    {
        ulong m = 0;
        foreach (var c in s) m |= Bit(Lower(c)) | (c >= 128 ? NonAsciiBit : 0);
        return m;
    }

    private const byte Other = 0, Sep = 1, LowerC = 2, UpperC = 3, Digit = 4, Letter = 5;

    /// Char classes for the word-start test: a table lookup instead of a chain of comparisons in the hump search.
    private static readonly byte[] ClassTable = BuildClasses();

    private static byte[] BuildClasses()
    {
        var t = new byte[65536];
        for (int i = 0; i < t.Length; i++)
        {
            char c = (char)i;
            t[i] = c is ' ' or '_' or '-' or '.' or '/' or '\\' or '(' or '[' ? Sep
                : (uint)(c - '0') <= 9 ? Digit
                : char.IsLower(c) ? LowerC
                : char.IsUpper(c) ? UpperC
                : char.IsLetterOrDigit(c) ? Letter
                : Other;
        }
        return t;
    }

    /// <summary>Word start: first char, after a separator, a lower→Upper camel hump, or a letter↔digit boundary.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWordStart(byte p, byte c)
    {
        if (p == Sep) return c != Sep;
        if (p == LowerC && c == UpperC) return true;
        return (p == Digit) != (c == Digit) && p >= LowerC && c >= LowerC;
    }

    /// <summary>Score of <paramref name="name"/> for a prepared query; false when it does not match.</summary>
    public static bool TryScore(ReadOnlySpan<char> name, ReadOnlySpan<char> q, out int score) =>
        TryScore(name, q, System.Text.Ascii.IsValid(name), out score);

    /// <summary>
    /// <paramref name="ascii"/>: the name is pure ASCII, so the vectorized ordinal-ignore-case searches give exactly
    /// the same answer as the per-char fold (names on a whole drive average 50-90 chars; this is the hot path).
    /// </summary>
    internal static bool TryScore(ReadOnlySpan<char> name, ReadOnlySpan<char> q, bool ascii, out int score)
    {
        score = 0;
        int len = name.Length, ql = q.Length;
        if (ql == 0) return true;
        if (ql > len) return false;
        int lengthPenalty = Math.Min(len, 200);

        int at = ascii ? name.IndexOf(q, StringComparison.OrdinalIgnoreCase) : Find(name, q);
        if (at >= 0)
        {
            if (at == 0 && ql == len) { score = 1_000_000; return true; }
            if (at == 0)
            {
                // "readme" on README.md ranks like exact when only the extension differs.
                score = (name[ql] == '.' ? 950_000 : 800_000) - lengthPenalty;
                return true;
            }
            score = (IsWordStart(ClassTable[name[at - 1]], ClassTable[name[at]]) ? 600_000 : 450_000) - lengthPenalty - Math.Min(at, 100);
            return true;
        }

        // Both remaining tiers need the query as an ordered subsequence: this test spares most names the hump search.
        if (!IsSubsequence(name, q, ascii)) return false;

        int gaps = Humps(name, q, default);
        if (gaps >= 0) { score = 300_000 - lengthPenalty - gaps * 4; return true; }

        // Plain subsequence, scored by how clustered it is. At most 3 separate runs: letters scattered across a long
        // name are noise, not a match. A constant limit keeps matching prefix-closed, which narrowing relies on.
        int qi = 0, first = -1, runs = 0, prev = -2;
        for (int i = 0; i < len; i++)
        {
            if (Lower(name[i]) != q[qi]) continue;
            if (first < 0) first = i;
            if (prev != i - 1 && ++runs > 3) return false;
            prev = i;
            if (++qi == ql)
            {
                score = 100_000 - lengthPenalty - (i - first) * 2 - runs * 20;
                return true;
            }
        }
        return false;
    }

    private static bool IsSubsequence(ReadOnlySpan<char> n, ReadOnlySpan<char> q, bool ascii)
    {
        if (ascii)
        {
            foreach (char c in q)
            {
                int j = (uint)(c - 'a') <= 25 ? n.IndexOfAny(c, (char)(c - 32)) : n.IndexOf(c);
                if (j < 0) return false;
                n = n[(j + 1)..];
            }
            return true;
        }
        for (int i = 0, k = 0; i < n.Length; i++)
            if (Lower(n[i]) == q[k] && ++k == q.Length) return true;
        return false;
    }

    /// <summary>Case-insensitive substring search (query already lower-cased); -1 if absent.</summary>
    internal static int Find(ReadOnlySpan<char> n, ReadOnlySpan<char> q)
    {
        int len = n.Length, ql = q.Length;
        if (ql > len) return -1;
        char q0 = q[0];
        for (int i = 0; i <= len - ql; i++)
        {
            if (Lower(n[i]) != q0) continue;
            int k = 1;
            while (k < ql && Lower(n[i + k]) == q[k]) k++;
            if (k == ql) return i;
        }
        return -1;
    }

    /// <summary>
    /// Each query char either continues the current run or starts at a later word start. Backtracks (bounded), so
    /// "fbarv" still finds Function|Bar|View. Returns the number of skipped word starts (lower is tighter), -1 if none.
    /// </summary>
    internal static int Humps(ReadOnlySpan<char> n, ReadOnlySpan<char> q, Span<int> positions)
    {
        int budget = 2000;
        // Whether a (query char, name position) state can finish does not depend on the gaps so far, so failed
        // states are remembered: names full of word starts (hashes, digit runs) no longer re-explore them.
        int bits = q.Length * (n.Length + 1);
        Span<ulong> failed = bits <= 64 * 64 ? stackalloc ulong[(bits + 63) >> 6] : default;
        failed.Clear();
        return Go(n, q, positions, failed, 0, 0, false, 0, ref budget);
    }

    private static int Go(ReadOnlySpan<char> n, ReadOnlySpan<char> q, Span<int> pos, Span<ulong> failed, int qi, int from,
                          bool inRun, int gaps, ref int budget)
    {
        if (qi == q.Length) return gaps;
        int state = qi * (n.Length + 1) + from;
        if (inRun && !failed.IsEmpty && (failed[state >> 6] & (1UL << state)) != 0) return -1;
        if (--budget < 0) return -1;
        if (inRun && from < n.Length && Lower(n[from]) == q[qi])
        {
            if (!pos.IsEmpty) pos[qi] = from;
            int g = Go(n, q, pos, failed, qi + 1, from + 1, true, gaps, ref budget);
            if (g >= 0) return g;
        }
        int skipped = 0;
        char want = q[qi];
        // The previous char's class is carried along, so each word-start test is one table load.
        byte prev = from == 0 ? Sep : ClassTable[n[from - 1]];
        for (int i = from; i < n.Length; i++)
        {
            byte c = ClassTable[n[i]];
            bool ws = i == 0 || IsWordStart(prev, c);
            prev = c;
            if (!ws) continue;
            if (Lower(n[i]) == want)
            {
                if (!pos.IsEmpty) pos[qi] = i;
                int g = Go(n, q, pos, failed, qi + 1, i + 1, true, gaps + skipped, ref budget);
                if (g >= 0) return g;
            }
            skipped++;
        }
        if (inRun && !failed.IsEmpty && budget >= 0) failed[state >> 6] |= 1UL << state;
        return -1;
    }

    /// <summary>
    /// Indices (UTF-16, so usable directly on the displayed string) of the matched characters, replaying the tier
    /// that matched. <paramref name="preparedQuery"/> comes from <see cref="Prepare"/>.
    /// </summary>
    public static int[] Positions(string name, string preparedQuery)
    {
        var q = preparedQuery.AsSpan();
        if (q.IsEmpty || q.Length > name.Length) return [];
        int at = Find(name, q);
        if (at >= 0)
        {
            var r = new int[q.Length];
            for (int i = 0; i < r.Length; i++) r[i] = at + i;
            return r;
        }
        var pos = new int[q.Length];
        if (Humps(name, q, pos) >= 0) return pos;
        var outp = new List<int>(q.Length);
        for (int i = 0, qi = 0; i < name.Length && qi < q.Length; i++)
            if (Lower(name[i]) == q[qi]) { outp.Add(i); qi++; }
        return outp.Count == q.Length ? outp.ToArray() : [];
    }

    /// <summary>Sorted positions → contiguous (start, length) runs, e.g. for highlighted text runs.</summary>
    public static List<(int Start, int Length)> Runs(int[] positions)
    {
        var runs = new List<(int, int)>();
        foreach (var p in positions)
        {
            if (runs.Count > 0 && runs[^1].Item1 + runs[^1].Item2 == p) runs[^1] = (runs[^1].Item1, runs[^1].Item2 + 1);
            else runs.Add((p, 1));
        }
        return runs;
    }

    /// <summary>A folder-filter part matches a folder name: substring or camel humps.</summary>
    internal static bool FolderMatches(ReadOnlySpan<char> n, ReadOnlySpan<char> q, bool ascii = false) =>
        !n.IsEmpty && ((ascii ? n.IndexOf(q, StringComparison.OrdinalIgnoreCase) : Find(n, q)) >= 0 ||
                       (IsSubsequence(n, q, ascii) && Humps(n, q, default) >= 0));
}
