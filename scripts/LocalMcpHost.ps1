param(
    [Parameter(Mandatory=$true)][ValidateSet('IndexConfig','Stop')][string]$Mode,
    [Parameter(Mandatory=$true)][string]$ToolRoot,
    [Parameter(Mandatory=$true)][string]$Executable
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($ToolRoot)
$image = [IO.Path]::GetFullPath($Executable)
$defaultConfig = Join-Path $root 'mcp-config.json'
$dashboardConfig = Join-Path $root 'config.json'
$activeConfig = $null
# A stale marker (including a reused PID) must never select another installation.
foreach ($name in @('config.json','mcp-config.json','mcp-config-v21.json')) {
    $config = Join-Path $root $name
    $record = Join-Path $root ('logs\' + $name + '.mcp-host')
    if (![IO.File]::Exists($record)) { continue }
    $process = $null
    try {
        $fields = [IO.File]::ReadAllLines($record)
        $generation = [Guid]::Empty
        if ($fields.Length -ne 4 -or $fields[0] -ne $config -or
            ![Guid]::TryParseExact($fields[3],'N',[ref]$generation)) { continue }
        $process = [Diagnostics.Process]::GetProcessById([int]$fields[1])
        if ($process.MainModule.FileName -eq $image -and
            $process.StartTime.ToUniversalTime().Ticks -eq [long]$fields[2] -and !$process.HasExited) {
            $activeConfig = $config
            break
        }
    } catch [SystemException] { continue }
    finally { if ($process) { $process.Dispose() } }
}
if ($Mode -eq 'Stop') {
    # stop-mcp independently verifies the current host generation, checks active tasks and waits for exit.
    if (!$activeConfig) { $activeConfig = $dashboardConfig }
    & $image stop-mcp --config $activeConfig
    exit $LASTEXITCODE
}
if ($activeConfig -and $activeConfig -ne $defaultConfig -and [IO.File]::Exists($defaultConfig) -and [IO.File]::Exists($activeConfig)) {
    if ((Get-FileHash -LiteralPath $defaultConfig).Hash -eq (Get-FileHash -LiteralPath $activeConfig).Hash) {
        return $activeConfig
    }
}
return $defaultConfig
