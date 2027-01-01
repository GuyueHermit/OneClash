# Raw evidence is limited to receiver sequence numbers, stack readback,
# return addresses in the isolated network and fixed counters. No logcat dump.
function Measure-OneClashTransport {
    param([string[]]$Lines,[object]$Endpoint,[string]$Stack,[string]$Tag,[string]$Runtime,[int]$Direct)
    $ticket=$Endpoint.Ticket
    $received=@($Endpoint.Packets.ToArray())
    $rows=@($Lines|ForEach-Object {
        if($_ -cmatch 'OneClashQA\s*:\s*((?:STACK VERIFIED |(?:REGRESSION MISS|PASS) (?:UDP |TCP ))[a-zA-Z0-9. =_-]{1,300})\z'){
            $Matches[1]
        }
    })
    $valid=(Test-MihomoTransportRows $received $rows $Stack $Tag $Runtime) -and $Direct -eq 0 -and
        @($Lines -cmatch ("UDP DONE "+$ticket+'\z')).Count -eq 1 -and
        !($Lines -cmatch 'REGRESSION MISS |OneClashQA\s*:\s*FAILED\b|AndroidRuntime\s*:\s*FATAL EXCEPTION\b')
    if($Stack -and @($Lines -cmatch ("STACK DONE "+$Stack+" "+$ticket+'\z')).Count -ne 1){$valid=$false}
    return [ordered]@{ticket=$ticket;tag=$Tag;runtime=$Runtime;stack=$Stack;direct=$Direct;
        observations=$rows;packets=$received;code=$(if($valid){0}else{1})}
}

function Test-MihomoTransportRows([string[]]$received,[string[]]$rows,[string]$Stack,[string]$Tag,[string]$Runtime){
    $expected=@()
    foreach($case in @('a','b','c','d','e','f')){
        for($n=0;$n -le 9;$n++){
            $alt=$n -in 1,8,9
            if($case -ceq 'c' -and $alt){continue}
            $port=if($case -cin @('c','e') -or ($case -cin @('d','f') -and $alt)){3478}else{443}
            $expected+=("$case$n@$port")
        }
    }
    $valid=$received.Count -eq $expected.Count
    foreach($packet in $expected){
        if(@($received -cmatch ('^'+$packet+'/[1-9][0-9]{0,4}\z')).Count -ne 1){$valid=$false}
    }
    # Derive the result from both records, even if the producer said PASS.
    if($Runtime -cnotin 'builtin','component' -or $Tag -cnotmatch '^v[0-9]+[.][0-9]+[.][0-9]+$'){return $false}
    foreach($packet in $received){
        if($packet -cnotmatch '/([1-9][0-9]{0,4})\z' -or [int]$Matches[1] -gt 65535){return $false}
    }
    foreach($group in @('a','b','c','d','e','f')){
        $records=@($rows -cmatch ('^PASS UDP '+$group+' source='))
        if($records.Count -ne 1 -or $records[0] -cnotmatch ('^PASS UDP '+$group+
           ' source=([1-9][0-9]{3,4}) ip1=([0-9.]+) ip2=([0-9.]+) returned=([0-9]{10}) wrong= early=([0-9]{1,7}) invalid=0 secondary=([0-9]*) holds=([1-9][0-9]*) ms=[0-9]{1,7}\z')){
            return $false
        }
        $port=[int]$Matches[1]
        $first=$Matches[2];$second=$Matches[3];$returned=$Matches[4];$early=$Matches[5];$secondary=$Matches[6]
        if($port -lt 1024 -or $port -gt 65535 -or !$returned.StartsWith($early,[StringComparison]::Ordinal) -or
           ($returned -creplace '[189]','') -cne '0234567' -or ($returned -creplace '[0234567]','') -cne '189' -or
           ($group -ceq 'a' -and $early -cne '023456') -or
           $secondary -cne $(if($group -cin 'a','b'){''}else{'189'})){return $false}
        if($group -ceq 'd'){
            if($first -cne '10.0.2.2' -or $second -cne $first){return $false}
        }else{
            if($first -ceq $second){return $false}
            foreach($ip in $first,$second){
                if($ip -cnotmatch '^198[.]1[89][.][0-9]{1,3}[.][0-9]{1,3}$' -or !([ipaddress]::TryParse($ip,[ref]$null)) -or
                   ([ipaddress]$ip).ToString() -cne $ip){return $false}
            }
        }
        $actual=(@($received -cmatch ('^'+$group))|ForEach-Object {$_.Substring(1,1)}) -join ''
        if(($actual -creplace '[189]','') -cne '0234567' -or
           ($actual -creplace '[0234567]','') -cne $(if($group -ceq 'c'){''}else{'189'})){return $false}
    }
    $series='A33B33C44D44E33F44G33H44I44J33K44L33'
    if(@($rows -ceq "PASS UDP policy ports=24910-24913 sent=334434344343 received=$series replied=$series").Count -ne 1){$valid=$false}
    if($Stack){
        if($Stack -cnotin 'gvisor','mixed','system' -or $rows.Count -ne 11){$valid=$false}
        foreach($part in @('tcp','udp')){
            if(@($rows -ceq "STACK VERIFIED $part $Stack $Tag $Runtime").Count -ne 1){$valid=$false}
        }
        foreach($kind in @('reuse','active')){
            if(@($rows -ceq "PASS TCP $kind DONE viaB=6 repeated=2 timeout=0 bind=0 other=0").Count -ne 1){$valid=$false}
        }
    }elseif($rows.Count -ne 8 -or @($rows -ceq "STACK VERIFIED udp gvisor $Tag $Runtime").Count -ne 1){return $false}
    return $valid
}

# One independent pair per delay and direction. A late retry from a shorter
# interval must not be counted in place of its requested time range.
function Test-MihomoIntervals([string[]]$Rows){
    if($Rows.Count -ne 24){return $false}
    $n=0
    foreach($seconds in 0,1,5,15,30,43,53,58,60,62,65,75){
        foreach($side in 'passive','active'){
            $port=25000+$n++
            $prefix="PASS GAP $side wait=$seconds port=$port first=B reuse=B control=B "
            $sample=@($Rows -cmatch ('^'+$prefix))
            if($sample.Count -ne 1 -or $sample[0] -cnotmatch ('^'+$prefix+'gapMs=([0-9]{1,6}) ms=([0-9]{1,5})\z')){
                return $false
            }
            $late=[int]$Matches[1]-$seconds*1000
            if($late -lt -10 -or $late -gt 1000 -or [int]$Matches[2] -gt 6000){return $false}
        }
    }
    return $true
}
