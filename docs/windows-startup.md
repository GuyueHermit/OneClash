# Windows 双击后没有窗口

先在“设置 → 系统 → 系统信息”查看系统类型。Intel 和 AMD 的 64 位处理器选 x64，骁龙等 ARM 处理器选 ARM64。Windows 11 上两种处理器都有。

## 从旧版迁移

[下载 x64 离线安装包](https://github.com/GuyueHermit/OneClash/releases/download/v1.6.0/OneClash-1.6.0-win-x64-setup.exe) · [下载 ARM64 离线安装包](https://github.com/GuyueHermit/OneClash/releases/download/v1.6.0/OneClash-1.6.0-win-arm64-setup.exe)

1. 下载并核对对应安装包。若旧版正在运行，请在准备切换时从托盘**退出**。退出会暂时断开代理，直接关闭窗口通常只会收起到托盘。
2. 双击安装包，完成后从开始菜单打开。安装程序为当前 Windows 账户安装应用、.NET 10 桌面运行库及服务组件。无需另装运行库。单独使用虚拟网卡且尚未安装相应服务时，首次连接会请求授权。
3. 应用目录是 `%LOCALAPPDATA%\Programs\OneClash\app`。现在可以移动或删除下载的安装包。请保留整个应用目录，通过快捷方式打开。旧版下载文件不会被安装程序删除。
4. 订阅、规则和设置位于单独的数据目录，已开启的标准开机启动项会切换到安装目录，原有静默选项保留。自定义的启动命令请在「设置 → 常用」核对，1.5.0 对应「设置 → 常规」。

旧版 1.2.3 和 1.2.4 的单文件程序如果在运行期间被移动，检查更新时可能因为缺少延迟加载的 `System.Formats.Asn1` 组件而提示“无法验证 OneClash 更新信息”。直接安装新版即可。此问题与网络连接错误、清单签名不匹配分别处理。

安装程序会先验证内核、更新组件、服务文件和窗口，再切换程序目录。Windows 客户端和安装包尚无 Authenticode 发布者签名。应用内更新使用独立签名清单。如果系统提示阻止，请保留安全设置，核对文件来源并咨询设备管理员。

## 查明失败位置

[下载启动检查工具](https://github.com/GuyueHermit/OneClash/releases/download/v1.6.0/OneClash-Check.cmd) · [查看工具源码](../tools/OneClash-Check.cmd) · [核对发布文件 SHA-256](https://github.com/GuyueHermit/OneClash/releases/download/v1.6.0/SHA256SUMS.txt)

将检查工具与原来下载的 EXE 放在同一目录。在确认工具来源和校验值后双击检查工具。它使用 Windows 自带的 PowerShell，只读检查文件、目录和近期本地事件。它不启动待检查的程序、不读取订阅、不请求管理员权限，也不会上传报告。发布版内含 1.2.3 的 x64 独立版和本次 Windows 安装包的哈希值。下载器改了文件名时请手动核对。

| 观察到的结果 | 建议 |
| --- | --- |
| 文件不匹配 | 不运行该文件。从官方发布页重新下载并核对 SHA-256 |
| 应用控制 3077 或 AppLocker 8004 | 匹配的 EXE 或组件被阻止。记录时间和事件编号，向设备管理员确认策略 |
| 3076 或 8003 | 审核记录，单凭它不能判断程序被阻止 |
| 应用程序 1000、1002 或 .NET 1026 | 检查对应时间的应用错误、无响应或 .NET 异常，记录错误码 |
| 无法读取此日志 | 当前权限或系统版本不提供该日志。空白保护历史也不能排除其他拦截 |
| 有同名进程 | 先看托盘，再双击一次。托盘无响应时请先保存工作，避免强制终止正在代理的进程 |

如果工具本身无法打开，可按 `Win + R` 输入 `eventvwr.msc`。按双击时间和实际文件名核对下面的记录，无需导出整个日志。

- “应用程序和服务日志 → Microsoft → Windows → CodeIntegrity → Operational”
- “应用程序和服务日志 → Microsoft → Windows → AppLocker → EXE and DLL”
- “Windows 日志 → 应用程序”

从 1.2.4 起，主窗口遇到可捕获的启动错误时会显示阶段和错误码。如果目录可写，最近一次主实例启动摘要保存在 `%LOCALAPPDATA%\OneClash\startup.log`。它不包含命令行、用户名、节点或订阅内容。请核对时间，日志使用 UTC。Windows 无法启动宿主或 .NET 进入应用代码前发生错误时，可能没有新记录。

## 本地自检

仅在文件来源和哈希已核对，系统没有提示阻止时使用。打开 PowerShell，以下命令只验证安装后的窗口，不连接 VPN，也不读写现有配置。

```powershell
$p = Start-Process -FilePath "$env:LOCALAPPDATA\Programs\OneClash\app\OneClash.exe" -ArgumentList '--check-startup' -WindowStyle Hidden -Wait -PassThru
'0x{0:X8}' -f $p.ExitCode
```

`--check-startup` 从 1.2.4 起可用。它会在屏幕外创建并绘制首页，然后自动退出。`0x00000000` 表示通过，`0x0000001C` 表示窗口检查失败。另有 `--check-engine` 适用于 1.2.3 起的客户端，启动一次隔离的 Mihomo 自检进程，`0x00000016` 表示内核自检失败。

1.2.3 的 `OneClash-1.2.3-win-x64-standalone.exe` 应为 104,945,542 字节，SHA-256 为 `652e8c3585d45c27547fdac470e39e6e6b643c02aff91a49582da0e820899a8b`。在 Windows 11 的隔离测试中，当 `%TEMP%\.net` 被普通文件占用，或临时路径过长时，此包曾分别返回 `0x800080A0`、`0x8000809F`。这些错误发生在窗口创建前。其他机器需要依据实际退出码和日志定位。

如需反馈，提供系统版本号、处理器类型、下载文件名、检查结果和错误码即可。请勿发送原始事件日志、订阅链接或个人目录截图。

[微软单文件部署说明](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file) · [Windows 应用控制事件](https://learn.microsoft.com/en-us/windows/security/application-security/application-control/app-control-for-business/operations/event-id-explanations) · [AppLocker 事件](https://learn.microsoft.com/en-us/windows/security/application-security/application-control/app-control-for-business/applocker/using-event-viewer-with-applocker)
