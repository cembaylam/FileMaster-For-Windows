using System.ComponentModel;
using Microsoft.UI.Xaml.Media;

namespace FileMaster;

/// <summary>One row of the picker (help, search results, jump, bookmarks, open with, tasks, info). <see cref="Payload"/> is
/// whatever the caller needs back (a path, a binding index …).</summary>
public sealed class PickerItem : INotifyPropertyChanged
{
    public required string Title { get; init; }
    public string Detail { get; set; } = "";
    /// <summary>Segoe Fluent glyph shown until (or instead of) a real icon.</summary>
    public string Glyph { get; init; } = "";
    public string Payload { get; set; } = "";
    /// <summary>Text matched against the query; defaults to <see cref="Title"/>.</summary>
    public string? MatchText { get; init; }
    /// <summary>Matched character ranges of <see cref="Title"/>, drawn with the gold match background.</summary>
    public List<(int Start, int Length)> Highlights { get; set; } = new();
    /// <summary>File results: the folder follows the name inline (dimmed) instead of sitting right-aligned.</summary>
    public bool DetailInline { get; init; }
    /// <summary>File or folder path whose shell icon is shown (loaded lazily).</summary>
    public string? IconPath { get; init; }
    /// <summary>For file results: an absolute path, shown in the footer when selected.</summary>
    public bool IsPath { get; init; }

    private ImageSource? _icon;
    public ImageSource? Icon
    {
        get => _icon;
        set { _icon = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
