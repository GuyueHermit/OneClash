using System.IO;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static async Task CheckProxyRecovery(Vault parent,int port)
    {
        var vault=new Vault(Path.Combine(parent.Root,"proxy-durability"));
        var internet=new FakeInternet();
        var original=internet.Read();
        var lease=new ProxyLease(vault,internet,false);
        lease.Apply(port,"localhost");
        internet.Set(internet.Read() with {Bypass="new.local;<local>"});
        Expect(!lease.OwnsCurrent() && lease.Restore() && internet.Read()==(original with {Bypass="new.local;<local>"}) &&
            !File.Exists(vault.CrashRecord),"changing only exceptions releases the dead endpoint and retains the user's new exceptions");
        internet.Set(original);
        var crashed=new ProxyLease(vault,internet,false);
        crashed.Apply(port,"localhost");
        internet.Set(internet.Read() with {Bypass=""});
        Expect(new ProxyLease(vault,internet,false).Restore() && internet.Read()==(original with {Bypass=""}),
            "the guard also releases the endpoint after the user clears the exception list");
        internet.Set(original);
        lease.Apply(port,"localhost");
        internet.Set(internet.Read() with {Flags=7,Pac="https://changed.invalid/pac"});
        Expect(lease.Restore() && internet.Read()==(original with {Flags=5,Pac="https://changed.invalid/pac"}),
            "a new automatic proxy is preserved while the stopped manual endpoint is released");
        internet.Set(original);
        lease.Apply(port,"localhost");
        var disabled=internet.Read() with {Flags=1};
        internet.Set(disabled);
        Expect(!lease.Restore() && internet.Read()==disabled,"never re-enable a proxy disabled outside the client");
        internet.Set(original);
        lease.Apply(port,"localhost");
        File.Delete(vault.CrashRecord);
        Expect(lease.Restore() && internet.Read()==original && !lease.Active,
            "a missing crash record does not leave Windows on a dead port");

        lease.Apply(port,"localhost");
        File.WriteAllText(vault.CrashRecord,"invalid");
        Expect(lease.Restore() && internet.Read()==original && !File.Exists(vault.CrashRecord),
            "a damaged proxy snapshot is recoverable while the owning client lives");

        lease.Apply(port,"localhost");
        using(File.Open(vault.CrashRecord,FileMode.Open,FileAccess.Read,FileShare.None))
            Expect(lease.Restore() && internet.Read()==original,"restore system proxy while the crash file is locked");
        Expect(!lease.Restore() && !File.Exists(vault.CrashRecord),"a stale crash record is safely retired");

        var external=new ProxyValues(3,"new.invalid:9999","external","");
        lease.Apply(port,"localhost");
        File.Delete(vault.CrashRecord);
        internet.Set(external);
        Expect(!lease.Restore() && internet.Read()==external,"in-memory fallback respects an external proxy change");

        lease.Apply(port,"localhost");
        internet.RejectWrites=true;
        await Reject(()=>Task.FromResult(lease.Restore()),"temporary Windows proxy write failure is reported");
        internet.RejectWrites=false;
        Expect(lease.Active && File.Exists(vault.CrashRecord) && lease.Restore() && internet.Read()==external,
            "retry after a failed restore retains the original user's proxy");

        lease.Apply(port,"localhost");
        var other=new ProxyLease(vault,internet,false);
        other.Apply(port,"localhost");
        Expect(!lease.Restore() && other.OwnsCurrent() && File.Exists(vault.CrashRecord),
            "an older session cannot reset a newer owner's identical port");
        Expect(other.Restore() && internet.Read()==external,"the surviving owner restores its own values");
    }

    static async Task CheckDurability(Vault parent,ClientState state)
    {
        var vault=new Vault(Path.Combine(parent.Root,"durability"));
        var next=state.Put(state.Active! with{Title="latest"});
        var empty=new ClientState();
        string data=vault.Data, backup=data+".bak";
        vault.Save(state);
        vault.Save(next);

        using(File.Open(data,FileMode.Open,FileAccess.Read,FileShare.None))
            await Reject(()=>Task.FromResult(vault.Load()),"a locked profile cannot silently fall back to stale subscriptions");
        Expect(vault.Load().Active?.Title=="latest" && !vault.Recovered &&
            !Directory.EnumerateFiles(vault.Root,"*.failed-*").Any(),"a transient read failure preserves the active copy");
        using(File.Open(backup,FileMode.Open,FileAccess.Read,FileShare.None))
            await Reject(()=>Task.Run(()=>vault.Save(empty,true)),"locked backup prevents a partial profile deletion");
        Expect(vault.Load().Active?.Title=="latest" && !Directory.EnumerateFiles(vault.Root,"*.tmp").Any(),
            "failed deletion keeps the last committed state and releases the temporary file");

        // Each payload has valid DPAPI encryption but cannot be consumed by the client.
        foreach(var invalid in new[]{next with{Settings=null!}, next with{Profiles=null!},
            next with{Profiles=[next.Active!,next.Active!]},next with{Profiles=[null!]},
            next.Put(next.Active! with{Stars=[null!]}), next.Put(next.Active! with{Overrides=[null!]})})
        {
            Vault.Write(data,invalid,true);
            Expect(vault.Load().Active?.Title=="latest" && vault.Recovered &&
                Vault.Read<ClientState>(data).Active?.Title=="latest","malformed protected profile restores a complete readable primary");
        }
        File.Delete(data);
        Expect(vault.Load().Active?.Title=="latest" && vault.Recovered && File.Exists(data) && File.Exists(backup),
            "missing primary recovers without removing the only good backup");
        vault.Save(empty,true);
        Expect(vault.Load().Profiles.Count==0 && !File.Exists(backup),"a committed deletion cannot resurrect a deleted profile via backup");

        File.WriteAllBytes(data,[]);
        File.WriteAllBytes(backup,[1,2,3]);
        await Reject(()=>Task.FromResult(vault.Load()),"two damaged copies never produce a silent empty state");
        Expect(new FileInfo(data).Length==0 && File.ReadAllBytes(backup).SequenceEqual(new byte[]{1,2,3}),
            "unrecoverable profiles remain untouched");
    }
}
