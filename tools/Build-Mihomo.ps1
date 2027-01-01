#requires -Version 7.2
# Build from one pinned upstream archive for Windows and Android. Go overlays
# keep upstream sources intact. See also Build-Guard and Build-Forwarder.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('win-x64','win-arm64','arm64-v8a','armeabi-v7a','x86_64')][string]$Target,
    [switch]$BootstrapSdk,
    [switch]$Check,
    [switch]$TcpControl,
    [string]$CoreOutput,
    [ValidateRange(0,2100000000)][int]$Revision=0,
    [ValidatePattern('^v(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})$')][string]$UpstreamTag,
    [ValidatePattern('^[a-f0-9]{64}$')][string]$UpstreamSha256
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
$project=Split-Path -Parent $PSScriptRoot
$cache=Join-Path $project '.cache\mihomo'
$version='1.19.36'
$sourceDigest='fad45cd58fb5f1633daada332d7441a2f8235f7ae0183261ca80acadd2297f1c'
if($UpstreamTag -or $UpstreamSha256){
    if(!$CoreOutput -or !$UpstreamTag -or !$UpstreamSha256){throw 'Independent builds require a tag, SHA-256 and an empty output path.'}
    $version=$UpstreamTag.Substring(1)
    $sourceDigest=$UpstreamSha256
}
if($Revision -and !$CoreOutput){throw 'Revision requires a separate output.'}
$buildId=if($Revision){"OneClash-Route4-r$Revision"}else{'OneClash-Route4'}
if($CoreOutput){
    $CoreOutput=[IO.Path]::GetFullPath($CoreOutput)
    if($TcpControl -or (Test-Path -LiteralPath $CoreOutput)){throw 'Choose a new core artifact path.'}
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($CoreOutput))
}
$source=Join-Path $project "artifacts\mihomo-v$version-source.zip"
$desktop=$Target.StartsWith('win-')
$spec=@{
    'win-x64'=@('amd64','amd64-v1')
    'win-arm64'=@('arm64','arm64')
    'arm64-v8a'=@('arm64','aarch64-linux-android28')
    'armeabi-v7a'=@('arm','armv7a-linux-androideabi28')
    'x86_64'=@('amd64','x86_64-linux-android28')
}[$Target]

function Get-OneClashEngineAsset([string]$uri,[string]$file,[string]$digest){
    if(!(Test-Path -LiteralPath $file)){
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        $part=Join-Path $stage ([IO.Path]::GetFileName($file))
        & curl.exe -fLsS --retry 4 --proto '=https' --proto-redir '=https' --output $part $uri
        if($LASTEXITCODE -or (Get-FileHash -LiteralPath $part).Hash -ne $digest){throw "Unable to verify $file"}
        [IO.File]::Move($part,$file)
    }
    if((Get-FileHash -LiteralPath $file).Hash -ne $digest){throw "Unexpected SHA-256 for $file"}
}

function Test-OneClashPackedEngine([string]$Path,[string]$Digest){
    if(![IO.File]::Exists($Path)){return $false}
    $stream=[IO.File]::OpenRead($Path)
    try {
        $reader=[IO.Compression.BrotliStream]::new($stream,[IO.Compression.CompressionMode]::Decompress)
        try{return (Get-FileHash -InputStream $reader -Algorithm SHA256).Hash -eq $Digest}
        finally{$reader.Dispose()}
    } catch [IO.InvalidDataException],[InvalidOperationException]{return $false}
    finally{$stream.Dispose()}
}

function New-OneClashUdpOverlay([string]$Module,[string]$Stage){
    $target=Join-Path $Module 'tunnel\tunnel.go'
    if((Get-FileHash -LiteralPath $target).Hash -ne '9248F1E12B2DB0ABD17BABCAF82A0B8333D76F44021ECABC62A41BD3C0B87771'){
        throw 'Recheck the UDP session patch against the pinned Mihomo source.'
    }
    $original=[IO.File]::ReadAllText($target)
    $replacement=@'
	key := packet.Key()
	// OneClash, 2027-01-02 (GPL-3.0). Each original destination must
	// have its own route and reverse mapping, even when two fake IPs
	// resolve to the same endpoint. Never share the first rule's exit.
	if metadata.Type == C.TUN || metadata.Type == C.SOCKS5 {
		key += "|" + metadata.Type.String() + "|" + metadata.RemoteAddress()
	}
'@
    $key="`tkey := packet.Key()"
    if($original.Split($key,[StringSplitOptions]::None).Count -ne 2){
        throw 'Unexpected Mihomo UDP dispatch.'
    }
    $patched=$original.Replace($key,$replacement.Replace("`r`n","`n"))
    $dest=Join-Path $Stage 'tunnel-oneclash.go'
    [IO.File]::WriteAllText($dest,$patched)
    return @{$target=$dest}
}

function Add-OneClashAndroidOverlay([hashtable]$Mapping,[string]$Module,[string]$Stage){
    $target=Join-Path $Module 'listener\sing_tun\server_android.go'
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
    $changed=Join-Path $Stage 'server_android.go'
    [IO.File]::WriteAllText($changed,$original.Replace($anchor,$replacement))
    $Mapping[$target]=$changed

    # A VPN gets transport endpoints, not a trusted process name. Track a
    # consulted identity predicate in the actual rule walk (also inside a
    # classical rule provider). A later result is safe only if both possible
    # outcomes agree. Earlier definitive rules are not affected.
    $tunnel=$Mapping[(Join-Path $Module 'tunnel\tunnel.go')]
    $code=[IO.File]::ReadAllText($tunnel)
    $before=$code.IndexOf('func match(metadata ',[StringComparison]::Ordinal)
    $after=$code.IndexOf('func getRules(metadata ',[StringComparison]::Ordinal)
    if($before -lt 0 -or $after -le $before){throw 'Unexpected rule engine'}
    $body=$code.Substring($before,$after-$before)
    $setup=@'
    var consulted, uncertain bool
    var possible string
    if metadata.Type == C.TUN {
        helper.FindProcess = func() { consulted = true }
    }
    var rematchChain []string
'@
    $check=@'
            consulted = false
            matched, ada := rule.Match(metadata, helper)
            if consulted {
                // A positive answer on an empty identity (including NOT
                // or a wildcard), nested destinations and conflicting
                // possible exits cannot be certified on this platform.
                target := rule.Adapter()
                if matched || target == "" || (uncertain && possible != target) {
                    return proxies["REJECT"], rule, nil
                }
                possible, uncertain = target, true
            }
            if matched {
                if uncertain && ada != possible {
                    return proxies["REJECT"], rule, nil
                }
'@
    $fallback=@'
        if uncertain && possible != "DIRECT" {
            return proxies["REJECT"], nil, nil
        }
        return proxies["DIRECT"], nil, nil
'@
    foreach($pair in @(
        @('var rematchChain []string',$setup),
        @('if matched, ada := rule.Match(metadata, helper); matched {',$check),
        @('return proxies["DIRECT"], nil, nil',$fallback)
    )){
        if($body.Split($pair[0],[StringSplitOptions]::None).Count -ne 2){throw 'Recheck Android process guards.'}
        $body=$body.Replace($pair[0],$pair[1])
    }
    [IO.File]::WriteAllText($tunnel,$code.Substring(0,$before)+$body+$code.Substring($after))
}

if($TcpControl -and $Target -ne 'win-x64'){throw 'Run the TCP control with native Windows x64.'}
$stage=New-OneClashBuildStage
$prior=@{}
try {
    [void][IO.Directory]::CreateDirectory($cache)
    if((Get-Item -LiteralPath $cache -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected engine cache link'}
    if($BootstrapSdk){
        Get-OneClashEngineAsset 'https://go.dev/dl/go1.26.12.windows-amd64.zip' "$cache\go.zip" '9c7ccefaccc9865cc5493fb02f6eddc053d45acbc6e86f30ab6c400613d7fcf4'
        if(!(Test-Path -LiteralPath "$cache\go\bin\go.exe")){[IO.Compression.ZipFile]::ExtractToDirectory("$cache\go.zip",$cache)}
    }
    $go=Join-Path $cache 'go\bin\go.exe'
    if(!(Test-Path -LiteralPath $go)){throw 'Run the build with -BootstrapSdk first.'}
    Get-OneClashEngineAsset "https://codeload.github.com/MetaCubeX/mihomo/zip/refs/tags/v$version" $source $sourceDigest
    [IO.Compression.ZipFile]::ExtractToDirectory($source,$stage)
    $module=Join-Path $stage "mihomo-$version"
    $mapping=New-OneClashUdpOverlay $module $stage
    . (Join-Path $PSScriptRoot 'Build-Guard.ps1')
    Add-OneClashRouteOverlay $mapping $module $stage
    $envs=@{GOROOT="$cache\go";GOPATH="$cache\go-path";GOCACHE="$cache\go-cache";GOTOOLCHAIN='local';GOENV='off';GOWORK='off';
        GOOS='windows';GOARCH=$spec[0];GOAMD64='v1';GOARM64='v8.0';GOEXPERIMENT='';CGO_ENABLED='0';
        GOPROXY='https://proxy.golang.org';GOSUMDB='sum.golang.org';GOFLAGS='-mod=readonly';PATH="$cache\go\bin;$env:PATH";GOTMPDIR=$stage}
    $ld="-X github.com/metacubex/mihomo/constant.Version=v$version -X github.com/metacubex/mihomo/constant.BuildTime=$buildId -w -s -buildid="
    if(!$desktop){
        Add-OneClashAndroidOverlay $mapping $module $stage
        $cc=Join-Path $project '.cache\android\ndk\android-ndk-r30\toolchains\llvm\prebuilt\windows-x86_64\bin\clang.exe'
        $envs.GOOS='android'
        $envs.GOARM='7'
        $envs.CGO_ENABLED='1'
        $envs.CC='"'+$cc+'" --target='+$spec[1]
        $ld+=' -extldflags=-Wl,-z,max-page-size=16384'
    }
    $overlay=Join-Path $stage 'overlay.json'
    . (Join-Path $PSScriptRoot 'Build-Forwarder.ps1')
    foreach($k in $envs.Keys){$prior[$k]=[Environment]::GetEnvironmentVariable($k);[Environment]::SetEnvironmentVariable($k,$envs[$k])}
    $binary=Join-Path $stage 'mihomo.exe'
    Push-Location -LiteralPath $module
    try {
        if($TcpControl){
            # Reproduce the pre-fix behavior. Do not produce a candidate binary.
            & $go test -p 6 -buildvcs=false -trimpath -tags with_gvisor -v -count=1 -timeout 30s (Join-Path $project 'tests\mihomo\tcp_test.go')
            if($LASTEXITCODE -ne 0){throw 'TCP control failed on unmodified upstream.'}
            return
        }
        $mod=New-OneClashTcpOverlay $mapping $module $stage $go
        [IO.File]::WriteAllText($overlay,(@{Replace=$mapping}|ConvertTo-Json -Compress))
        if($Check){
            if($Target -ne 'win-x64'){throw 'Run the in-memory TUN check with the native Windows x64 build.'}
            $testOverlay=Join-Path $stage 'test-overlay.json'
            $tests=$mapping.Clone()
            $tests[(Join-Path $module 'tunnel\oneclash_test.go')]=Join-Path $project 'tests\mihomo\udp_test.go'
            $tests[(Join-Path $module 'tunnel\oneclash_tcp_test.go')]=Join-Path $project 'tests\mihomo\tcp_test.go'
            [IO.File]::WriteAllText($testOverlay,(@{Replace=$tests}|ConvertTo-Json -Compress))
            & $go test -p 6 -buildvcs=false -trimpath -modfile $mod -overlay $testOverlay -tags with_gvisor -v -count=1 -run '^TestOneClash(UDP|TCP)$' ./tunnel
            if($LASTEXITCODE -ne 0){throw 'Mihomo TUN forwarding test failed.'}
        }
        & $go build -p 6 -buildvcs=false -trimpath -modfile $mod -overlay $overlay -tags with_gvisor -ldflags $ld -o $binary .
        if($LASTEXITCODE -ne 0){throw "Mihomo build failed for $Target"}
    } finally {Pop-Location}
    $digest=(Get-FileHash -LiteralPath $binary).Hash
    if($CoreOutput){
        [IO.File]::Copy($binary,$CoreOutput,$false)
    } elseif($desktop){
        $pins=[IO.File]::ReadAllText("$project\src\Engine\Models.cs")
        if($pins -notmatch ('CoreAsset="'+$spec[1]+'";\s*public const string CoreSha256\s*=\s*"'+$digest+'"')){
            throw "Unexpected $Target Mihomo executable SHA-256: $digest"
        }
        # The seed contains one pinned executable. Both hosts verify the
        # original PE digest after decompression, even when the cache is warm.
        $packed=Join-Path $cache "$Target.br"
        if(!(Test-OneClashPackedEngine $packed $digest)){
            $part=Join-Path $stage "$Target.br"
            $inputFile=[IO.File]::OpenRead($binary)
            try {
                $outputFile=[IO.File]::Open($part,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
                try {
                    $encoder=[IO.Compression.BrotliStream]::new($outputFile,[IO.Compression.CompressionLevel]::SmallestSize)
                    try{$inputFile.CopyTo($encoder)}finally{$encoder.Dispose()}
                } finally {$outputFile.Dispose()}
            } finally {$inputFile.Dispose()}
            if(!(Test-OneClashPackedEngine $part $digest)){throw "Invalid packed engine for $Target"}
            [IO.File]::Move($part,$packed,$true)
        }
    } else {
        [IO.File]::Move($binary,"$cache\core-$Target",$true)
    }
    "Mihomo v$version · $buildId · $Target · $digest"
} finally {
    foreach($k in $prior.Keys){[Environment]::SetEnvironmentVariable($k,$prior[$k])}
    Remove-OneClashBuildStage $stage
}
