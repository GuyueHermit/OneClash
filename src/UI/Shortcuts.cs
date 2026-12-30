using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    Action<ShortcutKey>? _recordShortcut;
    GlobalShortcuts? _globalKeys;
    string? _shortcutWarning;

    async Task StartShortcuts()
    {
        if(_preview||DesktopStartup.Probe||_exiting)return;
        try
        {
            _globalKeys=new GlobalShortcuts(OnGlobalKey);
            var alerts=await _globalKeys.Apply(C.State.Shortcuts);
            if(alerts.Length==0)return;
            foreach(var alert in alerts)C.Log.Add("全局快捷键 "+alert,"warning");
            _shortcutWarning=alerts[0]+"，请在设置中调整快捷键。";
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            _globalKeys?.Dispose();_globalKeys=null;
            _shortcutWarning="未能启用全局快捷键，请在设置中重新保存。";
            C.Log.Add(_shortcutWarning,"warning");
        }
        Notify(_shortcutWarning,true);
    }

    string ShortcutSummary()
    {
        if(_shortcutWarning!=null)return _shortcutWarning;
        var toggle=ShortcutMap.Lookup(C.State.Shortcuts,ShortcutAction.Toggle);
        if(toggle.Key==Key.None)return "";
        return ShortcutMap.Label(toggle)+(toggle.Global?" · 全局连接或断开":" · 窗口内连接或断开");
    }
    string PageHint(ShortcutAction action)
    {
        var binding=ShortcutMap.Lookup(C.State.Shortcuts,action);
        return binding.Global||ShortcutMap.Definitions[action].OnlyIn==_current?Hint(action):"";
    }
    internal void OnGlobalKey(ShortcutAction action,ShortcutKey binding)
    {
        try { HandleGlobalKey(action,binding); }
        catch(Exception e) when(e is not OutOfMemoryException){Report(e);}
    }
    void HandleGlobalKey(ShortcutAction action,ShortcutKey binding)
    {
        if(!_ready||_exiting)return;
        if(Covered)
        {
            if(action==ShortcutAction.Toggle&&C.CanStop)ToggleConnection();
            else if(action==ShortcutAction.Cancel&&_operation!=null)_operation.Cancel();
            else BringBack();
            return;
        }
        if(_recordShortcut!=null)
        {
            if(IsActive)_recordShortcut(binding with{Global=false});
            return;
        }
        if(action==ShortcutAction.Cancel)
        {
            if(_operation!=null)_operation.Cancel();
            else if(_dialog.Visibility==Visibility.Visible)CancelDialog();
            return;
        }
        if(_operation!=null){if(action==ShortcutAction.Toggle&&C.CanStop)ToggleConnection();return;}
        if(_dialog.Visibility==Visibility.Visible)
        {
            if(action!=ShortcutAction.Toggle)
            {
                if(LeavesEditor(action))AskToLeave(()=>DispatchAction(action));
                return;
            }
            // Keep unsaved edits intact if connecting requires a setup dialog.
            if(!C.Connected&&!C.Recovering)
            {
                if(C.Active==null||C.ChangingTestPath||C.Prefs.Transport==Transport.Tun&&C.NeedsTunnelSetup||
                    C.Prefs.Transport==Transport.SystemProxy&&C.Proxy.HasExternalProxy)
                {
                    BringBack();Notify("请先完成当前操作，再确认连接。");return;
                }
            }
        }
        if(action is ShortcutAction.Palette or ShortcutAction.Add or ShortcutAction.Import or ShortcutAction.EditKeys
            or (>=ShortcutAction.Home and <=ShortcutAction.AlternateSettings))BringBack();
        DispatchAction(action);
    }
    async Task SaveShortcuts(Dictionary<string,ShortcutKey> draft,CancellationToken ct)
    {
        Task Save()=>C.SetShortcuts(draft,ct);
        if(_preview||DesktopStartup.Probe)await Save();
        else
        {
            _globalKeys??=new GlobalShortcuts(OnGlobalKey);
            await _globalKeys.Apply(draft,Save);
        }
        _shortcutWarning=null;
        Header();Sidebar();
        if(_current==Section.Settings)Page(false);
    }
    string Hint(ShortcutAction action)=>ShortcutMap.Label(ShortcutMap.Lookup(C.State.Shortcuts,action));
    string WithHint(string title,ShortcutAction action)=>Hint(action) is {Length:>0} chord?title+"   "+chord:title;
    string NavigationHint(Section page)
    {
        var value=Hint(ShortcutMap.ForPage(page));
        return page==Section.Settings&&value.Length==0?Hint(ShortcutAction.AlternateSettings):value;
    }
    bool CancelKey(ShortcutKey input)=>input==new ShortcutKey(Key.Escape)||
        input.Key!=Key.None&&ShortcutMap.SameChord(input,ShortcutMap.Lookup(C.State.Shortcuts,ShortcutAction.Cancel));
    internal bool HandleKey(ShortcutKey input,bool repeat=false,bool editing=false)
    {
        if(Covered)
        {
            if(!repeat&&C.CanStop&&_globalKeys?.IdOf(input)==null&&
                ShortcutMap.Resolve(C.State.Shortcuts,input,_current)==ShortcutAction.Toggle){ToggleConnection();return true;}
            return false;
        }
        if(_recordShortcut!=null)
        {
            if(!repeat&&!ShortcutMap.IsModifier(input.Key))_recordShortcut(input);
            return true;
        }
        if(_globalKeys?.IdOf(input)!=null)return true; // WM_HOTKEY owns this chord.
        if(_operation!=null)
        {
            if(C.CanStop&&ShortcutMap.Resolve(C.State.Shortcuts,input,_current)==ShortcutAction.Toggle)
            {
                if(!repeat)ToggleConnection();
                return true;
            }
            if(!CancelKey(input))return false;
            _operation.Cancel();return true;
        }
        if(_dialog.Visibility==Visibility.Visible)
        {
            if(CancelKey(input))
            {
                if(!repeat){
                    if(_resumeEditor==null&&_collapseRuleTarget is {} collapse)collapse();
                    else CancelDialog();
                }
                return true;
            }
            if(!repeat&&(!editing||!ShortcutMap.EditingKey(input))&&ShortcutMap.Resolve(C.State.Shortcuts,input,_current) is {} key)
            {
                if(key==ShortcutAction.Toggle&&C.CanStop){ToggleConnection();return true;}
                if(LeavesEditor(key)&&AskToLeave(()=>DispatchAction(key)))return true;
            }
            if(input==new ShortcutKey(Key.Enter)&&Keyboard.FocusedElement is TextBox box&&
                System.Windows.Automation.AutomationProperties.GetAutomationId(box)=="rule.find")return false;
            if(input==new ShortcutKey(Key.Enter)&&_dialogDefault!=null&&
                Keyboard.FocusedElement is not TextBox{AcceptsReturn:true} and not ButtonBase)
            {
                if(!repeat)_dialogDefault();return true;
            }
            return false;
        }
        if(!_ready||_exiting)return false;
        if(CancelKey(input)&&(repeat||BackInNodes(editing)))return true;
        if(editing&&ShortcutMap.EditingKey(input))return false;
        var command=ShortcutMap.Resolve(C.State.Shortcuts,input,_current);
        if(command==null||command==ShortcutAction.Cancel)return false;
        return repeat||DispatchAction(command.Value);
    }
    static bool LeavesEditor(ShortcutAction action)=>action is ShortcutAction.Palette or ShortcutAction.Add or
        ShortcutAction.Import or ShortcutAction.EditKeys or (>=ShortcutAction.Home and <=ShortcutAction.AlternateSettings);
    bool DispatchAction(ShortcutAction command)
    {
        switch(command)
        {
            case ShortcutAction.Palette:CommandPalette();break;
            case ShortcutAction.Toggle:ToggleConnection();break;
            case ShortcutAction.Add:ProfileDialog();break;
            case ShortcutAction.Import:PickLocal();break;
            case ShortcutAction.Refresh:RefreshAll();break;
            case ShortcutAction.Test:if(_current!=Section.Nodes)Go(Section.Nodes);TestGroup();break;
            case ShortcutAction.Quit:Quit();break;
            case >=ShortcutAction.Home and <=ShortcutAction.Settings:
                Go((Section)((int)command-(int)ShortcutAction.Home));break;
            case ShortcutAction.AlternateSettings:Go(Section.Settings);break;
            case ShortcutAction.Rule:SelectMode(Routing.Rule);break;
            case ShortcutAction.Global:SelectMode(Routing.Global);break;
            case ShortcutAction.Direct:SelectMode(Routing.Direct);break;
            case ShortcutAction.SystemProxy:SelectTransport(Transport.SystemProxy);break;
            case ShortcutAction.Tun:SelectTransport(Transport.Tun);break;
            case ShortcutAction.Local:SelectTransport(Transport.Local);break;
            case ShortcutAction.CopyAddress:CopyAddress();break;
            case ShortcutAction.Theme:ChangeTheme(Dark?Appearance.Light:Appearance.Dark);break;
            case ShortcutAction.EditKeys:Shortcuts();break;
            default:return false;
        }
        return true;
    }

    internal void Shortcuts()
    {
        var draft=new Dictionary<string,ShortcutKey>(C.State.Shortcuts);
        string group=ShortcutMap.Specs[0].Area;
        var labels=ShortcutMap.Specs.Select(x=>x.Area).Distinct().Select(x=>(x,x)).ToArray();
        var header=new Border();
        var rows=VStack();
        var area=Scroll(rows);
        var feedback=P("",12.5,"Muted");
        var scopes=new Dictionary<ShortcutAction,bool>();
        bool IsGlobal(ShortcutSpec spec)
        {
            var key=ShortcutMap.Lookup(draft,spec.Action);
            return key.Key==Key.None?scopes.GetValueOrDefault(spec.Action,true):key.Global;
        }
        ShortcutSpec? pending=null;
        var controls=new Dictionary<ShortcutAction,(Button Edit,TextBlock Label,Button Clear,Button Reset,Button Scope,TextBlock Range,TextBlock Name)>();
        void State(string message="",bool warning=false)
        {
            feedback.Visibility=message.Length==0?Visibility.Collapsed:Visibility.Visible;
            feedback.Text=message;feedback.Foreground=B(warning?"Bad":"Muted");
            foreach(var (command,items) in controls)
            {
                bool active=pending?.Action==command;
                var binding=ShortcutMap.Lookup(draft,command);
                var label=ShortcutMap.Label(binding);
                var spec=ShortcutMap.Definitions[command];
                bool global=IsGlobal(spec);
                items.Name.Text=spec.Label+(!global&&spec.OnlyIn is {} page?" · "+Areas[(int)page].Label+"页":"");
                items.Scope.Visibility=active||label.Length>0?Visibility.Visible:Visibility.Hidden;
                items.Range.Text=global?"全局":"应用内";
                items.Range.Foreground=B(global&&label.Length>0?"Accent":"Sub");
                items.Scope.Background=B(global&&label.Length>0?"Selected":"Clear");
                items.Scope.ToolTip=global?"切换到应用内，仅在 OneClash 窗口中生效":"切换到全局，在其他应用中也生效";
                items.Label.Text=active?"请按下组合键":label.Length==0?"未设置":label;
                items.Label.Foreground=B(active?"Accent":label.Length==0?"Muted":"Ink");
                items.Edit.Background=B(active?"Selected":"Well");
                items.Edit.BorderBrush=B(active?"Accent":"Clear");
                items.Edit.ToolTip=active?"按 Esc 取消录入":label.Length==0?"点击录入":label;
                Available(items.Clear,!active&&label.Length>0,active?"正在录入组合键":"没有可清除的快捷键");
                items.Clear.Visibility=items.Clear.IsEnabled?Visibility.Visible:Visibility.Hidden;
                items.Reset.Visibility=binding!=spec.Default?Visibility.Visible:Visibility.Hidden;
            }
        }
        void StopRecording(){pending=null;_recordShortcut=null;scopes.Clear();}
        void Set(ShortcutSpec spec,ShortcutKey key)
        {
            if(ShortcutMap.Conflict(draft,spec.Action,key) is {} existing)
            {
                State("已用于「"+existing.Label+"」，请换一组按键，或先清除原绑定。",true);
                return;
            }
            if(key==spec.Default)draft.Remove(spec.Action.ToString());
            else draft[spec.Action.ToString()]=key;
            StopRecording();State();
        }
        void SwapScope(ShortcutSpec spec)
        {
            bool global=!IsGlobal(spec);
            var binding=ShortcutMap.Lookup(draft,spec.Action);
            if(binding.Key==Key.None)
            {
                scopes[spec.Action]=global;
                State("按 Esc 取消录入");
            }
            else if(!ShortcutMap.Valid(binding with{Global=global},spec.Action))State("这组按键只能用于应用内。",true);
            else Set(spec,binding with{Global=global});
        }
        void Begin(ShortcutSpec spec)
        {
            if(pending==spec){StopRecording();State();return;}
            StopRecording();pending=spec;
            _recordShortcut=key=>
            {
                if(key==new ShortcutKey(Key.Escape)){StopRecording();State();return;}
                key=key with{Global=IsGlobal(spec)};
                if(!ShortcutMap.Valid(key,spec.Action))
                {State("请用 Ctrl 或 Alt 搭配其他键，也可单独使用 F1–F24。系统保留键不可用。",true);return;}
                Set(spec,key);
            };
            State("按 Esc 取消录入");
        }
        void Draw()
        {
            StopRecording();rows.Children.Clear();controls.Clear();
            header.Child=Segment(labels,group,x=>{group=x;Draw();area.ScrollToTop();},39);
            foreach(var spec in ShortcutMap.Specs.Where(s=>s.Area==group))
            {
                var label=T("",12.7,"Ink",true).At(Horizontal.Center);
                var edit=Click(label,()=>Begin(spec),"Well","Clear",8,height:33,tip:"录入 · "+spec.Label);
                edit.Width=178;
                var clear=IBtn("close","清除 · "+spec.Label,()=>{StopRecording();Set(spec,default);},"Muted",28,15);
                var reset=IBtn("refresh","还原 · "+spec.Label,()=>{StopRecording();Set(spec,spec.Default);},"Muted",28,14);
                var name=T(spec.Label,13.5,"Ink");
                var range=T("",12.5,"Sub",true).At(Horizontal.Center);
                var scope=Click(range,()=>SwapScope(spec),"Clear","Clear",8,height:31,tip:"作用范围 · "+spec.Label);
                scope.Width=67;
                controls.Add(spec.Action,(edit,label,clear,reset,scope,range,name));
                if(rows.Children.Count>0)rows.Children.Add(Line());
                rows.Children.Add(Columns("* auto auto auto auto",name,scope.M(right:9),edit,clear.M(left:7),reset.M(left:2)).M(2,6,1,6));
            }
            State();
        }
        void Reset()
        {
            StopRecording();draft.Clear();scopes.Clear();State("保存后只保留全局 Alt + V");
        }
        void SaveKeys()
        {
            if(pending!=null){State("请先录入按键，或按 Esc 取消录入。",true);return;}
            foreach(var item in ShortcutMap.Specs)
            {
                var key=ShortcutMap.Lookup(draft,item.Action);
                if(key.Key==Key.None)continue;
                if(!ShortcutMap.Valid(key,item.Action)||ShortcutMap.Conflict(draft,item.Action,key)!=null)
                {State("请检查「"+item.Label+"」的快捷键。",true);return;}
            }
            Run(ct=>SaveShortcuts(draft,ct),"正在保存快捷键","快捷键已更新",true);
        }
        Draw();
        if(_shortcutWarning!=null)State(_shortcutWarning,true);
        area.MaxHeight=416;
        var content=Rows("auto auto *",header.M(bottom:10),feedback.M(2,0,2,8),area);
        Modal("键盘快捷键",content,SaveKeys,"保存",632,closing:StopRecording,
            leftFooter:Btn("全部恢复默认",Reset,"refresh","ghost",36,7).At());
    }
}
