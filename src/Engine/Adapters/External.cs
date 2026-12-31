using System.IO.Compression;
using System.Security.Cryptography;

namespace OneClash.Engine;

// V1 grants only an unprivileged loopback forwarder. No control URL, arbitrary
// arguments, working directory, code path or credential comes from the adapter.
internal sealed record ExtensionManifest(int Protocol,string EngineId,string Version,string AdapterId,
    string AdapterVersion,string Arch,string Capability,string EngineSha256,string AdapterSha256)
{
    internal void Check()
    {
        static bool Id(string? s)=>s!=null&&Regex.IsMatch(s,@"\Aext\.[a-z0-9][a-z0-9-]{2,39}\z");
        static bool VersionOk(string? s)=>s!=null&&Regex.IsMatch(s,@"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z");
        static bool Hash(string? s)=>s!=null&&Regex.IsMatch(s,@"\A[a-f0-9]{64}\z");
        if(Protocol!=1||!Id(EngineId)||!Id(AdapterId)||!VersionOk(Version)||!VersionOk(AdapterVersion)||
            Arch!=EngineRelease.Architecture||Capability!="loopback-http-v1"||!Hash(EngineSha256)||!Hash(AdapterSha256))
            throw new UserError("扩展身份、权限、协议或架构不受支持。");
    }
}
internal sealed partial class EngineStore
{
    // Static inspection only. Running even --version must wait for a separate
    // trust decision, a byte-for-byte identical archive, and a verified install.
    internal static async Task<EngineRelease> InspectExtension(string path,CancellationToken ct)
    {
        Safe(path);
        if(WindowsIntegration.IsAdministrator)throw new UserError("请以普通用户身份管理外部适配器。");
        using var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        Digest(input.Length is >0 and <=128_000_000);
        var hash=await Hash(input,ct);input.Position=0;
        using var zip=new ZipArchive(input,ZipArchiveMode.Read);
        Digest(zip.Entries.Count==3&&zip.Entries.All(x=>x.FullName==x.Name&&x.Length>0&&
            (x.ExternalAttributes&1024)==0&&(x.ExternalAttributes>>16&0xf000)!=0xa000));
        async Task<byte[]> ReadEntry(string name,int maximum)
        {
            var file=zip.GetEntry(name)??throw new UserError("适配器包缺少 "+name);
            Digest(file.Length<=maximum);
            using var stream=file.Open();
            var bytes=new byte[checked((int)file.Length)];
            await stream.ReadExactlyAsync(bytes,ct);
            Digest(stream.ReadByte()==-1);
            return bytes;
        }
        var entry=JsonSerializer.Deserialize<ExtensionManifest>(await ReadEntry("manifest.json",4096),Strict)
            ??throw new UserError("缺少适配器清单。");
        entry.Check();
        foreach(var pair in new[]{("engine.exe",entry.EngineSha256),("adapter.exe",entry.AdapterSha256)})
        {
            using var stream=new MemoryStream(await ReadEntry(pair.Item1,64_000_000),false);
            Digest(await Hash(stream,ct)==pair.Item2);Platform(stream);
        }
        return new(entry.EngineId,entry.Version,entry.Arch,"",hash,input.Length,""){Extension=entry};
    }
}

internal sealed partial class EngineWorker
{
    async Task<string> CompileExternal(ExtensionManifest ext,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var token=timeout.Token;
        var generation=Nonce();
        using var adapter=Launch(Path.Combine(Path.GetDirectoryName(_files.Exe)!,"adapter.exe"),["--stdio"],true);
        var errors=adapter.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
        int serial=0;
        async Task<JsonElement> Call(string method,object data)
        {
            int id=++serial;
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new{jsonrpc="2.0",id,method,@params=new{generation,data}});
            var stdin=adapter.StandardInput.BaseStream;
            await stdin.WriteAsync(bytes,token);
            await stdin.WriteAsync(new byte[]{10},token);await stdin.FlushAsync(token);
            var response=new byte[16384];int count=0;
            var stdout=adapter.StandardOutput.BaseStream;
            while(true)
            {
                if(count==response.Length)throw EnginePlan.Unsupported("适配器消息过大");
                var n=await stdout.ReadAsync(response.AsMemory(count),token);
                if(n==0)throw EnginePlan.Unsupported("适配器提前退出");
                count+=n;
                int end=Array.IndexOf(response,(byte)10,0,count);
                if(end<0)continue;
                if(end!=count-1)throw EnginePlan.Unsupported("适配器未按顺序应答");
                break;
            }
            using var doc=JsonDocument.Parse(response.AsMemory(0,count),new JsonDocumentOptions{MaxDepth=8,AllowDuplicateProperties=false});
            var envelope=doc.RootElement;
            if(envelope.ValueKind!=JsonValueKind.Object||envelope.Str("jsonrpc")!="2.0"||envelope.Num("id")!=id||
                envelope.TryGetProperty("error",out _)||envelope.Get("result") is not {ValueKind:JsonValueKind.Object} result||
                result.Str("generation")!=generation)throw EnginePlan.Unsupported("适配器拒绝请求或返回了过期会话");
            return result.Clone();
        }
        try
        {
            var hi=await Call("hello",new{protocol=1});
            if(hi.Num("protocol")!=1||hi.Str("engineId")!=ext.EngineId||hi.Str("version")!=ext.Version||
               hi.Str("adapterId")!=ext.AdapterId||hi.Str("adapterVersion")!=ext.AdapterVersion||
               hi.Str("capability")!=ext.Capability)throw EnginePlan.Unsupported("适配器身份或权限不符");
            var result=await Call("prepare",new{listen=Plan.Port,target=int.Parse(Plan.Text,System.Globalization.CultureInfo.InvariantCulture)});
            string config=result.Str("config");
            if(config.Length is 0 or >4096||config.Contains('\0'))throw EnginePlan.Unsupported("适配器配置无效");
            var closed=await Call("close",new{});
            adapter.StandardInput.Close();
            await adapter.WaitForExitAsync(token);await errors;
            if(adapter.ExitCode!=0||closed.Get("closed").ValueKind!=JsonValueKind.True||
                await adapter.StandardOutput.BaseStream.ReadAsync(new byte[1],token)!=0)
                throw EnginePlan.Unsupported("外部适配器没有正常关闭");
            return config;
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw EnginePlan.Unsupported("适配器超时");}
        catch(Exception e)when(e is JsonException or IOException or InvalidOperationException)
        {throw EnginePlan.Unsupported("适配器协议错误");}
        finally
        {
            // V1 has one in-flight request. EOF cancels the complete generation.
            if(!adapter.HasExited)adapter.Kill(true);
        }
    }
}
