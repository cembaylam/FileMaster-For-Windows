using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace FileMaster.Models;

public enum FileKind { Directory, Drive, Text, Image, Pdf, Video, Audio, Archive, Office, Other }

public static class FileKinds
{
    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".jxr", ".heic", ".avif" };

    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".flv", ".mpg", ".mpeg", ".3gp", ".mts", ".m2ts" };

    private static readonly HashSet<string> Audios = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".wma", ".opus" };

    private static readonly HashSet<string> Archives = new(StringComparer.OrdinalIgnoreCase)
        { ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz2", ".xz", ".txz", ".cab", ".iso", ".jar", ".apk", ".nupkg", ".vsix", ".whl" };

    private static readonly HashSet<string> Offices = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".docm", ".dotx", ".xlsx", ".xlsm", ".xltx", ".pptx", ".pptm", ".potx", ".ppsx",
        ".doc", ".xls", ".ppt", ".odt", ".ods", ".odp",
    };

    private static readonly HashSet<string> Texts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".json", ".xml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".log", ".csv", ".tsv",
        ".cs", ".rs", ".py", ".js", ".ts", ".tsx", ".jsx", ".html", ".htm", ".css", ".xaml", ".csproj", ".sln",
        ".c", ".h", ".cpp", ".hpp", ".go", ".java", ".kt", ".sh", ".ps1", ".bat", ".cmd", ".sql", ".lua", ".rb",
        ".php", ".tex", ".rst", ".gitignore", ".props", ".targets", ".svg", ".reg", ".vue", ".swift"
    };

    public static FileKind Classify(string name)
    {
        var ext = Path.GetExtension(name);
        if (ext.Length == 0) return FileKind.Other;
        if (Images.Contains(ext)) return FileKind.Image;
        if (Videos.Contains(ext)) return FileKind.Video;
        if (Audios.Contains(ext)) return FileKind.Audio;
        if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return FileKind.Pdf;
        if (Archives.Contains(ext)) return FileKind.Archive;
        if (Offices.Contains(ext)) return FileKind.Office;
        if (Texts.Contains(ext)) return FileKind.Text;
        return FileKind.Other;
    }
}

public static class Fmt
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

    public static string Size(long bytes)
    {
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < Units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes} B" : $"{v:0.#} {Units[i]}";
    }

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
}

public sealed class FileEntry : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public FileKind Kind { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public DateTime Created { get; init; }
    public FileAttributes Attributes { get; init; }

    public bool IsLink => (Attributes & FileAttributes.ReparsePoint) != 0;
    public bool IsExecutable => !IsDirectory && ExecutableExts.Contains(Path.GetExtension(Name));

    private static readonly HashSet<string> ExecutableExts = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".bat", ".cmd", ".ps1", ".com", ".msi", ".vbs", ".lnk" };

    /// <summary>The Windows counterpart of the macOS permission string (drwxr-xr-x): one letter per attribute, in a fixed
    /// order so the column lines up. d folder · l link · r read-only · h hidden · s system · a archive.</summary>
    public string AttrText
    {
        get
        {
            if (Kind == FileKind.Drive) return "";
            Span<char> c = stackalloc char[6];
            c[0] = IsLink ? 'l' : IsDirectory ? 'd' : '-';
            c[1] = (Attributes & FileAttributes.ReadOnly) != 0 ? 'r' : '-';
            c[2] = (Attributes & FileAttributes.Hidden) != 0 ? 'h' : '-';
            c[3] = (Attributes & FileAttributes.System) != 0 ? 's' : '-';
            c[4] = (Attributes & FileAttributes.Archive) != 0 ? 'a' : '-';
            c[5] = (Attributes & (FileAttributes.Compressed | FileAttributes.Encrypted)) != 0 ? 'c'
                : (Attributes & FileAttributes.Offline) != 0 || (Attributes & (FileAttributes)0x400000) != 0 ? 'o' : '-'; // recall-on-access (cloud)
            return new string(c);
        }
    }

    /// <summary>Git status marker for the current listing (set by the window, shown at the end of the row).</summary>
    public Services.GitMark? Git { get; set; }

    public bool IsDirectory => Kind is FileKind.Directory or FileKind.Drive;
    public bool IsHidden => (Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
    public double ItemOpacity => IsHidden ? 0.55 : 1.0;

    public string Glyph => Kind switch
    {
        FileKind.Directory => "",
        FileKind.Drive => "",
        FileKind.Image => "",
        FileKind.Video => "",
        FileKind.Audio => "",
        FileKind.Archive => "",
        FileKind.Text => "",
        _ => "",
    };

    public string SizeText => IsDirectory ? "" : Fmt.Size(Size);
    public string ModifiedText => Kind == FileKind.Drive || Modified.Year < 1980 ? "" : Modified.ToString("yyyy-MM-dd HH:mm");

    private bool _marked;
    public bool IsMarked
    {
        get => _marked;
        set
        {
            if (_marked == value) return;
            _marked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMarked)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarkVisibility)));
        }
    }

    public Visibility MarkVisibility => _marked ? Visibility.Visible : Visibility.Collapsed;

    private ImageSource? _icon;
    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GlyphVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Visual)));
        }
    }

    private ImageSource? _thumb;

    /// <summary>Explorer-style thumbnail / large icon (preview grid only), loaded lazily.</summary>
    public ImageSource? Thumb
    {
        get => _thumb;
        set
        {
            _thumb = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Visual)));
        }
    }

    /// <summary>Pixel size the current <see cref="Thumb"/> was loaded at (0 = none yet).</summary>
    public int ThumbPx { get; set; }

    /// <summary>What the large-icon views draw: the thumbnail once it has loaded, nothing before that (a blown-up small icon that
    /// is then swapped for the real thumbnail only flickers).</summary>
    public ImageSource? Visual => _thumb;

    /// <summary>An entry inside an archive: no real file behind it, so no thumbnail can be requested.</summary>
    public bool IsVirtual { get; init; }

    public string TypeText => Kind switch
    {
        FileKind.Directory => "File folder",
        FileKind.Drive => "Local disk",
        _ => Path.GetExtension(Name) is { Length: > 1 } ext ? ext[1..].ToUpperInvariant() + " File" : "File",
    };

    /// <summary>The Segoe glyph is only a placeholder until the real shell icon has loaded.</summary>
    public Visibility GlyphVisibility => _icon is null ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public static FileEntry From(FileSystemInfo fi)
    {
        bool isDir = fi is DirectoryInfo;
        return new FileEntry
        {
            Name = fi.Name,
            FullPath = fi.FullName,
            Kind = isDir ? FileKind.Directory : FileKinds.Classify(fi.Name),
            Size = fi is FileInfo f ? f.Length : 0,
            Modified = fi.LastWriteTime,
            Created = fi.CreationTime,
            Attributes = fi.Attributes,
        };
    }
}
