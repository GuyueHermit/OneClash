using System.Security.AccessControl;
using System.Security.Principal;

namespace OneClash.Engine;

// Job objects terminate the children even if the host dies. A non-inheritable
// handle also protects the directory through preflight, before there is a PID.
internal sealed class EngineLease : IDisposable
{
    const string Marker=".oneclash-owner";
    readonly FileStream _owner;
    readonly string? _stage;
    EngineLease(FileStream file,string? stage=null){_owner=file;_stage=stage;}
    static bool IsSession(string path)=>Regex.IsMatch(Path.GetFileName(path),@"\Asession-[a-f0-9]{32}\z");
    static bool IsInstall(string path)=>Regex.IsMatch(Path.GetFileName(path),@"\Ainstall-[a-f0-9]{32}\z");
    static bool Plain(string path)
    {
        for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
            if(File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))return false;
        return true;
    }
    static byte[] Stamp(string dir)
    {
        using var identity=WindowsIdentity.GetCurrent();
        return Encoding.UTF8.GetBytes("OneClash-worker/1\n"+Path.GetFileName(dir)+"\n"+identity.User!.Value);
    }

    internal static EngineLease Acquire(string dir)
    {
        if(!IsSession(dir)||!Plain(dir)||Directory.EnumerateFileSystemEntries(dir).Any())throw EnginePlan.Unsupported("内核运行目录");
        using var identity=WindowsIdentity.GetCurrent();
        var acl=new DirectorySecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new FileSystemAccessRule(identity.User!,FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        new DirectoryInfo(dir).SetAccessControl(acl);
        return Hold(dir,false);
    }
    // Keep the exclusive marker outside the directory renamed at commit.
    // Staged programs inherit the owning desktop/service store's ACL.
    internal static EngineLease Stage(string root,out string location)
    {
        Directory.CreateDirectory(root);
        if(!Plain(root))throw new UserError("内核目录不可使用重解析点。");
        location=Path.Combine(root,"install-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(location);
        if(!Plain(location)||Directory.EnumerateFileSystemEntries(location).Any())throw new UserError("无法安全创建内核临时目录。");
        return Hold(location,true);
    }
    static EngineLease Hold(string dir,bool stage)
    {
        var file=new FileStream(Path.Combine(dir,Marker),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try{file.Write(Stamp(dir));file.Flush(true);return new(file,stage?dir:null);}
        catch{file.Dispose();throw;}
    }
    public void Dispose()
    {
        _owner.Dispose();
        if(_stage!=null)Recover(Path.GetDirectoryName(_stage)!,Path.GetFileName(_stage));
    }

    static bool ClearStage(string dir,string marker)
    {
        // Only reach this point with the matching exclusive marker. Do not
        // wait on a live downloader. Recheck the layout on every attempt.
        for(int i=0;;i++)
        {
            try{return Plain(dir)&&Plain(marker)&&ClearStageOnce(dir,marker);}
            catch(IOException ex) when(i<4&&(ex.HResult&0xffff) is 32 or 33 or 145)
            {
                Thread.Sleep(10<<i);
            }
        }
    }
    static FileStream OpenMarker(string marker,bool retry)
    {
        // A worker that just exited can release its exclusive marker a few
        // milliseconds after WaitForExit. Retry only transient sharing errors
        // on staging directories; a live session marker fails immediately.
        for(int i=0;;i++)
        {
            try{return new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.None);}
            catch(IOException ex) when(retry&&i<4&&(ex.HResult&0xffff) is 32 or 33 or 145)
            {
                Thread.Sleep(10<<i);
            }
        }
    }
    static bool ClearStageOnce(string dir,string marker)
    {
        var items=Directory.GetFileSystemEntries(dir).Where(p=>p!=marker).ToArray();
        if(items.Length==0)return true;
        if(items.Length!=1||!Plain(items[0]))return false;
        string item=items[0];
        if(item==Path.Combine(dir,"archive.zip")&&File.Exists(item)){File.Delete(item);return true;}
        if(item!=Path.Combine(dir,"image")||!Directory.Exists(item))return false;
        var files=Directory.GetFileSystemEntries(item);
        if(files.Any(file=>Path.GetFileName(file) is not ("mihomo.exe" or "package.json")||!Plain(file)||!File.Exists(file)))return false;
        foreach(var file in files)File.Delete(file);
        Directory.Delete(item);
        return true;
    }

    internal static int Recover(string root,string? only=null)
    {
        int count=0;
        try
        {
            if(!Directory.Exists(root)||!Plain(root))return 0;
            if(only!=null&&(Path.GetFileName(only)!=only||!IsSession(only)&&!IsInstall(only)))return 0;
            var directories=only!=null?new[]{Path.Combine(root,only)}:
                Directory.EnumerateDirectories(root,"session-*").Concat(Directory.EnumerateDirectories(root,"install-*")).ToArray();
            foreach(var dir in directories)
            {
                try
                {
                    bool installing=IsInstall(dir);
                    if((!installing&&!IsSession(dir))||!Plain(dir))continue;
                    var marker=Path.Combine(dir,Marker);
                    if(!File.Exists(marker)||!Plain(marker))continue;
                    using(var guard=OpenMarker(marker,installing))
                    {
                        var expected=Stamp(dir);
                        if(guard.Length!=expected.Length)continue;
                        var actual=new byte[expected.Length];guard.ReadExactly(actual);
                        if(!expected.AsSpan().SequenceEqual(actual))continue;
                        // Never descend through links or unrecognized subdirectories.
                        // Delete the input first, and leave the lease until cleanup
                        // is complete, so a locked file can be retried next time.
                        if(installing)
                        {
                            if(!ClearStage(dir,marker))continue;
                        }
                        else
                        {
                            var files=Directory.GetFileSystemEntries(dir);
                            foreach(var file in files.Where(p=>p!=marker).OrderByDescending(p=>Path.GetFileName(p).StartsWith("input.",StringComparison.Ordinal)))
                            {
                                if(!Plain(file)||!Owned(Path.GetFileName(file))||Directory.Exists(file))continue;
                                File.Delete(file);
                            }
                        }
                        if(Directory.EnumerateFileSystemEntries(dir).Any(p=>p!=marker))continue;
                    }
                    if(!Plain(dir))continue;
                    File.Delete(marker);
                    for(int i=0;;i++)
                    {
                        try{Directory.Delete(dir);count++;break;}
                        catch(IOException)when(i<3&&Directory.Exists(dir)&&Plain(dir)&&!Directory.EnumerateFileSystemEntries(dir).Any())
                        {Thread.Sleep(10<<i);}
                    }
                }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        return count;
    }
    static bool Owned(string name)=>name is "input.yaml" or "input.json" or "input.cfg" or "cache.db" or "cache.db-shm" or "cache.db-wal"
        or "GeoIP.dat" or "GeoSite.dat" or "geoip.metadb" or "ASN.mmdb" or "Country.mmdb"||
        Regex.IsMatch(name,@"\Aset-[0-9a-f]{64}\.mrs\z");
}
