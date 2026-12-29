namespace OneClash;

internal static partial class Bootstrap
{
    // Keep the temporary Mihomo working directory independent from the .NET
    // apphost extraction path and from redirected or unavailable %TEMP%.
    internal static string CheckDirectory()=>Path.Combine(Vault.LocalData,"OneClash-check-"+Guid.NewGuid().ToString("N"));
    internal static async Task VerifyDistribution()
    {
        var root=CheckDirectory();
        try
        {
            var vault=new Vault(root);
            var package=new CorePackage(vault);
            // Check the actual embedded GEO resources in both published binaries.
            // The local test never forwards a packet or changes network settings.
            var p=new Profile { Title="安装检查", Body="proxies:\n  - {name: Local, type: http, server: 127.0.0.1, port: 1080}"+
                "\nrules:\n  - GEOIP,telegram,Local,no-resolve\n  - IP-ASN,13335,Local,no-resolve\n  - GEOSITE,telegram,Local\n  - MATCH,REJECT" };
            var prefs=new Preferences {Transport=Transport.Local};
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await CoreSession.Validate(package,vault,p,prefs,timeout.Token);
            await using var engine=await CoreSession.Start(package,vault,new Journal(),p,prefs,true,timeout.Token);
            if(!engine.Catalog.Nodes.ContainsKey("Local") || !engine.Probe)throw new InvalidDataException();
            if(!CorePackage.License("MihomoLicense").Contains("GENERAL PUBLIC LICENSE") ||
               !CorePackage.License("GVisorLicense").Contains("Apache License") ||
               !CorePackage.License("GeoNotices").Contains("MetaCubeX") ||
               !CorePackage.License("YamlLicense").Contains("Permission is hereby granted") ||
               !CorePackage.License("Runtime").Contains(".NET Foundation"))
                throw new InvalidDataException();
        }
        finally
        {
            CleanupTemp(root);
        }
    }

    internal static void CleanupTemp(string path)
    {
        var root=Path.GetFullPath(path);
        string leaf=Path.GetFileName(root);
        if(!Regex.IsMatch(leaf,@"\AOneClash-(test|check)-[0-9a-f]{32}\z"))throw new ArgumentException("Unexpected temporary path.");
        var allowed=leaf.StartsWith("OneClash-test-",StringComparison.Ordinal)?Path.GetTempPath():Vault.LocalData;
        if(!string.Equals(Path.GetDirectoryName(root),Path.TrimEndingDirectorySeparator(allowed),StringComparison.OrdinalIgnoreCase) ||
           (Directory.Exists(root)&&File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)))
            throw new ArgumentException("Unexpected temporary path.");
        // Windows may keep an image section mapped briefly after a process has exited.
        for(int retry=0;Directory.Exists(root);retry++)
        {
            try { Directory.Delete(root,true);return; }
            catch(Exception ex) when (retry<15 && ex is UnauthorizedAccessException or IOException) {Thread.Sleep(70+retry*25);}
        }
    }
}
