#requires -Version 7.2
# Build a separate QA wizard with a fixed private destination. Its compile-time
# QA_HOME removes the real registry writes, user shortcuts and app launches.
function Test-OneClashLifecycle([string]$Payload,[string]$Scratch){
    $homeDir=Join-Path $Scratch '安装 测试\OneClash'
    $target=Join-Path $Scratch 'qa-setup.exe'
    $app=Join-Path $homeDir 'app'
    if(Test-Path -LiteralPath $homeDir){throw 'Installer test requires a fresh directory'}
    New-OneClashInstaller -Payload $Payload -Target $target -Arch x64 -TestHome $homeDir
    function Invoke-LabWizard([int]$Expected){
        $p=Start-Process -FilePath $target -ArgumentList '/S' -WindowStyle Hidden -PassThru -Wait
        if($p.ExitCode -ne $Expected){throw "Expected installer code $Expected, got $($p.ExitCode)"}
    }
    function Confirm-LabVersion([string]$Expected){
        if([IO.File]::ReadAllText("$app\OneClash.install") -ne $Expected){throw "Expected installed $Expected"}
    }
    Invoke-LabWizard 0
    Confirm-LabVersion $version
    if(!(Test-Path -LiteralPath "$app\LICENSE-NSIS.txt")){throw 'Installer notices missing'}
    $other=Join-Path $Scratch '安装包 已移动.exe'
    [IO.File]::Move($target,$other)
    try{Test-OneClashDesktop "$app\OneClash.exe" 'QA installed app after moving the installer'}
    finally{[IO.File]::Move($other,$target)}
    [IO.File]::WriteAllText("$app\OneClash.install",'99.99.99')
    Invoke-LabWizard 47
    Confirm-LabVersion '99.99.99'
    [IO.File]::WriteAllText("$app\OneClash.install",'1.2.4')
    foreach($marker in 'qa-busy','qa-fail'){
        $fixture=Join-Path $homeDir $marker
        [IO.File]::WriteAllText($fixture,'')
        try{Invoke-LabWizard 51}finally{[IO.File]::Delete($fixture)}
        Confirm-LabVersion '1.2.4'
    }
    Invoke-LabWizard 0
    Confirm-LabVersion $version
    if(@(Get-ChildItem -LiteralPath $homeDir -Force).Count -ne 1){throw 'Installer leaked backup or staging files'}
    foreach($link in "$homeDir-links\OneClash.lnk","$homeDir-desktop\OneClash.lnk"){
        if(!(Test-Path -LiteralPath $link)){throw 'Shortcut missing'}
    }
    [IO.File]::WriteAllText("$app\unrelated.txt",'keep')
    $p=Start-Process -FilePath "$app\Uninstall.exe" -ArgumentList '/S' -WindowStyle Hidden -PassThru -Wait
    if($p.ExitCode -or (Test-Path -LiteralPath "$app\OneClash.exe") -or
       (Test-Path -LiteralPath "$homeDir-links\OneClash.lnk") -or (Test-Path -LiteralPath "$homeDir-desktop\OneClash.lnk") -or
       [IO.File]::ReadAllText("$app\unrelated.txt") -ne 'keep'){throw 'Unsafe or incomplete uninstall'}
    Add-Content -LiteralPath $report -Value 'PASS isolated setup, shortcut creation, moved installer, downgrade prevention, busy app, rollback, upgrade and uninstall'
}
