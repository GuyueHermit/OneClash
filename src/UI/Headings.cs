namespace OneClash.UI;

internal static partial class Ui
{
    // This is a per-process visual choice like Palette. Only named UI roles
    // request these fonts, never editable text, addresses or provider data.
    internal static bool SystemLettering {get;set;}
    static readonly Uri DirectoryUri=new("pack://application:,,,/OneClash;component/Art/fonts/");
    static readonly Lazy<GlyphTypeface?> Round=new(()=>Face("title"));
    static readonly Lazy<GlyphTypeface?> Soft=new(()=>Face("controls"));
    static readonly Lazy<GlyphTypeface?> Wordmark=new(()=>Face("brand"));
    static readonly FontFamily RoundFamily=new(DirectoryUri,"./#OneClash Round");
    static readonly FontFamily SoftFamily=new(DirectoryUri,"./#OneClash Soft");
    static readonly FontFamily WordmarkFamily=new(DirectoryUri,"./#OneClash Label");
    static GlyphTypeface? Face(string file)
    {
        try{return new GlyphTypeface(new Uri(DirectoryUri,file+".ttf"));}
        catch(Exception e) when(e is IOException or InvalidOperationException or ArgumentException or NotSupportedException)
        {return null;}
    }
    internal static TextBlock Heading(string value,double size,string color="Ink")
    {
        var label=T(value,size,color,true);
        label.FontWeight=FontWeights.Bold;
        return value=="OneClash"?Letter(label,Wordmark,WordmarkFamily):Letter(label,Round,RoundFamily);
    }
    internal static TextBlock ControlText(string value,double size,string color="Ink",bool strong=false,bool boldFallback=false)
    {
        var label=T(value,size,color,strong||boldFallback);
        if(SystemLettering||value.Length is 0 or >10||!value.All(ch=>ch is >= '\u4e00' and <= '\u9fff'))return label;
        if(Soft.Value==null||!value.All(ch=>Soft.Value.CharacterToGlyphMap.ContainsKey(ch)))return label;
        return strong?Letter(label,Round,RoundFamily):Letter(label,Soft,SoftFamily);
    }
    static TextBlock Letter(TextBlock label,Lazy<GlyphTypeface?> selected,FontFamily family)
    {
        if(SystemLettering||selected.Value is not {} face||
           !label.Text.All(ch=>face.CharacterToGlyphMap.ContainsKey(ch)))return label;
        label.FontFamily=family;
        label.FontWeight=FontWeights.Normal;
        TextOptions.SetTextFormattingMode(label,TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(label,TextRenderingMode.Grayscale);
        return label;
    }
}
