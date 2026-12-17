#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Destination,
    [Parameter(Mandatory)][string] $Cache
)

$ErrorActionPreference = 'Stop'
$bin = (New-Item -ItemType Directory -Force -Path $Destination).FullName
$downloads = (New-Item -ItemType Directory -Force -Path $Cache).FullName
$licenses = (New-Item -ItemType Directory -Force -Path (Join-Path $bin 'Licenses')).FullName

function Get-VerifiedDownload {
    param([uri] $Uri, [string] $Sha256)

    $file = Join-Path $downloads $Sha256
    if (!(Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file).Hash -ne $Sha256) {
        Invoke-WebRequest -Uri $Uri -OutFile $file -MaximumRetryCount 3 -RetryIntervalSec 4
        if ((Get-FileHash -LiteralPath $file).Hash -ne $Sha256) {
            throw "Unexpected SHA-256 for $Uri"
        }
    }
    return $file
}

function Copy-ArchiveFiles {
    param([string] $Archive, [string] $Prefix, [hashtable] $Files)

    $members = @($Files.Keys | ForEach-Object { "$Prefix/$_" })
    & tar.exe -xf $Archive -C $downloads @members
    if ($LASTEXITCODE) { throw "Cannot extract $Prefix." }
    foreach ($item in $Files.GetEnumerator()) {
        Copy-Item -LiteralPath (Join-Path $downloads "$Prefix/$($item.Key)") -Destination $item.Value -Force
    }
}

# One capture-capable FFmpeg build serves both files and live video. The stable
# 9.1 archive lacks dup_frames, which keeps static desktops streaming.
$ffmpeg = '2026-12-17-git-56e11dfd4e'
$bundle = "ffmpeg-$ffmpeg-essentials_build"
$archive = Get-VerifiedDownload `
    -Uri "https://github.com/GyanD/codexffmpeg/releases/download/$ffmpeg/$bundle.7z" `
    -Sha256 'beda95e28edb8dcbe1f51efb7b90aba760612e34fb2c7fdfdcacc0ee58f5a2e3'
Copy-ArchiveFiles $archive $bundle @{
    'bin/ffmpeg.exe' = "$bin/ffmpeg.exe"
    'bin/ffprobe.exe' = "$bin/ffprobe.exe"
    'README.txt' = "$licenses/FFmpeg-README.txt"
    'LICENSE' = "$licenses/GPL-3.0.txt"
}

$node = 'v24.24.0'
$archive = Get-VerifiedDownload `
    -Uri "https://nodejs.org/dist/$node/node-$node-win-x64.zip" `
    -Sha256 '97cde0e6f2bfc44422cdb37ea507ca06f257b8bd70852ee532d44684e46561fc'
Copy-ArchiveFiles $archive "node-$node-win-x64" @{
    'node.exe' = "$bin/node.exe"
    'LICENSE' = "$licenses/Node.txt"
}

$yt = '2026.12.12'
$tool = Get-VerifiedDownload `
    -Uri "https://github.com/yt-dlp/yt-dlp/releases/download/$yt/yt-dlp.exe" `
    -Sha256 '4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6'
Copy-Item -LiteralPath $tool -Destination "$bin/yt-dlp.exe" -Force
$license = Get-VerifiedDownload `
    -Uri "https://raw.githubusercontent.com/yt-dlp/yt-dlp/$yt/LICENSE" `
    -Sha256 '7e12e5df4bae12cb21581ba157ced20e1986a0508dd10d0e8a4ab9a4cf94e85c'
Copy-Item -LiteralPath $license -Destination "$licenses/yt-dlp.txt" -Force
$notices = Get-VerifiedDownload `
    -Uri "https://raw.githubusercontent.com/yt-dlp/yt-dlp/$yt/THIRD_PARTY_LICENSES.txt" `
    -Sha256 '510233b06ab5222b087d3384ac82ee3f369fde9991fb71e08175d88b72383584'
Copy-Item -LiteralPath $notices -Destination "$licenses/yt-dlp-dependencies.txt" -Force

@"
Vesper runs these separate tools from its own installation directory.

FFmpeg and FFprobe ($ffmpeg, Gyan essentials, GPL v3)
https://github.com/FFmpeg/FFmpeg/commit/56e11dfd4e
https://github.com/GyanD/codexffmpeg/releases/tag/$ffmpeg
See FFmpeg-README.txt for details of this build and GPL-3.0.txt for its license.

yt-dlp ($yt, Windows standalone bundle with EJS, GPL v3 or later)
https://github.com/yt-dlp/yt-dlp/releases/tag/$yt
See yt-dlp.txt, yt-dlp-dependencies.txt and GPL-3.0.txt.

Node.js ($node, MIT and third-party licenses)
https://nodejs.org/dist/$node/
See Node.txt.
"@ | Set-Content -LiteralPath "$licenses/Media-tools.txt" -Encoding utf8NoBOM
