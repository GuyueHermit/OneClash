using System.Runtime.InteropServices;

namespace OneClash;

// The apphost can fail before managed code runs. This file only describes the
// last primary desktop startup, never a service, updater or probe.
internal enum LaunchStep { Runtime, Wpf, Resources, Instance, Profile, Window, Tray, Activation, Show, Ready, Background }
internal static class DesktopStartup
{
    internal const string LogName="startup.log";
    internal static LaunchStep Step {get;private set;}
    internal static bool Probe {get;set;}

    internal static bool StartHidden(string[] args,bool silent,bool trayAvailable) =>
        trayAvailable && !args.Contains("--uri") && !args.Contains("--updated") &&
        (args.Contains("--silent") || (silent && args.Contains("--startup")));

    internal static string Record(LaunchStep step,Exception? error)
    {
        var kind=error?.GetBaseException();
        // No command line, exception text, file names, stack, SID or profile data.
        var code=kind==null?"ok":$"{kind.GetType().Name}/0x{kind.HResult:X8}";
        return $"{DateTime.UtcNow:O} OneClash/{ProductInfo.Version} {ClientUpdate.Variant} Windows/{Environment.OSVersion.Version.Build} {step} {code}";
    }

    static bool Store(Exception? error=null)
    {
        if(Probe)return false;
        try
        {
            string root=Vault.DefaultDirectory;
            Directory.CreateDirectory(root);
            var file=Path.Combine(root,LogName);
            var temp=Path.Combine(root,"startup-"+Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    f.Write(Encoding.UTF8.GetBytes(Record(Step,error)+Environment.NewLine));
                File.Move(temp,file,true);
            }
            finally {try{File.Delete(temp);}catch{}}
            return true;
        }
        catch{return false;}
    }

    internal static void At(LaunchStep step,bool persist=false)
    {
        Step=step;
        if(persist)Store();
    }

    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="MessageBoxW",ExactSpelling=true)]
    static extern int Alert(IntPtr owner,string text,string caption,uint type);

    internal static int Failed(Exception error)
    {
        if(Probe)return 28;
        try
        {
            bool saved=Store(error);
            var cause=error.GetBaseException();
            string hint=error is UserError ue?Journal.Clean(ue.Message):cause switch
            {
                UnauthorizedAccessException=>"当前账户无法访问所需文件，请检查本地应用数据文件夹的权限。",
                DllNotFoundException or BadImageFormatException or FileNotFoundException=>
                    "运行组件缺失或不匹配。请重新下载对应处理器的兼容版 ZIP，全部解压后再打开 OneClash.exe。",
                IOException=>"无法读取或写入启动文件，请检查权限和可用空间。",
                _=>"请检查与处理器架构匹配的 Windows 兼容版，完整解压到新目录后再运行。"
            };
            string info=$"{hint}\n\n启动阶段  {Step}    错误码  0x{cause.HResult:X8}";
            if(saved)info+="\n诊断记录  %LOCALAPPDATA%\\OneClash\\"+LogName;
            Alert(IntPtr.Zero,info,"OneClash 启动失败",0x00010010);
        }
        catch{ }
        return 27;
    }
}
