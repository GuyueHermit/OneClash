using System.Windows.Automation;
using System.Windows.Automation.Peers;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    enum IssueSource { General, UpdateCheck, Download, Choice, TunDns }
    void OnChoiceChanged(bool missing)
    {
        if(missing)ShowNotice(Client.ChoiceReminder,true,IssueSource.Choice);
        else Resolve(IssueSource.Choice);
    }
    sealed record Issue(IssueSource Source,string Message,DateTimeOffset At,int Dialog);
    readonly List<Issue> _issues=[];
    Border? _attention,_inDialog;
    int _dialogNumber;
    LinkState? _lastAnnounced;

    // Only completed state changes and actionable failures are announced.
    // A speed sample, a retry counter or a page rebuild is not a state change.
    void Announce(string message,bool problem)
    {
        if(!IsVisible||WindowState==WindowState.Minimized||
            !AutomationPeer.ListenerExists(AutomationEvents.Notification))return;
        UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseNotificationEvent(
            problem?AutomationNotificationKind.ActionAborted:AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.ImportantMostRecent,message,problem?"issue":"connection");
    }
    void AnnounceConnection(LinkState state)
    {
        var previous=_lastAnnounced;_lastAnnounced=state;
        if(!previous.HasValue||previous==state||state==LinkState.Linking||!_ready)return;
        var view=AccessView.Read(C);
        Announce(state==LinkState.Online?view.Title+"，"+view.Scope:"连接已停止",false);
    }
    void KeepIssue(string text,IssueSource source=IssueSource.General)
    {
        // Service replies and switch failures may prefix the original guard message.
        if(text.EndsWith(TunSafety.LegacyUdpRisk,StringComparison.Ordinal))
        {
            text=text[..^TunSafety.LegacyUdpRisk.Length]+"旧网卡服务不支持 Fake-IP。请关闭 Fake-IP 或更新服务。";
            source=IssueSource.TunDns;
        }
        else if(text.EndsWith(TunSafety.UdpRisk,StringComparison.Ordinal))source=IssueSource.TunDns;
        string safe=Journal.Clean(text);
        _issues.RemoveAll(i=>source==IssueSource.General?i.Message==safe:i.Source==source);
        _issues.Add(new(source,safe,DisplayNow,_inDialog==null?0:_dialogNumber));
        DrawIssues();
        Announce(Covered?"有操作需要处理，请关闭遮罩后查看。":safe,true);
    }
    void Resolve(IssueSource source)
    {
        if(_issues.RemoveAll(i=>i.Source==source)>0)DrawIssues();
    }
    void DrawIssues()
    {
        // Home has its own live group-specific action. An unrelated open
        // editor must not gain a button which would replace that editor.
        if(_attention!=null)Draw(_attention,_issues.LastOrDefault(i=>i.Source!=IssueSource.Choice||_current!=Section.Home),false);
        if(_inDialog!=null)Draw(_inDialog,_issues.LastOrDefault(i=>i.Dialog==_dialogNumber&&i.Source!=IssueSource.Choice),true);
        void Draw(Border slot,Issue? issue,bool modal)
        {
            slot.Visibility=issue==null?Visibility.Collapsed:Visibility.Visible;
            if(issue==null){slot.Child=null;return;}
            string key=modal?"issue.dialog":"issue";
            var line=Identify(P($"{issue.At:HH:mm}   {issue.Message}",13,"Bad"),key+".text");
            var message=Scroll(line);message.MaxHeight=modal?64:86;
            var close=Identify(IBtn("close","关闭此提示",()=>
            {
                if(_issues.Remove(issue))DrawIssues();
            }),key+".dismiss");
            Button? action=null;
            if(!modal)
            {
                action=issue.Source switch
                {
                    IssueSource.UpdateCheck=>Btn("重试检查",CheckClientUpdates,"refresh","link",34,6),
                    IssueSource.Choice=>Btn("重选节点",()=>RepairChoice(),"nodes","link",34,6),
                    IssueSource.TunDns=>Btn("网卡选项",TunDialog,"shield","link",34,6),
                    _=>Btn("运行诊断",Diagnostics,"diagnostics","link",34,6)
                };
                Identify(action,key+".action");
            }
            slot.Child=Card(Columns("auto * auto auto",Icon("info",18,"Bad").M(right:10),
                message,action?.M(left:10),close.M(left:6)),new Thickness(12,5,6,5),12);
        }
    }
}
