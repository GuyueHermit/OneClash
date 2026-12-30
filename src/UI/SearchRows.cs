using static OneClash.UI.Ui;

namespace OneClash.UI;

// One visible page. Rebind only read-only results. Keep the editor, focus
// and scroll owner in place, and never give a held button a different target.
internal sealed class SearchRows<T>(double inset,StackPanel panel)
{
    readonly List<(FrameworkElement Row,Action<T> Bind)> _items=[];
    int _next,_visible;
    internal void Clear()
    {
        panel.Children.Clear();_items.Clear();
        _next=_visible=0;
    }

    internal void Begin()
    {
        _next=0;
        if(panel.IsMouseCaptureWithin||panel.IsKeyboardFocusWithin)Clear();
    }

    internal FrameworkElement Add(T value,Func<(FrameworkElement Row,Action<T> Bind)> make)
    {
        if(_next==_items.Count)
        {
            var item=make();
            _items.Add(item);
            panel.Children.Add(item.Row);
            panel.Children.Add(Line().M(inset,0,inset));
        }
        var entry=_items[_next++];
        entry.Bind(value);
        return entry.Row;
    }

    internal void Finish()
    {
        // Going through an empty filter and back must not rebuild a page.
        // No hidden row remains in the position or interaction lookup.
        panel.Visibility=_next==0?Visibility.Collapsed:Visibility.Visible;
        if(_next==0)return;
        int top=Math.Min(Math.Max(_visible,_next),_items.Count);
        for(int i=Math.Min(_visible,_next);i<top;i++)
        {
            var visibility=i<_next?Visibility.Visible:Visibility.Collapsed;
            panel.Children[2*i].Visibility=panel.Children[2*i+1].Visibility=visibility;
        }
        _visible=_next;
    }
}
