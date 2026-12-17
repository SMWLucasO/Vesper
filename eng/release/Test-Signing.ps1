#requires -Version 7.2
$ErrorActionPreference = 'Stop'

function Assert-Rejection {
    param([scriptblock] $Operation, [string] $Expected)

    try { & $Operation | Out-Null }
    catch {
        if ($_.Exception.Message -notlike $Expected) { throw }
        return
    }
    throw "Expected rejection matching '$Expected'."
}

$signer = @{
    Mode = 'signpath'
    OrganizationId = 'example'
    ProjectSlug = 'vesper'
    PolicySlug = 'release'
    HasToken = $true
}
$resolve = "$PSScriptRoot/Get-SigningMode.ps1"
if ((& $resolve @signer) -cne 'signpath') { throw 'Expected a signed release.' }
if ((& $resolve -Mode unsigned -WarningAction SilentlyContinue) -cne 'unsigned') {
    throw 'Expected an explicit unsigned release.'
}
foreach ($invalid in '', 'disabled', 'SignPath') {
    Assert-Rejection { & $resolve -Mode $invalid } 'Set WINDOWS_SIGNING_MODE*'
}
foreach ($key in 'OrganizationId', 'ProjectSlug', 'PolicySlug', 'HasToken') {
    $missing = $signer.Clone()
    $missing.Remove($key)
    Assert-Rejection { & $resolve @missing } 'Missing SignPath*'

    $partial = @{ Mode = 'unsigned' }
    $partial[$key] = $signer[$key]
    Assert-Rejection { & $resolve @partial } 'SignPath settings exist*'
}

# Each GitHub artifact is a ZIP containing exactly one first-party executable.
$files = @{ 'vesper-app' = 'Vesper.exe'; 'vesper-installer' = 'VesperSetup.exe' }
foreach ($slug in $files.Keys) {
    $xml = [xml](Get-Content -Raw -LiteralPath "$PSScriptRoot/signpath/$slug.xml")
    $config = $xml.'artifact-configuration'
    $pe = $config.'zip-file'.'pe-file'
    if ($config.parameters.parameter.name -cne 'version' -or
        $config.parameters.parameter.required -cne 'true' -or $config.'zip-file'.ChildNodes.Count -ne 1 -or
        $pe.path -cne $files[$slug] -or $pe.'product-name' -cne 'Vesper' -or
        $pe.'product-version' -cne '${version}' -or $pe.'file-version' -cne '${version}' -or
        $pe.FirstChild.LocalName -cne 'authenticode-sign') {
        throw "Unexpected SignPath rules for $slug."
    }
}
Write-Host 'Signing modes and SignPath file restrictions passed.'
