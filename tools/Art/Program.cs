// Regenerate the app's primary marks or package external square master paintings.
// Usage: dotnet run --project tools/Art -- --draw assets
// Usage: dotnet run --project tools/Art -- <artwork> <output directory>
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

if(args.Length!=2)throw new ArgumentException("Usage: Art <source directory> <app assets>");
var assets=Path.GetFullPath(args[1]);
Directory.CreateDirectory(assets);
if(args[0]=="--setup")
{
    SetupArt.Write(assets);
    return;
}

static byte[] Scale(Bitmap source,int width)
{
    int height=(int)Math.Round((double)source.Height*width/source.Width);
    using var img=new Bitmap(width,height,PixelFormat.Format32bppArgb);
    using(var g=Graphics.FromImage(img))
    using(var wrap=new ImageAttributes())
    {
        wrap.SetWrapMode(WrapMode.TileFlipXY);
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        g.DrawImage(source,new Rectangle(0,0,width,height),0,0,source.Width,source.Height,GraphicsUnit.Pixel,wrap);
    }
    using var stream=new MemoryStream();
    img.Save(stream,ImageFormat.Png);
    return stream.ToArray();
}
static void Pack(string path,Bitmap symbol)
{
    if(symbol.Width!=symbol.Height||symbol.Width<256)throw new ArgumentException("Expected a square 256px or larger icon");
    // Windows notification area (16 DIP), taskbar (24 DIP), window switching
    // and Explorer. Supply exact 125%, 150%, 175% and 200% sizes.
    int[] sizes=[16,20,24,28,30,32,36,40,42,48,56,60,64,72,80,96,128,256];
    var parts=sizes.Select(n=>{
        if(n>32)return Scale(symbol,n);
        using var drawing=SmallMark.Draw(Path.GetFileNameWithoutExtension(path),n);
        return Scale(drawing,n);
    }).ToArray();
    using var writer=new BinaryWriter(File.Create(path));
    writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)sizes.Length);
    int start=6+16*sizes.Length;
    for(int i=0;i<sizes.Length;i++)
    {
        writer.Write((byte)sizes[i]); writer.Write((byte)sizes[i]);
        writer.Write((byte)0); writer.Write((byte)0);
        writer.Write((ushort)1); writer.Write((ushort)32);
        writer.Write(parts[i].Length); writer.Write(start);
        start+=parts[i].Length;
    }
    foreach(var p in parts)writer.Write(p);
}
foreach(string name in new[]{"OneClash","Idle","Linking"})
{
    var masters=args[0]=="--draw"?Path.Combine(assets,"masters"):args[0];
    if(args[0]=="--draw")
    {
        Directory.CreateDirectory(masters);
        using var art=SmallMark.Draw(name,1254);
        art.Save(Path.Combine(masters,name+".png"),ImageFormat.Png);
    }
    using var symbol=new Bitmap(Path.Combine(masters,name+".png"));
    Pack(Path.Combine(assets,name+".ico"),symbol);
    string mark=name=="OneClash"?"mark.png":"mark_"+name.ToLowerInvariant()+".png";
    File.WriteAllBytes(Path.Combine(assets,mark),Scale(symbol,256));
}
if(File.Exists(Path.Combine(args[0],"mascot.png")))
{
    using var mascot=new Bitmap(Path.Combine(args[0],"mascot.png"));
    File.WriteAllBytes(Path.Combine(assets,"mascot.png"),Scale(mascot,560));
}
