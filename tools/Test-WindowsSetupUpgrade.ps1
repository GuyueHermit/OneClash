#requires -Version 7.2
# Cross-version tests of the actual app images. Both original setups are
# restricted to --verify-setup. Only separately compiled, fixed QA_HOME
# wrappers may install or uninstall anything, under this run's private stage.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$CandidateSha256,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot\BuildScratch.ps1"
. "$PSScriptRoot\Setup\Footprint.ps1"
. "$PSScriptRoot\Setup\Compile.ps1"
$project=Split-Path -Parent $PSScriptRoot
$cache=Join-Path $project '.cache'
$version=([xml][IO.File]::ReadAllText("$project\src\OneClash.csproj")).Project.PropertyGroup.Version
$Output=Confirm-PlainPath $Output
if((Test-Path -LiteralPath $Output) -or ![IO.Directory]::Exists([IO.Path]::GetDirectoryName($Output))){throw 'Select a fresh report path.'}
$Candidate=Confirm-PlainPath $Candidate
$Baseline=Confirm-PlainPath $Baseline
if([IO.Path]::GetFileName($Candidate) -cne "OneClash-$version-win-x64-setup.exe"){throw 'Expected the current x64 candidate.'}
$manifestHash=Get-OneClashSetupBaseline $Baseline
if(!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64' -or
    !(Test-Path -LiteralPath "$cache\nsis-3.13.zip") -or !(Test-Path -LiteralPath "$cache\dotnet\dotnet.exe")){
    'Prepare the local x64 SDK and NSIS archive with Build.ps1 -BootstrapSdk.';exit 2
}

function Get-VerifiedAsset{throw 'No network downloads in this test.'}
function Invoke-OneClashDotNet([string[]]$Arguments){
    & "$cache\dotnet\dotnet.exe" @Arguments |Out-Host
    if($LASTEXITCODE){throw 'The setup art tool failed.'}
}
function Get-LabImage([string]$Dir,[switch]$Installed){
    $sizes=[OneClash.SetupLab.Meter]::MeasureTree($Dir)
    $hashes=[Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach($file in Get-ChildItem -LiteralPath $Dir -File -Recurse -Force){
        $name=[IO.Path]::GetRelativePath($Dir,$file.FullName).Replace('\','/')
        if($Installed -and $name -cin 'LICENSE-NSIS.txt','Uninstall.exe'){continue}
        $hashes.Add($name,(Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant())
    }
    $all=$hashes.Keys|ForEach-Object {$hashes[$_]+'  '+$_}
    $tree=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($all -join [char]10))).ToLowerInvariant()
    return [ordered]@{files=$hashes.Count;tree=$tree;exe=$hashes['OneClash.exe'];dll=$hashes['OneClash.dll']
        worker=$hashes['OneClash.TunnelHost.exe'];size=$sizes}
}
function New-LabInstaller([string]$Folder,[string]$Version){
    $target=Join-Path $Folder 'qa.exe'
    New-OneClashInstaller -Payload "$Folder\image" -Target $target -Arch x64 -TestHome $destination
    return $target
}
function Invoke-LabSetup([string]$Name,[string]$Wizard,[int]$Expected,[string]$Marker=''){
    $file=Confirm-PlainPath $Wizard
    if($file -cnotin $oldWizard,$newWizard){throw 'Only this run-specific QA wrappers may install.'}
    $operation=[OneClash.SetupLab.Upgrade]::new()
    if($Marker){
        if($Marker -cnotin 'qa-busy','qa-fail'){throw 'Unexpected test marker.'}
        $flag=Join-Path $destination $Marker
        [IO.File]::Open($flag,'CreateNew','Write','None').Dispose()
    }
    try{
        $guard=[IO.File]::Open($file,'Open','Read','Read')
        try{
            if((Get-FileHash -InputStream $guard).Hash -cne $wizardHashes[$file]){throw 'QA wrapper changed.'}
            $operation.Run($file,$destination,$temporary)
        }finally{$guard.Dispose()}
    }finally{
        if($Marker){
            $markerSeen=[IO.File]::ReadAllText((Confirm-PlainPath $flag))
            $ack=if($Marker -ceq 'qa-busy'){'busy'}else{'swapped'}
            if($markerSeen -cne $ack){throw 'QA installer did not reach the requested interruption point.'}
            $report[$Name+'Observed']=$markerSeen
            [IO.File]::Delete($flag)
        }
    }
    $measurements.Add($Name,$operation)
    if($operation.ExitCode -ne $Expected){throw "Unexpected return code $($operation.ExitCode) on $Name."}
}
# NSIS Appendix D.1. Control the copy ourselves to collect the exit code
# of the actual uninstaller. Keep the normal self-copy test separate.
function Invoke-ControlledRemoval([string]$Name,[string]$Copy,[string]$Hash,[int]$Expected){
    $file=Confirm-PlainPath $Copy
    if(!(($file -ceq "$stage\previous-qa.exe" -and $Hash -ceq $images.install.uninstall) -or
         ($file -ceq "$stage\current-qa.exe" -and $Hash -ceq $images.repeat.uninstall))){throw 'Unapproved QA uninstaller.'}
    $guard=[IO.File]::Open($file,'Open','Read','Read')
    $previousTemp=$env:TEMP
    $previousTmp=$env:TMP
    try{
        if((Get-FileHash -InputStream $guard).Hash -ne $Hash){throw 'QA copy changed.'}
        $env:TEMP=$temporary;$env:TMP=$temporary
        # Must be the last argument and unquoted even if it contains spaces.
        # LockSetup also pins the destination to the compiled QA_HOME.
        $process=Start-Process -FilePath $file -ArgumentList "/S _?=$destination" -WorkingDirectory $temporary `
            -WindowStyle Hidden -PassThru -Wait
        $report.controlled[$Name]=$process.ExitCode
        if($process.ExitCode -ne $Expected){throw "Unexpected uninstall result $Name $($process.ExitCode)."}
        if(@(Get-ChildItem -LiteralPath $temporary -Force).Count){throw 'Controlled uninstall left temporary data.'}
    }finally{
        $env:TEMP=$previousTemp;$env:TMP=$previousTmp
        $guard.Dispose()
    }
}

function Measure-LabTemp([string]$Phase){
    $left=[OneClash.SetupLab.Meter]::MeasureTree($temporary)
    $entries=@(Get-ChildItem -LiteralPath $temporary -Force)
    if($entries.Count){
        foreach($item in Get-ChildItem -LiteralPath $temporary -Force -Recurse|Select-Object -First 5){
            $name=[IO.Path]::GetRelativePath($temporary,$item.FullName)
            "Temporary entry after $Phase $name" |Out-Host
        }
    }
    $residual.Add($Phase,[ordered]@{entries=$entries.Count;size=$left})
}
function Confirm-Installation([string]$Phase,$Reference,[string]$Expected){
    if([IO.File]::ReadAllText("$app\OneClash.install") -cne $Expected -or
       @(Get-ChildItem -LiteralPath $destination -Force).Count -ne 1 -or
       !(Test-Path -LiteralPath "$app\LICENSE-NSIS.txt") -or !(Test-Path -LiteralPath "$app\Uninstall.exe")){
        throw 'Wrong installation marker or residual staging files.'
    }
    $image=Get-LabImage $app -Installed
    if($image.tree -cne $Reference.tree -or $image.files -ne $Reference.files -or
       $image.size.Files -ne $Reference.files+2 -or (Get-Item -LiteralPath "$app\OneClash.dll").VersionInfo.FileVersion -cne "$Expected.0"){
        throw 'Installed content mismatch.'
    }
    foreach($item in "$destination-links\OneClash.lnk","$destination-desktop\OneClash.lnk"){
        if(!(Test-Path -LiteralPath (Confirm-PlainPath $item))){throw 'Missing QA shortcut.'}
        $shortcut=$links.CreateShortcut($item)
        if($shortcut.TargetPath -ine "$app\OneClash.exe" -or $shortcut.Arguments){throw 'Unexpected shortcut destination.'}
    }
    $image.uninstall=(Get-FileHash -LiteralPath "$app\Uninstall.exe").Hash.ToLowerInvariant()
    $images.Add($Phase,$image)
    Measure-LabTemp $Phase
    "PASS $Phase $Expected" |Out-Host
}

$started=[datetime]::UtcNow.ToString('o')
$timer=[Diagnostics.Stopwatch]::StartNew()
$measurements=[ordered]@{}
$residual=[ordered]@{}
$images=[ordered]@{}
$status=1
$phase='start'
$report=[ordered]@{schema=1;scope='x64-QA_HOME-signed-baseline';started=$started;from=$manifestHash
    to=$CandidateSha256.ToLowerInvariant();measurements=$measurements;images=$images;residual=$residual;cleanup=$false}
$stage=New-OneClashBuildStage
Push-Location $project
try{
    $destination=Join-Path $stage '覆盖 测试\OneClash'
    $app="$destination\app"
    $temporary=[IO.Directory]::CreateDirectory("$stage\temp").FullName
    $from=[IO.Directory]::CreateDirectory("$stage\from").FullName
    $to=[IO.Directory]::CreateDirectory("$stage\to").FullName
    if([IO.Path]::GetFullPath($stage) -match '["$]'){throw 'Unexpected NSIS test directory.'}
    $phase='baseline-verify'
    $original=Invoke-OneClashSetupCheck $Baseline $manifestHash $from -Capture
    $report.baseline=$original.version
    $report.baselineVerify=$original.observed.ExitCode
    $report.baselineTemporaryEntries=$original.temporaryEntriesAfter
    if($original.observed.ExitCode -or $original.observed.LeftoverChecks -or
       ([OneClash.SetupLab.Meter]::MeasureTree("$from\scratch")).Files){throw 'Baseline self-test or cleanup failed.'}
    $phase='candidate-verify'
    $latest=Invoke-OneClashSetupCheck $Candidate $CandidateSha256 $to -Capture
    $report.candidate=$latest.version
    $report.candidateVerify=$latest.observed.ExitCode
    $report.candidateTemporaryEntries=$latest.temporaryEntriesAfter
    if($latest.code){throw 'Candidate self-test or measurement failed.'}
    $oldImage=Get-LabImage "$from\image"
    $newImage=Get-LabImage "$to\image"
    $report.original=$oldImage
    $report.candidateImage=$newImage
    if($oldImage.dll -ceq $newImage.dll -or $oldImage.worker -ceq $newImage.worker){throw 'Distinct builds required.'}
    $phase='compile'
    Initialize-OneClashWizard
    $oldWizard=New-LabInstaller $from $original.version
    $newWizard=New-LabInstaller $to $latest.version
    $wizardHashes=@{}
    foreach($file in $oldWizard,$newWizard){$wizardHashes.Add($file,(Get-FileHash -LiteralPath $file).Hash)}
    $links=New-Object -ComObject WScript.Shell
    $phase='install'
    Invoke-LabSetup $phase $oldWizard 0
    Confirm-Installation $phase $oldImage $original.version
    $priorCopy=Join-Path $stage 'previous-qa.exe'
    [IO.File]::Copy((Confirm-PlainPath "$app\Uninstall.exe"),$priorCopy,$false)
    foreach($step in 'busy','rollback'){
        $phase=$step
        $marker=if($step -ceq 'busy'){'qa-busy'}else{'qa-fail'}
        Invoke-LabSetup $phase $newWizard 51 $marker
        Confirm-Installation $phase $oldImage $original.version
        if($images[$phase].uninstall -cne $images.install.uninstall){throw 'Rollback uninstaller changed.'}
    }
    $phase='upgrade'
    Invoke-LabSetup $phase $newWizard 0
    Confirm-Installation $phase $newImage $latest.version
    $phase='profile-and-pipe'
    # Same application files as the QA installation. The migration driver
    # creates a private DPAPI vault, private pipe names and loopback receivers.
    $trace=@(& "$PSScriptRoot\Test-ProfileUpgrade.ps1" -Root @("$from\image",$app) -InstalledImages)
    $trace|Where-Object {$_ -cmatch '^(Testing |PASS |ledger |broker )'}|Out-Host
    $report.trials=@($trace|Where-Object {$_ -cmatch '^(Testing [0-9.]+ [0-9A-F]{64}$|PASS (encrypted legacy|upgrade with|2 isolated|[0-9.]+ refuses)|ledger [0-9]+/|broker [0-9.]+ B to A, )'})
    $expectedB=0
    foreach($item in $original.version,$latest.version){
        if([version]$item -ge [version]'2.0.0'){$expectedB+=2}else{$expectedB+=1}
    }
    if($trace -cnotcontains "Testing $($original.version) $($oldImage.dll.ToUpperInvariant())" -or
       $trace -cnotcontains "Testing $($latest.version) $($newImage.dll.ToUpperInvariant())" -or
       $trace -cnotcontains "PASS $($original.version) refuses unrecognized $($latest.version) host before pipe dispatch" -or
       $trace -cnotcontains 'PASS encrypted legacy profile backup and idempotent reload' -or
       $trace -cnotcontains "PASS upgrade with unmodified application DLLs, A=0 B=$expectedB direct=0" -or
       $trace -cnotcontains 'PASS 2 isolated broker versions, A=2 B=2 direct=0'){
        throw 'Missing installed-image migration observations.'
    }
    Confirm-Installation $phase $newImage $latest.version
    $phase='downgrade-denied'
    Invoke-LabSetup $phase $oldWizard 47
    Confirm-Installation $phase $newImage $latest.version
    if($images[$phase].uninstall -cne $images.upgrade.uninstall){throw 'Blocked downgrade changed the uninstaller.'}
    $phase='repeat'
    Invoke-LabSetup $phase $newWizard 0
    Confirm-Installation $phase $newImage $latest.version
    $phase='stale-uninstaller'
    $report.controlled=[ordered]@{}
    $currentCopy=Join-Path $stage 'current-qa.exe'
    [IO.File]::Copy((Confirm-PlainPath "$app\Uninstall.exe"),$currentCopy,$false)
    Invoke-ControlledRemoval $phase $priorCopy $images.install.uninstall 52
    Confirm-Installation $phase $newImage $latest.version
    $phase='locked-uninstall'
    $lock=[IO.File]::Open((Confirm-PlainPath "$app\OneClash.dll"),'Open','Read','Read')
    try{Invoke-ControlledRemoval $phase $currentCopy $images.repeat.uninstall 55}finally{$lock.Dispose()}
    Confirm-Installation $phase $newImage $latest.version
    $phase='readonly-uninstall'
    $protected=Confirm-PlainPath "$app\OneClash.dll"
    $attributes=[IO.File]::GetAttributes($protected)
    try{
        [IO.File]::SetAttributes($protected,($attributes -bor [IO.FileAttributes]::ReadOnly))
        Invoke-ControlledRemoval $phase $currentCopy $images.repeat.uninstall 55
    }finally{[IO.File]::SetAttributes($protected,$attributes)}
    Confirm-Installation $phase $newImage $latest.version
    $phase='invalid-version'
    $stamp=Confirm-PlainPath "$app\OneClash.install"
    $saved=[IO.File]::ReadAllBytes($stamp)
    try{
        [IO.File]::AppendAllText($stamp,([string][char]10+'extra'))
        Invoke-ControlledRemoval $phase $currentCopy $images.repeat.uninstall 52
    }finally{[IO.File]::WriteAllBytes($stamp,$saved)}
    Confirm-Installation $phase $newImage $latest.version
    $phase='controlled-uninstall'
    Invoke-ControlledRemoval $phase $currentCopy $images.repeat.uninstall 0
    if((Test-Path -LiteralPath $destination) -or (Test-Path -LiteralPath "$destination-links\OneClash.lnk") -or
       (Test-Path -LiteralPath "$destination-desktop\OneClash.lnk")){throw 'Controlled removal did not fully release the installation.'}
    $phase='already-removed'
    Invoke-ControlledRemoval $phase $currentCopy $images.repeat.uninstall 52
    $phase='reinstall'
    Invoke-LabSetup $phase $newWizard 0
    Confirm-Installation $phase $newImage $latest.version
    if($images.reinstall.uninstall -cne $images.repeat.uninstall){throw 'Reinstalled uninstaller changed.'}
    $phase='uninstall'
    $uninstaller=Confirm-PlainPath "$app\Uninstall.exe"
    $sentinel=Join-Path $app 'not-owned.txt'
    [IO.File]::WriteAllText($sentinel,'preserve')
    if((Get-FileHash -LiteralPath $uninstaller).Hash -ne $images.repeat.uninstall){throw 'Uninstaller changed.'}
    # The uninstall binary comes from the QA wrapper, not the captured image.
    $previousTemp=$env:TEMP
    $previousTmp=$env:TMP
    try{
        $env:TEMP=$temporary
        $env:TMP=$temporary
        $process=Start-Process -FilePath $uninstaller -ArgumentList '/S' -WorkingDirectory $temporary -WindowStyle Hidden -PassThru -Wait
    }finally{$env:TEMP=$previousTemp;$env:TMP=$previousTmp}
    if($process.ExitCode -or !(Test-Path -LiteralPath (Confirm-PlainPath $sentinel)) -or [IO.File]::ReadAllText($sentinel) -cne 'preserve' -or
       @(Get-ChildItem -LiteralPath $app -Force).Count -ne 1 -or (Test-Path -LiteralPath "$destination-links\OneClash.lnk") -or
       (Test-Path -LiteralPath "$destination-desktop\OneClash.lnk")){throw 'Unexpected QA uninstall result.'}
    $report.uninstall=$process.ExitCode
    $report.shortcutDestinations=2
    $report.preservedSentinel=$true
    # NSIS finishes removing its temporary self-copy asynchronously after the
    # original uninstaller process exits.
    for($wait=0;$wait -lt 50 -and @(Get-ChildItem -LiteralPath $temporary -Force).Count;$wait++){Start-Sleep -Milliseconds 100}
    Measure-LabTemp $phase
    $report.temporaryEntries=@(Get-ChildItem -LiteralPath $temporary -Force).Count
    $report.fullSample=$measurements.upgrade.Previous.Files -eq $images.install.size.Files -and
        $measurements.rollback.Previous.Files -eq $images.install.size.Files -and
        $measurements.upgrade.Peak.Logical -ge $images.install.size.Logical+$images.upgrade.size.Logical
    if($report.temporaryEntries){
        $copies=@(Get-ChildItem -LiteralPath $temporary -Recurse -File -Force)
        if($copies.Count -eq 1 -and [IO.Path]::GetRelativePath($temporary,$copies[0].FullName) -cmatch '^~nsu[0-9]+\.tmp\\Un\.exe$'){
            $report.selfCopyHash=(Get-FileHash -LiteralPath $copies[0].FullName).Hash.ToLowerInvariant()
            $report.sameUninstaller=$report.selfCopyHash -ceq $images.repeat.uninstall
        }
        # NSIS may leave exactly its own verified self-copy while the temporary
        # tree is still open; that is not a product leftover or unknown file.
        if(!$report.sameUninstaller){throw 'QA temporary entries remained.'}
    }
    $phase='sample-coverage'
    if(!$report.fullSample){$status=2}else{$status=0;$phase='verified'}
}catch{
    $report.error=$_.Exception.GetType().Name
    Write-Warning "$phase $($report.error) at line $($_.InvocationInfo.ScriptLineNumber)"
    $status=1
}finally{
    Pop-Location
    try{Remove-OneClashBuildStage $stage;$report.cleanup=$true}catch{$status=1;$phase='cleanup';Write-Warning $_}
    $report.elapsedMs=$timer.ElapsedMilliseconds
    $report.step=$phase
    $report.code=$status
    Write-OneClashLabReport $Output $report
    "Isolated upgrade $phase code=$status"
}
exit $status
