#requires -Version 7.2
# Loaded by Build.ps1. Exercise the published host, not just the test assembly.
function Test-OneClashDesktop([string]$File,[string]$Label,[string]$InvalidTemp=''){
    foreach($command in '--check-startup','--check-engine','--setup-verify'){
        $start=[Diagnostics.ProcessStartInfo]::new($File,$command)
        $start.WorkingDirectory=[IO.Path]::GetDirectoryName($File)
        $start.UseShellExecute=$false
        $start.WindowStyle='Hidden'
        $start.CreateNoWindow=$true
        if($InvalidTemp){
            $start.Environment['TEMP']=$InvalidTemp
            $start.Environment['TMP']=$InvalidTemp
            $start.Environment['DOTNET_BUNDLE_EXTRACT_BASE_DIR']="$InvalidTemp\.net\bundle"
            $start.Environment['DOTNET_ROOT']="$InvalidTemp\absent"
            $start.Environment['DOTNET_ROOT_X64']="$InvalidTemp\absent"
            $start.Environment['PATH']="$env:SystemRoot\System32;$env:SystemRoot"
        }
        $child=[Diagnostics.Process]::Start($start)
        try{
            if(!$child.WaitForExit(60000)){$child.Kill($true);throw "Timeout in $Label $command"}
            if($child.ExitCode -ne 0){ throw ("Failed {0} {1} (0x{2:X8})" -f $Label,$command,$child.ExitCode) }
        }finally{$child.Dispose()}
        $message="PASS $Label $command ($((Get-Item -LiteralPath $File).Length) bytes)"
        if($Test -or $FullCheck){Add-Content -LiteralPath $report -Encoding utf8 -Value $message}
        $message
    }
}

function Test-OneClashMachine([string]$File,[int]$Machine) {
    $stream=[IO.File]::OpenRead($File)
    try {
        $reader=[IO.BinaryReader]::new($stream)
        $stream.Position=60
        $stream.Position=$reader.ReadUInt32()
        if($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $Machine){throw "Unexpected CPU: $File"}
    } finally { $stream.Dispose() }
}
function New-OneClashBridge([string]$Rid,[string]$Payload,[string]$Installer){
    # OneClash 1.2.4 validates an exact file set when unpacking an update.
    # Put the same installer at its expected entry point, with unmodified
    # native files. No release asset contains a portable desktop application.
    $files=@('PenImc_cor3.dll','PresentationNative_cor3.dll','vcruntime140_cor3.dll','wpfgfx_cor3.dll')
    if($Rid -eq 'win-x64'){$files+='D3DCompiler_47_cor3.dll'}
    $runtime=[IO.File]::ReadAllText((Join-Path $project 'src\Engine\FolderBundle.cs'))
    $zip=Join-Path $output "OneClash-$version-$Rid-compat.zip"
    $part=$zip+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
    $archive=[IO.Compression.ZipFile]::Open($part,[IO.Compression.ZipArchiveMode]::Create)
    try{
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$Installer,'OneClash.exe',[IO.Compression.CompressionLevel]::NoCompression)
        foreach($name in $files) {
            $path=Join-Path $Payload $name
            $pin='["'+$name+'"]="'+(Get-FileHash -LiteralPath $path).Hash+'"'
            if(!$runtime.Contains($pin)){throw "Unexpected runtime library: $name"}
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$path,$name,[IO.Compression.CompressionLevel]::Optimal)
        }
    }finally{$archive.Dispose()}
    [IO.File]::Move($part,$zip,$true)
}

function Get-OneClashSetupReceipt([string]$Rid,[string]$Payload,[string]$Installer){
    $entries=@(Get-ChildItem -LiteralPath $Payload -Recurse -File)
    $programs=@($entries | Where-Object Extension -eq '.exe' | Sort-Object Name | Select-Object -ExpandProperty Name)
    if(($programs -join ',') -cne 'createdump.exe,OneClash.exe,OneClash.TunnelHost.exe' -or
        @($entries|Where-Object Name -Match 'concord|sing-box|singbox|xray|libcronet|\.(zip|apk|br|7z)$').Count){
        throw 'Unexpected contents in the host package'
    }
    # Measure-Object uses a floating-point accumulator. Counts in the strict
    # evidence schema must be JSON integers, including in PowerShell 7.
    [ordered]@{
        rid=$Rid;executables=$programs;count=$entries.Count;bytes=[long]($entries|Measure-Object Length -Sum).Sum
        client=(Get-FileHash -LiteralPath "$Payload\OneClash.exe").Hash
        assembly=(Get-FileHash -LiteralPath "$Payload\OneClash.dll").Hash
        worker=(Get-FileHash -LiteralPath "$Payload\OneClash.TunnelHost.exe").Hash
        setup=(Get-FileHash -LiteralPath $Installer).Hash.ToLowerInvariant()
        length=(Get-Item -LiteralPath $Installer).Length
    }
}

function Publish-OneClash([ValidateSet('win-x64','win-arm64')][string]$Rid){
    $arch=if($Rid -eq 'win-x64'){'x64'}else{'ARM64'}
    $machine=if($Rid -eq 'win-x64'){0x8664}else{0xaa64}
    $scratch=Join-Path $stage $Rid
    $payload=Join-Path $scratch 'OneClash 程序'
    $worker=Join-Path $scratch 'worker'
    $file=Join-Path $output "OneClash-$version-$Rid-setup.exe"
    Invoke-OneClashDotNet @('publish','tools/TunnelHost','-c','Release','-r',$Rid,"-p:Version=$version",
        '-p:RestoreLockedMode=true','-o',$worker)
    $broker=Join-Path $worker 'OneClash.TunnelHost.exe'
    if(@(Get-ChildItem -LiteralPath $worker -Force).Count -ne 1){throw 'Worker must never depend on desktop files'}
    $hash=(Get-FileHash -LiteralPath $broker).Hash
    Invoke-OneClashDotNet @('publish','src','-c','Release','-r',$Rid,'--self-contained','true',
        '-p:PublishSingleFile=false','-p:RestoreLockedMode=true','-p:DebugType=none',"-p:TunnelHostHash=$hash",'-o',$payload)
    $exe=Join-Path $payload 'OneClash.exe'
    $copy=Join-Path $payload 'OneClash.TunnelHost.exe'
    [IO.File]::Copy($broker,$copy)
    foreach($path in $exe,$copy){
        Test-OneClashMachine $path $machine
        if([Diagnostics.FileVersionInfo]::GetVersionInfo($path).FileVersion -ne "$version.0"){throw "Incorrect file version: $path"}
    }
    if((Get-Item -LiteralPath $exe).Length -gt 4MB){throw 'Expected a folder apphost, not a bundled executable'}
    if($Rid -eq 'win-x64'){
        $blocked=Join-Path $scratch 'blocked'
        [void][IO.Directory]::CreateDirectory($blocked)
        [IO.File]::WriteAllText("$blocked\.net",'directory conflict')
        Test-OneClashDesktop $exe "$Rid folder with unavailable .net and no shared runtime" $blocked
        $p=Start-Process -FilePath $broker -ArgumentList '--check-engine' -WorkingDirectory $worker -WindowStyle Hidden -PassThru -Wait
        if($p.ExitCode){throw 'Headless worker self-check failed'}
        # Prove the desktop refuses a modified service worker before elevation.
        $stream=[IO.File]::Open($copy,[IO.FileMode]::Append,[IO.FileAccess]::Write)
        try{$stream.WriteByte(42)}finally{$stream.Dispose()}
        $p=Start-Process -FilePath $exe -ArgumentList '--check-worker' -WindowStyle Hidden -PassThru -Wait
        if($p.ExitCode -ne 26){throw 'Modified service worker was accepted'}
        [IO.File]::Copy($broker,$copy,$true)
        if($Test -or $FullCheck){Add-Content -LiteralPath $report -Value 'PASS self-contained isolated service worker and tamper rejection'}
    }
    New-OneClashInstaller -Payload $payload -Target $file -Arch $arch
    if($Test -or $FullCheck){
        [void][IO.Directory]::CreateDirectory("$output\evidence")
        Get-OneClashSetupReceipt $Rid $payload $file|ConvertTo-Json|
            Set-Content -LiteralPath "$output\evidence\$Rid.json" -Encoding utf8NoBOM
    }
    if($LegacyWindows){New-OneClashBridge $Rid $payload $file}
    if($Rid -eq 'win-x64'){
        $p=Start-Process -FilePath $file -ArgumentList '--verify-setup' -WindowStyle Hidden -PassThru -Wait
        if($p.ExitCode){throw "Windows setup self-check failed: $($p.ExitCode)"}
        if($Test -or $FullCheck){Add-Content -LiteralPath $report -Value 'PASS x64 installer unpacks and runs worker verification, Mihomo and WPF probes'}
        if($FullCheck){Test-OneClashLifecycle $payload $scratch}
    }elseif($Test -or $FullCheck){
        Add-Content -LiteralPath $report -Value 'PASS ARM64 payload PE architecture, runtime and installer compilation (not executed on ARM hardware)'
    }
    Write-Verbose "Verified $Rid installer"
}
