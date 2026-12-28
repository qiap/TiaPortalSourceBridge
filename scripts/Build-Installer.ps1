param(
    [string]$CompilerPath,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [switch]$PortableOnly,
    [switch]$KeepStaging
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Build-Assets.ps1')
$releaseVersion = & (Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1')
if (-not $Version) { $Version = $releaseVersion }
if ($Version -ne $releaseVersion) { throw "Package version must match the source release version ($releaseVersion)." }
if (-not $CompilerPath) {
    $candidates = @(
        (Join-Path $root '.work\installer-tools\inno\ISCC.exe'),
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    $CompilerPath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $PortableOnly -and (-not $CompilerPath -or -not (Test-Path -LiteralPath $CompilerPath))) {
    throw 'Install Inno Setup 6 (https://jrsoftware.org/isdl.php), or supply -CompilerPath.'
}
$stage = Join-Path $root ('.work\installer-' + [Guid]::NewGuid().ToString('N'))
$payload = Join-Path $stage "TiaPortalSourceBridge-$Version-Portable"
$output = & (Join-Path $PSScriptRoot 'Get-PackageOutput.ps1') -Version $Version
New-Item -ItemType Directory -Path $payload -Force | Out-Null
$binRelative = 'src\TiaPortalSourceBridge\bin\Release\net48'
$utf8 = [Text.UTF8Encoding]::new($false)
foreach ($edition in @('main','v21')) {
    $sourceRoot = if ($edition -eq 'main') { $root } else { Join-Path $root 'engines\v21' }
    $dest = if ($edition -eq 'main') { $payload } else { Join-Path $payload 'engines\v21' }
    $bin = Join-Path $dest $binRelative
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $sourceRoot 'build-online.ps1') -OutputDirectory $bin -NoSync
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $edition" }
    Copy-BridgeAssetTree -Source (Join-Path $sourceRoot 'templates') -Destination (Join-Path $dest 'templates')
    foreach ($name in @('TrustThisTool.ps1','TrustThisTool.bat','Build-ProjectIndex.ps1')) {
        Copy-Item -LiteralPath (Join-Path $sourceRoot $name) -Destination $dest
    }
    $portal = if ($edition -eq 'main') { 'V17' } else { 'V21' }
    # A local placeholder satisfies config validation; it never names a customer's project.
    $config = [ordered]@{tiaPortalVersion=$portal;projectPath=('.\SelectProject.ap'+$portal.Substring(1));
        plcName='';sourceDirectory='.\plc-src';siemensEngineeringDll='';connectionMode='AttachOnly';
        withUserInterface=$true;saveProjectAfterImport=$false;compileBeforeExport=$false;
        includeSystemBlocks=$false;continueOnError=$true;allowProjectUpgrade=$false} | ConvertTo-Json
    foreach ($name in @('config.json','mcp-config.json')) { [IO.File]::WriteAllText((Join-Path $dest $name), $config, $utf8) }
}
Copy-Item -LiteralPath (Join-Path $payload 'engines\v21\mcp-config.json') -Destination (Join-Path $payload 'mcp-config-v21.json')
Copy-BridgeAssetTree -Source (Join-Path $root 'web') -Destination (Join-Path $payload 'web')
foreach ($name in @('app.ico','app.png','LaunchWeb.vbs','CreateShortcuts.vbs','创建快捷方式.bat','StartMcp.bat','StartTiaMcp.bat','StartTiaMcpV21.bat',
    'StartOnlineMcp.bat','StopTiaMcp.bat','Invoke-Online.ps1','Invoke-HmiAlarms.ps1','BuildProjectIndex.cmd',
    'Start-AutoResetSimulation.ps1','Start-StandardSimulation.ps1')) {
    Copy-Item -LiteralPath (Join-Path $root $name) -Destination $payload
}
Get-ChildItem -LiteralPath $root -Filter '*.md' -File | Where-Object Name -ne 'AGENTS.md' | Copy-Item -Destination $payload
$payloadDocs = Join-Path $payload 'docs'
New-Item -ItemType Directory -Force $payloadDocs | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'docs\Stability-4.16.0.md') -Destination $payloadDocs
Copy-Item -LiteralPath (Join-Path $root 'docs\Incremental-4.16.0.md') -Destination $payloadDocs
if ($Version -ne '4.16.0') { Copy-Item -LiteralPath (Join-Path $root 'docs\Release-4.16.0.md') -Destination $payloadDocs }
if ($Version -ne '4.17.1') { Copy-Item -LiteralPath (Join-Path $root 'docs\Release-4.17.1.md') -Destination $payloadDocs }
Copy-Item -LiteralPath (Join-Path $root 'docs\HMI-Page-Editor.md') -Destination $payloadDocs
Copy-Item -LiteralPath (Join-Path $root "docs\Release-$Version.md") -Destination $payloadDocs
Copy-Item -LiteralPath (Join-Path $root 'installer\INSTALL.txt') -Destination $payload
Copy-Item -LiteralPath (Join-Path $root 'installer\PORTABLE.txt') -Destination $payload
Copy-Item -LiteralPath (Join-Path $root 'WebDashboard.cmd') -Destination $payload
Copy-Item -LiteralPath (Join-Path $root '虚拟机启动看板.bat') -Destination $payload
Copy-Item -LiteralPath (Join-Path $root '连接虚拟机看板.bat') -Destination $payload
Copy-Item -LiteralPath (Join-Path $root '虚拟机启用SSH.bat') -Destination $payload
Copy-Item -LiteralPath (Join-Path $root '虚拟机SSH诊断.bat') -Destination $payload
Copy-Item -LiteralPath (Join-Path $root '虚拟机安装宿主机公钥.bat') -Destination $payload
$payloadScripts = Join-Path $payload 'scripts'
New-Item -ItemType Directory -Force $payloadScripts | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LocalMcpHost.ps1') -Destination $payloadScripts
foreach ($vmScript in @('Start-VmDashboard.ps1', 'Connect-VmDashboard.ps1', 'VmAutoConnect.ps1', 'Install-VmHostKey.ps1', 'Test-VmSshSetup.ps1')) {
    Copy-Item -LiteralPath (Join-Path $root ('scripts\' + $vmScript)) -Destination $payloadScripts
}
$main = Join-Path $payload "$binRelative\TiaPortalSourceBridge.exe"
$v21 = Join-Path $payload "engines\v21\$binRelative\TiaPortalSourceBridge.exe"
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tests\Test-ReleaseVersion.ps1') -MainExecutable $main -V21Executable $v21
if ($LASTEXITCODE -ne 0) { throw 'Release version alignment checks failed' }
# Generate the catalog from the exact packaged engine without connecting to TIA.
$psi = [Diagnostics.ProcessStartInfo]::new()
$psi.FileName = $v21
$psi.Arguments = 'mcp --config "' + (Join-Path $payload 'engines\v21\mcp-config.json') + '"'
$psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
$psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true
$psi.StandardOutputEncoding = $utf8
$p = [Diagnostics.Process]::Start($psi)
try {
    $p.StandardInput.WriteLine('{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}')
    $p.StandardInput.Flush()
    $read = $p.StandardOutput.ReadLineAsync()
    if (-not $read.Wait(15000)) { throw 'Catalog generation timed out' }
    $catalog = $read.Result | ConvertFrom-Json
    if ($catalog.error -or -not $catalog.result.tools) { throw 'Invalid V21 catalog' }
    [IO.File]::WriteAllText((Join-Path $payload 'engines\v21\tool-catalog.json'), (ConvertTo-Json -InputObject @($catalog.result.tools) -Depth 60), $utf8)
} finally {
    $p.StandardInput.Close()
    if (-not $p.WaitForExit(3000)) { $p.Kill() }
    $p.Dispose()
}
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tests\Run-Checks.ps1') -MainExecutable $main -V21Executable $v21
if ($LASTEXITCODE -ne 0) { throw 'Offline checks failed' }
# Protocol checks can write worker logs next to the packaged engine configuration.
$payloadPath = (Resolve-Path -LiteralPath $payload).ProviderPath.TrimEnd('\') + '\'
foreach ($relativeLogPath in @('logs', 'engines\v21\logs')) {
    $logDirectory = Join-Path $payload $relativeLogPath
    if (Test-Path -LiteralPath $logDirectory) {
        $resolvedLogs = (Resolve-Path -LiteralPath $logDirectory).ProviderPath
        if (-not $resolvedLogs.StartsWith($payloadPath, [StringComparison]::OrdinalIgnoreCase) -or
            ($resolvedLogs -ne ($payloadPath + $relativeLogPath)) -or
            ((Get-Item -LiteralPath $resolvedLogs).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Unsafe package log path'
        }
        Remove-Item -LiteralPath $resolvedLogs -Recurse -Force
    }
}
$thirdParty = Join-Path $payload 'third-party'
New-Item -ItemType Directory -Force $thirdParty | Out-Null
Copy-BridgeAssetTree -Source (Join-Path $root 'online-helper') -Destination (Join-Path $thirdParty 'S7OnlineWorker')
Assert-BridgePayload -Root $payload
$mutable = @('config.json','mcp-config.json','mcp-config-v21.json')
$lines = @(Get-ChildItem -LiteralPath $payload -Recurse -File | Where-Object {
    $_.Name -notin $mutable -and $_.Extension -in @('.exe','.dll','.xml','.js','.json','.css','.html','.ico','.png','.ps1','.bat','.vbs','.cmd')
} | Sort-Object FullName | ForEach-Object {
    $relative = $_.FullName.Substring($payloadPath.Length).Replace('\','/')
    (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash + '  ' + $relative
})
[IO.File]::WriteAllLines((Join-Path $payload 'runtime-components.sha256'),[string[]]$lines,$utf8)
$exe=$null
$hash=$null
# Reserve a new local folder only after the offline checks have succeeded.
if ((Split-Path -Leaf $root) -eq '02-开发源码') {
    New-Item -ItemType Directory -Path $output -ErrorAction Stop | Out-Null
} else {
    New-Item -ItemType Directory -Path $output -Force | Out-Null
}
if (-not $PortableOnly) {
    & $CompilerPath "/DPayloadDir=$payload" "/DOutputDir=$output" "/DAppVersion=$Version" (Join-Path $root 'installer\Setup.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed' }
    $exe = Join-Path $output "TiaPortalSourceBridge-$Version-Setup.exe"
    $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    [IO.File]::WriteAllText(($exe + '.sha256'), "$hash  $([IO.Path]::GetFileName($exe))`r`n", $utf8)
}
$zipName = "TiaPortalSourceBridge-$Version-Portable.zip"
$zip = Join-Path $stage $zipName
Assert-BridgePayload -Root $payload
Compress-Archive -LiteralPath $payload -DestinationPath $zip -CompressionLevel Optimal -Force
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $entries = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\','/') })
    Assert-BridgeArchiveEntries -Names $entries
    if ($entries -match '(^|/)(logs|simulation-sessions|vm-access|\.ssh)(/|$)|\.log$|/vm-connection[^/]*\.json$') { throw 'Portable ZIP contains runtime artifacts or local pairing data.' }
    foreach ($vmFile in @('scripts/Start-VmDashboard.ps1','scripts/Connect-VmDashboard.ps1','scripts/VmAutoConnect.ps1','scripts/Install-VmHostKey.ps1','scripts/Test-VmSshSetup.ps1','虚拟机启动看板.bat','连接虚拟机看板.bat','虚拟机启用SSH.bat','虚拟机SSH诊断.bat','虚拟机安装宿主机公钥.bat')) {
        if ("TiaPortalSourceBridge-$Version-Portable/$vmFile" -cnotin $entries) { throw "Portable ZIP is missing VM component: $vmFile" }
    }
    foreach ($launcher in @('创建快捷方式.bat','CreateShortcuts.vbs','LaunchWeb.vbs')) {
        if ("TiaPortalSourceBridge-$Version-Portable/$launcher" -cnotin $entries) {
            throw "Portable ZIP is missing launcher: $launcher"
        }
    }
} finally { $archive.Dispose() }
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tests\Test-PortableShortcut.ps1') -Zip $zip
if ($LASTEXITCODE -ne 0) { throw 'Portable shortcut launch test failed' }
$zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
$publishedZip = Join-Path $output $zipName
if (Test-Path -LiteralPath $publishedZip) {
    [IO.File]::Replace($zip,$publishedZip,(Join-Path $stage 'previous-portable.zip'))
} else { [IO.File]::Move($zip,$publishedZip) }
$zip=$publishedZip
[IO.File]::WriteAllText(($zip+'.sha256'),"$zipHash  $zipName",$utf8)
$sums = @("$zipHash  $zipName")
$setupInOutput = Join-Path $output "TiaPortalSourceBridge-$Version-Setup.exe"
if (Test-Path -LiteralPath $setupInOutput -PathType Leaf) {
    $setupHash = (Get-FileHash -LiteralPath $setupInOutput -Algorithm SHA256).Hash
    $sums += "$setupHash  $([IO.Path]::GetFileName($setupInOutput))"
}
[IO.File]::WriteAllLines((Join-Path $output 'SHA256SUMS.txt'),[string[]]$sums,$utf8)
# Keep failed builds for diagnosis; successful packages no longer retain another full payload by default.
if (-not $KeepStaging) { & (Join-Path $PSScriptRoot 'Clear-InstallerStage.ps1') -Stage $stage }
[pscustomobject]@{installer=$exe;sha256=$hash;portable=$zip;portable_sha256=$zipHash;payload=$(if ($KeepStaging) { $payload } else { $null })} | ConvertTo-Json
