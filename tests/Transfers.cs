using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckTransfers(string target,ClientRelease release,byte[] content)
    {
        const int partial=13;
        HttpResponseMessage Response(byte[] body, int? start=null, int? total=null)
        {
            var msg=new HttpResponseMessage(start==null?HttpStatusCode.OK:HttpStatusCode.PartialContent){Content=new ByteArrayContent(body)};
            msg.Content.Headers.ContentLength=start==null?content.Length:body.Length;
            if(start!=null)msg.Content.Headers.ContentRange=new ContentRangeHeaderValue(start.Value,content.Length-1,total??content.Length);
            return msg;
        }
        List<long> requested=[];
        Task Interrupted(Func<HttpResponseMessage> retry)
        {
            requested.Clear();
            return ClientUpdate.Transfer((offset,_)=>
            {
                requested.Add(offset);
                if(requested.Count>2)throw new Exception("unexpected extra request");
                return Task.FromResult(requested.Count==1?Response(content[..partial]):retry());
            },target,release.Asset,null,Ct);
        }
        await Interrupted(()=>Response(content[partial..],partial));
        Expect(requested.SequenceEqual([0L,partial])&&File.ReadAllBytes(target).SequenceEqual(content),
            "truncated transfer resumes at the exact byte and passes signed digest");
        await Interrupted(()=>Response(content));
        Expect(requested.SequenceEqual([0L,partial])&&File.ReadAllBytes(target).SequenceEqual(content),
            "200 response to Range safely restarts from zero");
        await Reject(()=>Interrupted(()=>Response(content[partial..],partial-1)),"wrong Content-Range offset rejected");
        await Reject(()=>Interrupted(()=>Response(content[partial..],partial,content.Length+1)),"wrong Content-Range total rejected");
        await Reject(()=>Interrupted(()=>Response(new byte[content.Length-partial],partial)),"corrupt resumed tail rejected");
        using var cancel=new CancellationTokenSource();
        try
        {
            await ClientUpdate.Transfer((_,token)=>{cancel.Cancel();return Task.FromCanceled<HttpResponseMessage>(token);},
                target,release.Asset,null,cancel.Token);
            throw new Exception("ignored user cancellation");
        }
        catch(OperationCanceledException){}
        var root=Path.GetDirectoryName(target)!;
        Expect(File.ReadAllBytes(target).SequenceEqual(content)&&!Directory.GetFiles(root,"*.part").Any(),
            "cancelled or invalid resumed transfers cannot replace a verified installer or leave fragments");
        string folder=Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N"))).FullName;
        string manifest=Path.Combine(folder,ClientUpdate.Manifest);
        string local=Path.Combine(folder,release.Asset.Name);
        File.WriteAllBytes(manifest,release.Envelope);File.WriteAllBytes(local,content);
        Expect(await ClientUpdate.FindVerified(root,release,Ct)==local,"reuse only the same verified manifest and installer");
        File.WriteAllBytes(local,new byte[content.Length]);
        Expect(await ClientUpdate.FindVerified(root,release,Ct)==null,"cached installer is rehashed even when its size is unchanged");
        File.WriteAllBytes(local,content);File.WriteAllBytes(manifest,new byte[release.Envelope.Length]);
        Expect(await ClientUpdate.FindVerified(root,release,Ct)==null,"do not reuse a download with a different signed envelope");
    }
}
