param([Parameter(Mandatory=$true)][string]$BuildDirectory,[switch]$November2026)
$ErrorActionPreference='Stop'
if($November2026){
    $taskDll='1e4ebfb44879bcbfec90d3149d62cf3b8e912fec918eaa6bf528377097bf99cd'
    $taskManifest='a0ccc483898c90bbeabc2c721214d19bf23b3870d6d4d87f02f52a77ea18a04f'
}else{
    $taskDll='d6ddcbaa66d3760fb09a8427df9dbfb138737ea14216af59ec890f9b711491e1'
    $taskManifest='f6f55c834e6f3ae96ff9442eefa0878cb04d264e087358e2c965e6242770b458'
}
& (Join-Path $PSScriptRoot '..\BuildProfiles\PackNative.ps1') -Kind Environment -BuildDirectory $BuildDirectory -DllSha256 $taskDll -ManifestSha256 $taskManifest -November2026:$November2026
