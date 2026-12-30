using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    static readonly Lazy<GlyphTypeface?> Round=new(()=>Face("title"));
    static readonly Lazy<GlyphTypeface?> Wordmark=new(()=>Face("brand"));
    static readonly Uri DirectoryUri=new("pack://application:,,,/OneClash;component/Art/fonts/");
    static GlyphTypeface? Face(string file)
    {
        try{return new GlyphTypeface(new Uri(DirectoryUri,file+".ttf"));}
        catch(Exception e) when(e is IOException or InvalidOperationException or ArgumentException or NotSupportedException)
        {return null;}
    }
    TextBlock Heading(string value,double size,string color="Ink")
    {
        var label=T(value,size,color,true);
        label.FontWeight=FontWeights.Bold;
        if(C.State.SystemHeadings)return label;
        bool brand=value=="OneClash";
        var face=(brand?Wordmark:Round).Value;
        // Use the system family for the entire line when even one glyph is
        // unavailable. Dynamic names and numbers always use their own styles.
        if(face==null||!value.All(ch=>face.CharacterToGlyphMap.ContainsKey(ch)))return label;
        var family=new FontFamily(DirectoryUri,brand?"./#OneClash Label":"./#OneClash Round");
        label.FontFamily=family;
        label.FontWeight=FontWeights.Normal;
        return label;
    }
}
