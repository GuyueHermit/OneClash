using System.Windows.Automation;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    // Replace the entire presentation, including dialogs and automation peers.
    // No user-supplied strings are bound in this view. Keep the live editor
    // detached so returning never serializes or submits a sensitive draft.
    Action? _feedbackTick,_hideAddress;
    CancellationTokenSource? _feedback;
    bool Covered=>_feedback!=null;
    WeakReference<UIElement>? _beforeCover;
    internal void Cover()
    {
        if(Covered||_exiting)return;
        _hideAddress?.Invoke();
        if(Keyboard.FocusedElement is UIElement origin)_beforeCover=new(origin);
        _flyout?.Close();_trayReadout=null;_trayBack=null;
        var lifetime=_feedback=new CancellationTokenSource();
        var cancellation=lifetime.Token;
        _toastTimer.Stop();_message.Visibility=Visibility.Collapsed;
        Root.Children.Clear();
        var leave=Identify(Btn("关闭遮罩",Uncover,"privacy","outline"),"privacy.leave");
        var title=HStack(ConnectionMark(32).M(right:12),T("OneClash",21,"Ink",true),Badge("临时遮罩已开启","Accent","Selected").M(left:16));
        var head=Box(title,"Clear",0);DragArea(head);
        var bar=Columns("* auto auto auto auto",head,leave,IBtn("min","最小化",()=>WindowState=WindowState.Minimized).M(left:14),
            IBtn("max","最大化 / 还原",Maximize),IBtn("close",C.Prefs.KeepInTray?"隐藏到托盘":"退出",Close));
        var status=T("",27,"Ink",true);var scope=P("",14,"Sub");var updated=T("",13,"Sub");
        var controls=new Border();
        var summary=Card(Columns("* auto",VStack(status,scope.M(top:4),updated.M(top:9)),controls),Pad(22,17));
        var counts=T("",15,"Ink",true);
        var issues=P("",13,"Sub");
        var plot=new TrafficPlot{History=C.History,Seconds=_interval,Height=78};
        var speed=T("",15,"Accent",true);
        var live=VStack(Line().M(0,14,0,12),speed,plot.M(top:10));
        var info=Card(VStack(counts,issues,live),Pad(22,16));
        var detail=new Border();
        var note=P("",13,"Accent");note.Visibility=Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(note,AutomationLiveSetting.Polite);
        void Say(string message,bool error=false)
        {
            note.Text=message;note.Foreground=B(error?"Bad":"Accent");note.Visibility=Visibility.Visible;
        }
        bool checking=false;
        async void Check()
        {
            if(checking||cancellation.IsCancellationRequested)return;
            checking=true;detail.Child=null;Say("正在检查本机状态…");
            try
            {
                var report=await LocalReport.Inspect(C,ShortcutStatus(),cancellation);
                if(cancellation.IsCancellationRequested)return;
                string safe=report.Text;
                var consent=new Border();
                var copy=Identify(Btn("复制诊断摘要",()=>
                {
                    var cancel=Btn("取消",()=>consent.Child=null,style:"ghost");
                    var accept=Identify(Btn("确认复制",()=>
                    {
                        if(cancellation.IsCancellationRequested)return;
                        try{Clipboard.SetText(safe);Say("已复制诊断摘要");consent.Child=null;}
                        catch{Say("无法使用剪贴板，请稍后重试。",true);}
                    },"copy","primary"),"privacy.confirm");
                    consent.Child=VStack(P("只复制下方脱敏摘要，不包含原始日志和配置。",13,"Sub"),
                        HStack(cancel,accept.M(left:8)).M(top:8)).M(top:12);
                    Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>{if(cancel.IsVisible)cancel.Focus();});
                },"copy","soft"),"privacy.copy");
                var findings=report.Items.Where(row=>row.Passed==false).Select(row=>row.Topic).Distinct().ToList();
                Say(findings.Count==0?"本机检查已完成，请核对摘要。":"有项目需要检查，请核对下方建议。",findings.Count>0);
                var block=VStack(Columns("* auto",T("脱敏诊断摘要",16,"Ink",true),copy),consent);
                foreach(var topic in findings)
                {
                    var (impact,next)=Advice(topic);
                    block.Children.Add(P("影响 · "+impact+"  下一步 · "+next,13,"Warn").M(top:8));
                }
                block.Children.Add(Identify(P(safe,13,"Sub"),"privacy.summary").M(top:12));
                detail.Child=Card(block,Pad(22,16)).M(top:12);
                _=Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>{if(copy.IsVisible){copy.Focus();copy.BringIntoView();}});
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {if(!cancellation.IsCancellationRequested)Say("本机检查未完成，稍后可重试。",true);}
            finally{checking=false;}
        }
        var action=Identify(Btn("运行诊断",Check,"diagnostics","primary"),"privacy.diagnostics");
        var explanation=P("已隐藏节点、订阅、地址、域名、进程、路径、日志和弹窗。遮罩仅在应用内生效，不能阻止系统截屏。",13,"Sub");
        var content=VStack(summary,info.M(top:12),Card(Columns("* auto",explanation.M(right:16),action),Pad(22,16)).M(top:12),note.M(top:12),detail);
        var panel=Rows("64 *",bar,Scroll(content)).M(24,0,24,20);
        Root.Children.Add(panel);
        AccessView? previous=null;IEngineSession? priorSession=null;string? owner=null;
        var stopVersion=-1;CancellationTokenSource? shownTest=null;
        CancellationTokenSource? transfer=null;
        var lastLog=-1;
        string log="";
        _feedbackTick=()=>
        {
            var view=AccessView.Read(C);
            status.Text=view.Title;
            AutomationProperties.SetHelpText(status,view.Scope);
            scope.Text=view.Mark==LinkState.Linking?view.Scope:"";
            scope.Visibility=scope.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            if(transfer!=_download||previous!=view||priorSession!=C.Runtime||owner!=C.Active?.Id||stopVersion!=C.StopVersion||shownTest!=C.TestHandle)
            {
                previous=view;priorSession=C.Runtime;owner=C.Active?.Id;stopVersion=C.StopVersion;shownTest=C.TestHandle;
                var download=transfer=_download;
                controls.Child=HStack(download==null?null:Btn(_downloadPercent<0?"取消检查更新":"取消下载更新",()=>
                {
                    if(download==_download&&!download.IsCancellationRequested)download.Cancel();
                },"download").M(right:10),C.Testing?Btn("停止测速",C.BindStopTest(),"stop","outline").M(right:10):null,
                    view.Power is PowerAction.Stop or PowerAction.Cancel?Btn(view.Action,BindPower(view),"power","outline"):null);
            }
            bool sampled=C.Connected&&C.History.Count>0;
            updated.Text=(C.Testing?ProgressText():"OneClash "+ProductInfo.Version+"   ·   Windows "+ProductInfo.Platform)+
                (C.Connected?"   ·   "+RouteName(C.Prefs.Mode)+"模式":"")+
                (C.Connected&&C.StartedAt is {} when?"   ·   "+Duration(DisplayNow-when):"");
            counts.Text=C.State.Profiles.Count==0?"":$"{C.State.Profiles.Count} 份配置    ·    {C.Catalog.Count} 个节点    ·    {C.Catalog.Rules.Count} 条订阅规则"+
                (sampled?$"    ·    {C.Traffic.Count} 条活动连接":"");
            if(lastLog!=C.Log.Version)
            {
                var lines=C.Log.Read(out lastLog);
                int errors=lines.Count(x=>x.Level=="error");
                log=lines.Length==0?"":$"{lines.Length} 条日志"+(errors>0?$"，其中 {errors} 条错误":"");
            }
            int affected=RouteView.Map(C.Catalog,C.Active,C.Prefs.Mode).Affected.Count;
            issues.Text=string.Join("   ·   ",new[]{log,affected>0?$"{affected} 个组需重选":""}.Where(x=>x.Length>0));
            counts.Visibility=counts.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            issues.Visibility=issues.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            issues.Margin=new Thickness(0,counts.Text.Length>0?6:0,0,0);
            live.Visibility=C.Connected?Visibility.Visible:Visibility.Collapsed;
            info.Visibility=counts.Text.Length>0||issues.Text.Length>0||C.Connected?Visibility.Visible:Visibility.Collapsed;
            speed.Text=sampled?$"下载  {Size(C.History[^1].Down,true)}     上传  {Size(C.History[^1].Up,true)}":
                C.TrafficReadFailed?"读取失败":C.Connected?"等待首次采样":"";
            if(sampled&&C.TrafficReadFailed)speed.Text+="   ·   读取失败，显示上次结果";
            plot.Visibility=sampled?Visibility.Visible:Visibility.Collapsed;
            if(sampled)plot.InvalidateVisual();
        };
        _feedbackTick();
        if(!_preview)Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>{if(leave.IsVisible)leave.Focus();});
    }
    internal void Uncover()
    {
        if(_feedback==null)return;
        _flyout?.Close();
        _feedback.Cancel();_feedback.Dispose();_feedback=null;_feedbackTick=null;
        Root.Children.Clear();
        Root.Children.Add(_shell);Root.Children.Add(_dialog);Root.Children.Add(_busy);Root.Children.Add(_message);
        if(_themePending)SyncSystemTheme();
        ReadTick();
        var saved=_beforeCover;_beforeCover=null;
        Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>
        {
            if(Covered)return;
            if(saved!=null&&saved.TryGetTarget(out var previous)&&previous.IsVisible&&previous.IsEnabled)previous.Focus();
            else if(_dialog.Visibility==Visibility.Visible)_dialog.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            else ByAction(_header,"privacy.enter")?.Focus();
        });
    }

    FrameworkElement CoveredTray(Action close)
    {
        var title=T("",17,"Ink",true);
        var actions=new Border();
        AccessView? prior=null;IEngineSession? session=null;int version=-1;
        _trayReadout=()=>
        {
            var view=AccessView.Read(C);title.Text=view.Title;
            if(view==prior&&session==C.Runtime&&version==C.StopVersion)return;
            prior=view;session=C.Runtime;version=C.StopVersion;
            var stop=BindPower(view);
            actions.Child=view.Power is PowerAction.Cancel or PowerAction.Stop?
                Btn(view.Action,()=>{close();stop();},"power").M(top:12):null;
        };
        _trayReadout();
        var panel=Card(VStack(HStack(ConnectionMark(30).M(right:10),title),T("临时遮罩已开启",13,"Sub").M(top:8),
            actions,Btn("打开反馈界面",()=>{close();BringBack();},"privacy","soft").M(top:12),
            Line().M(0,14,0,12),Btn("退出",()=>{close();Quit();},"exit","danger").At(Horizontal.Right)),Pad(18,16));
        panel.Width=300;panel.Effect=Shadow();return panel.M(16,16,16,16);
    }
}
