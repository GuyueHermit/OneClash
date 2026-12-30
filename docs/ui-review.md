# OneClash 原生界面验收

## 版本与复现

工作区起点是干净的 `dev/oneclash-1.5.0`，与 `main`、`v1.5.0` 和 `release/v1.5.0` 指向同一个提交 `786cfc86`。本轮在本地 `dev/oneclash-ui` 分批提交。没有修改版本号、签名、应用 ID 或用户配置。

Windows x64 上使用 PowerShell 7 和项目固定的 .NET 10 SDK。运行 `tools/Build.ps1 -BootstrapSdk -Test`，功能 543 项、WPF 117 项通过。另跑 `--ui --load` 得到包含负载的 118 项，`--upstream` 2 项通过。首次拉取 Go 依赖时下载中断，重试成功。测试替换系统代理写入，使用回环上游和模拟网卡服务。

Android 使用新建 AOSP x86_64 API 36 模拟器，独立 ADB 服务与测试包 `app.oneclash.sandbox`。先跑 `tools/Test-Android.ps1 -Serial <测试模拟器> -BootstrapSdk -Regression`，再去掉 `-Regression` 跑常规检查。补充 83 项、常规 139 项通过。VPN 只在这台可丢弃的模拟器内启用。

两端读取 [同一份虚构目录](../tests/mobile/UiScenario.json)。Windows 用只读会话绘制系统代理已连接场景。Android 前后对照取未连接的本地目录，另用仅含回环地址的配置检查连接。系统栏、构建号和更新时间由环境决定。演示中的延迟、连接数和流量不代表网络表现。

- Windows 构建测试项目后运行 `OneClash.Tests.exe --ui-samples <独立输出目录> --perf`。使用 WPF 原生控件渲染，默认 1140 × 744 DIP，100% 为同尺寸像素。另测 890 × 605、1440 × 910 和宽 981 / 982 / 983 DIP 的 125% / 150% / 200% 离屏位图。托盘单独按 200% 输出。
- Android 使用上述测试 APK。仅在已经核实的空白模拟器上，以 `adb -s <测试模拟器> shell am start -S -n app.oneclash.sandbox/app.oneclash.UiSamples --es scene home` 启动真实 MainActivity，等日志 `OneClashUI` 的 READY 后用 `exec-out screencap -p` 留图。场景包括 home、nodes、reject、held、empty、import-error、settings、dark、large、observe、perf。手机 360 × 800、小屏 320 × 640、平板 1024 × 700、断点 759 / 760 × 600，均为 dp，320 dpi。测试入口、场景文件和虚构数据不进入正式应用。

### 旧版复现

| 场景 | 实际观察 |
|---|---|
| 主组手选 REJECT，视频组缺少原节点 | [Windows](ui/before/reject.png) 和 [Android](ui/before/android-reject.png) 均将主组误标失效 |
| Windows 已连接后手动新增 | 表单以 `!edit` 初始化启用选项，网页入口另行判断当前连接 |
| 无效链接及切换标签 | [桌面提示脱离表单](ui/before/import-error.png)，[手机提示覆盖说明](ui/before/android-import-error.png)。手机 observe 在切回链接时长度为 0，切页后筛选为空 |
| 节点页回填进度 | Windows 测试夹具触发一次进度，之前选中的控件已脱离树 |
| Android 16 三键返回 | 从节点页按系统返回键，前台变为测试启动页 UiSamples，未回概览 |
| 横屏增加 1 dp | [759](ui/before/android-759.png) 正文 727 dp、双栏，[760](ui/before/android-760.png) 正文 520 dp、单栏 |

### 性能口径

同机使用 1,000 个节点、10,000 条订阅规则，在输入之间持续记入虚构日志。每项预热 4 次后取 30 次，从提交最终文本至 WPF 完成布局与 1 倍位图渲染，或 Android 绘制回调后主线程再次处理消息。按升序第 15 / 29 个值报告 P50 / P95，单位毫秒。两种渲染端点只用于各平台自身的前后对比。

| 基线 | 节点 | 规则 | 日志 |
|---|---|---|---|
| Windows 1140 × 744 | 81.37 / 147.61 | 47.90 / 106.91 | 58.69 / 120.05 |
| Android 360 × 800 | 16.60 / 26.37 | 16.45 / 19.16 | 无独立日志筛选框 |

表内为无并行构建的结果。另一次 Windows 并行构建时节点 P95 为 153.28 ms。每 10 次记录一次切页和弹窗销毁后的弱引用及可见树，直至 50 次。Windows 存活编辑器始终为 1，视图 339，Android 为 0 和 91。

## 原有入口清单

| 功能 | Windows 1.5.0 | Android 1.5.0 |
|---|---|---|
| 开关与恢复 | 概览电源、托盘、全局 Alt+V、网络诊断 | 电源、VPN 通知、快捷磁贴、设置内恢复 |
| 节点、模式、接入 | 概览、代理节点、托盘、快捷操作 | 概览、节点，接入由 Android VPN 管理 |
| 测试与历史 | 节点页批量、综合、下载、上次结果 | 节点页批量、综合、单项下载、查看结果 |
| 配置 | 订阅管理、拖入文件、网页、快捷操作 | 订阅、文件选择、网页 |
| 明细 | 连接、规则、日志、概览的流量统计 | 概览及模式卡的活动连接、规则、流量统计 |
| 偏好和维护 | 设置、标题栏主题、软件和内核、服务、快捷键 | 设置、标题栏主题、软件更新、诊断 |
| 窗口与退出 | 托盘左键恢复、右键菜单、退出 | 系统返回、后台 VPN 及系统常开 |

Windows 仅连接切换默认绑定 Alt+V。其余命令按用户的快捷键表执行，保留自定义、已禁用与冲突检查。
