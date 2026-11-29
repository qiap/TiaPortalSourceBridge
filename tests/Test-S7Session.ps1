param([string]$SourceRoot = (Split-Path -Parent $PSScriptRoot), [switch]$Baseline, [ValidateRange(0,86400)][int]$SoakSeconds = 0)
$ErrorActionPreference = 'Stop'
$dir = Join-Path (Split-Path -Parent $PSScriptRoot) 'build-support\s7-session-checks'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options = @('/nologo', '/optimize+', '/codepage:65001', '/target:exe', '/platform:x86', '/main:S7SessionChecks')
if ($Baseline) { $options += '/define:BASELINE' }
$src = @(Join-Path $SourceRoot 'shared\Online\S7Connection.cs')
$src += (Join-Path $SourceRoot 'online-helper\Program.cs')
$src += @(Get-ChildItem -LiteralPath (Join-Path $SourceRoot 'online-helper\vendor') -Filter '*.cs' | ForEach-Object FullName)
$exe = Join-Path $dir ('S7SessionChecks-' + ($Baseline.IsPresent) + '.exe')
& $compiler @options ('/out:' + $exe) /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll @src (Join-Path $PSScriptRoot 'S7SessionChecks.cs')
if ($LASTEXITCODE -ne 0) { throw 'S7 session checks failed to build' }
if ($SoakSeconds -gt 0) { & $exe $SoakSeconds } else { & $exe }
if ($LASTEXITCODE -ne 0) { throw 'S7 session checks failed' }
