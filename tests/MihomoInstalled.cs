using System.IO;
using System.Text.Json;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class MihomoEvidence
{
    internal static readonly string[] Suites=["upgrade","selection","profiles","first","probes","transport","load"];
    private sealed record Lab(string Platform,string Abi,string Mode)
    {
        internal bool Android=>Platform=="Android";
        internal bool Templates=>Android||Mode=="local";
    }
    private static Dictionary<string,Lab> Installations()
    {
        var labs=new Dictionary<string,Lab>(StringComparer.Ordinal);
        foreach(var arch in new[]{"x64","arm64"})
            foreach(var mode in new[]{"local","system","service","admin"})
                labs.Add($"windows-{arch}-{mode}",new("Windows",arch,mode));
        foreach(var abi in new[]{"x86_64","arm64-v8a","armeabi-v7a"})
            labs.Add($"android-{abi}",new("Android",abi,"component"));
        return labs;
    }
    private static readonly Dictionary<string,Lab> Labs=Installations();

    // A recorder for an installed product must use a separate plan per ABI
    // and actual route. Device observations are never inferred from loopback.
    internal sealed record Installed(string Environment,string Kind,Dictionary<string,string> Before,string? Initial=null);
    internal sealed record AfterTrial(Dictionary<string,string> Files,int DeviceSeconds,int DeviceUid,int ComponentUid,int PeerUid,
        string Reception,Dictionary<string,string>? Inventory=null);
    internal sealed record Reception(string Run,string Plan,string Environment,string[] Packets);
    private static bool InstalledFiles(Lab lab,Dictionary<string,string> before,string host)
    {
        // The packaged service worker is always part of the Windows app.
        // An SCM registration is required only for the service route.
        bool service=before.ContainsKey("service");
        if(!lab.Android&&(lab.Mode=="service"&&!service||lab.Mode=="admin"&&service))return false;
        string[] names=lab.Android?["main-apk"]:service?["exe","dll","worker","service"]:["exe","dll","worker"];
        return names.Order(StringComparer.Ordinal).SequenceEqual(before.Keys.Order(StringComparer.Ordinal))&&
            names.All(n=>Digest(before[n]))&&before[lab.Android?"main-apk":"dll"]==host;
    }
    static bool MatchInstalled(Plan plan,Lab lab)
    {
        var b=plan.Build;
        bool emulator=lab.Android&&b.Mode=="emulator-component";
        if(b.Platform!=lab.Platform||b.Abi!=lab.Abi||b.Mode!=lab.Mode&&!emulator||plan.Installation is not {} box||
           !Digest(box.Environment)||box.Kind!=(emulator?"emulator":lab.Android?"physical-device":"isolated-windows"))return false;
        if(!InstalledFiles(lab,box.Before,b.Host))return false;
        using var old=JsonDocument.Parse(ReadBytes(Path.Combine(AppContext.BaseDirectory,"fixtures","previous.json")));
        using var locked=typeof(MihomoLock).Assembly.GetManifestResourceStream("OneClash.MihomoLock")!;
        using var current=JsonDocument.Parse(locked);
        foreach(var role in new[]{"A","B"})
        {
            var item=plan.Images[role];
            var entry=role=="A"?old.RootElement:current.RootElement;
            var pin=entry.GetProperty(lab.Platform).GetProperty(lab.Abi);
            if(entry.GetProperty("Tag").GetString()!=item.Version||
               pin.GetProperty("Sha256").GetString()!=item.Artifact||
               !lab.Android&&pin.GetProperty("Executable").GetString()!=item.Binary)return false;
        }
        return true;
    }
    private static bool TrialComplete(Plan plan,Trace trace,string folder,Lab lab)
    {
        if(trace.Trial==null)return false;
        var before=plan.Installation!;
        var after=trace.Trial;
        if(before.Before.Count!=after.Files.Count||before.Before.Any(p=>p.Value!=after.Files.GetValueOrDefault(p.Key))||
           !Digest(after.Reception))throw new InvalidDataException("Installation changed");
        bool complete=CheckInventory(plan,trace,folder,lab,after);
        if(lab.Android)
        {
            var uids=new[]{after.DeviceUid,after.ComponentUid,after.PeerUid};
            if(uids.Any(x=>x<10000)||uids.Distinct().Count()!=3||
               after.DeviceSeconds>trace.Ended-plan.Build.Started)throw new InvalidDataException("Device record");
            if(after.DeviceSeconds<600)complete=false;
        }
        else if(after.DeviceSeconds!=0||after.DeviceUid!=0||after.ComponentUid!=0||after.PeerUid!=0)
            throw new InvalidDataException("Unexpected device data");
        string file=Path.Combine(folder,"receiver.json");
        if(!File.Exists(file))return false;
        byte[] raw=ReadBytes(file);
        var arrival=Decode<Reception>(raw);
        string[] received=trace.Rows.SelectMany(r=>r.Events).Where(e=>e.Path!="deny").Select(e=>e.Id).Order().ToArray();
        if(Hash(raw)!=after.Reception||arrival.Run!=plan.Build.Run||arrival.Plan!=Identity(plan)||
            arrival.Environment!=before.Environment||!received.SequenceEqual(arrival.Packets.Order()))
            throw new InvalidDataException("Receiver evidence mismatch");
        return complete;
    }
    private static void InstalledCases(Lab lab,Action<string,string,string,string> add)
    {
        void Case(string key,string steps,string claims)=>add(key,"installation",steps,claims);
        Case("T01","A.proxy B.proxy B.proxy A.proxy",
            "freeze unknown-upstream no-rebuild verified-source unchanged-host trial held-old restart rollback");
        Case("T02","A.proxy A.proxy","identity architecture corruption disk power concurrency expired redirect metadata no-activation");
        Case("T03","A.proxy B.proxy A.proxy","optional required empty timeout launch controller crash preserved");
        Case("T04","A.proxy B.proxy B.deny B.proxy","cold protected refresh identity reconnect long-lived no-leak");
        Case("T05","A.proxy B.proxy","native unrecognized-ui new-types nested limits dangerous-fields safe-negative");
        Case("T06","A.proxy B.proxy","connect refresh concurrent identity retry budget cancellation no-stale no-leak");
        Case("T07","A.proxy B.proxy","long short midnight timezone sleep reset interrupted permissions migration unknown");
        if(!lab.Android)
        {
            string mode=lab.Mode switch{
                "local"=>"http socks udp conflict lan authentication scope released",
                "system"=>"implicit-client bypass pac proxy external restored",
                "service"=>"ordinary-user scm system-account sid protected-idle restart sleep mismatched-pipe self-test routes dns",
                "admin"=>"elevated verified-copy no-service driver routes dns",
                _=>throw new InvalidDataException()};
            Case("T08","A.proxy B.proxy B.proxy A.proxy",
                mode+" old-service old-client refusal ownership nrpt no-overwrite disconnect crash reboot");
        }
        Case("T09","A.proxy B.proxy","tcp time-wait udp443 fake-ip slow same-source destination ordinary real-ip dual-stack ipv4 ipv6 offline dns");
        if(lab.Android)
            Case("T10","A.proxy B.proxy B.proxy A.proxy",
                "offline installer overlay consent canceled signature catalog actual-uid descriptor vpn tcp udp dns rollback uninstall recovery automation revocation");
        Case("T11","A.proxy B.proxy A.proxy","fresh upgrade jump legacy backup damaged repeated interrupted restore no-data-loss");
        Case("T12","A.proxy B.proxy","two-sources 21000 warm startup cpu memory disk handles ports cancel crash cleanup");
    }
}
