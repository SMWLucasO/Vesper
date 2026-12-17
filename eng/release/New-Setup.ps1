#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tag,
    [Parameter(Mandatory)][string] $Directory
)

$ErrorActionPreference = 'Stop'
$release = & "$PSScriptRoot/Get-ReleaseVersion.ps1" -Tag $Tag
$work = (New-Item -ItemType Directory -Force -Path $Directory).FullName
$payload = Join-Path $work 'payload'
& "$PSScriptRoot/Assert-ReleaseFile.ps1" -Path "$payload/Vesper.exe" -Version $release.FileVersion

$compiler = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
if (!$compiler) { $compiler = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" }
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'Install Inno Setup 6.7 or later.' }

$releaseDir = (New-Item -ItemType Directory -Path "$work/setup").FullName
& $compiler /Qp "/DAppVersion=$($release.Version)" "/DFileVersion=$($release.FileVersion)" `
    "/DPayloadDir=$payload" "/DReleaseDir=$releaseDir" "/DOutputName=VesperSetup" "$PSScriptRoot/Vesper.iss"
if ($LASTEXITCODE) { throw "Installer compilation failed with code $LASTEXITCODE." }

& "$PSScriptRoot/Assert-ReleaseFile.ps1" -Path "$releaseDir/VesperSetup.exe" -Version $release.FileVersion
