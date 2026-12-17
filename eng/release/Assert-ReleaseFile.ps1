#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Path,
    [Parameter(Mandatory)][string] $Version,
    [switch] $RequireSignature
)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Path
$info = $file.VersionInfo
# Inno Setup pads the string fields in the executable's version resource with spaces.
if ($info.ProductName.Trim() -cne 'Vesper' -or
    $info.ProductVersion.Trim() -cne $Version -or $info.FileVersion.Trim() -cne $Version) {
    throw "Expected a Vesper executable with file and product version $Version at $Path."
}

if (!$RequireSignature) { return }

$signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
if ($signature.Status -ne 'Valid' -or $signature.SignatureType -ne 'Authenticode') {
    throw "Expected a valid embedded Authenticode signature on $Path. Status: $($signature.Status)."
}
$publisher = $signature.SignerCertificate.GetNameInfo('SimpleName', $false)
if ($publisher -cne 'SignPath Foundation' -or !$signature.TimeStamperCertificate) {
    throw "Expected a timestamped SignPath Foundation signature on $Path."
}
Write-Host "Verified $($file.Name) $Version signed by $publisher."
