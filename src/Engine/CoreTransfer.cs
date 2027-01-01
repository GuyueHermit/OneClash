using System.Security.Cryptography;

namespace OneClash.Engine;

// First message on a fresh, authenticated pipe. A service never opens a
// desktop path, takes a DLL, unpacks a ZIP or goes online as LocalSystem.
internal sealed partial class CorePackage
{
    internal async Task SendToService(Stream pipe,CancellationToken ct)
    {
        var release=Channel??throw new InvalidOperationException();
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var token=deadline.Token;
        using var file=await OpenVerified(token);
        await TunProtocol.Write(pipe,new TunRequest("route4-v1",Value:release.Ticket),token);
        var reply=await TunProtocol.Read<TunReply>(pipe,token);
        if(reply.Answers is ["send"]&&reply.Error==null)
        {
            await CopyBounded(file,pipe,release.Length,token);
            await pipe.FlushAsync(token);
            reply=await TunProtocol.Read<TunReply>(pipe,token);
        }
        if(reply.Error!=null||reply.Answers is not ["verified",var digest]||digest!=release.Digest)
            throw new UserError(reply.Error??"虚拟网卡服务未确认选用的内核，请检查服务版本。");
    }
    internal async Task ReceiveFromOwner(Stream pipe,string ticket,CancellationToken ct)
    {
        var release=CoreChannel.Read(ticket);
        Choose(release.Installed);
        var target=PathToExe;
        SafePath(target);
        string ledger=Path.Combine(vault.Root,"route4-revision.json");
        SafePath(ledger);
        var prior=File.Exists(ledger)?CoreChannel.Read(await File.ReadAllTextAsync(ledger,ct)):null;
        bool known=File.Exists(target)&&new FileInfo(target).Length==release.Length&&
            await HashFile(target,ct)==release.Digest;
        // Offline rollback is limited to an exact, previously staged revision.
        if(!known||prior==null||prior.Revision<=release.Revision)release.CheckNewer(prior);
        if(!known)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string stage=target+"."+Guid.NewGuid().ToString("N")+".part";
            try
            {
                using(var file=new FileStream(stage,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,131072,true))
                {
                    await TunProtocol.Write(pipe,new TunReply(Answers:["send"]),ct);
                    await CopyBounded(pipe,file,release.Length,ct);
                    file.Position=0;
                    if(Convert.ToHexString(await SHA256.HashDataAsync(file,ct))!=release.Digest)
                        throw new UserError("虚拟网卡内核校验失败，已阻止启动。");
                }
                SafePath(target);
                File.Move(stage,target,true);
            }
            finally{if(File.Exists(stage))File.Delete(stage);}
        }
        if(prior==null||prior.Revision<release.Revision)
        {
            string stage=ledger+"."+Guid.NewGuid().ToString("N")+".part";
            try
            {
                await File.WriteAllTextAsync(stage,ticket,ct);
                File.Move(stage,ledger,true);
            }
            finally{if(File.Exists(stage))File.Delete(stage);}
        }
        await TunProtocol.Write(pipe,new TunReply(Answers:["verified",release.Digest]),ct);
    }
}
