namespace FileMaster.Keys;

/// <summary>Default bindings: the macOS version's keymap (its FMCore/Keymap/DefaultKeymap.swift and docs/KEYMAP.md) with ⌘
/// shortcuts mapped to their Windows equivalents (⌘C → Ctrl+C, ⌘⌫ → Delete, ⌘↑ → Alt+Up …). Where macOS binds a ⌃ key that
/// Windows users expect to mean something else (⌃c close tab, ⌃f page down), the Windows meaning wins: Ctrl+C copies, Ctrl+F
/// searches, and the macOS action keeps its other keys.</summary>
public static class DefaultKeymap
{
    public static readonly IReadOnlyList<KeyBinding> Manager = Build();

    private static List<KeyBinding> Build()
    {
        var b = new List<KeyBinding>();
        void Bind(string[] keys, string run, string desc)
        {
            foreach (var k in keys) b.Add(KeyBinding.From(k, run, desc) ?? throw new InvalidOperationException(run));
        }

        // Navigation
        Bind(["k", "<Up>"], "arrow -1", "Move up");
        Bind(["j", "<Down>"], "arrow 1", "Move down");
        Bind(["<C-u>", "<S-Up>"], "arrow -50%", "Half page up");
        Bind(["<C-d>", "<S-Down>"], "arrow 50%", "Half page down");
        Bind(["<C-b>", "<PageUp>"], "arrow -100%", "Page up");
        Bind(["<PageDown>"], "arrow 100%", "Page down");
        Bind(["g g", "<Home>"], "arrow top", "Top");
        Bind(["G", "<End>"], "arrow bot", "Bottom");
        Bind(["<Left>", "<A-Up>", "<Backspace>"], "leave", "Parent folder");
        Bind(["l", "<Right>"], "enter", "Enter folder");
        Bind(["o", "<Enter>", "<A-Down>"], "open", "Open");
        Bind(["H", "<C-[>"], "back", "History back");
        Bind(["L", "<C-]>"], "forward", "History forward");
        Bind(["K"], "seek -5", "Scroll preview up");
        Bind(["J"], "seek 5", "Scroll preview down");
        // Selection
        Bind(["<Space>", "<F3>"], "view", "Open in built-in viewer / player");
        Bind(["<Tab>", "<C-Space>"], "toggle", "Toggle selection");
        Bind(["<C-a>"], "toggle_all --state=on", "Select all");
        Bind(["<C-r>"], "toggle_all", "Invert selection");
        Bind(["<Esc>"], "escape", "Exit visual / clear selection / filter / find");
        Bind(["v"], "visual_mode", "Visual select mode");
        Bind(["V"], "visual_mode --unset", "Visual unselect mode");
        // View
        Bind(["."], "hidden", "Toggle hidden files");
        foreach (var (k, by) in new[] { ("m", "modified"), ("b", "created"), ("e", "extension"), ("a", "alphabetical"), ("n", "natural"), ("s", "size") })
        {
            Bind([$", {k}"], $"sort {by}", $"Sort by {by}");
            Bind([$", {k.ToUpperInvariant()}"], $"sort {by} --reverse", $"Sort by {by} (reverse)");
        }
        Bind([", d"], "dir_first", "Toggle folders first");
        foreach (var (k, mode) in new[] { ("s", "size"), ("p", "permissions"), ("b", "btime"), ("m", "mtime"), ("o", "owner"), ("n", "none") })
            Bind([$"m {k}"], $"linemode {mode}", $"Linemode: {mode}");
        Bind(["<C-=>", "<C-+>", "<C-*>"], "zoom 1", "Preview text bigger");
        Bind(["<C-->"], "zoom -1", "Preview text smaller");
        Bind(["<C-0>"], "zoom 0", "Preview text default size");
        string[] views = ["extra large icons", "large icons", "medium icons", "small icons", "list", "details", "tiles"];
        for (int i = 0; i < views.Length; i++) Bind([$"<C-S-{i + 1}>"], $"preview_view {i}", $"Folder preview: {views[i]}");
        // Goto
        Bind(["g h"], "cd ~", "Go home");
        Bind(["g c"], "cd ~/.config/filemaster", "Go to config");
        Bind(["g d"], "cd ~/Downloads", "Go to Downloads");
        Bind(["g D"], "cd ~/Documents", "Go to Documents");
        Bind(["g t"], "cd ~/Desktop", "Go to Desktop");
        Bind(["g p"], "cd ::this-pc", "Go to This PC (drives)");
        Bind(["g <Space>", "<C-l>", "<C-S-g>"], "cd_interactive", "Go to path…");
        // Copy paths
        Bind(["C c"], "copy path", "Copy path");
        Bind(["C d"], "copy dir", "Copy folder path");
        Bind(["C f"], "copy filename", "Copy file name");
        Bind(["C n"], "copy name_without_ext", "Copy name without extension");
        // File operations
        Bind(["O", "<F4>"], "open_with", "Open with…");
        Bind(["c", "<F5>", "<C-c>"], "yank", "Copy (yank)");
        Bind(["x", "<F6>", "<C-x>"], "yank --cut", "Cut");
        Bind(["p", "<F9>", "<C-v>"], "paste", "Paste");
        Bind(["P"], "paste --force", "Paste (overwrite)");
        Bind(["Y", "X"], "unyank", "Cancel yank");
        Bind(["-"], "link", "Symlink yanked files here");
        Bind(["d", "<F8>", "<Delete>"], "remove", "Move to Recycle Bin");
        Bind(["D", "<S-Delete>"], "remove --permanently", "Delete permanently");
        Bind(["n", "a", "<F7>", "<C-S-n>"], "create", "Create file (end with \\ or / for folder)");
        Bind(["r", "<F2>"], "rename", "Rename");
        Bind(["w"], "tasks_show", "Tasks");
        Bind(["<C-i>"], "info", "Info");
        // Find / search / jump
        Bind(["/"], "find", "Find next");
        Bind(["?"], "find --previous", "Find previous");
        Bind(["<C-n>"], "find_arrow", "Next match");
        Bind(["N"], "find_arrow --previous", "Previous match");
        Bind(["f"], "filter", "Filter");
        Bind(["s", "<F10>", "<C-f>"], "search fd", "Search names (recursive)");
        Bind(["<C-s>"], "search global", "Search everywhere");
        Bind(["S", "<C-S-f>"], "search rg", "Search contents");
        Bind(["z"], "jump zoxide", "Jump to a recent folder");
        Bind(["Z"], "jump fzf", "Fuzzy find in subtree");
        foreach (var c in "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")
        {
            Bind([$"b {c}"], $"mark set {c}", $"Set bookmark {c}");
            Bind([$"' {c}"], $"mark jump {c}", $"Jump to bookmark {c}");
        }
        Bind(["' '"], "mark --list", "List bookmarks");
        // Tabs
        Bind(["t", "<C-t>"], "tab_create --current", "New tab");
        for (int n = 1; n <= 9; n++) Bind([$"{n}", $"<C-{n}>"], $"tab_switch {n - 1}", $"Switch to tab {n}");
        Bind(["[", "<C-S-Tab>"], "tab_switch -1 --relative", "Previous tab");
        Bind(["]", "<C-Tab>"], "tab_switch 1 --relative", "Next tab");
        Bind(["{"], "tab_swap -1", "Move tab left");
        Bind(["}"], "tab_swap 1", "Move tab right");
        Bind(["<C-w>"], "close", "Close tab");
        // Pane dividers: Ctrl+Left/Right the left one, Alt+Left/Right the right one
        Bind(["<C-Left>"], "resize_pane 0 -1", "Move left divider left");
        Bind(["<C-Right>"], "resize_pane 0 1", "Move left divider right");
        Bind(["<A-Left>"], "resize_pane 1 -1", "Move right divider left");
        Bind(["<A-Right>"], "resize_pane 1 1", "Move right divider right");
        Bind(["<C-S-Left>"], "resize_pane 0 -4", "Move left divider far left");
        Bind(["<C-S-Right>"], "resize_pane 0 4", "Move left divider far right");
        Bind(["<A-S-Left>"], "resize_pane 1 -4", "Move right divider far left");
        Bind(["<A-S-Right>"], "resize_pane 1 4", "Move right divider far right");
        // App
        Bind(["h", "~", "<F1>"], "help", "Help");
        Bind(["<F11>"], "maximize", "Maximize / restore window");
        Bind(["<C-F5>"], "reload", "Reload");
        Bind(["<C-,>"], "settings", "Settings");
        Bind(["q"], "quit", "Quit");
        return b;
    }
}
