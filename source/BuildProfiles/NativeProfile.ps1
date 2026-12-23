# A nested MSBuild host may not import the optional PowerShell utility modules.
function Get-NativeDigest {
    param([string]$Path, [IO.Stream]$Stream)
    $hasher = [Security.Cryptography.SHA256]::Create()
    try {
        if ($Path) { $Stream = [IO.File]::OpenRead($Path) }
        return [BitConverter]::ToString($hasher.ComputeHash($Stream)).Replace('-', '')
    } finally {
        if ($Path -and $Stream) { $Stream.Dispose() }
        $hasher.Dispose()
    }
}

# Resolve the same pinned product inventory used by the managed reader. Never select by layout.
function Get-ModuleInventory {
    $catalog = Join-Path $PSScriptRoot 'modules.json'
    $managed = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Core/BuildProfiles/GameModules.cs') -Raw
    $pin = [regex]::Match($managed, 'CatalogSha256 = "([A-F0-9]{64})"').Groups[1].Value
    if ((Get-NativeDigest -Path $catalog) -cne $pin) { throw 'Module registry digest mismatch.' }
    $entries = Get-Content -LiteralPath $catalog -Raw | ConvertFrom-Json
    if (!$entries.Count -or @($entries.ProfileId | Sort-Object -Unique).Count -ne $entries.Count) {
        throw 'Missing or duplicate module profile.'
    }
    return $entries
}

function Get-NativeProfile {
    param([Parameter(Mandatory=$true)][string]$ProfileId,
          [Parameter(Mandatory=$true)][ValidateSet('Season','Environment')][string]$Kind)
    $entry = @(Get-ModuleInventory | Where-Object { $_.ProfileId -ceq $ProfileId })
    if ($entry.Count -ne 1) { throw 'Unknown native profile ID.' }
    $entry = $entry[0]
    $module = $entry.Native.$Kind
    if (!$module) { throw "No $Kind module registered for $ProfileId." }
    $source = Split-Path $PSScriptRoot -Parent
    $folder = if ($Kind -eq 'Season') { 'Seasons' } else { 'Environment' }
    $manifest = Join-Path $PSScriptRoot $entry.Definition
    $profile = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
    if ($profile.id -cne $ProfileId -or (Get-NativeDigest -Path $manifest) -ne $entry.ProfileSha256) {
        throw 'Native definition does not match the module registry.'
    }
    # The two existing compiler scripts are inside the pinned source snapshots.
    # Translate to their switch here and reject any unimplemented adapter.
    switch -CaseSensitive ($entry.Adapter) {
        'Original' { $november = $false; $definition = 'current.json'; $root = ''; $suffix = '' }
        'November2026' { $november = $true; $definition = 'november2026.json'; $root = 'BuildProfiles/November2026/'; $suffix = '.November2026' }
        default { throw 'Unknown native build adapter.' }
    }
    if ($entry.Definition -cne $definition -or $entry.HeaderRoot -cne $root -or $module.Bundle -cne ($Kind+'Bridge'+$suffix+'.zip')) {
        throw 'Compiler inputs differ from the registered adapter.'
    }
    [pscustomobject]@{
        Id=$ProfileId; Kind=$Kind; Profile=$profile; Digest=$entry.ProfileSha256; Module=$module; November=$november
        Headers=Join-Path $source ($root+$folder+'/Native')
        Builder=Join-Path $source ($folder+'/Native/Build'+$Kind+'Bridge.ps1')
        Bundle=Join-Path $source ($folder+'/Bundle/'+$module.Bundle)
    }
}

function Assert-NativeReceipt {
    param($Binding, $Receipt, [string]$DllHash)
    if ($Receipt.protocolVersion -ne 6 -or $Receipt.gameProfileId -cne $Binding.Id -or
        $Receipt.gameProfileSha256 -cne $Binding.Digest -or $Receipt.nativeContractId -cne $Binding.Profile.nativeContractId -or
        $Receipt.dllSha256 -ne $DllHash) { throw 'Native receipt identity, protocol or DLL differs.' }
    foreach ($name in $Binding.Module.Headers) {
        if ((Get-NativeDigest -Path (Join-Path $Binding.Headers $name)) -ne $Receipt.hashes.$name) {
            throw "Generated header mismatch for $($Binding.Id) $name."
        }
    }
}

function Test-NativeBundle {
    param($Binding)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($Binding.Bundle)
    try {
        $receipt = $null
        foreach ($name in @('build.json', ($Binding.Kind+'Bridge.dll'))) {
            $entries = @($zip.Entries | Where-Object { $_.FullName -ceq $name })
            if ($entries.Count -ne 1) { throw "Missing or duplicate bundle file $name." }
            $inputStream = $entries[0].Open()
            try { $hash = (Get-NativeDigest -Stream $inputStream) }
            finally { $inputStream.Dispose() }
            if ($name -eq 'build.json') {
                if ($hash -ne $Binding.Module.ManifestSha256) { throw 'Unapproved native manifest.' }
                $reader = [IO.StreamReader]::new($entries[0].Open())
                try { $receipt = $reader.ReadToEnd() | ConvertFrom-Json }
                finally { $reader.Dispose() }
            } elseif ($hash -ne $Binding.Module.DllSha256) { throw 'Unapproved native DLL.' }
        }
        Assert-NativeReceipt $Binding $receipt $Binding.Module.DllSha256
    } finally { $zip.Dispose() }
    Write-Output "PASS $($Binding.Id) $($Binding.Kind) headers, protocol, receipt and DLL"
}
