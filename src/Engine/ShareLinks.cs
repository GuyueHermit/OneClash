using YamlDotNet.RepresentationModel;
using static OneClash.Engine.YamlTools;
using Mapping=YamlDotNet.RepresentationModel.YamlMappingNode;
using Sequence=YamlDotNet.RepresentationModel.YamlSequenceNode;

namespace OneClash.Engine;

// Local conversion for common URI subscription formats. Unsupported protocols fail visibly.
internal static class ShareLinks
{
    static string Unescape(string s)=>Uri.UnescapeDataString(s);
    static string Decode(string s)
    {
        s=s.Trim().Replace('-','+').Replace('_','/');
        return new UTF8Encoding(false,true).GetString(Convert.FromBase64String(s.PadRight((s.Length+3)/4*4,'=')));
    }
    static string[] Split(string s,char c)
    {
        int pos=s.IndexOf(c);
        return pos<0 ? [s,""] : [s[..pos],s[(pos+1)..]];
    }
    static bool StartsWithLink(string s)=>Regex.IsMatch(s,@"^[a-zA-Z][a-zA-Z0-9+.-]{0,24}://");
    public static Mapping Parse(string raw)
    {
        raw=raw.Trim().TrimStart('\uFEFF');
        if(Encoding.UTF8.GetByteCount(raw)>SubscriptionSource.Limit) throw new UserError("配置超过 8 MiB。");
        if(!raw.Contains(':') && raw.Length>12)
        {
            try { raw=Decode(string.Concat(raw.Where(c=>!char.IsWhiteSpace(c)))).Trim().TrimStart('\uFEFF'); }
            catch(Exception ex) when(ex is FormatException or DecoderFallbackException) { }
        }
        var first=raw.Split('\n',8).Select(s=>s.Trim()).FirstOrDefault(s=>s.Length>0&&!s.StartsWith('#'));
        if(first==null || !StartsWithLink(first)) return Read(raw);
        var nodes=new Sequence();
        var names=new HashSet<string>(StringComparer.Ordinal);
        int line=0,skipped=0;
        foreach(string url in raw.Split(['\n','\r'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            line++;
            if(url.StartsWith('#')) continue;
            if(url.Length>65536||nodes.Children.Count>=10000) throw new UserError("节点链接过长或数量超过限制。");
            if(!StartsWithLink(url)) { skipped++; continue; }
            try
            {
                var type=url[..url.IndexOf(':')].ToLowerInvariant();
                Mapping? node=type switch {
                    "ss" => ParseSs(url[5..]),
                    "vmess" => ParseVmess(url[8..]),
                    "vless" or "trojan" or "hysteria2" or "hy2" or "anytls" or "tuic" or "socks5" or "socks" or "http" or "https" => ParseUri(url),
                    _=>null
                };
                if(node==null) { skipped++; continue; }
                var stem=node.Text("name").Trim();
                if(stem.Length==0) stem=node.Text("type").ToUpperInvariant()+" "+(nodes.Children.Count+1);
                string name=stem;
                for(int n=2;!names.Add(name);n++) name=$"{stem} ({n})";
                node.Set("name",S(name));
                nodes.Add(node);
            }
            catch(Exception ex) when (ex is not UserError)
            { throw new UserError($"第 {line} 个节点链接格式错误，请检查或改用完整的 Clash YAML。"); }
        }
        if(nodes.Children.Count==0) throw new UserError("此订阅不包含可识别的节点。请改用 Clash / Mihomo 格式。");
        var output=new Mapping{{"proxies",nodes}};
        if(skipped>0) output.Set("x-oneclash-skipped",N(skipped));
        return output;
    }
    static Mapping Create(string name,string type,string server,int port)
    {
        if(server.Length==0 || port is <1 or >65535) throw new FormatException();
        return new Mapping{{"name",S(name)},{"type",S(type)},{"server",S(server.Trim('[',']'))},{"port",N(port)},{"udp",B(true)}};
    }
    static Dictionary<string,string> Query(string q)
    {
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var field in q.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries))
        {
            var kv=Split(field,'=');
            result[Unescape(kv[0])]=Unescape(kv[1]);
        }
        return result;
    }

    static Mapping ParseSs(string value)
    {
        var pair=Split(value,'#');
        var field=Split(pair[0],'?');
        string conn=field[0].TrimEnd('/');
        if(!conn.Contains('@')) conn=Decode(Unescape(conn));
        int at=conn.LastIndexOf('@');
        var user=Unescape(conn[..at]);
        if(!user.Contains(':')) user=Decode(user);
        var creds=Split(user,':');
        var uri=new Uri("ss://"+conn[(at+1)..]);
        var node=Create(Unescape(pair[1]),"ss",uri.Host,uri.Port);
        node.Add("cipher",S(creds[0]));
        node.Add("password",S(creds[1]));
        var q=Query(field[1]);
        if(q.TryGetValue("plugin",out var plugin))
        {
            var args=plugin.Split(';');
            bool obfs=args[0] is "obfs-local" or "simple-obfs" or "obfs";
            node.Add("plugin",S(obfs?"obfs":args[0]));
            var opts=new Mapping();
            foreach(var opt in args.Skip(1).Where(a=>a.Length>0))
            {
                var item=Split(opt,'=');
                var key=item[0] switch { "obfs"=>"mode","obfs-host"=>"host",_=>item[0] };
                opts.Set(key,item[1].Length==0 ? B(true) : S(item[1]));
            }
            node.Add("plugin-opts",opts);
        }
        return node;
    }
    static Mapping ParseVmess(string value)
    {
        using var doc=JsonDocument.Parse(Decode(Split(value,'#')[0]));
        string G(string key,string fallback="")=>doc.RootElement.TryGetProperty(key,out var v)&&v.ToString().Length>0?v.ToString():fallback;
        var node=Create(G("ps"),"vmess",G("add"),int.Parse(G("port")));
        node.Add("uuid",S(G("id")));
        node.Add("alterId",N(int.Parse(G("aid","0"))));
        node.Add("cipher",S(G("scy","auto")));
        node.Add("tls",B(G("tls")=="tls"));
        if(G("sni",G("host")).Length>0) node.Add("servername",S(G("sni",G("host"))));
        if(G("fp").Length>0) node.Add("client-fingerprint",S(G("fp")));
        if(G("alpn").Length>0) node.Add("alpn",Strings(G("alpn").Split(',')));
        Network(node,G("net","tcp"),G("path","/"),G("host"),G("path"),G("type"));
        return node;
    }

    static void Network(Mapping node,string network,string path,string host,string service,string header)
    {
        if(network=="tcp" && header=="http") network="http";
        if(network is "tcp" or "") return;
        node.Set("network",S(network));
        switch(network)
        {
            case "ws":
                var ws=new Mapping{{"path",S(path)}};
                if(host.Length>0) ws.Add("headers",new Mapping{{"Host",S(host)}});
                node.Set("ws-opts",ws);
                break;
            case "grpc":
                node.Set("grpc-opts",new Mapping{{"grpc-service-name",S(service)}});
                break;
            case "h2":
                node.Set("h2-opts",new Mapping{{"host",Strings(host.Split(','))},{"path",S(path)}});
                break;
            case "http":
                var http=new Mapping{{"path",Strings([path])}};
                if(host.Length>0) http.Add("headers",new Mapping{{"Host",Strings(host.Split(','))}});
                node.Set("http-opts",http);
                break;
            case "httpupgrade":
                node.Set("network",S("ws"));
                node.Set("ws-opts",new Mapping{{"path",S(path)},{"headers",new Mapping{{"Host",S(host)}}},{"v2ray-http-upgrade",B(true)}});
                break;
        }
    }
    static Mapping ParseUri(string link)
    {
        var uri=new Uri(link);
        var q=Query(uri.Query);
        string Get(string key,string fallback="")=>q.TryGetValue(key,out var v)?v:fallback;
        bool On(string key)=> Get(key).ToLowerInvariant() is "true" or "1";
        string type=uri.Scheme switch { "hy2"=>"hysteria2","socks"=>"socks5","https"=>"http",_=>uri.Scheme };
        var node=Create(Unescape(uri.Fragment.TrimStart('#')),type,uri.Host,uri.Port<0?443:uri.Port);
        var account=Unescape(uri.UserInfo);
        if(account.Length==0 && type is not ("socks5" or "http")) throw new FormatException();
        var user=Split(uri.UserInfo,':');
        string sni=Get("sni",Get("peer"));
        if(sni.Length>0) node.Set(type=="vless"?"servername":"sni",S(sni));
        if(On("insecure")||On("allowInsecure")) node.Set("skip-cert-verify",B(true));
        if(Get("alpn").Length>0) node.Set("alpn",Strings(Get("alpn").Split(',')));
        if(Get("fp").Length>0) node.Set("client-fingerprint",S(Get("fp")));
        switch(type)
        {
            case "vless":
                node.Add("uuid",S(account));
                node.Add("tls",B(Get("security") is "tls" or "reality"));
                if(Get("flow").Length>0) node.Add("flow",S(Get("flow")));
                if(Get("pbk").Length>0)
                {
                    node.Add("reality-opts",new Mapping{{"public-key",S(Get("pbk"))},{"short-id",S(Get("sid"))}});
                    if(node.Get("client-fingerprint")==null) node.Set("client-fingerprint",S("chrome"));
                }
                break;
            case "tuic":
                node.Add("uuid",S(Unescape(user[0])));
                node.Add("password",S(Unescape(user[1])));
                node.Add("congestion-controller",S(Get("congestion_control","cubic")));
                node.Add("udp-relay-mode",S(Get("udp_relay_mode","native")));
                break;
            case "socks5": case "http":
                if(account.Length>0)
                {
                    node.Add("username",S(Unescape(user[0])));
                    node.Add("password",S(Unescape(user[1])));
                }
                if(uri.Scheme=="https"||On("tls")) node.Set("tls",B(true));
                break;
            default:
                node.Add("password",S(account));
                if(type=="hysteria2")
                    foreach(string key in new[]{"obfs","obfs-password","mport"})
                        if(Get(key).Length>0) node.Add(key=="mport"?"ports":key,S(Get(key)));
                break;
        }
        if(type is "vless" or "trojan")
            Network(node,Get("type","tcp"),Get("path","/"),Get("host"),Get("serviceName"),Get("headerType"));
        return node;
    }
}
