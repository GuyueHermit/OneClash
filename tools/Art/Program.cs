// Package the supplied OneClash icon at native Windows icon sizes.
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

if(args.Length!=2)throw new ArgumentException("Usage: Art <source directory> <app assets>");
var assets=Path.GetFullPath(args[1]);
Directory.CreateDirectory(assets);
using var symbol=new Bitmap(Path.Combine(args[0],"symbol.png"));
using var mascot=new Bitmap(Path.Combine(args[0],"mascot.png"));

byte[] Scale(Bitmap source,int width)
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
File.WriteAllBytes(Path.Combine(assets,"mascot.png"),Scale(mascot,560));
File.WriteAllBytes(Path.Combine(assets,"mark.png"),Scale(symbol,256));
int[] sizes=[16,20,24,32,40,48,64,96,128,256];
var parts=sizes.Select(n=>Scale(symbol,n)).ToArray();
using var writer = new BinaryWriter(File.Create(Path.Combine(assets,"OneClash.ico")));
writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)sizes.Length);
int start = 6+16*sizes.Length;
for (int i=0; i<sizes.Length; i++)
{
    writer.Write((byte)sizes[i]); writer.Write((byte)sizes[i]);
    writer.Write((byte)0); writer.Write((byte)0);
    writer.Write((ushort)1); writer.Write((ushort)32);
    writer.Write(parts[i].Length); writer.Write(start);
    start += parts[i].Length;
}
foreach (var p in parts) writer.Write(p);


