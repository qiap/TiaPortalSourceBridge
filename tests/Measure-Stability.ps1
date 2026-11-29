param([Parameter(Mandatory=$true)][string]$Executable, [ValidateRange(3,500)][int]$Samples=11)
$ErrorActionPreference='Stop'
$assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable))
$flags=[Reflection.BindingFlags]'Static, NonPublic'
$tail=$assembly.GetType('TiaPortalSourceBridge.Web.WebServer',$true).GetMethod('ReadTail',$flags)
$summary=$assembly.GetType('TiaPortalSourceBridge.Mcp.ToolTextSummary',$true).GetMethod('Apply',$flags)
$path=[IO.Path]::GetTempFileName()
function Measure-Median($Action) {
    & $Action
    $times=1..$Samples | ForEach-Object {
        $clock=[Diagnostics.Stopwatch]::StartNew()
        & $Action
        $clock.Stop()
        $clock.Elapsed.TotalMilliseconds
    }
    [Math]::Round(@($times | Sort-Object)[[int][Math]::Floor($Samples/2)],3)
}
try {
    $line=('x'*126)+[Environment]::NewLine
    $block=[Text.Encoding]::UTF8.GetBytes(($line*8192))
    $stream=[IO.File]::OpenWrite($path)
    try { for($i=0;$i -lt 16;$i++) { $stream.Write($block,0,$block.Length) } } finally { $stream.Dispose() }
    $data=New-Object 'System.Collections.Generic.Dictionary[string,object]'
    $data['xml']='<Document>'+('x'*2097152)+'</Document>'
    $argsMap=New-Object 'System.Collections.Generic.Dictionary[string,object]'
    $tailMs=Measure-Median { $text=$tail.Invoke($null,@($path,100)); if(($text.Split([char]10)).Length -ne 100) {throw 'tail line count'} }
    $summaryMs=Measure-Median {
        $res=New-Object 'System.Collections.Generic.Dictionary[string,object]'
        $res.Add('structuredContent',$data.psobject.BaseObject)
        $null=$summary.Invoke($null,@('tia_read_block',$argsMap.psobject.BaseObject,$res.psobject.BaseObject))
        if(!$res.ContainsKey('text_summary') -or $res['text_summary'].ContainsKey('error')) {throw 'summary missing'}
    }
    [pscustomobject]@{samples=$Samples;log_bytes=(Get-Item $path).Length;tail_median_ms=$tailMs;xml_chars=$data['xml'].Length;summary_median_ms=$summaryMs} | ConvertTo-Json -Compress
} finally { Remove-Item -LiteralPath $path }
