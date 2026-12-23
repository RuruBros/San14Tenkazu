[CmdletBinding()]
param(
    [Parameter(Mandatory=$true,ParameterSetName='Build')][Parameter(ParameterSetName='Verify')][string]$ProfileId,
    [Parameter(Mandatory=$true,ParameterSetName='Build')][Parameter(ParameterSetName='Verify')][ValidateSet('Season','Environment')][string]$Kind,
    [Parameter(Mandatory=$true,ParameterSetName='Build')][string]$OutputDirectory,
    [Parameter(ParameterSetName='Build')][string]$PythonExecutable,
    [Parameter(Mandatory=$true,ParameterSetName='Verify')][switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NativeProfile.ps1')
& (Join-Path $PSScriptRoot 'Validate.ps1')
if ($VerifyOnly) {
    $profiles = @(Get-ModuleInventory)
    if ($ProfileId) { $profiles = @($profiles | Where-Object { $_.ProfileId -ceq $ProfileId }) }
    if (!$profiles.Count) { throw 'Unknown native profile ID.' }
    foreach ($entry in $profiles) {
        $kinds = if ($Kind) { $Kind } else { $entry.Native.PSObject.Properties.Name }
        foreach ($name in $kinds) { Test-NativeBundle (Get-NativeProfile $entry.ProfileId $name) }
    }
    return
}
$binding = Get-NativeProfile $ProfileId $Kind
$arguments = @{OutputDirectory=$OutputDirectory; November2026=$binding.November}
if ($PythonExecutable -and $Kind -eq 'Season') { $arguments.PythonExecutable = $PythonExecutable }
& $binding.Builder @arguments
$receipt = Get-Content -LiteralPath (Join-Path $OutputDirectory 'build.json') -Raw | ConvertFrom-Json
$dllHash = (Get-FileHash -LiteralPath (Join-Path $OutputDirectory ($Kind+'Bridge.dll'))).Hash
Assert-NativeReceipt $binding $receipt $dllHash
Write-Output "Built $ProfileId $Kind candidate. No release pins were changed."
