param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'scripts\Build-Assets.ps1')
$stage = Join-Path $root ('.work\installer-' + [Guid]::NewGuid().ToString('N'))
$main = Join-Path $stage 'main'
$performance = Join-Path $stage 'performance'
$clear = Join-Path $root 'scripts\Clear-InstallerStage.ps1'
$checks = 0
function Check([bool]$Value, [string]$Message) {
    if (-not $Value) { throw $Message }
    $script:checks++
}
function CheckTree([string]$Source, [string]$Destination) {
    $files = @(Get-ChildItem -LiteralPath $Source -File -Recurse | Where-Object {
        $_.FullName.Substring($Source.Length) -notmatch '(^|\\)\.work(\\|$)'
    })
    Check (@(Get-ChildItem -LiteralPath $Destination -File -Recurse).Count -eq $files.Count) 'Copied tree contains missing or extra files.'
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($Source.Length).TrimStart('\')
        $copy = Join-Path $Destination $relative
        Check ((Test-Path -LiteralPath $copy) -and
            (Get-FileHash -LiteralPath $copy).Hash -eq (Get-FileHash -LiteralPath $file.FullName).Hash) "Asset is stale or missing: $relative"
    }
}
New-Item -ItemType Directory -Path $main -Force | Out-Null
for ($iteration = 0; $iteration -lt 2; $iteration++) {
    if ($iteration -eq 1) {
        # A subsequent source build must replace an older local UI, not leave it in the runnable directory.
        [IO.File]::WriteAllText((Join-Path $main 'web\index.html'), 'outdated UI')
    }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'build-online.ps1') -OutputDirectory $main -NoSync
    if ($LASTEXITCODE -ne 0) { throw 'Asset-check build failed' }
    CheckTree (Join-Path $root 'web') (Join-Path $main 'web')
    CheckTree (Join-Path $root 'templates') (Join-Path $main 'templates')
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Test-Performance.ps1') -Output $performance
    if ($LASTEXITCODE -ne 0) { throw 'Repeated performance run failed' }
    CheckTree (Join-Path $root 'templates') (Join-Path $performance 'templates')
}
# The build directory itself is inside .work; only components relative to each
# input must be skipped. Include a deliberately uncompilable source sentinel.
$example = Join-Path $stage 'input'
$clean = Join-Path $stage 'payload'
foreach ($name in @('main.cs','sub\visible.txt','nested\.workspace\test.js','nested\.workbench.txt',
    '.work\private.txt','sub\.WORK\fail.cs','sub\.WORK\deep\module.js','sub\.work\more\private.css')) {
    $path = Join-Path $example $name
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $path))
    [IO.File]::WriteAllText($path, 'offline fixture')
}
$compiled = @(Get-BridgeBuildItems -Root $example -Code)
Check ($compiled.Count -eq 1 -and $compiled[0].Name -eq 'main.cs') 'Nested workspace source entered compilation.'
Copy-BridgeAssetTree -Source $example -Destination $clean
Assert-BridgePayload -Root $clean
CheckTree $example $clean
Check ((Test-Path -LiteralPath (Join-Path $clean 'nested\.workspace\test.js')) -and
    -not (Test-Path -LiteralPath (Join-Path $clean 'sub\.work'))) 'Component filtering was too broad or missed a nested workspace.'
$rejected = $false
try { Assert-BridgePayload -Root $example } catch { $rejected = $_.Exception.Message.Contains('reserved .work') }
Check $rejected 'A contaminated installer payload was not rejected.'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $stage 'fixture.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($clean,$zip)
$reader = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $names = @($reader.Entries | ForEach-Object { $_.FullName.Replace('\','/') })
    Assert-BridgeArchiveEntries -Names $names
    Check ($names.Count -eq 4 -and $names -contains 'nested/.workspace/test.js') 'Unexpected offline archive content.'
} finally { $reader.Dispose() }
foreach ($bad in @('.work/private', 'prefix/nested/.WORK/', 'web\.work\record', 'package/.work')) {
    $rejected = $false
    try { Assert-BridgeArchiveEntries -Names @('valid.js',$bad) } catch { $rejected = $_.Exception.Message.Contains('reserved .work') }
    Check $rejected "A reserved ZIP entry was not rejected: $bad"
}
foreach ($file in @('Build-All.ps1','build-online.ps1','engines\v21\build-online.ps1','scripts\Build-Installer.ps1','scripts\Build-Portable.ps1')) {
    $tokens = $parseErrors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile((Join-Path $root $file),[ref]$tokens,[ref]$parseErrors)
    Check ($parseErrors.Count -eq 0) "Build script could not be parsed in this PowerShell edition: $file"
    $body = [IO.File]::ReadAllText((Join-Path $root $file))
    Check ($body.Contains('Copy-BridgeAssetTree') -and $body -notmatch '(?im)^\s*Copy-Item\b[^\r\n]*-Recurse') "Unfiltered asset copy in $file"
    if ($file.StartsWith('scripts\')) {
        Check ($body.Contains('Assert-BridgePayload') -and $body.Contains('Assert-BridgeArchiveEntries')) "Missing package guards in $file"
    }
}
Check ([IO.File]::ReadAllText((Join-Path $root 'installer\Setup.iss')).Contains('Excludes: ".work,.work\*,')) 'Installer exclusion is missing.'
# Cleanup must reject the repository and similarly named nested directories.
foreach ($invalid in @($root, (Join-Path $stage ('installer-' + [Guid]::NewGuid().ToString('N'))))) {
    if (-not (Test-Path -LiteralPath $invalid)) { New-Item -ItemType Directory -Path $invalid | Out-Null }
    $rejected = $false
    try { & $clear -Stage $invalid } catch { $rejected = $true }
    Check $rejected 'Staging cleanup accepted an invalid scope.'
    Check (Test-Path -LiteralPath $invalid) 'Rejected cleanup removed the target.'
}
$other = Join-Path $root ('.work\installer-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $other | Out-Null
[IO.File]::WriteAllText((Join-Path $other 'sentinel.txt'), 'another packaging run')
& $clear -Stage $stage
Check (-not (Test-Path -LiteralPath $stage)) 'Successful build staging was not removed.'
Check (Test-Path -LiteralPath (Join-Path $other 'sentinel.txt')) 'Cleanup affected another build.'
& $clear -Stage $other
Write-Output "PASS: $checks repeated build asset and confined staging cleanup checks; no engineering connection."
