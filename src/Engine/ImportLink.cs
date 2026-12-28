using Microsoft.Win32;
using System.IO.Pipes;
using System.Security.Principal;
using System.Buffers.Binary;

namespace OneClash.Engine;

internal sealed record ImportLink(string Url,string Title)
{
    const string Key=@"Software\Classes\oneclash",Settings=@"Software\OneClash";
    const string Owner="OneClash Subscription";
    internal const int Limit=12288;
    internal static ImportLink Parse(string raw)
    {
        static UserError Invalid()=>new("订阅导入链接格式无效，请重新复制原始链接。");
        if(raw.Length>Limit||raw.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)||c is '"' or '\\' or '#')||
           !Regex.IsMatch(raw,@"\Aoneclash://install-config/?\?",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw Invalid();
        string? url=null,name=null;
        foreach(var field in raw[(raw.IndexOf('?')+1)..].Split('&'))
        {
            var pair=field.Split('=',2);
            if(pair.Length!=2)throw Invalid();
            var value=Uri.UnescapeDataString(pair[1]);
            if(pair[0]=="url"&&url==null)url=value;
            else if(pair[0]=="name"&&name==null)name=value;
            else throw Invalid();
        }
        if(string.IsNullOrEmpty(url)||url.Length>4096||url.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)||c is '"' or '\\')||
            !url.StartsWith("https://",StringComparison.OrdinalIgnoreCase))throw Invalid();
        var uri=SubscriptionSource.CheckUrl(url);
        if(uri.Fragment!=""||uri.HostNameType==UriHostNameType.Unknown)throw Invalid();
        return new(url,name=="OneVPN"?"OneVPN":uri.IdnHost);
    }
    internal static string Command(string path)=>$"\"{path}\" --uri \"%1\"";
    internal static bool Registered
    {
        get
        {
            using var key=Registry.CurrentUser.OpenSubKey(Key+@"\shell\open\command");
            return string.Equals(key?.GetValue("") as string,Command(Environment.ProcessPath!),StringComparison.OrdinalIgnoreCase);
        }
    }
    internal static void Register(bool enable,bool automatic=false)
    {
        if(Environment.ProcessPath is not {} file||!file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return;
        using var settings=Registry.CurrentUser.CreateSubKey(Settings);
        if(automatic&&settings.GetValue("WebImportDisabled") is 1)return;
        using(var current=Registry.CurrentUser.OpenSubKey(Key))
        {
            if(current!=null&&!Equals(current.GetValue(""),Owner))
            {
                if(automatic)return;
                throw new UserError("此链接类型已被其他应用注册，未覆盖现有设置。");
            }
        }
        if(enable)
        {
            if(!Registered)
            {
                using var root=Registry.CurrentUser.CreateSubKey(Key);
                root.SetValue("",Owner);root.SetValue("URL Protocol","");
                using var icon=root.CreateSubKey("DefaultIcon");icon.SetValue("",$"\"{file}\",0");
                using var command=root.CreateSubKey(@"shell\open\command");command.SetValue("",Command(file));
            }
            settings.DeleteValue("WebImportDisabled",false);
        }
        else
        {
            if(Registered)Registry.CurrentUser.DeleteSubKeyTree(Key,false);
            settings.SetValue("WebImportDisabled",1,RegistryValueKind.DWord);
        }
    }
}

// A second launch forwards the link in memory to the existing, same-user
// desktop instance. There is no shared text file, clipboard or unauthenticated
// local web listener.
internal sealed class LinkInbox : IDisposable
{
    readonly CancellationTokenSource _stop=new();
    readonly string _name;
    readonly Action<ImportLink> _receive;
    internal LinkInbox(string name,Action<ImportLink> receive)
    {
        _name=name;_receive=receive;
        _=Listen(_stop.Token);
    }
    internal static string Address=>"OneClash.Web."+WindowsIdentity.GetCurrent().User!.Value;
    internal static async Task<bool> Send(string name,string raw)
    {
        try
        {
            ImportLink.Parse(raw);
            using var client=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification);
            using var timeout=new CancellationTokenSource(4500);
            var ct=timeout.Token;
            await client.ConnectAsync(ct);
            byte[] data=Encoding.UTF8.GetBytes(raw);
            if(data.Length>ImportLink.Limit)return false;
            var length=BitConverter.GetBytes(data.Length);
            await client.WriteAsync(length,ct);await client.WriteAsync(data,ct);
            var ack=new byte[1];await client.ReadExactlyAsync(ack,ct);return ack[0]==1;
        }
        catch{return false;}
    }
    async Task Listen(CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            try
            {
                using var server=new NamedPipeServerStream(_name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(3500);
                var ct=timeout.Token;
                byte[] prefix=new byte[4];
                await server.ReadExactlyAsync(prefix,ct).ConfigureAwait(false);
                int size=BinaryPrimitives.ReadInt32LittleEndian(prefix);
                if(size<=0||size>ImportLink.Limit)continue;
                var data=new byte[size];await server.ReadExactlyAsync(data,ct).ConfigureAwait(false);
                _receive(ImportLink.Parse(Encoding.UTF8.GetString(data)));
                await server.WriteAsync(new byte[]{1},ct).ConfigureAwait(false);
            }
            catch when(!stop.IsCancellationRequested){await Task.Delay(130).ConfigureAwait(false);}
            catch{return;}
        }
    }
    public void Dispose(){_stop.Cancel();_stop.Dispose();}
}
