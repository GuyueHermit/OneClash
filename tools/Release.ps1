#requires -Version 7.2
# Local publishing step. No network access and no credentials are written to the distribution.
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateLength(1,4096)][string]$Notes,[switch]$LegacyWindows)

Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$version=([xml](Get-Content -LiteralPath "$root\src\OneClash.csproj" -Raw)).Project.PropertyGroup.Version
if($version -notmatch '^\d+\.\d+\.\d+$'){throw 'Expected major.minor.patch version'}
$dir=Join-Path $root "artifacts\$version"
$dest=Join-Path $dir 'publish'
$keys=Join-Path $env:LOCALAPPDATA 'OneClash-Publisher'
$priv=Join-Path $keys 'feed-key.dpapi'
if(!(Test-Path -LiteralPath $priv)){throw 'No publishing identity available for this user.'}
$public=[IO.File]::ReadAllText("$root\vendor\update-key.txt").Trim()
$prefix="OneClash-$version-"
$files=[ordered]@{}
foreach($rid in 'win-x64','win-arm64'){
    $setup=$prefix+$rid+'-setup.exe'
    $path=Join-Path $dir $setup
    $files[$setup]=$path
    # OneVPN and clients from 1.2.5 on use the setup names. Keep 1.3.5
    # available as a bridge for the original portable update formats.
    if($LegacyWindows){
        $files[$prefix+$rid+'-standalone.exe']=$path
        if($rid -eq 'win-x64'){$files[$prefix+$rid+'.exe']=$path}
        $archive=$prefix+$rid+'-compat.zip'
        $files[$archive]=Join-Path $dir $archive
    }
}
foreach($abi in 'arm64-v8a','armeabi-v7a','x86_64','universal'){
    $name=$prefix+"android-$abi.apk"
    $files[$name]="$dir\android\$name"
}
$artifacts=[ordered]@{}
$artifacts[$prefix+'source.zip']="$dir\OneClash-$version-source.zip"
$upstream='mihomo-v1.19.36-source.zip'
$artifacts[$upstream]="$dir\$upstream"
if((Get-FileHash -LiteralPath $artifacts[$upstream]).Hash -ne 'fad45cd58fb5f1633daada332d7441a2f8235f7ae0183261ca80acadd2297f1c'){
    throw 'Unexpected upstream source archive.'
}
$artifacts['THIRD-PARTY.md']="$root\THIRD-PARTY.md"
$notices=[IO.File]::ReadAllLines($artifacts['THIRD-PARTY.md'])
function Test-OneClashEngineDigest([string]$label,[IO.Stream]$stream){
    $digest=(Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
    $rows=@($notices | Where-Object { $_.StartsWith("| $label 内核 | ") })
    if($rows.Count -ne 1 -or $rows[0] -notmatch $digest){throw "Incorrect published core digest for $label"}
}
function Test-OneClashBundledCore([string]$label,[IO.Compression.ZipArchive]$archive,[string]$path){
    $entries=@($archive.Entries | Where-Object FullName -CEQ $path)
    if($entries.Count -ne 1){throw "Unexpected number of $path entries for $label"}
    $stream=$entries[0].Open()
    try{Test-OneClashEngineDigest $label $stream}finally{$stream.Dispose()}
}
foreach($arch in 'x64','arm64'){
    $compressed=[IO.File]::OpenRead("$root\.cache\mihomo\win-$arch.br")
    try{
        $label=if($arch -eq 'x64'){'Windows x64'}else{'Windows ARM64'}
        $reader=[IO.Compression.BrotliStream]::new($compressed,[IO.Compression.CompressionMode]::Decompress)
        try{Test-OneClashEngineDigest $label $reader}finally{$reader.Dispose()}
    }finally{$compressed.Dispose()}
}
$artifacts['OneClash-Check.cmd']=Join-Path $dir 'OneClash-Check.cmd'
$manifest='OneClash-update.json'
$summary='SHA256SUMS.txt'
$allowed=@($files.Keys)+@($artifacts.Keys)+@($manifest,$summary)
[void][IO.Directory]::CreateDirectory($dest)
foreach($existing in (Get-ChildItem -LiteralPath $dest -Force)){
    if($existing.Name -cnotin $allowed -or $existing.PSIsContainer -or $existing.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){
        throw "Refusing to mix a release with other files: $($existing.Name)"
    }
}
$android=Join-Path $root '.cache\android'
$bt=Join-Path $android 'sdk\build-tools\android-16'
$java=Join-Path (Get-ChildItem "$android\jdk" -Directory|Select-Object -First 1).FullName 'bin\java.exe'
$certificate=''
$metadata=foreach($entry in $files.GetEnumerator()){
    $path=$entry.Value
    if($entry.Key.EndsWith('.exe')){
        $details=[Diagnostics.FileVersionInfo]::GetVersionInfo($path)
        if($details.ProductName -ne 'OneClash' -or $details.FileVersion -ne "$version.0"){throw "Wrong version in $path"}
        $arch=if($entry.Key.Contains('arm64')){'ARM64'}else{'x64'}
        if($details.FileDescription -cne "OneClash · Windows $arch 安装程序" -or
            (Get-Item -LiteralPath $path).Length -gt 200MB){throw "Unexpected installer variant or size: $path"}
    }elseif($entry.Key.EndsWith('-compat.zip')){
        $rid=if($entry.Key.Contains('arm64')){'win-arm64'}else{'win-x64'}
        $verify=[IO.Compression.ZipFile]::OpenRead($path)
        try{
            $expected=@('OneClash.exe','PenImc_cor3.dll','PresentationNative_cor3.dll','vcruntime140_cor3.dll','wpfgfx_cor3.dll')
            if($rid -eq 'win-x64'){$expected+='D3DCompiler_47_cor3.dll'}
            if(Compare-Object $expected @($verify.Entries.FullName) -CaseSensitive){throw "Unexpected entries in $path"}
            $pins=[IO.File]::ReadAllText("$root\src\Engine\FolderBundle.cs")
            foreach($item in $verify.Entries){
                $stream=$item.Open()
                try{$hash=(Get-FileHash -InputStream $stream).Hash}finally{$stream.Dispose()}
                if($item.Name -ceq 'OneClash.exe'){
                    if($hash -ne (Get-FileHash -LiteralPath $files[$prefix+$rid+'-setup.exe']).Hash){throw 'Unexpected setup inside legacy ZIP'}
                }elseif(!$pins.Contains('["'+$item.Name+'"]="'+$hash+'"')){throw 'Legacy runtime mismatch'}
            }
        }finally{$verify.Dispose()}
    }else{
        $result=& $java -jar "$bt\lib\apksigner.jar" verify --print-certs $path
        if($LASTEXITCODE){throw "Unverified APK: $path"}
        $cert=[regex]::Match(($result -join ' '),'certificate SHA-256 digest: ([0-9a-fA-F]{64})').Groups[1].Value
        if(!$cert -or ($certificate -and $certificate -ne $cert)){throw 'The APKs must have one signing identity.'}
        $certificate=$cert
        $badging=& "$bt\aapt2.exe" dump badging $path
        if($LASTEXITCODE -or !$badging[0].Contains("name='app.oneclash'") -or !$badging[0].Contains("versionName='$version'")){
            throw "Unexpected application or version: $path"
        }
        $libs=($badging | Where-Object {$_ -like 'native-code:*'}) -join ' '
        $archive=[IO.Compression.ZipFile]::OpenRead($path)
        try{
            foreach($abi in 'arm64-v8a','armeabi-v7a','x86_64'){
                $included=$entry.Key.EndsWith('-universal.apk') -or $entry.Key.EndsWith("-$abi.apk")
                if($libs.Contains("'$abi'") -ne $included){throw "Unexpected ABI in $path"}
                if($included){Test-OneClashBundledCore "Android $abi" $archive "lib/$abi/libmihomo.so"}
            }
        }finally{$archive.Dispose()}
    }
    $out=Join-Path $dest $entry.Key
    [IO.File]::Copy($path,$out,$true)
    [ordered]@{name=$entry.Key;size=([IO.FileInfo]$out).Length;sha256=(Get-FileHash -LiteralPath $out).Hash.ToLowerInvariant()}
}
if($certificate -ne '9b61162d659a3110f9039d02af8b30d345ee44719f9aad26b66bee0b5d928f5f'){
    throw 'Unexpected APK certificate. Verify the publisher identity.'
}
"APK signing certificate SHA-256 $certificate"
$cmd=[IO.File]::ReadAllText("$root\tools\OneClash-Check.cmd").Replace([string][char]13,'')
$lookup=foreach($entry in $metadata){
    if($entry.name.EndsWith('.exe')){"'$($entry.name)'='$($entry.sha256)'"}
}
$cmd=$cmd.Replace('$known=@{',('$known=@{'+($lookup -join ';')+';'))
if($cmd.Length -gt 7900){throw 'Diagnostic command length would exceed cmd.exe limit'}
[IO.File]::WriteAllText($artifacts['OneClash-Check.cmd'],$cmd.Replace([string][char]10,([string][char]13+[char]10)))
$feed=[ordered]@{version=$version;notes=$Notes;files=@($metadata)}
$payload=[Text.Encoding]::UTF8.GetBytes(($feed | ConvertTo-Json -Depth 6 -Compress))
$rsa=[Security.Cryptography.RSA]::Create()
$pk=$null
try{
    $pk=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($priv),$null,'CurrentUser')
    $read=0
    $rsa.ImportPkcs8PrivateKey($pk,[ref]$read)
    if($read -ne $pk.Length -or $rsa.KeySize -lt 3072 -or [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()) -cne $public){
        throw 'The signing identity does not match the embedded application key.'
    }
    $hash=[Security.Cryptography.HashAlgorithmName]::SHA256
    $padding=[Security.Cryptography.RSASignaturePadding]::Pkcs1
    $signature=$rsa.SignData($payload,$hash,$padding)
    if(!$rsa.VerifyData($payload,$signature,$hash,$padding)){throw 'Signature verification failed.'}
}finally{
    if($null -ne $pk){[Array]::Clear($pk,0,$pk.Length)}
    $rsa.Dispose()
}
$envelope=[ordered]@{payload=[Convert]::ToBase64String($payload);signature=[Convert]::ToBase64String($signature)}
[IO.File]::WriteAllText((Join-Path $dest $manifest),($envelope|ConvertTo-Json -Compress))
foreach($entry in $artifacts.GetEnumerator()){[IO.File]::Copy($entry.Value,(Join-Path $dest $entry.Key),$true)}
$lines=foreach($name in ($allowed | Sort-Object)){
    if($name -eq $summary){continue}
    $digest=(Get-FileHash -LiteralPath (Join-Path $dest $name)).Hash.ToLowerInvariant()
    "$digest  $name"
}
[IO.File]::WriteAllText((Join-Path $dest $summary),($lines -join [char]10)+[char]10)
$lines
& (Join-Path $PSScriptRoot 'Measure-Release.ps1') -Directory $dest
