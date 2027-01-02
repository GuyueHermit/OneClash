using Microsoft.Win32;
using System.Windows.Automation;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    static readonly (string Label,int Key)[] UpdateOptions=[
        ("仅手动",0),("每 15 分钟",15),("每 30 分钟",30),("每小时",60),("每 3 小时",180),("每 6 小时",360),
        ("每 12 小时",720),("每天",1440),("每 3 天",4320),("每周",10080)
    ];
    static Border ReloadNote(string text)=>Box(Columns("auto *",Icon("refresh",16,"Accent").M(right:8),P(text,13,"Sub")),"Mint",12,Pad(12,8));
    FrameworkElement ProfilesView()
    {
        int count=C.State.Profiles.Count;
        var title=T($"共 {count} 份配置",14,"Sub",true);
        var actions=HStack(C.State.Profiles.Any(p=>p.Remote)?Btn(BatchAction,BindRefreshAll(),_batchRefresh==null?"refresh":"close").M(right:10):null,
            Btn("导入文件",PickLocal,"folder").M(right:10),Btn("添加订阅",()=>ProfileDialog(),"add","primary"));
        var top=Columns("* auto",title,actions).M(bottom:17);
        if(count==0)
        {
            var banner=new Grid{Height=210};
            banner.Children.Add(new Breeze{Mini=true});
            var greeting=VStack(T("添加第一份配置",24,"Ink",true),
                Btn("添加订阅",()=>ProfileDialog(),"link","primary",41,19).At().M(top:19));
            banner.Children.Add(greeting.At().M(left:29));
            UIElement Option(string icon,string label,string detail,Action act)
            {
                var row=Columns("auto * auto",Tile(icon,"Accent","Selected",40,21).M(right:14),
                    T(label,15,"Ink",true).At(Horizontal.Stretch).M(right:10),
                    Icon("chevron",16,"Muted"));
                return Click(row,act,"Card","Edge",15,padding:Pad(19,18),tip:label+" · "+detail);
            }
            var choices=Columns("* 14 *",Option("folder","导入文件","选择或拖入 YAML 配置文件",PickLocal),null,
                Option("clipboard","粘贴配置","支持 YAML、Base64 和分享链接",()=>ProfileDialog(initial:2)));
            return Scroll(VStack(banner,choices.M(top:15)));
        }
        var list=VStack();
        var rows=new Dictionary<string,FrameworkElement>();
        var viewer=Identify(Scroll(list),"profiles.list","其他订阅与配置");
        var clocks=new List<(TextBlock Label,string Prefix,DateTimeOffset Updated)>();
        void RefreshTime()
        {
            var now=DisplayNow;
            foreach(var (label,prefix,updated) in clocks)
            {
                if(!label.IsVisible&&!_preview)continue;
                if(viewer.IsAncestorOf(label))
                {
                    double y=label.TranslatePoint(new Point(),viewer).Y;
                    if(y+label.ActualHeight<0||y>viewer.ActualHeight)continue;
                }
                var value=prefix+TimeAgo(updated,now);
                if(value!=label.Text)label.Text=value;
            }
        }
        long minute=-1;
        _tick=()=>
        {
            var current=DisplayNow.ToUnixTimeSeconds()/60;
            if(minute!=current){minute=current;RefreshTime();}
        };
        viewer.ScrollChanged+=(_,_)=>RefreshTime();
        viewer.IsVisibleChanged+=(_,_)=>RefreshTime();
        foreach(var p in C.State.Profiles.Where(p=>p.Id!=C.Active?.Id))
        {
            var card=ProfileCard(p,clocks).M(bottom:12);
            rows[p.Id]=card;list.Children.Add(card);
        }
        KeepPlace(_profileReading,viewer,rows);
        var current=C.Active is {} active?ProfileCard(active,clocks).M(bottom:12):null;
        var reload=C.Connected&&C.Active!=null?ReloadNote("当前已连接：更新、切换或编辑当前订阅会立即重载连接。").M(bottom:12):null;
        return reload==null?Rows("auto auto *",top,current,viewer):Rows("auto auto auto *",top,reload,current,viewer);
    }

    readonly ReadingPosition _profileReading=new();
    FrameworkElement ProfileCard(Profile p,List<(TextBlock,string,DateTimeOffset)> clocks)
    {
        bool active=C.Active?.Id==p.Id;
        bool refreshing=C.Refreshing(p.Id);
        bool failed=p.Error.Length>0;
        string key="profile."+p.Id+".";
        var mark=Tile(p.Remote?"link":"logs",active?"Accent":"Sub",active?"Selected":"Well",40,20);
        var label=LineName(p.Title,16,"Ink",true).Tip(p.Title);
        var line=Columns("auto * auto",active?Badge("使用中","Accent","Selected").M(right:8):null,label,
            failed?Badge("更新失败","Bad","Rose").M(left:8):null);
        string kind=p.Remote?"远程订阅":"本地配置";
        string nodes=C.Counts.TryGetValue(p.Id,out int n)&&n>0?$"   ·   {n} 个节点":"";
        string prefix=kind+nodes+(p.Remote?"   ·   最近成功  ":"   ·   保存时间  ");
        var subtitle=T(prefix+TimeAgo(p.Updated,DisplayNow),13,"Sub").M(top:4);
        subtitle.ToolTip=p.Updated.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz");
        clocks.Add((subtitle,prefix,p.Updated));
        var mini=VStack(line,subtitle);
        var actions=HStack();
        if(p.Remote)
        {
            string action=refreshing?"更新中":failed?"重试":"更新";
            var sync=Identify(Btn(action,()=>RefreshSingle(p.Id),"refresh","link",36,8),key+"refresh",action+"订阅 · "+p.Title);
            Available(sync,!refreshing,"正在更新这份订阅");
            sync.ToolTip=refreshing?"正在更新订阅":active&&C.Connected?"更新订阅，配置有变化时会立即重载":"更新这份订阅";
            ToolTipService.SetShowOnDisabled(sync,true);
            actions.Children.Add(sync.M(right:4));
        }
        actions.Children.Add(Identify(IBtn("rules","管理规则 · "+p.Title,()=>OpenRules(p.Id)),key+"rules"));
        Button more=null!;
        more=Identify(IBtn("more","更多操作 · "+p.Title,()=>
        {
            var options=new List<(string,bool,Action)>{
                ("编辑配置",false,()=>ProfileDialog(p)),
                ("管理此配置的规则",false,()=>OpenRules(p.Id)),
                ("编辑配置内容",false,()=>EditContent(p,false)),
                ("另存为本地副本",false,()=>EditContent(p,true)),
                ("导出原始配置…",false,()=>ExportProfile(p))
            };
            if(p.Remote)options.Add(("复制订阅链接",false,()=>Ask("复制订阅链接？","链接可能含访问凭据。复制后，能读取剪贴板的应用可能获取订阅。","复制链接",
                ()=>Copy(p.Url,"订阅链接已复制，请妥善保管"))));
            if(p.Previous.Length>0)options.Add(("恢复上一版",false,()=>Ask("恢复上一版配置？",
                "重新校验上一版内容，保留个人规则和手选设置。"+(active&&C.Connected?"当前连接将重新加载配置。":"")+
                (p.Remote?"下次更新仍会同步服务商的内容。":""),
                "恢复",()=>Run(t=>ApplySwitch(ct=>C.RestoreProfile(p,ct),t),"正在恢复配置","已恢复上一版"))));
            options.Add(("删除配置",false,()=>DeleteProfile(p)));
            Popup(more,options);
        }),key+"more");
        actions.Children.Add(more.M(left:4));
        var block=VStack(Columns("auto *",mark.M(right:12),mini));
        if(p.Remote)
        {
            var q=p.Quota;
            string when=refreshing?"正在更新订阅":p.NextUpdate==null?"仅手动更新":
                (failed?"下次重试  ":"下次更新  ")+p.NextUpdate.Value.ToLocalTime().ToString("MM-dd HH:mm");
            var dates=HStack(Icon("timer",16,"Sub").M(right:6),T(when,13,"Sub"));
            string quantity=QuotaLabel(q);
            var quota=quantity.Length>0?T(quantity,13,q.HasUsed&&q.HasTotal&&q.Used>=q.Total?"Bad":"Sub"):null;
            if(quota!=null)quota.ToolTip="服务商上次上报 · "+(q.Reported?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz")??"时间未知");
            var expire=q.Expires is <=0 or >253402300799?null:T(DateTimeOffset.FromUnixTimeSeconds(q.Expires).ToLocalTime().ToString("yyyy-MM-dd")+
                (q.Expired?" 已过期":" 到期"),13,q.Expired?"Bad":"Sub");
            var facts=new WrapPanel();
            if(quota!=null)facts.Children.Add(quota.M(right:12));
            if(expire!=null)facts.Children.Add(expire.M(right:12));
            block.Children.Add(Columns("* auto",facts,dates).M(top:12));
            if(q.HasUsed&&q.Total>0)
            {
                var bar=new ProgressBar{Value=Math.Clamp(100d*q.Used/q.Total,0,100),Maximum=100,Height=5,
                    Foreground=B(q.Used>=.93*q.Total?"Warn":"Accent"),Background=B("Well"),BorderThickness=new(0)};
                block.Children.Add(Identify(bar,key+"quota",quantity).M(top:8));
            }
        }
        if(failed)
        {
            string reason=Journal.Clean(p.Error);
            var note=T("保留上次可用配置 · "+reason,13,"Bad").Tip(reason);
            block.Children.Add(Columns("auto *",Icon("info",17,"Bad").M(right:6),note).M(top:12));
        }
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        Button switchButton=null!;
        if(active)
        {
            var main=new Border{Child=block,Padding=new Thickness(18,16,8,16)};
            Grid.SetColumn(main,0);grid.Children.Add(main);
        }
        else
        {
            // One full-card target gives the card a single hover highlight and
            // lets a click anywhere outside its actions switch the profile.
            switchButton=Identify(Click(block,()=>UseProfile(p),bg:"Card",padding:new Thickness(18,16,8,16),radius:15,
                tip:"切换到订阅 · "+p.Title),key+"card","切换到订阅 · "+p.Title);
            switchButton.Style=(Style)Application.Current.FindResource("CardSwitch");
            Grid.SetColumnSpan(switchButton,2);
            switchButton.HorizontalAlignment=HorizontalAlignment.Stretch;
            switchButton.VerticalAlignment=VerticalAlignment.Stretch;
            grid.Children.Add(switchButton);
        }
        var actionHost=actions.M(0,16,16,0).At(Horizontal.Right,Vertical.Top);
        Grid.SetColumn(actionHost,1);grid.Children.Add(actionHost);
        if(switchButton!=null)
        {
            void ReserveActions()
            {
                double width=actions.ActualWidth>0?actions.ActualWidth:140;
                double right=width+16;
                var pad=switchButton.Padding;
                if(Math.Abs(pad.Right-right)>0.5)switchButton.Padding=new Thickness(pad.Left,pad.Top,right,pad.Bottom);
            }
            actions.SizeChanged+=(_,_)=>ReserveActions();
            switchButton.Loaded+=(_,_)=>ReserveActions();
            grid.Loaded+=(_,_)=>ReserveActions();
        }
        var card=Card(grid,new Thickness(0),16).M(bottom:12);
        AutomationProperties.SetAutomationId(card,key+"frame");
        if(active)
        {
            card.BorderBrush=B("Accent");
            return Identify(card,key+"card");
        }
        var hover=new Border{Background=B("Over"),CornerRadius=new CornerRadius(15),IsHitTestVisible=false,Opacity=0};
        AutomationProperties.SetAutomationId(hover,key+"hover");
        Grid.SetColumnSpan(hover,2);grid.Children.Add(hover);
        card.MouseEnter+=(_,_)=>hover.Opacity=1;
        card.MouseLeave+=(_,_)=>hover.Opacity=0;
        return card;
    }

    internal static string QuotaLabel(Quota q)
    {
        if(!q.HasUpload&&!q.HasDownload&&!q.HasTotal&&q.Expires<=0)return "";
        var used=q.HasUsed?Size(q.Used):q.HasUpload?"上传 "+Size(q.Upload):q.HasDownload?"下载 "+Size(q.Download):"未知";
        var quantity=q.HasUpload||q.HasDownload||q.HasTotal?$"  {used} / {(q.HasTotal?Size(q.Total):"未知")}":"";
        return "服务商上报 "+(q.Reported?.ToLocalTime().ToString("MM-dd HH:mm")??"时间未知")+quantity;
    }

    void UseProfile(Profile target)
    {
        var current=C.Active?.Id;
        var session=C.Runtime;
        var ticket=C.StopVersion;
        Run(t=>ApplySwitch(ct=>
        {
            if(ticket!=C.StopVersion||current!=C.Active?.Id||session!=C.Runtime||
                !C.State.Profiles.Any(p=>p.Id==target.Id&&p.Url==target.Url&&p.Body==target.Body))
                throw new UserError("订阅或会话已变化，请重新选择。");
            return C.Use(target.Id,ct);
        },t),"正在校验并切换配置","已切换配置");
    }
    void DeleteProfile(Profile p)
    {
        bool active=p.Id==C.Active?.Id;
        if(active&&(C.Connected||C.Connecting||C.Recovering))
        {
            Modal("正在使用这份配置",P("请先切换到其他配置或断开连接，再删除这份配置。"));return;
        }
        var replacement=active?C.State.Profiles.FirstOrDefault(x=>x.Id!=p.Id):null;
        string effect=active?(replacement is {} next?$"删除后会自动使用「{next.Title}」，不会自动连接。":"删除后需要重新添加配置。"):"不影响当前连接。";
        Ask("删除配置？","将从本机删除「"+p.Title+"」及相关选择、收藏和个人规则。"+effect,"删除",()=>
        {
            if(!C.State.Profiles.Contains(p)||active!=(p.Id==C.Active?.Id)){Notify("配置已变化，请重新确认。",true);return;}
            Run(_=>C.Delete(p.Id),"正在删除","配置已删除");
        },true);
    }

    static OpenFileDialog LocalPicker()=>new(){
        Filter="配置或节点列表|*.yaml;*.yml;*.txt;*.conf;*.json|所有文件|*.*",
        Title="导入本地配置",CheckFileExists=true,AddToRecent=false
    };
    void PickLocal()
    {
        if(AskToLeave(PickLocal))return;
        var dialog=LocalPicker();
        if(dialog.ShowDialog(this)==true)OpenLocal(dialog.FileName);
    }
    void OpenLocal(string file)=>ProfileDialog(initial:1,file:file);

    // Keep drafts in the current controls only. Explicitly clear undo histories
    // and prevent WPF's copy/cut/drag operations from populating the clipboard.
    static TextBox SecretBox(string value,bool multi=false,double height=39)
    {
        var box=EditBox(value,multi,height);
        box.IsUndoEnabled=false;box.AllowDrop=false;box.IsReadOnlyCaretVisible=true;
        SpellCheck.SetIsEnabled(box,false);
        DataObject.AddCopyingHandler(box,(_,e)=>e.CancelCommand());
        return box;
    }
    sealed class NewProfile
    {
        readonly Client client;
        internal Client.ImportTarget Target;
        internal NewProfile(Client client)
        {
            this.client=client;Target=client.NewTarget();Use=Target.DefaultUse;
        }
        internal bool First=>Target.Profile==null;
        internal bool Use;
        internal bool Explicit;
        internal UIElement? Control()
        {
            if(First)return null;
            var title=T("",14,"Ink",true);
            var detail=P("",13,"Sub");
            void Update()
            {
                title.Text=Use?"添加并切换":"仅添加";
                detail.Text=Use?(client.Connected?"切换可能短暂断开连接":""):"保留当前订阅";
                detail.Visibility=detail.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
            }
            Update();
            var toggle=Identify(Switch(Use,value=>{Target=client.NewTarget();Use=value;Explicit=true;Update();},"添加并切换"),
                "import.switch");
            Available(toggle,!client.Recovering&&!client.Connecting&&!client.Disconnecting,"连接正在变化，本次仅添加");
            if(!toggle.IsEnabled){detail.Text="连接正在变化，本次仅添加。";detail.Visibility=Visibility.Visible;}
            return Columns("* auto",VStack(title,detail.M(top:4)).M(right:12),toggle).M(top:16);
        }
    }
    void Imported(Profile value,NewProfile request)
    {
        var saved=C.State.Profiles.FirstOrDefault(p=>p.Id==value.Id);
        if(saved==null)return;
        var current=C.Active?.Id==saved.Id;
        string count=C.Counts.TryGetValue(saved.Id,out int n)&&n>0?$"{n} 个节点":
            current&&C.Catalog.Nodes.Values.Count(x=>x.Group&&!x.Hidden) is >0 and var groups?$"{groups} 个策略组":"已通过校验";
        if(!request.First||!current||C.CanStop)
        {
            Notify("已添加「"+saved.Title+"」 · "+count+(current?" · 已切换":" · 保留当前订阅"));return;
        }
        var start=BindPower(AccessView.Read(C));
        Modal("导入成功",P("「"+saved.Title+"」 · "+count,15,"Sub"),
            ()=>{Dismiss();start();},"立即连接",430,cancel:"稍后");
    }
    static void FormError(TextBlock error,Exception failure)
    {
        error.Text=Journal.Clean(Journal.Friendly(failure));
        error.Visibility=Visibility.Visible;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(error,System.Windows.Automation.AutomationLiveSetting.Assertive);
        error.BringIntoView();
    }
    async Task<string> UpdateExisting(Profile existing,CancellationToken token)
    {
        if(!C.State.Profiles.Any(p=>p.Id==existing.Id&&p.Url==existing.Url))
            throw new UserError("订阅来源已变化，请重新检查。");
        var result=await C.Refresh(existing.Id,true,token);
        return result==RefreshOutcome.Updated&&C.Connected&&C.Active?.Id==existing.Id?
            "订阅已更新，当前连接已重新载入配置":RefreshLabel(result);
    }
    internal async void WebImport(ImportLink link)
    {
        BringBack();
        for(int i=0;Covered||!_ready||_operation!=null||_dialog.Visibility==Visibility.Visible;i++)
        {
            if(_exiting)return;
            if(i>=240){Notify("订阅导入已超时，请从网页重新发起。");return;}
            await Task.Delay(250);
        }
        if(_exiting)return;
        var origin=new Uri(link.Url);
        var existing=C.State.Profiles.FirstOrDefault(x=>x.Url==link.Url);
        var request=new NewProfile(C);
        var msg=existing!=null?"相同订阅已存在。确认后刷新原订阅，保留个人规则与选择。更新使用中的订阅可能立即重载配置。":
            "仅在信任这个来源时继续。可在设置中关闭网页导入关联。";
        var error=P("",13,"Bad");error.Visibility=Visibility.Collapsed;
        var info=VStack(T("来源   "+origin.Scheme+"://"+origin.IdnHost+(origin.IsDefaultPort?"":":"+origin.Port),14,"Accent",true),
            P(msg,14,"Sub").M(top:12),existing==null?request.Control():null,error.M(top:12));
        Profile? saved=null;string updated="";
        Modal(existing!=null?"更新已有订阅":"导入订阅",info,()=>
        {
            Run(async token=>
            {
                if(existing!=null)updated=await UpdateExisting(existing,token);
                else
                {
                    saved=await SubscriptionSource.Download(new Profile{Title=link.Title,Url=link.Url},C.Prefs.UpdateViaProxy,true,token);
                    await ApplySwitch(ct=>C.Import(saved,request.Use,ct,target:request.Target,explicitChoice:request.Explicit),token);
                }
            },"正在获取并校验订阅",dismiss:true,failed:e=>FormError(error,e),completed:()=>
            {
                Go(Section.Profiles);
                if(saved!=null)Imported(saved,request);else Notify(updated);
            });
        },existing!=null?"确认更新":"确认导入",465);
    }

    internal void ProfileDialog(Profile? p=null,int initial=0,string localText="",string localTitle="",string? file=null,Func<string?>? selectFile=null)
    {
        if(AskToLeave(()=>ProfileDialog(p,initial,localText,localTitle,file,selectFile)))return;
        bool edit=p!=null;
        int type=edit?(p!.Remote?0:2):initial;
        var source=p??new Profile();
        int interval=source.UpdateMinutes;
        var request=new NewProfile(C);
        var names=new[]{EditBox(source.Title),EditBox(localTitle),EditBox(edit?source.Title:"")};
        foreach(var name in names)name.MaxLength=96;
        var link=Identify(SecretBox(""),"import.url","订阅地址");
        var linkBox=InputWithHint(link,"https://…");
        var linkContainer=new Border{Child=linkBox};
        var hidden=source.Url;
        var masked=false;var swapping=false;
        int offset=0,length=0;
        string Address()=>masked?hidden:link.Text;
        void Reveal()
        {
            if(!masked||Covered||_operation!=null)return;
            swapping=true;
            masked=false;linkContainer.Child=linkBox;
            link.Text=hidden;hidden="";link.Select(offset,length);
            swapping=false;
            link.Focus();
        }
        void Conceal()
        {
            if(masked)return;
            if(!edit&&(!Uri.TryCreate(link.Text.Trim(),UriKind.Absolute,out var parsed)||parsed.Host.Length==0)
                &&link.Text.IndexOfAny(['/', '?', '=', '#', '@'])<0)return;
            swapping=true;
            offset=link.SelectionStart;length=link.SelectionLength;
            hidden=link.Text;masked=true;
            link.Clear();
            string label=Uri.TryCreate(hidden.Trim(),UriKind.Absolute,out var uri)&&uri.Host.Length>0&&uri.Scheme is "http" or "https"
                ?uri.IdnHost:"地址已隐藏";
            linkContainer.Child=Identify(Click(Columns("* auto",T(label,14,"Ink"),T("显示并编辑",13,"Accent",true)),
                Reveal,"Well","Edge",height:39,padding:Pad(12,0)),"import.reveal","显示并编辑订阅地址 · "+label);
            swapping=false;
        }
        if(edit&&source.Remote){link.Text=source.Url;Conceal();}
        void HideAddress(object? sender,EventArgs e){if(type==0&&(link.Text.Length>0||edit))Conceal();}
        link.LostKeyboardFocus+=(_,_)=>{if(link.Text.Length>0||edit)Conceal();};
        Deactivated+=HideAddress;
        _hideAddress=()=>HideAddress(null,EventArgs.Empty);
        var ua=Identify(SecretBox(source.UserAgent),"import.ua","User-Agent（选填）");
        var paste=Identify(SecretBox(edit?source.Body:type==2?localText:"",true,150),"import.paste","粘贴配置内容");
        var local=Identify(SecretBox(type==1?localText:"",true,132),"import.file","本地文件内容");
        local.FontFamily=paste.FontFamily=Mono;
        var tabs=new Border();
        var warning=P("HTTP 链接未加密，建议使用 HTTPS。",13,"Warn").M(top:6);
        var error=P("",13,"Bad").M(top:12);error.Visibility=Visibility.Collapsed;
        var confirm=new Border();
        var title=new Border();
        var urlSection=VStack(Label("订阅地址"),linkContainer,warning).M(bottom:14);
        var times=Choice(UpdateOptions,interval,x=>interval=x,selfUpdate:true);
        var remote=Columns(".8* 14 1.2*",VStack(Label("自动更新"),times),null,
            VStack(Label("User-Agent（选填）"),InputWithHint(ua,"默认 · clash.meta"))).M(top:15);
        var pasteSection=VStack(Label("配置内容"),InputWithHint(paste,"Clash YAML、Base64 或节点分享链接，每行一个")).M(top:15);
        string fileBody=local.Text,fileName=names[1].Text;
        var baseline=(names[0].Text,names[1].Text,names[2].Text,Address(),ua.Text,paste.Text,local.Text,interval);
        bool Dirty()=>request.Explicit||baseline!=(names[0].Text,names[1].Text,names[2].Text,Address(),ua.Text,paste.Text,local.Text,interval);
        int fileGeneration=0;
        var fileSection=VStack(Columns("* auto",Label("文件内容"),Identify(Btn("选择文件",()=>LoadFile(),"folder","link",32),"import.pick")),
            InputWithHint(local,"选择 YAML 或节点列表文件")).M(top:12);
        var nameFields=names.Select((n,i)=>InputWithHint(Identify(n,"import.name."+i,"配置名称（选填）"),"留空将自动命名")).ToArray();
        void Changed()
        {
            if(swapping)return;
            error.Visibility=Visibility.Collapsed;
            confirm.Child=null;
            warning.Visibility=Address().TrimStart().StartsWith("http:",StringComparison.OrdinalIgnoreCase)?Visibility.Visible:Visibility.Collapsed;
        }
        foreach(var box in names.Append(link).Append(ua).Append(paste).Append(local))box.TextChanged+=(_,_)=>Changed();
        FrameworkElement FocusField()=>type==0?(masked?(FrameworkElement)linkContainer.Child:link):type==1?local:paste;
        void Build()
        {
            Changed();
            urlSection.Visibility=remote.Visibility=type==0?Visibility.Visible:Visibility.Collapsed;
            pasteSection.Visibility=type==2?Visibility.Visible:Visibility.Collapsed;
            fileSection.Visibility=type==1?Visibility.Visible:Visibility.Collapsed;
            title.Child=nameFields[type];
            if(edit)return;
            tabs.Child=Segment(new (string,int)[]{("订阅链接",0),("粘贴配置",2),("本地文件",1)},type,n=>
            {
                fileGeneration++;type=n;Build();
                if(n==1&&local.Text.Length==0){LoadFile();return;}
                var target=FocusField();
                Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>{if(target.IsVisible)target.Focus();});
            },40).M(bottom:16);
        }
        void LoadFile(string? path=null)
        {
            if(_operation!=null)return;
            if(path==null)
            {
                if(selectFile!=null)
                {
                    var chosen=selectFile();
                    if(chosen!=null)LoadFile(chosen);
                    return;
                }
                var picker=LocalPicker();
                if(picker.ShowDialog(this)!=true)return;
                path=picker.FileName;
            }
            var generation=++fileGeneration;
            confirm.Child=null;
            Run(async token=>
            {
                var body=await SubscriptionSource.ReadLocal(path,token);
                token.ThrowIfCancellationRequested();
                if(generation!=fileGeneration||type!=1||_exiting)return;
                var proposed=Path.GetFileNameWithoutExtension(path);
                bool changedName=names[1].Text!=fileName;
                string currentText=local.Text,currentName=names[1].Text;
                void Replace(bool rename)
                {
                    if(generation!=fileGeneration||type!=1||local.Text!=currentText||names[1].Text!=currentName)return;
                    fileGeneration++;confirm.Child=null;
                    fileBody=local.Text=body;
                    if(rename||!changedName)fileName=names[1].Text=proposed;
                    local.Focus();
                }
                bool changedBody=local.Text!=fileBody&&body!=local.Text;
                if(!changedBody&&!changedName){Replace(false);return;}
                string note=changedBody?"新文件将替换手动修改的正文。":"已修改配置名称。";
                var keep=Btn("保留原稿",()=>{confirm.Child=null;fileGeneration++;local.Focus();},style:"ghost",height:34);
                var replace=Identify(Btn(changedName?"保留名称，替换正文":"替换正文",()=>Replace(false),style:"soft",height:34),"import.replace");
                var both=changedName?Btn("同时换名称",()=>Replace(true),style:"outline",height:34).M(left:6):null;
                confirm.Child=VStack(P(note,13,"Warn"),HStack(keep.M(right:6),replace,both).M(top:6)).M(top:12);
                confirm.BringIntoView();
            },"正在读取文件",failed:e=>{if(generation==fileGeneration)FormError(error,e);});
        }
        void Check(string info,string action,Action proceed)
        {
            confirm.Child=VStack(P(info,13,"Warn"),Btn(action,proceed,style:"soft",height:36).At().M(top:6)).M(top:12);
            confirm.BringIntoView();
        }
        void Submit()
        {
            if(_operation!=null)return;
            string name=names[type].Text.Trim(),url=Address().Trim(),agent=ua.Text.Trim();
            string text=type==1?local.Text.Trim():paste.Text.Trim();
            bool byLink=type==0;
            if(!byLink&&text.Length==0)
            {FormError(error,new UserError(type==1?"请选择文件。":"请先粘贴配置。"));return;}
            if(byLink&&!edit&&C.State.Profiles.FirstOrDefault(x=>x.Remote&&x.Url==url) is {} existing)
            {
                string result="";
                Check("已有相同订阅。更新会保留选择和个人规则，使用中的配置可能立即重载。","确认更新",
                    ()=>Run(async t=>{result=await UpdateExisting(existing,t);},"正在更新订阅",dismiss:true,
                        failed:e=>FormError(error,e),completed:()=>Notify(result)));
                return;
            }
            if(edit&&byLink&&source.Url!=url)
                Check("替换来源会清除旧来源的缓存与回退副本。使用中的配置可能立即重载。","确认替换",Apply);
            else Apply();
            void Apply()
            {
                var next=source with {Title=name,UpdateMinutes=byLink?interval:0};
                if(!byLink)next=next with {Title=name.Length>0?name:"本地配置 "+DateTime.Now.ToString("MM-dd HH:mm"),Body=text,
                    Previous=source.Body==text?source.Previous:source.Body,Updated=DateTimeOffset.Now,Error=""};
                Run(async token=>
                {
                    if(byLink)
                    {
                        SubscriptionSource.CheckUrl(url);
                        if(!edit||source.Url!=url||source.UserAgent!=agent)
                            next=await SubscriptionSource.DownloadEdited(next,url,agent,C.Prefs.UpdateViaProxy,token);
                        else if(name.Length==0)next=next with {Title=new Uri(url).IdnHost};
                    }
                    Task Save(CancellationToken ct)=>C.Import(next,request.Use,ct,p,target:request.Target,explicitChoice:request.Explicit);
                    if(request.Explicit&&request.Use||edit&&C.Active?.Id==source.Id)await ApplySwitch(Save,token);
                    else await Save(token);
                },byLink?"正在获取并校验订阅":"正在校验配置",dismiss:true,failed:e=>FormError(error,e),completed:()=>
                {
                    if(!edit)Imported(next,request);
                    else Notify(C.Active?.Id==source.Id&&source.Body!=next.Body&&C.Connected?"配置已保存并重载":"更改已保存");
                });
            }
        }
        var reloadNote=edit&&C.Connected&&C.Active?.Id==source.Id
            ?P("保存后会立即重新加载当前连接。",13,"Warn").M(top:12):null;
        Build();
        var field=VStack(tabs,urlSection,Label("配置名称（选填）"),title,remote,pasteSection,fileSection,edit?null:request.Control(),reloadNote,confirm,error);
        void Clear()
        {
            fileGeneration++;_hideAddress=null;Deactivated-=HideAddress;
            swapping=true;hidden="";fileBody="";fileName="";baseline=default;confirm.Child=null;
            foreach(var box in names.Append(link).Append(ua).Append(paste).Append(local))box.Clear();
        }
        Modal(edit?"编辑配置":"添加订阅",field,Submit,edit?"保存":"导入",550,closing:Clear,focus:edit?names[type]:FocusField(),dirty:Dirty);
        if(file!=null)LoadFile(file);
    }

    internal void EditContent(Profile p,bool clone)
    {
        if(AskToLeave(()=>EditContent(p,clone)))return;
        var body=Identify(SecretBox(p.Body,true,302),"profile.body","当前配置内容");body.FontFamily=Mono;
        var initialName=clone?Limit(p.Title,82)+" · 本地副本":p.Title;
        var name=Identify(EditBox(initialName),"profile.name","配置名称");
        var error=P("",13,"Bad");error.Visibility=Visibility.Collapsed;
        var actions=new Border();var compare=new Border();
        TextBox? latest=null;
        bool Dirty()=>body.Text!=p.Body||name.Text!=initialName;
        Profile? Current()=>C.State.Profiles.FirstOrDefault(row=>row.Id==p.Id);
        void Back()
        {
            if(latest!=null)latest.Clear();
            latest=null;compare.Child=null;body.Visibility=Visibility.Visible;
            name.IsEnabled=true;body.Focus();
        }
        void ShowLatest()
        {
            if(Current() is not {} current){FormError(error,new UserError("该配置已移除，可另存本地副本。"));return;}
            body.Visibility=Visibility.Collapsed;name.IsEnabled=false;
            latest=Identify(SecretBox(current.Body,true,255),"profile.latest","当前版本，只读");
            latest.IsReadOnly=true;latest.FontFamily=Mono;
            compare.Child=VStack(Columns("* auto",T("当前版本 · 只读",13,"Sub"),Btn("返回草稿",Back,style:"link")).M(bottom:5),latest);
            latest.Focus();
        }
        void Failed(Exception ex)
        {
            FormError(error,ex);
            if(clone||Current() is {} stored&&stored.Body==p.Body&&stored.Url==p.Url&&stored.Title==p.Title&&stored.UserAgent==p.UserAgent)return;
            actions.Child=HStack(Btn("保留草稿",()=>{Back();actions.Child=null;error.Visibility=Visibility.Collapsed;},style:"link"),
                Current()!=null?Btn("查看当前版本",ShowLatest,style:"outline").M(left:5):null,
                Identify(Btn("另存本地副本",()=>Confirm(true),style:"soft"),"profile.saveCopy").M(left:7)).M(top:7);
            actions.BringIntoView();
        }
        void Confirm(bool copy)
        {
            if(latest!=null){Back();return;}
            var title=name.Text.Trim();
            if(copy&&!clone)title=Limit(title,82)+" · 本地副本";
            var next=copy?new Profile{Title=title,Body=body.Text.Trim(),UpdateMinutes=0,Overrides=p.Overrides}
                :p with {Title=title,Body=body.Text.Trim(),Previous=p.Body==body.Text.Trim()?p.Previous:p.Body,
                    ETag="",LastModified=null,Updated=DateTimeOffset.Now,Error="",ConsecutiveFailures=0,LastAttempt=null};
            Run(t=>C.Import(next,false,t,copy?null:p,editingBody:true),"正在校验配置",copy?"已保存本地副本":"配置已保存",true,failed:Failed);
        }
        var restore=Identify(Btn("恢复打开时的内容",()=>
        {
            Back();body.Text=p.Body;name.Text=initialName;actions.Child=null;error.Visibility=Visibility.Collapsed;
        },"refresh","link",34,4),"profile.restore");
        var panel=VStack(name.M(bottom:12),body,compare,error.M(top:7),actions);
        Modal(clone?"另存为本地副本":"编辑配置内容",panel,()=>Confirm(clone),"校验并保存",720,
            !clone&&p.Remote?"下次订阅更新会覆盖手动修改。":null,focus:body,dirty:Dirty,leftFooter:restore,
            closing:()=>{latest?.Clear();body.Clear();name.Clear();});
    }
    void ExportProfile(Profile p)
    {
        Ask("导出原始配置","导出文件将包含明文节点凭据。请保存在安全位置，避免分享给其他人。","选择位置",()=>
        {
            string filtered=new(p.Title.Where(c=>!System.IO.Path.GetInvalidFileNameChars().Contains(c)).ToArray());
            var save=new SaveFileDialog {Title="导出配置",FileName=filtered,Filter="YAML 配置|*.yaml|文本文件|*.txt",OverwritePrompt=true};
            if(save.ShowDialog(this)==true)Run(t=>File.WriteAllTextAsync(save.FileName,p.Body,new UTF8Encoding(false),t),"正在导出","已导出原始配置");
        });
    }
    CancellationTokenSource? _batchRefresh;
    int _batchDone,_batchTotal;
    string BatchAction=>_batchRefresh==null?"更新全部订阅":_batchRefresh.IsCancellationRequested?"正在停止":$"停止更新  {_batchDone}/{_batchTotal}";

    static string RefreshLabel(RefreshOutcome state)=>state switch
    {
        RefreshOutcome.Updated=>"订阅已更新",
        RefreshOutcome.Unchanged=>"已检查订阅，内容无变化",
        _=>"订阅已更改或移除，已跳过这次更新"
    };
    async void RefreshSingle(string id)
    {
        if(C.Refreshing(id)){Notify("这份订阅正在更新");return;}
        try
        {
            var p=C.State.Profiles.FirstOrDefault(p=>p.Id==id);
            if(p==null)return;
            var result=await UpdateExisting(p,CancellationToken.None);
            if(!_exiting)Notify(result);
        }
        catch(Exception e){if(!_exiting)Notify(Journal.Friendly(e),true);}
    }
    internal Action BindRefreshAll()
    {
        var batch=_batchRefresh;
        return ()=>
        {
            if(batch==null){RefreshAll();return;}
            if(batch!=_batchRefresh){Notify("本轮已完成");return;}
            if(!batch.IsCancellationRequested)batch.Cancel();
            RequestRedraw();
        };
    }
    async void RefreshAll()
    {
        if(_batchRefresh!=null){Notify("正在更新订阅");return;}
        var ids=C.State.Profiles.Where(p=>p.Remote).Select(p=>p.Id).ToArray();
        if(ids.Length==0){ Notify("还没有远程订阅");return; }
        using var cancel=new CancellationTokenSource();
        _batchRefresh=cancel;_batchTotal=ids.Length;_batchDone=0;RequestRedraw();
        try
        {
            var summary=await C.RefreshMany(ids,true,done=>{_batchDone=done;RequestRedraw();},cancel.Token);
            if(!_exiting)Notify(summary.Describe(),summary.Failed>0);
        }
        catch(OperationCanceledException){if(!_exiting)Notify("已停止更新，已完成的更改会保留");}
        catch(Exception e){if(!_exiting)Notify(Journal.Friendly(e),true);}
        finally{_batchRefresh=null;RequestRedraw();}
    }
}
