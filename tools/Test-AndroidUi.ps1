#requires -Version 7.2
# Run Test-Android.ps1 first on the same disposable, unlocked AOSP emulator.
# Only the test-only APK contains UiSamples. The VPN cases need its consent.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^emulator-\d+$')][string]$Serial,
    [ValidateRange(1024,65535)][int]$AdbPort=5037,
    [string]$Adb='adb.exe',
    [ValidateSet('Check','Retry','Drafts','Forms','Data','Access','Back','Matrix','Perf','Stability','Artwork')][string]$Suite='Check'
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
    $live=if($Name -in 'check-flows','check-soak','check-data'){'true'}else{'false'}
    $soak=$Name -eq 'check-soak'
    $timeout=if($soak){700}else{100}
    if($Name -in 'check-import','check-forms','check-retry','check-drafts'){
        Invoke-UiDevice shell am start -W -n app.oneclash.fixture/.Fixture | Out-Null
    }
    Invoke-UiDevice shell am start -S -n "$package/app.oneclash.UiSamples" --es scene $Name --ez live $live --es run $run | Out-Null
    $end=[DateTime]::UtcNow.AddSeconds($timeout)
    $processId=$null
    $seen=$false
    $last=$null
    do{
        Start-Sleep -Milliseconds $(if($seen -and $soak){3000}else{400})
        # pidof returns 1 when the process is gone. Collect its diagnostics
        # before treating that case as a generic ADB error.
        $pids=& $Adb -P $AdbPort -s $Serial shell pidof $package
        if($LASTEXITCODE -notin 0,1){throw "Cannot query $package on $Serial."}
        $active=@(($pids -join ' ') -split '\s+' | Where-Object { $_ -cmatch '^[1-9]\d*$' })
        if(!$processId -and $active.Count -eq 1){$processId=$active[0]}
        if(!$processId){continue}
        if($processId -notin $active){
            $trace=Invoke-UiDevice logcat -d "--pid=$processId" -s OneClashUI:I AndroidRuntime:E | Select-Object -Last 24
            throw "$Name exited or restarted. $($trace -join [Environment]::NewLine)"
        }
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
            $lines -cmatch 'OneClashUI\s*:\s*(PASS |PERF |PHASE |LIFE |SETTLED |READY )'
            return
        }
    }while([DateTime]::UtcNow -lt $end)
    throw "$Name timed out. Check the sandbox build and emulator VPN permission."
}
# The optional Matrix suite temporarily resizes only the disposable emulator
# checked above. Preserve even an explicit override equal to the physical size.
function Get-UiDisplayValue([string]$Field,[string]$Format,[switch]$Effective){
    $value=(Invoke-UiDevice shell wm $Field) -join [Environment]::NewLine
    if($value -notmatch "(?m)^Physical $Field\s*:\s*($Format)\s*$"){
        throw "Cannot verify physical $Field before running the matrix."
    }
    $physical=$Matches[1]
    if($value -match "(?m)^Override $Field\s*:\s*($Format)\s*$"){return $Matches[1]}
    if($value -match 'Override'){throw "Unknown $Field override."}
    if($Effective){return $physical}
    return 'reset'
}
function Invoke-UiMatrix {
    $oldSize=Get-UiDisplayValue 'size' '\d+x\d+'
    $oldDensity=Get-UiDisplayValue 'density' '\d+'
    $oldFont=(Invoke-UiDevice shell settings get system font_scale).Trim()
    if($oldFont -cnotmatch '^(null|\d+(\.\d+)?)$'){throw 'Unrecognized font scale.'}
    $cases=0
    try{
        # Some AOSP builds cap overrides at twice the panel's physical
        # width. Use one pixel per dp when the widest xhdpi size is clamped.
        Invoke-UiDevice shell wm size 2048x1480
        $actual=Get-UiDisplayValue 'size' '\d+x\d+' -Effective
        $scale=if($actual -ceq '2048x1480'){2}else{1}
        "MATRIX maximum size readback=$actual density=$($scale*160)"
        Invoke-UiDevice shell wm density ($scale*160)
        foreach($font in '1.0','1.3','1.5','2.0'){
            Invoke-UiDevice shell settings put system font_scale $font
            foreach($width in 320,360,412,600,719,720,759,760,879,880,959,960,1024){
                $height=if($width -ge 720){740}elseif($width -eq 320){700}else{800}
                "MATRIX width=$width height=$height font=$font"
                Invoke-UiDevice shell wm size "$($width*$scale)x$($height*$scale)"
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
                if($oldFont -ceq 'null'){
                    # API 30 persists 1.0 during an asynchronous configuration
                    # change. Let it settle before restoring an absent key.
                    Invoke-UiDevice shell settings put system font_scale 1.0
                    Start-Sleep -Milliseconds 1200
                    Invoke-UiDevice shell settings delete system font_scale | Out-Null
                }else{Invoke-UiDevice shell settings put system font_scale $oldFont}
                Start-Sleep -Milliseconds 700
                if((Get-UiDisplayValue 'size' '\d+x\d+') -cne $oldSize -or
                   (Get-UiDisplayValue 'density' '\d+') -cne $oldDensity -or
                   (Invoke-UiDevice shell settings get system font_scale).Trim() -cne $oldFont){
                    throw 'The emulator did not restore its original size, density and font scale.'
                }
                "PASS restored original emulator display settings"
            }
        }
    }
    "PASS $cases Android layout and accessibility cases"
}
# Exercise the OS callback, including the hand-off at the root. Only send
# a key when the sandbox's own MainActivity (or its dialog) has focus.
function Assert-UiFocus {
    if(!(Invoke-UiDevice shell dumpsys window | Select-String 'mCurrentFocus=.*app\.oneclash\.sandbox/app\.oneclash\.MainActivity\b')){
        throw 'The test Activity lost focus. No key was sent.'
    }
}
function Invoke-UiBack {
    Invoke-UiScene 'back-stack'
    $steps=@(
        @('menu','综合测速'),
        @('search','1 项可测','综合测速'),
        @('clear','8 项可测','1 项可测'),
        @('parent','GLOBAL'),
        @('home','流量统计')
    )
    foreach($step in $steps){
        Start-Sleep -Milliseconds 500
        Assert-UiFocus
        $raw=(Invoke-UiDevice exec-out uiautomator dump /dev/tty) -join ''
        $end=$raw.IndexOf('</hierarchy>',[StringComparison]::Ordinal)
        if($end -lt 0){throw "Cannot read the UI tree for $($step[0])."}
        $tree=[xml]$raw.Substring(0,$end+12)
        $labels=($tree.SelectNodes("//node[@package='$package']") | ForEach-Object { $_.text; $_.'content-desc' }) -join ' '
        if(!$labels.Contains($step[1]) -or ($step.Count -eq 3 -and $labels.Contains($step[2]))){
            throw "Unexpected Back destination at $($step[0]). Use the default phone size and font scale."
        }
        "PASS A08 system Back $($step[0])"
        Assert-UiFocus
        Invoke-UiDevice shell input keyevent KEYCODE_BACK
    }
    Start-Sleep -Milliseconds 750
    $top=(Invoke-UiDevice shell dumpsys activity activities | Select-String 'topResumedActivity=|mResumedActivity:|ResumedActivity:' | Select-Object -First 2) -join ' '
    if(!$top -or $top.Contains('app.oneclash.MainActivity') -or !$top.Contains('app.oneclash.UiSamples')){
        throw 'Back did not return control to the test launcher.'
    }
    "PASS A08 system Back root"
}
$scenes=switch($Suite){
    'Check' { 'check-state','check-repair','check-home','check-access','check-navigation','check-usage','check-report',
              'check-errors','check-update','check-privacy','check-flows','check-import','check-forms','check-retry','check-drafts','check-data' }
    'Retry' { 'check-retry' }
    'Drafts' { 'check-drafts' }
    'Forms' { 'check-forms' }
    'Data' { 'check-data' }
    'Access' { 'check-access' }
    'Artwork' { 'check-plain','check-art','check-starting','empty','dark' }
    'Perf' { 'perf' }
    'Stability' { 'check-soak' }
}
try{
    if($Suite -eq 'Matrix'){Invoke-UiMatrix}
    elseif($Suite -eq 'Back'){Invoke-UiBack}
    else{foreach($scene in $scenes){Invoke-UiScene $scene}}
    "PASS Android UI $Suite"
}finally{
    Invoke-UiDevice shell am force-stop $package
}
