#requires -Version 7.2
# Go overlays cannot modify GOMODCACHE. Expand the verified dependency only
# inside the private build stage and point a temporary modfile at that copy.
function New-OneClashTcpOverlay([hashtable]$Mapping,[string]$Module,[string]$Stage,[string]$Go) {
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
    $mod=Join-Path $Stage 'oneclash.mod'
    $nl=[char]10
    $original=[IO.File]::ReadAllText((Join-Path $Module 'go.mod'))
    [IO.File]::WriteAllText($mod,$original+$nl+"replace $name => ../$path"+$nl)
    [IO.File]::Copy((Join-Path $Module 'go.sum'),(Join-Path $Stage 'oneclash.sum'))

    function Add-TcpSource([string]$file,[string]$anchor,[string]$addition) {
        $target=Join-Path $tcp $file
        $code=[IO.File]::ReadAllText($target)
        if($code.Split($anchor,[StringSplitOptions]::None).Count -ne 2){throw "Unexpected gVisor source in $file"}
        $output=Join-Path $Stage "oc-tcp-$file"
        [IO.File]::WriteAllText($output,$code.Replace($anchor,$addition.Replace("`r",'')+$nl+$anchor))
        $Mapping[$target]=$output
    }
    Add-TcpSource 'endpoint.go' "`t// timeWaitTimer is used" @'
	// OneClash 2026-12-29. Only set by ForwarderRequest.CreateEndpoint.
	oneClashForwarder *Forwarder `state:"nosave"`

'@
    Add-TcpSource 'forwarder.go' "`treturn ep, nil" @'
	// OneClash 2026-12-29. Attach only after a successful passive open.
	ep.mu.Lock()
	ep.oneClashForwarder = f
	ep.mu.Unlock()
'@
    Add-TcpSource 'connect.go' ("`t`t}"+$nl+"`t`tif extTW {") @'
			// OneClash 2026-12-29. Still inside the validated newSyn branch.
			if reopen := e.oneClashReopen(s); reopen != nil {
				return false, reopen
			}
'@
    $Mapping[(Join-Path $tcp 'oneclash.go')]=Join-Path $PSScriptRoot 'mihomo\reopen.go'
    return $mod
}
