// For the release engineer's local --verify-setup run. Reads file sizes
// only in a dedicated TEMP tree and the transient OneClash verification
// vaults that appeared during this process. Never writes to either tree.
using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Collections.Generic;
namespace OneClash.SetupLab
{
    // Counts only the isolated destination. Use --verify-setup for the
    // extractor's TEMP tree. The two peaks need not occur at the same instant.
    public sealed class Upgrade
    {
        public Sizes Peak {get;private set;}=new Sizes();
        public Sizes Previous {get;private set;}=new Sizes();
        public int Samples {get;private set;}
        public int TransientReads {get;private set;}
        public int ExitCode {get;private set;}=-1;
        public long ElapsedMs {get;private set;}
        public void Run(string file,string home,string temp)
        {
            var start=new ProcessStartInfo(file,"/S"){
                UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                WorkingDirectory=Path.GetDirectoryName(file)};
            start.Environment["TEMP"]=temp;start.Environment["TMP"]=temp;
            var timer=Stopwatch.StartNew();
            using var process=Process.Start(start);
            try
            {
                while(!process.WaitForExit(25))
                {
                    if(timer.Elapsed.TotalMinutes>3)throw new TimeoutException();
                    if(!Directory.Exists(home))continue;
                    try
                    {
                        var sample=Meter.MeasureTree(home);
                        if(sample.Allocated>Peak.Allocated)Peak=sample;
                        foreach(var previous in Directory.EnumerateDirectories(home,"*.previous")){
                            var backup=Meter.MeasureTree(previous);
                            if(backup.Allocated>Previous.Allocated)Previous=backup;
                        }
                        Samples++;
                    }catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException){TransientReads++;}
                }
                ExitCode=process.ExitCode;
                ElapsedMs=timer.ElapsedMilliseconds;
            }
            finally
            {
                if(!process.HasExited&&!process.WaitForExit(120000)){process.Kill(true);process.WaitForExit();}
            }
        }
    }
    public sealed partial class Meter
    {
        public Sizes Payload {get;private set;}
        public Sizes Desktop {get;private set;}
        public Sizes PackagedWorker {get;private set;}
        public Sizes Check {get;private set;}=new Sizes();
        public Sizes Peak {get;private set;}=new Sizes();
        public int FullSamples {get;private set;}
        public int CheckSamples {get;private set;}
        public int TransientReads {get;private set;}
        public int MaxSampleMs {get;private set;}
        public long ElapsedMs {get;private set;}
        public int ExitCode {get;private set;}=-1;
        public int LeftoverChecks {get;private set;}
        static IEnumerable<string> ActiveChecks(string local)
        {
            foreach(var path in Directory.EnumerateDirectories(local,"OneClash-check-*"))
            {
                var leaf=Path.GetFileName(path);
                if(leaf.StartsWith("OneClash-check-",StringComparison.Ordinal)&&
                    Guid.TryParseExact(leaf.Substring(15),"N",out _))yield return path;
            }
        }
        public bool Copied {get;private set;}
        // Optional QA input. The normal installer and self-test never accept
        // a destination. Read the published payload while it is running its own
        // tests. Do not copy its uninstaller or launch it from the snapshot.
        static void CopyPayload(string source,string target)
        {
            if(Directory.Exists(target))throw new InvalidOperationException("Existing capture path.");
            Plain(source);
            Directory.CreateDirectory(target);
            Plain(target);
            foreach(var file in Directory.EnumerateFiles(source))
            {
                Plain(file);
                if(Path.GetFileName(file) is "Uninstall.exe" or "LICENSE-NSIS.txt")continue;
                using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                using var output=new FileStream(Path.Combine(target,Path.GetFileName(file)),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                input.CopyTo(output);
            }
            foreach(var child in Directory.EnumerateDirectories(source))
            {
                if(Path.GetFileName(child)!="zh-Hans")throw new InvalidOperationException("Unexpected setup folder.");
                CopyPayload(child,Path.Combine(target,"zh-Hans"));
            }
        }
        // Measure only the temporary self-check belonging to a single run.
        // Another simultaneous installer makes this measurement ambiguous.
        public void Run(string setup,string temp,string version,string snapshot)
        {
            if(Directory.EnumerateFileSystemEntries(temp).Any())throw new IOException("Nonempty TEMP.");
            var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Plain(local);
            var existing=ActiveChecks(local).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var start=new ProcessStartInfo(setup,"--verify-setup"){
                UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                WorkingDirectory=Path.GetDirectoryName(setup)};
            start.Environment["TEMP"]=temp;start.Environment["TMP"]=temp;
            var timer=Stopwatch.StartNew();
            using var process=Process.Start(start);
            try
            {
                while(!process.WaitForExit(15))
                {
                    if(timer.Elapsed.TotalMinutes>3)throw new TimeoutException();
                    var tick=timer.ElapsedMilliseconds;
                    try
                    {
                        var active=ActiveChecks(local).Where(p=>!existing.Contains(p)).ToArray();
                        if(active.Length>1)throw new InvalidOperationException("Other verification in progress.");
                        if(active.Length==1)
                        {
                            var check=MeasureTree(active[0]);
                            if(check.Allocated>Check.Allocated)Check=check;
                            CheckSamples++;
                        }
                        foreach(var dir in Directory.EnumerateDirectories(temp))
                        {
                            Plain(dir);
                            var verify=Path.Combine(dir,"verify");
                            if(!Directory.Exists(verify))continue;
                            Plain(verify);
                            foreach(var stage in Directory.EnumerateDirectories(verify))
                            {
                                Plain(stage);
                                if(!File.Exists(Path.Combine(stage,"Uninstall.exe")))continue;
                                var marker=Path.Combine(stage,"OneClash.install");
                                if(!File.Exists(marker))continue;
                                using(var stream=new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                                using(var reader=new StreamReader(stream))if(reader.ReadToEnd()!=version)continue;
                                var payload=MeasureTree(stage);
                                if(payload.Files<=50||payload.Allocated<100000000)continue;
                                var desktop=MeasureFile(Path.Combine(stage,"OneClash.dll"));
                                var worker=MeasureFile(Path.Combine(stage,"OneClash.TunnelHost.exe"));
                                if(Payload==null||payload.Logical>Payload.Logical)
                                {
                                    Payload=payload;Desktop=desktop;PackagedWorker=worker;FullSamples=1;
                                }
                                else if(payload.Logical==Payload.Logical&&payload.Files==Payload.Files)
                                {
                                    // NTFS allocation size can still move while the
                                    // complete payload is open for verification (for
                                    // example when the OS or a scanner trims stored
                                    // clusters). Content length and file count are the
                                    // stable identity; Uninstall.exe and the version
                                    // marker already prove extraction has completed.
                                    Payload=payload;Desktop=desktop;PackagedWorker=worker;
                                    FullSamples++;
                                }
                                if(FullSamples>=2&&!Copied&&!string.IsNullOrEmpty(snapshot))
                                {
                                    CopyPayload(stage,snapshot);
                                    var copy=MeasureTree(snapshot);
                                    var uninstall=MeasureFile(Path.Combine(stage,"Uninstall.exe"));
                                    var notice=MeasureFile(Path.Combine(stage,"LICENSE-NSIS.txt"));
                                    if(copy.Files+2!=payload.Files||copy.Logical+uninstall.Logical+notice.Logical!=payload.Logical)
                                        throw new InvalidOperationException("Incomplete setup copy.");
                                    Copied=true;
                                }
                            }
                        }
                        var peak=MeasureTree(temp);
                        if(active.Length==1)peak.Add(MeasureTree(active[0]));
                        if(peak.Allocated>Peak.Allocated)Peak=peak;
                    }
                    catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException){TransientReads++;}
                    finally{MaxSampleMs=Math.Max(MaxSampleMs,(int)(timer.ElapsedMilliseconds-tick));}
                }
                ExitCode=process.ExitCode;
                ElapsedMs=timer.ElapsedMilliseconds;
                LeftoverChecks=ActiveChecks(local).Count(p=>!existing.Contains(p));
            }
            finally
            {
                if(!process.HasExited&&!process.WaitForExit(120000)){process.Kill(true);process.WaitForExit();}
            }
        }
    }
}
