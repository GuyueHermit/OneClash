#requires -Version 7.2
# Synthetic reports exercise only the reader. They are never benchmark evidence.
$ErrorActionPreference='Stop'
$tools=Join-Path (Split-Path -Parent $PSScriptRoot) 'tools'
. "$tools\BuildScratch.ps1"
$reader=Join-Path $tools 'Read-Soak.ps1'
$failed=[Collections.Generic.List[string]]::new()
$checks=0

function New-SoakTiming([int]$Count,[switch]$Handset) {
    $value=[int]($Count -gt 0)
    if($Handset){return "$Count/$value/$value"}
    return @{n=$Count; p50=$value; p95=$value; max=$value}
}

function New-SoakRow([int]$Cycles,[switch]$Handset,[switch]$Last) {
    $seconds=30*$Cycles
    $sample=[ordered]@{
        final=[bool]$Last; version='1.5.0'; started='2026-12-28T20:00:00.0000000+00:00'
        seconds=$seconds; sent=$seconds; samples=$seconds/5; cycles=$Cycles
        viaA=2*$Cycles; viaB=25*$Cycles; blocked=3*$Cycles; leaked=0; errors=0; orphan=0
        crashes=[math]::Floor($Cycles/4); refreshFailures=$Cycles; body=417792*$Cycles
        down=420000*$Cycles; up=1200*$Cycles; late=0
    }
    if($Handset){
        $sample.ms=1000*$seconds
        $sample.peakKiB=140000; $sample.coreKiB=50000; $sample.fds=160; $sample.coreFds=32
        $sample.rssKiB=120000; $sample.currentFd=150
        $sample.fg=15*$Cycles; $sample.bg=15*$Cycles
        $sample.body=5MB*$Cycles; $sample.down=$sample.body+3000*$Cycles
        $sample.crashes=[math]::Floor($Cycles/5)
        $sample.receivedA=$sample.viaA; $sample.receivedB=$sample.viaB
        $sample.receivedPayload=5*$Cycles; $sample.absent=0; $sample.wrongEndpoint=0
        $sample.normalAfter=0; $sample.retryOK=0
        $sample.crashTail=[long](1000*$sample.crashes)
        $sample.ledger=$sample.down-$sample.crashTail
    }else{
        $sample.ledger=@{Down=$sample.down;Up=$sample.up}
        $sample.peak=100MB; $sample.corePeak=30MB; $sample.handles=500; $sample.coreHandles=200
        $sample.currentRss=90MB; $sample.currentHandles=400
        $sample.response=New-SoakTiming $seconds
    }
    $sample.launch=New-SoakTiming (1+$Cycles-$sample.crashes) -Handset:$Handset
    $sample.recovery=New-SoakTiming $sample.crashes -Handset:$Handset
    $sample.returnOfB=New-SoakTiming $Cycles -Handset:$Handset
    $sample | ConvertTo-Json -Compress
}

function Test-SoakFile([string]$Name,[string[]]$Rows,[int]$Seconds=120,[switch]$Good) {
    $script:checks++
    $file=Join-Path $lab "$Name.log"
    [IO.File]::WriteAllLines($file,$Rows,[Text.UTF8Encoding]::new($false))
    try{
        $result=& $reader -Path $file -Seconds $Seconds -RequireClean
        if(!$Good -or !$result.Clean -or $result.Requests -ne $Seconds){$failed.Add($Name)}
        if($Seconds -gt 3600 -and $Good -and ($result.FirstHour.Requests -ne 3600 -or
            $result.FirstHour.Cycles -ne 120 -or $result.FirstHour.DirectIDs -ne 0)){
            $failed.Add("$Name (missing first hour)")
        }
    }catch{
        if($Good){$failed.Add("$Name ($($_.Exception.Message))")}
    }
}

$lab=New-OneClashBuildStage
try{
    $reports=@(1..4|ForEach-Object {New-SoakRow $_})
    $finish=New-SoakRow 4 -Last
    $complete=$reports+@($finish)
    Test-SoakFile ordinary $complete -Good
    Test-SoakFile no-disconnect $reports
    Test-SoakFile missing ($complete[1..4])
    Test-SoakFile duplicate ($complete[0..1]+$complete[1..4])
    Test-SoakFile duplicate-end ($complete+@($finish))
    Test-SoakFile no-body ($reports+@(($finish -replace '"body":\d+','"body":0')))
    Test-SoakFile missing-kill ($reports+@(($finish -replace '"crashes":1','"crashes":0')))
    Test-SoakFile direct (@('direct 000011')+$complete)
    Test-SoakFile erased-error (@(($complete[0] -replace '"errors":0','"errors":1'))+$complete[1..4])
    Test-SoakFile missing-ledger ($reports+@(($finish -replace ',"ledger":\{[^}]+\}','')))
    Test-SoakFile wrong-upload ($reports+@(($finish -creplace '"Up":\d+','"Up":1')))
    Test-SoakFile wrong-download ($reports+@(($finish -creplace '"Down":\d+','"Down":1')))
    Test-SoakFile mixed-run ($reports+@(($finish -replace '20:00:00','21:00:00')))
    Test-SoakFile mixed-version ($reports+@(($finish -replace '"version":"1.5.0"','"version":"1.3.6"')))
    Test-SoakFile missing-launch ($reports+@(($finish -replace ',"launch":\{[^}]+\}','')))
    Test-SoakFile reversed-time ($reports+@(($finish -replace '"p95":1','"p95":0')))
    Test-SoakFile missing-peak ($complete -replace ',"corePeak":\d+','')
    Test-SoakFile missing-handles ($complete -replace ',"currentHandles":\d+','')
    Test-SoakFile backward-tick ($complete -replace '"seconds":90,','"seconds":29,')
    Test-SoakFile unmatched-miss (@('miss 2026-12-29 tick=000025 step=25')+$complete)
    $hour=@(1..120|ForEach-Object {New-SoakRow $_})
    Test-SoakFile unfinished-hour $hour 3600
    Test-SoakFile hour ($hour+@($hour[-1])) 3600 -Good
    Test-SoakFile extra-hour ($hour+@($hour[-1],$hour[-1])) 3600

    $qa='OneClashQA: SOAK_'
    $path='BBBBBBBB...BBBBAABBBBBBBBBBBBB/'+('B.....'*5)+'/'+('.'*30)
    $android=@(1..5|ForEach-Object {
        $qa+'PATH '+(($_-1)*30)+' '+$path
        $qa+'TICK '+(New-SoakRow $_ -Handset)
    })
    $android+=@(($qa+'LAST '+(New-SoakRow 5 -Handset)),($qa+'DONE '+(New-SoakRow 5 -Handset)),'Direct endpoint reached by ')
    Test-SoakFile mobile $android 150 -Good
    Test-SoakFile missing-receipts $android[1..12] 150
    Test-SoakFile lost-direct-report $android[0..11] 150
    Test-SoakFile bad-proxy ($android -replace 'BBBBBBBB','ABBBBBBB') 150
    Test-SoakFile lost-payload ($android -replace '"receivedPayload":25','"receivedPayload":24') 150
    Test-SoakFile duplicate-done ($android+@($android[11])) 150
    Test-SoakFile missing-mobile-ledger ($android -replace ',"ledger":\d+','') 150
    Test-SoakFile unexplained-tail ($android -replace '"crashTail":1000','"crashTail":0') 150
    Test-SoakFile missing-tail ($android -replace ',"crashTail":\d+','') 150
    Test-SoakFile missing-mobile-timing ($android -replace ',"returnOfB":"[^"]+"','') 150
    Test-SoakFile wrong-kill-count ($android -replace '"recovery":"1/1/1"','"recovery":"2/1/1"') 150
    Test-SoakFile missing-fds ($android -replace ',"coreFds":\d+','') 150
    Test-SoakFile missing-mobile-rss ($android -replace ',"rssKiB":\d+','') 150
    Test-SoakFile backward-phone ($android -replace '"ms":90000,','"ms":59000,') 150
    Test-SoakFile erased-miss (@(($qa+'MISS 25 BLOCKED'))+$android) 150
    Test-SoakFile extra-verify ($android -replace '/\.{30}$','/B.............................') 150
    # logcat can return the 120th TICK and the HOUR in a single batch.
    # Test-Android emits events first, including HOUR, then the latest TICK.
    $firstHour=@(1..120|ForEach-Object {
        $qa+'PATH '+(($_-1)*30)+' '+$path
        $qa+'TICK '+(New-SoakRow $_ -Handset)
    })
    $boundary=$qa+'HOUR '+(New-SoakRow 120 -Handset)
    $tail=@(($qa+'PATH 3600 '+$path),($qa+'TICK '+(New-SoakRow 121 -Handset)),
        ($qa+'LAST '+(New-SoakRow 121 -Handset)),($qa+'DONE '+(New-SoakRow 121 -Handset)),'Direct endpoint reached by ')
    Test-SoakFile mobile-full ($firstHour+@($boundary)+$tail) 3630 -Good
    Test-SoakFile mobile-batch ($firstHour[0..238]+@($boundary,$firstHour[239])+$tail) 3630 -Good
    Test-SoakFile mobile-early ($firstHour+@(($boundary -replace '"ms":3600000','"ms":3599999'))+$tail) 3630
    Test-SoakFile mobile-double-hour ($firstHour+@($boundary,$boundary)+$tail) 3630
    Test-SoakFile mobile-tampered-hour ($firstHour+@(($boundary -replace '"down":\d+','"down":1'))+$tail) 3630
    Test-SoakFile mobile-no-hour ($firstHour+$tail) 3630
    if($failed.Count){throw "Incorrect report verdicts — $($failed -join ', ')"}
    "PASS $checks synthetic soak reader checks"
}finally{
    Remove-OneClashBuildStage -Path $lab
}
