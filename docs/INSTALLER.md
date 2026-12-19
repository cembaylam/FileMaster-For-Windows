# Installer (MSI)

Output: `artifacts\FileMaster-<version>-x64.msi` (about 101 MB; the app itself is 321 MB uncompressed, 933 files).

## Build
```bash
pwsh -NoProfile -File C:\Projeler\FileMaster\installer\build-installer.ps1
```
The script (1) stops any running FileMaster, (2) reads `<Version>` from `FileMaster.csproj`, (3) publishes the app
self-contained for `win-x64` into `artifacts\publish`, (4) builds `installer\FileMaster.Installer.wixproj` and copies the MSI
to `artifacts\`. About one minute. The first run restores the WiX packages from NuGet.

To release a new version: bump `<Version>` in `FileMaster.csproj`, run the script. Because the `UpgradeCode` is fixed, the new MSI
upgrades an installed older version in place (`MajorUpgrade`); installing an older version over a newer one is refused.

## What the installer does
* Per-machine install to `C:\Program Files\FileMaster` (needs admin / a UAC prompt). The folder can be changed on the wizard page.
* Wizard: Welcome -> Install folder -> Install -> Finish. (No licence page; `WixUI_InstallDir` with the licence dialog bypassed.)
* Start menu shortcut "FileMaster" with the app icon. Entry in *Settings > Apps* with the icon (ARPPRODUCTICON).
* Refuses to install below Windows 11 22H2 (build 22621, read from the registry, not `WindowsBuild`), x64 only. Self-contained: no .NET or Windows App SDK install is needed.
* Uninstall from Settings > Apps or `msiexec /x FileMaster-<version>-x64.msi`.
* Silent install: `msiexec /i FileMaster-1.0.0-x64.msi /qn` (elevated). Custom folder: `INSTALLFOLDER="D:\Apps\FileMaster"`.

## Files
| File | Purpose |
|---|---|
| `installer\FileMaster.Installer.wixproj` | WiX SDK project (`WixToolset.Sdk 5.0.2`, `WixToolset.UI.wixext 5.0.2`), receives `AppPublishDir` and `ProductVersion` |
| `installer\Package.wxs` | package definition: product info, directories, `<Files Include="$(AppDir)\**" />` harvest, shortcut, UI, launch condition |
| `installer\build-installer.ps1` | publish + build + copy to `artifacts\` |
| `artifacts\publish\` | the publish output the MSI is built from (generated) |

## Decisions and gotchas
* **WiX 5.0.2 pinned**, as an SDK/NuGet reference (nothing installed globally). Newer WiX majors (6/7) changed licensing
  (open-source maintenance fee); 5.0.2 keeps the plain open-source terms. Only upgrade deliberately.
* **`UpgradeCode` `B7E2C9A4-5D31-4F68-9C0E-3A7D41F2E8B6` must never change** or upgrades stop replacing the old install. The
  shortcut component GUID is fixed too.
* `ICE03` is suppressed (`SuppressIces` in the wixproj): about six bundled third-party DLLs have multi-language version
  resources that fail the strict "Language" column check. The files install fine. All other validation (ICE) checks stay on.
* The Start-menu shortcut component uses an `HKCU` registry key path even though the install is per-machine; that is what
  ICE38/43/57 require for shortcuts. (Consequence: a repair triggered by a different user may re-create the shortcut.)
* `PublishReadyToRun=true` in the script (pre-compiled code): startup to the first listing measured **321 ms vs 378 ms** without
  it (median of warm runs), see docs/BENCHMARKS.md. FileMaster.dll grows from 328 KB to 632 KB; negligible next to libvlc.
* `DebugType=None` so no `.pdb` files are packaged.
* The MSI is **unsigned**: Windows SmartScreen / UAC will show "Unknown publisher". Signing needs a code-signing certificate
  (`signtool sign /fd SHA256 /tr <timestamp> /td SHA256 /a FileMaster-x.y.z-x64.msi` and sign `FileMaster.exe` before packaging).
* **Fira Code ships inside the install folder** (`Assets\Fonts\FiraCode-Regular.ttf`, `NOTICE.txt`, SIL Open Font License) and is loaded by
  the app from there (`ms-appx:///Assets/Fonts/...`, works in this unpackaged app). It is not installed as a system font, so there is
  nothing to uninstall and no clash with an installed copy; if the file were missing the app falls back to Consolas.
* The VC++ runtime and the Windows App SDK runtime ship inside the publish folder (self-contained); libvlc brings its own plugins
  (106 MB of the package).

## How it was verified (without installing)
* Read the MSI tables with the Windows Installer COM API: product name/version, upgrade code, ALLUSERS=1, ARPPRODUCTICON,
  launch condition, shortcut, 934 file rows vs 932 files in the publish folder (+ the icon and housekeeping rows).
* `msiexec /a FileMaster-1.0.0-x64.msi /qn TARGETDIR=<temp>` (administrative extract, no system changes): 933 files extracted,
  `libvlc` and `Assets\FileMaster.ico` present, and the extracted `FileMaster.exe` started and showed its window.
* Real install on this machine (2026-12-19, Windows 11 build 26300): `msiexec /i ... /passive` elevated, exit 0; ARP entry, 936 files in
  `C:\Program Files\FileMaster`, Start-menu shortcut, and the installed exe opened its window. Uninstall not yet exercised.
* **Launch-condition gotcha:** Windows Installer lies about the OS on Windows 10/11 (`WindowsBuild = 9600`, `VersionNT = 603`), so the
  original `WindowsBuild >= 22621` condition refused every Windows 11 PC (error 1603). The condition now uses `OSBUILD`, read by a
  `RegistrySearch` of `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\CurrentBuildNumber`. The administrative extract above skips launch
  conditions, which is why it did not catch this.
