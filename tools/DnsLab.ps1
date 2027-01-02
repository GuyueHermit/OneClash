#requires -Version 7.2
[CmdletBinding()]
param(
 [Parameter(Mandatory)][ValidateSet('Suffix','Root','Run','Inspect','Recover','Disarm','Summary','Observe','Wire','Series','Tls','Convert','Timeline')][string]$Action,
 [switch]$IsolatedSnapshot,[switch]$SuffixVerified,
 [string]$Zone,[ipaddress]$Resolver,
 [ValidateSet('positive','protected')][string]$Window,
 [ValidateRange(1,10000)][int]$Rounds=1,[ValidateRange(1,1000)][int]$Cycles=1,
 [ValidateSet('serial','paired')][string]$Order='serial',
 [ValidateSet('start','reload','steady')][string]$Phase='steady',
 [string]$Fixture,[ValidateSet('Auto','Dual','V4')][string]$Mode='Auto',[switch]$StrictOff,
 [string]$ControlZone='-',[string]$LegacyArray,[ipaddress]$Source,
 [ValidateSet(1,28,64,65)][int[]]$Types=@(1),
 [string]$Samples='dns-samples.jsonl',[string]$Evidence
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest

if($Action -eq 'Convert'){
    if(!$LegacyArray -or (Test-Path -LiteralPath $Samples)){throw 'Use a legacy JSON array and a fresh Samples path'}
    $legacy=Get-Content -LiteralPath $LegacyArray -Raw|ConvertFrom-Json -NoEnumerate
    if($legacy -isnot [array] -or !$legacy.Count){throw 'Expected --dns-sample JSON array'}
    $converted=foreach($r in $legacy){
        if($r.Id -cnotmatch '^[a-f0-9]{32}$' -or $r.Path -cnotin 'Windows','UDP','TCP','TUN','Mihomo' -or
           $r.Type -notin 0,1,28,64,65 -or $r.Ms -lt 0){throw 'Malformed legacy sample'}
        [pscustomobject]@{phase='legacy';Id=$r.Id;Path=$r.Path;Type=[int]$r.Type;Ms=[double]$r.Ms
            Code=[int]$r.Code;Count=[int]$r.Count;V4=[int]$r.V4;V6=[int]$r.V6}|ConvertTo-Json -Compress
    }
    $converted|Set-Content -LiteralPath $Samples -Encoding utf8
    return
}
if($Action -in 'Series','Tls'){
    if(!$SuffixVerified -or !$Zone){throw 'Confirm control of the test suffix with -Zone and -SuffixVerified'}
    if($Action -eq 'Tls' -and !$IsolatedSnapshot){throw 'TLS requires an isolated snapshot'}
    if(Test-Path -LiteralPath $Samples){throw 'Choose a new Samples path'}
    $exe=Join-Path $PSScriptRoot '..\tests\bin\Release\net10.0-windows\OneClash.Tests.exe'
    $count=0
    $params=@("--dns-$($Action.ToLowerInvariant())",$Zone,$Rounds,$Phase,$Order,$ControlZone)
    if($Fixture){
        if(!$IsolatedSnapshot){throw 'A fixture creates a temporary TUN and requires a disposable Windows VM'}
        $strict=if($StrictOff){'off'}else{'on'}
        $params=@('--isolated-tun-sample',$Fixture,$Mode,$strict)+$params
    }elseif($StrictOff -or $Mode -ne 'Auto'){throw 'Read-only sampling cannot select a mode'}
    & $exe @params |ForEach-Object {
        if($_ -notmatch '^\{'){throw 'Unexpected test output'}
        $count++
        Add-Content -LiteralPath $Samples -Value $_ -Encoding utf8
    }
    $rc=$LASTEXITCODE
    if($rc -or !$count){
        [Console]::Error.WriteLine("Sampling stopped ($rc). Exclude incomplete groups.")
        if($rc -eq 2 -or (!$rc -and !$count)){exit 2}
        exit 1
    }
    return
}
if($Action -eq 'Timeline'){
    $events=@(Import-Csv -LiteralPath $Evidence)
    $layers='client','WFP','tun-send','tun-receive','other-interface','upstream','physical','server'
    $index=@{}
    foreach($event in $events){
        if($event.NameId -cnotmatch '^[0-9a-f]{32}$' -or $event.Layer -cnotin $layers -or
           $event.Event -cnotin 'request','answer','retry','drop','allow','return'){throw 'Invalid observer event'}
        $index[$event.NameId]+=@($event)
    }
    foreach($line in Get-Content -LiteralPath $Samples){
        $sample=$line|ConvertFrom-Json
        $start=[datetimeoffset]$sample.at
        foreach($layer in $layers){
            $hits=@($index[$sample.NameId]|Where-Object {$_ -and $_.Layer -ceq $layer -and
                [datetimeoffset]::Parse($_.at) -ge $start -and [datetimeoffset]::Parse($_.at) -le $start.AddMilliseconds($sample.Ms)})
            if(!$hits.Count){[pscustomobject]@{Id=$sample.Id;Layer=$layer;Event='unknown';Ms=$null}}
            foreach($hit in $hits){
                [pscustomobject]@{Id=$sample.Id;Layer=$layer;Event=$hit.Event;Ms=([datetimeoffset]::Parse($hit.at)-$start).TotalMilliseconds}
            }
        }
        [pscustomobject]@{Id=$sample.Id;Layer='API';Event=if($sample.Censored){'censored'}else{'return'};Ms=$sample.Ms}
    }
    return
}
if($Action -in 'Summary','Observe'){
    $rows=@(Get-Content -LiteralPath $Samples|ForEach-Object {$_|ConvertFrom-Json})
    if(!$rows.Count){throw 'No samples'}
    $sampleIds=@{}
    foreach($row in $rows){
        if($row.Id -cnotmatch '^[0-9a-f]{32}$' -or $sampleIds.ContainsKey($row.Id) -or
           $row.Ms -is [string] -or $null -eq $row.Ms -or ![double]::IsFinite($row.Ms) -or $row.Ms -lt 0){
            throw 'Invalid or duplicate DNS sample'
        }
        $sampleIds[$row.Id]=$true
    }
    if($Action -eq 'Observe'){
        # Join only sanitized observer events. No packet captures or browser history.
        $events=@(Import-Csv -LiteralPath $Evidence)
        $byId=@{}
        $controls=@{}
        foreach($e in $events){
            if($e.Id -cnotmatch '^[0-9a-f]{32}$' -or $e.Family -cnotin 'IPv4','IPv6' -or
               $e.Transport -cnotin 'UDP','TCP' -or $e.Capture -cnotin 'yes','no' -or $e.Server -cnotin 'yes','no' -or
               $e.Kind -cnotin 'positive','upstream','blocked','local','unauthorized'){
                throw 'UNVERIFIED malformed observation'
            }
            if($e.Kind -eq 'positive'){
                if($sampleIds.ContainsKey($e.Id) -or $controls.ContainsKey($e.Id)){throw 'UNVERIFIED reused positive control'}
                $controls[$e.Id]=$true
            }elseif($e.Kind -in 'local','blocked' -and ($e.Capture -eq 'yes' -or $e.Server -eq 'yes')){
                throw 'UNVERIFIED physical packet labelled local or blocked'
            }elseif($e.Kind -in 'local','blocked','upstream'){
                $byId[$e.Id]=$true
            }
        }
        foreach($family in 'IPv4','IPv6'){
            foreach($protocol in 'UDP','TCP'){
                $group=@($events|Where-Object {$_.Family -eq $family -and $_.Transport -eq $protocol})
                if(!($group|Where-Object {$_.Kind -eq 'positive' -and $_.Capture -eq 'yes' -and $_.Server -eq 'yes'})){
                    throw "UNVERIFIED missing $family $protocol positive control"
                }
            }
        }
        $missing=@($rows|Where-Object {!$byId.ContainsKey($_.Id)})
        $leaks=@($events|Where-Object {$_.Kind -eq 'unauthorized' -and ($_.Capture -eq 'yes' -or $_.Server -eq 'yes')})
        if($leaks.Count){throw "FAIL unauthorized physical observations $($leaks.Count)"}
        if($missing.Count -or !($events|Where-Object {$_.Kind -eq 'upstream' -and $_.Capture -eq 'yes' -and $_.Server -eq 'yes'})){
            throw 'UNVERIFIED incomplete correlation or missing controlled upstream'
        }
        'No unauthorized events in supplied rows. Independently audit capture coverage, WFP and server logs.'
        return
    }
    $fields=@('phase','Path','Type')
    foreach($key in 'Options','family','cache','order','contrast','Arm','dual','Strict'){
        if($rows[0].PSObject.Properties[$key]){$fields+=$key}
    }
    foreach($group in ($rows|Group-Object -Property $fields)){
        $ms=@($group.Group.Ms|ForEach-Object {[double]$_}|Sort-Object)
        function Get-LabPercentile([double]$q){$ms[[math]::Ceiling($ms.Count*$q)-1]}
        [pscustomobject]@{
            Group=$group.Name;N=$ms.Count;P50=Get-LabPercentile .50;P95=Get-LabPercentile .95
            P99=Get-LabPercentile .99;Max=$ms[-1]
            Success=@($group.Group|Where-Object Code -eq 0).Count
            Errors=@($group.Group|Where-Object Code -notin 0,9501,11004,1460,10060,995,1223).Count
            NoData=@($group.Group|Where-Object Code -in 9501,11004).Count
            Cancelled=@($group.Group|Where-Object Code -in 995,1223).Count
            Censored=@($group.Group|Where-Object {$_.PSObject.Properties['Censored'] -and $_.Censored}).Count
            Timeouts=@($group.Group|Where-Object Code -in 1460,10060).Count
            Slow=@($ms|Where-Object {$_ -ge 1000}).Count
            RetryBand=@($ms|Where-Object {$_ -ge 11000 -and $_ -lt 13000}).Count
            Codes=($group.Group|Group-Object Code|ForEach-Object {"$($_.Name)=$($_.Count)"}) -join ','
        }
    }
    return
}
if(!$IsolatedSnapshot){throw 'Requires a disposable Windows VM with a rollback snapshot'}
$admin=([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if($Action -eq 'Wire'){
    if($admin -or !$Window -or !$Resolver -or $Zone -cnotmatch '^[a-z0-9-]{1,60}(\.[a-z0-9-]{1,60})+$' -or $Zone.Length -gt 190){
        throw 'Use a standard account and specify Window, authorized observation server and controlled Zone'
    }
    $tun=@([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()|Where-Object {
        $_.Name -like 'OneClash*' -and $_.OperationalStatus -eq 'Up'
    })
    if(($Window -eq 'positive' -and $tun.Count) -or ($Window -eq 'protected' -and $tun.Count -ne 1)){
        throw 'Unexpected TUN state for selected observation window'
    }
    $endpoint=[Net.IPEndPoint]::new($Resolver,53)
    if($Source -and $Source.AddressFamily -ne $Resolver.AddressFamily){throw 'Source and resolver families differ'}
    foreach($type in $Types){
    foreach($transport in 'UDP','TCP'){
        $id=[guid]::NewGuid().ToString('N')
        $q=[Collections.Generic.List[byte]]::new()
        $q.AddRange([byte[]](21,18,1,0,0,1,0,0,0,0,0,0))
        foreach($part in ("oc-$id.$Zone").Split('.')){
            $q.Add($part.Length)
            $q.AddRange([Text.Encoding]::ASCII.GetBytes($part))
        }
        $q.AddRange([byte[]](0,0,$type,0,1))
        $at=[DateTimeOffset]::UtcNow
        $timer=[Diagnostics.Stopwatch]::StartNew()
        $status='attempt'
        $socket=$null
        try{
            if($transport -eq 'TCP'){
                $socket=[Net.Sockets.TcpClient]::new($Resolver.AddressFamily)
                if($Source){$socket.Client.Bind([Net.IPEndPoint]::new($Source,0))}
                $socket.ConnectAsync($Resolver,53).WaitAsync([timespan]::FromSeconds(3)).GetAwaiter().GetResult()|Out-Null
                $stream=$socket.GetStream()
                $stream.WriteTimeout=2000
                $stream.WriteByte($q.Count -shr 8)
                $stream.WriteByte($q.Count -band 255)
                $stream.Write($q.ToArray(),0,$q.Count)
            }else{
                $socket=[Net.Sockets.UdpClient]::new($Resolver.AddressFamily)
                if($Source){$socket.Client.Bind([Net.IPEndPoint]::new($Source,0))}
                $socket.Client.SendTimeout=2000
                [void]$socket.Send($q.ToArray(),$q.Count,$endpoint)
            }
            $status='submitted'
        }catch{$status=$_.Exception.GetBaseException().GetType().Name}
        finally{if($socket){$socket.Dispose()}}
        [pscustomobject]@{at=$at;Id=$id;Window=$Window;Family=if($Resolver.AddressFamily -eq 'InterNetwork'){'IPv4'}else{'IPv6'}
            Transport=$transport;Type=$type;Bound=[bool]$Source;LocalStatus=$status;Ms=$timer.Elapsed.TotalMilliseconds;Physical='unverified'}
    }
    }
    return
}
if($Action -eq 'Run'){
    if($admin -or !$Resolver -or !$Zone){throw 'Run as ordinary user with the issued Zone and an authorized lab resolver'}
    if(Test-Path -LiteralPath $Samples){throw 'Choose a new Samples path'}
    $exe=Join-Path $PSScriptRoot '..\tests\bin\Release\net10.0-windows\OneClash.Tests.exe'
    & $exe --isolated-dns-lab $Zone $Resolver.ToString() $Rounds $Cycles | ForEach-Object {
        if($_ -notmatch '^\{'){throw 'Unexpected test output'}
        Add-Content -LiteralPath $Samples -Value $_ -Encoding utf8
    }
    if($LASTEXITCODE){throw "Lab stopped with exit $LASTEXITCODE. Preserve any partial samples."}
    return
}
if(!$admin){throw 'Administrator required for isolated VM setup'}
$folder=Join-Path $env:ProgramFiles 'OneClash Tunnel'
$binary=Join-Path $folder 'OneClash.Tunnel.exe'
$data=Join-Path $folder 'ServiceData'
$permit=Join-Path $data 'dns-lab.txt'
$intent=Join-Path $data 'dns-lease.json'
$armed=Join-Path $data 'dns-recovery.lab'
$name='OneClashTunnel'
$service=Get-CimInstance Win32_Service -Filter "Name='OneClashTunnel'"
$appVersion=([xml](Get-Content -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\OneClash.csproj') -Raw)).Project.PropertyGroup.Version
if($service.PathName -ne ('"'+$binary+'" --tun-service '+[Security.Principal.WindowsIdentity]::GetCurrent().User.Value) -or
   (Get-Item -LiteralPath $binary).VersionInfo.FileVersion -ne "$appVersion.0"){throw 'Install the lab build for this account first'}
foreach($p in $folder,$data,$binary){
    if((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected link'}
}
function Invoke-LabSc([string[]]$Options){
    $info=[Diagnostics.ProcessStartInfo]::new("$env:SystemRoot\System32\sc.exe")
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    foreach($option in $Options){$info.ArgumentList.Add($option)}
    $process=[Diagnostics.Process]::Start($info)
    try{
        if(!$process.WaitForExit(10000)){throw 'Service configuration timeout'}
        if($process.ExitCode){throw "Service configuration failed with exit $($process.ExitCode)"}
    }finally{$process.Dispose()}
}
function Get-LabState {
    [pscustomobject]@{Build=[Environment]::OSVersion.Version.Build;Version=$appVersion;Core='unverified'
        ServiceFileVersion=(Get-Item -LiteralPath $binary).VersionInfo.FileVersion
        ServiceSHA256=(Get-FileHash -LiteralPath $binary).Hash
        Service=(Get-Service $name).Status.ToString();Intent=Test-Path -LiteralPath $intent
        Receipt=Test-Path -LiteralPath (Join-Path $data 'dns-receipt.txt')
        Local=@(Get-DnsClientNrptRule).Count;Effective=@(Get-DnsClientNrptPolicy -Effective).Count}
}
if($Action -eq 'Inspect'){Get-LabState;return}
if($service.State -ne 'Stopped'){throw 'Disconnect the lab client and allow the 15 s service idle timeout'}
if($Action -in 'Recover','Disarm'){
    if(!(Test-Path -LiteralPath $armed)){throw 'No lab setup marker'}
    if(Test-Path -LiteralPath $permit){Remove-Item -LiteralPath $permit}
    if(Test-Path -LiteralPath $intent){
        $timer=[Diagnostics.Stopwatch]::StartNew()
        Start-Service $name
        do{Start-Sleep -Milliseconds 300}while((Test-Path -LiteralPath $intent) -and $timer.Elapsed.TotalSeconds -lt 30)
        "Recovery elapsed ms $($timer.ElapsedMilliseconds)"
    }
    $state=Get-LabState
    $state
    if($state.Intent -or $state.Receipt -or $state.Local -or $state.Effective){throw 'Preserve records and review ownership. No bulk removal.'}
    if($Action -eq 'Disarm'){
        Invoke-LabSc @('config',$name,'start=','demand')
        Invoke-LabSc @('failure',$name,'reset=','0','actions=','')
        Remove-Item -LiteralPath $armed
    }
    return
}
if($Action -eq 'Root' -and (!$SuffixVerified -or !(Test-Path -LiteralPath $armed) -or !(Test-Path -LiteralPath $permit) -or [IO.File]::ReadAllText($permit) -notmatch '^\.oc-[a-f0-9]{32}\.example\.com$')){throw 'Complete suffix validation on this snapshot first'}
$state=Get-LabState
if($state.Intent -or $state.Receipt -or $state.Local -or $state.Effective){throw 'Expected clean policy tables'}
if(!(Test-Path -LiteralPath $armed)){
    $key=Get-Item "HKLM:\SYSTEM\CurrentControlSet\Services\$name"
    if($service.StartMode -ne 'Manual' -or $key.GetValue('FailureActions')){throw 'Requires unmodified demand-start lab service'}
    [IO.File]::WriteAllText($armed,$appVersion)
    Invoke-LabSc @('failure',$name,'reset=','86400','actions=','restart/5000/restart/15000')
    Invoke-LabSc @('config',$name,'start=','auto')
}
$scope=if($Action -eq 'Suffix'){'.oc-'+[guid]::NewGuid().ToString('N')+'.example.com'}else{'.'}
[IO.File]::WriteAllText($permit,$scope)
$scope
