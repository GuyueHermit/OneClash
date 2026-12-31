#requires -Version 7.2
[CmdletBinding()]
param(
 [Parameter(Mandatory)][ValidateSet('Suffix','Root','Run','Inspect','Recover','Disarm','Summary','Observe','Wire')][string]$Action,
 [switch]$IsolatedSnapshot,[switch]$SuffixVerified,
 [string]$Zone,[ipaddress]$Resolver,
 [ValidateSet('positive','protected')][string]$Window,
 [ValidateRange(1,10000)][int]$Rounds=1,[ValidateRange(1,1000)][int]$Cycles=1,
 [string]$Samples='dns-samples.jsonl',[string]$Evidence
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest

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
    foreach($group in ($rows|Group-Object phase,Path,Type)){
        $ms=@($group.Group.Ms|ForEach-Object {[double]$_}|Sort-Object)
        function Get-LabPercentile([double]$q){$ms[[math]::Ceiling($ms.Count*$q)-1]}
        [pscustomobject]@{
            Group=$group.Name;N=$ms.Count;P50=Get-LabPercentile .50;P95=Get-LabPercentile .95
            P99=Get-LabPercentile .99;Max=$ms[-1]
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
    foreach($transport in 'UDP','TCP'){
        $id=[guid]::NewGuid().ToString('N')
        $q=[Collections.Generic.List[byte]]::new()
        $q.AddRange([byte[]](21,18,1,0,0,1,0,0,0,0,0,0))
        foreach($part in ("oc-$id.$Zone").Split('.')){
            $q.Add($part.Length)
            $q.AddRange([Text.Encoding]::ASCII.GetBytes($part))
        }
        $q.AddRange([byte[]](0,0,1,0,1))
        $at=[DateTimeOffset]::UtcNow
        $timer=[Diagnostics.Stopwatch]::StartNew()
        $status='attempt'
        $socket=$null
        try{
            if($transport -eq 'TCP'){
                $socket=[Net.Sockets.TcpClient]::new($Resolver.AddressFamily)
                $socket.ConnectAsync($Resolver,53).WaitAsync([timespan]::FromSeconds(3)).GetAwaiter().GetResult()|Out-Null
                $stream=$socket.GetStream()
                $stream.WriteTimeout=2000
                $stream.WriteByte($q.Count -shr 8)
                $stream.WriteByte($q.Count -band 255)
                $stream.Write($q.ToArray(),0,$q.Count)
            }else{
                $socket=[Net.Sockets.UdpClient]::new($Resolver.AddressFamily)
                $socket.Client.SendTimeout=2000
                [void]$socket.Send($q.ToArray(),$q.Count,$endpoint)
            }
            $status='submitted'
        }catch{$status=$_.Exception.GetBaseException().GetType().Name}
        finally{if($socket){$socket.Dispose()}}
        [pscustomobject]@{at=$at;Id=$id;Window=$Window;Family=if($Resolver.AddressFamily -eq 'InterNetwork'){'IPv4'}else{'IPv6'}
            Transport=$transport;LocalStatus=$status;Ms=$timer.Elapsed.TotalMilliseconds;Physical='unverified'}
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
if($service.PathName -ne ('"'+$binary+'" --tun-service '+[Security.Principal.WindowsIdentity]::GetCurrent().User.Value) -or
   (Get-Item -LiteralPath $binary).VersionInfo.FileVersion -ne '1.8.1.0'){throw 'Install the lab build for this account first'}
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
    [pscustomobject]@{Build=[Environment]::OSVersion.Version.Build;Version='1.8.1';Core='1.19.36-route4'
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
    [IO.File]::WriteAllText($armed,'1.8.1')
    Invoke-LabSc @('failure',$name,'reset=','86400','actions=','restart/5000/restart/15000')
    Invoke-LabSc @('config',$name,'start=','auto')
}
$scope=if($Action -eq 'Suffix'){'.oc-'+[guid]::NewGuid().ToString('N')+'.example.com'}else{'.'}
[IO.File]::WriteAllText($permit,$scope)
$scope
