using System.Net.NetworkInformation;

namespace OneClash.Engine;

internal enum TunLink { Absent, Pending, Ready, Unavailable }
internal enum TunStep { Wait, Ready, Retry }
internal readonly record struct TunAdapter(string Name,bool Up,IPAddress[] Addresses);

// Windows can publish the network interface several seconds after the driver
// returns. The controller and the Windows interface must agree before success.
internal static class TunHealth
{
    internal const string Device="OneClash";
    internal const string LegacyFailure="虚拟网卡未能启动，请确认有管理员权限并检查网卡冲突。";
    internal const string Busy="OneClash 网卡仍在使用。请先断开其他正在使用该网卡的连接，再重试。";
    internal const string Missing="内核已启用虚拟网卡，但 Windows 仍未找到对应网卡。请在「设置 → 网络与恢复」修复服务。";
    internal const string Pending="Windows 已找到虚拟网卡，但网卡或 IP 地址还未就绪。请检查网络适配器状态后重试。";
    internal const string Unavailable="无法读取 Windows 网卡状态，请检查网络适配器后重试。";
    internal const string Rejected="内核未能启用虚拟网卡。请在「设置 → 网络与恢复」修复服务，然后重试。";
    internal const string Permission="Windows 拒绝创建虚拟网卡或修改路由。请在「设置 → 网络与恢复」修复服务，并检查系统权限。";
    internal const string Driver="Windows 未能加载虚拟网卡驱动。请检查系统的设备安装限制，并在「设置 → 网络与恢复」修复服务。";
    internal const string Routing="虚拟网卡的路由或地址设置失败。请检查其他 VPN 的路由和地址是否冲突。";
    internal const string LegacyTip="旧版服务未能启用网卡。请在「设置 → 网络与恢复」点「修复」更新服务，再重新连接。";
    internal const string Disabled="虚拟网卡服务已被 Windows 禁用，请在「设置 → 网络与恢复」修复服务。";
    internal const string FamilyFailure="未能确认虚拟网卡的地址、DNS 和接管路由。请关闭其他 VPN 或虚拟网卡后重试，或恢复自动。";
    internal const string PoolFailure="未能验证 IPv6 虚拟地址池，请检查 DNS 和地址范围或恢复自动。";
    internal const string ServiceBusy="虚拟网卡服务暂时无法接入。请检查是否有另一个 OneClash 实例正在连接。";
    internal const string OtherAccount="服务已绑定其他账户，未更改内核。";
    internal const string Unknown="虚拟网卡未能启动。请查看运行日志，或在「设置 → 网络与恢复」修复服务。";
    // Mihomo publishes the adapter some seconds after the driver returns.
    internal static readonly TimeSpan ReadinessWait=TimeSpan.FromSeconds(22);
    // Restoring the previous TUN entry after a failed switch must cover the
    // normal enable request (30s) and readiness window without waiting for the
    // old 8s/15s cutoffs to abort it. Stay below the 45s outer rollback.
    internal static readonly TimeSpan RecoveryWait=TimeSpan.FromSeconds(35);
    internal static CancellationTokenSource RecoveryBudget(CancellationToken stop)
    {
        var budget=CancellationTokenSource.CreateLinkedTokenSource(stop);
        budget.CancelAfter(RecoveryWait);
        return budget;
    }
    internal static async Task<T> Recover<T>(Func<CancellationToken,Task<T>> recover,CancellationToken stop)
    {
        using var budget=RecoveryBudget(stop);
        return await recover(budget.Token).ConfigureAwait(false);
    }

    // Allow only fixed explanations in the shareable diagnostics. Never pass
    // through device paths, addresses or provider-supplied log lines.
    internal static string? Summary(string text)
    {
        // Previously shipped helpers still return the old menu label.
        string current=text.Replace("设置 → 网络」","设置 → 网络与恢复」");
        return current switch
        {
            Busy or Missing or Pending or Unavailable or Rejected or Permission or Driver or Routing
                or AddressPlan.Needs4 or AddressPlan.Needs6 or AddressPlan.Conflict or TunProtocol.Upgrade or FamilyFailure or PoolFailure
                or LegacyTip or Disabled or ServiceBusy or DnsStatus.RepairNotice or TunProtocol.UpgradeService
                or OtherAccount or Unknown=>current,
            _=>null
        };
    }
    // Mihomo reports TUN start failures only through its log and then leaves
    // tun.enable=false. Extract the fixed category; never surface raw log text.
    internal static string? LogFailure(string? line)
    {
        if(string.IsNullOrWhiteSpace(line))return null;
        int index=line.IndexOf("Start TUN listening error:",StringComparison.OrdinalIgnoreCase);
        return index<0?null:CoreFailure(line[index..]);
    }
    internal static string? CoreFailure(string message)
    {
        const string marker="Start TUN listening error:";
        if(!message.StartsWith(marker,StringComparison.OrdinalIgnoreCase))return null;
        var reason=message[marker.Length..];
        bool Has(params string[] parts)=>parts.Any(s=>reason.Contains(s,StringComparison.OrdinalIgnoreCase));
        if(Has("access is denied","permission denied","access denied","requires elevation","拒绝访问","权限不足","需要提升"))return Permission;
        if(Has("already exists","already in use","being used","resource busy","device is busy","正在使用","已存在","正由另一"))return Busy;
        if(Has("route","address","dns server","网关","路由","地址"))return Routing;
        if(Has("driver","wintun.dll","cannot find the file","driver package","驱动","找不到指定的文件"))return Driver;
        return Rejected;
    }

    internal static bool Candidate(string name)
    {
        if(name.Equals(Device,StringComparison.OrdinalIgnoreCase))return true;
        if(!name.StartsWith(Device+" ",StringComparison.OrdinalIgnoreCase))return false;
        var suffix=name.AsSpan(Device.Length+1);
        if(suffix.StartsWith("#"))suffix=suffix[1..];
        return int.TryParse(suffix,NumberStyles.None,CultureInfo.InvariantCulture,out var index)&&index>0;
    }

    internal static TunLink Match(JsonElement tun,IEnumerable<TunAdapter> adapters,bool requireDual=false)
    {
        var device=tun.Str("device");
        if(device.Length>0&&!Candidate(device))return TunLink.Absent;
        var expected=tun.Get("inet4-address").Items()
            .Select(ip=>IPAddress.TryParse(ip.ToString().Split('/')[0],out var value)?value:null)
            .OfType<IPAddress>().ToArray();
        bool present=false;
        foreach(var link in adapters)
        {
            if(!Candidate(link.Name))continue;
            bool exact=link.Name.Equals(device.Length==0?Device:device,StringComparison.OrdinalIgnoreCase);
            // A numbered alias alone cannot establish that this is our device.
            bool identified=expected.Length>0&&link.Addresses.Any(expected.Contains);
            if(!exact&&!identified)continue;
            present=true;
            if(link.Up&&(expected.Length==0||identified)&&(!requireDual||
                identified&&tun.Get("inet6-address").Items().Any(a=>IPAddress.TryParse(a.ToString().Split('/')[0],out var v6)&&
                v6.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6&&!v6.IsIPv6LinkLocal&&link.Addresses.Contains(v6))))
                return TunLink.Ready;
        }
        return present?TunLink.Pending:TunLink.Absent;
    }

    internal static TunLink Inspect(JsonElement tun=default,bool requireDual=false)
    {
        try
        {
            var links=NetworkInterface.GetAllNetworkInterfaces().Where(n=>Candidate(n.Name))
                .Select(n=>new TunAdapter(n.Name,n.OperationalStatus==OperationalStatus.Up,
                    tun.ValueKind==JsonValueKind.Object?n.GetIPProperties().UnicastAddresses.Select(a=>a.Address).ToArray():[]));
            return Match(tun,links,requireDual);
        }
        catch(Exception e) when(e is NetworkInformationException or InvalidOperationException or ObjectDisposedException)
        {return TunLink.Unavailable;}
    }

    internal static async Task WaitForRelease(CancellationToken ct,Func<TunLink>? inspect=null,int pauseMs=200)
    {
        // Never reset, remove or take over a live adapter. Give Wintun a short
        // grace period after the old job and its controller have exited.
        for(int i=0;;i++)
        {
            ct.ThrowIfCancellationRequested();
            if((inspect?.Invoke()??Inspect())!=TunLink.Ready)return;
            if(i>=24)throw new UserError(Busy);
            await Task.Delay(pauseMs,ct).ConfigureAwait(false);
        }
    }

    internal static TunStep Decide(bool enabled,TunLink link,string? issue,TimeSpan elapsed,bool retried)
    {
        if(enabled)
        {
            if(link==TunLink.Ready)return TunStep.Ready;
            if(elapsed.TotalSeconds<22)return TunStep.Wait;
            throw new UserError(link switch{TunLink.Absent=>Missing,TunLink.Pending=>Pending,_=>Unavailable});
        }
        if(issue is Permission or Driver)throw new UserError(issue);
        if(link==TunLink.Ready)
        {
            if(elapsed.TotalSeconds<2.5)return TunStep.Wait;
            throw new UserError(Busy);
        }
        if(elapsed.TotalSeconds<(issue==null?4:1.5))return TunStep.Wait;
        if(!retried)return TunStep.Retry;
        throw new UserError(issue??Rejected);
    }

    // The old host only returned one generic startup message. Release its pipe
    // first, then try a single clean start. Other failures must not be retried.
    internal static async Task<T> Connect<T>(Func<Task<T>> open,Journal log,CancellationToken ct,Func<Task>? settle=null)
    {
        try{return await open().ConfigureAwait(false);}
        catch(UserError error) when(error.Message.StartsWith(LegacyFailure,StringComparison.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var reason=CoreFailure(error.Message[LegacyFailure.Length..].Trim());
            if(reason is Permission or Driver)throw new UserError(reason);
            log.Add("旧版服务未能启动网卡，正在等待释放并重试一次。","warning");
            if(settle==null)
            {
                await Task.Delay(650,ct).ConfigureAwait(false);
                await WaitForRelease(ct).ConfigureAwait(false);
            }
            else await settle().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            try{return await open().ConfigureAwait(false);}
            catch(UserError second) when(second.Message.StartsWith(LegacyFailure,StringComparison.Ordinal))
            {
                var again=CoreFailure(second.Message[LegacyFailure.Length..].Trim());
                throw new UserError(again is null or Rejected?LegacyTip:again);
            }
        }
    }
}
