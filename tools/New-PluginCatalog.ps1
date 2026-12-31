#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Current,
    [string]$Recovery,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$Development,
    [switch]$Sign
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($Development -and $Sign){throw 'Development packages cannot be signed into a release catalog.'}
$project=Split-Path -Parent $PSScriptRoot
$android="$project\.cache\android"
$bt="$android\sdk\build-tools\android-16"
$java=Join-Path (Get-ChildItem "$android\jdk" -Directory|Select-Object -First 1).FullName 'bin\java.exe'
$registry=Get-Content "$project\vendor\android-plugins.json" -Raw|ConvertFrom-Json -AsHashtable
$engine='xray'
$pkg="app.oneclash.core.$engine"
if($Development){$pkg+='.dev'}
function Read-PluginAsset([string]$Path){
    $file=Get-Item -Force -LiteralPath $Path
    if($file.PSIsContainer -or $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or $file.Length -gt 192000000){throw 'Invalid input file'}
    $guard=[IO.File]::Open($file.FullName,'Open','Read','Read')
    try{
        $certs=& $java -jar "$bt\lib\apksigner.jar" verify --print-certs $file.FullName
        if($LASTEXITCODE){throw 'The APK has no valid signature.'}
        $signers=[regex]::Matches(($certs -join ' '),'certificate SHA-256 digest: ([0-9a-fA-F]{64})')
        if($signers.Count -ne 1){throw 'Exactly one signer required.'}
        $cert=$signers[0].Groups[1].Value.ToLowerInvariant()
        $prod=$cert -ceq '9b61162d659a3110f9039d02af8b30d345ee44719f9aad26b66bee0b5d928f5f'
        if($prod -eq [bool]$Development){throw 'Package certificate is not valid for this channel.'}
        $info=& "$bt\aapt2.exe" dump badging $file.FullName
        if($LASTEXITCODE -or $info[0] -cnotmatch "^package: name='([^']+)' versionCode='([0-9]+)' versionName='([^']+)'"){throw 'APK identity unavailable.'}
        $tag=$Matches[3];$code=[long]$Matches[2];$identity=$Matches[1]
        if($identity -cne $pkg -or $code -lt 1 -or $code -gt 2100000000 -or $info -cnotcontains "minSdkVersion:'28'"){throw 'Unexpected Android identity or SDK.'}
        $asset="OneClash-core-$engine-$code.apk"
        if(!$Development -and $file.Name -cne $asset){throw "Expected $asset"}
        $pins=$registry[$engine][$tag]
        if(!$pins){throw 'Unknown upstream release.'}
        $z=[IO.Compression.ZipArchive]::new($guard,[IO.Compression.ZipArchiveMode]::Read,$true)
        try{
            $libs=@($z.Entries|Where-Object FullName -CLike 'lib/*')
            if($libs.Count -ne $pins.Count){throw 'Unexpected native library count.'}
            $abis=[ordered]@{}
            $archives=[ordered]@{}
            foreach($abi in $pins.Keys){
                $entry=$z.GetEntry("lib/$abi/libxray.so")
                if(!$entry -or $entry.Length -gt 256000000){throw 'Invalid ABI payload.'}
                $stream=$entry.Open()
                try{$sha=(Get-FileHash -InputStream $stream).Hash.ToLowerInvariant()}finally{$stream.Dispose()}
                if($sha -ne $pins[$abi].binary){throw 'Unknown native binary.'}
                $abis[$abi]=$sha
                $archives[$abi]=$pins[$abi].archive
            }
        }finally{$z.Dispose()}
        $guard.Position=0
        [ordered]@{file=$asset;tag=$tag;code=$code;bytes=$file.Length;sha256=(Get-FileHash -InputStream $guard).Hash.ToLowerInvariant();
            certificate=$cert;minSdk=28;minIpc=1;maxIpc=1;abis=$abis;upstream='XTLS/Xray-core';archives=$archives}
    }finally{$guard.Dispose()}
}
$payload=[ordered]@{schema=1;engine=$engine;package=$pkg;current=Read-PluginAsset $Current}
if($Recovery){
    $payload.recovery=Read-PluginAsset $Recovery
    if($payload.recovery.code -le $payload.current.code -or $payload.recovery.tag -ceq $payload.current.tag -or
       $payload.recovery.certificate -cne $payload.current.certificate){throw 'Recovery must carry a different engine, higher code and same signer.'}
}
$out=[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory)).FullName
if((Get-Item -LiteralPath $out -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){throw 'Output must not be linked.'}
$bytes=[Text.Encoding]::UTF8.GetBytes(($payload|ConvertTo-Json -Depth 8 -Compress))
$name="OneClash-core-$engine.unsigned.json"
if($Sign){
    $rsa=[Security.Cryptography.RSA]::Create()
    $pk=$null
    try{
        $priv=Join-Path $env:LOCALAPPDATA 'OneClash-Publisher\feed-key.dpapi'
        $pk=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($priv),$null,'CurrentUser')
        $read=0
        $rsa.ImportPkcs8PrivateKey($pk,[ref]$read)
        if($read -ne $pk.Length -or $rsa.KeySize -lt 3072 -or
           [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()) -cne [IO.File]::ReadAllText("$project\vendor\update-key.txt").Trim()){
            throw 'Catalog signing identity mismatch.'
        }
        $h=[Security.Cryptography.HashAlgorithmName]::SHA256
        $padding=[Security.Cryptography.RSASignaturePadding]::Pkcs1
        $signature=$rsa.SignData($bytes,$h,$padding)
        if(!$rsa.VerifyData($bytes,$signature,$h,$padding)){throw 'Catalog verification failed.'}
        $envelope=[ordered]@{payload=[Convert]::ToBase64String($bytes);signature=[Convert]::ToBase64String($signature)}
        $bytes=[Text.Encoding]::UTF8.GetBytes(($envelope|ConvertTo-Json -Compress))
        $name="OneClash-core-$engine.json"
    }finally{if($pk){[Array]::Clear($pk,0,$pk.Length)};$rsa.Dispose()}
}
if($bytes.Length -gt 65536){throw 'Catalog too large.'}
$output=[IO.File]::Open((Join-Path $out $name),'CreateNew','Write','None')
try{$output.Write($bytes,0,$bytes.Length)}finally{$output.Dispose()}
Write-Output "$name $pkg $($payload.current.code)"
