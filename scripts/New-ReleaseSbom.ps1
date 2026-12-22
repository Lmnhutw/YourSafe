param(
    [Parameter(Mandatory)][version]$Version,
    [Parameter(Mandatory)][string]$Destination
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$packages = @{}
foreach ($project in 'PasswordTool.WinUI', 'PasswordTool.NativeHost') {
    $path = Join-Path $PSScriptRoot "../src/$project/obj/project.assets.json"
    $assets = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
    foreach ($entry in $assets.libraries.GetEnumerator()) {
        if ($entry.Value.type -ne 'package') { continue }
        $name, $release = $entry.Key.Split('/')
        $packages[$entry.Key] = [ordered]@{
            type = 'library'
            name = $name
            version = $release
            purl = "pkg:nuget/$name@$release"
            hashes = @(@{ alg = 'SHA-512'; content = [Convert]::ToHexString([Convert]::FromBase64String($entry.Value.sha512)) })
        }
    }
}
if (!$packages.Count) { throw 'No NuGet dependencies found.' }
[ordered]@{
    bomFormat = 'CycloneDX'
    specVersion = '1.5'
    version = 1
    metadata = @{ component = @{ type = 'application'; name = 'YourSafe'; version = $Version.ToString() } }
    components = @($packages.Values | Sort-Object name, version)
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $Destination -Encoding utf8NoBOM
