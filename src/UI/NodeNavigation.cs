using System.Windows.Automation;
using static OneClash.UI.Ui;

namespace OneClash.UI;

// Search terms and anchors never leave this window. An explicit jump from
// Home uses its own visit so it cannot erase a partially filtered comparison.
internal sealed class NodePosition
{
    internal string Filter="",Sort="默认排序";
    internal bool Stars;
    internal int Page,TextStart,TextLength;
    internal double Inset,Offset;
    internal string? First,Focus,Action;
    internal void Top(int page=0)
    {
        Page=page;First=Focus=Action=null;Inset=0;Offset=0;
    }
    internal int Locate(IReadOnlyList<Node> items,int size)
    {
        if(First!=null)
        {
            for(int i=0;i<items.Count;i++)if(items[i].Name==First)return Page=i/size;
            Top();
        }
        return Page=Math.Clamp(Page,0,Math.Max(0,(items.Count-1)/size));
    }
}
internal sealed class NodeVisit(string owner,Section? source=null)
{
    // UI-only entry for ordinary nodes no subscription group references. It is
    // never added to the catalog, YAML, GLOBAL or any kernel policy group.
    internal const string Ungrouped="\u0002";
    internal const string UngroupedTitle="未分组节点";
    internal readonly string Owner=owner;
    internal readonly Section? Source=source;
    internal readonly Stack<string> Parents=new();
    readonly Dictionary<string,NodePosition> _spots=new(StringComparer.Ordinal);
    internal string Group {get;private set;}="";
    internal bool Expanded {get;private set;}
    internal string? Reveal {get;set;}
    internal bool CanReturn=>Parents.Count>0||Source!=null;
    internal NodePosition Here
    {
        get
        {
            if(!_spots.TryGetValue(Group,out var spot))_spots.Add(Group,spot=new());
            return spot;
        }
    }
    internal void Resolve(Catalog directory,Routing mode)
    {
        // GLOBAL is a built-in selector, not a subscription group. The node
        // page shows only groups supplied by the profile; in global mode the
        // current global target is the preferred visible group when possible.
        var ungrouped=directory.UnreferencedNodes();
        bool Shown(string key)=>!string.IsNullOrEmpty(key)&&directory.Nodes.TryGetValue(key,out var n)&&
            n.Group&&!n.Hidden&&!n.BuiltIn;
        bool Visible(string key)=>key==Ungrouped?ungrouped.Count>0:Shown(key);
        while(!Visible(Group)&&Parents.TryPop(out var prior))Group=prior;
        if(Visible(Group))return;
        string? preferred=null;
        if(mode==Routing.Global&&directory.Nodes.TryGetValue("GLOBAL",out var global)&&Shown(global.Now))preferred=global.Now;
        if(preferred==null&&Shown(directory.Primary??""))preferred=directory.Primary;
        if(preferred==null)preferred=directory.Nodes.Values.FirstOrDefault(n=>Shown(n.Name))?.Name;
        if(preferred==null&&ungrouped.Count>0)preferred=Ungrouped;
        Group=preferred??"";
        Expanded=preferred!=null;
        Reveal=preferred;
    }
    internal void Open(string key,bool child=false,string? member=null)
    {
        if(child)
        {
            if(Parents.Count>=16||key==Group||Parents.Contains(key))return;
            Parents.Push(Group);
        }
        else Parents.Clear();
        Group=key;
        Expanded=true;
        Reveal=member==null?key:null;
        if(member==null)return;
        Here.Top();Here.First=Here.Focus=member;Here.Action="choose";
    }
    internal void Toggle(string key)
    {
        if(Group==key)
        {
            Expanded=!Expanded;
            Reveal=Expanded?key:null;
            return;
        }
        Parents.Clear();
        Group=key;
        Expanded=true;
        Reveal=key;
    }
    internal void Expand()
    {
        if(Group.Length>0)Expanded=true;
    }
    internal bool Back()
    {
        if(!Parents.TryPop(out var key))return false;
        Group=key;
        Expanded=true;
        Reveal=key;
        return true;
    }
}

internal sealed partial class MainShell
{
    readonly Dictionary<string,NodeVisit> _visits=[];
    NodeVisit? _temporary;
    NodeVisit Visit(Profile profile)
    {
        if(_temporary!=null&&_temporary.Owner==profile.Id)return _temporary;
        _temporary=null;
        if(!_visits.TryGetValue(profile.Id,out var visit))_visits[profile.Id]=visit=new(profile.Id);
        return visit;
    }
    void JumpToGroup(string? group,string? member)
    {
        if(AskToLeave(()=>JumpToGroup(group,member)))return;
        if(C.Active is not {} p)return;
        bool chooseExit=false;
        if(group=="GLOBAL")
        {
            // GLOBAL is not a subscription group card. Locate its selected
            // group (or the requested member's group) when one is visible;
            // otherwise the global exit control on the node page remains.
            group=C.Catalog.Nodes.TryGetValue(member??"",out var named)&&named.Group&&!named.BuiltIn?member:
                C.Catalog.Nodes.TryGetValue("GLOBAL",out var global)&&C.Catalog.Nodes.TryGetValue(global.Now,out var chosen)&&
                chosen.Group&&!chosen.BuiltIn?chosen.Name:null;
            chooseExit=group==null;
        }
        RememberPage();
        _temporary=new(p.Id,_current==Section.Nodes?Section.Home:_current);
        if(group!=null)_temporary.Open(group,member:member);
        Go(Section.Nodes);
        if(chooseExit&&_current==Section.Nodes&&_dialog.Visibility!=Visibility.Visible)GlobalExitDialog();
    }
    void OpenGroup(string name,bool child)
    {
        if(C.Active is not {} p)return;
        var visit=Visit(p);
        RememberPage();
        string before=visit.Group;
        visit.Open(name,child);
        if(child&&before==visit.Group)Notify("此组已在返回路径中，或嵌套过深。",true);
        Page(false);
    }
    void ToggleGroup(string name)
    {
        if(C.Active is not {} p)return;
        var visit=Visit(p);
        RememberPage();
        visit.Toggle(name);
        Page(false);
    }
    bool BackInNodes(bool editing=false)
    {
        if(_current!=Section.Nodes||C.Active is not {} p)return false;
        var visit=Visit(p);
        if(visit.Here.Filter.Length!=0&&(editing||!visit.CanReturn))
        {
            _nodeSearch?.Clear();
            return true;
        }
        if(!visit.CanReturn)return false;
        RememberPage();
        if(visit.Back())Page(false);
        else Go(visit.Source??Section.Home);
        return true;
    }

    // Freeze the entire batch, even when a filter temporarily hides a target.
    Dictionary<string,int>? _delayOrder;
    void FreezeDelays()
    {
        if(_delayOrder!=null)return;
        var now=DisplayNow;
        bool online=C.Connected;
        _delayOrder=C.Catalog.Nodes.Keys.ToDictionary(n=>n,n=>C.PreviousDelay(n)?.Rank(online,now)??int.MaxValue,StringComparer.Ordinal);
    }
    static T Identify<T>(T view,string id,string? label=null) where T:FrameworkElement
    {
        AutomationProperties.SetAutomationId(view,id);
        if(label!=null)AutomationProperties.SetName(view,label);
        return view;
    }
}
