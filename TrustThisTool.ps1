[CmdletBinding()]
param([switch]$Remove, [switch]$QuietIfNotAdmin, [switch]$CheckOnly, [switch]$V21Only)
$ErrorActionPreference = 'Stop'
if ($Remove -and $CheckOnly) { throw 'Use -Remove or -CheckOnly separately.' }
if (-not [Environment]::Is64BitProcess) { throw 'Use 64-bit Windows PowerShell.' }
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$isAdmin = ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin -and -not $CheckOnly) {
    if ($QuietIfNotAdmin) { Write-Output '[INFO] Registration skipped. Use TrustThisTool.bat for the installed build.'; return }
    throw 'Administrator rights required. Run TrustThisTool.bat and review the UAC prompt.'
}

# Keep one policy for both workers. Only the installed SDKs and exact paths under this installation qualify.
$base = 'HKLM:\SOFTWARE\Siemens\Automation\Openness'
$worker = 'src\TiaPortalSourceBridge\bin\Release\net48\TiaPortalSourceBridge.exe'
function Get-BridgeTrustRow([string]$Key, [string]$Path, [string]$Time, [string]$Hash) {
    $state = 'missing'
    $owned = $null
    $matched = $false
    $taken = @{}
    if (Test-Path -LiteralPath $Key) {
        foreach ($child in Get-ChildItem -LiteralPath $Key) {
            $taken[$child.PSChildName] = $true
            if ($state -eq 'missing') { $state='other_path' }
            if (-not [string]::Equals([string]$child.GetValue('Path'),$Path,[StringComparison]::OrdinalIgnoreCase)) { continue }
            if ($child.GetValue('SourceBridgeOwner') -ceq 'TiaPortalSourceBridge' -and $child.PSChildName -match '^Entry( \(\d+\))?$') {
                $owned = $child.PSChildName
            }
            if ($child.GetValue('FileHash') -cne $Hash) {
                if ($state -ne 'timestamp_changed') { $state='hash_changed' }
            } elseif ($child.GetValue('DateModified') -cne $Time) { $state='timestamp_changed' }
            else { $matched=$true }
        }
    }
    if ($matched) { $state='matched' }
    $slot = 'Entry'
    $n=0
    while ($taken.ContainsKey($slot)) { $n++; $slot="Entry ($n)" }
    [pscustomobject]@{ State=$state; Owned=$owned; Free=$slot }
}

$targets = @(foreach ($major in 16..21) {
    if ($V21Only -and $major -ne 21) { continue }
    if (-not (Test-Path -LiteralPath "$base\$major.0\PublicAPI")) { continue }
    if ($major -eq 21) {
        $appKey = "$base\AllowList\TiaPortalSourceBridge.exe"
        $path = Join-Path $PSScriptRoot "engines\v21\$worker"
    } else {
        $appKey = "$base\$major.0\Whitelist\TiaPortalSourceBridge.exe"
        $path = Join-Path $PSScriptRoot $worker
    }
    [pscustomobject]@{ Version="V$major"; Path=$path; Key=$appKey }
})
if ($targets.Count -eq 0) {
    if ($QuietIfNotAdmin -or $CheckOnly) { Write-Output '[INFO] No supported Openness PublicAPI detected.'; return }
    throw 'No installed Openness PublicAPI detected. No registry changes made.'
}
foreach ($target in $targets) {
    $path=$target.Path
    $key=$target.Key
    if ($Remove) {
        # Explicit removal only, scoped to our own entry for this exact path. No recursive removal.
        $owned=(Get-BridgeTrustRow $key $path '' '').Owned
        if ($owned) {
            $ownedKey=Join-Path $key $owned
            if ((Get-Item -LiteralPath $ownedKey).SubKeyCount -ne 0) { throw 'Unexpected subkey. Nothing removed.' }
            Remove-Item -LiteralPath $ownedKey -ErrorAction Stop
            Write-Output ("Removed managed entry for "+$target.Version+" "+$path)
        }
        continue
    }
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        if ($CheckOnly -or $QuietIfNotAdmin) { Write-Output ($target.Version+' missing_exe '+$path); continue }
        throw "Missing installed worker: $path"
    }
    $path=(Resolve-Path -LiteralPath $path).ProviderPath
    $stream=[IO.File]::OpenRead($path)
    $sha=[Security.Cryptography.SHA256]::Create()
    try {
        $hash=[Convert]::ToBase64String($sha.ComputeHash($stream))
        $modified=[IO.File]::GetLastWriteTimeUtc($path).ToString('yyyy/MM/dd HH:mm:ss.fff',[Globalization.CultureInfo]::InvariantCulture)
        $row=Get-BridgeTrustRow $key $path $modified $hash
        if (-not $CheckOnly -and $row.State -ne 'matched') {
            $slot=$row.Owned
            if (-not $slot) {
                $slot=$row.Free
                if (-not (Test-Path -LiteralPath $key)) { $null=New-Item -Path $key -Force }
                $null=New-Item -Path (Join-Path $key $slot) -ErrorAction Stop
            }
            $destination=Join-Path $key $slot
            $data=[ordered]@{SourceBridgeOwner='TiaPortalSourceBridge';Path=$path;DateModified=$modified;FileHash=$hash}
            foreach ($item in $data.GetEnumerator()) {
                $null=New-ItemProperty -LiteralPath $destination -Name $item.Key -Value $item.Value -PropertyType String -Force
            }
            $row=Get-BridgeTrustRow $key $path $modified $hash
            if ($row.State -ne 'matched') { throw "Registration readback failed for $path" }
        }
        Write-Output ($target.Version+' '+$row.State+' '+$path)
    } finally { $sha.Dispose(); $stream.Dispose() }
}
