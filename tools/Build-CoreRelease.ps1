#requires -Version 7.2
# Build a new Route4 revision without rebuilding or republishing the client.
# A development run prints the digests to review before the release rebuild.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^v(0|[1-9][0-9]{0,2})(\.(0|[1-9][0-9]{0,2})){2}$')][string]$Tag,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$SourceSha256,
    [Parameter(Mandatory)][ValidateRange(1,2100000000)][int]$Revision,
    [switch]$Release,
    [hashtable]$Approved,
    [string]$DevelopmentBinaries
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
$root=Split-Path -Parent $PSScriptRoot
$ca=Join-Path $root '.cache\android'
$java=Join-Path (Get-ChildItem "$ca\jdk" -Directory|Select-Object -First 1).FullName 'bin\java.exe'
$bt=Join-Path $ca 'sdk\build-tools\android-16'
$android=Join-Path $ca 'sdk\platforms\android-36\android.jar'
$keys=if($Release){Join-Path $env:LOCALAPPDATA 'OneClash-Publisher'}else{Get-OneClashDevelopmentKeys}
$store=Join-Path $keys 'OneClash.p12'
$secret=Join-Path $keys 'android-password.dpapi'
if($Release -and ($DevelopmentBinaries -or !$Approved -or $Approved.Count -ne 5)){throw 'A release must rebuild all five reviewed binaries from source.'}
if(!(Test-Path -LiteralPath $store) -or !(Test-Path -LiteralPath $secret)){throw 'Prepare Android signing keys first.'}
$kind=if($Release){'publish'}else{'development'}
$dest="$root\artifacts\mihomo-r$Revision\$kind"
if(Test-Path -LiteralPath $dest){throw "Refusing to replace $dest"}
function Invoke-CoreTool([string]$Tool,[string[]]$Arguments){
    & $Tool @Arguments
    if($LASTEXITCODE){throw "Core packaging failed at $([IO.Path]::GetFileName($Tool))"}
}
function Read-CoreDigest([string]$Path){(Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()}
$stage=New-OneClashBuildStage
try{
    $out=[IO.Directory]::CreateDirectory("$stage\out").FullName
    $targets='win-x64','win-arm64','arm64-v8a','armeabi-v7a','x86_64'
    $hashes=[ordered]@{}
    $files=[ordered]@{}
    $prefix="OneClash-Mihomo-r$Revision"
    $source="mihomo-$Tag-source.zip"
    foreach($target in $targets){
        if($DevelopmentBinaries){
            [IO.File]::Copy((Join-Path $DevelopmentBinaries $target),"$stage\$target")
        }else{
            & "$PSScriptRoot\Build-Mihomo.ps1" -Target $target -UpstreamTag $Tag -UpstreamSha256 $SourceSha256 -CoreOutput "$stage\$target" -Revision $Revision -Check:($target -eq 'win-x64')
        }
        $hashes[$target]=Read-CoreDigest "$stage\$target"
        if($Release -and $hashes[$target] -ne $Approved[$target]){throw "Unreviewed binary: $target"}
    }
    if((Read-CoreDigest "$root\artifacts\$source") -ne $SourceSha256){throw 'Invalid source digest'}
    $hashes | ConvertTo-Json
    foreach($rid in 'win-x64','win-arm64'){
        $name="$prefix-$rid.zip"
        $zip=[IO.Compression.ZipFile]::Open("$out\$name",'Create')
        try{
            $entry=$zip.CreateEntry('mihomo.exe')
            $entry.LastWriteTime=[DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
            $inputFile=[IO.File]::OpenRead("$stage\$rid")
            try{
                $outputFile=$entry.Open()
                try{$inputFile.CopyTo($outputFile)}finally{$outputFile.Dispose()}
            }finally{$inputFile.Dispose()}
        }finally{$zip.Dispose()}
        $files[$rid]=[ordered]@{name=$name;size=([IO.FileInfo]"$out\$name").Length;sha256=(Read-CoreDigest "$out\$name");length=([IO.FileInfo]"$stage\$rid").Length}
    }
    Invoke-CoreTool "$bt\aapt2.exe" @('link','-I',$android,'--manifest',"$root\android\core\AndroidManifest.xml",
        '--version-code',"$Revision",'--version-name',$Tag.Substring(1),'--min-sdk-version','28','--target-sdk-version','36','-o',"$stage\base.apk")
    $zip=[IO.Compression.ZipFile]::Open("$stage\base.apk",'Update')
    try{
        foreach($abi in 'arm64-v8a','armeabi-v7a','x86_64'){
            $entry=[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,"$stage\$abi","lib/$abi/libmihomo.so")
            $entry.LastWriteTime=[DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
        }
    }finally{$zip.Dispose()}
    Invoke-CoreTool "$bt\zipalign.exe" @('-P','16','-f','4',"$stage\base.apk","$stage\aligned.apk")
    $name="$prefix-android.apk"
    $apk="$out\$name"
    $jar="$bt\lib\apksigner.jar"
    $env:OC_APKSIGN=[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($secret),$null,'CurrentUser'))
    try{
        Invoke-CoreTool $java @('-jar',$jar,'sign','--ks',$store,'--ks-key-alias','oneclash','--ks-pass','env:OC_APKSIGN',
            '--key-pass','env:OC_APKSIGN','--v4-signing-enabled','false','--out',$apk,"$stage\aligned.apk")
    }finally{$env:OC_APKSIGN=$null}
    $check=Invoke-CoreTool $java @('-jar',$jar,'verify','--verbose','--print-certs',$apk)
    $cert=[regex]::Match(($check -join ' '),'certificate SHA-256 digest: ([0-9a-fA-F]{64})').Groups[1].Value
    if(!$cert -or ($Release -and $cert -ne '9b61162d659a3110f9039d02af8b30d345ee44719f9aad26b66bee0b5d928f5f')){throw 'Unexpected APK certificate'}
    Invoke-CoreTool "$bt\zipalign.exe" @('-c','-P','16','4',$apk)
    $badging=Invoke-CoreTool "$bt\aapt2.exe" @('dump','badging',$apk)
    if(!$badging[0].Contains("name='app.oneclash.mihomo' versionCode='$Revision' versionName='$($Tag.Substring(1))'") -or
       ($badging -match '^uses-permission')){throw 'Unexpected component manifest'}
    $zip=[IO.Compression.ZipFile]::OpenRead($apk)
    try{
        if($zip.Entries.FullName -match '\.dex$' -or @($zip.Entries.FullName -match '^lib/').Count -ne 3){throw 'Unexpected component payload'}
        foreach($abi in 'arm64-v8a','armeabi-v7a','x86_64'){
            $stream=$zip.GetEntry("lib/$abi/libmihomo.so").Open()
            try{if((Get-FileHash -InputStream $stream).Hash -ne $hashes[$abi]){throw "Invalid library $abi"}}finally{$stream.Dispose()}
        }
    }finally{$zip.Dispose()}
    $files.android=[ordered]@{name=$name;size=([IO.FileInfo]$apk).Length;sha256=(Read-CoreDigest $apk);certificate=$cert}
    $info=[ordered]@{kind='OneClash.Mihomo.Route4.v1';revision=$Revision;tag=$Tag;source=$SourceSha256.ToLowerInvariant();binaries=$hashes;files=$files}
    $payload=[Text.Encoding]::UTF8.GetBytes(($info|ConvertTo-Json -Depth 6 -Compress))
    $rsa=[Security.Cryptography.RSA]::Create(3072)
    $pk=$null
    try{
        if($Release){
            $pk=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes("$keys\feed-key.dpapi"),$null,'CurrentUser')
            $read=0
            $rsa.ImportPkcs8PrivateKey($pk,[ref]$read)
            if($read -ne $pk.Length -or $rsa.KeySize -lt 3072 -or
               [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()) -cne [IO.File]::ReadAllText("$root\vendor\update-key.txt").Trim()){throw 'Feed identity mismatch'}
        }else{
            # Ephemeral, public test fixture. A production client will reject it.
            [IO.File]::WriteAllText("$out\test-public.txt",[Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()))
        }
        $algorithm=[Security.Cryptography.HashAlgorithmName]::SHA256
        $padding=[Security.Cryptography.RSASignaturePadding]::Pkcs1
        $sig=$rsa.SignData($payload,$algorithm,$padding)
        if(!$rsa.VerifyData($payload,$sig,$algorithm,$padding)){throw 'Core manifest verification failed'}
    }finally{
        if($null -ne $pk){[Array]::Clear($pk,0,$pk.Length)}
        $rsa.Dispose()
    }
    $wrapper=[ordered]@{payload=[Convert]::ToBase64String($payload);signature=[Convert]::ToBase64String($sig)}
    [IO.File]::WriteAllText("$out\mihomo.json",($wrapper|ConvertTo-Json -Compress))
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
    [IO.Directory]::Move($out,$dest)
    Get-ChildItem $dest | Select-Object Name,Length
}finally{Remove-OneClashBuildStage $stage}
