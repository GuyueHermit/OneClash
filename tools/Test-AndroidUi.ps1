#requires -Version 7.2
# Run Test-Android.ps1 first on the same disposable, unlocked AOSP emulator.
# Only the test-only APK contains UiSamples. The VPN cases need its consent.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^emulator-\d+$')][string]$Serial,
    [ValidateRange(1024,65535)][int]$AdbPort=5037,
    [string]$Adb='adb.exe',
    [ValidateSet('Check','Access','Perf','Stability')][string]$Suite='Check'
)
$ErrorActionPreference='Stop'
$package='app.oneclash.sandbox'
function Invoke-UiDevice {
    & $Adb -P $AdbPort -s $Serial @args
    if($LASTEXITCODE){throw "ADB failed on $Serial."}
}
if((Invoke-UiDevice shell getprop ro.kernel.qemu).Trim() -ne '1' -or
   (Invoke-UiDevice shell getprop ro.hardware).Trim() -ne 'ranchu' -or
   (Invoke-UiDevice shell getprop ro.product.cpu.abi).Trim() -ne 'x86_64'){
    throw 'Use a disposable x86_64 AOSP emulator.'
}
if(!(Invoke-UiDevice shell dumpsys package $package | Select-String 'flags=\[.*\bTEST_ONLY\b')){
    throw 'Run Test-Android.ps1 on this emulator to install the test package first.'
}
function Invoke-UiScene([string]$Name) {
    $run=[Guid]::NewGuid().ToString('N')
    $live=if($Name -in 'check-flows','check-soak'){'true'}else{'false'}
    $soak=$Name -eq 'check-soak'
    $timeout=if($soak){700}else{100}
    if($Name -eq 'check-import'){
        Invoke-UiDevice shell am start -W -n app.oneclash.fixture/.Fixture | Out-Null
    }
    Invoke-UiDevice shell am start -S -n "$package/app.oneclash.UiSamples" --es scene $Name --ez live $live --es run $run | Out-Null
    $end=[DateTime]::UtcNow.AddSeconds($timeout)
    $processId=$null
    $seen=$false
    $last=$null
    do{
        Start-Sleep -Milliseconds $(if($seen -and $soak){3000}else{400})
        $active=@(((Invoke-UiDevice shell pidof $package) -join ' ') -split '\s+' | Where-Object { $_ -cmatch '^[1-9]\d*$' })
        if(!$processId -and $active.Count -eq 1){$processId=$active[0]}
        if(!$processId){continue}
        if($processId -notin $active){throw "$Name restarted."}
        # Require this run's marker as well as the PID. Logcat may still contain
        # older tests after a PID is recycled. Leave other logs untouched.
        $lines=@(Invoke-UiDevice logcat -d "--pid=$processId" -s OneClashUI:I AndroidRuntime:E)
        $marker=$lines | Select-String "OneClashUI\s*:\s*BEGIN $run$" | Select-Object -Last 1
        if($marker){$seen=$true;$lines=@($lines | Select-Object -Skip $marker.LineNumber)}
        if(!$seen){continue}
        if($lines -cmatch 'AndroidRuntime\s*:\s*FATAL EXCEPTION|OneClashUI\s*:\s*FAILED\b'){
            $lines | Select-Object -Last 20
            throw "$Name failed."
        }
        if($soak){
            $report=$lines -cmatch 'UI-LIFE minute=' | Select-Object -Last 1
            if($report -and $report -ne $last){$report;$last=$report}
        }
        if($lines -cmatch "OneClashUI\s*:\s*READY $Name(\s|$)"){
            $lines -cmatch 'OneClashUI\s*:\s*(PASS |PERF |LIFE |SETTLED |READY )'
            return
        }
    }while([DateTime]::UtcNow -lt $end)
    throw "$Name timed out. Check the sandbox build and emulator VPN permission."
}
$scenes=switch($Suite){
    'Check' { 'check-state','check-repair','check-home','check-access','check-navigation','check-usage','check-report',
              'check-errors','check-update','check-privacy','check-flows','check-import' }
    'Access' { 'check-access' }
    'Perf' { 'perf' }
    'Stability' { 'check-soak' }
}
try{
    foreach($scene in $scenes){Invoke-UiScene $scene}
    "PASS Android UI $Suite"
}finally{
    Invoke-UiDevice shell am force-stop $package
}
