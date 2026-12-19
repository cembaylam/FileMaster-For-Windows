namespace FileMaster.Services;

public static class FileOps
{
    public static string UniquePath(string dir, string name)
    {
        var candidate = Path.Combine(dir, name);
        if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;

        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 2; ; i++)
        {
            candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    /// <summary>Copies or moves the sources into <paramref name="destDir"/>; returns the paths that were created. Name clashes
    /// get " (2)" etc. unless <paramref name="overwrite"/> (macOS P) replaces the existing item. <paramref name="progress"/> gets
    /// the number of top-level items done.</summary>
    public static Task<List<string>> PasteAsync(IReadOnlyList<string> sources, string destDir, bool move, bool overwrite = false,
        Action<int>? progress = null, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var created = new List<string>();
            int done = 0;
            foreach (var src in sources)
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(src.TrimEnd('\\'));
                bool isDir = Directory.Exists(src);
                var srcDir = Path.GetDirectoryName(src.TrimEnd('\\'));

                if (move && string.Equals(srcDir, destDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    continue;

                if (isDir && (destDir.TrimEnd('\\') + "\\").StartsWith(src.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Cannot copy a folder into itself.");

                string dest;
                if (overwrite && !string.Equals(srcDir, destDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    dest = Path.Combine(destDir, name);
                    if (Directory.Exists(dest)) Directory.Delete(dest, true);
                    else if (File.Exists(dest)) File.Delete(dest);
                }
                else dest = UniquePath(destDir, name);

                if (isDir)
                {
                    if (move && SameRoot(src, dest)) Directory.Move(src, dest);
                    else
                    {
                        CopyDirectory(src, dest, ct);
                        if (move) Directory.Delete(src, true);
                    }
                }
                else if (move) File.Move(src, dest);
                else File.Copy(src, dest);

                created.Add(dest);
                progress?.Invoke(++done);
            }

            return created;
        }, ct);

    private static bool SameRoot(string a, string b) =>
        string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);

    private static void CopyDirectory(string src, string dest, CancellationToken ct)
    {
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.EnumerateFiles(src))
        {
            ct.ThrowIfCancellationRequested();
            File.Copy(f, Path.Combine(dest, Path.GetFileName(f)));
        }
        foreach (var d in Directory.EnumerateDirectories(src))
            CopyDirectory(d, Path.Combine(dest, Path.GetFileName(d)), ct);
    }

    /// <summary>Symbolic link (macOS "-"): needs Developer Mode or admin on Windows, so a failure falls back to a .lnk shortcut.</summary>
    public static string Link(string target, string destDir)
    {
        var name = Path.GetFileName(target.TrimEnd('\\'));
        var dest = UniquePath(destDir, name);
        try
        {
            if (Directory.Exists(target)) Directory.CreateSymbolicLink(dest, target);
            else File.CreateSymbolicLink(dest, target);
            return dest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var lnk = UniquePath(destDir, name + ".lnk");
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("Symbolic links need Developer Mode, and shortcuts are unavailable.", ex);
            dynamic shell = Activator.CreateInstance(shellType)!;
            var sc = shell.CreateShortcut(lnk);
            sc.TargetPath = target;
            sc.Save();
            return lnk;
        }
    }

    public static void Delete(string path, bool permanent)
    {
        if (permanent)
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else File.Delete(path);
        }
        else
        {
            MoveToRecycleBin(path);
        }
    }

    /// <summary>
    /// Recycle Bin move through SHFileOperation with all shell UI suppressed. The previous implementation let the shell
    /// pop up a modal "File In Use" dialog on a sharing violation; now the failure comes back as an exception and
    /// is shown as a toast instead.
    /// </summary>
    private static void MoveToRecycleBin(string path)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0",               // marshalled with its own terminator => double-null terminated
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
        };

        int rc = SHFileOperation(ref op);
        if (rc == 0 && !op.fAnyOperationsAborted) return;

        throw new IOException(rc switch
        {
            32 or 33 => "The file is open in another program. Close it and try again.",
            5 => "Access is denied.",
            0 => "The operation was cancelled.",
            _ => new System.ComponentModel.Win32Exception(rc).Message,
        });
    }

    private const uint FO_DELETE = 0x3;
    private const ushort FOF_SILENT = 0x4;
    private const ushort FOF_NOCONFIRMATION = 0x10;
    private const ushort FOF_ALLOWUNDO = 0x40;
    private const ushort FOF_NOERRORUI = 0x400;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] public string pFrom;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
