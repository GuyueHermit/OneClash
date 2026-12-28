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

    static void CheckTaskbar(MainShell shell)
    {
        shell.ShowInTaskbar=false;
        Expect(StatusArt.Resolve(false,false,true)==LinkState.Linking&&
            StatusArt.Resolve(false,true,false)==LinkState.Linking&&
            StatusArt.Resolve(true,false,true)==LinkState.Online,"retry, connect and online states have deterministic precedence");
        Expect(shell.Status==LinkState.Idle&&shell.Icon==StatusArt.WindowIcon(LinkState.Idle)&&
            shell.TaskbarItemInfo.Overlay==StatusArt.Badge(LinkState.Idle),"disconnected shell uses the sleeping mark and moon");
        var sizes=new[]{16,20,24,28,30,32,36,40,42,48,56,60,64,72,80,96,128,256};
        foreach(var state in Enum.GetValues<LinkState>())
        {
            var frame=StatusArt.WindowIcon(state);
            var native=sizes.Take(12).All(size=>{
                using var icon=StatusArt.TrayIcon(state,size);
                var bitmap=SnapshotIcon(icon.Handle);
                return bitmap.PixelWidth==size&&bitmap.PixelHeight==size;
            });
            Expect(frame.IsFrozen&&frame.Decoder!.Frames.Select(f=>f.PixelWidth).Order().SequenceEqual(sizes)&&native,
                "WPF and native tray icon frames match at each DPI: "+state);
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
