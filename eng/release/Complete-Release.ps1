#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tag,
    [Parameter(Mandatory)][string] $Directory,
    [switch] $RequireSignature
)

$ErrorActionPreference = 'Stop'
$release = & "$PSScriptRoot/Get-ReleaseVersion.ps1" -Tag $Tag
$work = (New-Item -ItemType Directory -Force -Path $Directory).FullName

# Validate the final bytes before creating any files for publication.
foreach ($file in 'payload/Vesper.exe', 'setup/VesperSetup.exe') {
    & "$PSScriptRoot/Assert-ReleaseFile.ps1" -Path "$work/$file" -Version $release.FileVersion `
        -RequireSignature:$RequireSignature
}

$notice = if ($RequireSignature) {
    'The installer and Vesper.exe are digitally signed by SignPath Foundation.'
} else {
    'This installer is unsigned. Windows may show an unknown publisher warning.'
}

$releaseDir = (New-Item -ItemType Directory -Path "$work/output").FullName
$setup = Join-Path $releaseDir $release.Asset
Copy-Item -LiteralPath "$work/setup/VesperSetup.exe" -Destination $setup
$hash = (Get-FileHash -LiteralPath $setup).Hash.ToLowerInvariant()
# The Linux publisher must not interpret a Windows carriage return as part of the filename.
[IO.File]::WriteAllText("$setup.sha256", "$hash  $($release.Asset)`n", [Text.Encoding]::ASCII)
$download = "https://github.com/SMWLucasO/Vesper/releases/download/$Tag/$($release.Asset)"
@"
### [Download Vesper for Windows x64]($download)

Cast a local movie, a video link, an entire display or one app window to a Hisense VIDAA, DLNA or Google Cast receiver. Choose whether to share audio and control playback from your PC.

1. Run **$($release.Asset)** on Windows 11 or Windows 10 version 2004 or later. $notice
2. Connect your PC and TV to the same network. Enable Content Sharing on a Hisense TV.
3. Open Vesper from Start, choose a TV and drop in a movie. Press **Ctrl + S** to share a screen or window.

Setup works offline and installs for your account. It includes .NET 10, FFmpeg, FFprobe, yt-dlp and Node.js. Web links need internet access. Screen audio requires a compatible Windows build. Adaptive 4K needs an NVIDIA HEVC encoder.

**SHA-256** ``$hash``

[Playback guide](https://github.com/SMWLucasO/Vesper/blob/$Tag/docs/Playback.md) · [Bundled tools and sources](https://github.com/SMWLucasO/Vesper/blob/$Tag/docs/Release.md#bundled-software) · [Code signing policy](https://github.com/SMWLucasO/Vesper/blob/$Tag/docs/Code-signing.md)
"@ | Set-Content -LiteralPath "$releaseDir/release-notes.md" -Encoding utf8NoBOM
Write-Host "Built $setup ($hash)"
