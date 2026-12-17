# Create the same offline media fixture on a fresh runner or in a local PowerShell session.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Directory)

$ErrorActionPreference = 'Stop'
$work = New-Item -ItemType Directory -Force -Path $Directory

function Get-VerifiedDownload {
    param([uri] $Uri, [string] $File, [string] $Sha256)

    $target = Join-Path $work.FullName $File
    Invoke-WebRequest -Uri $Uri -OutFile $target -MaximumRetryCount 2 -RetryIntervalSec 3
    if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $Sha256) {
        throw "Unexpected SHA-256 for $File from $Uri"
    }
}

# Validate both downloads before using them. Only the tool directory belongs on PATH.
$ffmpegVersion = '9.1'
$bundle = "ffmpeg-$ffmpegVersion-essentials_build"
Get-VerifiedDownload -File 'ffmpeg.zip' `
    -Uri "https://github.com/GyanD/codexffmpeg/releases/download/$ffmpegVersion/$bundle.zip" `
    -Sha256 'b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd'
Expand-Archive -LiteralPath (Join-Path $work.FullName 'ffmpeg.zip') -DestinationPath $work.FullName -Force
$bin = Join-Path $work.FullName "$bundle/bin"
Get-VerifiedDownload -File "$bundle/bin/yt-dlp.exe" `
    -Uri 'https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe' `
    -Sha256 '4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6'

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
