$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'build-support\graph-test-plan-checks'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$files = @(Get-ChildItem (Join-Path $root 'src\TiaPortalSourceBridge') -Filter '*.cs' -Recurse | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } | ForEach-Object FullName)
$files += @(Get-ChildItem (Join-Path $root 'shared') -Filter '*.cs' -Recurse | ForEach-Object FullName)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$executable = Join-Path $output 'GraphTestPlanChecks.exe'
& $compiler /nologo /utf8output /codepage:65001 /target:exe /platform:x64 /main:GraphTestPlanChecks ('/out:' + $executable) /r:System.dll /r:System.Core.dll /r:System.Xml.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ('/link:' + (Join-Path $root 'build-support\uia\Interop.UIAutomationClient.dll')) @files (Join-Path $PSScriptRoot 'GraphTestPlanChecks.cs')
if ($LASTEXITCODE -ne 0) { throw 'GRAPH simulation plan checks failed to compile' }
& $executable (Join-Path $root 'templates\graph\v17.xml')
if ($LASTEXITCODE -ne 0) { throw 'GRAPH simulation plan checks failed' }
