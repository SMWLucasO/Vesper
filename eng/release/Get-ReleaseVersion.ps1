#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Tag)

$ErrorActionPreference = 'Stop'
# Reject unsafe path/command characters before this value is used by MSBuild, ISCC or GitHub.
if ($Tag.Length -gt 100 -or $Tag -cnotmatch '\Av?(?<number>[0-9]+(?:\.[0-9]+){0,2})(?:[-+][0-9A-Za-z.+-]+)?\z') {
    throw "Expected a version tag such as v1, v1.2.3 or v1.2.3-rc.1."
}
foreach ($component in $Matches.number.Split('.')) {
    if ($component -notmatch '^(0|[1-9][0-9]{0,4})$' -or [int]$component -gt 65534) {
        throw 'Windows version components must be in 0..65534 without leading zeros.'
    }
}

$version = [semver]::Parse($Tag.TrimStart('v'))
[pscustomobject]@{
    Tag = $Tag
    Version = $version.ToString()
    FileVersion = "$($version.Major).$($version.Minor).$($version.Patch).0"
    Prerelease = [bool]$version.PreReleaseLabel
    Asset = "Vesper-$Tag-windows-x64-setup.exe"
}
