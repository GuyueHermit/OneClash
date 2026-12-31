#requires -Version 7.2
# Synthetic fixtures only. No NRPT, SCM, DNS or remote endpoints.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$lab=Join-Path $PSScriptRoot '..\tools\DnsLab.ps1'
. (Join-Path $PSScriptRoot '..\tools\BuildScratch.ps1')
$scratch=New-OneClashBuildStage
try{
    $path=Join-Path $scratch 'rows.jsonl'
    $csv=Join-Path $scratch 'observations.csv'
    $rows=@(foreach($n in 1..1000){
        [pscustomobject]@{phase='B';Id=[guid]::NewGuid().ToString('N');Path='Windows';Type=28
            Ms=if($n -eq 1000){11050.5}else{$n/100.0}
            Code=if($n -eq 1000){1460}else{9501}}
    })
    $rows|ForEach-Object {$_ | ConvertTo-Json -Compress}|Set-Content -LiteralPath $path -Encoding utf8
    $summary=& $lab Summary -Samples $path
    if($summary.N -ne 1000 -or $summary.P50 -ne 5 -or $summary.P95 -ne 9.5 -or
       $summary.P99 -ne 9.9 -or $summary.Max -ne 11050.5 -or $summary.Slow -ne 1 -or
       $summary.Timeouts -ne 1 -or $summary.RetryBand -ne 1){throw 'Incorrect percentile or failure count'}
    function Assert-LabRejects([scriptblock]$Action,[string]$Reason){
        try{& $Action|Out-Null}catch{if($_.Exception.Message.Contains($Reason)){return};throw}
        throw "Missing expected failure $Reason"
    }
    # Only call Wire without the mandatory isolation flag. It must stop before any I/O.
    Assert-LabRejects {& $lab Wire -Samples $path} 'Requires a disposable'
    Add-Content -LiteralPath $path -Value ($rows[0]|ConvertTo-Json -Compress)
    Assert-LabRejects {& $lab Summary -Samples $path} 'duplicate DNS sample'
    $rows[0]|ConvertTo-Json -Compress|Set-Content -LiteralPath $path
    $events=@('Id,Family,Transport,Kind,Capture,Server')
    foreach($family in 'IPv4','IPv6'){
        foreach($p in 'UDP','TCP'){$events+="$([guid]::NewGuid().ToString('N')),$family,$p,positive,yes,yes"}
    }
    $upstream="$($rows[1].Id),IPv4,UDP,upstream,yes,yes"
    $local="$($rows[0].Id),IPv4,UDP,local,no,no"
    $observe={& $lab Observe -Samples $path -Evidence $csv}
    ($events+$upstream+$local)|Set-Content -LiteralPath $csv
    if((& $observe) -notlike 'No unauthorized events*'){throw 'Clean comparison failed'}
    ($events+$upstream+$local+"$($rows[2].Id),IPv6,TCP,unauthorized,no,yes")|Set-Content -LiteralPath $csv
    Assert-LabRejects $observe 'FAIL unauthorized'
    ($events[0..3]+$upstream+$local)|Set-Content -LiteralPath $csv
    Assert-LabRejects $observe 'missing IPv6 TCP'
    ($events+$local)|Set-Content -LiteralPath $csv
    Assert-LabRejects $observe 'missing controlled upstream'
    ($events+$upstream)|Set-Content -LiteralPath $csv
    Assert-LabRejects $observe 'incomplete correlation'
    ($events+$upstream+$local.Replace('no,no','yes,no'))|Set-Content -LiteralPath $csv
    Assert-LabRejects $observe 'physical packet labelled local'
    ($events+$upstream+$local.Replace('local','unknown'))|Set-Content -LiteralPath $csv
    Assert-LabRejects $observe 'malformed observation'
    ($events+$upstream+$local+$events[1])|Set-Content -LiteralPath $csv
    Assert-LabRejects $observe 'reused positive control'
    'PASS 11 synthetic DNS evidence checks (no network samples)'
}finally{Remove-OneClashBuildStage $scratch}
