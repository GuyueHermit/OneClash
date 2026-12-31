namespace OneClash.UI;

internal static partial class Ui
{
    static readonly FontFamily Wordmark=new(new Uri("pack://application:,,,/OneClash;component/Art/fonts/"),"./#OneClash Pebble");
    internal static bool SystemLettering {get;set;}

    internal static TextBlock PortLabel(string value,string color="Sub")
    {
        var label=T(value,15.5,color);
        label.Typography.NumeralAlignment=FontNumeralAlignment.Tabular;
        return label;
    }
    internal static TextBlock Heading(string value,double size,string color="Ink")
    {
        var label=T(value,size,color,true);
        if(SystemLettering)label.FontWeight=FontWeights.Bold;
        else if(value=="OneClash")label.FontFamily=Wordmark;
        return label;
    }
    internal static TextBlock ControlText(string value,double size,string color="Ink",bool strong=false,bool boldFallback=false)
        =>T(value,size,color,strong||boldFallback);
}
