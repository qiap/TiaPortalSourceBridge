[CmdletBinding(DefaultParameterSetName='Dual')]
param(
    [Parameter(Mandatory=$true,ParameterSetName='Dual')]
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory=$true,ParameterSetName='Legacy')][switch]$LegacyV17
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
# Keep the original artifact layout for normal checkouts and the release workflow.
if ((Split-Path -Leaf $root) -ne '02-开发源码') {
    if ($LegacyV17) { return (Join-Path $root 'portable-releases') }
    return (Join-Path $root 'artifacts\installer')
}
$packages = Join-Path (Split-Path -Parent $root) '03-发布安装包'
if ($LegacyV17) { return (Join-Path $packages 'Legacy-V17') }
$destination = Join-Path $packages ('v' + $Version)
# A rebuilt binary can differ even at the same version. Preserve every original release.
if (Test-Path -LiteralPath $destination) {
    $suffix = (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,6)
    $destination = Join-Path $destination ('重打包-' + $suffix)
}
return $destination
