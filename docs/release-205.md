# OneClash 2.0.5 发布验证

2.0.5 修正 Windows 虚拟网卡切换失败后的恢复等待、策略组收起后的测速目标、未分组节点的操作入口和节点子卡点击区域，并修正 Android 规则模式对应用进程规则的判断。Android 规则修正在客户端完成，不依赖服务器端 OneVPN 版本。

## 改动摘要

- **Android 保留应用拒绝与指定代理意图。** 此前 Android 会跳过带后续 `MATCH` 的简单顶层 `PROCESS-NAME` / `PROCESS-PATH` 规则，包括其中的 `REJECT` 或指定代理动作，可能只留下默认直连。现在只跳过可确认的桌面程序规则（精确 Steam 订阅块、`.exe` / `.bat` 等桌面可执行文件、Windows 或 UNC 路径等）；疑似 Android 应用包名或应用路径的 `REJECT` / 指定代理规则无法核实来源时暂停规则模式，不再静默跳过。简单 `DIRECT` 规则仍按原方式跳过；UID、逻辑组合（AND / OR / NOT / SUB-RULE）、子规则和规则集继续采用保守处理。订阅页说明和 README 同步更新。
- **Windows TUN 切换失败后的恢复时间。** 用客户端会话替身复现了提前取消：切换失败后的选线补偿约 8 秒即被原超时中止，旧入口尚未恢复并触发一次外层回滚。现在 TUN 的恢复与补偿共用 35 秒恢复预算，覆盖正常的网卡启用和最长约 22 秒的就绪等待，同时保持低于 45 秒外层回滚时限；用户主动停止仍会立即取消。非 TUN 的 8 秒 / 15 秒超时和 45 秒外层回滚保持不变。替身模拟旧入口 18 秒就绪时恢复成功，`RolledBack=False`、`ReloadCalls=0`。
- **收起策略组后停止发起测速。** 分组收起后仍保留组名和当前筛选，但清空可见节点与延迟、综合、下载测速目标，并禁用对应入口；快捷键使用同一条件。停止正在运行的任务和查看历史结果的入口保留，重新展开后恢复原筛选，换组后只测新展开组的目标。
- **未分组节点入口。** 仅当存在未被任何非内置策略组引用的普通节点时，节点页追加整行「未分组节点」卡片。入口排除内置组（含 `GLOBAL` 镜像）、隐藏组、隐藏节点和已被普通组引用的节点；仅供界面浏览、延迟/下载测速和收藏，不写入 YAML、不添加内核策略组、不改变规则模式选线，也不提供策略组选择。标准 OneVPN 推荐版/完整版和无分组兜底配置均不显示空入口。
- **节点子卡整卡点击切换。** 卡片视图的节点子卡改为整张卡片都是切换目标，非交互内容不再截获点击；底部星标、延迟、下载和更多按钮仍各自独立响应。列表视图未改动。空白底部区域命中整卡目标、点击切换生效及页面重建后的选中状态均有测试覆盖。
- **旧虚拟网卡服务兼容。** 将 2.0.4 加入旧版 v2 服务识别范围；升级到 2.0.5 后，2.0.0–2.0.4 的旧服务仍可在运行时连接，并可由安装器升级。旧服务维护入口仍只对当前版本 worker 开放。

## 发布验证

### 已执行的本地回归（Windows x64）

- 默认回归套件：`PASS 1199 checks`。
- 离线 NRPT 对比：`PASS 19 offline NRPT comparisons`；合成 DNS 证据：`PASS 16 synthetic DNS evidence checks (no network samples)`。
- 全量并发 / 切换检查：`PASS 298 overlap checks`。
- WPF 交互回归（含 `--load`）：`PASS 470 WPF checks`。
- 单独运行：节点交互 `PASS 84 node checks`；服务 / TUN 交互 `PASS 322 service checks`；键盘交互 `PASS 36 keyboard checks`；WPF 交互 `PASS 469 WPF checks`。
- `--ui-samples` 离线场景与截图生成通过；已目视检查更新后的节点页浅色截图，卡片布局与底部操作按钮正常。
- 上游 Mihomo v1.19.36 官方资产校验通过；双架构安装包、隔离安装/升级/回滚、QA 安装后移动安装包、自助校验与 ARM64 载荷结构检查均通过（见 `artifacts\2.0.5\verification.txt` 的本轮构建记录）。
- 2.0.4 → 2.0.5 隔离安装升级测试：`Isolated upgrade verified code=0`（2.0.4 基线 `635C82D8…`、2.0.5 候选 `090AAF34…`，约 191 秒）。覆盖 2.0.4 安装、占用重试、回滚和升级到 2.0.5；2.0.4 在派发管道前拒绝未识别的 2.0.5 主机；加密旧配置备份与幂等重载、未修改应用 DLL 的升级、双 broker 版本兼容均通过；随后覆盖降级阻止、重复安装、旧卸载器、锁定/只读卸载、无效版本、重装和卸载。卸载后临时目录仅保留经哈希确认的 NSIS 卸载器自复制副本（`sameUninstaller=true`，`preservedSentinel=true`）。**该测试使用 `QA_HOME`，不执行真实 Windows 服务安装/UAC 升级（`--setup-upgrade-tun`）。**

### 构建与发布核验

- Windows x64 安装包：`97,036,195` 字节，SHA-256 `090aaf340d0c783785d38c6f98b69a6daea5524efaaf24b6090d147fd8e7662f`；Windows ARM64 安装包：`87,625,700` 字节，SHA-256 `d413e1e691da21599fb82e2f2c15cd205b7ffbf1f2f7af7883f5977aba9db7a1`。两个安装包均由全量构建生成并通过版本 / 文件结构检查。
- Android 四个正式 APK 使用发布签名密钥构建，版本码 `2000005`、versionName `2.0.5`，签名证书 SHA-256 为 `9b61162d659a3110f9039d02af8b30d345ee44719f9aad26b66bee0b5d928f5f`：`arm64-v8a` 51,243,570 字节、`armeabi-v7a` 51,759,672 字节、`x86_64` 53,291,561 字节、`universal` 107,559,897 字节；ABI、签名与包内内核 / GEO 摘要校验通过。
- 源码包 `OneClash-2.0.5-source.zip` 覆盖 604 个源文件；`THIRD-PARTY.md`、Mihomo 源码包和 `OneClash-Check.cmd` 由发布脚本生成。`OneClash-update.json` 使用发布私钥签名，`Measure-Release.ps1` 校验了发布前的 12 个文件、清单签名、本地 SHA-256 和待传总量；`OneClash.Tests.exe --check-release` 对本地签名清单与全部安装包校验通过。
- 发布后的公开核验：`OneClash.Tests.exe --check-release` 校验线上签名清单与 GitHub 附件元数据；GitHub Release 的 12 个附件按名称、大小与 SHA-256 核对。

### 验证边界

- Windows 节点、TUN 和整卡点击测试均在离屏 WPF 窗口或替身会话中验证，没有移动真实系统鼠标。TUN 测试使用命名管道、回环替身和日志分类单测，没有加载真实 Wintun 驱动、注册或重启 `OneClashTunnel` 服务、修改本机路由 / DNS，也不是真实服务版本验收。
- 2.0.4 → 2.0.5 的隔离测试覆盖安装器和应用层数据迁移，使用 `QA_HOME`，不覆盖真实 SCM 服务升级、UAC 取消、多账户 SID 或真实驱动加载。
- Windows ARM64 为交叉构建和结构检查，未在 ARM64 电脑上运行。
- Android 2.0.5 本轮完成规则转换 JVM 规则桩验证（82 项）、OneVPN 推荐版 / 完整版模板逐条对比和完整 Android 测试包编译；正式 APK 完成编译、签名、ABI 与内核 / GEO 摘要校验。未在模拟器或真机上运行，未验证真实 VPN 流量、Mihomo 规则命中和应用进程行为。
- Windows 安装包未做 Authenticode 签名。
