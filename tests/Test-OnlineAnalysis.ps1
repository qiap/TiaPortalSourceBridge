$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$output = Join-Path $root 'artifacts\online-analysis-checks'
New-Item -ItemType Directory -Force -Path $output | Out-Null
foreach ($edition in @('src\TiaPortalSourceBridge', 'engines\v21\src\TiaPortalSourceBridge')) {
    $engine = if ($edition.StartsWith('engines')) { 'v21' } else { 'classic' }
    $testExe = Join-Path $output ("OnlineAnalysisChecks-$engine.exe")
    $files = @(Get-ChildItem (Join-Path $root $edition) -Filter '*.cs' -Recurse | Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' } | ForEach-Object FullName)
    $files += @(Get-ChildItem (Join-Path $root 'shared') -Filter '*.cs' -Recurse | ForEach-Object FullName)
    $references = @('/reference:System.dll','/reference:System.Core.dll','/reference:System.Xml.dll','/reference:System.Web.Extensions.dll','/reference:System.Windows.Forms.dll','/reference:System.IO.Compression.dll','/reference:System.IO.Compression.FileSystem.dll',('/link:' + (Join-Path $root 'build-support\uia\Interop.UIAutomationClient.dll')))
    & $compiler /nologo /utf8output /codepage:65001 /target:exe /platform:x64 /optimize+ /main:OnlineAnalysisChecks "/out:$testExe" @references @files "$PSScriptRoot\OnlineAnalysisChecks.cs"
    if ($LASTEXITCODE -ne 0) { throw "Online analysis checks build failed: $edition" }
    $version = if ($engine -eq "classic") {"V17"} else {"V21"}
    & $testExe $version
    if ($LASTEXITCODE -ne 0) { throw "Online analysis checks failed: $edition" }
}
