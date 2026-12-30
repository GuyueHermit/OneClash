using static OneClash.UI.Ui;

namespace OneClash.UI;

internal sealed partial class MainShell
{
    CancellationTokenSource? _download;
    Task? _downloadTask;
    int _downloadPercent;
    TextBlock? _downloadStatus;
    (ClientRelease Release,string File)? _readyPackage;
    ClientRelease? _offer;
    CancellationTokenSource? _recovery;

    bool CanPromptUpdate=>!Covered&&!_exiting&&IsVisible&&IsActive&&_operation==null&&
        _dialog.Visibility!=Visibility.Visible&&_current==Section.Settings;

    async Task RecoverUpdate()
    {
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _recovery=cancel;
        try
        {
            var cached=await Task.Run(()=>ClientUpdate.FindPending(C.Vault,cancel.Token),cancel.Token);
            if(_exiting||cancel.IsCancellationRequested||cached==null||_readyPackage!=null)return;
            _readyPackage=cached;
            Header();
        }
        catch(OperationCanceledException){}
        catch(Exception e) when(e is not OutOfMemoryException)
        {if(!_exiting)C.Log.Add("无法恢复本地更新，可在设置中重新检查。","warning");}
        finally{_recovery=null;}
    }

    FrameworkElement? DownloadIndicator()
    {
        _downloadStatus=null;
        _feedbackTick?.Invoke();
        if(_download is { } download)
        {
            bool checking=_downloadPercent<0;
            _downloadStatus=T(download.IsCancellationRequested?"正在取消":checking?"检查中  ×":$"下载中 {_downloadPercent}%  ×",13,"Accent",true);
            var label=HStack(Icon("download",17,"Accent"),_downloadStatus.M(left:7)).At(Horizontal.Center);
            var stop=Identify(Click(Painted(label,"soft",Pad(10)),()=>
            {
                if(download==_download&&!download.IsCancellationRequested){download.Cancel();Header();}
            },height:34,tip:checking?"取消检查更新":"取消下载更新"),"update.cancel");
            stop.Width=checking?112:148;
            Available(stop,!download.IsCancellationRequested,"正在取消");
            return stop.M(right:7);
        }
        if(_offer is {} release)
            return Btn("发现新版",()=>ShowUpdate(release),"download","soft",31,11).M(right:7);
        if(_readyPackage is {} package)
            return Btn("新版已就绪",()=>ConfirmUpdate(package.Release,package.File),"download","soft",31,11).M(right:7);
        return null;
    }

    void UpdateError(Exception e,IssueSource source)
    {
        if(_exiting)return;
        string message=Journal.Friendly(e);
        C.Log.Add(message,"error");
        KeepIssue(message,source);
    }
    void CheckClientUpdates()=>BeginUpdateCheck(ClientUpdate.Latest);

    internal Task BeginUpdateCheck(Func<CancellationToken,Task<ClientRelease>> fetch)
    {
        if(_exiting)return Task.CompletedTask;
        if(_download!=null)
        {
            Notify(_downloadPercent<0?"正在检查更新，可在标题栏取消":"正在后台下载，可在标题栏查看进度或取消");
            return _downloadTask??Task.CompletedTask;
        }
        return _downloadTask=CheckRelease(fetch);
    }

    async Task CheckRelease(Func<CancellationToken,Task<ClientRelease>> fetch)
    {
        // Do not hold the connection/UI operation lock during network I/O.
        using var cancel=new CancellationTokenSource();
        _download=cancel;_downloadPercent=-1;Header();
        try
        {
            var release=await fetch(cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if(_exiting)return;
            Resolve(IssueSource.UpdateCheck);
            _offer=null;
            if(!release.Newer)
            {
                Notify(release.Version==ProductInfo.Version?"OneClash "+ProductInfo.Version+" 已是最新版本":
                    "本机版本 "+ProductInfo.Version+" 高于发布页的 "+release.Version+"，已保留当前版本。");
                return;
            }
            if(_readyPackage is {} cached&&cached.Release.Envelope.SequenceEqual(release.Envelope)&&File.Exists(cached.File))
            {
                if(CanPromptUpdate)ConfirmUpdate(cached.Release,cached.File);
                else Notify("新版已就绪，点击标题栏可安装。");
            }
            else if(CanPromptUpdate)ShowUpdate(release);
            else
            {
                _offer=release;
                Notify("发现 OneClash "+release.Version+"，点击标题栏可查看。");
            }
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){Notify("已取消检查更新");}
        catch(OperationCanceledException){KeepIssue("检查更新超时，请检查网络后重试。",IssueSource.UpdateCheck);}
        catch(Exception e){UpdateError(e,IssueSource.UpdateCheck);}
        finally{_download=null;if(!_exiting)Header();}
    }

    internal void ShowUpdate(ClientRelease release)
    {
        if(_operation!=null||_exiting||_dialog.Visibility==Visibility.Visible)return;
        _offer=null;Header();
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
        _download=cancel;_downloadPercent=0;Header();
        try
        {
            var progress=new Progress<double>(p=>
            {
                if(_download!=cancel||_exiting)return;
                _downloadPercent=(int)p;
                if(!cancel.IsCancellationRequested&&_downloadStatus!=null)
                    _downloadStatus.Text=$"下载中 {_downloadPercent}%  ×";
            });
            var file=await ClientUpdate.Download(release,C.Vault,progress,cancel.Token);
            if(_exiting)return;
            Resolve(IssueSource.Download);
            _readyPackage=(release,file);
            // Never replace an editor or interrupt a connection action when
            // the download completes. The title bar keeps the installer handy.
            if(CanPromptUpdate)
                ConfirmUpdate(release,file);
            else Notify("新版已就绪，点击标题栏可安装。");
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){Notify("更新下载已取消");}
        catch(OperationCanceledException){KeepIssue("更新下载超时，请检查网络后重试。",IssueSource.Download);}
        catch(Exception e){UpdateError(e,IssueSource.Download);}
        finally
        {
            // A cancelled transfer can be retried from the existing verified
            // offer without forcing another metadata request.
            if(_readyPackage?.Release!=release)_offer=release;
            _download=null;if(!_exiting)Header();
        }
    }

    void ConfirmUpdate(ClientRelease release,string file)
    {
        if(_operation!=null||_exiting||_dialog.Visibility==Visibility.Visible)return;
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
                catch(UserError)
                {
                    // A file can be replaced after verification. The next
                    // check must revalidate or fetch a fresh copy.
                    _readyPackage=null;Header();Dismiss();throw;
                }
                Quit();
            },"正在检查安装包，请稍候"),"安装并重启",490,
            leftFooter:Btn("打开下载目录",()=>OpenPath(Path.GetDirectoryName(file)!),"folder","ghost",36,6));
    }
}
