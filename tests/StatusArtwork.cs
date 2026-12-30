using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OneClash.UI;

namespace OneClash.Tests;

internal static partial class Program
{
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd,uint msg,IntPtr wParam,IntPtr lParam);

    static BitmapSource SnapshotIcon(IntPtr icon)
    {
        if(icon==IntPtr.Zero)throw new InvalidOperationException("No native HICON");
        var image=Imaging.CreateBitmapSourceFromHIcon(icon,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
        image.Freeze();
        return image;
    }
    static byte[] NativeWindowPixels(MainShell shell,int kind)
    {
        var handle=new WindowInteropHelper(shell).EnsureHandle();
        var image=SnapshotIcon(SendMessage(handle,0x7f,kind,0)); // WM_GETICON, SMALL / BIG
        byte[] pixels=new byte[image.PixelHeight*image.PixelWidth*4];
        image.CopyPixels(pixels,image.PixelWidth*4,0);
        return pixels;
    }

    static bool MatchesMark(BitmapSource source,LinkState state)
    {
        var image=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
        var color=new byte[4];
        image.CopyPixels(new Int32Rect(0,0,1,1),color,4,0);
        if(color[3]>8)return false;
        // Both inner tips are solid up to the cheeks. Keep an open space under the chin.
        int tip=image.PixelWidth*68/256;
        foreach(int x in new[]{tip,image.PixelWidth-1-tip})
        {
            image.CopyPixels(new Int32Rect(x,image.PixelHeight*208/256,1,1),color,4,0);
            if(color[3]<238)return false;
        }
        image.CopyPixels(new Int32Rect(image.PixelWidth/2,image.PixelHeight*232/256,1,1),color,4,0);
        if(color[3]>8)return false;
        if(state==LinkState.Linking&&image.PixelWidth==256)
        {
            bool Dark(int x,int y)
            {
                image.CopyPixels(new Int32Rect(x,y,1,1),color,4,0);
                return color[3]>245&&color[2]<32;
            }
            if(!Dark(102,171)||!Dark(153,171)||Dark(86,171)||Dark(169,171)||
                !Dark(115,191)||!Dark(128,191)||!Dark(141,191)||Dark(128,197)||
                !Dark(110,198)||!Dark(146,198))return false;
        }
        if(state==LinkState.Online)
        {
            // Keep the open smile across the transition from hinting to
            // full artwork. A grey arc or a closed mouth used to pass.
            int warm=0,w=image.PixelWidth;
            for(int y=w*70/100;y<w*82/100;y++)
            for(int x=w*43/100;x<w*57/100+1;x++)
            {
                image.CopyPixels(new Int32Rect(x,y,1,1),color,4,0);
                if(color[3]>245&&color[2]>color[1]+38&&color[2]>color[0]+36)warm++;
            }
            if(warm==0)return false;
        }
        image.CopyPixels(new Int32Rect(image.PixelWidth/2,image.PixelHeight/3,1,1),color,4,0);
        return color[3]>=245&&state switch
        {
            LinkState.Idle=>color[0]>200&&color[2] is >135 and <200&&color[1] is >145 and <205,
            LinkState.Linking=>color[2]>220&&color[1]>155&&color[0]<95,
            LinkState.Online=>color[2]<100&&color[1]>195&&color[0]>175,
            _=>false
        };
    }

    static void CheckTaskbar(MainShell shell)
    {
        shell.ShowInTaskbar=false;
        Expect(StatusArt.Resolve(false,false,true)==LinkState.Linking&&
            StatusArt.Resolve(false,true,false)==LinkState.Linking&&
            StatusArt.Resolve(true,false,true)==LinkState.Online,"retry, connect and online states have deterministic precedence");
        Expect(shell.Status==LinkState.Idle&&shell.Icon==StatusArt.WindowIcon(LinkState.Idle)&&
            shell.TaskbarItemInfo.Overlay==StatusArt.Badge(LinkState.Idle),"disconnected shell uses the sleeping mark and moon");
        foreach(int side in new[]{16,20,24,32})
        {
            // Compare luminance only in the face/eyes, independent of the
            // hair colour. Check actual HICONs on light and dark taskbars.
            int[] Eyes(LinkState state,int background)
            {
                using var icon=StatusArt.TrayIcon(state,side);
                var raster=new FormatConvertedBitmap(SnapshotIcon(icon.Handle),PixelFormats.Bgra32,null,0);
                var pixels=new byte[side*side*4];
                raster.CopyPixels(pixels,side*4,0);
                var gray=new List<int>();
                for(int y=side*53/100;y<side*81/100;y++)
                for(int x=side/4;x<side-side/4;x++)
                {
                    int i=(y*side+x)*4,a=pixels[i+3];
                    int luma=(pixels[i]*72+pixels[i+1]*715+pixels[i+2]*213)/1000;
                    gray.Add((luma*a+background*(255-a))/255);
                }
                return gray.ToArray();
            }
            foreach(int background in new[]{32,245})
            {
                var marks=Enum.GetValues<LinkState>().Select(x=>Eyes(x,background)).ToList();
                int min=marks.SelectMany((left,i)=>marks.Skip(i+1).Select(right=>
                    left.Zip(right).Count(pair=>Math.Abs(pair.First-pair.Second)>=35))).Min();
                Expect(min>=side/8,$"V07 grayscale eyes differ on {background} at {side}px ({min} distinct pixels)");
            }
        }
        var sizes=new[]{16,20,24,28,30,32,36,40,42,48,56,60,64,72,80,96,128,256};
        foreach(var state in Enum.GetValues<LinkState>())
        {
            var frame=StatusArt.WindowIcon(state);
            // The 256 px PNG is the large WPF/Explorer frame. Drawing.Icon
            // treats its zero width byte as a fallback when picking a tray size.
            var native=sizes.Where(size=>size<256).All(size=>{
                using var icon=StatusArt.TrayIcon(state,size);
                var bitmap=SnapshotIcon(icon.Handle);
                return bitmap.PixelWidth==size&&bitmap.PixelHeight==size&&MatchesMark(bitmap,state);
            });
            var frames=frame.Decoder!.Frames;
            Expect(frame.IsFrozen&&frames.Select(f=>f.PixelWidth).Order().SequenceEqual(sizes)&&
                frames.All(f=>f.PixelHeight==f.PixelWidth&&MatchesMark(f,state))&&native,
                "WPF and native tray icons match the selected color and have clear corners at every size: "+state);
        }
    }

    // Show the exact artwork and native-size HICONs against both taskbar tones.
    static void DrawIcons(string path)
    {
        int width=960,height=378;
        var visual=new DrawingVisual();
        static Brush ColorBrush(string s)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));
        using(var g=visual.RenderOpen())
        {
            var bg=new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#E4F9F7"),
                (Color)ColorConverter.ConvertFromString("#FFF6EF"),20);
            g.DrawRectangle(bg,null,new Rect(0,0,width,height));
            g.DrawRectangle(ColorBrush("#F5F8FC"),null,new Rect(0,242,width,68));
            g.DrawRectangle(ColorBrush("#202334"),null,new Rect(0,310,width,68));
            void Label(string text,double x,double y,double size,Brush brush,bool bold=false)
            {
                var label=new FormattedText(text,System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),
                    FlowDirection.LeftToRight,new Typeface(Ui.Font,FontStyles.Normal,bold?FontWeights.SemiBold:FontWeights.Normal,FontStretches.Normal),
                    size,brush,1);
                g.DrawText(label,new Point(Math.Round(x-label.Width/2),Math.Round(y-label.Height/2)));
            }
            void Column(LinkState state,int center,string title)
            {
                var master=StatusArt.WindowIcon(state).Decoder!.Frames.Single(f=>f.PixelWidth==256);
                g.DrawImage(master,new Rect(center-84,17,168,168));
                Label(title,center,203,21,ColorBrush("#203950"),true);
                foreach(int y in new[]{276,344})
                {
                    int x=center-103;
                    foreach(int size in new[]{16,20,24,32,48})
                    {
                        using var icon=StatusArt.TrayIcon(state,size);
                        g.DrawImage(SnapshotIcon(icon.Handle),new Rect(x,y-size/2,size,size));
                        if(size>=32&&StatusArt.Badge(state) is {} pin)
                            g.DrawImage(pin,new Rect(x+size/2,y,size/2,size/2));
                        x+=size+17;
                    }
                }
            }
            Column(LinkState.Idle,160,"已断开");
            Column(LinkState.Linking,480,"连接中");
            Column(LinkState.Online,800,"已连接");
        }
        var target=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        target.Render(visual);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(target));
        using var stream=File.Create(Path.Combine(path,"status.png"));encoder.Save(stream);
    }
}
