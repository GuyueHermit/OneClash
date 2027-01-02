#requires -Version 7.2
# VpnService socket adapter. The official executable never enters this build.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('arm64-v8a','armeabi-v7a','x86_64')][string]$Target,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\BuildScratch.ps1"
# Unpack only the audited revision in the private adapter build. Keep the
# module cache and the public go.mod/go.sum intact, even on build failure.
function Initialize-OneClashVpnTcp([string]$Stage,[string]$Go) {
    $name='github.com/metacubex/gvisor'
    $rev='v0.0.0-20260922041103-e2cbcd6e7400'
    $json=& $Go mod download -json $name
    if($LASTEXITCODE){throw 'Cannot resolve the pinned gVisor dependency.'}
    $dep=$json | ConvertFrom-Json
    if($dep.Path -cne $name -or $dep.Version -cne $rev -or
        $dep.Sum -cne 'h1:r9YO+xZUWi+xQROzdYkKL2twoliSJh34vOHMVAqsaL8=' -or
        (Get-FileHash -LiteralPath $dep.Zip -Algorithm SHA256).Hash -cne '6679B838EA3DE94250BD6C29ECF3008029992E54CA7A6BB3F762DD1D8276B680'){
        throw 'Recheck the TCP changes against the upstream gVisor archive.'
    }
    [IO.Compression.ZipFile]::ExtractToDirectory($dep.Zip,$Stage)
    $path="$name@$rev"
    $tcp=Join-Path $Stage "$path/pkg/tcpip/transport/tcp"
    $nl=[char]10
    [IO.File]::AppendAllText("$Stage\go.mod",$nl+"replace $name => ./$path"+$nl)

    function Add-TcpSource([string]$file,[string]$anchor,[string]$addition) {
        $target=Join-Path $tcp $file
        $code=[IO.File]::ReadAllText($target)
        if($code.Split($anchor,[StringSplitOptions]::None).Count -ne 2){throw "Unexpected gVisor source in $file"}
        [IO.File]::WriteAllText($target,$code.Replace($anchor,$addition.Replace("`r",'')+$nl+$anchor))
    }
    Add-TcpSource 'endpoint.go' "`t// timeWaitTimer is used" @'
	// OneClash: Only set by ForwarderRequest.CreateEndpoint.
	oneClashForwarder *Forwarder `state:"nosave"`

'@
    Add-TcpSource 'forwarder.go' "`treturn ep, nil" @'
	// OneClash: Attach only after a successful passive open.
	ep.mu.Lock()
	ep.oneClashForwarder = f
	ep.mu.Unlock()
'@
    Add-TcpSource 'connect.go' ("`t`t}"+$nl+"`t`tif extTW {") @'
			// OneClash: Still inside the validated newSyn branch.
			if reopen := e.oneClashReopen(s); reopen != nil {
				return false, reopen
			}
'@
    $reopen=@'
// SPDX-License-Identifier: GPL-3.0-only
// OneClash addition to the pinned MetaCubeX/gVisor TCP implementation.
package tcp

import (
	"github.com/metacubex/gvisor/pkg/tcpip/header"
	"github.com/metacubex/gvisor/pkg/tcpip/seqnum"
)

// The ordinary LISTEN path has priority. A transparent TUN uses a Forwarder
// instead, so packets for the same tuple otherwise stop at TIME_WAIT until
// expiry. The caller has already checked the new remote sequence number.
//
// +checklocks:e.mu
func (e *Endpoint) oneClashReopen(s *segment) func() {
	f := e.oneClashForwarder
	if f == nil || e.EndpointState() != StateTimeWait || !s.csumValid ||
		s.id != e.ID || e.boundNICID != s.pkt.NICID || e.NetProto != s.pkt.NetworkProtocolNumber ||
		s.flags&^(header.TCPFlagCwr|header.TCPFlagEce) != header.TCPFlagSyn || s.payloadSize() != 0 {
		return nil
	}
	if e.SendTSOk {
		opts := parseSynSegmentOptions(s)
		if !opts.TS || seqnum.Value(opts.TSVal).LessThan(seqnum.Value(e.recentTimestamp())) {
			return nil
		}
	}
	// Keep TIME_WAIT if the server's next initial sequence number could
	// overlap data from the previous response. Do not change timers.
	if !e.snd.SndNxt.LessThan(generateSecureISN(s.id, e.stack.Clock(), e.protocol.seqnumSecret)) {
		return nil
	}
	// handleTimeWait closes and unregisters the old endpoint, releases its
	// lock, then runs this callback. We own exactly one queued reference.
	// Handshake, concurrency limits and forwarding policy run anew.
	return func() {
		defer s.DecRef()
		f.HandlePacket(s.id, s.pkt)
	}
}
'@
    [IO.File]::WriteAllText("$tcp\oneclash.go",$reopen.Replace("`r",'')+$nl)
}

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
$Output=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$stage=New-OneClashBuildStage
try{
    foreach($key in $vars.Keys){$prior[$key]=[Environment]::GetEnvironmentVariable($key);[Environment]::SetEnvironmentVariable($key,$vars[$key])}
    foreach($file in 'go.mod','go.sum','main.go'){
        Copy-Item -LiteralPath "$project\android\vpn\$file" -Destination $stage
    }
    Push-Location -LiteralPath $stage
    try{
        Initialize-OneClashVpnTcp $stage $go
        & $go build -p 6 -mod=readonly -trimpath -buildvcs=false -tags with_gvisor -ldflags '-w -s -buildid= -extldflags=-Wl,-z,max-page-size=16384' -o $Output .
        if($LASTEXITCODE){throw "Android VPN adapter build failed for $Target"}
    }finally{Pop-Location}
}finally{
    foreach($key in $prior.Keys){[Environment]::SetEnvironmentVariable($key,$prior[$key])}
    Remove-OneClashBuildStage $stage
}
