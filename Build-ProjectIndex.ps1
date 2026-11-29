param(
    [Parameter(Position=0)][string]$ProjectPath,
    [switch]$PauseOnCompletion,
    [switch]$Resume,
    [switch]$ForceRebuild,
    [ValidateSet("PLC","HMI","Hardware","All")][string]$Scope="PLC",
    [ValidateRange(1,1000)][int]$BatchSize=25,
    [ValidateRange(100,60000)][int]$TimeBudgetMs=15000,
    [string]$ReportPath,
    [string]$ExecutablePath,
    [string]$ConfigPath,
    [ValidateRange(1,720)][int]$RequestTimeoutSeconds=660
)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$utf8=[Text.UTF8Encoding]::new($false)
$process=$null
$inputWriter=$null
$stderr=$null
$report=$null
$exitCode=1
$cancelled=$false
$timer=[Diagnostics.Stopwatch]::StartNew()

function Select-IndexProject {
    Add-Type -AssemblyName System.Windows.Forms
    [Windows.Forms.Application]::EnableVisualStyles()
    $recentPath=Join-Path $PSScriptRoot 'profiles\index-cli-recent.json'
    $lastProject=''
    foreach($candidate in @($recentPath,(Join-Path $PSScriptRoot 'recent.json'))) {
        if(Test-Path -LiteralPath $candidate -PathType Leaf){
            try{$lastProject=(Get-Content -LiteralPath $candidate -Raw -Encoding UTF8|ConvertFrom-Json).LastProjectPath}catch{}
            if($lastProject -and (Test-Path -LiteralPath $lastProject -PathType Leaf)){break}
            $lastProject=''
        }
    }
    $dialog=[Windows.Forms.OpenFileDialog]::new()
    try {
        $dialog.Title='选择要建立索引的 TIA Portal 工程'
        $dialog.Filter='TIA Portal V16–V21 工程|*.ap16;*.ap17;*.ap18;*.ap19;*.ap20;*.ap21;*.als16;*.als17;*.als18;*.als19;*.als20;*.als21|所有文件 (*.*)|*.*'
        $dialog.CheckFileExists=$true;$dialog.CheckPathExists=$true
        $dialog.Multiselect=$false;$dialog.RestoreDirectory=$true
        if($lastProject){$dialog.InitialDirectory=Split-Path -Parent $lastProject;$dialog.FileName=Split-Path -Leaf $lastProject}
        else{$dialog.InitialDirectory=Split-Path -Parent $PSScriptRoot}
        if($dialog.ShowDialog() -ne [Windows.Forms.DialogResult]::OK){return ''}
        $selected=$dialog.FileName
        if([IO.Path]::GetExtension($selected) -match '^\.(?:ap|als)(?:1[6-9]|2[01])$'){
            try{
                [IO.Directory]::CreateDirectory((Split-Path -Parent $recentPath))|Out-Null
                [IO.File]::WriteAllText($recentPath,(@{LastProjectPath=$selected}|ConvertTo-Json -Compress),$utf8)
            }catch{Write-Host ('未能记住上次选择的位置：'+$_.Exception.Message)}
        }
        return $selected
    } finally {$dialog.Dispose()}
}

function Get-ScopeStatus($Status) {
    if($Scope -eq 'All'){return $Status}
    $layer=@($Status.layers|Where-Object {$_.layer -eq $Scope.ToLowerInvariant()})
    if($layer.Count -eq 0){return @{total=0;ready=0;pending=0;errors=0}}
    return @{total=[int]$layer[0].total;ready=[int]$layer[0].ready;pending=([int]$layer[0].total-[int]$layer[0].ready);errors=[int]$layer[0].errors}
}

function Get-NextIndexBatchSize([int]$Current,[int]$Maximum,[long]$ElapsedMs,[int]$Processed,[int]$BudgetMs) {
    if($ElapsedMs -le 0 -or $Processed -le 0){return $Current}
    $estimate=[Math]::Floor(0.75 * $BudgetMs * $Processed / $ElapsedMs)
    return [int][Math]::Max(1,[Math]::Min($Maximum,[Math]::Min($Current * 2,$estimate)))
}

function Invoke-IndexRequest([string]$Method,$Parameters) {
    $script:requestId++
    $request=@{jsonrpc='2.0';id=$script:requestId;method=$Method;params=$Parameters}|ConvertTo-Json -Depth 30 -Compress
    $inputWriter.WriteLine($request)
    $read=$process.StandardOutput.ReadLineAsync()
    if(-not $read.Wait($RequestTimeoutSeconds*1000)){throw '索引请求超时；已保存的索引检查点可用 -Resume 继续。'}
    if($null -eq $read.Result){throw '索引进程已退出，没有返回结果。'}
    $reply=$read.Result|ConvertFrom-Json
    if($reply.id -ne $script:requestId){throw '索引服务返回了不匹配的请求编号。'}
    if($reply.error){throw ('索引协议错误：'+$reply.error.message)}
    if($reply.result.isError){throw ('索引操作失败：'+$reply.result.content[0].text)}
    return $reply.result
}

try {
    if([string]::IsNullOrWhiteSpace($ProjectPath)){
        $ProjectPath=Select-IndexProject
        if([string]::IsNullOrWhiteSpace($ProjectPath)){$cancelled=$true;$exitCode=0;Write-Host '已取消，没有建立或修改索引。';return}
    }
    $project=[IO.Path]::GetFullPath($ProjectPath)
    if(-not (Test-Path -LiteralPath $project -PathType Leaf)){throw ('工程文件不存在：'+$project)}
    if([IO.Path]::GetExtension($project) -notmatch '^\.(?:ap|als)(?:1[6-9]|2[01])$'){throw '请选择 V16–V21 的 .ap 或 .als 工程文件。'}
    if(-not $ExecutablePath){
        $ExecutablePath=Join-Path $PSScriptRoot 'src\TiaPortalSourceBridge\bin\Release\net48\TiaPortalSourceBridge.exe'
        if(-not (Test-Path -LiteralPath $ExecutablePath)){$ExecutablePath=Join-Path $PSScriptRoot 'online-bin\TiaPortalSourceBridge.exe'}
    }
    $ExecutablePath=[IO.Path]::GetFullPath($ExecutablePath)
    if(-not (Test-Path -LiteralPath $ExecutablePath -PathType Leaf)){throw '未找到工具主程序，请先构建或安装工具。'}
    if(-not $ConfigPath){
        $ConfigPath = & (Join-Path $PSScriptRoot 'scripts\LocalMcpHost.ps1') -Mode IndexConfig -ToolRoot $PSScriptRoot -Executable $ExecutablePath
    }
    $ConfigPath=[IO.Path]::GetFullPath($ConfigPath)
    if(-not (Test-Path -LiteralPath $ConfigPath -PathType Leaf)){throw ('配置文件不存在：'+$ConfigPath)}
    $indexDirectory=Join-Path (Join-Path (Split-Path -Parent $project) '.tia-source-index') ([IO.Path]::GetFileName($project))
    if(-not $ReportPath){$ReportPath=Join-Path $indexDirectory 'last-build-report.json'}
    $ReportPath=[IO.Path]::GetFullPath($ReportPath)
    if($ReportPath -eq $project -or $ReportPath -eq $ConfigPath -or $ReportPath -eq $ExecutablePath){throw '报告路径不能覆盖工程、配置或主程序。'}
    if((Split-Path -Parent $ReportPath) -eq $indexDirectory -and ([IO.Path]::GetFileName($ReportPath) -in @('catalog.json','dirty.json','write.lock','query-cache.json'))){throw '报告路径不能覆盖索引内部文件。'}
    if($Resume -and $ForceRebuild){throw '续建与强制重建不能同时选择。'}
    $kindFilter=switch($Scope){'PLC'{'plc.'};'HMI'{'hmi.'};'Hardware'{'hardware'};default{''}}
    $report=[ordered]@{scope=$Scope;project_path=$project;started_at=[DateTimeOffset]::Now.ToString('o');mode=$(if($Resume){'resume'}elseif($ForceRebuild){'rebuild'}else{'incremental'});completed=$false;partial=$false;total=0;ready=0;pending=0;errors=0;warnings=@();batches=@();failed_objects=@();failure='';index_directory=$indexDirectory;report_path=$ReportPath}
    Write-Host ('工程：'+$project)
    Write-Host ('建立目录和 {0} 层内容索引；可用 -Resume 继续。' -f $Scope)
    $info=[Diagnostics.ProcessStartInfo]::new()
    $info.FileName=$ExecutablePath
    # Share the matching host and its project workers when the dashboard is running.
    $info.Arguments='mcp-dashboard-client --config "'+$ConfigPath+'"'
    $info.WorkingDirectory=$PSScriptRoot
    $info.UseShellExecute=$false;$info.CreateNoWindow=$true
    $info.RedirectStandardInput=$true;$info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
    $info.StandardOutputEncoding=$utf8;$info.StandardErrorEncoding=$utf8
    $process=[Diagnostics.Process]::Start($info)
    $stderr=$process.StandardError.ReadToEndAsync()
    $inputWriter=[IO.StreamWriter]::new($process.StandardInput.BaseStream,$utf8);$inputWriter.AutoFlush=$true
    $script:requestId=0
    $init=Invoke-IndexRequest 'initialize' @{protocolVersion='2025-06-18';capabilities=@{};clientInfo=@{name='full-project-index-cli';version='1'}}
    $catalogTools=Invoke-IndexRequest 'tools/list' @{}
    if('tia_build_project_index' -notin $catalogTools.tools.name){throw '此主程序没有工程索引接口，请更新到3.0或更高版本。'}
    $catalog=Invoke-IndexRequest 'tools/call' @{name='tia_build_project_index';arguments=@{project_path=$project;detail_level='catalog';refresh_catalog=(-not $Resume);force=[bool]$ForceRebuild;kind_filter=$kindFilter;include_hardware=$true;response_mode='compact'}}
    $status=$catalog.structuredContent
    $scopeStatus=Get-ScopeStatus $status
    foreach($key in @('total','ready','pending','errors')){$report[$key]=[int]$status.$key}
    $report.warnings=@($status.warnings)
    Write-Host ('工程目录：{0} 个对象；本次范围 {1}：{2} 个对象，开始分批读取。' -f $status.total,$Scope,$scopeStatus.total)
    $report['reused_ready']=[int]$scopeStatus.ready
    Write-Host ('当前范围可复用 {0} 项，待处理 {1} 项。' -f $scopeStatus.ready,$scopeStatus.pending)
    $report['scope_status']=$scopeStatus
    $reasonLabels=@{catalog_only='首次读取';missing_content='缓存缺失';forced_refresh='强制重建';marked_dirty='有工程写入';metadata_changed='块属性变更';no_comparable_stamp='缺少可比时间戳';stamp_changed='修改时间变化'}
    $batchLimit=[Math]::Max(100,([int]$status.total*2+10))
    $currentBatchSize=$BatchSize
    $maximumBatchSize=if($PSBoundParameters.ContainsKey('BatchSize')){$BatchSize}else{100}
    for($batch=1;$batch -le $batchLimit -and $scopeStatus.pending -gt 0;$batch++) {
        $reply=Invoke-IndexRequest 'tools/call' @{name='tia_build_project_index';arguments=@{project_path=$project;detail_level='content';kind_filter=$kindFilter;include_all_content=($Scope -eq 'All');max_objects=$currentBatchSize;time_budget_ms=$TimeBudgetMs;response_mode='compact'}}
        $data=$reply.structuredContent;$status=$data.status;$scopeStatus=Get-ScopeStatus $status
        foreach($key in @('total','ready','pending','errors')){$report[$key]=[int]$status.$key}
        $report.warnings=@($status.warnings)
        $report['scope_status']=$scopeStatus
        $readReasons=@($data.read_reasons.PSObject.Properties | Where-Object Name | ForEach-Object {
            $label=$reasonLabels[$_.Name]; if(!$label){$label='待重新核对'}
            '{0} {1}' -f $label,$_.Value
        })
        if($readReasons.Count){Write-Host ('读取原因：'+($readReasons -join '，'))}
        $report.batches+=@{batch=$batch;max_objects=$currentBatchSize;elapsed_ms=$data.elapsed_ms;read_reasons=$data.read_reasons;updated=[int]$data.updated;failed=[int]$data.failed;ready=[int]$status.ready;pending=[int]$status.pending;execution_ms=$reply._meta.performance.execution_ms}
        $currentBatchSize=Get-NextIndexBatchSize $currentBatchSize $maximumBatchSize $data.elapsed_ms ([int]$data.updated+[int]$data.failed) $TimeBudgetMs
        Write-Host ('[{0}] {1} 已索引 {2}/{3}，失败 {4}，本批新增 {5}。' -f $batch,$Scope,$scopeStatus.ready,$scopeStatus.total,$scopeStatus.errors,$data.updated)
        if([int]$scopeStatus.pending -eq 0 -or [int]$scopeStatus.pending -eq [int]$scopeStatus.errors){break}
        if(([int]$data.updated+[int]$data.failed) -eq 0){throw '本批没有取得进展，但仍有未完成对象；请查看索引状态后重试。'}
        if($batch -eq $batchLimit){throw '索引持续变化或批次数超出上限；已保留进度，可以 -Resume 继续。'}
    }
    # Query errors from the persistent catalog, including errors inherited by -Resume.
    for($offset=0;$status.errors -gt 0 -and $offset -lt [int]$status.total;$offset+=500) {
        $tree=Invoke-IndexRequest 'tools/call' @{name='tia_get_project_tree';arguments=@{project_path=$project;offset=$offset;limit=500;response_mode='compact'}}
        foreach($item in @($tree.structuredContent.objects)) {
            if($item.state -eq 'error'){$report.failed_objects+=@{name=$item.name;kind=$item.kind;owner=$item.owner;group_path=$item.group_path;error=$item.error}}
        }
    }
    # Keep catalog-read failures distinct from documented coverage limitations.
    $catalogErrors=@($status.warnings | Where-Object {
        if($_ -eq '本结果不包含集成连接；Connections 空列表不代表 HMI 没有 PLC 连接。' -or $_.StartsWith('Previous index rebuilt:')){return $false}
        if($_.StartsWith('HMI catalog ')){return $Scope -in @('HMI','All')}
        if($_.StartsWith('Hardware catalog:')){return $Scope -in @('Hardware','All')}
        return $true
    })
    $report['catalog_errors']=$catalogErrors
    $report.completed=([int]$scopeStatus.pending -eq 0 -and [int]$scopeStatus.errors -eq 0 -and $catalogErrors.Count -eq 0)
    $report['deferred_objects']=[int]$status.pending-[int]$scopeStatus.pending
    $report.partial=(-not $report.completed)
    $exitCode=if($report.completed){0}else{2}
    if($report.completed){Write-Host ('{0} 索引已完成：{1}/{2}，失败 0。' -f $Scope,$scopeStatus.ready,$scopeStatus.total)}
    else {
        Write-Host ('{0} 索引部分完成：已索引 {1}/{2}，未完成 {3}，失败 {4}。' -f $Scope,$scopeStatus.ready,$scopeStatus.total,$scopeStatus.pending,$scopeStatus.errors)
        foreach($item in $report.failed_objects|Where-Object {$Scope -eq 'All' -or $_.kind.StartsWith($kindFilter)}){Write-Host ('  '+$item.name+'：'+$item.error)}
    }
    if($report.deferred_objects -gt 0){Write-Host ('其他范围尚未读取 {0} 项，不影响本次 {1} 范围的完成状态。' -f $report.deferred_objects,$Scope)}
    foreach($warning in $report.warnings){Write-Host ($(if($catalogErrors -contains $warning){'  目录读取失败：'}else{'  覆盖范围提示：'})+$warning)}
}
catch {
    $exitCode=1
    if($report){$report.failure=$_.Exception.Message}
    [Console]::Error.WriteLine($_.Exception.Message)
}
finally {
    if($inputWriter){try{$inputWriter.Close()}catch{}}
    if($process){
        try{if(-not $process.WaitForExit(5000)){$process.Kill();$process.WaitForExit(2000)|Out-Null}}catch{}
        if($stderr -and $stderr.IsCompleted -and $exitCode -eq 1){$diagnostic=$stderr.Result;if($diagnostic){[Console]::Error.WriteLine($diagnostic)}}
        $process.Dispose()
    }
    $timer.Stop()
    if($report){
        $report['finished_at']=[DateTimeOffset]::Now.ToString('o');$report['elapsed_ms']=$timer.ElapsedMilliseconds;$report['exit_code']=$exitCode
        try{
            [IO.Directory]::CreateDirectory((Split-Path -Parent $ReportPath))|Out-Null
            $temporaryReport=$ReportPath+'.'+[Guid]::NewGuid().ToString('N')+'.tmp'
            try {
                [IO.File]::WriteAllText($temporaryReport,($report|ConvertTo-Json -Depth 15),$utf8)
                if([IO.File]::Exists($ReportPath)){[IO.File]::Replace($temporaryReport,$ReportPath,[NullString]::Value)}else{[IO.File]::Move($temporaryReport,$ReportPath)}
            } finally {if([IO.File]::Exists($temporaryReport)){[IO.File]::Delete($temporaryReport)}}
            Write-Host ('索引位置：'+$indexDirectory)
            Write-Host ('结果报告：'+$ReportPath)
            Write-Host ('总用时：{0:N2} 秒。' -f ($timer.ElapsedMilliseconds/1000))
        }catch{[Console]::Error.WriteLine('无法写入索引报告：'+$_.Exception.Message);$exitCode=1}
    }
    if($PauseOnCompletion -and -not $cancelled){Read-Host '按 Enter 关闭窗口'|Out-Null}
}
exit $exitCode
