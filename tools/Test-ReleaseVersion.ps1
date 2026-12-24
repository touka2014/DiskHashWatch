[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tag,
    [string]$Codename,
    [string]$Executable
)
$ErrorActionPreference = 'Stop'
$props = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\Directory.Build.props') -Raw -Encoding UTF8)
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$name = $props.SelectSingleNode('/Project/PropertyGroup/ReleaseCodename').InnerText
if ($version -cnotmatch '^\d+\.\d+\.\d+(-[A-Za-z0-9.-]+)?\z' -or $Tag -cne "v$version") {
    throw "Expected the exact tag v$version."
}
if ($name -cnotmatch '^[A-Za-z0-9][A-Za-z0-9 -]*\z' -or ($Codename -and $Codename.Trim() -cne $name)) {
    throw 'The release codename must match Directory.Build.props.'
}
if ($Executable) {
    $binary = Get-Item -LiteralPath $Executable
    $info = $binary.VersionInfo
    if ($info.ProductName -cne 'DiskHashWatch' -or $info.ProductVersion.Split('+')[0] -cne $version) {
        throw "The published executable does not match $Tag."
    }
    foreach ($symbol in 'DiskHashWatch.pdb', 'DiskHashWatch.Core.pdb') {
        if (Test-Path -LiteralPath (Join-Path $binary.DirectoryName $symbol)) {
            throw 'Debug symbols found. Publish the single-file build into a clean directory.'
        }
    }
}
"$Tag $([char]0x2014) $name"
