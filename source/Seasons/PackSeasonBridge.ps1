param([Parameter(Mandatory=$true)][string]$BuildDirectory,[switch]$November2026)
$ErrorActionPreference='Stop'
if($November2026){
    $taskDll='5b068b8fec3bef4c25b06b9ba988bafc2f096e41537fe0e8a850cd3c58d189d7'
    $taskManifest='0de0c9fcac89a7c9c7025b2ed3191150f12bfd9cc8037c231993274f9008fb20'
}else{
    $taskDll='3226032a2246c455f37fd76c96b6d54264d4bce3b15ec81e45e005d62bc1961c'
    $taskManifest='43c811590d3437934b61a563dca9cbdc37b709fb0aa4cd6f84d9179fc151d3c8'
}
& (Join-Path $PSScriptRoot '..\BuildProfiles\PackNative.ps1') -Kind Season -BuildDirectory $BuildDirectory -DllSha256 $taskDll -ManifestSha256 $taskManifest -November2026:$November2026
