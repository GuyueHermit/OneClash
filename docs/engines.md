# OneClash 2.0.0 开发验收

**结论　未达到正式发布条件。** 本轮保留 [1.8.2 稳定版](https://github.com/GuyueHermit/OneClash/releases/tag/v1.8.2) 和原有恢复路径。起点为 `ebc9be880d99c25c87a9cf23e0d48b67b9e90265`，Windows 运行时代码截至 `4e9a3c7`，Android 截至 `b35e3e2`。OneVPN 仅读取公开格式，未改动其仓库、服务器、凭据或订阅。

## 能用到哪一步

下表以本轮可重复验证的范围为准。「受限」后的条件不能推广到其他模式。Windows 实测硬件为 x64。ARM64 只做交叉构建和静态扫描，未在 ARM64 运行。

|引擎|Windows 系统代理|本机端口|TUN 服务|管理员直启 TUN|Android|
|---|---|---|---|---|---|
|Mihomo|未验证真实系统写入|实测通过，原版静态 TCP|受限，随附 Route4 隔离管道|未验证，保留随附版|受限，主包仍含 Route4，未验 VPN|
|Concord|未验证真实系统写入|实测通过，静态 TCP|受限，已阻止|受限，已阻止|未完成 JNI 和独立 APK|
|sing-box|未验证真实系统写入|实测通过，有限 JSON 映射|受限，已阻止|受限，已阻止|未完成 libbox AAR 和独立 APK|
|Xray|未验证真实系统写入|实测通过，有限 JSON 映射|受限，已阻止|受限，已阻止|受限，独立开发 APK 已构建，未验 VPN|

### 操作与恢复

在「设置 → 维护与关于 → 内核管理」中选择全局默认或仅此订阅。可检查上游、导入本架构且摘要匹配的 ZIP、安装指定版本、查看当前订阅差异并确认切换。Concord 需要同目录的 SHA256SUMS，Xray 需要同名 .dgst。安装本身不会切换。按订阅分别保留手选，切换会断开旧连接。预检拒绝时继续使用原连接。切换版本不会改写订阅原文。

仅在明确同意后直连声明的规则源并缓存。当前支持无自定义请求头的 YAML 和文本规则源。快照跟随订阅 ID、链接及正文，使用 Windows 用户级加密存储。缺失、过期或认证方式不能保留时，请在可联网时主动更新快照。动态代理集合、MRS、复杂 DNS、UDP、局域网共享和虚拟网卡仍需保留随附版。切回时使用「切回随附版」或「回滚」。已设置订阅覆盖的需在该订阅中操作，或断开后选择「跟随全局」。

未确认的官方包或扩展只在普通用户路径管理。受信服务不接收用户目录里的二进制文件。外部扩展需明确授权，见 [v1 协议与最小示例](engine-api/v1/README.md)。仅关联本机 HTTP 或 SOCKS5 可验证并复制端点，解除关联不会终止进程。未授予这些端点节点、升级或 TUN 管理能力。

## 四个引擎的独立结果

[版本与来源](../vendor/engines.json) · [冻结摘要](engine-validation/frozen.json) · [进程、配置与编号](engine-validation/desktop.json) · [包体与安装](engine-validation/packages.json)

普通用户路径支持以下已测 A → B → 重启 → A，升级、回退均换整包，无需重新编译应用。此次只证明测试驱动加载的发布版应用程序库。真实已安装窗口、系统代理和 SYSTEM 服务没有完成 A/B 操作，Windows 独立换核整体仍未通过。

|引擎|A → B|B 的 x64 归档字节|已测能力|尚需处理|
|---|---|---:|---|---|
|Mihomo|v1.19.35 → v1.19.36|24,858,494|官方 YAML、标准 REST、选线、独立测速、两套样例回环|动态集合和服务仍依赖旧保护，需复现 UDP 和双栈行为|
|Concord|v0.1.0+3 → v0.1.1+3|25,091,312|配套 DLL、JSON 校验、告警阻断、标准 REST、选线与回环|旧版通过已锁定摘要识别，缺可靠版本命令。仍需 TUN、选栈与 DNS 行为验证|
|sing-box|v1.14.12 → v1.14.13|31,412,280|生成原生 JSON、check、selector 读回和受控重启|拒绝无等价 DNS 或规则的整份输入。未验无 Clash API 构建和空成功 204 注入|
|Xray|v26.12.22 → v26.12.31|17,187,063|独立 JSON、run -test、出站 tag、无 gRPC 的进程管理|未实现 balancer、原生统计控制和 TUN。当前只统计入口总量|

版本检查从各自官方稳定发布读取元数据，按声明的归档和架构核对伴随文件。上游新发布先在普通用户环境执行预检和行为回归。仅新增兼容内核版本可以单独换包。若启动参数、依赖、控制协议、配置安全边界或 VPN ABI 改变，需同步更新适配器、插件或宿主。禁止按版本号推测功能。

## 订阅验证

[逐节点和切换记录](engine-validation/profiles.json) 来自 [生成器](../tests/ProfileMatrix.cs)。只读对照 [OneVPN v2.7.1 profiles.py](https://github.com/GuyueHermit/OneVPN/blob/v2.7.1/profiles.py)，源 blob 为 `d9b44deb5387eda5b1f7abb78c6d3db36b83614f`。复用已有脱敏 YAML，按组合重建节点、主组、fallback、url-test、内联及本地 HTTP 规则镜像。测试地址、端口、DNS 和认证材料替换为回环或临时测试值。每轮生成新身份，样例摘要仅在该轮内可比。未调用外部转换服务。

|引擎|5 项预检|14 项预检|有独立编号的节点测试|整份订阅|
|---|---:|---:|---:|---|
|Mihomo|5/5|14/14|3|与 Concord 双向 TCP 已转发|
|Concord|5/5|12/14|3|与 Mihomo 双向 TCP 已转发|
|sing-box|1/5|2/14|3|缺 DNS、规则集和自动策略的等价实现|
|Xray|1/5|2/14|3|同上|

76 项中 12 项有回环编号，包括两套样例各自的 VLESS REALITY Vision 和完整样例的 Shadowsocks 2022。30 项只通过预检，34 项受限。单节点 MATCH 测试独立于完整订阅。完整样例以个人端口规则区分代理、直连和拒绝接收端。实测转发 4/24，回切后保持原选线。拒绝路径记录了 HTTP 502 且接收端无请求，仍需独立确认内部原因。不能据此推断完整 Steam 进程、DNS 或 UDP 分流正确。

|编号|状态|证据和缺口|
|---|---|---|
|S01|Windows 部分通过|5 项中保留 2 项，两者实际转发，切回恢复 5 项、收藏和原选择。完整样例未全部互通|
|S02|Windows 部分通过|保留受限项和原因，拒绝手选。键盘、批量、失败重试和 Android 全链路未验|
|S03|部分实现|生成时保留源顺序，过滤不可用成员。未完成全部检测范围、故障顺序和恢复，JSON 目标缺等效自动组|
|S04|Windows 部分通过|0/5、固定项失效与缺失规则快照不接管旧连接。复杂链路、别名与更换认证资料仍待覆盖|
|S05|Windows 部分通过|每份导入一次，预热后阻断两个源。实测路径 HEAD 和 GET 为零，丢失快照保住旧进程，失败刷新保留旧数据，成功刷新维持同一 ID。尚缺其余方向和完整重启矩阵|
|S06|未通过|上述 20 个正向方向未转发。Android 未运行 76 项及 24 条路径。专项入口返回 2|

## 安装、升级和资源

|产物|本地 1.8.2 字节|本轮字节|增量|
|---|---:|---:|---:|
|Windows x64 安装包|90,680,942|90,754,006|73,064|
|Windows ARM64 安装包|81,326,975|81,383,326|56,351|
|Android x86_64 开发包|44,959,129|44,971,481|12,352|

Windows 检查发布目录的文件清单，EXE 仅限客户端、服务及 .NET createdump。两个架构的安装包未签 Authenticode。Android [七份构建记录](engine-validation/android.json) 核对包名、版本码、证书与原生库。四种主包只有 libmihomo.so 和 libbridge.so。主包与 Xray 插件均为独立开发包名，不能覆盖正式安装。Xray 仅有 arm64-v8a 和 x86_64，未覆盖 armeabi-v7a。恢复测试构建沿用旧内核并提高版本码。

|编号|状态|证据和缺口|
|---|---|---|
|D01|部分通过|静态扫描、空目录与随附版转发通过。未在新系统离线安装并观察全部下载请求|
|D02|Windows 部分通过|三次独立空目录安装，各自转发，无隐式切换。多种安装顺序、Android 未验|
|D03|Windows 部分通过|冻结文件、四组版本和重启已验。未实测高权限路径。Android 三份构建未覆盖安装|
|D04|Windows 部分通过|保留在线进程，阻止移除在用包，允许移除其他版本。服务副本未验|
|D05|Windows 部分通过|各自移除、重启、重装、回到随附版，保留原文与偏好。逻辑回收字节分别为 Concord 64,430,690、sing-box 83,763,615、Xray 46,843,124。未测磁盘实际分配块|
|D06|部分通过|拒绝篡改、错序、持续占用、取消和开发身份混入发行目录。未验断电、磁盘不足与所有系统拒绝路径|
|D07|未验证|Android 需实测设置卸载、外部覆盖、绑定死亡和主程序缺失|
|D08|部分通过|1.8.2 隔离数据迁移、包体对照与独立 Xray 构建通过。缺三插件正式更新和已安装升级实测|

## 功能与回归记录

|编号|本轮证据|差异与未完成项|
|---|---|---|
|B1、B2|1.8.2 基线 795 个功能、410 个界面检查。2.0.0 为 799 和 412。另有离线 NRPT 19、DNS 模型 16|原版会话按实际进程、归档、控制器和端口核对。旧会话仍存在|
|X01、X10、T01|8 个官方版本，发布库测试 188 项，50 个编号到 B，错误出口 0|文件摘要一致。未实测同一已安装服务升级|
|X02|冻结后生成随机 ID，15 项覆盖静态检查、真实转发、错序、禁用、升级、回退、重启、删除|仅本机 TCP 扩展。未在已安装窗口逐步点击，未验全部超时和异常输入|
|X03|已验证 HTTP CONNECT、SOCKS5、端口失效和解除后原进程继续运行|端点只提供关联与检测|
|X04、X09、T05|原始订阅、部分兼容、变更前预检和原生运行副本|缺复杂 JSON 原文导入、歧义确认和多格式绑定|
|X05、X11、T02、T03|12/12 普通样例方向，耗时 197–360 ms，平均 262 ms。四目标各验取消、临时端口冲突和候选进程停止，保留旧 PID 和出口|这是本轮单次本地测量。未模拟所有控制器和系统故障|
|X06、T08、W2|180 项隔离服务检查，管道身份、旧服务、恢复、DNS 与端口交接|未安装 SCM 服务，未提权。旧服务未报告的版本标未知，不能推测其真实二进制|
|X07、X08|两种原生启动参数、预检、监听及切换结果见上表|未开放未鉴权的 gRPC。缺失能力按引擎分别处理|
|X12、A1–A4、T10|主包唯一 VpnService，签名权限、精确包查询和 Binder 探测入口。Xray 仅本地入口开发验证代码|未实测跨包调用和 VPN。未交付另外两个插件、跨包 fd 和 UID 防回环。不能宣称 Android 四核可用|
|R1–R3、T04|原 Route4 首包 500/500 到 B，A、意外直连、遗留端口均为零。原版静态手选在监听开放前固定|动态集合的同名来源证明、健康和切换保护仍依赖原路径|
|M1、T06|单独探测进程经 A 进行 HEAD 与 262144 字节限额下载，主进程仍走 B。21 项测速、298 项并发检查|Route2 旧综合测速与历史归属仍待全量迁移|
|M2、T07|原有用量测试通过，桌面托管入口单边计量，不叠加探测进程|未提供可信节点或应用明细，缺跨引擎长连接精度比较|
|N1、N2、T09|62 项 DNS 策略和离线模型。保留严格路由开关及按订阅地址族|未验证实体 Route3 端口重用、UDP 443、Fake IP 和双栈出口，未删除对应补丁|
|U1、U2、T11|旧数据、主题、规则、首选端口、固定项、收藏与统计通过隔离升级。12 项恢复检查|未在实体系统覆盖安装。升级异常时保留原配置及备份，停止连接后再恢复已验证组合|
|T12|界面负载、取消和端口释放检查。各切换工作集见 desktop.json|缺各平台完整冷启动、长时 CPU、峰值内存和句柄对照|
|W1、C1–C3|版本锁、平台核验、安装包和专项测试入口见下方|未完成独立定时 CI 和所有默认发布门槛，禁止用普通构建成功替代发布验收|

原有 Route1 负责首包保护，Route2 负责定向测量，Route3 负责连接重建，Route4 负责成员身份。仅当相同平台的官方原版证明具有等效行为后，才能移除相应构建路径。保留可恢复的旧内核与订阅备份。异常终止时桌面会话的临时配置可能留在用户目录，未验证强制终止后的完整清理。

## 可复跑入口

PowerShell 7.2 以上，Windows x64 普通用户。首次需要下载固定 SDK 与官方包，复跑可指定相同的缓存目录。以下路径指项目根目录。专项入口中 2 表示证据不全，1 表示运行失败。构建输出的 evidence 目录与 Git 中这次保留的证据分开。

~~~powershell
$run = Join-Path $env:TEMP ('oc-check-' + [guid]::NewGuid().ToString('N'))
$cache = Join-Path $run 'archives'
.\tools\Build.ps1 -BootstrapSdk -FullCheck -Screens -Arm64 -SourceArchive
.\tools\Build.ps1 -BootstrapSdk -EngineCheck -EngineCache $cache -Arm64 -SourceArchive
.\tools\Test-Engines.ps1 -Cache $cache -OutputDirectory "$run\checks"
$test = '.\tests\bin\Release\net10.0-windows\OneClash.Tests.exe'
foreach($case in '--first-requests','--recovery','--overlap','--measurement','--benchmark','--usage','--tunnel','--dns-policy'){
    & $test $case
    if($LASTEXITCODE){throw $case}
}
~~~

单跑时使用 `--engine-install $cache`、`--engine-matrix $cache` 或 `--profile-matrix $cache "$run\profiles"`。联网复测最新官方包可使用 `--latest-engines`。迁移用 `.\tools\Test-ProfileUpgrade.ps1 -Root @($old,$new)`，两个参数分别指向完整 1.8.2 和本分支源码目录。相关代码位于 src/Engine/Adapters、src/UI/Engines.cs、tests/EngineMatrix.cs、InstallTest.cs、ExtensionTest.cs、ProfileMatrix.cs 和 LocalVision.cs。

### Android

~~~powershell
.\tools\Build-Android.ps1 -BootstrapSdk
.\tools\Build-CorePlugin.ps1 -Engine xray -Tag v26.12.22 -Code 1
.\tools\Build-CorePlugin.ps1 -Engine xray -Tag v26.12.31 -Code 2
.\tools\Build-CorePlugin.ps1 -Engine xray -Tag v26.12.22 -Code 3
.\tools\Test-AndroidPlugins.ps1 -OutputDirectory $run
$p = '.\artifacts\plugins\dev'
.\tools\New-PluginCatalog.ps1 -Development -Current "$p\OneClash-core-xray-v26.12.31-2-dev.apk" -Recovery "$p\OneClash-core-xray-v26.12.22-3-dev.apk" -OutputDirectory $run
~~~

开发包只能使用隔离的开发身份。正式插件构建用 Build-CorePlugin.ps1 的 -Unsigned 导出待签包。由已授权的发行流程以主包证书签署并命名为 OneClash-core-xray-版本码.apk。New-PluginCatalog.ps1 默认只输出未签名预览，显式 -Sign 才使用现有更新签名身份。目录签名、证书、版本码、包名、架构、长度、文件和原生库摘要分别校验。插件目录按 core-xray-catalog 标签，资产按 core-xray-版本码 标签单独分发，不能占用主软件 latest。开发测试已拒绝错误恢复顺序和测试证书冒充发行证书。没有生成正式签名，也没有将目录或插件上传。

系统安装使用 [PackageInstaller.Session](https://developer.android.com/reference/android/content/pm/PackageInstaller.Session) 和 [用户确认参数](https://developer.android.com/reference/android/content/pm/PackageInstaller.SessionParams)。系统返回成功后重查真实包并尝试握手，安装状态与运行检查分开。开发版不访问正式目录。系统确认、撤销和进程死亡后的状态对账仍待验证。

以下命令未执行。只用于已确认可丢弃的干净模拟器，显式设置 $serial。首条会安装及卸载脚本创建的两个开发包，核对主包未变化。它无法替代系统设置卸载或 VPN 验证。

~~~powershell
.\tools\Test-AndroidPlugins.ps1 -Serial $serial -Disposable -OutputDirectory $run
.\tools\Test-Android.ps1 -Serial $serial -BootstrapSdk
.\tools\Test-Android.ps1 -Serial $serial -Regression
.\tools\Test-Android.ps1 -Serial $serial -Overlap
.\tools\Test-Android.ps1 -Serial $serial -SoakSeconds 600
.\tools\Test-AndroidUi.ps1 -Serial $serial -Suite Check
~~~

真实 Windows 服务需可恢复的独立 Windows 系统。先记录代理、PAC、网卡、路由、DNS、NRPT 与进程，再分别验证普通用户服务、管理员直启、受控故障和恢复。Android 还需三插件、唯一 VPN 授权、描述符释放、切网和后台重建的真实证据。当前没有普通用户可用的隔离 Windows VM，也没有已确认的一次性 Android 设备。尚未实现的原版 TUN 和另外两款插件没有可运行的发布验收命令。
