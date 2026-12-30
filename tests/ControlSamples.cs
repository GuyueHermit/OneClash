using System.Windows;
using System.Windows.Controls;
using OneClash.UI;
using static OneClash.UI.Ui;

namespace OneClash.Tests;

internal static partial class Program
{
    // Exercise the real WPF template in a detached visual tree. Read its trigger
    // setters for the two pointer examples without moving the user's pointer.
    static FrameworkElement ControlSamples()
    {
        Button ActionButton()=>Btn("测延迟",()=>{},"speed");
        var hover=ActionButton();
        var pressed=ActionButton();
        var focus=ActionButton();
        var ring=new Control { Style=(Style)Application.Current.FindResource("KeyFocus"),IsHitTestVisible=false };
        var disabled=ActionButton();
        Available(disabled,false,"请先停止当前测速");
        var error=Box(Columns("* auto",T("更新失败",14,"Bad",true),
            Btn("重试",()=>{},style:"danger",height:34)),"Rose",10,new Thickness(12,3,4,3));
        FrameworkElement Item(string title,UIElement content)=>
            Columns("90 *",T(title,14,"Sub"),content).M(12,8,12,8);
        var grid=new Grid();
        grid.Children.Add(focus);grid.Children.Add(ring);
        var left=VStack(Item("常态",ActionButton()),Item("悬停",hover),Item("按下",pressed),Item("键盘焦点",grid));
        var right=VStack(Item("选中",Segment(new[]{("规则",0),("全局",1),("直连",2)},0,_=>{})),
            Item("进行中",Btn("停止测速",()=>{},"stop","danger")),Item("暂不可用",disabled),Item("失败",error));
        var result=Box(VStack(T("操作反馈",20,"Ink",true).M(12,4,12,12),
            Columns("* 18 *",left,null,right)),"Canvas",0,Pad(16));
        result.Width=734;
        result.Measure(new Size(result.Width,double.PositiveInfinity));
        result.Arrange(new Rect(result.DesiredSize));
        result.UpdateLayout();
        static void Apply(Button button,DependencyProperty property)
        {
            var rule=button.Template.Triggers.OfType<Trigger>().Single(t=>t.Property==property&&t.Value is true);
            foreach(Setter setter in rule.Setters)
            {
                var part=(DependencyObject)button.Template.FindName(setter.TargetName,button);
                part.SetCurrentValue(setter.Property,setter.Value);
            }
        }
        Apply(hover,UIElement.IsMouseOverProperty);
        Apply(pressed,System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty);
        result.UpdateLayout();
        return result;
    }
}
