using System.Net.Sockets;
using static OneClash.Engine.YamlTools;

namespace OneClash.Engine;

// A probe owns its own worker, listener, secret and job. No path to the live
// selector or to the system HTTP proxy is available to the measurement client.
internal sealed class EngineProbe(EngineStore store,EnginePackage package,Profile profile,Preferences settings,Catalog directory)
{
    async Task<EngineWorker?> Start(string name,CancellationToken ct)
    {
        if(!directory.Nodes.TryGetValue(name,out var node)||node.Restriction!=null||node.BuiltIn||node.Provider!=null||name.Contains(','))return null;
        var src=ShareLinks.Parse(EngineRules.Materialize(profile).Body);
        src.Set("rules",Strings(["MATCH,"+name]));
        var probe=profile with{Body=src.ToYaml(),Overrides=[],RuleSnapshot=null};
        var worker=await EngineWorker.Prepare(store,package,probe,settings with{Transport=Transport.Local,Mode=Routing.Rule},ct);
        try
        {
            if(!SampleScope.SameMember(directory,worker.Plan.Catalog,name))
            {await worker.DisposeAsync();return null;}
            await worker.Start(ct);
            return worker;
        }
        catch{await worker.DisposeAsync();throw;}
    }
    static HttpClient Client(EngineWorker owner)=>new(new SocketsHttpHandler
    {
        UseCookies=false,AllowAutoRedirect=false,UseProxy=true,MaxResponseDrainSize=0,
        Proxy=new WebProxy(new Uri("socks5://127.0.0.1:"+owner.Plan.Port),false),
        ConnectCallback=async (context,ct)=>
        {
            if(context.DnsEndPoint.Host!="127.0.0.1"||context.DnsEndPoint.Port!=owner.Plan.Port)
                throw new IOException("测速入口已变化。");
            var sock=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            try
            {
                await sock.ConnectAsync(IPAddress.Loopback,owner.Plan.Port,ct);
                if(!owner.Owns())throw new IOException("测速内核已停止。");
                return new NetworkStream(sock,true);
            }
            catch{sock.Dispose();throw;}
        }
    }){Timeout=Timeout.InfiniteTimeSpan};

    static async Task<int> Head(HttpClient http,string url,int timeout,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        using var request=new HttpRequestMessage(HttpMethod.Head,url);
        var watch=Stopwatch.StartNew();
        try
        {
            using var reply=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
            return reply.IsSuccessStatusCode?Math.Max(1,(int)watch.ElapsedMilliseconds):0;
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){return -1;}
        catch(HttpRequestException){return 0;}
    }
    internal async Task<int?> Delay(string name,CancellationToken ct)
    {
        await using var worker=await Start(name,ct);
        if(worker==null)return null;
        using var client=Client(worker);
        return await Head(client,settings.TestUrl,settings.Timeout,ct);
    }
    static ResponseSamples Summarize(List<int> data)
    {
        var valid=data.Where(x=>x>0).Order().ToArray();
        int n=valid.Length;
        return new(n==0?null:(valid[(n-1)/2]+valid[n/2])/2.0,n<2?null:valid[^1]-valid[0],
            n,data.Count,data.Count(x=>x<0),data.Count(x=>x==0),0);
    }
    async Task<BenchmarkRow> Transfer(string name,BenchmarkPlan plan,long cap,Action<long> notify,CancellationToken ct)
    {
        var idle=new List<int>();var busy=new List<int>();
        var watch=new Stopwatch();long used=0;
        BenchmarkRow Result(string status)
        {
            var before=Summarize(idle);var after=Summarize(busy);
            var seconds=watch.Elapsed.TotalSeconds;
            double? rate=status=="ok"&&seconds>0?used/seconds:null;
            return new(name,before,after,after.Median-before.Median,used,cap,seconds*1000,rate*8/1e6,rate/BenchmarkPlan.MiB,status);
        }
        await using var worker=await Start(name,ct);
        if(worker==null)return Result("missing");
        using var client=Client(worker);
        if(!plan.DownloadOnly)
            for(int i=0;i<3;i++)idle.Add(await Head(client,plan.Target,plan.Timeout,ct));
        using var request=new HttpRequestMessage(HttpMethod.Get,plan.Address);
        request.Headers.Range=new(0,cap-1);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(plan.Timeout);
        using var load=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        async Task UnderLoad()
        {
            try
            {
                for(int i=0;i<5&&!load.IsCancellationRequested;i++)
                {
                    var value=await Head(client,plan.Target,plan.Timeout,load.Token);
                    if(!load.IsCancellationRequested)busy.Add(value);
                    await Task.Delay(150,load.Token);
                }
            }
            catch(OperationCanceledException)when(load.IsCancellationRequested){}
        }
        try
        {
            watch.Start();
            using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
            if(reply.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent))return Result("HTTP "+(int)reply.StatusCode);
            var headers=reply.Content.Headers;
            if(headers.ContentType?.MediaType?.Contains("html",StringComparison.OrdinalIgnoreCase)==true)return Result("html");
            if(reply.StatusCode==HttpStatusCode.PartialContent&&
               (headers.ContentRange is not {From:0,Unit:"bytes",To:long end}||end>=cap||
                headers.ContentLength is long len&&len!=end+1))return Result("range");
            using var stream=await reply.Content.ReadAsStreamAsync(limit.Token);
            var buffer=new byte[16384];Task loaded=Task.CompletedTask;
            bool html=false;
            try
            {
                while(used<cap)
                {
                    int n=await stream.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,cap-used)),limit.Token);
                    if(n==0)break;
                    used+=n;notify(used);
                    if(used==n)
                    {
                        if(Encoding.ASCII.GetString(buffer,0,Math.Min(128,n)).TrimStart().StartsWith('<')){html=true;break;}
                        if(!plan.DownloadOnly)loaded=UnderLoad();
                    }
                }
            }
            finally{watch.Stop();load.Cancel();await loaded;}
            ct.ThrowIfCancellationRequested();
            if(html)return Result("html");
            if(used==0||headers.ContentLength is long size&&used<Math.Min(cap,size))return Result("incomplete");
            return Result(used<131072||watch.ElapsedMilliseconds<250?"short":"ok");
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){return Result("timeout");}
        catch(Exception e)when(e is IOException or HttpRequestException){return Result("incomplete");}
    }
    internal async Task<BenchmarkReport> Measure(BenchmarkPlan plan,Action<BenchmarkProgress> progress,CancellationToken ct)
    {
        long used=0;int skipped=0;
        List<BenchmarkRow> rows=[];
        foreach(var name in plan.Names)
        {
            ct.ThrowIfCancellationRequested();
            long cap=Math.Min(plan.Cap,plan.Budget-used);
            if(cap<131072){skipped=plan.Names.Length-rows.Count;break;}
            var row=await Transfer(name,plan,cap,n=>progress(new(null,used+n,cap-n,rows.Count,0,false)),ct);
            rows.Add(row);used+=row.Bytes;
            progress(new(row,used,0,rows.Count,0,false));
        }
        progress(new(null,used,0,rows.Count,skipped,true));
        return new(rows,used,skipped);
    }
}
