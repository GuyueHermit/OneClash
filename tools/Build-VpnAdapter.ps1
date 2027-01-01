#requires -Version 7.2
# VpnService socket adapter. The official executable never enters this build.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('arm64-v8a','armeabi-v7a','x86_64')][string]$Target,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
$cache=Join-Path $project '.cache\mihomo'
$go=Join-Path $cache 'go\bin\go.exe'
$cc=Join-Path $project '.cache\android\ndk\android-ndk-r30\toolchains\llvm\prebuilt\windows-x86_64\bin\clang.exe'
if(!(Test-Path -LiteralPath $go) -or !(Test-Path -LiteralPath $cc)){throw 'Prepare the pinned Go and Android toolchains with -BootstrapSdk.'}
$spec=@{
    'arm64-v8a'=@('arm64','aarch64-linux-android28')
    'armeabi-v7a'=@('arm','armv7a-linux-androideabi28')
    'x86_64'=@('amd64','x86_64-linux-android28')
}[$Target]
$vars=@{
    GOROOT="$cache\go"; GOPATH="$cache\go-path"; GOCACHE="$cache\go-cache"; GOTOOLCHAIN='local'; GOENV='off'; GOWORK='off'
    GOOS='android'; GOARCH=$spec[0]; GOAMD64='v1'; GOARM64='v8.0'; GOARM='7'; GOEXPERIMENT=''; CGO_ENABLED='1'
    GOPROXY='https://proxy.golang.org'; GONOPROXY=''; GONOSUMDB=''; GOSUMDB='sum.golang.org'; GOFLAGS=''; GOPRIVATE=''
    PATH="$cache\go\bin;$env:PATH"; CC='"'+$cc+'" --target='+$spec[1]
}
$prior=@{}
Push-Location -LiteralPath "$project\android\vpn"
try{
    foreach($key in $vars.Keys){$prior[$key]=[Environment]::GetEnvironmentVariable($key);[Environment]::SetEnvironmentVariable($key,$vars[$key])}
    & $go build -p 6 -mod=readonly -trimpath -buildvcs=false -tags with_gvisor -ldflags '-w -s -buildid= -extldflags=-Wl,-z,max-page-size=16384' -o $Output .
    if($LASTEXITCODE){throw "Android VPN adapter build failed for $Target"}
}finally{
    Pop-Location
    foreach($key in $prior.Keys){[Environment]::SetEnvironmentVariable($key,$prior[$key])}
}
