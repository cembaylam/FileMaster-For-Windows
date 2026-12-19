<p align="center"><img src="Assets/FileMaster.png" width="96" alt="FileMaster icon"></p>

# FileMaster for Windows

A very fast, keyboard-driven, yazi-style file manager for **Windows 11**, built with **C# / .NET 9 and WinUI 3**. It is the Windows
twin of the [macOS version](https://github.com/cembaylam/FileMaster): same keymap, commands, look and icon, plus Windows-only extras
(LibVLC player, Office / archive / hex previews, Explorer-style folder preview grid, MSI).

* Three Miller-column panes: **parent folder | current folder | live preview**.
* Everything is reachable from the keyboard (mouse works too): yazi keys, multi-key sequences with a which-key popup, a command
  bar with the common keys, and `keymap.toml` to rebind (see docs/KEYBINDINGS.md).
* Search: find / filter in the folder, recursive name and content search, Search Everywhere over an in-memory index, `z`
  frecency jump, bookmarks.
* Built-in viewers, no external programs: images, PDF, video/audio (LibVLC), text/code, Word/Excel/PowerPoint/OpenDocument.
* Windows 11 and modern hardware only. We deliberately do not support older systems; that is what keeps it fast.

![FileMaster, dark theme](docs/screenshots/dark.png)

| | |
|---|---|
| ![Light theme](docs/screenshots/light.png) | ![Search names below a folder](docs/screenshots/search.png) |
| Light theme | `s` searches names below the folder |
| ![Help picker](docs/screenshots/help.png) | ![Which-key popup](docs/screenshots/whichkey.png) |
| `h` lists every command; Enter runs it | Multi-key sequences show what comes next |
| ![Live filter](docs/screenshots/filter.png) | |
| `f` filters the folder live | |

## Quick start

```bash
# run (Release build: always judge speed with this one, Debug is much slower)
dotnet run --project C:\Projeler\FileMaster\FileMaster.csproj -c Release -p:Platform=x64

# build only
dotnet build C:\Projeler\FileMaster\FileMaster.csproj -c Release -p:Platform=x64
```

Output: `bin\x64\Release\net9.0-windows10.0.22621.0\win-x64\FileMaster.exe`. Pass a folder as the first argument to open it.

## Installer

```bash
pwsh -NoProfile -File installer\build-installer.ps1     # -> artifacts\FileMaster-<version>-x64.msi
```
Per-machine MSI (WiX 5), Start-menu shortcut, upgrades in place. Details in [docs/INSTALLER.md](docs/INSTALLER.md).

## Documentation

| File | What is in it |
|---|---|
| [docs/DECISIONS.md](docs/DECISIONS.md) | Every product/technology decision and why it was made (read this first) |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Project layout, how each part works, data flow |
| [docs/KEYBINDINGS.md](docs/KEYBINDINGS.md) | Complete key reference |
| [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) | Build, run, benchmark/test modes, gotchas and lessons learned |
| [docs/BENCHMARKS.md](docs/BENCHMARKS.md) | Measured performance numbers and how they were measured |
| [docs/ROADMAP.md](docs/ROADMAP.md) | What is done, known gaps, next ideas |
| [docs/INSTALLER.md](docs/INSTALLER.md) | How the MSI installer is built, what it installs, gotchas |

## Status

Working: everything in the macOS version's feature list (navigation, tabs in the title bar, history, sort and linemodes,
filter, find, visual mode, selection, yank/cut/paste as cancellable background tasks, symlink, rename, create, Recycle Bin /
permanent delete, open with, copy paths, info, tasks, help picker, name / content / global search, frecency jump, bookmarks,
git status markers, live folder updates, session restore, settings, keymap.toml) plus the Windows extras above.

Not yet built: bulk rename, archive browsing, subtitles / audio tracks, shell context menu, drag and drop. See the roadmap.
