#requires -Version 7.2
$ErrorActionPreference = 'Stop'
foreach ($case in @(
    @{ Tag = 'v1'; Version = '1.0.0'; FileVersion = '1.0.0.0'; Prerelease = $false }
    @{ Tag = 'v1.2.3'; Version = '1.2.3'; FileVersion = '1.2.3.0'; Prerelease = $false }
    @{ Tag = '2.0.1-rc.1'; Version = '2.0.1-rc.1'; FileVersion = '2.0.1.0'; Prerelease = $true }
    @{ Tag = 'v2.1.0+build.4'; Version = '2.1.0+build.4'; FileVersion = '2.1.0.0'; Prerelease = $false }
)) {
    $result = & "$PSScriptRoot/Get-ReleaseVersion.ps1" -Tag $case.Tag
    foreach ($key in $case.Keys) {
        if ($result.$key -cne $case[$key]) { throw "Incorrect $key for $($case.Tag)." }
    }
    if ($result.Asset -cne "Vesper-$($case.Tag)-windows-x64-setup.exe") { throw 'Incorrect asset name.' }
}
foreach ($invalid in 'latest', 'v01', 'v1.02', 'v1.2.3.4', 'v65535.0.0', 'v1.2.3-01', 'v1.0.0-rc..1', 'v1/unsafe', 'v1;run') {
    try { & "$PSScriptRoot/Get-ReleaseVersion.ps1" -Tag $invalid | Out-Null }
    catch { continue }
    throw "Invalid tag accepted: $invalid"
}
