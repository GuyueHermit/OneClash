#requires -Version 7.2
# Only the factory image is pinned. Installed updates are verified independently.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('win-x64','win-arm64','arm64-v8a','armeabi-v7a','x86_64')][string]$Target,
    [switch]$BootstrapSdk,
    [switch]$Check,
    [switch]$Offline,
    [switch]$PreviousFactory,
    [string]$Inputs=$env:ONECLASH_CORE_INPUTS
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
$project=Split-Path -Parent $PSScriptRoot
$cache=Join-Path $project '.cache\mihomo'
if($PreviousFactory -and $Target -ne 'x86_64'){throw 'Historical Android test fixture requires x86_64'}
$factory=if($PreviousFactory){'tests\fixtures\previous.json'}else{'vendor\mihomo.json'}
$pin=Get-Content -LiteralPath "$project\$factory" -Raw | ConvertFrom-Json
$tag=$pin.Tag
if($tag -cnotmatch '^v\d+\.\d+\.\d+$'){throw 'Invalid factory tag'}
$source=Join-Path $project "artifacts\mihomo-$tag-source.zip"
$stage=New-OneClashBuildStage

function Get-OneClashEngineAsset([string]$Uri,[string]$File,[string]$Digest,[long]$Size=0) {
    if($Digest -cnotmatch '^[0-9a-f]{64}$'){throw 'Missing SHA-256'}
    $needed=!(Test-Path -LiteralPath $File)
    $item=if($needed){Join-Path $stage ([IO.Path]::GetFileName($File))}else{$File}
    if($needed){
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($File))
        $local=if($Inputs){Join-Path $Inputs "mihomo-$tag\$([IO.Path]::GetFileName($File))"}
        if($local -and (Test-Path -LiteralPath $local -PathType Leaf)){
            [IO.File]::Copy($local,$item)
        }elseif($Offline){throw 'Missing fixed archive for offline build.'}
        else{
            & curl.exe -fLsS --retry 3 --proto '=https' --proto-redir '=https' --output $item $Uri
            if($LASTEXITCODE){throw "Unable to obtain $Uri"}
        }
    }
    $info=Get-Item -LiteralPath $item -Force
    if($info.Attributes -band [IO.FileAttributes]::ReparsePoint -or ($Size -and $info.Length -ne $Size) -or
        (Get-FileHash -LiteralPath $item).Hash -ne $Digest){throw "Integrity check failed for $File"}
    if($needed){[IO.File]::Move($item,$File)}
}
function Test-OneClashPackedEngine([string]$File,[string]$Digest){
    if(![IO.File]::Exists($File)){return $false}
    if([IO.File]::GetAttributes($File) -band [IO.FileAttributes]::ReparsePoint){throw 'Linked compressed image'}
    $stream=[IO.File]::OpenRead($File)
    try{
        $reader=[IO.Compression.BrotliStream]::new($stream,[IO.Compression.CompressionMode]::Decompress)
        try{return (Get-FileHash -InputStream $reader -Algorithm SHA256).Hash -eq $Digest}
        finally{$reader.Dispose()}
    }catch [IO.InvalidDataException],[InvalidOperationException]{return $false}
    finally{$stream.Dispose()}
}
try{
    [void][IO.Directory]::CreateDirectory($cache)
    if([IO.File]::GetAttributes($cache) -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected engine cache link'}
    if(!$Offline -and $Target.StartsWith('win-')){
        Get-OneClashEngineAsset "https://codeload.github.com/MetaCubeX/mihomo/zip/refs/tags/$tag" $source $pin.SourceSha256
    }
    if(!$Target.StartsWith('win-')){
        # The package contains the exact bytes from the official GZip release.
        $arch=@{'arm64-v8a'='arm64-v8';'armeabi-v7a'='armv7';'x86_64'='amd64'}[$Target]
        $name="mihomo-android-$arch-$tag.gz"
        $image=$pin.Android.$Target
        if($image.AssetId -le 0 -or $image.Size -le 0 -or $image.Size -gt 96MB){throw 'Invalid Android asset'}
        Get-OneClashEngineAsset "https://github.com/MetaCubeX/mihomo/releases/download/$tag/$name" "$cache\$name" $image.Sha256 $image.Size
        if($BootstrapSdk){
            Get-OneClashEngineAsset 'https://go.dev/dl/go1.26.12.windows-amd64.zip' "$cache\go.zip" '9c7ccefaccc9865cc5493fb02f6eddc053d45acbc6e86f30ab6c400613d7fcf4'
            if(!(Test-Path -LiteralPath "$cache\go\bin\go.exe")){[IO.Compression.ZipFile]::ExtractToDirectory("$cache\go.zip",$cache)}
        }
        $file=Join-Path $stage 'libmihomo.so'
        $stream=[IO.Compression.GZipStream]::new([IO.File]::OpenRead("$cache\$name"),[IO.Compression.CompressionMode]::Decompress)
        try{
            $out=[IO.File]::Create($file)
            try{$stream.CopyTo($out)}finally{$out.Dispose()}
        }finally{$stream.Dispose()}
        if(!$image.Executable -or (Get-FileHash -LiteralPath $file).Hash -ne $image.Executable){throw 'Official Android image digest mismatch'}
        [IO.File]::Move($file,"$cache\core-$tag-$Target",$true)
        "Mihomo $tag official Android $Target SHA-256 $($image.Executable)"
        return
    }
    $arch=$Target.Substring(4)
    $spec=$pin.Windows.$arch
    $platform=if($arch -eq 'x64'){'amd64-v1'}else{'arm64'}
    $name="mihomo-windows-$platform-$tag.zip"
    $packed=Join-Path $cache "$Target.br"
    if(!(Test-OneClashPackedEngine $packed $spec.Executable)){
        $file=Join-Path $stage $name
        $local=if($Inputs){Join-Path $Inputs "mihomo-$tag\$name"}
        if($local -and (Test-Path -LiteralPath $local)){[IO.File]::Copy($local,$file)}
        elseif($Offline){'Offline archive for the selected architecture is missing.';exit 2}
        else {
            & curl.exe -fLsS --retry 3 --proto '=https' --proto-redir '=https' --output $file "https://github.com/MetaCubeX/mihomo/releases/download/$tag/$name"
            if($LASTEXITCODE){throw "Download failed for $name"}
        }
        if((Get-Item -LiteralPath $file).Length -ne $spec.Size -or (Get-FileHash -LiteralPath $file).Hash -ne $spec.Sha256){
            throw "Unexpected official archive $name"
        }
        $zip=[IO.Compression.ZipFile]::OpenRead($file)
        try{
            $e=$zip.Entries[0]
            if($zip.Entries.Count -ne 1 -or $e.FullName -cne "mihomo-windows-$platform.exe" -or
                ($e.ExternalAttributes -band 1024) -or (($e.ExternalAttributes -shr 16) -band 0xf000) -eq 0xa000 -or
                $e.Length -le 0 -or $e.Length -gt 240000000){throw 'Unexpected ZIP layout'}
            $binary=Join-Path $stage 'mihomo.exe'
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e,$binary)
        }finally{$zip.Dispose()}
        if((Get-FileHash -LiteralPath $binary).Hash -ne $spec.Executable){throw 'Invalid executable digest'}
        $inputFile=[IO.File]::OpenRead($binary)
        try {
            $pe=[IO.BinaryReader]::new($inputFile,[Text.Encoding]::ASCII,$true)
            $inputFile.Position=60
            $inputFile.Position=$pe.ReadUInt32()
            $machine=if($arch -eq 'x64'){0x8664}else{0xaa64}
            if($pe.ReadUInt32() -ne 0x4550 -or $pe.ReadUInt16() -ne $machine){throw 'Wrong PE architecture'}
            $pe.Dispose()
            $inputFile.Position=0
            $part=Join-Path $stage "$Target.br"
            $out=[IO.File]::Open($part,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
            try {
                $encoder=[IO.Compression.BrotliStream]::new($out,[IO.Compression.CompressionLevel]::Optimal)
                try{$inputFile.CopyTo($encoder)}finally{$encoder.Dispose()}
            }finally{$out.Dispose()}
        }finally{$inputFile.Dispose()}
        if(!(Test-OneClashPackedEngine $part $spec.Executable)){throw "Invalid packed image for $Target"}
        if($Check -and $arch -eq 'x64'){
            $line=& $binary -v
            if($LASTEXITCODE -or !($line -join ' ').StartsWith("Mihomo Meta $tag windows amd64 ")){throw 'Version mismatch'}
        }
        [IO.File]::Move($part,$packed,$true)
    }
    "Mihomo $tag official $Target SHA-256 $($spec.Executable)"
}finally{Remove-OneClashBuildStage $stage}
