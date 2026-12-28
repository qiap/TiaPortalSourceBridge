param([string]$OutputDirectory, [switch]$NoSync)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'scripts\Build-Assets.ps1')
if (-not $OutputDirectory) { $OutputDirectory=Join-Path $PSScriptRoot 'online-bin' }
$outputDir=[IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $outputDir -Force|Out-Null
& (Join-Path $PSScriptRoot 'Build-UiaInterop.ps1') -Quiet
$uiaInterop=Join-Path $PSScriptRoot 'build-support\uia\Interop.UIAutomationClient.dll'
if(-not (Test-Path -LiteralPath $uiaInterop)){throw 'UI Automation interop is missing; cannot build.'}
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$versionSource = (Join-Path $PSScriptRoot 'shared\ProductVersion.cs')
$sources = @(Get-BridgeBuildItems -Root (Join-Path $PSScriptRoot 'src\TiaPortalSourceBridge') -Code | ForEach-Object FullName)
$sources += @(Get-BridgeBuildItems -Root (Join-Path $PSScriptRoot 'shared') -Code | ForEach-Object FullName)
& $compiler /nologo /utf8output /codepage:65001 /target:exe /platform:x64 /optimize+ ('/win32icon:' + (Join-Path $PSScriptRoot 'app.ico')) ('/out:'+ (Join-Path $outputDir 'TiaPortalSourceBridge.exe')) ('/resource:'+(Join-Path $PSScriptRoot 'skills\tia-portal\SKILL.md')+',TiaSkill.SKILL.md') ('/resource:'+(Join-Path $PSScriptRoot 'skills\tia-portal\agents\openai.yaml')+',TiaSkill.openai.yaml') /r:System.dll /r:System.Core.dll /r:System.Xml.dll /r:System.Web.Extensions.dll /r:System.Management.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ('/link:' + $uiaInterop) @sources
if($LASTEXITCODE -ne 0){throw 'MCP build failed'}
& $compiler /nologo /utf8output /codepage:65001 /target:winexe /platform:x64 /optimize+ ('/win32icon:' + (Join-Path $PSScriptRoot 'app.ico')) ('/out:'+ (Join-Path $outputDir 'TiaPortalDashboard.exe')) /r:System.Windows.Forms.dll $versionSource (Join-Path $PSScriptRoot 'dashboard-launcher\Program.cs')
if($LASTEXITCODE -ne 0){throw 'Dashboard launcher build failed'}
$workerSources=@((Join-Path $PSScriptRoot 'online-helper\Program.cs')) + @(Get-ChildItem (Join-Path $PSScriptRoot 'online-helper\vendor') -Filter '*.cs' | ForEach-Object FullName)
& $compiler /nologo /utf8output /codepage:65001 /target:exe /platform:x86 /optimize+ ('/out:'+ (Join-Path $outputDir 'S7OnlineWorker.exe')) /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Management.dll $versionSource @workerSources
if($LASTEXITCODE -ne 0){throw 'S7ONLINE worker build failed'}
Copy-BridgeAssetTree -Source (Join-Path $PSScriptRoot 'templates') -Destination (Join-Path $outputDir 'templates')
Copy-BridgeAssetTree -Source (Join-Path $PSScriptRoot 'web') -Destination (Join-Path $outputDir 'web')
$releaseDir=Join-Path $PSScriptRoot 'src\TiaPortalSourceBridge\bin\Release\net48'
if(-not $NoSync -and ([IO.Path]::GetFullPath($releaseDir)) -ne $outputDir){
    New-Item -ItemType Directory -Path $releaseDir -Force|Out-Null
    Copy-Item (Join-Path $outputDir 'TiaPortalSourceBridge.exe') (Join-Path $releaseDir 'TiaPortalSourceBridge.exe') -Force
    Copy-Item (Join-Path $outputDir 'S7OnlineWorker.exe') (Join-Path $releaseDir 'S7OnlineWorker.exe') -Force
    Copy-Item (Join-Path $outputDir 'TiaPortalDashboard.exe') (Join-Path $releaseDir 'TiaPortalDashboard.exe') -Force
    Copy-BridgeAssetTree -Source (Join-Path $PSScriptRoot 'templates') -Destination (Join-Path $releaseDir 'templates')
    Copy-BridgeAssetTree -Source (Join-Path $PSScriptRoot 'web') -Destination (Join-Path $releaseDir 'web')
}
Write-Output ('Build complete: '+$outputDir)
