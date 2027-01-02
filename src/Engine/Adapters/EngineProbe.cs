using System.Net.Sockets;
using static OneClash.Engine.YamlTools;

namespace OneClash.Engine;

// A probe owns its own worker, listener, secret and job. No path to the live
// selector or to the system HTTP proxy is available to the measurement client.
internal sealed partial class EngineProbe(EngineStore store,EnginePackage package,Profile profile,Preferences settings,Catalog directory,
    Func<string,bool>? current=null,Func<EngineWorker,IDisposable>? observe=null,bool online=false)
{
    string? Target(string name)
    {
        if(current?.Invoke(name)==false||!directory.Nodes.TryGetValue(name,out var node)||node.Restriction!=null||node.BuiltIn)return null;
        if(node.Group&&!node.Automatic)return name;
        var target=directory.ProbeTarget(name,profile,online);
        return target!=null&&(target==name||current?.Invoke(target)!=false)?target:null;
    }
    bool Eligible(string name)=>Target(name)!=null;
    bool Compatible(Catalog probe,string name,string target)
    {
        if(name!=target&&(!probe.Nodes.TryGetValue(name,out var group)||group.Restriction!=null||
            group.Type!=directory.Nodes[name].Type||!group.Members.SequenceEqual(directory.Nodes[name].Members)))return false;
        return probe.Nodes.TryGetValue(target,out var node)&&node.Restriction==null&&
            SampleScope.SameMember(directory,probe,target)&&
            (node.Provider==null||SampleScope.SameGeneration(directory,probe,target));
    }
    async Task<EngineWorker?> Start(string name,CancellationToken ct)
    {
        if(Target(name) is not {} target)return null;
        var local=settings with{Transport=Transport.Local,AllowLan=false,AutoGeo=false};
        var worker=await EngineWorker.Prepare(store,package,profile,local,ct,target);
        try
        {
            if(!Compatible(worker.Plan.Catalog,name,target))
            {await worker.DisposeAsync();return null;}
            await worker.Start(ct);
            if(!Eligible(name)){await worker.DisposeAsync();return null;}
            return worker;
        }
        catch{await worker.DisposeAsync();throw;}
    }
    internal static HttpClient Client(EngineWorker owner)=>new(new SocketsHttpHandler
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

    static HttpRequestMessage Request(HttpMethod method,string url)
    {
        var request=new HttpRequestMessage(method,url);
        request.Headers.CacheControl=new(){NoCache=true,NoStore=true};
        request.Headers.AcceptEncoding.ParseAdd("identity");
        request.Headers.ConnectionClose=true;
        return request;
    }

    static async Task<double> Head(HttpClient http,string url,int timeout,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        using var request=Request(HttpMethod.Head,url);
        var watch=Stopwatch.StartNew();
        try
        {
            using var reply=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
            return reply.IsSuccessStatusCode?Math.Max(.001,watch.Elapsed.TotalMilliseconds):0;
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){return -1;}
        catch(HttpRequestException){return 0;}
    }
    internal async Task<int?> Delay(string name,CancellationToken ct)
    {
        await using var worker=await Start(name,ct);
        if(worker==null)return null;
        using var active=observe?.Invoke(worker);
        using var client=Client(worker);
        var value=await Head(client,settings.TestUrl,settings.Timeout,ct);
        return value>0?Math.Max(1,(int)Math.Round(value)):(int)value;
    }
    internal static ResponseSamples Summarize(IReadOnlyList<double> data)
    {
        static double? Median(List<double> values)
        {
            if(values.Count==0)return null;
            values.Sort();
            return (values[(values.Count-1)/2]+values[values.Count/2])/2;
        }
        var valid=new List<double>();var jitter=new List<double>();
        for(int i=0;i<data.Count;i++)
            if(data[i]>0)
            {
                valid.Add(data[i]);
                if(i>0&&data[i-1]>0)jitter.Add(Math.Abs(data[i]-data[i-1]));
            }
        return new(Median(valid),Median(jitter),valid.Count,data.Count,
            data.Count(x=>x==-1),data.Count(x=>x==0),data.Count(x=>x==-2));
    }
    async Task<BenchmarkRow> Transfer(string name,BenchmarkPlan plan,long cap,Action<long> notify,CancellationToken ct)
    {
        var idle=new List<double>();var busy=new List<double>();
        var watch=new Stopwatch();long used=0;
        BenchmarkRow Result(string status)
        {
            var before=Summarize(idle);var after=Summarize(busy);
            var seconds=watch.Elapsed.TotalSeconds;
            double? rate=status=="ok"&&seconds>0?used/seconds:null;
            double? delta=before.Valid>=2&&after.Valid>=2?after.Median-before.Median:null;
            if(!Eligible(name))
            {
                var empty=Summarize([]);
                return new(name,empty,empty,null,used,cap,seconds*1000,null,null,"missing");
            }
            return new(name,before,after,delta,used,cap,seconds*1000,rate*8/1e6,rate/BenchmarkPlan.MiB,status);
        }
        await using var worker=await Start(name,ct);
        if(worker==null)return Result("missing");
        using var active=observe?.Invoke(worker);
        using var client=Client(worker);
        async Task Samples(List<double> output,bool loaded,CancellationToken token)
        {
            for(int i=0;i<3;i++)
            {
                try{if(loaded||i>0)await Task.Delay(120,token);}
                catch(OperationCanceledException)when(loaded&&token.IsCancellationRequested){break;}
                if(token.IsCancellationRequested)break;
                try
                {
                    double value=await Head(client,plan.Target,plan.Timeout,token);
                    output.Add(token.IsCancellationRequested?-2:value);
                }
                catch(OperationCanceledException)when(loaded&&token.IsCancellationRequested){output.Add(-2);break;}
            }
        }
        if(!plan.DownloadOnly)await Samples(idle,false,ct);
        ct.ThrowIfCancellationRequested();
        if(!Eligible(name))return Result("missing");
        using var request=Request(HttpMethod.Get,plan.Address);
        request.Headers.Range=new(0,cap-1);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        using var load=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        try
        {
            using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
            if(reply.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent))return Result("HTTP "+(int)reply.StatusCode);
            var headers=reply.Content.Headers;
            if(headers.ContentType?.MediaType?.Contains("html",StringComparison.OrdinalIgnoreCase)==true)return Result("html");
            if(reply.StatusCode==HttpStatusCode.PartialContent&&
               (headers.ContentRange is not {From:0,Unit:"bytes",To:long end}||end>=cap||
                headers.ContentLength is long len&&len!=end+1))return Result("range");
            using var stream=await reply.Content.ReadAsStreamAsync(limit.Token);
            var buffer=new byte[32768];Task loaded=Task.CompletedTask;
            bool html=false;
            watch.Start();
            try
            {
                while(used<cap)
                {
                    if(!Eligible(name))break;
                    int n=await stream.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,cap-used)),limit.Token);
                    if(n==0)break;
                    used+=n;notify(used);
                    if(used==n)
                    {
                        if(Encoding.ASCII.GetString(buffer,0,Math.Min(128,n)).TrimStart().StartsWith('<')){html=true;break;}
                        if(!plan.DownloadOnly&&Eligible(name))loaded=Samples(busy,true,load.Token);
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
        long used=0,reserved=0;int next=0;
        List<BenchmarkRow> rows=[];
        var active=new List<Task<BenchmarkRow>>();
        using var run=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var gate=new object();
        void StartRow(string name,long cap)
        {
            reserved+=cap;
            long prior=0;
            active.Add(Transfer(name,plan,cap,bytes=>
            {
                lock(gate)
                {
                    long delta=bytes-prior;
                    prior=bytes;
                    reserved-=delta;used+=delta;
                    progress(new(null,used,reserved,rows.Count,0,false));
                }
            },run.Token));
        }
        try
        {
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                lock(gate)
                    while(next<plan.Names.Length&&active.Count<2)
                    {
                        long cap=Math.Min(plan.Cap,plan.Budget-used-reserved);
                        if(cap<131072)break;
                        StartRow(plan.Names[next++],cap);
                    }
                if(active.Count==0)break;
                var completed=await Task.WhenAny(active);
                active.Remove(completed);
                var row=await completed;
                lock(gate)
                {
                    reserved-=row.Limit-row.Bytes;
                    rows.Add(row);
                    progress(new(row,used,reserved,rows.Count,0,false));
                }
            }
            int skipped=plan.Names.Length-rows.Count;
            progress(new(null,used,0,rows.Count,skipped,true));
            return new(rows.OrderBy(r=>Array.IndexOf(plan.Names,r.Name)).ToArray(),used,skipped);
        }
        finally
        {
            run.Cancel();
            try{await Task.WhenAll(active);}catch when(run.IsCancellationRequested){}
        }
    }
}
