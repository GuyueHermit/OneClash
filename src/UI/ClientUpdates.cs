using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    void CheckClientUpdates()
    {
        Run(async ct=>
        {
            var release=await ClientUpdate.Latest(ct);
            if(!release.Newer){Notify("OneClash "+ProductInfo.Version+" 已是最新版本");return;}
            ShowUpdate(release);
        },"正在检查 OneClash 更新");
    }
    internal void ShowUpdate(ClientRelease release)
    {
        var info=VStack(
            HStack(Badge("签名已验证","Good","Mint"),T($"Windows {ProductInfo.Platform}  ·  "+ClientUpdate.Label+"  ·  "+Size(release.Asset.Size),13,"Sub").M(left:12)),
            Scroll(P(release.Notes,14,"Ink")).M(top:17),
            P("安装包已含运行库。下载时可保持连接，安装前会再次确认。",12.8,"Muted").M(top:14));
        Modal("发现 OneClash "+release.Version,info,()=>
        {
            Dismiss();
            Run(async ct=>
            {
                var progress=new Progress<double>(p=>{if(_operation?.Token==ct)_busyProgress?.Invoke(p);});
                var file=await ClientUpdate.Download(release,C.Vault,progress,ct);
                var message=C.Connected?"重启时会短暂断开，随后尝试重新连接。":"重启后将继续保持断开。";
                Modal("新版已就绪",P("OneClash "+release.Version+" 已通过签名和文件校验。订阅、规则和设置将保留。"+message,14,"Sub"),
                    ()=>Run(async token=>
                    {
                        await ClientUpdate.Prepare(file,release,C.Connected,token);
                        Quit();
                    },"正在检查安装包，请稍候"),"安装并重启",490,
                    leftFooter:Btn("打开下载目录",()=>OpenPath(Path.GetDirectoryName(file)!),"folder","ghost",36,6));
            },"正在下载 OneClash");
        },"下载更新",490,subtitle:"当前版本 "+ProductInfo.Version+"   ·   GitHub 发布");
    }
}
