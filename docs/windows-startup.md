# Windows 双击后没有窗口

先在“设置 → 系统 → 系统信息”查看系统类型。Intel 和 AMD 的 64 位处理器选 x64，骁龙等 ARM 处理器选 ARM64。Windows 11 上两种处理器都有。

## 直接试用兼容版

[下载 x64 兼容版](https://github.com/GuyueHermit/OneClash/releases/download/v1.2.4/OneClash-1.2.4-win-x64-compat.zip) · [下载 ARM64 兼容版](https://github.com/GuyueHermit/OneClash/releases/download/v1.2.4/OneClash-1.2.4-win-arm64-compat.zip)

1. 如果已有 OneClash 正在运行，先从托盘退出。退出会断开连接。仅在准备切换版本时执行这一步。
2. 右键 ZIP，选 **全部解压**，目标选一个新的本地文件夹。保留整个目录，双击里面的 `OneClash.exe`。x64 版旁边有 5 个 DLL，ARM64 版有 4 个。
3. 两版都包含 .NET 10 桌面运行时。兼容版从程序目录加载窗口组件，采用软件绘制。配置、订阅和虚拟网卡服务沿用原有数据。若原先开启了开机自启，在“设置 → 常规”确认启动项指向当前版本。

兼容版适合临时目录不可用或显示驱动导致的窗口初始化问题。它也遵守 Windows 应用控制。OneClash 的 EXE 尚无 Authenticode 发布者签名。应用内更新使用独立的签名清单，不能替代 Windows 发布者签名。如果系统提示阻止，请保留安全设置，核对文件来源并咨询设备管理员。

## 查明失败位置

[下载启动检查工具](https://github.com/GuyueHermit/OneClash/releases/download/v1.2.4/OneClash-Check.cmd) · [查看工具源码](../tools/OneClash-Check.cmd) · [核对发布文件 SHA-256](https://github.com/GuyueHermit/OneClash/releases/download/v1.2.4/SHA256SUMS.txt)

将检查工具与原来下载的 EXE 放在同一目录。在确认工具来源和校验值后双击检查工具。它使用 Windows 自带的 PowerShell，只读检查文件、目录和近期本地事件。它不启动待检查的程序、不读取订阅、不请求管理员权限，也不会上传报告。发布版内含 1.2.3 的 x64 独立版和本次三个单文件 EXE 的哈希值。下载器改了文件名时请手动核对。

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

仅在文件来源和哈希已核对，系统没有提示阻止时使用。打开兼容版所在目录的 PowerShell，以下命令只验证窗口，不连接 VPN，也不读写现有配置。独立版请把文件名改成实际下载的 EXE。

```powershell
$p = Start-Process -FilePath '.\OneClash.exe' -ArgumentList '--check-startup' -WindowStyle Hidden -Wait -PassThru
'0x{0:X8}' -f $p.ExitCode
```

`--check-startup` 从 1.2.4 起可用。它会在屏幕外创建并绘制首页，然后自动退出。`0x00000000` 表示通过，`0x0000001C` 表示窗口检查失败。另有 `--check-engine` 适用于 1.2.3 和 1.2.4，启动一次隔离的 Mihomo 自检进程，`0x00000016` 表示内核自检失败。

1.2.3 的 `OneClash-1.2.3-win-x64-standalone.exe` 应为 104,945,542 字节，SHA-256 为 `652e8c3585d45c27547fdac470e39e6e6b643c02aff91a49582da0e820899a8b`。在 Windows 11 的隔离测试中，当 `%TEMP%\.net` 被普通文件占用，或临时路径过长时，此包曾分别返回 `0x800080A0`、`0x8000809F`。这些错误发生在窗口创建前。其他机器需要依据实际退出码和日志定位。

如需反馈，提供系统版本号、处理器类型、下载文件名、检查结果和错误码即可。请勿发送原始事件日志、订阅链接或个人目录截图。

[微软单文件部署说明](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file) · [Windows 应用控制事件](https://learn.microsoft.com/en-us/windows/security/application-security/application-control/app-control-for-business/operations/event-id-explanations) · [AppLocker 事件](https://learn.microsoft.com/en-us/windows/security/application-security/application-control/app-control-for-business/applocker/using-event-viewer-with-applocker)
