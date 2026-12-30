#requires -Version 7.2
# Run Test-Android.ps1 first on the same disposable, unlocked AOSP emulator.
# Only the test-only APK contains UiSamples. The VPN cases need its consent.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^emulator-\d+$')][string]$Serial,
    [ValidateRange(1024,65535)][int]$AdbPort=5037,
    [string]$Adb='adb.exe',
    [ValidateSet('Check','Access','Matrix','Perf','Stability')][string]$Suite='Check'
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
# The optional Matrix suite temporarily resizes only the disposable emulator
# checked above. Preserve even an explicit override equal to the physical size.
function Get-UiOverride([string]$Field,[string]$Format){
    $value=(Invoke-UiDevice shell wm $Field) -join [Environment]::NewLine
    if($value -notmatch "(?m)^Physical $Field\s*:\s*($Format)\s*$"){
        throw "Cannot verify physical $Field before running the matrix."
    }
    if($value -match "(?m)^Override $Field\s*:\s*($Format)\s*$"){return $Matches[1]}
    if($value -match 'Override'){throw "Unknown $Field override."}
    return 'reset'
}
function Invoke-UiMatrix {
    $oldSize=Get-UiOverride 'size' '\d+x\d+'
    $oldDensity=Get-UiOverride 'density' '\d+'
    $oldFont=(Invoke-UiDevice shell settings get system font_scale).Trim()
    if($oldFont -cnotmatch '^(null|\d+(\.\d+)?)$'){throw 'Unrecognized font scale.'}
    $cases=0
    try{
        Invoke-UiDevice shell wm density 320
        foreach($font in '1.0','1.3','2.0'){
            Invoke-UiDevice shell settings put system font_scale $font
            foreach($width in 320,360,412,600,719,720,759,760,879,880,959,960,1024){
                $height=if($width -ge 720){740}elseif($width -eq 320){700}else{800}
                "MATRIX width=$width height=$height font=$font"
                Invoke-UiDevice shell wm size "$($width*2)x$($height*2)"
                Start-Sleep -Milliseconds 850
                $report=@(Invoke-UiScene 'check-access')
                $report
                if(!($report -cmatch "PASS A11 \d+ controls at $width dp font=$([regex]::Escape($font))\s*$")){
                    throw "Unexpected window at $width dp with font scale $font. Check rotation and insets."
                }
                $cases++
            }
        }
    }finally{
        try{Invoke-UiDevice shell wm size $oldSize}
        finally{
            try{Invoke-UiDevice shell wm density $oldDensity}
            finally{
                if($oldFont -ceq 'null'){Invoke-UiDevice shell settings delete system font_scale}
                else{Invoke-UiDevice shell settings put system font_scale $oldFont}
            }
        }
    }
    "PASS $cases Android layout and accessibility cases"
}
$scenes=switch($Suite){
    'Check' { 'check-state','check-repair','check-home','check-access','check-navigation','check-usage','check-report',
              'check-errors','check-update','check-privacy','check-flows','check-import' }
    'Access' { 'check-access' }
    'Perf' { 'perf' }
    'Stability' { 'check-soak' }
}
try{
    if($Suite -eq 'Matrix'){Invoke-UiMatrix}
    else{foreach($scene in $scenes){Invoke-UiScene $scene}}
    "PASS Android UI $Suite"
}finally{
    Invoke-UiDevice shell am force-stop $package
}
