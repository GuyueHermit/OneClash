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
    internal double Inset;
    internal string? First,Focus,Action;
    internal void Top(int page=0)
    {
        Page=page;First=Focus=Action=null;Inset=0;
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
    internal const string All="\u0001";
    internal readonly string Owner=owner;
    internal readonly Section? Source=source;
    internal readonly Stack<string> Parents=new();
    readonly Dictionary<string,NodePosition> _spots=new(StringComparer.Ordinal);
    internal string Group {get;private set;}="";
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
        bool Valid(string key)=>key==All||directory.Nodes.TryGetValue(key,out var n)&&n.Group&&!n.Hidden;
        while(!Valid(Group)&&Parents.TryPop(out var prior))Group=prior;
        if(Valid(Group))return;
        var preferred=directory.PreferredGroup(mode);
        Group=preferred!=null&&Valid(preferred)?preferred:
            directory.Nodes.Values.FirstOrDefault(n=>n.Group&&!n.Hidden)?.Name??All;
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
        if(member==null)return;
        Here.Top();Here.First=Here.Focus=member;Here.Action="choose";
    }
    internal bool Back()
    {
        if(!Parents.TryPop(out var key))return false;
        Group=key;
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
        RememberPage();
        _temporary=new(p.Id,_current==Section.Nodes?Section.Home:_current);
        if(group!=null)_temporary.Open(group,member:member);
        Go(Section.Nodes);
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
        _delayOrder=C.Catalog.Nodes.Keys.ToDictionary(n=>n,n=>Rank(C.Delay(n)),StringComparer.Ordinal);
    }
    static int Rank(int? ms)=>ms is >0?ms.Value:int.MaxValue;
    int DelayRank(string name)=>_delayOrder?.GetValueOrDefault(name,int.MaxValue)??Rank(C.Delay(name));
    static T Identify<T>(T view,string id,string? label=null) where T:FrameworkElement
    {
        AutomationProperties.SetAutomationId(view,id);
        if(label!=null)AutomationProperties.SetName(view,label);
        return view;
    }
}
