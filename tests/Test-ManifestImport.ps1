$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dir = Join-Path $root 'build-support\manifest-import-checks'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
foreach ($engine in @('', 'engines\v21\')) {
    $exe = Join-Path $dir 'ManifestImportChecks.exe'
    & $csc /nologo /codepage:65001 /target:exe ('/out:' + $exe) (Join-Path $root ($engine + 'src\TiaPortalSourceBridge\Openness\ExportManifest.cs')) (Join-Path $root ($engine + 'src\TiaPortalSourceBridge\Openness\PathTools.cs')) (Join-Path $root 'shared\Openness\ManifestImport.cs') (Join-Path $PSScriptRoot 'ManifestImportChecks.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Failed to compile manifest import regression checks' }
    & $exe (Join-Path $dir ([Guid]::NewGuid().ToString('N')))
    if ($LASTEXITCODE -ne 0) { throw 'Manifest import checks failed' }
}
