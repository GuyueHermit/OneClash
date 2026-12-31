namespace OneClash.Engine;

#if ONECLASH_TUNNEL
internal sealed class NrptStore:IDnsStore,IDisposable
{
    static string FileAt(string name)=>Path.Combine(TunService.Data,name);
    static string Journal=>FileAt("dns-lease.json");
    internal static string Permit=>FileAt("dns-lab.txt");
    internal static bool LabReady()
    {
        try
        {
            string armed=FileAt("dns-recovery.lab");
            return File.Exists(Permit)&&File.Exists(armed)&&
                !File.GetAttributes(armed).HasFlag(FileAttributes.ReparsePoint)&&
                !File.GetAttributes(Permit).HasFlag(FileAttributes.ReparsePoint)&&
                File.ReadAllText(armed)==ProductInfo.Version&&TunService.HasRecovery();
        }
        catch(Exception e) when(e is not OutOfMemoryException){return false;}
    }
    readonly FileStream owner=new(FileAt("dns-owner.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    public void Dispose()=>owner.Dispose();
    public DnsIntent? Load()
    {
        try{return JsonSerializer.Deserialize<DnsIntent>(File.ReadAllBytes(Journal))??throw new InvalidDataException();}
        catch(FileNotFoundException) when(!File.Exists(FileAt("dns-receipt.txt"))){return null;}
    }
    public void Save(DnsIntent? intent)
    {
        if(intent==null){File.Delete(FileAt("dns-receipt.txt"));File.Delete(Journal);return;}
        using(var stream=new FileStream(Journal+".next",FileMode.Create,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(stream,intent);
            stream.Flush(true);
        }
        File.Move(Journal+".next",Journal,true);
    }
    internal static async Task<bool> Recover()
    {
        try
        {
            if(!Directory.Exists(TunService.Data))return true;
            if(File.GetAttributes(TunService.Folder).HasFlag(FileAttributes.ReparsePoint)||
                File.GetAttributes(TunService.Data).HasFlag(FileAttributes.ReparsePoint))return false;
            using var store=new NrptStore();
            return await new DnsLease(store).Release(true);
        }
        catch{return false;}
    }
    // Fixed native module, no profile, no execution-policy override. Inputs come
    // exclusively from the protected intent. A child surviving service death
    // must acquire the same writer lock and check the intent before mutation.
    const string Script="""
    $ErrorActionPreference='Stop'
    $WarningPreference='SilentlyContinue'
    $lock=[IO.File]::Open('dns-writer.lock','OpenOrCreate','ReadWrite','None')
    try {
      [Environment]::CurrentDirectory=(Get-Location).Path
      $r=[IO.File]::ReadAllText('dns-lease.json')|ConvertFrom-Json
      if($r.Token -ne $env:OC_TOKEN -or $r.Session -ne $env:OC_SESSION){throw 'stale'}
      Import-Module "$PSHOME\Modules\DnsClient\DnsClient.psd1"
      $tag='OneClash/'+$r.Token
      $ip=[ipaddress]$r.Target.Server
      $zone=[string]$r.Zone
      function Snapshot($item){
        $fields=[ordered]@{}
        foreach($p in $item.CimInstanceProperties|Sort-Object Name){$fields[$p.Name]=$p.Value}
        $bytes=[Text.Encoding]::UTF8.GetBytes(($fields|ConvertTo-Json -Depth 6 -Compress))
        [Convert]::ToBase64String($bytes)
      }
      function MatchesTarget($item){
        (@($item.Namespace).Count -eq 1 -and @($item.Namespace)[0] -eq $zone -and
         @($item.NameServers).Count -eq 1 -and [ipaddress](@($item.NameServers)[0]) -eq $ip)
      }
      function MatchesReceipt($proof){
        ($proof.Count -eq 4 -and $proof[0] -ceq $r.Token -and $proof[1] -ceq $r.Session -and
         ($proof[2] -as [guid]) -and [guid]$proof[2] -ne [guid]::Empty -and $proof[3] -and
         (!$r.Rule -or ($r.Rule -ceq $proof[2] -and $r.Snapshot -ceq $proof[3])))
      }
      function MatchesOwner($item){
        ($r.Rule -and $item.Name -ceq $r.Rule -and $item.Comment -ceq $tag -and
         $item.DisplayName -ceq $tag -and (MatchesTarget $item) -and (Snapshot $item) -ceq $r.Snapshot)
      }
      $local=@(DnsClient\Get-DnsClientNrptRule)
      $effective=@(DnsClient\Get-DnsClientNrptPolicy -Effective)
      if($env:OC_OP -ne 'remove'){
        $svc=Get-ItemProperty HKLM:\SYSTEM\CurrentControlSet\Services\OneClashTunnel
        $vpn=@(Get-NetAdapter|Where-Object {$_.Status -eq 'Up' -and $_.ifIndex -ne $r.Target.Index -and
             ($_.Virtual -or $_.InterfaceDescription -match 'VPN|TAP|TUN|WireGuard|PPP')})
        if($svc.Start -ne 2 -or !$svc.FailureActions -or $vpn.Count -or
           (Get-CimInstance Win32_ComputerSystem).PartOfDomain -or
           (Get-ChildItem HKLM:\SOFTWARE\Microsoft\Enrollments -ErrorAction Stop|Where-Object {(Get-ItemProperty $_.PSPath).ProviderID -like '*MDM*'}) -or
           (Test-Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\DnsPolicyConfig') -or
           [IO.File]::ReadAllText('dns-lab.txt').Trim() -cne $zone){exit 23}
      }
      if($env:OC_OP -eq 'add'){
        $link=@(Get-NetAdapter -InterfaceIndex $r.Target.Index)
        $addresses=@((DnsClient\Get-DnsClientServerAddress -InterfaceIndex $r.Target.Index -AddressFamily IPv4).ServerAddresses)
        if($link.Count -ne 1 -or [guid]$link[0].InterfaceGuid -ne [guid]$r.Target.Id -or
           $link[0].Status -ne 'Up' -or $addresses.Count -ne 1 -or [ipaddress]$addresses[0] -ne $ip){exit 23}
        if([IO.File]::Exists('dns-receipt.txt') -or $local.Count -or $effective.Count -or $r.Stage -ne 'intent'){exit 23}
        $new=DnsClient\Add-DnsClientNrptRule -Namespace @($zone) -NameServers @($ip.ToString()) -Comment $tag -DisplayName $tag -PassThru
        if(!$new.Name){throw 'missing id'}
        $snapshot=Snapshot $new
        $receipt=@($r.Token,$r.Session,$new.Name,$snapshot)
        [IO.File]::WriteAllLines('dns-receipt.next',[string[]]$receipt)
        [IO.File]::Move('dns-receipt.next','dns-receipt.txt')
        [Console]::WriteLine($new.Name)
        [Console]::WriteLine($snapshot)
        exit 0
      }
      if([IO.File]::Exists('dns-receipt.txt')){
        $proof=[IO.File]::ReadAllLines('dns-receipt.txt')
        if(!(MatchesReceipt $proof)){throw 'stale receipt'}
        $r.Rule=$proof[2]
        $r.Snapshot=$proof[3]
      }
      $own=@($local|Where-Object {$_.Comment -ceq $tag -or $_.DisplayName -ceq $tag -or ($r.Rule -and $_.Name -eq $r.Rule)})
      if($own.Count){
        $item=$own[0]
        if($own.Count -ne 1 -or !(MatchesOwner $item)){throw 'ownership'}
      }
      if($env:OC_OP -eq 'check'){
        if($local.Count -ne 1 -or $own.Count -ne 1 -or $effective.Count -ne 1 -or !(MatchesTarget $effective[0])){exit 23}
        exit 0
      }
      if($env:OC_OP -ne 'remove'){throw 'operation'}
      if($own.Count){
        $latest=@(DnsClient\Get-DnsClientNrptRule -Name $item.Name)
        if($latest.Count -ne 1 -or !(MatchesOwner $latest[0])){throw 'changed before removal'}
        DnsClient\Remove-DnsClientNrptRule -Name $item.Name -Force
      }
      if(@(DnsClient\Get-DnsClientNrptRule|Where-Object {$_.Name -eq $r.Rule -or $_.Comment -ceq $tag -or $_.DisplayName -ceq $tag}).Count){throw 'local'}
      if(@(DnsClient\Get-DnsClientNrptPolicy -Effective|Where-Object {$_.Namespace -contains $zone -and $_.NameServers -contains $ip}).Count){throw 'effective'}
    } finally {$lock.Dispose()}
    """;

    async Task<string[]> Run(string op,DnsIntent item,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!item.Valid()||Load()!=item)throw new InvalidDataException();
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")){
            WorkingDirectory=TunService.Data,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",Script})info.ArgumentList.Add(arg);
        info.Environment["PSModulePath"]=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\Modules");
        info.Environment["OC_TOKEN"]=item.Token.ToString();
        info.Environment["OC_SESSION"]=item.Session.ToString();
        info.Environment["OC_OP"]=op;
        using var process=Process.Start(info)??throw new IOException();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(5000);
        var output=process.StandardOutput.ReadToEndAsync(limit.Token);
        var errors=process.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await process.WaitForExitAsync(limit.Token);
            await Task.WhenAll(output,errors);
            if(process.ExitCode==23)throw new DnsConflict();
            if(process.ExitCode!=0)throw new IOException();
            return output.Result.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries);
        }
        finally{if(!process.HasExited)process.Kill(true);}
    }
    public async Task<DnsIntent> Add(DnsIntent item,CancellationToken ct)
    {
        if(await Run("add",item,ct) is not [var id,var snapshot]||!Guid.TryParse(id,out _))throw new IOException();
        return item with{Rule=id,Snapshot=snapshot,Stage="created"};
    }
    public async Task<bool> Effective(DnsIntent item,CancellationToken ct){await Run("check",item,ct);return true;}
    public async Task<bool> Remove(DnsIntent item,CancellationToken ct){await Run("remove",item,ct);return true;}
}
#endif
