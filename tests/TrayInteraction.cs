using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OneClash.Engine;
using OneClash.UI;
using RectPx=System.Drawing.Rectangle;
using PointPx=System.Drawing.Point;

namespace OneClash.Tests;

internal static partial class Program
{
    static void InspectTray(MainShell shell,Client client,string selected,Action layout)
    {
        int tested=0;
        foreach(var monitor in new[]{new RectPx(-2560,-360,2560,1440),new RectPx(0,0,1920,1080)})
        foreach(var scale in new[]{1,1.25,1.5,2})
        foreach(int bar in new[]{0,1,2,3,4})
        {
            int offset=(int)(scale*44);
            var area=RectPx.FromLTRB(monitor.Left+(bar==1?offset:0),monitor.Top+(bar==2?offset:0),
                monitor.Right-(bar==3?offset:0),monitor.Bottom-(bar==4?offset:0));
            foreach(int x in new[]{monitor.Left+1,monitor.Right-1})
            foreach(int y in new[]{monitor.Top+1,monitor.Bottom-1})
            {
                int w=(int)Math.Ceiling(349*scale),h=Math.Min(area.Height-4,(int)Math.Ceiling(581*scale));
                var pos=MainShell.TrayAnchor(area,new PointPx(x,y),w,h,(int)(15*scale));
                if(!area.Contains(new RectPx(pos.X,pos.Y,w,h)))throw new InvalidOperationException("tray outside work area");
                tested++;
            }
        }
        Expect(tested==160,"tray placement math across four edges, auto-hide, negative coordinates and four scale factors");

        bool closed=false;
        var panel=shell.TrayPanel(()=>closed=true);
        shell.Root.Children.Add(panel);
        layout();
        Button Item(string id)=>Children<Button>(panel).Single(b=>AutomationProperties.GetAutomationId(b)=="tray."+id);
        void Click(string id){Item(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));layout();}
        var back=(Func<bool>)typeof(MainShell).GetField("_trayBack",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(shell)!;
        Click("open.2");
        Expect(AutomationProperties.GetName(Item("member.0"))==selected&&AutomationProperties.GetItemStatus(Item("member.0"))=="已选中"&&
            AutomationProperties.GetName(Item("list"))=="查看所有节点","tray shows selected 37th node before the 24 item cut and links to all");
        bool consumed=back();layout();
        Expect(consumed&&!back()&&FocusManager.GetFocusedElement(panel)==Item("open.2"),"A08 tray Escape returns focus to the nodes opener, then delegates closing");
        Click("open.3");
        Expect(client.State.Profiles.Count==32&&AutomationProperties.GetName(Item("profile.0"))==client.Active!.Title&&
            AutomationProperties.GetItemStatus(Item("profile.0"))=="已选中"&&AutomationProperties.GetName(Item("list"))=="订阅管理",
            "tray retains active 32nd subscription beyond the 30 item cut");
        Click("back");
        Expect(FocusManager.GetFocusedElement(panel)==Item("open.3")&&!closed,"A11 clicking back restores the subscription opener");
        shell.Root.Children.Remove(panel);layout();
    }
}
