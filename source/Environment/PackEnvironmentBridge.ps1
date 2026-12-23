[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$BuildDirectory,
    [string]$ProfileId,
    [switch]$November2026,
    [switch]$VerifyOnly
)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\BuildProfiles\NativeProfile.ps1')
if (!$ProfileId) { $ProfileId=(Get-Content -LiteralPath (Join-Path $BuildDirectory 'build.json') -Raw | ConvertFrom-Json).gameProfileId }
$binding=Get-NativeProfile $ProfileId Environment
if ($PSBoundParameters.ContainsKey('November2026') -and $November2026.IsPresent -ne $binding.November) {
    throw 'Requested adapter conflicts with the native profile ID.'
}
$arguments=@{
    Kind='Environment'; BuildDirectory=$BuildDirectory; ProfileId=$ProfileId; VerifyOnly=$VerifyOnly
    DllSha256=$binding.Module.DllSha256; ManifestSha256=$binding.Module.ManifestSha256
}
& (Join-Path $PSScriptRoot '..\BuildProfiles\PackNative.ps1') @arguments
