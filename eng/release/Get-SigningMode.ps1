#requires -Version 7.2
[CmdletBinding()]
param(
    [string] $Mode,
    [string] $OrganizationId,
    [string] $ProjectSlug,
    [string] $PolicySlug,
    [bool] $HasToken
)

$ErrorActionPreference = 'Stop'
# An explicit bootstrap mode keeps releases available during Foundation review.
# A missing setting or a partially configured signer must never disable signing.
switch -CaseSensitive ($Mode) {
    'unsigned' {
        if ($OrganizationId -or $ProjectSlug -or $PolicySlug -or $HasToken) {
            throw 'SignPath settings exist. Finish configuration and set WINDOWS_SIGNING_MODE to signpath.'
        }
        Write-Warning 'Signing is explicitly disabled pending SignPath approval.'
    }
    'signpath' {
        if (!$HasToken -or [string]::IsNullOrWhiteSpace($OrganizationId) -or
            [string]::IsNullOrWhiteSpace($ProjectSlug) -or [string]::IsNullOrWhiteSpace($PolicySlug)) {
            throw 'Missing SignPath credentials or project settings. See docs/Release.md.'
        }
    }
    default { throw 'Set WINDOWS_SIGNING_MODE to signpath or unsigned.' }
}
$Mode
