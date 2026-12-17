#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tag,
    [Parameter(Mandatory)][string] $Directory
)

$ErrorActionPreference = 'Stop'
# The test installs and removes a per-user app and Start menu shortcut.
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Use a fresh GitHub-hosted Windows runner.' }

$release = & "$PSScriptRoot/Get-ReleaseVersion.ps1" -Tag $Tag
$work = (Resolve-Path -LiteralPath $Directory).Path
$setup = Join-Path "$work/output" $release.Asset
$installed = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs/Vesper'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Vesper.lnk'
$registry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{4F05286A-5AAB-460F-A110-3B836C42EE99}_is1'
if ((Test-Path $installed) -or (Test-Path $shortcut) -or (Test-Path $registry)) {
    throw 'Expected an empty Windows profile.'
}

function Invoke-Setup {
    param([string] $Path, [string] $Step)
    $log = Join-Path $work "$Step.log"
    $process = Start-Process -FilePath $Path -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$log`"" `
        -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode) {
        Get-Content -LiteralPath $log -Tail 30
        throw "$Step failed with exit code $($process.ExitCode)."
    }
}

function Assert-Installation {
    if (!(Test-Path -LiteralPath $shortcut)) { throw 'Missing Start menu shortcut.' }
    if ((Get-ItemProperty -LiteralPath $registry).DisplayVersion -ne $release.Version) {
        throw 'Incorrect installed version in Windows Settings.'
    }
    foreach ($file in Get-ChildItem -LiteralPath "$work/payload" -Recurse -File) {
        $relative = [IO.Path]::GetRelativePath("$work/payload", $file.FullName)
        $target = Join-Path $installed $relative
        if ((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
            throw "Installation corrupted $relative."
        }
    }
}

Invoke-Setup $setup 'Install'
Assert-Installation
# Force the upgrade path to restore a missing dependency without creating duplicate installs.
Remove-Item -LiteralPath "$installed/ffprobe.exe"
Invoke-Setup $setup 'Reinstall'
Assert-Installation
& "$PSScriptRoot/Test-Payload.ps1" -Directory $installed -Tag $Tag

$originalPath = $env:PATH
$app = $null
try {
    $env:PATH = "$env:WINDIR\System32;$env:WINDIR"
    $app = Start-Process -FilePath "$installed/Vesper.exe" -WorkingDirectory $installed -WindowStyle Hidden -PassThru
    if (!$app.WaitForInputIdle(30000)) { throw 'Timed out waiting for the installed desktop app.' }
    Start-Sleep -Seconds 5
    $app.Refresh()
    if ($app.HasExited -or !$app.Responding) { throw 'The packaged Windows app did not stay responsive.' }
    Write-Host "Vesper $($app.MainWindowTitle) started from the installation directory."
}
finally {
    $env:PATH = $originalPath
    if ($app -and !$app.HasExited) {
        if (!$app.CloseMainWindow() -or !$app.WaitForExit(10000)) {
            $app.Kill()
            $app.WaitForExit()
        }
    }
}

Invoke-Setup "$installed/unins000.exe" 'Uninstall'
if ((Test-Path "$installed/Vesper.exe") -or (Test-Path $shortcut) -or (Test-Path $registry)) {
    throw 'Uninstall left the app, shortcut or uninstall registration behind.'
}
Write-Host 'Installer, repair, startup and uninstall passed.'
