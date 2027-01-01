namespace OneClash.Engine;

// Thin factory view for offline distribution checks and bundled notices.
// User-selected packages are always passed to EngineStore explicitly.
internal sealed class CorePackage(Vault vault)
{
    public static string License(string name)
    {
        if(name=="Runtime")return ".NET 10\r\n\r\n"+License("RuntimeLicense")+"\r\nWindows Desktop\r\n\r\n"+License("DesktopLicense")+"\r\n"+License("RuntimeNotices");
        if(name=="Fonts")return "KN Maiyuan\r\n"+License("RoundLicense")+"\r\n\r\nFredoka\r\n"+License("LabelLicense");
#if !ONECLASH_TUNNEL
        if(name=="DataLibraries")return "YamlDotNet\r\n"+License("YamlLicense")+"\r\n\r\nZstdSharp.Port\r\n"+License("ZstdLicense");
#endif
        if(name is not ("RoundLicense" or "LabelLicense" or "MihomoLicense" or "GVisorLicense" or "GeoNotices" or "YamlLicense" or "ZstdLicense" or "RuntimeLicense" or "DesktopLicense" or "RuntimeNotices"))
            throw new UserError("无效的许可文件。");
        using var file=typeof(CorePackage).Assembly.GetManifestResourceStream("OneClash."+name);
        if(file==null)throw new UserError("无法读取许可文件。");
        using var text=new StreamReader(file);
        return text.ReadToEnd();
    }
    public static bool IsVersion(string value)=>EngineRelease.ValidTag(value);
    internal EnginePackage Factory=>MihomoLock.Factory;
    public string Version=>Factory.Release.Tag;
    public string PathToExe=>Path.Combine(vault.Root,"engines",Factory.Release.Key,"mihomo.exe");
    internal string Digest=>Factory.Digest.ToUpperInvariant();
    public async Task Verify(CancellationToken token=default)
    {
        using var files=await new EngineStore(vault).Lock(Factory,token);
    }
}
