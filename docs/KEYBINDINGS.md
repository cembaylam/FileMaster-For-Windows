# Key bindings

Since 2026-12-19 the keymap is the **macOS version's** (github.com/cembaylam/FileMaster, its `docs/KEYMAP.md`), with ⌘
shortcuts mapped to Ctrl/Alt. Where a macOS ⌃ key means something else to Windows users (⌃c, ⌃f), the Windows meaning wins
(Ctrl+C copies, Ctrl+F searches) and the macOS action keeps its other keys. Source of truth: `Keys/DefaultKeymap.cs`;
in the app, `h` / `F1` lists every command and runs the one you pick.

Printable keys are matched by **character** (`CharacterReceived`), so they work on any layout (Turkish included); special
keys and Ctrl/Alt combinations by key. Multi-key sequences (`g h`, `, m`, `b a`) show a which-key popup after 300 ms.

## Customising: `%USERPROFILE%\.config\filemaster\keymap.toml`

Same format as yazi / the macOS version (`g c` opens the folder):

```toml
[manager]
prepend_keymap = [ { on = "<C-e>", run = "cd ~/Projects", desc = "Projects" } ]   # checked before the defaults
append_keymap  = [ { on = ["g", "r"], run = "cd C:/", desc = "Drive root" } ]     # after the defaults
# keymap = [ ... ]   # replaces all defaults
```

Keys: letters as typed (`a`, `A`), `<C-x>` Ctrl, `<A-x>` Alt, `<S-x>` Shift, `<Esc> <Enter> <Tab> <Space> <Backspace>
<Delete> <Up> <Down> <Left> <Right> <Home> <End> <PageUp> <PageDown> <F1>..<F12>`. macOS `<D-x>` is read as `<C-x>`. Errors
appear as a toast at start.

## Navigation

| Keys | Action |
|---|---|
| `k` / `↑`, `j` / `↓` | Move up / down |
| `Ctrl+U` / `Shift+↑`, `Ctrl+D` / `Shift+↓` | Half page up / down |
| `Ctrl+B` / `PageUp`, `PageDown` | Page up / down |
| `g g` / `Home`, `G` / `End` | Top / bottom |
| `←` / `Alt+↑` / `Backspace` | Parent folder |
| `l` / `→` | Enter folder (nothing on a file) |
| `o` / `Enter` / `Alt+↓` / double-click | Open (folder: enter; file: default program) |
| `H` / `Ctrl+[`, `L` / `Ctrl+]`, mouse back/forward | History back / forward |
| `K`, `J` | Scroll the preview |

## Go to

| Keys | Action |
|---|---|
| `g h` | Home (`%USERPROFILE%`) |
| `g c` | Config folder (`~\.config\filemaster`, created on first use) |
| `g d`, `g D`, `g t` | Downloads, Documents, Desktop |
| `g p` | This PC (drives) |
| `g Space` / `Ctrl+L` / `Ctrl+Shift+G` | Go to path (`Tab` completes folder names; `~` and `%VARS%` work) |
| `z` | Jump to a recent folder (frecency, like zoxide) |
| `Z` | Fuzzy-find below this folder, Enter goes into it |
| `b` + key, `'` + key, `' '` | Set bookmark, jump to bookmark, list bookmarks (a–z A–Z 0–9) |

## Find, filter, search

| Keys | Action |
|---|---|
| `/`, `?` | Find forward / backward in this folder (jumps as you type) |
| `Ctrl+N`, `N` | Next / previous match |
| `f` | Filter this folder (live; header shows `n of m`; `Esc` in the list clears it) |
| `s` / `F10` / `Ctrl+F` | Search names below this folder |
| `S` / `Ctrl+Shift+F` | Search file contents below this folder |
| `Ctrl+S` | Search everywhere (in-memory index of the profile and your work folders) |

In every picker: type to narrow, `↑`/`↓` (`Ctrl+N`/`Ctrl+P`, `Tab`), `PageUp`/`PageDown`, `Enter` accepts, `Esc` closes.

## Selection

| Keys | Action |
|---|---|
| `Tab` / `Ctrl+Space` | Toggle selection, move down |
| `v`, `V` | Visual select / unselect mode (range from the anchor to the cursor) |
| `Ctrl+A`, `Ctrl+R` | Select all, invert selection |
| `Esc` | Leave visual mode and clear selection → clear filter → clear find |

## File operations

| Keys | Action |
|---|---|
| `c` / `F5` / `Ctrl+C` | Copy (yank) the selection or the item under the cursor (also on the Windows clipboard) |
| `x` / `F6` / `Ctrl+X` | Cut |
| `p` / `F9` / `Ctrl+V` | Paste (name clashes become `name (2)`); runs as a background task |
| `P` | Paste, overwriting existing items |
| `Y` / `X` | Cancel the yank |
| `-` | Symbolic link to the yanked items here (a `.lnk` when symlinks are not allowed) |
| `d` / `F8` / `Delete` | Move to Recycle Bin (no prompt) |
| `D` / `Shift+Delete` | Delete permanently (asks: `y`/`Enter` = yes) |
| `n` / `a` / `F7` / `Ctrl+Shift+N` | Create (end with `\` or `/` for a folder; `a\b.txt` creates the sub-folder too) |
| `r` / `F2` | Rename (stem selected) |
| `O` / `F4` | Open with… (the apps Windows offers, then "Choose another app") |
| `C c`, `C d`, `C f`, `C n` | Copy path, folder path, file name, name without extension |
| `w` | Tasks (background operations; `Enter` cancels one) |
| `Ctrl+I` | Info (size incl. folder totals, dates, attributes, owner, link target, git; `Enter` copies a value) |

## View

| Keys | Action |
|---|---|
| `Space` / `F3` | Built-in viewer / player |
| `.` | Hidden files |
| `, n/a/m/b/e/s` (upper case = reverse) | Sort: natural, alphabetical, modified, created (birth), extension, size |
| `, d` | Folders first on / off |
| `m s/p/b/m/o/n` | Info column: size, attributes, created, modified, owner, none |
| `Ctrl+=` / `Ctrl+-` / `Ctrl+0` | Preview text size |
| `Ctrl+Shift+1`..`7` | Folder preview view (Extra large … Tiles) |
| `Ctrl+←/→`, `Alt+←/→` (with Shift: bigger steps) | Move the left / right column divider (drag works too; double-click resets) |

## Tabs and app

| Keys | Action |
|---|---|
| `t` / `Ctrl+T` | New tab (same folder) |
| `1`..`9` / `Ctrl+1`..`9` | Switch to tab |
| `[` / `Ctrl+Shift+Tab`, `]` / `Ctrl+Tab` | Previous / next tab |
| `{`, `}` | Move tab left / right |
| `Ctrl+W` | Close tab (last tab closes the window) |
| `h` / `~` / `F1` | Help (all commands) |
| `F11` | Maximize / restore |
| `Ctrl+F5` | Reload (drops the listing and preview caches) |
| `Ctrl+,` | Settings |
| `q` | Quit (asks if file operations are still running) |

The command bar at the bottom has the same commands as the macOS bar (click a chip or press its key); it can be hidden in
Settings.

## Viewer (Space)

| Keys | Action |
|---|---|
| `Esc` | Leave full screen first, then close |
| `q` / `Space` | Close |
| `j` / `n`, `k` / `p` | Next / previous file |
| `↑` `↓` / `J` `K` (5 lines) / `PageUp` `PageDown` / `g` `G` | Scroll (text, code, hex, PDF, Markdown/HTML) |
| arrows | Pan a zoomed image |
| `+` `-` `0` (or Ctrl+) | Zoom |
| `f` / `F` / `F11` | Full screen (every viewer: only the content is shown) |
| `o` / `Enter` | Open in the default program |
| `Ctrl+C` | Copy the whole text (text/code/hex) |

Video / audio:

| Keys | Action |
|---|---|
| `Space` | Play / pause |
| `←` `→` (hold to scrub), `h` `l` | Seek 10 s (`Shift` or `H` `L` 30 s, `Ctrl` 1 min) |
| `0`..`9` | Jump to 0–90 % |
| `↑` `↓`, `m` | Volume, mute |
| `,` `.` | One frame back / forward (pauses) |
| `[` `]`, `=` | Speed −/+ 0.25× (0.25–4×), reset |
| click / drag the bar | Seek |
