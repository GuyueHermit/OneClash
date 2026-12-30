#requires -Version 7.2
# Overlay only the archive verified by Build-Mihomo. Fail if an upstream
# anchor changes. Never patch the module cache or the downloaded archive.
function Add-OneClashRouteOverlay([hashtable]$Mapping,[string]$Module,[string]$Stage) {
    function Read-OverlayTarget([string]$name) {
        $path=Join-Path $Module $name
        if($Mapping.ContainsKey($path)){$path=$Mapping[$path]}
        [IO.File]::ReadAllText($path).Replace([string][char]13,'')
    }
    function Write-OverlayTarget([string]$name,[string]$text) {
        $path=Join-Path $Module $name
        $dest=Join-Path $Stage ('oc-'+$name.Replace('\','-'))
        [IO.File]::WriteAllText($dest,$text)
        $Mapping[$path]=$dest
    }
    function Replace-GuardText([string]$source,[string]$match,[string]$value) {
        if(!$source.Contains($match)){throw "Unexpected Mihomo source near $match"}
        $source.Replace($match,$value)
    }
    function Remove-GuardSection([string]$source,[string]$start,[string]$end) {
        $i=$source.IndexOf($start,[StringComparison]::Ordinal)
        $j=$source.IndexOf($end,[StringComparison]::Ordinal)
        if($i -lt 0 -or $j -le $i){throw "Unexpected Mihomo section $start"}
        $source.Remove($i,$j-$i)
    }

    foreach($item in @(@('adapter\outboundgroup','selection'),@('tunnel','gate'),@('hub\route','catalog'))){
        $Mapping[(Join-Path $Module "$($item[0])\oneclash.go")]=Join-Path $PSScriptRoot "mihomo\$($item[1]).go"
    }
    $Mapping[(Join-Path $Module 'hub\route\oneclash_measure.go')]=Join-Path $PSScriptRoot 'mihomo\measure.go'
    $Mapping[(Join-Path $Module 'tunnel\statistic\oneclash.go')]=Join-Path $PSScriptRoot 'mihomo\usage.go'
    $nl=[char]10
    # Add the private field to the concrete adapter, not to Mihomo's public
    # JSON representation. OneClash asks for a proof only on a full read.
    $Mapping[(Join-Path $Module 'adapter\oneclash_identity.go')]=Join-Path $PSScriptRoot 'mihomo\identity.go'
    $s=Read-OverlayTarget 'adapter\adapter.go'
    $s=Replace-GuardText $s 'type Proxy struct {' ('type Proxy struct {'+$nl+'    ocMember [32]byte')
    Write-OverlayTarget 'adapter\adapter.go' $s
    $s=Read-OverlayTarget 'adapter\parser.go'
    $s=Replace-GuardText $s 'return NewProxy(proxy), nil' 'return ocIdentified(NewProxy(proxy), mapping), nil'
    Write-OverlayTarget 'adapter\parser.go' $s
    $s=Read-OverlayTarget 'tunnel\tunnel.go'
    $s=Replace-GuardText $s 'proxies = newProxies' ("ocEpoch++"+$nl+'    statistic.OCEpoch.Store(ocEpoch)'+$nl+'    proxies = newProxies')
    $s=Replace-GuardText $s 'proxy = proxies["GLOBAL"]' 'proxy = ocGlobal()'
    # match holds configMux.RLock across rule resolution. Do not open the
    # new rule table before the controller has restored this epoch's pins.
    # The core may still need its own connections to load providers.
    $s=Replace-GuardText $s 'var rematchChain []string' (
        'if metadata.Type != C.INNER && (ocReady == 0 || ocReady != ocEpoch) {'+$nl+
        '        return proxies["REJECT"], nil, nil'+$nl+'    }'+$nl+'    var rematchChain []string')
    Write-OverlayTarget 'tunnel\tunnel.go' $s
    $s=Read-OverlayTarget 'hub\route\server.go'
    $s=Replace-GuardText $s 'r.Get("/version", version)' ('r.Get("/version", version)'+$nl+
        '        r.Get("/oneclash", ocController)'+$nl+'        r.Post("/oneclash", ocController)'+$nl+'        r.Post("/oneclash/measure", ocMeasure)')
    Write-OverlayTarget 'hub\route\server.go' $s

    # Mirror exactly the byte paths contributing to Mihomo's manager totals,
    # including both unwrapped TCP callbacks and the initial peek buffer.
    $s=Read-OverlayTarget 'tunnel\statistic\tracker.go'
    $s=Replace-GuardText $s 'type TrackerInfo struct {' ('type TrackerInfo struct {'+$nl+'    oc *ocCount')
    foreach($who in 't','ut'){
        $join='manager.Join('+$who+')'
        $s=Replace-GuardText $s $join ('if pushToManager { '+$who+'.oc = ocMeter('+$who+'.TrackerInfo); '+
            $who+'.oc.down.Add(downloadTotal); '+$who+'.oc.up.Add(uploadTotal) }'+$nl+$join)
    }
    foreach($who in 'tt','ut'){
        $down=$who+'.manager.PushDownloaded(download)'
        $up=$who+'.manager.PushUploaded(upload)'
        $s=Replace-GuardText $s $down ($down+$nl+$who+'.oc.down.Add(download)')
        $s=Replace-GuardText $s $up ($up+$nl+$who+'.oc.up.Add(upload)')
    }
    Write-OverlayTarget 'tunnel\statistic\tracker.go' $s
    $s=Read-OverlayTarget 'tunnel\statistic\manager.go'
    $s=Replace-GuardText $s 'type Snapshot struct {' ('type Snapshot struct {'+$nl+'    Usage []ocShare')
    $s=Replace-GuardText $s 'return &Snapshot{' ('return &Snapshot{'+$nl+'    Usage: ocReadUsage(),')
    Write-OverlayTarget 'tunnel\statistic\manager.go' $s

    $base='adapter\outboundgroup\'
    $s=Read-OverlayTarget ($base+'groupbase.go')
    $s=Replace-GuardText $s 'type GroupBase struct {' ('type GroupBase struct {'+$nl+'    ocPin ocSelection')
    # Filtering must still see original names, but ordered filters must not
    # deduplicate two different providers by display name.
    $s=Replace-GuardText $s 'proxiesSet[name]' 'proxiesSet[OCName(p)]'
    $s=Replace-GuardText $s ('name := p.Name()'+$nl+"`t`t`t"+'if _, ok := proxiesSet[OCName(p)]') 'if _, ok := proxiesSet[OCName(p)]'
    Write-OverlayTarget ($base+'groupbase.go') $s
    $s=Read-OverlayTarget ($base+'parser.go')
    $s=Replace-GuardText $s 'groupOption.EmptyFallback = "COMPATIBLE"' 'groupOption.EmptyFallback = "REJECT"'
    Write-OverlayTarget ($base+'parser.go') $s
    foreach($kind in 'selector','fallback','urltest','loadbalance') {
        $file=$base+$kind+'.go'
        $s=Read-OverlayTarget $file
        $s=Replace-GuardText $s 'append(all, proxy.Name())' 'append(all, OCName(proxy))'
        switch($kind) {
            'selector' {
                $s=Remove-GuardSection $s 'func (s *Selector) Set(' '// Unwrap implements'
                $s=Remove-GuardSection $s 'func (s *Selector) selectedProxy(' 'func (s *Selector) Providers('
                $s=Replace-GuardText $s 'return s.selectedProxy(false).Name()' 'return OCName(s.selectedProxy(false))'
                $s=Replace-GuardText $s '"errors"' ''
            }
            'fallback' {
                $s=Remove-GuardSection $s 'func (f *Fallback) findAliveProxy(' 'func (f *Fallback) Providers('
                foreach($unused in '"errors"','"time"','"github.com/metacubex/mihomo/common/utils"'){$s=Replace-GuardText $s $unused ''}
                $s=Replace-GuardText $s 'return proxy.Name()' 'return OCName(proxy)'
                $s=Replace-GuardText $s 'f.selected,' 'f.OCFixed(),'
                $s=Replace-GuardText $s 'selected       string' ''
            }
            'urltest' {
                $s=Remove-GuardSection $s 'func (u *URLTest) Set(' '// DialContext implements'
                $s=Remove-GuardSection $s 'if u.selected != "" {' 'fast := proxies[0]'
                $s=Replace-GuardText $s 'elm, _, shared := u.fastSingle.Do' ('if p := u.ocPinned(touch); p != nil { return p }'+$nl+'    elm, _, shared := u.fastSingle.Do')
                $s=Replace-GuardText $s 'return u.fast(false).Name()' 'return OCName(u.fast(false))'
                $s=Replace-GuardText $s 'u.selected,' 'u.OCFixed(),'
                $s=Replace-GuardText $s 'selected       string' ''
                $s=Replace-GuardText $s 'proxy.Name() == u.fastNode.Name()' 'proxy == u.fastNode'
                $s=Replace-GuardText $s 'return elm' ('if shared && ocMember(u.GetProxies(false), OCName(elm)) != elm {'+$nl+
                    '        u.fastSingle.Reset()'+$nl+'        return ocReject'+$nl+'    }'+$nl+'    return elm')
            }
        }
        Write-OverlayTarget $file $s
    }
}
