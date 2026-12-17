#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Tag,
    [Parameter(Mandatory)][string] $Directory,
    [switch] $PayloadOnly
)

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/Build-Payload.ps1" -Tag $Tag -Directory $Directory
if ($PayloadOnly) { return }

& "$PSScriptRoot/New-Setup.ps1" -Tag $Tag -Directory $Directory
& "$PSScriptRoot/Complete-Release.ps1" -Tag $Tag -Directory $Directory
