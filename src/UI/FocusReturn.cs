using System.Windows.Automation;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    sealed class FocusReturn(FrameworkElement element)
    {
        readonly WeakReference<FrameworkElement> _original=new(element);
        readonly string _action=AutomationProperties.GetAutomationId(element);
        readonly string _name=AutomationProperties.GetName(element);
        internal FrameworkElement? Find(Grid root)
        {
            if(_original.TryGetTarget(out var item)&&item.IsVisible&&root.IsAncestorOf(item))return item;
            var next=ByAction(root,_action);
            if(next==null||!next.IsVisible)return null;
            // A row's ordinal can change after a sort or another subscription
            // has been selected. Never focus the occupant of its old position.
            if(_action.StartsWith("node.",StringComparison.Ordinal)&&
                AutomationProperties.GetName(next)!=_name)return null;
            return next;
        }
    }
    FocusReturn? Origin()=>Keyboard.FocusedElement is FrameworkElement e&&_shell.IsAncestorOf(e)?new(e):null;
    void ReturnFocus(FocusReturn? target)
    {
        if(target==null)return;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,()=>
        {
            if(_exiting||Covered||_operation!=null||_dialog.Visibility==Visibility.Visible)return;
            var prior=target.Find(_shell);
            if(prior is {IsEnabled:true,Focusable:true})prior.Focus();
        });
    }
    void FocusDialog(FrameworkElement frame,FrameworkElement? focus,Button close)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>
        {
            if(!frame.IsVisible||Covered||_operation!=null||frame.IsKeyboardFocusWithin)return;
            if(focus!=null&&focus.Focus())return;
            if(!frame.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)))close.Focus();
        });
    }
}
