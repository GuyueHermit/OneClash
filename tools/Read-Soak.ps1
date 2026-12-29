#requires -Version 7.2
# Read local output only. Never treat a partial run or a missing direct log
# as a zero. The first hour of a longer desktop run has its own time mark.
[CmdletBinding()]
param(
    [Parameter(Mandatory,Position=0)][string[]]$Path,
    [ValidateRange(60,86400)][int]$Seconds=3600,
    [switch]$RequireClean
)
$ErrorActionPreference='Stop'
if($Seconds%30){throw 'Use a whole number of 30-second cycles.'}
function Get-SoakMedian($values){
    $items=@($values|Where-Object { $null -ne $_ -and $_ -ge 0 }|Sort-Object)
    if($items.Count){$items[[math]::Floor(($items.Count-1)/2)]}
}
function Get-SoakTiming($sample){
    if($sample -is [string]){return $sample}
    "$($sample.n)/$($sample.p50)/$($sample.p95)"
}
function Test-SoakTiming($Sample,[int]$Count,[bool]$Handset){
    if($Handset){
        if($Sample -cnotmatch '^(\d+)/(\d+)/(\d+)$'){return $false}
        return [long]$Matches[1] -eq $Count -and [long]$Matches[2] -le [long]$Matches[3]
    }
    return $Sample.n -eq $Count -and $Sample.p50 -ge 0 -and
        $Sample.p95 -ge $Sample.p50 -and $Sample.max -ge $Sample.p95
}
# Validate the actual cumulative schedule, including intermediate samples.
# The diagnostic reader can still summarize a failed control. Only a full,
# consistent run can satisfy -RequireClean.
function Test-SoakCounts($Tick,[bool]$Handset){
    $n=$Tick.cycles
    if($n -lt 1 -or $Tick.sent -ne 30*$n -or $Tick.errors -ne 0 -or $Tick.leaked -ne 0 -or
       $Tick.orphan -ne 0 -or $Tick.refreshFailures -ne $n -or $Tick.viaA -ne 2*$n -or
       $Tick.viaB -ne 25*$n -or $Tick.blocked -ne 3*$n){return $false}
    if(!(Test-SoakTiming $Tick.launch (1+$n-$Tick.crashes) $Handset) -or
       !(Test-SoakTiming $Tick.recovery $Tick.crashes $Handset) -or
       !(Test-SoakTiming $Tick.returnOfB $n $Handset)){return $false}
    if($Handset){
        if($Tick.peakKiB -le 0 -or $Tick.coreKiB -le 0 -or $Tick.fds -le 0 -or
           $Tick.coreFds -le 0 -or $Tick.rssKiB -le 0 -or $Tick.currentFd -le 0){return $false}
        return $Tick.crashes -eq [math]::Floor($n/5) -and $Tick.body -eq 5MB*$n -and
            ($Tick.fg+$Tick.bg) -eq $Tick.sent -and $Tick.normalAfter -eq 0 -and
            $Tick.receivedA -eq $Tick.viaA -and $Tick.receivedB -eq $Tick.viaB -and
            $Tick.receivedPayload -eq 5*$n -and $Tick.absent -eq 0 -and $Tick.wrongEndpoint -eq 0
    }
    # Five 64 KiB and 22 small 4 KiB bodies per round. The three
    # deliberately blocked requests must contribute no payload.
    if($Tick.peak -le 0 -or $Tick.corePeak -le 0 -or $Tick.handles -le 0 -or
       $Tick.coreHandles -le 0 -or $Tick.currentRss -le 0 -or $Tick.currentHandles -le 0 -or
       !(Test-SoakTiming $Tick.response $Tick.sent $false)){return $false}
    return $Tick.crashes -eq [math]::Floor($n/4) -and $Tick.samples -eq 6*$n -and
        $Tick.body -eq (5*64KB+22*4KB)*$n
}
foreach($file in $Path){
    $ticks=[Collections.Generic.List[object]]::new()
    $ids=[Collections.Generic.List[int]]::new()
    $desktop=$false
    $mobile=$false
    $end=$last=$null
    $directLog=$false
    $receiptBlocks=0
    $receiptMismatch=0
    $followUps=0
    $failures=$exceptions=0
    $source=$null
    $elapsed=0
    $hour=$null
    foreach($line in (Get-Content -LiteralPath $file -Encoding utf8)){
        if($line -cmatch '^(?:miss .*?\btick=|error tick=)(\d+)\b' -or
           $line -cmatch 'OneClashQA\s*:\s*SOAK_(?:MISS|ERROR) (\d+)\b'){
            if([int]$Matches[1] -lt $Seconds){
                $failures++
                if($line -cmatch '^error tick=|OneClashQA\s*:\s*SOAK_ERROR '){$exceptions++}
            }
        }elseif($line -cmatch '^direct (\d+)$'){
            if([int]$Matches[1] -lt $Seconds){$ids.Add([int]$Matches[1])}
        }elseif($line -cmatch '^\{"final":'){
            $desktop=$true
            $tick=$line|ConvertFrom-Json
            if($tick.sent -gt $Seconds){continue}
            if($end){throw "Extra desktop record after completion in $file"}
            if(!$tick.version -or !$tick.started){throw "Missing desktop source in $file"}
            if(!$source){$source=$tick}
            if($tick.version -cne $source.version -or $tick.started -ne $source.started -or $tick.seconds -lt $elapsed){
                throw "Different desktop run or nonmonotonic time in $file"
            }
            $elapsed=$tick.seconds
            if($tick.final){
                if($tick.sent -eq $Seconds -and $tick.seconds -ge $Seconds){$last=$end=$tick}
                else {throw "Unexpected desktop completion in $file"}
            }elseif($ticks.Count -and $ticks[-1].sent -eq $tick.sent){
                # Only the first hour has a second, timed checkpoint in a
                # longer desktop run. An ordinary tick cannot end the run.
                if($tick.sent -ne 3600 -or $hour -or $tick.seconds -lt 3600){
                    throw "Duplicate or premature desktop report in $file"
                }
                $hour=$tick
                if($Seconds -eq 3600){$last=$end=$hour}
            }else{$ticks.Add($tick)}
        }elseif($line -cmatch 'OneClashQA\s*:\s*SOAK_PATH (\d+) ([AB.X]{30})/([AB.X]{30})/([AB.X]{30})$'){
            if([int]$Matches[1] -ne $receiptBlocks*30){throw "Missing or duplicate proxy receipts in $file"}
            $receiptBlocks++
            for($step=0;$step -lt 30;$step++){
                $expected=if($step -in 8,9,10){'.'}elseif($step -in 15,16){'A'}else{'B'}
                $payload=if($step%6){'.'}else{'B'}
                if($Matches[2][$step] -cne [char]$expected){$receiptMismatch++}
                if($Matches[3][$step] -cne [char]$payload){$receiptMismatch++}
                if($Matches[4][$step] -ne '.'){
                    $followUps++
                    if($Matches[4][$step] -cne [char]$expected){$receiptMismatch++}
                }
            }
        }elseif($line -cmatch 'OneClashQA\s*:\s*SOAK_(TICK|HOUR|LAST|DONE) (\{.*\})$'){
            $mobile=$true
            $kind=$Matches[1]
            $tick=$Matches[2]|ConvertFrom-Json
            if($kind -eq 'HOUR'){
                # A single logcat read can contain both this event and the
                # 120th tick. Validate its position by elapsed time below.
                if($hour -or $last -or $Seconds -le 3600 -or $tick.sent -ne 3600 -or $tick.ms -lt 3600000){
                    throw "Duplicate or premature mobile checkpoint in $file"
                }
                $hour=$tick
                continue
            }
            if($tick.ms -lt $elapsed){throw "Nonmonotonic mobile time in $file"}
            $elapsed=$tick.ms
            if($end -or ($last -and $kind -ne 'DONE') -or (!$last -and $kind -eq 'DONE')){
                throw "Unexpected mobile completion sequence in $file"
            }
            if($kind -eq 'TICK'){$ticks.Add($tick)}
            if($kind -eq 'LAST'){$last=$tick}
            if($kind -eq 'DONE'){$end=$tick}
        }elseif($line -cmatch '^Direct endpoint reached by\s*(.*)$'){
            if($directLog){throw "Duplicate direct log in $file"}
            $directLog=$true
            if($Matches[1]){
                foreach($id in ($Matches[1] -split ',')){
                    if($id -cnotmatch '^/vpn/soak-(\d+)(?:-verify|/payload)?$'){throw "Unexpected route $id"}
                    $ids.Add([int]$Matches[1])
                }
            }
        }
    }
    if($desktop -eq $mobile -or !$last -or !$end -or $last.sent -ne $Seconds -or $end.sent -ne $Seconds -or
       ($mobile -and (!$directLog -or $last.ms -lt 1000*$Seconds -or $end.ms -lt $last.ms)) -or $end.cycles -ne $Seconds/30){
        throw "Missing or incomplete run for $Seconds seconds in $file"
    }
    if($mobile -and ($receiptBlocks -or $null -ne $end.receivedA) -and
       ($receiptBlocks -ne $Seconds/30 -or $receiptMismatch -ne ($end.absent+$end.wrongEndpoint))){
        throw "Proxy receipt totals disagree in $file"
    }
    if($ticks.Count -ne $Seconds/30){throw "Missing or duplicate periodic reports in $file"}
    $checkpoint=$null
    if($Seconds -gt 3600){
        if(!$hour){throw "Missing first hour checkpoint in $file"}
        $mark=if($mobile){'ms'}else{'seconds'}
        if($hour.$mark -lt $ticks[119].$mark -or $hour.$mark -gt $ticks[120].$mark){
            throw "Checkpoint time outside the hour boundary in $file"
        }
        # No numbered operation occurs between the two snapshots.
        foreach($field in 'sent','cycles','viaA','viaB','blocked','leaked','orphan','errors','crashes',
                          'refreshFailures','body','down','up','fg','bg','absent','wrongEndpoint','crashTail','normalAfter'){
            if($hour.$field -ne $ticks[119].$field){throw "Inconsistent first hour $field in $file"}
        }
        $initial=@($ids|Where-Object {$_ -lt 3600})
        $checkpoint=[pscustomobject]@{
            Seconds=if($mobile){$hour.ms/1000}else{$hour.seconds}
            Requests=$hour.sent; Cycles=$hour.cycles; ChildKills=$hour.crashes
            A=$hour.viaA; B=$hour.viaB; Blocked=$hour.blocked; Errors=$hour.errors; Orphans=$hour.orphan
            Direct=$hour.leaked; DirectIDs=$initial.Count; DistinctIDs=@($initial|Sort-Object -Unique).Count
            Foreground=$hour.fg; Background=$hour.bg; MissingAtProxy=$hour.absent; WrongEndpoint=$hour.wrongEndpoint
            Launch=Get-SoakTiming $hour.launch; Recovery=Get-SoakTiming $hour.recovery; ReturnOfB=Get-SoakTiming $hour.returnOfB
            Down=$hour.down; Up=$hour.up; Body=$hour.body; NormalGap=$hour.normalAfter; CrashTail=$hour.crashTail
        }
    }
    $consistent=(Test-SoakCounts $last $mobile) -and (Test-SoakCounts $end $mobile) -and
        (!$hour -or (Test-SoakCounts $hour $mobile))
    for($i=0;$i -lt $ticks.Count;$i++){
        if($ticks[$i].sent -ne ($i+1)*30){throw "Unexpected sample order in $file"}
        if(!(Test-SoakCounts $ticks[$i] $mobile)){$consistent=$false}
    }
    $outside=@($ids|Where-Object { $_%30 -notin 8,9,10 })
    $n=[math]::Min(120,[math]::Floor($ticks.Count/2))
    $first=$ticks.GetRange(0,$n)
    $final=$ticks.GetRange($ticks.Count-$n,$n)
    $window=if($mobile){'rssKiB'}else{'currentRss'}
    $handles=if($mobile){'currentFd'}else{'currentHandles'}
    $unit=if($mobile){1}else{1024}
    $earlier=Get-SoakMedian $first.$window
    $later=Get-SoakMedian $final.$window
    $timing=if($mobile){$last.ms/1000}else{$last.seconds}
    $total=if($mobile){$end.ledger}else{$end.ledger.Down}
    # Read the settled ledger after disconnect. The old control has no
    # ledger. A hard-killed mobile core can lose the measured, unsampled
    # tail, but neither a retry nor an unexplained gap is a clean result.
    $accounted=if($null -eq $total){$null}
        elseif($mobile){
            $null -ne $end.crashTail -and $end.crashTail -ge 0 -and $total -ge 0 -and
                $end.crashTail -eq $last.crashTail -and $end.down -eq $last.down -and
                ($end.down-$total) -eq $end.crashTail
        }else{
            $null -ne $end.ledger.Up -and $end.ledger.Up -eq $end.up -and $end.up -ge 0 -and $total -eq $end.down
        }
    $clean=$consistent -and $accounted -and !$failures -and !$followUps -and
        $ids.Count -eq 0 -and $end.down -ge $end.body -and
        (!$mobile -or ($end.bg -gt 0 -and $end.fg -gt 0 -and $end.retryOK -eq 0 -and
            $receiptBlocks -eq $end.cycles -and !$receiptMismatch))
    [pscustomobject]@{
        File=[IO.Path]::GetFileName($file)
        Platform=if($desktop){'Windows'}else{'Android'}
        Seconds=$timing; Requests=$end.sent; Reports=$ticks.Count; Cycles=$end.cycles; ChildKills=$end.crashes
        ReceiptBlocks=$receiptBlocks; MissingAtProxy=$end.absent; WrongEndpoint=$end.wrongEndpoint
        ReceivedA=$end.receivedA; ReceivedB=$end.receivedB; ReceivedPayload=$end.receivedPayload
        A=$end.viaA; B=$end.viaB; Blocked=$end.blocked; Direct=$end.leaked; DirectIDs=$ids.Count
        OutsideWindow=$outside.Count; DistinctIDs=@($ids|Sort-Object -Unique).Count
        Errors=$end.errors; RetryOK=$end.retryOK; Orphans=$end.orphan; Late=$end.late; Feed503=$end.refreshFailures
        MissRecords=$failures-$exceptions; ExceptionRecords=$exceptions
        Foreground=$end.fg; Background=$end.bg
        Unclassified=if($mobile){$end.sent-$end.fg-$end.bg}
        Launch=Get-SoakTiming $end.launch; Recovery=Get-SoakTiming $end.recovery; ReturnOfB=Get-SoakTiming $end.returnOfB
        PeakKiB=if($mobile){$end.peakKiB}else{[math]::Ceiling($end.peak/1024)}
        CorePeakKiB=if($mobile){$end.coreKiB}else{[math]::Ceiling($end.corePeak/1024)}
        Handles=if($mobile){$end.fds}else{$end.handles}
        CoreHandles=if($mobile){$end.coreFds}else{$end.coreHandles}
        WindowMinutes=$n/2
        FirstKiB=if($null -ne $earlier){[math]::Round($earlier/$unit)}
        LastKiB=if($null -ne $later){[math]::Round($later/$unit)}
        FirstHandles=Get-SoakMedian $first.$handles; LastHandles=Get-SoakMedian $final.$handles
        Body=$end.body; HTTPBytes=$end.httpResponses; Down=$end.down; Up=$end.up
        LedgerDown=$total; LedgerUp=if($desktop){$end.ledger.Up}
        DeltaDown=if($null -ne $total){$end.down-$total}
        DeltaUp=if($desktop -and $end.ledger){$end.up-$end.ledger.Up}
        Displayed=$last.displayed; NormalGap=$last.normalAfter; CrashTail=$last.crashTail
        FailureRecords=$failures; VerificationReceipts=$followUps; LedgerMatches=$accounted
        FirstHour=$checkpoint; Clean=$clean
    }
    if($RequireClean -and !$clean){throw "Unexpected result in $file"}
}
