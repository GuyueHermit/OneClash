namespace OneClash.UI;

internal static partial class Ui
{
    static readonly FontFamily Wordmark=new(new Uri("pack://application:,,,/OneClash;component/Art/fonts/"),"./#OneClash Pebble");
    internal static bool SystemLettering {get;set;}

    internal static TextBlock PortLabel(string value,string color="Sub")
    {
        var label=T(value,15.5,color,!SystemLettering&&color=="Sub");
        label.Typography.NumeralAlignment=FontNumeralAlignment.Tabular;
        return label;
    }
    internal static TextBlock Heading(string value,double size,string color="Ink")
    {
        var label=T(value,size,color,true);
        if(!SystemLettering&&value=="OneClash")label.FontFamily=Wordmark;
        label.FontWeight=FontWeights.Bold;
        return label;
    }
    internal static TextBlock ControlText(string value,double size,string color="Ink",bool strong=false,bool boldFallback=false)
        =>T(value,size,color,strong||boldFallback||!SystemLettering&&size>=14&&value.Length<=10);
}
