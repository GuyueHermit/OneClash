namespace OneClash.Engine;

internal sealed partial record Catalog
{
    // Provider members come from the controller already qualified. Persist
    // static choices separately too, so losing a static node cannot silently
    // switch to a homonym in a feed. Keep the v1 service wire format.
    const string Static="⟦⟧ ", Unknown="⟦⟧? ";
    internal string StoreKey(string key)=>Providers.Count!=0&&Nodes.TryGetValue(key,out var item)&&
        item.Provider==null&&!item.BuiltIn&&!item.Group ? Static+key : key;

    internal string? RestoreKey(string saved,Node? group=null)
    {
        bool Allowed(string k)=>group==null||group.Members.Contains(k,StringComparer.Ordinal);
        if(saved.StartsWith(Static,StringComparison.Ordinal))
        {
            string raw=saved[Static.Length..];
            return Nodes.TryGetValue(raw,out var n)&&n.Provider==null&&!n.Group&&!n.BuiltIn&&Allowed(raw)?raw:null;
        }
        if(saved.StartsWith('⟦')||Providers.Count==0||Nodes.TryGetValue(saved,out var item)&&(item.Group||item.BuiltIn))
            return Allowed(saved)&&Nodes.ContainsKey(saved)?saved:null;
        // Old profiles only stored a display name. Restrict migration to
        // an unambiguous member of the original group.
        string? match=null;
        foreach(string name in group?.Members.AsEnumerable()??Nodes.Keys)
        {
            if(!Nodes.TryGetValue(name,out var n)||n.Group||n.RawName!=saved)continue;
            if(match!=null&&match!=name)return null;
            match=name;
        }
        return match;
    }
    internal static bool Qualified(string value)=>value.StartsWith('⟦');
    internal static string Missing(string value)=>Qualified(value)?value:Unknown+value;
    internal bool IsHeld(Node n,Profile p)=>n.Now=="REJECT"&&p.Selection.TryGetValue(n.Name,out var pin)&&
        pin!="REJECT"&&RestoreKey(pin,n)==null&&(Providers.Count>0||Qualified(pin)||n.Automatic);
    internal bool NeedsChoice(Profile p)=>Nodes.Values.Any(n=>n.Group&&IsHeld(n,p));

    internal Profile BindSources(Profile profile)
    {
        if(Providers.Count==0)return profile;
        Dictionary<string,string>? changes=null;
        foreach(var (group,old) in profile.Selection)
        {
            if(Qualified(old)||!Nodes.TryGetValue(group,out var n))continue;
            var value=RestoreKey(old,n) is {} name?StoreKey(name):Missing(old);
            if(old!=value)(changes??=new(profile.Selection))[group]=value;
        }
        var stars=profile.Stars.Select(old=>Qualified(old)?old:RestoreKey(old) is {} name?StoreKey(name):Missing(old)).ToList();
        if(changes==null&&profile.Stars.SequenceEqual(stars))return profile;
        return profile with {Selection=changes??profile.Selection,Stars=stars};
    }
}

internal static partial class Configuration
{
    internal static void CheckLegacy(Profile p,Preferences prefs,bool service)
    {
        var catalog=Build(p,prefs).Catalog;
        if(catalog.Providers.Count>0||p.Selection.Values.Any(Catalog.Qualified))
            throw LegacyError(service);
        if(prefs.Mode==Routing.Global)CheckLegacyGlobal(catalog,service);
    }
    internal static void CheckLegacyGlobal(Catalog catalog,bool service)
    {
        if(catalog.Providers.Count>0||catalog.Nodes.TryGetValue("GLOBAL",out var global)&&
            (!global.Selectable||global.Automatic))throw LegacyError(service);
    }
    static UserError LegacyError(bool service)=>new(service
        ?"当前网卡服务无法保护此订阅的选线。请先在「接入方式」更新服务，或使用随附内核和本地端口。"
        :"当前内核无法核对集合来源或保护全局选线。请在设置中切回随附内核。");
}
