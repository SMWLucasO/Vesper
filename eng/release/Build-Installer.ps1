#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tag,
    [Parameter(Mandatory)][string] $Directory,
    [switch] $PayloadOnly
)

$ErrorActionPreference = 'Stop'
$release = & "$PSScriptRoot/Get-ReleaseVersion.ps1" -Tag $Tag
$work = (New-Item -ItemType Directory -Force -Path $Directory).FullName
# Never package stale binaries, logs, or settings from a previous build.
$payload = (New-Item -ItemType Directory -Path "$work/payload").FullName
$project = Join-Path $PSScriptRoot '../../src/Vesper'

& dotnet publish "$project/Vesper.csproj" -c Release -r win-x64 --self-contained true -o $payload `
    -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false "-p:Version=$($release.Version)" `
    "-p:FileVersion=$($release.FileVersion)" -warnaserror
if ($LASTEXITCODE) { throw 'Self-contained publish failed.' }

& "$PSScriptRoot/../Install-MediaTools.ps1" -Destination $payload -Cache "$work/downloads"

# Follow the exact runtime packs selected by the SDK, including servicing updates.
$assets = Get-Content -LiteralPath "$project/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
$dependencies = $assets.project.frameworks.Values.downloadDependencies
foreach ($framework in 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App', 'Microsoft.AspNetCore.App') {
    $package = "$framework.Runtime.win-x64"
    $dependency = $dependencies | Where-Object name -eq $package
    if ($dependency.version -notmatch '^\[([^,]+),') { throw "Cannot identify runtime pack $package." }
    $pack = Join-Path $assets.project.restore.packagesPath $package.ToLowerInvariant() $Matches[1]
    $files = Get-ChildItem -LiteralPath $pack -File | Where-Object Name -Match '^(LICENSE(\.txt)?|THIRD-PARTY-NOTICES\.txt)$'
    if (!$files) { throw "Cannot find license for $pack." }
    foreach ($file in $files) {
        Copy-Item -LiteralPath $file.FullName -Destination "$payload/Licenses/$framework-$($file.Name)"
    }
}

if ($PayloadOnly) { return }
$compiler = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
if (!$compiler) { $compiler = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" }
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'Install Inno Setup 6.7 or later.' }

$releaseDir = (New-Item -ItemType Directory -Path "$work/output").FullName
$baseName = [IO.Path]::GetFileNameWithoutExtension($release.Asset)
& $compiler /Qp "/DAppVersion=$($release.Version)" "/DFileVersion=$($release.FileVersion)" `
    "/DPayloadDir=$payload" "/DReleaseDir=$releaseDir" "/DOutputName=$baseName" "$PSScriptRoot/Vesper.iss"
if ($LASTEXITCODE) { throw "Installer compilation failed with code $LASTEXITCODE." }

$setup = Join-Path $releaseDir $release.Asset
$hash = (Get-FileHash -LiteralPath $setup).Hash.ToLowerInvariant()
# The Linux publisher must not interpret a Windows carriage return as part of the filename.
[IO.File]::WriteAllText("$setup.sha256", "$hash  $($release.Asset)`n", [Text.Encoding]::ASCII)
$download = "https://github.com/SMWLucasO/Vesper/releases/download/$Tag/$($release.Asset)"
@"
### [Download Vesper for Windows x64]($download)

Cast a local movie, a video link, an entire display or one app window to a Hisense VIDAA, DLNA or Google Cast receiver. Choose whether to share audio and control playback from your PC.

1. Run **$($release.Asset)** on Windows 11 or Windows 10 version 2004 or later. The installer is unsigned, so Windows may show an unknown publisher warning.
2. Connect your PC and TV to the same network. Enable Content Sharing on a Hisense TV.
3. Open Vesper from Start, choose a TV and drop in a movie. Press **Ctrl + S** to share a screen or window.

Setup works offline and installs for your account. It includes .NET 10, FFmpeg, FFprobe, yt-dlp and Node.js. Web links need internet access. Screen audio requires a compatible Windows build. Adaptive 4K needs an NVIDIA HEVC encoder.

**SHA-256** ``$hash``

[Playback guide](https://github.com/SMWLucasO/Vesper/blob/$Tag/docs/Playback.md) · [Bundled tools and sources](https://github.com/SMWLucasO/Vesper/blob/$Tag/docs/Release.md#bundled-software)
"@ | Set-Content -LiteralPath "$releaseDir/release-notes.md" -Encoding utf8NoBOM
Write-Host "Built $setup ($hash)"
