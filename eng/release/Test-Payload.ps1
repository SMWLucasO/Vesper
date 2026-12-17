#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Directory,
    [Parameter(Mandatory)][string] $Tag
)
$ErrorActionPreference = 'Stop'
$release = & "$PSScriptRoot/Get-ReleaseVersion.ps1" -Tag $Tag
& "$PSScriptRoot/Assert-ReleaseFile.ps1" -Path "$Directory/Vesper.exe" -Version $release.FileVersion
$license = Get-FileHash -LiteralPath "$PSScriptRoot/../../LICENSE"
if ((Get-FileHash -LiteralPath "$Directory/Licenses/Vesper-MIT.txt").Hash -ne $license.Hash) {
    throw 'The packaged Vesper license differs from the repository license.'
}

# Test the installed binaries without falling back to development tools on PATH.
$originalPath = $env:PATH
try {
    $env:PATH = "$env:WINDIR\System32;$env:WINDIR"
    $capture = & "$Directory/ffmpeg.exe" -hide_banner -h filter=gfxcapture | Out-String
    if ($LASTEXITCODE) { throw 'Cannot run the packaged FFmpeg.' }
    foreach ($feature in 'hwnd', 'hmonitor', 'dup_frames', 'scale_aspect') {
        if ($capture -notmatch "\b$feature\b") { throw "Missing gfxcapture feature $feature." }
    }
    $encoders = & "$Directory/ffmpeg.exe" -hide_banner -encoders | Out-String
    if ($LASTEXITCODE) { throw 'Cannot list encoders.' }
    foreach ($encoder in 'libx264', 'h264_nvenc', 'hevc_nvenc', 'aac') {
        if ($encoders -notmatch "\b$encoder\b") { throw "Missing encoder $encoder." }
    }
    & "$Directory/ffprobe.exe" -version | Select-Object -First 1
    if ($LASTEXITCODE) { throw 'Cannot run FFprobe.' }
    & "$Directory/node.exe" --version
    if ($LASTEXITCODE) { throw 'Cannot run Node.js.' }
    & "$Directory/yt-dlp.exe" --ignore-config --no-plugin-dirs --js-runtimes "node:$Directory/node.exe" --version
    if ($LASTEXITCODE) { throw 'Cannot run yt-dlp.' }
}
finally {
    $env:PATH = $originalPath
}
