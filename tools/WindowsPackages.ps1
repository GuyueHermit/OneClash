#requires -Version 7.2
# Loaded by Build.ps1. Exercise the published host, not just the test assembly.
function Test-OneClashDesktop([string]$File,[string]$Label,[string]$InvalidTemp=''){
    foreach($command in '--check-startup','--check-engine'){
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

function Publish-OneClashCompatibility([ValidateSet('win-x64','win-arm64')][string]$Rid){
    $folder=Join-Path $output "$Rid-compat"
    $name="OneClash-$version-$Rid-compat.zip"
    $zip=Join-Path $output $name
    $files=@('OneClash.exe','PenImc_cor3.dll','PresentationNative_cor3.dll','vcruntime140_cor3.dll','wpfgfx_cor3.dll')
    if($Rid -eq 'win-x64'){$files+='D3DCompiler_47_cor3.dll'}
    Invoke-OneClashDotNet @('publish','src','-c','Release','-r',$Rid,'--self-contained','true',
        '-p:OneClashCompatibility=true','-p:IncludeNativeLibrariesForSelfExtract=false','-p:PublishSingleFile=true',
        '-p:RestoreLockedMode=true','-p:EnableCompressionInSingleFile=true','-p:DebugType=none','-o',$folder)
    $actual=Get-ChildItem -LiteralPath $folder -Force
    if(Compare-Object -ReferenceObject $files -DifferenceObject @($actual.Name) -CaseSensitive){throw 'Unexpected compatibility file set'}
    $runtime=[IO.File]::ReadAllText((Join-Path $project 'src\Engine\FolderBundle.cs'))
    $targetMachine=if($Rid -eq 'win-x64'){0x8664}else{0xaa64}
    foreach($f in $actual){
        if($f.PSIsContainer -or $f.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){throw 'Unexpected entry'}
        $stream=$f.OpenRead()
        try{
            $rd=[IO.BinaryReader]::new($stream)
            $stream.Position=60
            $stream.Position=$rd.ReadUInt32()
            if($rd.ReadUInt32() -ne 0x4550 -or $rd.ReadUInt16() -ne $targetMachine){throw "Incorrect PE machine in $($f.Name)"}
        }finally{$stream.Dispose()}
        if($f.Name -eq 'OneClash.exe'){
            if($f.VersionInfo.FileVersion -ne "$version.0" -or $f.VersionInfo.FileDescription -cne 'OneClash · Windows 兼容版'){
                throw 'Incorrect executable version or flavor'
            }
            continue
        }
        $pin='["'+$f.Name+'"]="'+(Get-FileHash -LiteralPath $f.FullName).Hash+'"'
        if(!$runtime.Contains($pin)){throw "Review SDK runtime digest for $($f.Name)"}
    }
    $part=$zip+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
    [IO.Compression.ZipFile]::CreateFromDirectory($folder,$part,[IO.Compression.CompressionLevel]::Optimal,$false)
    [IO.File]::Move($part,$zip,$true)
    if($Rid -eq 'win-x64'){
        $scratch=Join-Path $cache ('compatibility-'+[guid]::NewGuid().ToString('N'))
        $unpacked=Join-Path $scratch '中文 下载 (1)'
        [IO.Compression.ZipFile]::ExtractToDirectory($zip,$unpacked)
        $blocked=Join-Path $scratch 'temp'
        [void][IO.Directory]::CreateDirectory($blocked)
        [IO.File]::WriteAllText("$blocked\.net",'directory conflict')
        Test-OneClashDesktop "$unpacked\OneClash.exe" "$Rid-compat ZIP with unavailable .net" $blocked
        # The privileged broker never loads WPF. It must still work when only
        # the executable is present. This is unprivileged, no service install.
        [IO.File]::Move("$unpacked\OneClash.exe","$scratch\OneClash.exe")
        $p=Start-Process -FilePath "$scratch\OneClash.exe" -ArgumentList '--check-engine' -Wait -WindowStyle Hidden -WorkingDirectory $scratch -PassThru
        if($p.ExitCode){throw 'Compatibility package cannot run headless without WPF libraries'}
        $p=Start-Process -FilePath "$scratch\OneClash.exe" -ArgumentList '--check-startup' -Wait -WindowStyle Hidden -WorkingDirectory $scratch -PassThru
        if($p.ExitCode -ne 28){throw 'Unpacked host must reject missing WPF components'}
        if($Test -or $FullCheck){Add-Content -LiteralPath $report -Value 'PASS compatibility package rejects missing GUI files, headless engine OK'}
        # Remove just the temporary files created above and leave any unrecognized files alone.
        foreach($item in $files){
            $path=if($item -eq 'OneClash.exe'){"$scratch\$item"}else{"$unpacked\$item"}
            [IO.File]::Delete($path)
        }
        [IO.File]::Delete("$blocked\.net")
        foreach($d in $unpacked,$blocked,$scratch){[IO.Directory]::Delete($d,$false)}
    }elseif($Test -or $FullCheck){
        Add-Content -LiteralPath $report -Value 'PASS win-arm64-compat ZIP PE architecture and native library checks (not executed on ARM hardware)'
    }
}
