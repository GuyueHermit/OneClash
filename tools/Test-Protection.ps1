#requires -Version 7.2
# Run Test-Android.ps1 -PrepareProtection first. Supports manual controls in a disposable AVD.
# The script never edits system policy.
[CmdletBinding(DefaultParameterSetName='Action')]
param(
    [Parameter(Mandatory)][ValidatePattern('^emulator-\d+$')][string]$Serial,
    [ValidateRange(1024,65535)][int]$AdbPort=5037,
    [string]$Adb='adb.exe',
    [Parameter(Mandatory,ParameterSetName='Action')]
    [ValidateSet('prepare','start','stop','check','release','launch','storage','restore','component','direct','proxy','exhaust','retry','roam','prompt','crash')][string]$Action,
    [Parameter(ParameterSetName='Action')][string]$Receipt,
    [Parameter(Mandatory,ParameterSetName='Probe')]
    [ValidateSet('DIRECT','B','BLOCKED','Guarded')][string]$Expect,
    [Parameter(ParameterSetName='Probe')][ValidateRange(1,30)][int]$Samples=1,
    [Parameter(Mandatory,ParameterSetName='Ports')]
    [ValidateSet('Fresh','Reuse')][string]$SourcePorts
)
$ErrorActionPreference='Stop'
function Invoke-ProtectionDevice {
    & $Adb -P $AdbPort -s $Serial @args
    if($LASTEXITCODE){throw "Emulator command failed."}
}
foreach($pair in @(@('ro.kernel.qemu','1'),@('ro.hardware','ranchu'),@('ro.product.cpu.abi','x86_64'),@('ro.build.version.sdk','36'))){
    if((Invoke-ProtectionDevice shell getprop $pair[0]).Trim() -cne $pair[1]){throw 'Use a disposable API 36 AOSP x86_64 emulator.'}
}
if($Action){
    $id=[guid]::NewGuid().ToString('N').Substring(0,12)
    $options=@('shell','am','start','-n','app.oneclash.sandbox/app.oneclash.MobileChecks','--es','control',$Action,'--es','run',$id)
    if($Action -cin 'component','launch'){
        if(!$Receipt -or (Get-Item -LiteralPath $Receipt).Length -gt 12KB){throw 'Need the signed lab receipt.'}
        $options+=@('--es','receipt',[Convert]::ToBase64String([IO.File]::ReadAllBytes($Receipt)))
    }
    Invoke-ProtectionDevice @options|Out-Null
    $end=[datetime]::UtcNow.AddSeconds(55)
    do{
        Start-Sleep -Milliseconds 270
        $log=Invoke-ProtectionDevice logcat -d -s OneClashQA:I AndroidRuntime:E
        $start=$log | Select-String -SimpleMatch "PROTECTION run $id" | Select-Object -Last 1
        if(!$start){continue}
        $part=$log | Select-Object -Skip ($start.LineNumber-1)
        if($part -cmatch 'OneClashQA\s*:\s*FAILED\b|AndroidRuntime\s*:\s*FATAL EXCEPTION\b'){$part;throw 'Protection check failed.'}
        $terminal=if($Action -ceq 'crash'){'PROTECTION crash STOPPING'}else{"PROTECTION $Action READY\b"}
        if($part -cmatch $terminal){
            $part
            return
        }
    }while([datetime]::UtcNow -lt $end)
    throw 'No terminal test result. Check VPN consent and both Android switches.'
}
Add-Type -Path "$PSScriptRoot\..\tests\mobile\Loopback.cs"
$listener=[OneClash.Tests.AndroidLoopback]::new()
try{
    if($SourcePorts){
        $id=[guid]::NewGuid().ToString('N').Substring(0,12)
        $reuse=($SourcePorts -eq 'Reuse')
        $arg=$reuse.ToString().ToLowerInvariant()
        $end=[datetime]::UtcNow.AddSeconds(120)
        Invoke-ProtectionDevice shell am start --activity-reorder-to-front -n app.oneclash.fixture/.Fixture --ei hostPort $listener.Port --es sourcePorts $id --ez reuse $arg | Out-Null
        do{
            Start-Sleep -Milliseconds 550
            $events=@(Invoke-ProtectionDevice logcat -d -s OneClashFixture:I | Where-Object {$_ -cmatch "PORT $id "})
            $done=@($events -cmatch "PORT $id (DONE|ERROR)")
        }while(!$done.Count -and [datetime]::UtcNow -lt $end)
        $events
        "Direct endpoint reached by $($listener.Ids -join ',')"
        $expected=if($reuse){'viaB=6 repeated=2'}else{'viaB=900 repeated=\d+'}
        if($done.Count -ne 1 -or $done[0] -cnotmatch "PORT $id DONE $expected timeout=0 bind=0 other=0$" -or
            $listener.Ids.Count -or ($reuse -and @($events -cmatch 'rebind=true local=[1-9]\d* ms=\d+ B$').Count -ne 2)){
            throw 'TCP port reuse check failed. Inspect individual connects and proxy receipts.'
        }
        return
    }
    $expectedIds=@()
    foreach($n in 1..$Samples){
        $id=[guid]::NewGuid().ToString('N').Substring(0,12)
        $end=[datetime]::UtcNow.AddSeconds(10)
        Invoke-ProtectionDevice shell am start --activity-reorder-to-front -n app.oneclash.fixture/.Fixture --ei hostPort $listener.Port --es unbound $id | Out-Null
        do{
            Start-Sleep -Milliseconds 160
            $line=Invoke-ProtectionDevice logcat -d -s OneClashFixture:I | Select-String -SimpleMatch "DEFAULT $id " | Select-Object -Last 1
        }while(!$line -and [datetime]::UtcNow -lt $end)
        if(!$line){throw 'No fixture response. Missing samples are never counted as blocked.'}
        $line.Line
        if($Expect -ceq 'DIRECT'){$expectedIds+="/vpn/unbound-$id"}
        $pattern=if($Expect -ceq 'Guarded'){'(?:B|BLOCKED)'}else{$Expect}
        if($line.Line -cnotmatch "DEFAULT $id $pattern(?:-|$)"){throw 'Wrong route.'}
    }
    "Direct endpoint reached by $($listener.Ids -join ',')"
    if(($listener.Ids -join ',') -cne ($expectedIds -join ',')){throw 'Direct endpoint mismatch.'}
}finally{$listener.Dispose()}
