using System.Text.Json.Serialization;

namespace OneClash.Engine;

internal static class ProductInfo
{
    public const string Version = "2.0.5";
    public static string CoreVersion=>MihomoLock.Factory.Release.Tag;
    public static string CoreSha256=>MihomoLock.Factory.Digest.ToUpperInvariant();
    public static string CoreFolder=>MihomoLock.Factory.Release.Key;
    public static string CoreBuild=>CoreVersion+" · 官方版";
#if ONECLASH_ARM64
    public const string Platform="ARM64", Rid="win-arm64", CoreArch="arm64", CoreAsset="arm64";
#else
    public const string Platform="x64", Rid="win-x64", CoreArch="amd64", CoreAsset="amd64-v1";
#endif
    public const string ReleaseApi = "https://api.github.com/repos/MetaCubeX/mihomo/releases/latest";
    public const string DefaultTestUrl = "https://www.gstatic.com/generate_204";
    public const string DefaultBypass = "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.2?.*;172.30.*;172.31.*;192.168.*;[::1];<local>";
}

internal enum Transport { SystemProxy, Tun, Local }
internal enum Routing { Rule, Global, Direct }
internal enum Appearance { Auto, Light, Dark }

internal sealed record Preferences
{
    public Transport Transport { get; init; } = Transport.SystemProxy;
    public Routing Mode { get; init; } = Routing.Rule;
    public Appearance Theme { get; init; } = Appearance.Light;
    public int Port { get; init; } = 7897;
    // Missing in older vaults. The default recovers automatically on conflicts.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool FixedPort { get; init; }
    public bool Autostart { get; init; }
    public bool Silent { get; init; }
    public bool AutoConnect { get; init; }
    public bool KeepInTray { get; init; } = true;
    public bool ShowNotifications { get; init; } = true;
    public bool Reconnect { get; init; } = true;
    public bool DisconnectOnSwitch { get; init; }
    public bool UpdateViaProxy { get; init; }
    public string Bypass { get; init; } = ProductInfo.DefaultBypass;
    public bool AllowLan { get; init; }
    public string LanUser { get; init; } = "oneclash";
    public string LanPassword { get; init; } = "";
    // Kept on the v1 pipe for existing tunnel services. Never a user policy.
    public bool Ipv6 { get; init; } = true;
    public bool TcpConcurrent { get; init; } = true;
    public bool IdentifyProcesses { get; init; } = true;
    public bool UnifiedDelay { get; init; } = true;
    public bool Sniff { get; init; }
    public string DnsServers { get; init; } = "";
    public string TunStack { get; init; } = "mixed";
    // Older clients omitted false. Missing means safe TUN DNS, both explicit
    // values must now survive a vault save and a trip through the service pipe.
    public bool TunRealDns { get; init; } = true;
    public bool StrictRoute { get; init; } = true;
    public int Mtu { get; init; } = 1500;
    public string TestUrl { get; init; } = ProductInfo.DefaultTestUrl;
    public int Timeout { get; init; } = 5000;
    public int Parallelism { get; init; } = 6;
    public string Level { get; init; } = "info";
    public bool AutoGeo { get; init; }

    // Three-way merge at commit, never overwrite a newer tray/hotkey change
    // just because a settings panel was open. A conflict leaves the draft open.
    internal Preferences Merge(Preferences original,Preferences draft)
    {
        T Pick<T>(T before,T edit,T now)
        {
            var same=EqualityComparer<T>.Default;
            if(same.Equals(edit,before))return now;
            if(same.Equals(now,before)||same.Equals(now,edit))return edit;
            throw new UserError("此项已在其他位置修改。已保留当前值，请重新打开后选择。");
        }
        return this with
        {
            Transport=Pick(original.Transport,draft.Transport,Transport),
            Mode=Pick(original.Mode,draft.Mode,Mode),
            Theme=Pick(original.Theme,draft.Theme,Theme),
            Port=Pick(original.Port,draft.Port,Port),
            FixedPort=Pick(original.FixedPort,draft.FixedPort,FixedPort),
            Autostart=Pick(original.Autostart,draft.Autostart,Autostart),
            Silent=Pick(original.Silent,draft.Silent,Silent),
            AutoConnect=Pick(original.AutoConnect,draft.AutoConnect,AutoConnect),
            KeepInTray=Pick(original.KeepInTray,draft.KeepInTray,KeepInTray),
            ShowNotifications=Pick(original.ShowNotifications,draft.ShowNotifications,ShowNotifications),
            Reconnect=Pick(original.Reconnect,draft.Reconnect,Reconnect),
            DisconnectOnSwitch=Pick(original.DisconnectOnSwitch,draft.DisconnectOnSwitch,DisconnectOnSwitch),
            UpdateViaProxy=Pick(original.UpdateViaProxy,draft.UpdateViaProxy,UpdateViaProxy),
            Bypass=Pick(original.Bypass,draft.Bypass,Bypass),
            AllowLan=Pick(original.AllowLan,draft.AllowLan,AllowLan),
            LanUser=Pick(original.LanUser,draft.LanUser,LanUser),
            LanPassword=Pick(original.LanPassword,draft.LanPassword,LanPassword),
            Ipv6=Pick(original.Ipv6,draft.Ipv6,Ipv6),
            TcpConcurrent=Pick(original.TcpConcurrent,draft.TcpConcurrent,TcpConcurrent),
            IdentifyProcesses=Pick(original.IdentifyProcesses,draft.IdentifyProcesses,IdentifyProcesses),
            UnifiedDelay=Pick(original.UnifiedDelay,draft.UnifiedDelay,UnifiedDelay),
            Sniff=Pick(original.Sniff,draft.Sniff,Sniff),
            DnsServers=Pick(original.DnsServers,draft.DnsServers,DnsServers),
            TunStack=Pick(original.TunStack,draft.TunStack,TunStack),
            TunRealDns=Pick(original.TunRealDns,draft.TunRealDns,TunRealDns),
            StrictRoute=Pick(original.StrictRoute,draft.StrictRoute,StrictRoute),
            Mtu=Pick(original.Mtu,draft.Mtu,Mtu),
            TestUrl=Pick(original.TestUrl,draft.TestUrl,TestUrl),
            Timeout=Pick(original.Timeout,draft.Timeout,Timeout),
            Parallelism=Pick(original.Parallelism,draft.Parallelism,Parallelism),
            Level=Pick(original.Level,draft.Level,Level),
            AutoGeo=Pick(original.AutoGeo,draft.AutoGeo,AutoGeo)
        };
    }

    internal static void ValidateTarget(string value,string label)
    {
        var url=SubscriptionSource.CheckUrl(value,label);
        if(Encoding.UTF8.GetByteCount(value)>4096||value.Contains('#')||url.Fragment.Length!=0)
            throw new UserError(label+"最长 4096 字节，不能包含 # 片段。");
    }
    internal void ValidatePort()
    {
        if(Port is <1024 or >65535)throw new UserError("请在「设置 → 网络与恢复」将混合端口设为 1024 到 65535。");
    }
    public void Validate()
    {
        ValidatePort();
        if (Mtu is < 1280 or > 9000) throw new UserError("MTU 应在 1280 到 9000 之间。");
        if (Timeout is < 1000 or > 30000) throw new UserError("测速超时应在 1 到 30 秒之间。");
        if (Parallelism is < 1 or > 24) throw new UserError("测速并发数应在 1 到 24 之间。");
        if (TunStack is not ("mixed" or "system" or "gvisor")) throw new UserError("未知的 TUN 协议栈。");
        if (Level is not ("info" or "warning" or "error" or "debug" or "silent")) throw new UserError("未知的日志级别。");
        if (AllowLan && (!Regex.IsMatch(LanUser, @"^[a-zA-Z0-9_.-]{1,48}$") ||
            LanPassword.Length is < 12 or > 128 || LanPassword.Any(c => c is < '!' or > '~' or ':')))
            throw new UserError("局域网账号只能使用字母、数字、点、横杠或下划线。密码需为 12–128 位可见英文字符，不能含冒号或空格。");
        if (Bypass.Length>4096 || Bypass.Any(char.IsControl)) throw new UserError("绕过列表过长或含有无效字符。");
        ValidateTarget(TestUrl,"测速地址");
        if (DnsServers.Length>2048 || DnsServers.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries).Length>12)
            throw new UserError("DNS 服务器列表过长。");
    }
}

[Flags] internal enum QuotaPart { None=0, Upload=1, Download=2, Total=4, Expiry=8 }
internal sealed record Quota(long Upload = 0, long Download = 0, long Total = 0, long Expires = 0)
{
    // Old profiles used zero for both "missing" and "0". Never invent a report
    // date or an explicit zero for those legacy entries.
    public DateTimeOffset? Reported { get; init; }
    public QuotaPart Parts { get; init; }
    [JsonIgnore] public bool HasTotal=>Total>0||Parts.HasFlag(QuotaPart.Total);
    [JsonIgnore] public bool HasUpload=>Upload>0||Parts.HasFlag(QuotaPart.Upload);
    [JsonIgnore] public bool HasDownload=>Download>0||Parts.HasFlag(QuotaPart.Download);
    [JsonIgnore] public bool HasUsed=>HasUpload&&HasDownload;
    [JsonIgnore] public long Used => (long)Math.Min((decimal)long.MaxValue, (decimal)Upload + Download);
    [JsonIgnore] public bool Expired => Expires > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() > Expires;
}

internal sealed record OverrideRule(string Type, string Match, string Target, bool Enabled = true)
{
    [JsonIgnore] public string Text => $"{Type},{Match},{Target}" + (Type is "IP-CIDR" or "IP-CIDR6" ? ",no-resolve" : "");
    public void Validate()
    {
        if (Type is not ("DOMAIN" or "DOMAIN-SUFFIX" or "DOMAIN-KEYWORD" or "PROCESS-NAME" or "PROCESS-PATH" or "IP-CIDR" or "IP-CIDR6" or "DST-PORT" or "SRC-IP-CIDR"))
            throw new UserError("不支持该规则类型。");
        if (string.IsNullOrWhiteSpace(Match) || string.IsNullOrWhiteSpace(Target)
            || (Match + Target).Any(c => c == ',' || char.IsControl(c)) || Match.Length > 1024)
            throw new UserError("匹配内容与策略不能为空，也不能包含逗号或控制符。");
    }
}
internal enum TunFamily { Auto,Dual,V4 }
internal sealed partial record Profile
{
    // Keep invalid/unknown values from making an entire vault unreadable.
    [JsonIgnore] public TunFamily Family {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? TunIPv6
    {
        get=>Family is TunFamily.Dual or TunFamily.V4?JsonSerializer.SerializeToElement(Family.ToString()):null;
        init=>Family=value is {ValueKind:JsonValueKind.String}?value.Value.GetString() switch
            {"Dual"=>TunFamily.Dual,"V4"=>TunFamily.V4,_=>TunFamily.Auto}:TunFamily.Auto;
    }
    // In-memory only, set by a client that negotiated provider proofs on the service pipe.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public EngineRules? RuleSnapshot {get;init;}
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = "";
    public string Url { get; init; } = "";
    public string Body { get; init; } = "";
    public string Previous { get; init; } = "";
    public int UpdateMinutes { get; init; } = 360;
    public Quota Quota { get; init; } = new();
    public string UserAgent { get; init; } = "";
    public string ETag { get; init; } = "";
    public DateTimeOffset? LastModified { get; init; }
    public DateTimeOffset Updated { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset? LastAttempt { get; init; }
    public int ConsecutiveFailures { get; init; }
    public string Error { get; init; } = "";
    public Dictionary<string,string> Selection { get; init; } = [];
    public List<string> Stars { get; init; } = [];
    public List<OverrideRule> Overrides { get; init; } = [];
    [JsonIgnore] public bool Remote => Url.Length > 0;
    [JsonIgnore] public DateTimeOffset? NextUpdate => !Remote || UpdateMinutes<=0 ? null :
        (LastAttempt is { } last && Error.Length>0
            ? last.AddMinutes(Math.Min(UpdateMinutes, RetryMinutes(ConsecutiveFailures))) : Updated.AddMinutes(UpdateMinutes));
    internal static int RetryMinutes(int failures)=>failures switch { <=1=>5,2=>10,3=>20,4=>40,_=>60 };

    public void Check()
    {
        if (!Guid.TryParseExact(Id, "N", out _) || string.IsNullOrWhiteSpace(Title) || Title.Length>96 || Title.Any(char.IsControl))
            throw new UserError("请填写 1–96 个字符的配置名称。");
        if (Remote) SubscriptionSource.CheckUrl(Url);
        if (UserAgent.Length>180 || UserAgent.Any(c=> c<' ' || c>'~')) throw new UserError("User-Agent 只接受可见英文字符。");
        if (UpdateMinutes!=0 && UpdateMinutes is < 15 or > 43200) throw new UserError("更新间隔应为 15 分钟到 30 天，或选手动更新。");
        if (string.IsNullOrWhiteSpace(Body)) throw new UserError("配置文件是空的。");
        foreach(var rule in Overrides) rule.Validate();
    }
}
internal sealed record InstalledCore(string Version, string Digest);
#if !ONECLASH_TUNNEL
internal readonly record struct ShortcutKey(Key Key,ModifierKeys Modifiers=ModifierKeys.None,bool Global=false);
internal sealed record PortChange(int From,int To);
internal sealed record ClientState
{
    internal const int CurrentFormat=2;
    public int MihomoFormat {get;init;}
    public Preferences Settings { get; init; } = new();
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public PortChange? LastPortChange { get; init; }
    public ClientState WithSettings(Preferences settings,int requestedPort)=>this with
    {
        Settings=settings,
        LastPortChange=requestedPort==settings.Port?LastPortChange:new(requestedPort,settings.Port)
    };
    // Desktop-only bindings must never enter the privileged tunnel protocol.
    // An absent entry follows the default, while Key.None explicitly disables it.
    public bool NodeCards { get; init; }=true;
    // Node cards are now the default presentation. Keep an explicit choice of
    // the compact list across launches while older state adopts the new layout.
    public bool NodeCardsChosen { get; init; }
    public bool ShowIllustration { get; init; }=true;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoTunDns { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool SystemHeadings { get; init; }
    public Dictionary<string,ShortcutKey> Shortcuts { get; init; }=[];
    public string? ActiveId { get; init; }
    public List<Profile> Profiles { get; init; } = [];
    public InstalledCore? Upgrade { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public DesktopEngines? Engines {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public EngineVisit? LastEngine {get;init;}
    [JsonIgnore] public Profile? Active => Profiles.FirstOrDefault(x=>x.Id==ActiveId);
    public ClientState Put(Profile next, bool activate = false)
    {
        var items = Profiles.ToList();
        var idx=items.FindIndex(p=>p.Id==next.Id);
        if (idx>=0) items[idx]=next; else items.Add(next);
        return this with { Profiles=items, ActiveId=activate || ActiveId==null ? next.Id : ActiveId };
    }
    public ClientState Remove(string id)
    {
        var items=Profiles.Where(p=>p.Id!=id).ToList();
        return this with { Profiles=items, ActiveId=ActiveId==id ? items.FirstOrDefault()?.Id : ActiveId };
    }
}

#endif
internal sealed record Node(string Name, string Type, string[] Members, string Now, int? Delay = null,
    string? Provider = null, bool Hidden = false)
{
    internal static string SourceKey(string provider,string raw)=>"⟦"+provider.Replace("⟧","⟧⟧")+"⟧ "+raw;
    internal string RawName=>Provider is {} source&&Name.StartsWith(SourceKey(source,""),StringComparison.Ordinal)
        ? Name[SourceKey(source,"").Length..] : Name;
    internal string RouteKey=>Provider is {} source?SourceKey(source,RawName):Name;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Restriction {get;init;}
    public bool Group => Members.Length>0 || Type.ToLowerInvariant() is "selector" or "select" or "urltest" or "url-test" or "fallback" or "load-balance" or "loadbalance" or "relay";
    // Only URLTest and Fallback support both fixing a member and clearing the override.
    public bool Automatic => Type.ToLowerInvariant() is "url-test" or "urltest" or "fallback";
    public bool Selectable => Type.ToLowerInvariant() is "selector" or "select" || Automatic;
    public bool Accepts(string choice)=>Selectable && (choice.Length==0 ? Automatic : !string.IsNullOrWhiteSpace(choice)&&Members.Contains(choice));
    public bool BuiltIn => Name is "DIRECT" or "REJECT" or "REJECT-DROP" or "PASS" or "PASS-RULE" or "COMPATIBLE" or "GLOBAL";
}
internal sealed record Policy(string Kind,string Match,string Target,int Index);
internal sealed record Flow(string Id,string Host,string Ip,string Port,string Application,string Network,
                            string Rule,string Chain,long Down,long Up,DateTimeOffset Start);
internal sealed record UsageCounter(long Epoch,string Node,string Provider,string App,long Down,long Up);
internal sealed record UsageSnapshot(long Epoch,UsageCounter[] Values);
internal sealed record Traffic(long Down, long Up, long Memory, int Count, IReadOnlyList<Flow> Flows)
{
    // An old service or desktop must still be able to read the v1 record.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public UsageSnapshot? Usage {get;init;}
    public static readonly Traffic Zero = new(0,0,0,0,[]);
}
internal sealed record Sample(double Down, double Up, DateTimeOffset When);
internal sealed class UserError(string message,Exception? inner=null) : Exception(message,inner)
{
    internal bool Incompatible {get;init;}
    internal bool RequiresSelection {get;init;}
}
internal sealed record JournalEntry(DateTime Time, string Level, string Message);
internal sealed class Journal
{
    private readonly Queue<JournalEntry> _lines = new();
    private readonly object _sync = new();
    private int _version;
    public int Version => Volatile.Read(ref _version);
    public JournalEntry[] Read()=>Read(out _);
    public JournalEntry[] Read(out int version)
    {
        lock(_sync){version=_version;return _lines.ToArray();}
    }
    public JournalEntry[] Drain() {lock(_sync){var entries=_lines.TakeLast(150).ToArray();_lines.Clear();return entries;}}
    public void Clear() { lock(_sync) { _lines.Clear(); _version++; } }
    public void Add(string message, string level = "info")
    {
        var m=Clean(message);
        if (string.IsNullOrWhiteSpace(m)) return;
        lock(_sync)
        {
            while (_lines.Count>=800) _lines.Dequeue();
            _lines.Enqueue(new(DateTime.Now, level, m));
            _version++;
        }
    }
    public static string Clean(string s)
    {
        var m = s.Length>3000 ? s[..3000] : s;
        m=Regex.Replace(m,@"\x1B\[[0-9;]*m","");
        m=Regex.Replace(m,@"(?i)[a-z][a-z0-9+.-]{1,18}://[^\s""'<>]+","[地址已隐藏]");
        m=Regex.Replace(m,@"(?i)\b(authorization|token|password|passwd|secret|uuid|private-key|api[_-]?key)\s*[:=]\s*.*","$1=•••");
        m=Regex.Replace(m,@"(?i)\b[a-f\d]{8}-(?:[a-f\d]{4}-){3}[a-f\d]{12}\b","[标识已隐藏]");
        return m.Replace('\r',' ').Replace('\n',' ').Trim();
    }
    public static string Friendly(Exception ex) => ex switch
    {
        UserError => ex.Message,
        OperationCanceledException => "操作超时或已取消，请检查网络后重试。",
        UnauthorizedAccessException => "没有权限执行该操作，请检查文件权限或管理员状态。",
        HttpRequestException => "网络请求未完成，请检查网络、证书或服务地址。",
        IOException => "读写文件失败，请检查可用空间和文件权限。",
        _ => "操作失败，请重试。"+ Clean(ex.Message)
    };
}
