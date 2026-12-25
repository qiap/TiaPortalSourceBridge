[CmdletBinding()]
param([switch]$Remove, [switch]$QuietIfNotAdmin, [switch]$CheckOnly)
$ErrorActionPreference='Stop'
# Both workers share the registration policy in the combined installation.
$registration=Join-Path $PSScriptRoot '..\..\TrustThisTool.ps1'
if (-not (Test-Path -LiteralPath $registration -PathType Leaf)) { throw 'Use a complete Bridge installation.' }
& $registration -V21Only @PSBoundParameters
