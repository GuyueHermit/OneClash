using System.Windows.Automation;

namespace OneClash.UI;

internal static partial class Ui
{
    // A long location prefix often repeats down an entire table. Keep the
    // differing suffix in the visible line and the complete name in UIA.
    internal static TextBlock LineName(string full,double size=14,string color="Ink",bool bold=false)
    {
        var line=T(full,size,color,bold);
        AutomationProperties.SetName(line,full);
        line.SizeChanged+=(sender,args)=>
        {
            if(args.WidthChanged)FitLine((TextBlock)sender);
        };
        return line;
    }
    internal static void SetLineName(TextBlock label,string full)
    {
        if(full==AutomationProperties.GetName(label))return;
        AutomationProperties.SetName(label,full);
        FitLine(label);
    }
    static void FitLine(TextBlock label)
    {
        string full=AutomationProperties.GetName(label);
        double space=label.ActualWidth;
        if(space<=0||full.Length*label.FontSize*1.25<=space)
        {
            label.Text=full;return;
        }
        var face=new Typeface(label.FontFamily,label.FontStyle,label.FontWeight,label.FontStretch);
        double dpi=VisualTreeHelper.GetDpi(label).PixelsPerDip;
        var mode=TextOptions.GetTextFormattingMode(label);
        double Measured(string s)=>new FormattedText(s,CultureInfo.CurrentCulture,label.FlowDirection,face,
            label.FontSize,label.Foreground,null,mode,dpi).WidthIncludingTrailingWhitespace;
        if(Measured(full)<=space+1){label.Text=full;return;}
        int[] starts=StringInfo.ParseCombiningCharacters(full);
        int low=0,high=starts.Length-1;
        string Middle(int n)=>n==0?"…":full[..starts[n/2]]+"…"+full[starts[starts.Length-(n+1)/2]..];
        while(low<high)
        {
            int n=(low+high+1)/2;
            if(Measured(Middle(n))<=space-2)low=n;
            else high=n-1;
        }
        label.Text=Middle(low);
    }
}
