using System.IO;
using System.Text.Json;
using System.Windows.Media;
using OneClash.Engine;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class Program
{
    static void CheckVisualContract()
    {
        using var scenario=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"UiScenario.json")));
        var keys=scenario.RootElement.GetProperty("actions").EnumerateArray().Select(v=>v.GetString()!).ToArray();
        Expect(keys.Length>=30&&keys.All(k=>Ui.Actions.Value.ContainsKey(k)&&Ui.Icon(k,18,"Warn").Child!=null),
            "P1 shared functional icons resolve as native monochrome paths");
        static double Luminance(string token)
        {
            static double Linear(double c)=>c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);
            var color=Ui.B(token).Color;
            return .2126*Linear(color.R/255d)+.7152*Linear(color.G/255d)+.0722*Linear(color.B/255d);
        }
        static double Ratio(string a,string b)
        {
            double x=Luminance(a),y=Luminance(b);
            return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
        }
        foreach(var theme in new[]{Appearance.Light,Appearance.Dark})
        {
            Ui.Palette(theme);
            var tones=scenario.RootElement.GetProperty("tones");
            Expect(tones.EnumerateObject().All(p=>Ui.B(p.Name).Color.ToString()=="#FF"+p.Value[Ui.Dark?1:0].GetString()),
                $"P1 {theme} semantic colors match mobile");
            string[] copy=["Ink","Sub","Hint","Down","Up","Accent","Bad","Warn"];
            string[] surfaces=["Canvas","Card","Selected","Well"];
            Expect(copy.All(fg=>surfaces.All(bg=>Ratio(fg,bg)>=4.5))&&
                new[]{"Solid","SolidEnd","Power"}.All(bg=>Ratio("OnSolid",bg)>=4.5),
                $"P1 {theme} normal text and both ends of primary gradients have contrast >= 4.5");
            string[] washes=Ui.Dark?["#163A40","#203238","#183338","#123C40","#18363D"]:
                ["#E3FAF6","#FBFCF9","#F5FFFC","#DFF9F4"];
            Expect(washes.All(bg=>Ratio("Title",bg)>=4.5&&Ratio("HeroSub",bg)>=4.5)&&Ratio("Warn","Peach")>=4.5,
                $"P1 {theme} text over both native hero gradients and repair card");
            Expect(new[]{"DownLine","UpLine"}.All(key=>Ratio(key,"Card")>=3)&&
                new[]{"Focus","Border","Switch"}.All(key=>surfaces.All(bg=>Ratio(key,bg)>=3)),
                $"P1 {theme} graph, keyboard focus and essential edges have contrast >= 3");
        }
        Ui.Palette(Appearance.Light);
        Expect(Enumerable.Range(872,700).All(w=>w-MainShell.SidebarWidth(w)-48>=MainShell.SplitWidth)&&
            new[]{981,982,983,1140,1440}.All(w=>MainShell.SidebarWidth(w)==184),
            "P1 width transitions retain chart and control columns, including 981 through 983");
        Expect(Ui.Size(0)=="0 B"&&Ui.Size(1048576,true)=="1.00 MiB/s"&&Ui.Size(999*1024,true)=="999 KiB/s"&&
            Ui.Size(10*1024,true)=="10.0 KiB/s"&&Ui.Size(9.99*1024,true)=="9.99 KiB/s",
            "A10 natural zero and fixed-precision IEC rate boundaries");
        string name="🇯🇵 東京 🧑🏽‍💻 同一地区相同前缀 · 長い名前 · Edge node 088";
        var label=Ui.LineName(name,14,"Ink",true);
        label.Measure(new(154,42));label.Arrange(new(0,0,154,42));label.UpdateLayout();
        Expect(label.Text.StartsWith("🇯🇵")&&label.Text.Contains('…')&&label.Text.EndsWith("088")&&
            System.Windows.Automation.AutomationProperties.GetName(label)==name,
            "A11 multilingual names preserve graphemes, suffix and full automation label");
        label.Measure(new(900,42));label.Arrange(new(0,0,900,42));label.UpdateLayout();
        Expect(label.Text==name,"A11 widening restores the full name");
        Expect(Ui.Ping(null)=="未测"&&Ui.Ping(-1)=="超时"&&Ui.Ping(0)=="失败"&&Ui.Ping(5)=="5 ms",
            "A06 timeouts, errors, no measurement and success remain distinct");
    }
}
