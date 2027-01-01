using System.Diagnostics;
using System.IO;
using OneClash.Engine;

namespace OneClash.Tests;

internal static partial class Program
{
    static int LeaseOwner(string dir)
    {
        if(!Path.GetFullPath(dir).StartsWith(Path.Combine(Path.GetTempPath(),"OneClash-test-"),StringComparison.OrdinalIgnoreCase)||
           !Directory.Exists(dir))return 1;
        using var hold=EngineLease.Acquire(dir);
        File.WriteAllText(Path.Combine(dir,"input.cfg"),"synthetic");
        string root=Path.GetDirectoryName(dir)!;
        using var fetching=EngineLease.Stage(root,out var source);
        File.WriteAllText(Path.Combine(source,"archive.zip"),"partial");
        using var installing=EngineLease.Stage(root,out var stage);
        string image=Directory.CreateDirectory(Path.Combine(stage,"image")).FullName;
        File.WriteAllText(Path.Combine(image,"mihomo.exe"),"partial");
        File.WriteAllText(Path.Combine(image,"package.json"),"{");
        Console.WriteLine("ready");
        Console.ReadLine();
        return 0;
    }
    static async Task<int> CheckEngineLease(Vault vault)
    {
        int start=passed;
        var root=Directory.CreateDirectory(new EngineStore(vault).Root).FullName;
        string New()=>Directory.CreateDirectory(Path.Combine(root,"session-"+Guid.NewGuid().ToString("N"))).FullName;
        var foreign=New();var owned=New();var active=New();
        File.WriteAllText(Path.Combine(foreign,"input.cfg"),"keep");
        using(var reservation=EngineLease.Acquire(active))
        {
            var options=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardInput=true};
            options.ArgumentList.Add("--lease-owner");options.ArgumentList.Add(owned);
            using var owner=Process.Start(options)!;
            try
            {
                Expect(await owner.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20))=="ready","child holds private directory");
                Expect(EngineLease.Recover(root)==0&&Directory.Exists(owned)&&Directory.GetDirectories(root,"install-*").Length==2,
                    "T02 concurrent downloader, installer and worker protected");
            }
            finally{if(!owner.HasExited)owner.Kill();await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}
            string file=Path.Combine(owned,"input.cfg");
            using(var held=File.OpenRead(file))
            {
                int collected=EngineLease.Recover(root);
                var pending=Directory.GetDirectories(root,"install-*");
                if(collected!=2||pending.Length!=0)
                    Console.WriteLine($"RECLAIM collected={collected} remaining={pending.Length} " +
                        $"archive={pending.Count(d=>File.Exists(Path.Combine(d,"archive.zip")))} " +
                        $"image={pending.Count(d=>Directory.Exists(Path.Combine(d,"image")))}");
                Expect(collected==2&&pending.Length==0,
                    "T02 interrupted archive and half-written package reclaimed on restart");
                Expect(EngineLease.Recover(root)==0&&File.Exists(file),"locked remains retryable");
            }
            Expect(EngineLease.Recover(root)==1&&!Directory.Exists(owned)&&Directory.Exists(active),"dead owner reclaimed independently of PID");
            Expect(File.Exists(Path.Combine(foreign,"input.cfg")),"unowned lookalike stays untouched");
        }
        Expect(EngineLease.Recover(root)==1&&EngineLease.Recover(root)==0,"idempotent cleanup after release");
        var delayed=EngineLease.Stage(root,out var staging);
        var archive=Path.Combine(staging,"archive.zip");
        File.WriteAllText(archive,"partial");
        using(var reader=File.OpenRead(archive))
        using(var started=new ManualResetEventSlim())
        {
            // A scanner can finish reading just after the owner exits. Hold a
            // real Windows read handle without delete sharing during disposal.
            var release=Task.Factory.StartNew(()=>
            {
                started.Set();Thread.Sleep(35);reader.Dispose();
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            started.Wait();
            delayed.Dispose();
            await release;
            Expect(!Directory.Exists(staging),"T02 short-lived archive reader leaves no abandoned transfer");
        }
        var locked=EngineLease.Stage(root,out string persistent);
        var busy=Path.Combine(persistent,"archive.zip");
        File.WriteAllText(busy,"partial");
        using(var reader=File.OpenRead(busy))
        {
            locked.Dispose();
            Expect(File.Exists(busy)&&File.Exists(Path.Combine(persistent,".oneclash-owner")),
                "T02 long-lived archive reader keeps the recovery marker");
        }
        Expect(EngineLease.Recover(root)==1&&!Directory.Exists(persistent),"T02 retry after the reader releases");
        var unknown=New();
        using(EngineLease.Acquire(unknown))File.WriteAllText(Path.Combine(unknown,"other.txt"),"keep");
        Expect(EngineLease.Recover(root)==0&&File.Exists(Path.Combine(unknown,"other.txt")),"unknown file not removed");
        string reserved;
        using(EngineLease.Stage(root,out reserved))
        {
            string image=Directory.CreateDirectory(Path.Combine(reserved,"image")).FullName;
            File.WriteAllText(Path.Combine(image,"keep.txt"),"external");
            File.WriteAllText(Path.Combine(image,"package.json"),"partial");
        }
        Expect(EngineLease.Recover(root)==0&&File.Exists(Path.Combine(reserved,"image","keep.txt"))&&
            File.Exists(Path.Combine(reserved,"image","package.json")),"T02 unexpected staging contents left intact");
        Expect(EngineLease.Recover(root,"../"+Path.GetFileName(owned))==0,"T02 cleanup restricted to exact owned directory names");
        Console.WriteLine($"PASS {passed-start} session and staging lease checks");
        return 0;
    }
}
