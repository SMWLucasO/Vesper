#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tag,
    [Parameter(Mandatory)][string] $Directory
)

$ErrorActionPreference = 'Stop'
$release = & "$PSScriptRoot/Get-ReleaseVersion.ps1" -Tag $Tag
$work = (New-Item -ItemType Directory -Force -Path $Directory).FullName
# Never package stale binaries, logs, or settings from a previous build.
$payload = (New-Item -ItemType Directory -Path "$work/payload").FullName
$project = Join-Path $PSScriptRoot '../../src/Vesper'

& dotnet publish "$project/Vesper.csproj" -c Release -r win-x64 --self-contained true -o $payload `
    -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false "-p:Version=$($release.Version)" `
    "-p:FileVersion=$($release.FileVersion)" "-p:InformationalVersion=$($release.FileVersion)" `
    -p:IncludeSourceRevisionInInformationalVersion=false -warnaserror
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

Copy-Item -LiteralPath "$PSScriptRoot/../../LICENSE" -Destination "$payload/Licenses/Vesper-MIT.txt"
& "$PSScriptRoot/Assert-ReleaseFile.ps1" -Path "$payload/Vesper.exe" -Version $release.FileVersion
