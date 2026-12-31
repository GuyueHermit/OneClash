#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Cache,
    [switch]$DesktopOnly,
    [switch]$Latest
)
# Run in a non-elevated x64 checkout after Build.ps1 -Test. Do not sign or
# publish anything here. An incomplete acceptance run is a nonzero result.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$project=Split-Path -Parent $PSScriptRoot
$tests="$project\tests\bin\Release\net10.0-windows\OneClash.Tests.exe"
if(!(Test-Path -LiteralPath $tests)){throw 'Build the Windows test driver first.'}
if([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64'){throw 'Windows x64 runtime needed. ARM64 not verified.'}
if(([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
    throw 'Use an ordinary desktop account.'
}
if(Test-Path "$project\.cache\dotnet\dotnet.exe"){$env:DOTNET_ROOT="$project\.cache\dotnet"}
$out=[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory)).FullName
if(!$Cache){$Cache=Join-Path $out 'archives'}
$Cache=[IO.Path]::GetFullPath($Cache)
$manifest=[IO.File]::ReadAllText("$project\vendor\engines.json")|ConvertFrom-Json
function Get-VerifiedAsset([string]$Folder,[string]$Source,[string]$Name,[string]$Expected){
    $target=Join-Path $Folder $Name
    if(!(Test-Path -LiteralPath $target)){
        $part=$target+'.'+[guid]::NewGuid().ToString('N')+'.part'
        try{
            & curl.exe -fsSL --retry 2 --max-filesize 128000000 --proto '=https' --proto-redir '=https' --output $part "$Source/$Name"
            if($LASTEXITCODE -or (Get-FileHash -LiteralPath $part).Hash -ne $Expected){throw "Download verification failed $Name"}
            [IO.File]::Move($part,$target)
        }finally{if([IO.File]::Exists($part)){[IO.File]::Delete($part)}}
    }
    if((Get-FileHash -LiteralPath $target).Hash -ne $Expected){throw "Invalid cache file $Name"}
}
foreach($pin in $manifest|Where-Object Arch -eq 'x64'){
    $tag=$pin.Tag
    if($tag -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+(\+[0-9]+)?$'){throw 'Bad engine tag'}
    $extra=''
    switch($pin.Id){
        'mihomo' {$repo='MetaCubeX/mihomo';$name="mihomo-windows-amd64-v1-$tag.zip"}
        'concord' {$repo='concord-net/concord';$name="concord-$($tag.Replace('+','.'))-x86_64-pc-windows-msvc.zip";$extra='SHA256SUMS'}
        'singbox' {$repo='SagerNet/sing-box';$name="sing-box-$($tag.Substring(1))-windows-amd64.zip"}
        'xray' {$repo='XTLS/Xray-core';$name='Xray-windows-64.zip';$extra=$name+'.dgst'}
        default {throw 'Untrusted source'}
    }
    $folder=[IO.Directory]::CreateDirectory((Join-Path $Cache "$($pin.Id)-$tag")).FullName
    $url="https://github.com/$repo/releases/download/$([uri]::EscapeDataString($tag))"
    Get-VerifiedAsset $folder $url $name $pin.Sha256
    if($extra){Get-VerifiedAsset $folder $url $extra $pin.Checksum}
}
$hostDll=Join-Path (Split-Path $tests) 'OneClash.dll'
$before=(Get-FileHash -LiteralPath $hostDll).Hash
$watch=[Diagnostics.Stopwatch]::StartNew()
$records=@(& $tests --engine-matrix $Cache)
if($LASTEXITCODE -ne 0){throw "Desktop loopback matrix failed with exit $LASTEXITCODE"}
$seconds=$watch.Elapsed.TotalSeconds
$after=(Get-FileHash -LiteralPath $hostDll).Hash
if($before -ne $after){throw 'The test host changed during the run.'}
$evidence=@($records | Where-Object {$_ -match '^\{"id":'} | ForEach-Object {$_|ConvertFrom-Json})
if(!$evidence.Count -or $records[-1] -notmatch '^PASS .*wrong=0$'){throw 'Incomplete desktop evidence'}
$report=[ordered]@{version='2.0.0';scope='Windows x64 user process, TCP loopback only';hostBefore=$before;hostAfter=$after;
    duration=$seconds;result=$records[-1];requests=$evidence;service='not tested';android='not tested'}
[IO.File]::WriteAllText("$out\desktop.json",($report|ConvertTo-Json -Depth 8))
Set-Content -LiteralPath "$out\desktop.md" -Encoding utf8 -Value @('# Windows x64 · 本地端口','',$records[-1],'',
    "宿主 DLL 前后 SHA-256 均为 $before",'','此项不覆盖系统代理、实体 TUN、Android 或完整订阅。')
$records[-1]
if($Latest){
    & $tests --latest-engines
    if($LASTEXITCODE){throw 'Upstream compatibility failed.'}
}
if(!$DesktopOnly){
    & $tests --profile-matrix $Cache $out
    if($LASTEXITCODE){throw "S06 incomplete. See $out\profiles.md and profiles.json when present."}
    Write-Output 'Desktop scope only. Windows service and Android evidence are separate.'
}
