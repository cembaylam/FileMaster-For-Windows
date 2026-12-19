using System.Diagnostics;

namespace FileMaster.Services;

/// <summary>Ordered by priority when a folder aggregates its children.</summary>
public enum GitMark : byte { Ignored, Untracked, Modified, Renamed, Added, Deleted, Conflicted }

/// <summary>Git status markers for the lists (port of the macOS FMCore/Git/GitStatus.swift): one
/// <c>git status --porcelain -z</c> per repo, run off the UI thread, mapped onto a folder's entries by name with folders
/// aggregating their children.</summary>
public static class GitStatus
{
    public static string Letter(GitMark m) => m switch
    {
        GitMark.Ignored => "!",
        GitMark.Untracked => "?",
        GitMark.Modified => "M",
        GitMark.Renamed => "R",
        GitMark.Added => "A",
        GitMark.Deleted => "D",
        _ => "U",
    };

    public sealed class Snapshot(string root, Dictionary<string, GitMark> marks)
    {
        public string Root { get; } = root;

        /// <summary>Marks for the entries of <paramref name="dir"/> keyed by entry name; <c>All</c> is set when the folder
        /// itself lies inside an untracked/ignored folder, so every entry shares that mark.</summary>
        public (Dictionary<string, GitMark> ByName, GitMark? All) MarksIn(string dir)
        {
            var output = new Dictionary<string, GitMark>(StringComparer.OrdinalIgnoreCase);
            string prefix;
            var d = dir.TrimEnd('\\');
            if (string.Equals(d, Root, StringComparison.OrdinalIgnoreCase)) prefix = "";
            else if (d.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase)) prefix = d[(Root.Length + 1)..].Replace('\\', '/') + "/";
            else return (output, null);

            foreach (var (path, mark) in marks)
            {
                if (path.EndsWith('/') && prefix.Length > 0 && prefix.StartsWith(path, StringComparison.OrdinalIgnoreCase)) return (new(), mark);
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var rest = path.AsSpan(prefix.Length);
                int slash = rest.IndexOf('/');
                var name = (slash < 0 ? rest : rest[..slash]).ToString();
                if (name.Length == 0) continue;
                output[name] = output.TryGetValue(name, out var had) && had > mark ? had : mark;
            }
            return (output, null);
        }
    }

    /// <summary>Nearest ancestor (or self) containing <c>.git</c>, or null.</summary>
    public static string? RepoRoot(string? dir)
    {
        for (var p = dir?.TrimEnd('\\'); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
        {
            var git = Path.Combine(p.Length == 2 && p[1] == ':' ? p + "\\" : p, ".git");
            if (Directory.Exists(git) || File.Exists(git)) return p;
        }
        return null;
    }

    private static readonly Lazy<string?> GitExe = new(() =>
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var exe = Path.Combine(dir.Trim('"'), "git.exe");
                if (File.Exists(exe)) return exe;
            }
            catch { }
        }
        var pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd", "git.exe");
        return File.Exists(pf) ? pf : null;
    });

    /// <summary>Runs git status; null if git is missing, fails or takes over 5 s. Blocking: call from a background task.</summary>
    public static Snapshot? Take(string root)
    {
        if (GitExe.Value is not { } git) return null;
        try
        {
            var psi = new ProcessStartInfo(git)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            };
            foreach (var a in new[] { "-C", root, "--no-optional-locks", "status", "--porcelain=v1", "-z", "--untracked-files=normal" })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            p.ErrorDataReceived += (_, _) => { };
            p.BeginErrorReadLine();
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return null; }
            return p.ExitCode == 0 ? new Snapshot(root.TrimEnd('\\'), Parse(read.Result)) : null;
        }
        catch { return null; }
    }

    private static Dictionary<string, GitMark> Parse(string data)
    {
        var marks = new Dictionary<string, GitMark>(StringComparer.OrdinalIgnoreCase);
        var records = data.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < records.Length; i++)
        {
            var r = records[i];
            if (r.Length <= 3) continue;
            char x = r[0], y = r[1];
            var path = r[3..];
            GitMark mark;
            if (x == '?' && y == '?') mark = GitMark.Untracked;
            else if (x == '!' && y == '!') mark = GitMark.Ignored;
            else if (x == 'U' || y == 'U' || (x == 'A' && y == 'A') || (x == 'D' && y == 'D')) mark = GitMark.Conflicted;
            else if (x == 'R') { mark = GitMark.Renamed; i++; } // rename records carry the old path as the next record
            else if (x == 'A') mark = GitMark.Added;
            else if (x == 'D' || y == 'D') mark = GitMark.Deleted;
            else mark = GitMark.Modified;
            marks[path] = mark;
        }
        return marks;
    }
}
