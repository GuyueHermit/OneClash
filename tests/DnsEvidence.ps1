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
    $legacyPath=Join-Path $scratch 'in.json'
    $converted=Join-Path $scratch 'out.jsonl'
    $id=[guid]::NewGuid().ToString('N')
    $legacy=@([pscustomobject]@{Path='Windows';Type=65;Id=$id;Ms=2.4;Code=9501;Count=0;V4=0;V6=0})
    ConvertTo-Json -InputObject $legacy|Set-Content -LiteralPath $legacyPath
    & $lab Convert -LegacyArray $legacyPath -Samples $converted
    $summary=& $lab Summary -Samples $converted
    if($summary.N -ne 1 -or $summary.NoData -ne 1 -or $summary.Timeouts -or $summary.Success){throw 'Legacy conversion failed'}
    Assert-LabRejects {& $lab Series -Zone 'invalid.test'} 'SuffixVerified'
    Assert-LabRejects {& $lab Tls -SuffixVerified -Zone 'invalid.test'} 'isolated snapshot'
    $data=foreach($code in 87,9501,9003,1460,9002,1223,0){
        [pscustomobject]@{at='2026-01-01T00:00:00Z';phase='reload';Path='Windows';Type=28;Ms=11000.1;Code=$code
            Censored=$code -in 1460,1223;NameId=$id;Id=[guid]::NewGuid().ToString('N');Options=0x3888;cache='cold'}
    }
    $data|ForEach-Object {$_|ConvertTo-Json -Compress}|Set-Content -LiteralPath $path
    $summary=& $lab Summary -Samples $path
    if($summary.Success -ne 1 -or $summary.Errors -ne 3 -or $summary.NoData -ne 1 -or
       $summary.Timeouts -ne 1 -or $summary.Cancelled -ne 1 -or $summary.Censored -ne 2){throw 'Wrong status groups'}
    @('NameId,at,Layer,Event',"$id,2026-01-01T00:00:00.005Z,client,request")|Set-Content -LiteralPath $csv
    $timeline=@(& $lab Timeline -Samples $path -Evidence $csv)
    if(@($timeline|Where-Object {$_.Layer -eq 'client' -and $_.Ms -eq 5}).Count -ne 7 -or
       @($timeline|Where-Object {$_.Layer -eq 'WFP' -and $_.Event -eq 'unknown'}).Count -ne 7){throw 'Timeline invented a missing event'}
    'PASS 16 synthetic DNS evidence checks (no network samples)'
}finally{Remove-OneClashBuildStage $scratch}
