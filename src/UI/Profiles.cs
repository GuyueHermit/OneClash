using Microsoft.Win32;
using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    static readonly (string Label,int Key)[] UpdateOptions=[
        ("仅手动",0),("每 15 分钟",15),("每 30 分钟",30),("每小时",60),("每 3 小时",180),("每 6 小时",360),
        ("每 12 小时",720),("每天",1440),("每 3 天",4320),("每周",10080)
    ];
    FrameworkElement ProfilesView()
    {
        int count=C.State.Profiles.Count;
        var title=T($"共 {count} 份配置",14,"Sub",true);
        var actions=HStack(C.State.Profiles.Any(p=>p.Remote)?Btn(BatchAction,RefreshAll,_batchRefresh==null?"refresh":"close").M(right:10):null,
            Btn("导入文件",PickLocal,"folder").M(right:10),Btn("添加订阅",()=>ProfileDialog(),"add","primary"));
        var top=Columns("* auto",title,actions).M(bottom:17);
        if(count==0)
        {
            var banner=new Grid{Height=210};
            banner.Children.Add(new Breeze{Mini=true});
            var greeting=VStack(T("添加第一份配置",24,"Ink",true),
                P("导入订阅后，就可以查看节点、\n测试延迟和管理分流规则。",14,"HeroSub").M(top:10),
                Btn("添加订阅",()=>ProfileDialog(),"link","primary",41,19).At().M(top:19));
            banner.Children.Add(greeting.At().M(left:29));
            UIElement Option(string icon,string label,string detail,Action act)
            {
                var row=Columns("auto * auto",Tile(icon,"Accent","Selected",40,21).M(right:14),
                    VStack(T(label,15,"Ink",true),P(detail,12.8,"Sub").M(top:4)).At(Horizontal.Stretch).M(right:10),
                    Icon("chevron",16,"Muted"));
                return Click(row,act,"Card","Edge",15,padding:Pad(19,18),tip:label);
            }
            var choices=Columns("* 14 *",Option("folder","导入文件","选择或拖入 YAML 配置文件",PickLocal),null,
                Option("clipboard","粘贴配置","支持 YAML、Base64 和分享链接",()=>ProfileDialog(initial:2)));
            return Scroll(VStack(banner,choices.M(top:15),
                HStack(Icon("lock",15,"Muted").M(right:7),T("请妥善保管订阅地址和节点凭据",12.8,"Muted")).At(Horizontal.Center).M(top:20)));
        }
        var list=VStack();
        foreach(var p in C.State.Profiles.OrderByDescending(p=>p.Id==C.Active?.Id))
            list.Children.Add(ProfileCard(p).M(bottom:13));
        list.Children.Add(Columns("auto *",Icon("lock",15,"Muted").M(2,0,7),P("订阅与本地配置使用当前 Windows 账户加密保存。",12.5,"Muted")));
        return Rows("auto *",top,Scroll(list));
    }

    Border ProfileCard(Profile p)
    {
        bool active=C.Active?.Id==p.Id;
        var mark=Tile(p.Remote?"link":"logs",active?"Accent":"Sub",active?"Selected":"Well",42,20).M(right:14);
        var label=T(p.Title,16,"Ink",true).Tip(p.Title);
        label.HorizontalAlignment=Horizontal.Left;
        var line=Columns("auto *",active?Badge("使用中","Good","Mint").M(right:8):null,label);
        string kind=p.Remote?new Uri(p.Url).IdnHost:"本地配置";
        string proxyText=C.Counts.TryGetValue(p.Id,out int n)&&n>0?$"  ·  {n} 个节点":"";
        var subtitle=T(kind+proxyText+"  ·  "+TimeAgo(p.Updated)+(p.Remote?"更新":"保存"),12.6,"Muted").M(top:5);
        var mini=VStack(line,subtitle);
        var actions=HStack(active?null:Btn("使用",()=>Run(t=>C.Use(p.Id,t),"正在校验并切换配置","已切换配置"),style:"soft",height:33,inset:14).M(right:7),
            IBtn("rules","管理规则 · "+p.Title,()=>OpenRules(p.Id)),
            p.Remote?IBtn("refresh",C.Refreshing(p.Id)?"正在更新":"更新订阅",()=>RefreshSingle(p.Id)):null,
            IBtn("edit","编辑配置",()=>ProfileDialog(p)));
        Button more=null!;
        more=IBtn("more","更多操作",()=>
        {
            var options=new List<(string,bool,Action)>{
                ("管理此配置的规则",false,()=>OpenRules(p.Id)),
                ("编辑配置内容",false,()=>EditContent(p,false)),
                ("另存为本地副本",false,()=>EditContent(p,true)),
                ("导出原始配置…",false,()=>ExportProfile(p))
            };
            if(p.Remote)options.Add(("复制订阅链接",false,()=>Copy(p.Url,"订阅链接已复制，请妥善保管")));
            if(p.Previous.Length>0)options.Add(("恢复上一版",false,()=>Ask("恢复上一次的配置","将重新校验上一版内容。远程订阅下次更新时仍会同步服务器内容。","恢复",
                ()=>Run(t=>C.Edit(p.Id,old=>old with {Body=old.Previous,Previous=old.Body,Error="",ConsecutiveFailures=0,LastAttempt=null,Updated=DateTimeOffset.Now,ETag="",LastModified=null},t),"正在恢复配置","已恢复上一版"))));
            options.Add(("删除配置",false,()=>Ask("删除配置？","将从本机删除「"+p.Title+"」及相关选择、收藏和自定义规则。","删除",()=>Run(_=>C.Delete(p.Id),"正在删除","配置已删除"),true)));
            Popup(more,options);
        });
        actions.Children.Add(more);
        var block=VStack(Columns("auto * auto",mark,mini,actions.M(left:8)));
        if(p.Remote)
        {
            var q=p.Quota;
            string when=C.Refreshing(p.Id)?"正在更新…":p.NextUpdate==null?"手动更新":(p.Error.Length>0?"下次重试  ":"下次更新  ")+p.NextUpdate.Value.ToLocalTime().ToString("MM-dd HH:mm");
            var dates=HStack(Icon("timer",14,"Muted").M(right:6),T(when,12.3,"Muted"));
            var quota=q.Total>0?T($"已用 {Size(q.Used)} / {Size(q.Total)}",12.5,q.Used>=q.Total?"Bad":"Sub"):null;
            string expiry=q.Expires>0?DateTimeOffset.FromUnixTimeSeconds(q.Expires).ToLocalTime().ToString("yyyy-MM-dd")+" 到期":"";
            var expire=expiry.Length==0?null:T(expiry,12.4,q.Expired?"Bad":"Muted").M(left:16);
            block.Children.Add(Columns("* auto",HStack(quota,expire),dates).M(top:17));
            if(q.Total>0)
            {
                var track=new Grid{Height=5};
                double fraction=Math.Clamp((double)q.Used/q.Total,0,1);
                var bar=Box(new Grid(),fraction>.93?"Warn":"Accent",3).At(Horizontal.Left,Vertical.Stretch);
                track.Children.Add(Box(new Grid(),"Well",3));track.Children.Add(bar);
                track.SizeChanged+=(_,_)=>bar.Width=fraction*track.ActualWidth;
                block.Children.Add(track.M(top:9));
            }
        }
        if(p.Error.Length>0)block.Children.Add(P("上次更新失败 · "+p.Error,12.5,"Bad").M(top:12));
        var card=Card(block,new Thickness(21,19,18,19));
        if(active)card.BorderBrush=Tint("Accent",.49);
        return card;
    }

    void PickLocal()
    {
        var dlg=new OpenFileDialog{Filter="配置或节点列表|*.yaml;*.yml;*.txt;*.conf;*.json|所有文件|*.*",Title="导入本地配置",CheckFileExists=true};
        if(dlg.ShowDialog(this)==true)OpenLocal(dlg.FileName);
    }
    internal async void WebImport(ImportLink link)
    {
        BringBack();
        for(int i=0;!_ready||_operation!=null||_dialog.Visibility==Visibility.Visible;i++)
        {
            if(_exiting)return;
            if(i>=240){Notify("订阅导入已超时，请从网页重新发起。");return;}
            await Task.Delay(250);
        }
        if(_exiting)return;
        var origin=new Uri(link.Url);
        var existing=C.State.Profiles.FirstOrDefault(x=>x.Url==link.Url);
        var msg=existing!=null?"相同订阅已存在。确认后将刷新这份订阅，保留自定义规则和节点选择。":
            C.Connected?"仅在信任这个来源时继续。将添加订阅并保留当前连接。":"仅在信任这个来源时继续。订阅校验通过后将成为当前配置。";
        var info=VStack(T("来源   "+origin.Scheme+"://"+origin.IdnHost+(origin.IsDefaultPort?"":":"+origin.Port),14,"Accent",true),
            P(msg,14,"Sub").M(top:12));
        Modal(existing!=null?"更新已有订阅":"导入订阅",info,()=>
        {
            Dismiss();
            Run(async token=>
            {
                if(existing!=null)Notify(RefreshLabel(await C.Refresh(existing.Id,true,token)));
                else
                {
                    var profile=await SubscriptionSource.Download(new Profile{Title=link.Title,Url=link.Url},C.Prefs.UpdateViaProxy,true,token);
                    await C.Import(profile,!C.Connected,token);
                }
                Go(Section.Profiles);
            },"正在获取并校验订阅",existing==null?"订阅已导入":null);
        },existing!=null?"确认更新":"确认导入",465);
    }
    async void OpenLocal(string file)
    {
        try
        {
            var body=await SubscriptionSource.ReadLocal(file);
            ProfileDialog(initial:1,localText:body,localTitle:Path.GetFileNameWithoutExtension(file));
        }
        catch(Exception e){Report(e);}
    }

    internal void ProfileDialog(Profile? p=null,int initial=0,string localText="",string localTitle="")
    {
        bool edit=p!=null;
        int type=edit?(p!.Remote?0:2):initial;
        var source=p??new Profile();
        int interval=source.UpdateMinutes;
        bool activate=C.Active==null||C.Active.Id==source.Id;
        if(!edit)activate=true;
        var title=EditBox(edit?source.Title:localTitle);
        title.MaxLength=96;
        var link=EditBox(source.Url);
        var ua=EditBox(source.UserAgent);
        var body=EditBox(edit?source.Body:localText,true,165);
        body.FontFamily=Mono;
        var tabs=new Border();
        var warning=P("HTTP 链接未加密，建议使用 HTTPS。",12,"Warn").M(top:6);
        void Warning()=>warning.Visibility=link.Text.TrimStart().StartsWith("http:",StringComparison.OrdinalIgnoreCase)?Visibility.Visible:Visibility.Collapsed;
        link.TextChanged+=(_,_)=>Warning();Warning();
        var urlSection=VStack(Label("订阅地址"),InputWithHint(link,"https://…"),warning).M(bottom:14);
        var nameLabel=Label("配置名称");
        var placeholder=InputWithHint(title,"留空将自动命名");
        var times=Choice(UpdateOptions,interval,x=>interval=x,selfUpdate:true);
        var remoteSection=Columns(".8* 14 1.2*",VStack(Label("自动更新"),times),null,
            VStack(Label("User-Agent（选填）"),InputWithHint(ua,"默认 · clash.meta"))).M(top:15);
        var localSection=VStack(Label("配置内容"),
            InputWithHint(body,"Clash YAML、Base64 或节点分享链接，每行一个")).M(top:15);
        var activateCheck=(!edit&&C.Active!=null)?Columns("* auto",T("导入后切换到此配置",13.5,"Sub"),
            Switch(activate,value=>activate=value,"切换到此配置")).M(top:18):null;
        var field=VStack(urlSection,nameLabel,placeholder,remoteSection,localSection,activateCheck,
            P("请只导入可信来源的配置。导入后会先由 Mihomo 进行校验。",12.3,"Muted").M(top:15));
        void Build()
        {
            bool isUrl=type==0;
            urlSection.Visibility=remoteSection.Visibility=isUrl?Visibility.Visible:Visibility.Collapsed;
            localSection.Visibility=isUrl?Visibility.Collapsed:Visibility.Visible;
            nameLabel.Text="配置名称（选填）";
            if(!edit)
                tabs.Child=Segment(new (string,int)[]{("订阅链接",0),("本地文件",1),("粘贴配置",2)},type,n=>
                {
                    if(n==1){PickLocal();return;}
                    type=n;Build();
                    Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>{if(type==0)link.Focus();else body.Focus();});
                },37).M(bottom:17);
        }
        Build();
        void Submit()
        {
            var name=title.Text.Trim();
            var text=body.Text.Trim();
            string url=link.Text.Trim();
            bool remote=type==0;
            var next=source with { Title=name,Url=remote?url:"",UserAgent=ua.Text.Trim(),UpdateMinutes=remote?interval:0 };
            if(!remote)
                next=next with {Title=name.Length>0?name:"本地配置 "+DateTime.Now.ToString("MM-dd HH:mm"),Body=text,
                    Previous=source.Body==text?source.Previous:source.Body,Updated=DateTimeOffset.Now,Error=""};
            Run(async token=>
            {
                if(remote)
                {
                    SubscriptionSource.CheckUrl(url);
                    if(!edit || source.Url!=url || source.UserAgent!=next.UserAgent)
                    {
                        next=await SubscriptionSource.Download(next with {Quota=new(),ETag="",LastModified=null},C.Prefs.UpdateViaProxy,true,token);
                    }
                    else if(name.Length==0)next=next with {Title=new Uri(url).IdnHost};
                }
                await C.Import(next,activate,token,p);
            },remote?"正在获取并校验订阅":"正在校验配置",edit?"更改已保存":"配置已导入",true);
        }
        Modal(edit?"编辑配置":type==1?"导入本地配置":"添加订阅",VStack(tabs,field),Submit,edit?"保存":"导入",550,
            focus:type==0?link:body);
    }

    void EditContent(Profile p,bool clone)
    {
        var body=EditBox(p.Body,true,335);body.FontFamily=Mono;body.MaxLength=SubscriptionSource.Limit;
        var name=EditBox(clone?Limit(p.Title,82)+" · 本地副本":p.Title);
        var panel=VStack(name.M(bottom:12),body);
        void Confirm()
        {
            var next=clone? new Profile{Title=name.Text.Trim(),Body=body.Text.Trim(),UpdateMinutes=0,Overrides=p.Overrides}
                :p with {Title=name.Text.Trim(),Body=body.Text.Trim(),Previous=p.Body==body.Text.Trim()?p.Previous:p.Body,
                    ETag="",LastModified=null,Updated=DateTimeOffset.Now,Error="",ConsecutiveFailures=0,LastAttempt=null};
            Run(t=>C.Import(next,false,t,clone ? null : p,editingBody:true),"正在校验配置","配置已保存",true);
        }
        Modal(clone?"另存为本地副本":"编辑配置内容",panel,Confirm,"校验并保存",720,
            !clone&&p.Remote?"下次更新会覆盖手动编辑的内容。要长期保留修改，可另存为本地副本。":"编辑原始配置，应用接入设置将在运行时覆盖。",focus:body);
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
    string BatchAction=>_batchRefresh==null?"全部更新":_batchRefresh.IsCancellationRequested?"正在停止":$"停止更新  {_batchDone}/{_batchTotal}";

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
            var result=await C.Refresh(id,true);
            if(!_exiting)Notify(RefreshLabel(result));
        }
        catch(Exception e){if(!_exiting)Notify(Journal.Friendly(e),true);}
    }
    async void RefreshAll()
    {
        if(_batchRefresh!=null){_batchRefresh.Cancel();RequestRedraw();return;}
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
