$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$checks=0
foreach($edition in @('Build-ProjectIndex.ps1','engines\v21\Build-ProjectIndex.ps1')) {
    $text=[IO.File]::ReadAllText((Join-Path $root $edition))
    $tokens=$null;$errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseInput($text,[ref]$tokens,[ref]$errors)
    if($errors){throw "Script syntax: $errors"}
    $scopeFunction=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-ScopeStatus'},$true)
    . ([scriptblock]::Create($scopeFunction.Extent.Text))
    $batchFunction=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-NextIndexBatchSize'},$true)
    . ([scriptblock]::Create($batchFunction.Extent.Text))
    foreach($test in @(@(25,100,200,25,15000,50),@(50,60,200,50,15000,60),@(50,100,15000,4,15000,3),@(8,8,0,4,15000,8),@(5,20,30000,1,100,1))) {
        $actual=Get-NextIndexBatchSize $test[0] $test[1] $test[2] $test[3] $test[4]
        if($actual -ne $test[5]){throw "Wrong adaptive batch size $actual; expected $($test[5])"}
        $checks++
    }
    $start=$text.IndexOf('    $catalogErrors=')
    $end=$text.IndexOf("`n}",$start)
    $finalize=[scriptblock]::Create($text.Substring($start,$end-$start))
    foreach($case in @(
        @{scope='PLC';ready=235;errors=0;warning=$true;want=0},
        @{scope='HMI';ready=230;errors=0;warning=$true;want=0},
        @{scope='Hardware';ready=74;errors=0;warning=$true;want=0},
        @{scope='PLC';ready=234;errors=1;warning=$true;want=2},
        @{scope='PLC';ready=234;errors=0;warning=$false;want=2},
        @{scope='All';ready=539;errors=0;warning=$true;want=0},
        @{scope='All';ready=538;errors=1;warning=$true;want=2},
        @{scope='HMI';ready=230;errors=0;warning=$true;catalog='HMI catalog Panel: read failed';want=2},
        @{scope='PLC';ready=235;errors=0;warning=$true;catalog='HMI catalog Panel: read failed';want=0},
        @{scope='Hardware';ready=74;errors=0;warning=$true;catalog='Hardware catalog: read failed';want=2}
    )) {
        $Scope=$case.scope
        $layers=@(@{layer='plc';total=235;ready=0;errors=0},@{layer='hmi';total=230;ready=0;errors=0},@{layer='hardware';total=74;ready=0;errors=0})
        if($Scope -ne 'All'){$layer=$layers|Where-Object {$_.layer -eq $Scope.ToLowerInvariant()};$layer.ready=$case.ready;$layer.errors=$case.errors}
        $status=@{total=539;ready=$case.ready;pending=(539-$case.ready);errors=$case.errors;layers=$layers;warnings=@()}
        if($case.warning){$status.warnings=@('本结果不包含集成连接；Connections 空列表不代表 HMI 没有 PLC 连接。')}
        if($case.catalog){$status.warnings+=@($case.catalog)}
        $scopeStatus=Get-ScopeStatus $status
        $kindFilter=switch($Scope){'PLC'{'plc.'};'HMI'{'hmi.'};'Hardware'{'hardware'};default{''}}
        $report=@{failed_objects=@();warnings=$status.warnings}
        . $finalize
        if($exitCode -ne $case.want -or $report.completed -ne ($case.want -eq 0)){throw "Wrong completion: $edition $Scope"}
        if($case.warning -and $report.warnings.Count -lt 1){throw 'Coverage notice was lost'}
        $checks++
    }
}
Write-Host "PASS: $checks index-scope completion cases"
# Exercise selection with an isolated record for this test process. No live host is contacted.
$scriptPath = Join-Path $root 'scripts\LocalMcpHost.ps1'
$fixture = [IO.Directory]::CreateDirectory((Join-Path $env:TEMP ('tia-index-host-' + [guid]::NewGuid().ToString('N')))).FullName
$log = [IO.Directory]::CreateDirectory((Join-Path $fixture 'logs')).FullName
$own = [Diagnostics.Process]::GetCurrentProcess()
try {
    $image = $own.MainModule.FileName
    $cli = Join-Path $fixture 'mcp-config.json'
    $dashboard = Join-Path $fixture 'config.json'
    $stamp = Join-Path $log 'config.json.mcp-host'
    [IO.File]::WriteAllText($cli,'{}')
    [IO.File]::WriteAllText($dashboard,'{}')
    $fields = @($dashboard,$own.Id,$own.StartTime.ToUniversalTime().Ticks,[Guid]::NewGuid().ToString('N'))
    foreach ($case in @('missing','valid','different','oldPid','otherExe','malformed','wrongPath')) {
        $candidateExe = $image
        $state = [string[]]$fields.Clone()
        [IO.File]::WriteAllText($dashboard,'{}')
        if ($case -eq 'different') { [IO.File]::WriteAllText($dashboard,'{"connectionMode":"Other"}') }
        if ($case -eq 'oldPid') { $state[2]='0' }
        if ($case -eq 'otherExe') { $candidateExe=Join-Path $fixture 'other.exe' }
        if ($case -eq 'malformed') { $state[3]='invalid' }
        if ($case -eq 'wrongPath') { $state[0]=$cli }
        if ($case -ne 'missing') { [IO.File]::WriteAllLines($stamp,$state) }
        $chosen = & $scriptPath -Mode IndexConfig -ToolRoot $fixture -Executable $candidateExe
        $wantConfig = if ($case -eq 'valid') { $dashboard } else { $cli }
        if ($chosen -ne $wantConfig) { throw "Wrong CLI host selection for $case" }
    }
    Write-Host 'PASS: 7 default CLI host identity and configuration checks'
} finally {
    $own.Dispose()
    foreach ($file in @('config.json','mcp-config.json','logs\config.json.mcp-host')) {
        [IO.File]::Delete((Join-Path $fixture $file))
    }
    [IO.Directory]::Delete($log)
    [IO.Directory]::Delete($fixture)
}
