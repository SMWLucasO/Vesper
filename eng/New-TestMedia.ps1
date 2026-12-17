#requires -Version 7.2
# Use the shipped tools for development, CI and installer verification.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Directory,
    [string] $ToolsDirectory
)

$ErrorActionPreference = 'Stop'
$work = New-Item -ItemType Directory -Force -Path $Directory
if (!$ToolsDirectory) {
    $ToolsDirectory = Join-Path $work.FullName 'bin'
    & "$PSScriptRoot/Install-MediaTools.ps1" -Destination $ToolsDirectory -Cache "$($work.FullName)/downloads"
}
$bin = (Resolve-Path -LiteralPath $ToolsDirectory).Path
$encoder = Join-Path $bin 'ffmpeg.exe'
$clip = Join-Path $work.FullName 'TV-check.mp4'
& $encoder -nostdin -v error -y -f lavfi -i 'testsrc2=s=640x360:r=30:duration=14' `
    -f lavfi -i 'anullsrc=r=48000:cl=stereo' -t 14 -c:v libx264 -preset veryfast -crf 18 `
    -g 30 -pix_fmt yuv420p -c:a aac -movflags +faststart $clip
if ($LASTEXITCODE) { throw 'Could not generate test media.' }

$env:PATH = "$bin$([IO.Path]::PathSeparator)$env:PATH"
$env:VESPER_TEST_CLIP = $clip
$env:VESPER_SCREEN_FFMPEG = $encoder
if ($env:GITHUB_ACTIONS -eq 'true') {
    Add-Content -LiteralPath $env:GITHUB_PATH -Value $bin
    Add-Content -LiteralPath $env:GITHUB_ENV -Value "VESPER_TEST_CLIP=$clip", "VESPER_SCREEN_FFMPEG=$encoder"
}
