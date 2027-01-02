using System.Net.Http.Headers;

namespace OneClash.Engine;

internal sealed partial class EngineProbe
{
    // A batch of official latency probes shares only its own read-only
    // process. Every API request is scoped to one provider, never a selector
    // PUT or a lookup by an unqualified, potentially ambiguous display name.
    internal async Task Delays(string[] names,Action<string,int?> record,CancellationToken ct)
    {
        var first=names.FirstOrDefault(n=>Target(n) is {} target&&!directory.Nodes[target].Group);
        if(names.Length==1||first==null)
        {
            foreach(var name in names)
            {
                ct.ThrowIfCancellationRequested();
                record(name,await Delay(name,ct));
            }
            return;
        }
        await using var worker=await Start(first,ct);
        if(worker==null)
        {
            foreach(var name in names)record(name,null);
            return;
        }
        using var active=observe?.Invoke(worker);
        using var api=worker.DelayClient();
        int next=-1;
        async Task Send()
        {
            for(int i;(i=Interlocked.Increment(ref next))<names.Length;)
            {
                ct.ThrowIfCancellationRequested();
                var key=names[i];
                int? value=null;
                if(Target(key) is {} target&&Compatible(worker.Plan.Catalog,key,target)&&
                    SampleScope.SameGeneration(directory,worker.Plan.Catalog,target))
                {
                    var node=directory.Nodes[target];
                    if(node.Group||node.RawName is "." or "..")value=await Delay(key,ct);
                    else value=await worker.LookupDelay(api,node,settings,ct);
                }
                ct.ThrowIfCancellationRequested();
                record(key,value);
            }
        }
        await Task.WhenAll(Enumerable.Range(0,Math.Min(names.Length,settings.Parallelism)).Select(_=>Send()));
    }
}

internal sealed partial class EngineWorker
{
    internal HttpClient DelayClient()
    {
        var client=new HttpClient(new SocketsHttpHandler{UseProxy=false,UseCookies=false,
            AllowAutoRedirect=false,ConnectCallback=ConnectController})
            {BaseAddress=_api.BaseAddress,Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=64*1024};
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",Plan.Secret);
        return client;
    }

    internal async Task<int?> LookupDelay(HttpClient api,Node member,Preferences settings,CancellationToken ct)
    {
        string raw=Uri.EscapeDataString(member.RawName);
        string path=member.Provider is {} source?
            "providers/proxies/"+Plan.SourceAliases![source]+"/"+raw+"/healthcheck":"proxies/"+raw+"/delay";
        path+="?url="+Uri.EscapeDataString(settings.TestUrl)+"&timeout="+settings.Timeout+"&expected=200-299";
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(settings.Timeout+1000);
        try
        {
            using var reply=await api.GetAsync(path,limit.Token);
            if(reply.StatusCode==HttpStatusCode.NotFound)return null;
            if(reply.StatusCode==HttpStatusCode.GatewayTimeout)return -1;
            if(reply.StatusCode!=HttpStatusCode.OK)return 0;
            if(!Alive)throw EnginePlan.Unsupported("测速内核已停止");
            using var value=DecodeControl(HttpMethod.Get,await reply.Content.ReadAsByteArrayAsync(limit.Token))!;
            var ms=value.RootElement.Num("delay");
            return ms is >0 and <65536?(int)ms:0;
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){return -1;}
        catch(HttpRequestException)when(Alive){return 0;}
    }
}
