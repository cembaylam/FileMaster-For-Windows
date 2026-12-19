namespace FileMaster.Services.Search;

/// <summary>
/// fzf-like subsequence scoring for pickers (fuzzy find in subtree, recent folders, help). Higher is better.
/// Case-insensitive; bonuses for matches at path/word starts, camel humps and consecutive runs.
/// </summary>
public static class Fuzzy
{
    /// <summary>Query → lower-cased, space-free form for <see cref="TryScore"/>.</summary>
    public static string Prepare(string query) => Matcher.Prepare(query);

    public static bool TryScore(ReadOnlySpan<char> query, ReadOnlySpan<char> candidate, out int score)
    {
        score = 0;
        if (query.IsEmpty) return true;
        int qi = 0, run = 0, lastMatch = -1;
        char prev = '\\'; // treat the start as after a separator
        for (int i = 0; i < candidate.Length; i++)
        {
            char raw = candidate[i];
            if (Matcher.Lower(raw) == query[qi])
            {
                int s = 1;
                if (prev is '\\' or '/') s += 8;
                else if (prev is ' ' or '_' or '-' or '.') s += 6;
                else if (char.IsLetter(prev) && char.IsUpper(raw)) s += 5; // camelCase
                if (lastMatch == i - 1) { run++; s += 3 * run; } else run = 0;
                score += s;
                lastMatch = i;
                if (++qi == query.Length)
                {
                    // Prefer shorter candidates and matches in the file name over those in the folders.
                    score = score * 4 - candidate.Length / 8 + (candidate.LastIndexOfAny('\\', '/') < lastMatch ? 20 : 0);
                    return true;
                }
            }
            prev = raw;
        }
        return false;
    }
}
