using System.Diagnostics;
using System.IO;
using System.Text;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    // Offline replay for deterministic packet/rollback tests only. The blind
    // upgrade suite obtains B from the real release endpoint after host freeze.
    static EnginePackage[] ReplayKits()
    {
        using var prior=File.OpenRead(Path.Combine(AppContext.BaseDirectory,"fixtures","previous.json"));
        return new[]{MihomoLock.Factory,MihomoLock.From(prior)}.Distinct().ToArray();
    }
    static EngineRelease[] ReplayReleases()=>ReplayKits().Select(p=>p.Release).ToArray();
    static async Task<EnginePackage> Replay(EngineStore store,EngineRelease release,string file,CancellationToken ct)
    {
        var expected=ReplayKits().Single(k=>k.Release==release);
        if(store.Trusted||!Path.GetFullPath(store.Root).StartsWith(Path.GetTempPath(),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Replay must be isolated.");
        Directory.CreateDirectory(store.Root);
        if(!store.Known(release))Vault.Write(store.TrustPath(release),release);
        var result=await store.Import(release,file,ct);
        if(result!=expected)throw new InvalidDataException("Published image mismatch.");
        return result;
    }
    // Packet experiments exercise the official executable without a client.
    // Client suites always go through CoreSession instead.
    static Process PacketProcess(string exe,string dir,bool test)
    {
        var start=new ProcessStartInfo(exe) {
            UseShellExecute=false, CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,
            WorkingDirectory=dir
        };
        foreach(var key in start.Environment.Keys.ToArray())
            if(key.StartsWith("CLASH_",StringComparison.OrdinalIgnoreCase)||key.StartsWith("MIHOMO_",StringComparison.OrdinalIgnoreCase)||
               key.Equals("SKIP_SYSTEM_IPV6_CHECK",StringComparison.OrdinalIgnoreCase)||
               key.Equals("SAFE_PATHS",StringComparison.OrdinalIgnoreCase)||key.Equals("SKIP_SAFE_PATH_CHECK",StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(key);
        if(test) start.ArgumentList.Add("-t");
        start.ArgumentList.Add("-d");start.ArgumentList.Add(dir);
        start.ArgumentList.Add("-f");start.ArgumentList.Add("-");
        return new Process {StartInfo=start,EnableRaisingEvents=true};
    }
}
