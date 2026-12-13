$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'build-support\review-server-checks'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$files = @(Get-ChildItem (Join-Path $root 'src\TiaPortalSourceBridge') -Filter '*.cs' -Recurse | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } | ForEach-Object FullName)
$files += @(Get-ChildItem (Join-Path $root 'shared') -Filter '*.cs' -Recurse | ForEach-Object FullName)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$executable = Join-Path $output 'ReviewServerChecks.exe'
& $compiler /nologo /utf8output /codepage:65001 /target:exe /platform:x64 /main:ReviewServerChecks ('/out:' + $executable) /r:System.dll /r:System.Core.dll /r:System.Xml.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ('/link:' + (Join-Path $root 'build-support\uia\Interop.UIAutomationClient.dll')) ('/resource:'+(Join-Path $root 'skills\tia-portal\SKILL.md')+',TiaSkill.SKILL.md') ('/resource:'+(Join-Path $root 'skills\tia-portal\agents\openai.yaml')+',TiaSkill.openai.yaml') @files (Join-Path $PSScriptRoot 'ReviewServerChecks.cs')
if ($LASTEXITCODE -ne 0) { throw 'Review server checks failed to compile' }
# The synthetic index appends nested hash paths. Keep the fixture root short on .NET Framework.
& $executable (Join-Path ([IO.Path]::GetTempPath()) ('tia-r-' + [Guid]::NewGuid().ToString('N'))) (Join-Path $root 'templates\graph\v17.xml')
if ($LASTEXITCODE -ne 0) { throw 'Review server checks failed' }
