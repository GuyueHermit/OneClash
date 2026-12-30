using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    Func<bool>? _dirtyEditor;
    Action? _resumeEditor;
    UIElement? _editorFocus;
    // The original controls stay in memory while the owner chooses. In particular
    // a tray window or a global shortcut must not clear a sensitive editor.
    bool AskToLeave(Action? proceed=null)
    {
        if(_resumeEditor!=null)return true;
        if(_dirtyEditor?.Invoke()!=true||_dialog.Visibility!=Visibility.Visible)return false;
        if(Covered||_operation!=null||_exiting)return true;
        BringBack();
        var original=(FrameworkElement)_dialog.Children[0];
        var focus=_editorFocus;
        var submit=_dialogDefault;
        original.Visibility=Visibility.Collapsed;
        var id=_dialogNumber;
        void Return()
        {
            if(_dialogNumber!=id||_resumeEditor==null)return;
            _resumeEditor=null;_dialogDefault=submit;
            _dialog.Children.RemoveAt(1);
            original.Visibility=Visibility.Visible;
            Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>
            {
                if(Covered||!original.IsVisible||_dialogNumber!=id)return;
                if(focus!=null&&original.IsAncestorOf(focus)&&focus.IsVisible&&focus.Focus())return;
                original.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            });
        }
        void Discard()
        {
            if(_dialogNumber!=id||_resumeEditor==null||Covered||_operation!=null)return;
            Dismiss();proceed?.Invoke();
        }
        _resumeEditor=Return;_dialogDefault=Return;
        var keep=Identify(Btn("继续编辑",Return,style:"soft"),"draft.keep");
        var discard=Identify(Btn("放弃修改",Discard,style:"danger"),"draft.discard");
        var frame=Card(VStack(T("放弃未保存的修改？",17,"Ink",true),
            HStack(keep.M(right:10),discard).At(Horizontal.Right).M(top:21)),new Thickness(24),18).At(Horizontal.Center);
        frame.Width=376;
        KeyboardNavigation.SetTabNavigation(frame,KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(frame,KeyboardNavigationMode.Cycle);
        _dialog.Children.Add(frame);
        FocusDialog(frame,keep,keep);
        return true;
    }
    void CancelDialog()
    {
        if(_resumeEditor is {} resume)resume();
        else if(!AskToLeave())Dismiss();
    }

    internal string? DroppedFile(string[]? files,out string reason)
    {
        reason="";
        if(Covered||!_ready||_exiting||files==null)return null;
        if(_dialog.Visibility==Visibility.Visible||_operation!=null){reason="请先完成当前操作";return null;}
        if(files.Length!=1){reason="一次只能导入一个配置文件";return null;}
        string file=files[0];
        if(Path.GetExtension(file).ToLowerInvariant() is not (".yml" or ".yaml" or ".txt" or ".json" or ".conf")||
           !File.Exists(file))
        {reason="请拖入 YAML、TXT、JSON 或 CONF 文件";return null;}
        return file;
    }
    string _dropHint="";
    void CheckDrop(object sender,DragEventArgs e)
    {
        if(!e.Data.GetDataPresent(DataFormats.FileDrop))return; // normal text editors own non-file drags
        e.Handled=true;e.Effects=DragDropEffects.None;
        var file=DroppedFile(e.Data.GetData(DataFormats.FileDrop) as string[],out string reason);
        if(reason!=_dropHint&&reason.Length>0)Notify(reason);
        _dropHint=reason;
        if(file==null||!e.AllowedEffects.HasFlag(DragDropEffects.Copy))return;
        e.Effects=DragDropEffects.Copy;
        if(e.RoutedEvent==DragDrop.PreviewDropEvent)OpenLocal(file);
    }
}
