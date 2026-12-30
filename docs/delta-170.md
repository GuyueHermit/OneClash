# OneClash 1.7.1 改动与验证

[下载 1.7.1](https://github.com/GuyueHermit/OneClash/releases/tag/v1.7.1) · [节点页](nodes.png) · [测速说明](measurements.md) · [发布验证](#发布验证)

以 [1.7.0 的发布提交 d2d2630b](https://github.com/GuyueHermit/OneClash/tree/d2d2630bacd89cd5efc12b38227b1c0992a163fe) 为起点。下面的编号对应这轮增量复查，与[上一轮 82 项](audit-160.md)独立。每项先在修改对应逻辑前运行失败用例，再用修复后的程序复测。旧行为只描述本次测试条件下的结果，不能据此确定问题最早出现在哪一版。

## 优先修复

### W01 · Windows 规则目标

重开已保存的规则后，搜索框留空按回车，再保存并读回，原来的 Static-1000 变成 DIRECT。现在没有输入也没有主动移动时保留原目标。搜索后只提交可见的高亮项，无匹配不改变目标。第一次 Esc 收起列表，选中目标仍需按保存才会写盘。

[CheckEditors](../tests/AuditViews.cs) 覆盖 40 与 41 项分界、首尾页、1000 节点读回、空白、无匹配、上下键、翻页和输入法组合事件。WPF 事件测试未接入实体中文输入法。改动见 [Rules.cs](../src/UI/Rules.cs)、[Shortcuts.cs](../src/UI/Shortcuts.cs) 和 [Interactions.cs](../src/UI/Interactions.cs)。

### A01 · Android 连接时沿用测速中的订阅

两个版本都叫 Sample，A 走回环端口 18902，待生效的 B 走 18901。修复前，提前放行授权连接 A，结束回调、测完才授权或服务排队后会连接 B。现在点连接时就确定订阅版本。上述四种时序以及延后打开快捷开关授权页都连接 A，存储中 B 仍待生效。主动取消后旧回调无效，原配置被替换需重新确认。没有测速任务的正常启动仍会尝试应用 B。

[PendingStartChecks](../tests/mobile/PendingStartChecks.java) 通过已获授权的测试应用、受控授权回调、实际 TileConnect 页面与 VpnService 核对出口。另用正式包实测系统快捷开关，见下文。未在厂商控制中心复测。改动见 [OneClash.java](../android/src/app/oneclash/OneClash.java)、[Tunnel.java](../android/src/app/oneclash/Tunnel.java)、[QuickTile.java](../android/src/app/oneclash/QuickTile.java) 与 [TileConnect.java](../android/src/app/oneclash/TileConnect.java)。

### A02 · Android 历史报告重测

保留订阅地址、节点名和协议，只替换超时节点的服务器。修复前，从历史报告确认重测后，替代出口收到 1 次请求。现在收到 0 次。混合报告中跳过 1 个已改变的节点，保留 1 个可核对节点，确认新预算前没有传输，确认后只重测保留项。所有候选都失效时可以重新选择。

[RetryChecks](../tests/mobile/RetryChecks.java) 包括实际超时、HTTP 失败、换协议、仅改标题、模拟网络变化及确认期间再次更新。静态节点按原声明和解析设置核对，跨版本无法核实的链式节点要求重选。身份信息只用于当前进程，不能保证同一域名背后的物理服务器不变。改动见 [Config.java](../android/src/app/oneclash/Config.java)、[MeasurementScope.java](../android/src/app/oneclash/MeasurementScope.java)、[Benchmark.java](../android/src/app/oneclash/Benchmark.java) 和 [Dialogs.java](../android/src/app/oneclash/Dialogs.java)。

## 状态和操作

### W02 · Windows 延迟时效

修复前，16 分钟前的 20 ms 仍排在刚测的 80 ms 前面。现在首页、节点行和排序共用时效判断。14 分 59 秒时结果有效，满 15 分钟后历史值排到有效值之后。切网、离线和时钟回拨也会使旧读数失效。测速期间及按住鼠标时保持行序。

[CheckNodeNavigation](../tests/NodeInteraction.cs) 使用受控时钟，另测只重测一个节点和停留在页面上切换网络。未修改系统时间或切换实体网卡。改动见 [Client.Latency.cs](../src/Engine/Client.Latency.cs)、[Client.Runtime.cs](../src/Engine/Client.Runtime.cs)、[Client.TestRun.cs](../src/Engine/Client.TestRun.cs)、[Nodes.cs](../src/UI/Nodes.cs)、[NodeNavigation.cs](../src/UI/NodeNavigation.cs) 和 [Ui.cs](../src/UI/Ui.cs)。

### W03 · Windows 测速报告

修复前，超时、HTTP 错误或预算不足时可能显示未完成 0 项，重测名单却有 1 项，部分窗口里按钮还不可见。现在报告分列完成、失败、预算跳过和未执行。短样本计入完成。重测页列出目标、预算跳过项与预计用量，确认前没有请求，确认后只访问列出的两个出口。历史报告保留查看功能。

[CheckReportViews](../tests/ReportViews.cs) 和 [CheckBenchmarks](../tests/Benchmark.cs) 另测网页响应、取消、来源变化，以及上次有效报告与最近失败批次相互独立。回环测试只核算正文和请求次数。改动见 [Benchmark.cs](../src/UI/Benchmark.cs)、[Interactions.cs](../src/UI/Interactions.cs)、[Client.Benchmark.cs](../src/Engine/Client.Benchmark.cs)、[Client.Measurements.cs](../src/Engine/Client.Measurements.cs) 和 [DownloadTest.cs](../src/Engine/DownloadTest.cs)。

### W04 · Windows 端口回退

修复前，自动切换的候选端口写入后、启动确认前取消或退出内核，内存和磁盘都留下候选值。现在两种情况下重新读取均为原端口，模拟系统代理恢复，没有成功切换通知。成功时只通知一次，固定端口仍报告冲突。额外锁住恢复文件时会报告实际保存的端口。

[CheckPorts 与 LatePortFailure](../tests/Ports.cs) 运行真实 TCP、UDP、本地内核和隔离加密存储，检查主文件及备份。[CheckEditors](../tests/AuditViews.cs) 检查概览的复制和设置菜单。未写入系统代理或用户数据。改动见 [Client.cs](../src/Engine/Client.cs)、[Client.Runtime.cs](../src/Engine/Client.Runtime.cs)、[Models.cs](../src/Engine/Models.cs)、[Vault.cs](../src/Engine/Vault.cs) 和 [HomeTraffic.cs](../src/UI/HomeTraffic.cs)。

### W05 · Windows 动态节点进度

10 项中已返回 9 项，最后一项很慢。修复前停止时，全动态、全静态、混合三组分别保留 0、9、4 项。现在分批核对来源，三组在前 9 项核验完成后停止都保留 9 项。待核验的结果不参与排名，停止后不发起新请求。切换虚拟网卡前可以看到当前进度，默认继续测速。

[CheckLatencyProgress](../tests/LatencyProgress.cs) 与 [CheckKeyboard](../tests/KeyboardInteraction.cs) 覆盖动态集合、策略组、中途换源、核验时停止和尾项超时。用回环代理和测试服务，未实际切换路由。改动见 [Client.TestRun.cs](../src/Engine/Client.TestRun.cs)、[CoreSession.cs](../src/Engine/CoreSession.cs)、[Nodes.cs](../src/UI/Nodes.cs)、[MainShell.cs](../src/UI/MainShell.cs) 和 [Interactions.cs](../src/UI/Interactions.cs)。

### W06 · Windows 查看新匹配

流量排序下，25 条已有连接后新增 1 条低流量连接。修复前第二次刷新提示消失，也无法定位第二页。现在提示跨刷新保留。点击后定位到仍在的新增连接并短暂高亮，全部结束时会给出反馈。切换筛选或会话后单独追踪，关闭前复核连接身份。

[CheckFlowViews](../tests/FlowViews.cs) 和 [窗口交互测试](../tests/UiBehavior.cs) 覆盖多条新增、流量、时间和进程排序、短命连接、ID 复用和确认期间目标变化。分页与复用使用构造的连接列表，另有实际回环连接。改动见 [Flows.cs](../src/UI/Flows.cs) 和 [MainShell.cs](../src/UI/MainShell.cs)。

### W07 · Windows 编辑草稿

修复前，Esc、× 和取消都会直接清空编辑。现在未修改时直接退出，已修改时可继续编辑或明确放弃。确认框中按 Esc 会回到草稿。保存成功后正常释放。

[CheckEditors](../tests/AuditViews.cs)、[窗口交互](../tests/UiBehavior.cs) 和 [UiStability](../tests/UiStability.cs) 检查正文、名称、规则、比较、校验失败、托盘跳转、光标、选择区和滚动位置。没有模拟进程崩溃后恢复草稿。改动见 [Editor.cs](../src/UI/Editor.cs) 与 [Interactions.cs](../src/UI/Interactions.cs)。

### A03 · Android 导入草稿

修复前，点击弹窗外、返回、关闭或取消都能清空多个标签的草稿。现在检查链接、粘贴、文件和未采用的文件候选。未修改时直接退出，继续编辑时保留文本与选择区。明确放弃后，晚到的读取与校验结果不能重开编辑器。

[DraftChecks](../tests/mobile/DraftChecks.java) 覆盖跨标签、候选文件、读取中、校验中、旋转、返回和弹窗外触摸事件。没有把正文写入长期日志或明文草稿。厂商输入法先收起键盘的行为未实测。改动见 [Dialogs.java](../android/src/app/oneclash/Dialogs.java) 与 [ImportEditor.java](../android/src/app/oneclash/ImportEditor.java)。

## 界面取舍

- 保留彩铅立绘、三态头像和现有字体分工。圆体用于标题及固定标签，正文、数字和节点名仍使用系统字形。
- Windows 批量延迟按钮显示当前筛选的可测数量。单行操作用悬停和键盘焦点提示用途。上次自动切换端口只在概览的端口菜单里显示，也可从这里复制地址或更改固定端口。
- 草稿保护覆盖正常退出编辑和已支持的页面恢复，不增加长期明文副本。订阅版本变化后无法核实的重测目标需要重新选择。

## 发布验证

各套件有重叠，不累计成一个总数。所有订阅、代理端点和流量均为测试用途。各专项另跑了 56 项编辑器、46 项节点与报告、23 项活动连接和 8 项延迟进度检查。

| 范围 | 运行结果 | 实测环境和限制 |
| --- | --- | --- |
| Windows 核心与界面 | 637 项常规、298 项交错、396 项 WPF、2 项上游检查通过。另跑 36 项键盘检查和 24 组逻辑尺寸与位图 DPI 组合 | Windows x64、真实 Mihomo 和命名管道。系统代理写入与 TUN 网卡使用替身。未改系统代理、安装服务或接管宿主机路由。未实测跨屏 DPI 切换和 Windows 屏幕阅读器 |
| Windows 窗口持续运行 | 300 秒内 50 轮切页和编辑、300 次采样。7 个监听器、2 个计时器保持稳定，结束时未保留旧视图，关闭后解除订阅并停止计时器 | 隔离窗口和本地内核 |
| Windows 安装 | x64 安装、快捷方式、移动安装包、使用中保护、拒绝降级、失败回滚、升级与卸载通过。ARM64 核对 PE 架构、运行库与安装包 | x64 在独立安装目录运行，ARM64 只作交叉构建，未在 ARM 电脑上运行。EXE 未做 Authenticode 签名 |
| Android 功能与布局 | 141 项常规检查通过，另跑回归、界面、立绘、系统返回和性能场景。13 种宽度从 320 到 1024 dp，字号为 1、1.3、1.5、2 倍，共 52 组布局与可访问性检查 | AOSP API 36 x86_64 模拟器。可访问性检查覆盖控件与布局，未用 TalkBack 人工听读。未测试小米等厂商系统、ARM 真机、实体折叠屏、Wi-Fi 与蜂窝切换、锁屏后恢复或厂商省电策略 |
| Android 持续运行 | 前台 VPN 运行 10 分钟，50 轮页面和编辑操作，596 次采样，结束时未保留旧视图 | 测试版应用和回环出口，未接入真实订阅 |
| Android 安装 | 通用、ARM64、ARMv7 和 x86_64 四个 APK 通过对齐和证书检查，保留正式签名。实际安装 x86_64 和通用包 | ARMv7 和 ARM64 仅验证构建与文件。升级、授权和软键盘使用另一台独立的 AOSP API 36 模拟器 |

### 连接与测速的顺序

[Windows 54 组](../tests/Overlap.cs) 和 [Android 18 组](../tests/mobile/MobileOverlap.java) 均通过。覆盖延迟、下载、综合测速，先测或先连，准备、执行和完成回调三个介入点。Android 另跑 8 项连接请求检查。结果只适用于受控出口，不能推断真实网络一定不断流。

- Windows 在连接未就绪时拒绝过早的测速请求。用户可等就绪后再点。先发起离线测速时，系统代理与本地端口可并行启动，虚拟网卡仍要先确认。
- Android 底层可在等待授权或启动服务时接受测速。用正式包打开系统 VPN 授权窗口后，焦点和当前可访问性窗口都属于系统，点击背景「节点」的位置不能进入测速。取消后回到未连接。系统快捷开关拒绝一次、再次申请授权、连接、断开均通过。
- 使用 AOSP 软键盘，在正式包的添加订阅弹窗输入测试标题。首次返回只收键盘，第二次返回才询问是否放弃。点弹窗外或关闭也会询问，继续编辑后标题仍在，明确放弃后回到订阅列表。

### 持续请求

两端各运行 300 秒、发出 300 次带编号的测试请求。两组均没有意外直连、请求去向错误或遗留子进程。数据仅反映本次回环测试。

- [Windows](../tests/Soak.cs) 使用本地端口。出口 A 收到 20 次，B 收到 250 次，预期阻断 30 次。注入 10 次更新失败和 2 次内核异常退出。下载账本和观测值均为 4,205,732 字节。
- [Android](../tests/mobile/MobileSoak.java) 前台 152 次、后台 148 次，其中 1 次比计划晚发超过 1 秒。出口 A 收到 20 次，B 收到 250 次，预期阻断 30 次。注入 10 次更新失败和 2 次内核异常退出。强制中止造成下载账本与原始观测相差 1,049,137 字节，差值来自最后一个采样区间。正常切换完成后的未结算差为 0。

### 升级兼容

- [Windows 升级验证](../tools/Test-ProfileUpgrade.ps1) 分别从 1.5.0、1.6.0 和 1.7.0 标签构建原版应用程序集，使用各版对应内核和独立加密数据。升级至 1.7.1 后保留订阅、深色主题、规则、端口、手选节点、收藏与累计用量。1.7.0 已选择的固定端口和系统字体保留，更早版本沿用默认值。各版本管道服务都能在回环测试中从 B 切换到 A。
- 三个旧版 Windows 更新器分别验证了 x64 与 ARM64 安装包。[Android 更新器验证](../tools/Test-AndroidUpgrade.ps1) 使用 1.7.0 正式版 x86_64 和通用 APK 内的原始代码，分别读取新签名清单并核对 1.7.1 x86_64 包名、长度与 SHA-256。
- 在空白模拟器安装 1.7.0 正式包，导入两个回环节点，手选并收藏 Beta，添加指向 DIRECT 的个人域名后缀规则。覆盖安装 1.7.1 x86_64，再用同版通用包覆盖。两次核对设备中的 APK 摘要、版本码 1007001 和首次安装时间，通过正式界面确认深色主题、配置名、节点数、选择、收藏和规则均保留。

### 复测入口

- Windows 运行 [Build.ps1](../tools/Build.ps1) 的 `-BootstrapSdk -FullCheck -Arm64`，再按需给测试程序传入 `--editors`、`--nodes`、`--flow-view`、`--latency`、`--keyboard`、`--audit`、`--benchmark`、`--ui-soak 300` 或 `--soak 300`。
- Android 在一次性模拟器上分别运行 [Test-Android.ps1](../tools/Test-Android.ps1) 的常规、`-Regression`、`-Overlap` 和 `-SoakSeconds 300`。用 [Test-AndroidUi.ps1](../tools/Test-AndroidUi.ps1) 的 `-Suite Check` 运行含重测与草稿的界面检查，`Retry`、`Drafts` 可单独复测。另有 `Back`、`Artwork`、`Matrix`、`Perf` 和 `Stability`。
