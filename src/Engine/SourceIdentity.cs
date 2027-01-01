namespace OneClash.Engine;

internal sealed partial record Catalog
{
    // Provider members come from the controller already qualified. Persist
    // static choices separately too, so losing a static node cannot silently
    // switch to a homonym in a feed. Keep the v1 service wire format.
    const string Static="⟦⟧ ", Unknown="⟦⟧? ";
    // A user-authorized direct alias carries its own grant. This prefix
    // cannot be a static name or a qualified provider name.
    const string Grant="⟦⟧! ";
    internal static bool Granted(string? stored)=>stored?.StartsWith(Grant,StringComparison.Ordinal)==true;
    internal static string Unwrap(string text)=>Granted(text)?text[Grant.Length..]:text;
    internal static string AllowAlias(string value)=>Grant+value;
    internal bool DirectAlias(string? key)=>key!=null&&Nodes.TryGetValue(key,out var item)&&!item.Group&&!item.BuiltIn&&
        item.Type.ToLowerInvariant() is "direct" or "compatible" or "pass" or "passrule" or "pass-rule";
    internal bool ChangedType(string? stored,string? key)=>stored!=null&&!Granted(stored)&&DirectAlias(key);
    internal string Command(string? saved,string name)=>DirectAlias(name)&&(saved==null||Granted(saved))?Grant+name:name;
    internal string StoreKey(string key)=>Providers.Count!=0&&Nodes.TryGetValue(key,out var item)&&
        item.Provider==null&&!item.BuiltIn&&!item.Group ? Static+key : key;

    internal string? RestoreKey(string saved,Node? group=null)
    {
        saved=Unwrap(saved);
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
    internal bool IsHeld(Node n,Profile p)
    {
        if(n.Now!="REJECT"||!p.Selection.TryGetValue(n.Name,out var pin)||pin=="REJECT")return false;
        string? resolved=RestoreKey(pin,n);
        if(Replaced(p,n.Name,resolved))return true;
        return ChangedType(pin,resolved)||resolved==null;
    }
    internal bool NeedsChoice(Profile p)=>Nodes.Values.Any(n=>n.Group&&IsHeld(n,p));

    // A legacy bare name is only unambiguous in its original subscription.
    // Preserve that identity *before* the replacement can become live, even
    // for an inactive profile edited before the first provider lookup.
    const string AbsentGroup="⟦⟧# ";
    internal static bool LocalKey(string key)=>Unwrap(key).StartsWith(Static,StringComparison.Ordinal)||
        key.StartsWith(AbsentGroup,StringComparison.Ordinal);
    internal Profile PreserveSources(Catalog? prior,Profile previous,Profile p)
    {
        bool sameFeeds=prior!=null&&prior.Providers.Count==Providers.Count&&!prior.Providers.Except(Providers).Any();
        string Keep(string saved)
        {
            string key=Unwrap(saved);
            string grant=Granted(saved)?Grant:"";
            if(key.StartsWith(AbsentGroup,StringComparison.Ordinal))
            {
                string raw=key[AbsentGroup.Length..];
                return Nodes.GetValueOrDefault(raw)?.Group==true?raw:saved;
            }
            if(key.StartsWith(Static,StringComparison.Ordinal))
            {
                string raw=key[Static.Length..];
                return Nodes.GetValueOrDefault(raw) is {Group:false,BuiltIn:false,Provider:null}
                    ? grant+StoreKey(raw) : saved;
            }
            if(Qualified(key))return saved;
            var next=Nodes.GetValueOrDefault(key);
            if(next?.BuiltIn==true)return saved;
            if(prior==null)return Missing(key);
            var old=prior.Nodes.GetValueOrDefault(key);
            if(old?.BuiltIn==true)return saved;
            if(old?.Group==true)return next?.Group==true?saved:AbsentGroup+key;
            if(old==null&&prior.Providers.Count!=0)
            {
                // A pre-upgrade feed choice is still unbound. If the source
                // set changed, no lookup in the new directory can prove it.
                if(next!=null||!sameFeeds)return Missing(key);
                return saved;
            }
            // Preserve plain static-only settings on the legacy wire. On a
            // collision a group must never impersonate a proxy, or vice versa.
            return Providers.Count!=0||next?.Group==true ? grant+Static+key : saved;
        }

        var pins=new Dictionary<string,string>(p.Selection);
        foreach(var (group,old) in p.Selection)
        {
            if(Nodes.TryGetValue(group,out var node)&&!node.Selectable)
                throw new UserError("原手选分组已变为不可选项，已保留旧配置。请检查订阅，或将新配置单独导入。");
            if(previous.Selection.GetValueOrDefault(group)==old)pins[group]=Keep(old);
        }
        var known=previous.Stars.ToHashSet(StringComparer.Ordinal);
        var stars=p.Stars.Select(star=>known.Contains(star)?Keep(star):star).Distinct(StringComparer.Ordinal).ToList();
        return pins.SequenceEqual(p.Selection)&&stars.SequenceEqual(p.Stars)?p:p with {Selection=pins,Stars=stars};
    }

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
        if(changes!=null||!profile.Stars.SequenceEqual(stars))
            profile=profile with {Selection=changes??profile.Selection,Stars=stars};
#if !ONECLASH_TUNNEL
        if(Frozen)return BindProofs(profile);
#endif
        return profile;
    }
}

internal static partial class Configuration
{
    internal static void CheckLegacy(Profile p,Preferences prefs,bool service)
    {
        var catalog=Build(p,prefs).Catalog;
        if(catalog.Providers.Count>0||p.Selection.Values.Any(name=>Catalog.Qualified(name)||catalog.DirectAlias(name)))
            throw LegacyError(service);
        // A legacy rules listener may accept connections before restoring a
        // saved selection. Default static choices never need that transition.
        foreach(var (name,key) in p.Selection)
        {
            if(!catalog.Nodes.TryGetValue(name,out var node)||!node.Selectable)continue;
            if(!node.Members.Contains(key))throw LegacyError(service);
            CheckLegacyPin(catalog,name,key,service);
            if(prefs.Mode==Routing.Rule&&node.Members.FirstOrDefault()!=key)
                throw LegacyError(service);
        }
        if(prefs.Mode==Routing.Global)CheckLegacyGlobal(catalog,service);
    }
    // Old fallback and URL-test groups can switch away from an explicitly
    // selected proxy on a failed health check, even in static subscriptions.
    // Leave unpinned policies and the "restore automatic" action available.
    internal static void CheckLegacyPin(Catalog catalog,string group,string key,bool service)
    {
        if(key.Length==0)return;
        if(Catalog.Granted(key))throw LegacyError(service);
        if(catalog.Nodes.TryGetValue(group,out var node)&&node.Automatic)
            throw new UserError(service
                ?"旧网卡服务无法保持自动组的手选节点。请先在「接入方式」更新服务，或在断开后选择「恢复自动」。"
                :"当前内核无法保持自动组的手选节点。请切回随附内核，或在断开后选择「恢复自动」。");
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
