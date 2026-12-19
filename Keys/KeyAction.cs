namespace FileMaster.Keys;

public enum Cmd
{
    Arrow, ArrowPage, Top, Bottom, Leave, Enter, Open, Back, Forward, SeekPreview,
    ToggleSelect, SelectAll, InvertSelection, Escape, ToggleHidden, Sort, ToggleDirsFirst, Linemode,
    Cd, CdThisPc, Copy, Remove, Visual, Yank, Unyank, Paste, Link, Create, Rename, OpenWith, CdPrompt,
    Find, FindNext, Filter, Search, SearchContent, SearchGlobal, Jump, JumpFuzzy, MarkSet, MarkJump, MarkList,
    TabNew, TabSwitch, TabStep, TabSwap, TabClose, Help, Tasks, Info, ResizePane, Viewer, Quit,
    // Windows additions
    Reload, ZoomPreview, PreviewView, Maximize, Settings, FunctionBar,
}

public enum SortBy { Natural, Alphabetical, Modified, Created, Extension, Size }

public enum Linemode { None, Size, Permissions, Mtime, Btime, Owner }

public enum CopyTarget { Path, Dir, Filename, NameWithoutExt }

/// <summary>Everything a key can trigger, parsed from yazi-style command strings (<c>arrow 1</c>, <c>cd ~/Downloads</c>) so
/// keymap.toml uses the same vocabulary as the macOS version (its FMCore/Keymap/Action.swift).</summary>
public sealed record KeyAction(Cmd Cmd, int N = 0, double F = 0, string S = "", bool Flag = false, int N2 = 0)
{
    public static KeyAction? Parse(string command)
    {
        var cmd = command.Trim();
        int sp = cmd.IndexOf(' ');
        var verb = sp < 0 ? cmd : cmd[..sp];
        var arg = sp < 0 ? "" : cmd[(sp + 1)..].Trim();
        var words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Has(string w) => words.Contains(w);

        switch (verb)
        {
            case "arrow":
                if (arg == "top") return new(Cmd.Top);
                if (arg is "bot" or "bottom") return new(Cmd.Bottom);
                if (arg.EndsWith('%') && double.TryParse(arg[..^1], System.Globalization.CultureInfo.InvariantCulture, out var pct))
                    return new(Cmd.ArrowPage, F: pct / 100);
                return int.TryParse(arg, out var n) ? new(Cmd.Arrow, n) : null;
            case "leave": return new(Cmd.Leave);
            case "enter": return new(Cmd.Enter);
            case "open": return new(Cmd.Open);
            case "back": return new(Cmd.Back);
            case "forward": return new(Cmd.Forward);
            case "seek": return int.TryParse(arg, out var lines) ? new(Cmd.SeekPreview, lines) : null;
            case "toggle": return new(Cmd.ToggleSelect);
            case "toggle_all": return arg == "--state=on" ? new(Cmd.SelectAll) : new(Cmd.InvertSelection);
            case "escape": return new(Cmd.Escape);
            case "hidden": return new(Cmd.ToggleHidden);
            case "sort":
                if (words.Length == 0 || ParseSort(words[0]) is not { } by) return null;
                return new(Cmd.Sort, (int)by, Flag: Has("--reverse"));
            case "dir_first": return new(Cmd.ToggleDirsFirst);
            case "linemode": return Enum.TryParse<Linemode>(arg, true, out var lm) ? new(Cmd.Linemode, (int)lm) : null;
            case "cd": return arg.Length == 0 ? null : arg == "::this-pc" ? new(Cmd.CdThisPc) : new(Cmd.Cd, S: arg);
            case "copy":
                return arg switch
                {
                    "path" => new(Cmd.Copy, (int)CopyTarget.Path),
                    "dir" => new(Cmd.Copy, (int)CopyTarget.Dir),
                    "filename" => new(Cmd.Copy, (int)CopyTarget.Filename),
                    "name_without_ext" => new(Cmd.Copy, (int)CopyTarget.NameWithoutExt),
                    _ => null,
                };
            case "remove": return new(Cmd.Remove, Flag: arg == "--permanently");
            case "visual_mode": return new(Cmd.Visual, Flag: arg == "--unset");
            case "yank": return new(Cmd.Yank, Flag: arg == "--cut");
            case "unyank": return new(Cmd.Unyank);
            case "paste": return new(Cmd.Paste, Flag: arg == "--force");
            case "link": return new(Cmd.Link);
            case "create": return new(Cmd.Create);
            case "rename": return new(Cmd.Rename);
            case "open_with": return new(Cmd.OpenWith);
            case "cd_interactive": return new(Cmd.CdPrompt);
            case "find": return new(Cmd.Find, Flag: arg == "--previous");
            case "find_arrow": return new(Cmd.FindNext, Flag: arg == "--previous");
            case "filter": return new(Cmd.Filter);
            case "search":
                return arg switch
                {
                    "global" => new(Cmd.SearchGlobal),
                    "rg" or "content" => new(Cmd.SearchContent),
                    _ => new(Cmd.Search),
                };
            case "jump": return arg == "fzf" ? new(Cmd.JumpFuzzy) : new(Cmd.Jump);
            case "mark":
                if (arg == "--list") return new(Cmd.MarkList);
                if (words.Length != 2 || words[1].Length != 1) return null;
                return words[0] switch
                {
                    "set" => new(Cmd.MarkSet, words[1][0]),
                    "jump" => new(Cmd.MarkJump, words[1][0]),
                    _ => null,
                };
            case "tab_create": return new(Cmd.TabNew);
            case "tab_switch":
                if (words.Length == 0 || !int.TryParse(words[0], out var t)) return null;
                return Has("--relative") ? new(Cmd.TabStep, t) : new(Cmd.TabSwitch, t);
            case "tab_swap": return int.TryParse(arg, out var sw) ? new(Cmd.TabSwap, sw) : null;
            case "close": return new(Cmd.TabClose);
            case "help": return new(Cmd.Help);
            case "tasks_show": return new(Cmd.Tasks);
            case "info": return new(Cmd.Info);
            case "resize_pane":
                if (words.Length != 2 || !int.TryParse(words[0], out var div) || div is < 0 or > 1 || !int.TryParse(words[1], out var steps))
                    return null;
                return new(Cmd.ResizePane, div, N2: steps);
            case "view": return new(Cmd.Viewer);
            case "quit": return new(Cmd.Quit);
            case "reload": return new(Cmd.Reload);
            case "zoom": return int.TryParse(arg, out var z) ? new(Cmd.ZoomPreview, z) : null;
            case "preview_view": return int.TryParse(arg, out var pv) && pv is >= 0 and <= 6 ? new(Cmd.PreviewView, pv) : null;
            case "maximize": return new(Cmd.Maximize);
            case "settings": return new(Cmd.Settings);
            case "function_bar": return new(Cmd.FunctionBar);
            default: return null;
        }
    }

    public static SortBy? ParseSort(string s) => s switch
    {
        "natural" => SortBy.Natural,
        "alphabetical" => SortBy.Alphabetical,
        "modified" or "mtime" => SortBy.Modified,
        "created" or "btime" => SortBy.Created,
        "extension" => SortBy.Extension,
        "size" => SortBy.Size,
        _ => null,
    };
}
