#requires -Version 7.2
# Use a disposable AOSP emulator. This test uses the emulator's VPN.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^emulator-\d+$')][string]$Serial,
    [ValidateRange(1024,65535)][int]$AdbPort=5037,
    [string]$Adb='adb.exe',
    [switch]$Regression,
    [switch]$ProviderChecks,
    [switch]$SelectionChecks,
    [switch]$Datagrams,
    [switch]$PortIntervals,
    [ValidateSet("gvisor")][string]$TransportStack,
    [switch]$Overlap,
    [switch]$PrepareProtection,
    [switch]$PrepareComponent,
    [switch]$UseBuiltSandbox,
    [ValidateRange(0,86400)][int]$SoakSeconds=0,
    [switch]$BootstrapSdk
)
$ErrorActionPreference='Stop'
if($PortIntervals -and !$TransportStack){$TransportStack='gvisor'}
if($TransportStack){$TransportStack=$TransportStack.ToLowerInvariant();$Datagrams=$true}
if($SelectionChecks -and ($Regression -or $ProviderChecks -or $Datagrams -or $Overlap -or $PrepareComponent -or $PrepareProtection -or $SoakSeconds)){throw 'Use SelectionChecks separately.'}
if($ProviderChecks -and ($Regression -or $Datagrams -or $Overlap -or $PrepareComponent -or $PrepareProtection -or $SoakSeconds)){throw 'Use ProviderChecks separately.'}
if($Datagrams -and ($Regression -or $Overlap -or $PrepareComponent -or $PrepareProtection -or $SoakSeconds)){throw 'Datagrams must run separately.'}
if($SoakSeconds -ne 0 -and ($SoakSeconds -lt 60 -or $Regression)){throw 'Soak requires at least 60 seconds and a separate invocation.'}
if($Overlap -and ($SoakSeconds -or $Regression -or $PrepareProtection)){throw 'Use Overlap separately.'}
$project=Split-Path -Parent $PSScriptRoot
$ca=Join-Path $project '.cache\android'
$version=([xml](Get-Content -LiteralPath "$project\src\OneClash.csproj" -Raw)).Project.PropertyGroup.Version
function Invoke-TestDevice{
    & $Adb -P $AdbPort -s $Serial @args
    if($LASTEXITCODE){throw 'Test emulator command failed.'}
}
if((Invoke-TestDevice shell getprop ro.kernel.qemu).Trim() -ne '1' -or
   (Invoke-TestDevice shell getprop ro.hardware).Trim() -ne 'ranchu' -or
   (Invoke-TestDevice shell getprop ro.product.cpu.abi).Trim() -ne 'x86_64'){
    throw 'Use a disposable x86_64 AOSP emulator.'
}
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
. (Join-Path $PSScriptRoot 'AndroidTransport.ps1')
$fixture=$null
$udp=$null
$listener=$null
$oldPath=$env:Path
Push-Location $project
try{
    if(!$UseBuiltSandbox){& "$PSScriptRoot\Build-Android.ps1" -BootstrapSdk:$BootstrapSdk -Abi x86_64 -EmulatorCheck}
    $java=Join-Path (Get-ChildItem "$ca\jdk" -Directory|Select-Object -First 1).FullName 'bin'
    $env:Path="$java;$oldPath"
    $bt="$ca\sdk\build-tools\android-16"
    $android="$ca\sdk\platforms\android-36\android.jar"
    $fixture=New-OneClashBuildStage
    $keys=Get-OneClashDevelopmentKeys
    & "$bt\aapt2.exe" link -I $android --manifest tests\mobile\AndroidManifest.xml -o "$fixture\unsigned.apk"
    if($LASTEXITCODE){throw 'Fixture build failed'}
    javac.exe -encoding UTF-8 -source 8 -target 8 -Xlint:-options -bootclasspath "$android;$bt\core-lambda-stubs.jar" -d $fixture .\tests\mobile\Fixture.java
    if($LASTEXITCODE){throw 'Fixture build failed'}
    java.exe -cp "$bt\lib\d8.jar" com.android.tools.r8.D8 --min-api 28 --lib $android --output $fixture "$fixture\app\oneclash\fixture\Fixture.class" (Join-Path $fixture 'app\oneclash\fixture\Fixture$Work.class') (Join-Path $fixture 'app\oneclash\fixture\Fixture$NamedSender.class')
    if($LASTEXITCODE){throw 'Fixture build failed'}
    $z=[IO.Compression.ZipFile]::Open("$fixture\unsigned.apk",[IO.Compression.ZipArchiveMode]::Update)
    try{[void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z,"$fixture\classes.dex","classes.dex")}
    finally{$z.Dispose()}
    & "$bt\zipalign.exe" -f 4 "$fixture\unsigned.apk" "$fixture\aligned.apk"
    $env:OC_APKSIGN=[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes("$keys\android-password.dpapi"),$null,'CurrentUser'))
    try{
    java.exe -jar "$bt\lib\apksigner.jar" sign --ks "$keys\OneClash.p12" --ks-key-alias oneclash --ks-pass env:OC_APKSIGN --key-pass env:OC_APKSIGN --out "$fixture\fixture.apk" "$fixture\aligned.apk"
    if($LASTEXITCODE){throw 'Fixture build failed'}
    }finally{$env:OC_APKSIGN=$null}
    Invoke-TestDevice install -r "$fixture\fixture.apk"
    $listener=$null
    if($Regression -or $ProviderChecks -or $Overlap -or $SoakSeconds -or $TransportStack){
        Add-Type -Path "$project\tests\mobile\Loopback.cs"
        $listener=[OneClash.Tests.AndroidLoopback]::new()
        Invoke-TestDevice shell am start -n app.oneclash.fixture/.Fixture --ei hostPort $listener.Port
    }else{Invoke-TestDevice shell am start -n app.oneclash.fixture/.Fixture}
    Invoke-TestDevice install -r -t "$project\artifacts\$version\android-tests\OneClash-$version-android-x86_64.apk"
    if($PrepareComponent -or $PrepareProtection){
        $image=[string](Invoke-TestDevice shell pm path app.oneclash.fixture)
        if($image -cnotmatch '^package:(/data/app/[~_+A-Za-z0-9=-]+/app\.oneclash\.fixture-[_+A-Za-z0-9=-]+/base\.apk)$' -or
           ((Invoke-TestDevice shell toybox sha256sum $Matches[1]) -split '\s+')[0] -ne (Get-FileHash -LiteralPath "$fixture\fixture.apk").Hash){
            throw 'The fixture app does not match the locally signed APK.'
        }
        if($PrepareComponent){return}
    }
    if($PrepareProtection){
        if($SoakSeconds -or $Regression){throw 'Use PrepareProtection separately.'}
        Invoke-TestDevice shell am start -n app.oneclash.sandbox/app.oneclash.MobileChecks --es control prepare
    }
    elseif($Datagrams){
        if(!$TransportStack){Add-Type -Path "$project\tests\mobile\Loopback.cs"}
        $udp=[OneClash.Tests.AndroidUdpEcho]::new()
        $stackArgs=if($TransportStack){@('--es','stack',$TransportStack)}else{@()}
        if($PortIntervals){$stackArgs+=@('--ez','intervals','true')}
        Invoke-TestDevice shell am start -n app.oneclash.sandbox/app.oneclash.MobileChecks --es datagrams $udp.Ticket @stackArgs
    }
    elseif($SoakSeconds){Invoke-TestDevice shell am start -n app.oneclash.sandbox/app.oneclash.MobileChecks --ei soak $SoakSeconds}
    elseif($Overlap){Invoke-TestDevice shell am start -n app.oneclash.sandbox/app.oneclash.MobileChecks --ez overlap true}
    elseif($SelectionChecks){
        $selection=[guid]::NewGuid().ToString('N')
        Invoke-TestDevice shell am start -n app.oneclash.sandbox/app.oneclash.MobileChecks --es selection $selection
    }
    elseif($ProviderChecks){Invoke-TestDevice shell am start -n app.oneclash.sandbox/app.oneclash.MobileChecks --ez providers true}
    elseif($Regression){Invoke-TestDevice shell am start -n app.oneclash.sandbox/app.oneclash.MobileChecks --ez regression true}
    else{Invoke-TestDevice shell am start -n app.oneclash.sandbox/app.oneclash.MobileChecks}
    'Approve the VPN request in your disposable emulator. Press Ctrl+C to cancel.'
    $end=[datetime]::UtcNow.AddMinutes($(if($Regression){8}elseif($PortIntervals){5}else{3})).AddSeconds($SoakSeconds)
    $lastPhase=$null
    $lastReport=$null
    $events=[Collections.Generic.HashSet[string]]::new()
    $testPid=$null
    do{
        Start-Sleep -Seconds 2
        # Between fork and exec a child may briefly have the same process name.
        # Bind to one unambiguous process and never accept a replacement's log.
        $liveIds=@(((Invoke-TestDevice shell pidof app.oneclash.sandbox) -join ' ') -split '\s+' |
            Where-Object { $_ -cmatch '^[1-9][0-9]*$' })
        if(!$liveIds.Count){throw 'The test process quit early.'}
        if(!$testPid){
            if($liveIds.Count -ne 1){continue}
            $testPid=$liveIds[0]
        }
        if($testPid -notin $liveIds){throw 'The test process restarted.'}
        $lines=Invoke-TestDevice logcat -d "--pid=$testPid" -s OneClashQA:I AndroidRuntime:E
        # A passing negative test may describe a "failed write" in its name.
        # Only trust explicit terminal records, and give failures precedence.
        if($lines -cmatch 'OneClashQA\s*:\s*FAILED\b|AndroidRuntime\s*:\s*FATAL EXCEPTION\b'){
            $lines
            if($SoakSeconds -or $Regression){"Direct endpoint reached by $($listener.Ids -join ',')"}
            throw 'Android test failure'
        }
        if($SelectionChecks -and $lines -cmatch ("SELECTION DONE "+$selection)){
            $expected=@('U2 protected upgrade and downgrade backups','S01 native Naive 5/5','S02 unknown isolated 2/5','S04 unavailable pin','S04 zero compatible','S04 dependent exit',
                'S04 empty nested selector','S04 local certificate','S04 executable module','S01 fresh parser 5/5','selection preserves stored data')
            $checks=@($lines|Where-Object {$_ -cmatch 'OneClashQA\s*:\s*PASS '}|ForEach-Object {$_ -creplace '^.*OneClashQA\s*:\s*PASS ',''})
            $checks
            if(($expected -join '|') -cne ($checks -join '|')){throw 'Missing or unexpected selection record'}
            'PASS Android selection checks';return
        }
        if($Datagrams -and $lines -cmatch ("UDP DONE "+$udp.Ticket)){
            if($TransportStack -and !($lines -cmatch ("STACK DONE "+$TransportStack+" "+$udp.Ticket))){continue}
            $tag=(Get-Content "$project\vendor\mihomo.json" -Raw|ConvertFrom-Json).Tag
            $direct=if($listener){$listener.Ids.Count}else{0}
            $measure=Measure-OneClashTransport $lines $udp $TransportStack $tag 'builtin' $direct
            if($PortIntervals){
                $gaps=@($lines|ForEach-Object {
                    if($_ -cmatch 'OneClashQA\s*:\s*((?:REGRESSION MISS|PASS) GAP [A-Za-z0-9= -]{1,200})\z'){$Matches[1]}
                })
                $gaps
                if(!(Test-MihomoIntervals $gaps)){$measure.code=1}
            }
            $measure.observations
            'Receiver '+($measure.packets -join ',')
            if($measure.code -ne 0){throw 'Numbered transport check failed.'}
            return
        }
        if($PrepareProtection -and $lines -cmatch 'PROTECTION prepare READY'){
            $lines
            return
        }
        if($SoakSeconds){
            # Retain first failures even after the device's ring buffer rotates.
            foreach($event in ($lines -cmatch 'SOAK_MISS |SOAK_ERROR |SOAK_INTERRUPTED |SOAK_PATH |SOAK_HOUR ')){
                if($events.Add($event)){$event}
            }
            $phase=$lines -cmatch 'SOAK_UI ' | Select-Object -Last 1
            if($phase -and $phase -ne $lastPhase){
                $lastPhase=$phase
                if($phase -cmatch ' F\s*$'){
                    Invoke-TestDevice shell input keyevent KEYCODE_WAKEUP
                    Invoke-TestDevice shell am start --activity-reorder-to-front -n app.oneclash.sandbox/app.oneclash.MainActivity
                }else{
                    # Alternate real foreground activities. The fixture hosts
                    # test traffic for longer than Android's dataSync limit.
                    Invoke-TestDevice shell am start --activity-reorder-to-front -n app.oneclash.fixture/.Fixture
                }
            }
            $summary=$lines -cmatch 'SOAK_TICK ' | Select-Object -Last 1
            if($summary -and $lastReport -ne $summary){$lastReport=$summary;$summary}
            $done=$lines -cmatch 'SOAK_DONE ' | Select-Object -Last 1
            if($done){
                $lines -cmatch 'SOAK_LAST |SOAK_DONE '
                "Direct endpoint reached by $($listener.Ids -join ',')"
                $result=($done -split 'SOAK_DONE ',2)[1] | ConvertFrom-Json
                if($result.sent -ne $SoakSeconds -or $result.errors -or $result.orphan -or $listener.Ids.Count -or
                    $result.absent -or $result.wrongEndpoint -or $result.normalAfter -or $result.unexplained -ne 0 -or
                    ($result.crashes -and !$result.gapMarked) -or
                    $result.leaked -or !$result.bg -or !$result.fg -or $result.down -lt $result.body -or
                    $result.cycles -ne [math]::Floor(($SoakSeconds+4)/30)){throw 'Android soak failed.'}
                return
            }
            continue
        }
        if($Overlap -and $lines -cmatch 'OneClashQA\s*:\s*OVERLAP DONE'){
            $lines
            if($listener.Ids.Count -or $lines -cmatch 'REGRESSION MISS' -or
                @($lines -cmatch 'OneClashQA\s*:\s*PASS A01 ').Count -ne 8 -or
                @($lines -cmatch 'OneClashQA\s*:\s*PASS C01 overlap ').Count -ne 18){throw 'Overlap check failed.'}
            'PASS 18 Android VPN overlap cases and 8 pending-start checks'
            return
        }
        if(($Regression -and $lines -cmatch 'OneClashQA\s*:\s*REGRESSION DONE') -or
           ($ProviderChecks -and $lines -cmatch 'OneClashQA\s*:\s*PROVIDERS DONE')){
            $lines
            "Direct endpoint reached by $($listener.Ids -join ',')"
            $expectedDirect=if($Regression){'/vpn/explicit'}else{''}
            if(($listener.Ids -join ',') -cne $expectedDirect){throw 'Unexpected VPN direct endpoint log.'}
            $feeds=@($lines -cmatch 'OneClashQA\s*:\s*PASS S05 ' | ForEach-Object { if($_ -cmatch 'PASS S05 ([0-9]{2}) '){$Matches[1]}else{'invalid'} })
            if(($feeds|Sort-Object) -join ',' -cne '01,02,03,04,05,06,07,08,09,10,11,12,13,14,15,16,17'){throw 'Missing or repeated provider checks.'}
            if($ProviderChecks){
                $limits=@($lines -cmatch 'OneClashQA\s*:\s*PASS T12 snapshot ' | ForEach-Object {
                    if($_ -cmatch 'T12 snapshot ([0-3]) MiB=([0-9]+) peakKiB=[1-9][0-9]* heapKiB=[1-9][0-9]* ms=[1-9][0-9]*$'){"$($Matches[1])-$($Matches[2])"}
                    elseif($_ -cmatch 'T12 snapshot folder removed$'){'clean'}
                    else{'invalid'}
                })
                if(($limits -join ',') -cne '0-8,1-16,2-32,3-32,clean'){throw 'Missing snapshot capacity evidence.'}
            }
            $minimum=if($Regression){104}else{24}
            if($lines -cmatch 'REGRESSION MISS' -or @($lines -cmatch 'OneClashQA\s*:\s*PASS ').Count -lt $minimum){throw 'Regression check failed.'}
            return
        }
        if(!$ProviderChecks -and !$Regression -and $lines -cmatch 'OneClashQA\s*:\s*SUCCESS [1-9]\d* Android checks\s*$'){
            $lines
            $passes=@($lines -cmatch 'OneClashQA\s*:\s*PASS ')
            $done=@($lines -cmatch 'OneClashQA\s*:\s*SUCCESS [1-9]\d* Android checks\s*$')
            $identity=@($passes -cmatch 'OneClashQA\s*:\s*PASS T02 ' |ForEach-Object {$_ -creplace '^.*OneClashQA\s*:\s*PASS T02 ',''})
            $api=@($passes -cmatch 'OneClashQA\s*:\s*PASS T03 ' |ForEach-Object {$_ -creplace '^.*OneClashQA\s*:\s*PASS T03 ',''})
            if($done.Count -ne 1 -or $done[0] -cnotmatch 'SUCCESS ([1-9]\d*) Android checks\s*$' -or
               $passes.Count -ne [int]$Matches[1] -or $passes.Count -lt 145 -or
               $identity.Count -ne 3 -or @($identity|Sort-Object -Unique).Count -ne 3 -or
               $api.Count -ne 6 -or @($api|Sort-Object -Unique).Count -ne 6){throw 'Incomplete Android checks.'}
            return
        }
    }while([datetime]::UtcNow -lt $end)
    throw 'Android test timed out.'
}finally{
    if($listener){$listener.Dispose()}
    $env:Path=$oldPath
    Pop-Location
    if($udp){$udp.Dispose()}
    if($fixture){Remove-OneClashBuildStage $fixture}
}
