using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    Action<ShortcutKey>? _recordShortcut;
    string Hint(ShortcutAction action)=>ShortcutMap.Label(ShortcutMap.Lookup(C.State.Shortcuts,action));
    string WithHint(string title,ShortcutAction action)=>Hint(action) is {Length:>0} chord?title+"   "+chord:title;
    string NavigationHint(Section page)
    {
        var value=Hint(ShortcutMap.ForPage(page));
        return page==Section.Settings&&value.Length==0?Hint(ShortcutAction.AlternateSettings):value;
    }
    bool CancelKey(ShortcutKey input)=>input.Key!=Key.None&&input==ShortcutMap.Lookup(C.State.Shortcuts,ShortcutAction.Cancel);
    internal bool HandleKey(ShortcutKey input,bool repeat=false,bool editing=false)
    {
        if(_recordShortcut!=null)
        {
            if(!repeat&&!ShortcutMap.IsModifier(input.Key))_recordShortcut(input);
            return true;
        }
        if(_operation!=null)
        {
            if(!CancelKey(input))return false;
            _operation.Cancel();return true;
        }
        if(_dialog.Visibility==Visibility.Visible)
        {
            if(CancelKey(input)){Dismiss();return true;}
            if(input==new ShortcutKey(Key.Enter)&&_dialogDefault!=null&&
                Keyboard.FocusedElement is not TextBox{AcceptsReturn:true} and not Button)
            {
                if(!repeat)_dialogDefault();return true;
            }
            return false;
        }
        if(!_ready||_exiting||(editing&&ShortcutMap.EditingKey(input)))return false;
        var command=ShortcutMap.Resolve(C.State.Shortcuts,input,_current);
        if(command==null||command==ShortcutAction.Cancel)return false;
        if(repeat)return true;
        switch(command.Value)
        {
            case ShortcutAction.Palette:CommandPalette();break;
            case ShortcutAction.Toggle:ToggleConnection();break;
            case ShortcutAction.Add:ProfileDialog();break;
            case ShortcutAction.Import:PickLocal();break;
            case ShortcutAction.Refresh:RefreshAll();break;
            case ShortcutAction.Test:TestGroup();break;
            case ShortcutAction.Quit:Quit();break;
            case >=ShortcutAction.Home and <=ShortcutAction.Settings:
                Go((Section)((int)command.Value-(int)ShortcutAction.Home));break;
            case ShortcutAction.AlternateSettings:Go(Section.Settings);break;
            case ShortcutAction.Rule:SelectMode(Routing.Rule);break;
            case ShortcutAction.Global:SelectMode(Routing.Global);break;
            case ShortcutAction.Direct:SelectMode(Routing.Direct);break;
            case ShortcutAction.SystemProxy:SelectTransport(Transport.SystemProxy);break;
            case ShortcutAction.Tun:SelectTransport(Transport.Tun);break;
            case ShortcutAction.Local:SelectTransport(Transport.Local);break;
            case ShortcutAction.CopyAddress:Copy("http://127.0.0.1:"+C.Prefs.Port);break;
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
        const string tips="点击右侧按键录入，按 Esc 取消录入。快捷键只在 OneClash 窗口内生效。";
        ShortcutSpec? pending=null;
        var controls=new Dictionary<ShortcutAction,(Button Edit,TextBlock Label,Button Clear,Button Reset)>();
        void State(string message=tips,bool warning=false)
        {
            feedback.Text=message;feedback.Foreground=B(warning?"Bad":"Muted");
            foreach(var (command,items) in controls)
            {
                bool active=pending?.Action==command;
                var binding=ShortcutMap.Lookup(draft,command);
                var label=ShortcutMap.Label(binding);
                items.Label.Text=active?"请按下组合键":label.Length==0?"未设置":label;
                items.Label.Foreground=B(active?"Accent":label.Length==0?"Muted":"Ink");
                items.Edit.Background=B(active?"Selected":"Well");
                items.Edit.BorderBrush=B(active?"Accent":"Clear");
                items.Edit.ToolTip=active?"按 Esc 取消录入":label.Length==0?"点击录入":label;
                items.Clear.IsEnabled=!active&&label.Length>0;
                items.Reset.IsEnabled=binding!=ShortcutMap.Definitions[command].Default;
            }
        }
        void StopRecording(){pending=null;_recordShortcut=null;}
        void Set(ShortcutSpec spec,ShortcutKey key)
        {
            if(ShortcutMap.Conflict(draft,spec.Action,key) is {} existing)
            {
                State("已用于「"+existing.Label+"」，请换一组按键，或先清除原绑定。",true);
                return;
            }
            if(key==spec.Default)draft.Remove(spec.Action.ToString());
            else draft[spec.Action.ToString()]=key;
            StopRecording();State("点「保存」后生效。取消会放弃本次修改。");
        }
        void Begin(ShortcutSpec spec)
        {
            if(pending==spec){StopRecording();State();return;}
            pending=spec;
            _recordShortcut=key=>
            {
                if(key==new ShortcutKey(Key.Escape)){StopRecording();State();return;}
                if(!ShortcutMap.Valid(key,spec.Action))
                {State("请用 Ctrl 或 Alt 搭配其他键，也可单独使用 F1–F24。系统保留键不可用。",true);return;}
                Set(spec,key);
            };
            State("正在设置「"+spec.Label+"」。可用 Ctrl、Alt、Shift 组合，按 Esc 取消录入。");
        }
        void Draw()
        {
            StopRecording();rows.Children.Clear();controls.Clear();
            header.Child=Segment(labels,group,x=>{group=x;Draw();area.ScrollToTop();},39);
            foreach(var spec in ShortcutMap.Specs.Where(s=>s.Area==group))
            {
                var label=T("",12.7,"Ink",true).At(Horizontal.Center);
                var edit=Click(label,()=>Begin(spec),"Well","Clear",8,height:33,tip:"录入 · "+spec.Label);
                edit.Width=183;
                var clear=IBtn("close","清除 · "+spec.Label,()=>{StopRecording();Set(spec,default);},"Muted",28,15);
                var reset=IBtn("refresh","还原 · "+spec.Label,()=>{StopRecording();Set(spec,spec.Default);},"Muted",28,14);
                controls.Add(spec.Action,(edit,label,clear,reset));
                var name=HStack(T(spec.Label,13.7,"Ink"),
                    spec.OnlyIn is {} page?Badge(Areas[(int)page].Label+"页","Sub","Well").M(left:9):null);
                if(rows.Children.Count>0)rows.Children.Add(Line());
                rows.Children.Add(Columns("* auto auto auto",name,edit,clear.M(left:7),reset.M(left:2)).M(2,6,1,6));
            }
            State();
        }
        void Reset()
        {
            StopRecording();draft.Clear();State("三组按键已恢复默认，点「保存」后生效。");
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
            Run(async ct=>{await C.SetShortcuts(draft,ct);Header();Sidebar();},"正在保存快捷键","快捷键已更新",true);
        }
        Draw();
        area.MaxHeight=416;
        var content=Rows("auto auto *",header,feedback.M(2,11,2,9),area);
        Modal("键盘快捷键",content,SaveKeys,"保存",600,closing:StopRecording,
            leftFooter:Btn("全部恢复默认",Reset,"refresh","ghost",36,7).At());
    }
}
