#requires -Version 7.2
# Rebuild the exact upstream v1.19.36 source with a minimal Android FD adaptation.
# The replacement is supplied as a Go overlay, the upstream source tree is read-only.
[CmdletBinding()]
param(
    [ValidateSet('arm64-v8a','armeabi-v7a','x86_64')][string]$Abi,
    [switch]$BootstrapSdk
)
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
$ca=Join-Path $project '.cache\android'
$version='1.19.36'
$source=Join-Path $project "artifacts\mihomo-v$version-source.zip"
$module=Join-Path $ca "mihomo-$version"
$binary=Join-Path $ca "core-$version-$Abi"
$toolchain=Join-Path $ca 'ndk\android-ndk-r30\toolchains\llvm\prebuilt\windows-x86_64\bin'
$goZip=Join-Path $ca 'go.zip'
$spec=@{
    'arm64-v8a'=@('arm64','aarch64-linux-android28')
    'armeabi-v7a'=@('arm','armv7a-linux-androideabi28')
    'x86_64'=@('amd64','x86_64-linux-android28')
}[$Abi]
function Get-MobileCoreAsset([string]$uri,[string]$file,[string]$digest){
    if(!(Test-Path -LiteralPath $file)){
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        & curl.exe -fLsS --retry 4 --proto '=https' --proto-redir '=https' --output "$file.part" $uri
        if($LASTEXITCODE -or (Get-FileHash -LiteralPath "$file.part").Hash -ne $digest){throw "Unable to verify $file"}
        [IO.File]::Move("$file.part",$file)
    }
    if((Get-FileHash -LiteralPath $file).Hash -ne $digest){throw "Unexpected SHA-256 for $file"}
}
if($BootstrapSdk){
    Get-MobileCoreAsset 'https://go.dev/dl/go1.26.12.windows-amd64.zip' $goZip '9c7ccefaccc9865cc5493fb02f6eddc053d45acbc6e86f30ab6c400613d7fcf4'
    if(!(Test-Path -LiteralPath "$ca\go\bin\go.exe")){[IO.Compression.ZipFile]::ExtractToDirectory($goZip,$ca)}
}
if(!(Test-Path -LiteralPath "$ca\go\bin\go.exe")){throw 'Run Build-Android.ps1 -BootstrapSdk first.'}
Get-MobileCoreAsset "https://codeload.github.com/MetaCubeX/mihomo/zip/refs/tags/v$version" $source 'fad45cd58fb5f1633daada332d7441a2f8235f7ae0183261ca80acadd2297f1c'
if(!(Test-Path -LiteralPath "$module\main.go")){[IO.Compression.ZipFile]::ExtractToDirectory($source,$ca)}
$target=Join-Path $module 'listener\sing_tun\server_android.go'
$original=[IO.File]::ReadAllText($target)
$anchor='func (l *Listener) buildAndroidRules(tunOptions *tun.Options) error {'
$replacement=@'
func (l *Listener) buildAndroidRules(tunOptions *tun.Options) error {
    // OneClash modification, 2026-12-28. VpnService has already established
    // the device and excluded the client UID. No root package list is needed.
    if tunOptions.FileDescriptor > 0 && !tunOptions.AutoRoute {
        return nil
    }
'@
if(!$original.Contains($anchor)){throw 'Unexpected Mihomo Android source'}
$changed=Join-Path $ca "oneclash-$Abi.go"
[IO.File]::WriteAllText($changed,$original.Replace($anchor,$replacement))
$overlay=Join-Path $ca "overlay-$Abi.json"
[IO.File]::WriteAllText($overlay,(@{Replace=@{$target=$changed}}|ConvertTo-Json -Compress))
$envs=@{GOROOT="$ca\go";GOPATH="$ca\go-path";GOCACHE="$ca\go-cache";GOTOOLCHAIN='local';GOENV='off';
    GOOS='android';GOARCH=$spec[0];GOARM='7';CGO_ENABLED='1';GOPROXY='https://proxy.golang.org';GOSUMDB='sum.golang.org';
    GOFLAGS='-mod=readonly';CC='"'+$toolchain+'\clang.exe" --target='+$spec[1];PATH="$ca\go\bin;$env:PATH"}
$prior=@{}
Push-Location -LiteralPath $module
try{
    foreach($k in $envs.Keys){$prior[$k]=[Environment]::GetEnvironmentVariable($k);[Environment]::SetEnvironmentVariable($k,$envs[$k])}
    $ld="-X github.com/metacubex/mihomo/constant.Version=v$version -X github.com/metacubex/mihomo/constant.BuildTime=OneClash-Android -w -s -buildid= -extldflags=-Wl,-z,max-page-size=16384"
    & "$ca\go\bin\go.exe" build -p 6 -buildvcs=false -trimpath -overlay $overlay -tags with_gvisor -ldflags $ld -o $binary .
    if($LASTEXITCODE -ne 0){throw "Mihomo build failed for $Abi"}
    "Mihomo v$version · $Abi · $((Get-FileHash -LiteralPath $binary).Hash)"
}finally{
    Pop-Location
    foreach($k in $prior.Keys){[Environment]::SetEnvironmentVariable($k,$prior[$k])}
}
