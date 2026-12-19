# Builds the FileMaster MSI:  publish (self-contained, win-x64)  ->  WiX 5 package  ->  artifacts\FileMaster-<version>-x64.msi
# Run:  pwsh -NoProfile -File installer\build-installer.ps1
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts 'publish'
New-Item -ItemType Directory -Force $artifacts | Out-Null

# stop a running copy so nothing locks the build output
Get-Process FileMaster -ErrorAction SilentlyContinue | Stop-Process -Force

# version comes from FileMaster.csproj <Version>
$version = (dotnet msbuild "$root\FileMaster.csproj" -getProperty:Version -nologo).Trim()
Write-Host "FileMaster $version" -ForegroundColor Cyan

Write-Host '== publish (self-contained, win-x64)' -ForegroundColor Cyan
Remove-Item $publish -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish "$root\FileMaster.csproj" -c $Configuration -p:Platform=x64 -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:DebugType=None -p:DebugSymbols=false -o $publish -nologo -v:minimal
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

Write-Host '== MSI (WiX 5)' -ForegroundColor Cyan
dotnet build "$root\installer\FileMaster.Installer.wixproj" -c $Configuration `
    "-p:AppPublishDir=$publish" "-p:ProductVersion=$version" -nologo -v:minimal
if ($LASTEXITCODE -ne 0) { throw 'MSI build failed' }

$msi = Get-ChildItem "$root\installer\bin" -Recurse -Filter FileMaster.msi | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$dest = Join-Path $artifacts "FileMaster-$version-x64.msi"
Copy-Item $msi.FullName $dest -Force
"{0}  ({1:N0} MB)" -f $dest, ((Get-Item $dest).Length / 1MB)
