using System.Windows.Automation;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    // Only keep logical locations. A bookmark must not keep a detached row,
    // its handlers, or a textbox alive between pages.
    sealed class ReadingPosition
    {
        public string? Key,Action;
        public int Start,Length;
        double _inset,_offset;
        public void Top(){Key=Action=null;_offset=_inset=0;}
        public void Save(ScrollViewer view,IReadOnlyDictionary<string,FrameworkElement> rows,TextBox? field=null)
        {
            if(!view.IsArrangeValid||view.ViewportHeight<=0)return;
            _offset=view.VerticalOffset;
            Key=null;
            foreach(var (key,row) in rows)
            {
                if(!view.IsAncestorOf(row))continue;
                var top=row.TranslatePoint(new(),view).Y;
                if(top+row.ActualHeight<=1)continue;
                Key=key;_inset=top;break;
            }
            if(Keyboard.FocusedElement is not FrameworkElement e)return;
            if(field!=null&&e==field)
            {
                Start=field.SelectionStart;Length=field.SelectionLength;
                Action=AutomationProperties.GetAutomationId(field);
            }
            else if(view.IsAncestorOf(e))Action=AutomationProperties.GetAutomationId(e);
        }
        public void Restore(ScrollViewer view,IReadOnlyDictionary<string,FrameworkElement> rows,TextBox? field=null)
        {
            if(Key!=null&&rows.TryGetValue(Key,out var row)&&view.IsAncestorOf(row))
                view.ScrollToVerticalOffset(view.VerticalOffset+row.TranslatePoint(new(),view).Y-_inset);
            else view.ScrollToVerticalOffset(_offset);
            if(field!=null&&Action==AutomationProperties.GetAutomationId(field))
                field.Select(Math.Min(field.Text.Length,Start),Length);
        }
    }
    static FrameworkElement? ByAction(DependencyObject root,string? id)
    {
        if(string.IsNullOrEmpty(id))return null;
        if(root is FrameworkElement el&&AutomationProperties.GetAutomationId(el)==id)return el;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if(ByAction(VisualTreeHelper.GetChild(root,i),id) is {} target)return target;
        return null;
    }
    void KeepPlace(ReadingPosition position,ScrollViewer view,IReadOnlyDictionary<string,FrameworkElement> rows,TextBox? field=null)
    {
        _remember+=()=>position.Save(view,rows,field);
        var page=_current;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>
        {
            if(page!=_current||!_body.IsAncestorOf(view))return;
            position.Restore(view,rows,field);
            if(_dialog.Visibility==Visibility.Visible||_operation!=null)return;
            var prior=ByAction(_body,position.Action);
            if(prior!=null&&prior.IsVisible&&prior.IsEnabled)prior.Focus();
        });
    }
}
