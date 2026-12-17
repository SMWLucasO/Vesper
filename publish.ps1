param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot 'dist'),
    [string] $ScreenEncoderPath
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\Vesper\Vesper.csproj'
$player = Join-Path $OutputDirectory 'Vesper.exe'
if ($ScreenEncoderPath) {
    $encoder = Get-Item -LiteralPath $ScreenEncoderPath
    $help = & $encoder.FullName -hide_banner -h filter=gfxcapture | Out-String
    if ($LASTEXITCODE -ne 0 -or $help -notmatch 'dup_frames' -or $help -notmatch 'hwnd' -or $help -notmatch 'hmonitor') {
        throw 'Use an FFmpeg build with gfxcapture support for hwnd, hmonitor and dup_frames.'
    }
}
dotnet publish $project -c Release -r win-x64 --self-contained false -o $OutputDirectory `
    -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -warnaserror
if ($LASTEXITCODE -ne 0) { throw 'Could not publish Vesper. Close the app before replacing the executable.' }
if ($ScreenEncoderPath) {
    Copy-Item -LiteralPath $encoder.FullName -Destination (Join-Path $OutputDirectory 'ffmpeg-screen.exe') -Force
}
Get-Item -LiteralPath $player
