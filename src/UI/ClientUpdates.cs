using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    CancellationTokenSource? _download;
    Task? _downloadTask;
    int _downloadPercent;
    (ClientRelease Release,string File)? _readyPackage;

    FrameworkElement? DownloadIndicator()
    {
        if(_download is { } download)
            return Btn(download.IsCancellationRequested?"正在取消":$"下载中 {_downloadPercent}%  ×",()=>
            {
                if(download==_download){download.Cancel();Header();}
            },"download","soft",31,11).Tip("取消下载更新").M(right:7);
        if(_readyPackage is {} package)
            return Btn("新版已就绪",()=>ConfirmUpdate(package.Release,package.File),"download","soft",31,11).M(right:7);
        return null;
    }

    void CheckClientUpdates()
    {
        if(_download!=null){Notify("正在后台下载，可在标题栏查看进度或取消");return;}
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
            P("安装包已含运行库。可在后台下载，网络短暂中断时会尝试续传。安装前会再次确认。",12.8,"Muted").M(top:14));
        Modal("发现 OneClash "+release.Version,info,()=>
        {
            Dismiss();
            if(_download==null)_downloadTask=FetchUpdate(release);
        },"下载更新",490,subtitle:"当前版本 "+ProductInfo.Version+"   ·   GitHub 发布");
    }

    async Task FetchUpdate(ClientRelease release)
    {
        using var cancel=new CancellationTokenSource();
        _download=cancel;_downloadPercent=0;_readyPackage=null;Header();
        try
        {
            var progress=new Progress<double>(p=>
            {
                if(_download!=cancel||_exiting)return;
                _downloadPercent=(int)p;Header();
            });
            var file=await ClientUpdate.Download(release,C.Vault,progress,cancel.Token);
            if(_exiting)return;
            _readyPackage=(release,file);
            // Never replace an editor or interrupt a connection action when
            // the download completes. The title bar keeps the installer handy.
            if(IsVisible&&IsActive&&_operation==null&&_dialog.Visibility!=Visibility.Visible&&_current==Section.Settings)
                ConfirmUpdate(release,file);
            else Notify("新版已就绪，点击标题栏可安装。");
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){Notify("更新下载已取消");}
        catch(OperationCanceledException){Notify("更新下载超时，请检查网络后重试。",true);}
        catch(Exception e){Report(e);}
        finally { _download=null;if(!_exiting)Header(); }
    }

    void ConfirmUpdate(ClientRelease release,string file)
    {
        if(_operation!=null||_exiting)return;
        var message=C.Connected?"重启时会短暂断开，随后尝试重新连接。":"重启后将继续保持断开。";
        Modal("新版已就绪",P("OneClash "+release.Version+" 已通过签名和文件校验。订阅、规则和设置将保留。"+message,14,"Sub"),
            ()=>Run(async token=>
            {
                try { await ClientUpdate.Prepare(file,release,C.Connected,token); }
                catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException)
                {
                    _readyPackage=null;Header();Dismiss();
                    throw new UserError("安装包已被移动，请重新检查软件更新。");
                }
                Quit();
            },"正在检查安装包，请稍候"),"安装并重启",490,
            leftFooter:Btn("打开下载目录",()=>OpenPath(Path.GetDirectoryName(file)!),"folder","ghost",36,6));
    }
}
