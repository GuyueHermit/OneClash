# OneClash

中文代理客户端，支持 Windows 和 Android 手机、平板。基于 [Mihomo v1.19.36](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.36)。第一次打开时保持未连接，请添加自己的可信订阅。

[下载 1.2.6](https://github.com/GuyueHermit/OneClash/releases/tag/v1.2.6) · [最新稳定版](https://github.com/GuyueHermit/OneClash/releases/latest) · [OneVPN 服务端](https://github.com/GuyueHermit/OneVPN) · [第三方组件及对应源码](THIRD-PARTY.md)

![Windows 实时流量与接入方式](docs/desktop.png)

Windows 任务栏、托盘和窗口内的图标会同步切换。断开时是淡紫色闭眼头像，连接中是黄色挤眼配波浪嘴，连接成功后是薄荷青亮眼头像。离线测速保持断开图标。安卓应用内也会切换这三种状态，桌面入口用薄荷青主图标。

![OneClash 在浅色和深色任务栏上的三种连接状态](docs/status.png)

[图标原画](assets/masters)与[矢量绘制代码](tools/Art/SmallMark.cs)随源码提供。在 Windows 上运行 `dotnet run --project tools/Art -- --draw assets` 可重新生成三个多尺寸 ICO 和 Android 使用的主图标。

概览、订阅和活动连接分别使用耳麦、领结和话筒。两端从[同一份矢量线稿](assets/Sketches.xml)读取图标，分别适配浅色与深色背景。Windows 的[托盘快捷面板](docs/tray.png)也可直接切换节点、订阅和接入方式。

## 下载

**Windows 请下载对应架构的离线安装包。** 退出原有 OneClash 后双击安装，完成后从开始菜单打开。升级保留当前用户的配置，已开启的开机启动项会迁移到安装目录。遇到旧版双击无响应或更新检查失败，可直接安装新版。详见[启动检查与错误码](docs/windows-startup.md)。

| 设备 | 选择一个文件 |
| --- | --- |
| Windows x64，Intel / AMD | [x64 安装包，含运行库](https://github.com/GuyueHermit/OneClash/releases/download/v1.2.6/OneClash-1.2.6-win-x64-setup.exe) |
| Windows ARM64 | [ARM64 安装包，含运行库](https://github.com/GuyueHermit/OneClash/releases/download/v1.2.6/OneClash-1.2.6-win-arm64-setup.exe) |
| Android 9 及以上，不确定处理器型号 | [通用 APK](https://github.com/GuyueHermit/OneClash/releases/download/v1.2.6/OneClash-1.2.6-android-universal.apk) |
| Android 分架构包 | [ARM64](https://github.com/GuyueHermit/OneClash/releases/download/v1.2.6/OneClash-1.2.6-android-arm64-v8a.apk) · [ARMv7](https://github.com/GuyueHermit/OneClash/releases/download/v1.2.6/OneClash-1.2.6-android-armeabi-v7a.apk) · [x86_64](https://github.com/GuyueHermit/OneClash/releases/download/v1.2.6/OneClash-1.2.6-android-x86_64.apk) |

Windows 10 和 11 安装到 `%LOCALAPPDATA%\Programs\OneClash\app`。安装后可移动或删除下载的安装包，请保留程序目录中的文件。GitHub 中 `-standalone.exe`、`-win-x64.exe` 和 `-compat.zip` 是为旧版更新保留的文件名，对应架构的安装程序内容完全相同。发布的 EXE 未做 Authenticode 签名，下载后可用 `Get-FileHash` 对照 [SHA-256 清单](https://github.com/GuyueHermit/OneClash/releases/download/v1.2.6/SHA256SUMS.txt)。安卓安装时请核对应用名称和来源，官方 APK 签名证书的 SHA-256 指纹为 `9b61162d659a3110f9039d02af8b30d345ee44719f9aad26b66bee0b5d928f5f`。

## 导入并连接

使用 [OneVPN](https://github.com/GuyueHermit/OneVPN) v2.6.1 及以上时，在浏览器打开自己的订阅地址。下载 OneClash，Windows 先运行一次，安卓完成安装，再回到网页点击「一键导入 OneVPN」。确认弹窗中的来源后导入。也可以手动复制到订阅管理。不要分享订阅链接或含链接的截图。

- 点击首页电源按钮连接。想固定线路，在「代理节点」中选择具体节点。测速或按延迟排序不会切换手选节点。订阅自带的「稳定优先」等自动策略会自行按规则选线。
- 点击节点的「测速」或「批量测速」可在连接中检查延迟。测速使用独立的临时内核，保留 DNS 依赖的规则集，包括 `onevpn-domestic`。Windows 还可单独测下载速度。
- 订阅分别保存个人分流、收藏和手选节点。在规则页切换编辑对象，不会切换当前连接。个人规则先于原有规则匹配。首页实时流量卡将下载、上传和本次会话合计放在一起，计数来自当前内核，和订阅商的账单可能不同。

<img src="docs/phone.png" alt="安卓手机版" width="24%"> <img src="docs/tablet.png" alt="安卓平板横屏" width="73%">

## Android 手机与平板

需要 Android 9 或以上、支持对应 APK 架构及系统 [VpnService](https://developer.android.com/develop/connectivity/vpn)。兼容具备这些功能的华为手机和平板，不依赖 Google Play 服务。仅支持鸿蒙原生应用的设备不能直接使用这个 APK。

1. 导入 HTTPS 订阅、本地配置或节点链接。内容上限 6 MiB。远程订阅可设更新周期，定时刷新由系统调度。更新失败保留上次可用配置。为避免中断连接，自动刷新跳过当前在线的订阅，可在订阅页手动更新。
2. 连接时允许系统 VPN 请求。连接期间自动使用前台服务，离开应用、锁屏或清理最近任务后仍可使用，通知可以管理连接。系统重建服务会尝试恢复上次连接，内核意外退出时按 1、2、4 秒间隔最多重试三次。主动断开后不会自行重连。
3. 系统强制停止、取消 VPN 授权、其他 VPN 接管和某些厂商的省电策略可能导致连接中断。遇到异常请看「设置 → 使用帮助 → 断线排查」。常规连接不需要打开额外的后台选项。
4. 订阅和偏好在应用私有存储中使用 Android Keystore 与 AES-GCM 保护。各订阅的内核缓存分开保存，集合缓存可能含明文节点。卸载前请保留原始订阅。

## 离线规则库与联网要求

从 1.2.6 起，Windows 安装包和每个 Android APK 都包含以下四份[固定版本的数据](vendor/geodata.json)。导入时保留订阅原有规则。已经导入成功的订阅可以继续使用，升级后无需重导。

| 规则或功能 | 随附文件 |
| --- | --- |
| `GEOIP`、`SRC-GEOIP` 和 DNS 备用解析器的地区过滤 | `geoip.metadb` |
| `geodata-mode: true` 下的 IP 分类 | `GeoIP.dat` |
| `GEOSITE` 及域名分类 | `GeoSite.dat` |
| `IP-ASN` 和 `SRC-IP-ASN` 的自治系统号 | `ASN.mmdb` |

首次使用相关规则时，客户端在校验、连接和测速前从内置资源准备数据，写入前核对 SHA-256。Windows 保留已有的可用数据库。若网络设置提示已安装旧版虚拟网卡服务，可先断开，在「设置 → 网络」点一次「修复」，使服务也能独立准备这些数据。系统代理和本地端口无需此操作。

下载订阅正文、首次加载服务商指定的 [HTTP 节点集合](https://wiki.metacubex.one/config/proxy-providers/)或[规则集合](https://wiki.metacubex.one/config/rule-providers/)以及在线更新仍需要网络。内核可能在连接时才加载集合，缓存可用时可以复用。订阅能导入不代表其中每个节点都能连接。若提示 `not found rule-set`，请检查引用和定义的名称是否一致。若服务商要求私有分类或额外文件，请向其索取包含完整规则且兼容 Mihomo 的配置。

## 软件更新

- **手动升级**。右键托盘图标退出旧版，运行上面的安装包。即使旧单文件在运行期间被移动、出现“无法验证 OneClash 更新信息”，也无需还原下载目录或删除订阅。已安装的兼容虚拟网卡服务可继续使用。
- Windows 从「设置 → 内核与关于 → 检查软件更新」下载并确认安装。安装程序先测试运行库、窗口和内核，通过后再切换目录，连接会短暂中断。安卓从「设置 → 检查软件更新」下载，由系统安装器确认安装。桌面「检查内核更新」单独管理 Mihomo。
- 检查更新从 GitHub 稳定发布读取签名清单。客户端以内置公钥验证 RSA-SHA256 签名，按系统和架构核对文件名、长度与 SHA-256。安卓还检查包名、版本和 APK 签名。下载过程中请保持网络可用。

## Windows 使用

Windows 安装时为当前用户注册 `oneclash://install-config`，保留已关闭网页导入的选择。可在「设置 → 常规」关闭。通过「已安装的应用」卸载时会移除当前版本的快捷方式、开机启动项和导入关联，保留本机订阅和设置。卸载前可选择是否一起移除虚拟网卡服务。

1. 点击「添加订阅」，粘贴可信服务商的 HTTPS 订阅链接。也可直接拖入 YAML 文件，或选择「粘贴配置」。导入时先交给 Mihomo 校验。
2. 在「代理节点」点击卡片上的「测速」或右上角的「批量测速」查看延迟。点击下载图标可测单节点下载速度。测速和排序只更新显示结果，点击节点卡片主体才会切换节点。
3. 在「概览」选接入方式和代理模式，再点电源键连接。只想给某个应用使用代理时，选「本地端口」，点击地址复制并填入该应用。默认端口为 `127.0.0.1:7897`。
4. 再点电源键即可断开。默认关闭窗口会将应用收进托盘，后台继续更新订阅。左键点击托盘图标可恢复窗口，右键打开快捷面板，可连接、切换模式、手选节点、切换配置、更新订阅和复制地址。按 `Esc` 收起面板，用右下角退出按钮或 `Ctrl+Q` 完全退出。

## 选择接入方式

**系统代理、虚拟网卡、本地端口三选一。** 首页和网络设置共用同一个选择，托盘和 `Ctrl+K` 快捷操作也遵守该选择。断开状态可以先选好方式。连接中切换时，客户端先停止原方式，再建立新连接，期间现有传输可能短暂中断。若启动失败会尝试恢复原连接。其他应用管理的代理与系统策略可能影响实际网络行为。

| 接入方式 | 流量范围 |
| --- | --- |
| 系统代理 | 临时设置当前用户的 Windows Internet 代理，应用需支持系统代理。默认绕过本机和常用内网。断开时尝试恢复原值，发现其他软件修改时保留新设置。 |
| 虚拟网卡 | 使用 [Mihomo TUN](https://wiki.metacubex.one/config/inbound/tun/)，涉及 Windows 网卡、路由和 DNS。首次可安装按需服务。可选 mixed、system、gVisor、MTU 和严格路由。 |
| 仅本地端口 | 暴露 HTTP / SOCKS5 混合端口。默认只监听本机，不写系统代理，也不添加路由。 |

接入方式决定哪些应用进入内核。代理模式决定流量进入内核后的去向。「规则」按规则匹配，「全局」使用 GLOBAL 组，「直连」直接访问目标。实际的加密方式、出口和可用范围由节点协议、订阅和路由决定。连接状态表示本机内核与所选接入方式已就绪。请通过节点测试或具体应用检查网络可用性。

「设置 → 常规」可分别打开开机自启、静默启动、启动后自动连接和异常重连。静默启动用于登录时直接进入托盘，手动双击仍会显示窗口。开机自启使用当前用户的登录启动项。静默自动连接前，请先完成虚拟网卡服务的安装。权限不足时会暂缓连接。

## 虚拟网卡服务

1. 平时以普通用户身份运行。首次选择「虚拟网卡」后点击电源键，在安装提示中点「安装并连接」，确认 Windows 管理员授权。连接中切换到虚拟网卡时也会提示。取消安装会保留原来的接入方式与连接状态。
2. 授权成功后，客户端先检查服务身份、通信和版本，再继续连接。无需重启主窗口或 Windows。以后保留虚拟网卡选项，直接点电源键即可重连。若是已提升权限的程序，也可使用内核直接建立虚拟网卡。
3. 在「设置 → 网络」中可以提前安装、修复或卸载。维护前请断开虚拟网卡，维护动作需要管理员授权。首次安装后若环境或版本改变导致服务无法启动，请使用「修复」。如有其他账户或软件占用同名服务，应用会保留原服务。

`OneClashTunnel` 为 Windows 按需启动服务，绑定发起安装的 Windows 账户。服务组件由桌面端先校验 SHA-256，经管理员确认后独立安装在 `%ProgramFiles%\OneClash Tunnel`。服务使用系统账户运行，通过本机命名管道接收指定的控制操作，核对调用账户。客户端在发送配置前核对服务进程。服务只运行随版本附带并校验过的内核，用户目录中的桌面内核升级不会替换此副本。连接断开后内核退出，空闲约 45 秒后服务进程停止，服务注册保留。

只导入可信来源的配置。建立连接需要将当前配置正文、手选策略和个人规则交给服务。服务专用的 `ServiceData` 目录保存内核和集合缓存，缓存可能含有节点凭据。该目录仅授权管理员与系统访问。卸载服务会删除专用缓存，保留本机订阅、收藏和偏好。

## Windows 订阅、节点和规则

通用订阅按实际内容识别。即使服务器标注 `text/html`，有效的 YAML、Base64 或节点列表也可以导入。若收到登录或验证页面，请到服务商网站检查账号和订阅状态，必要时改用 Clash / Mihomo 专用链接。不要将带密钥的订阅交给第三方转换网站。

- 支持 Clash / Mihomo YAML、常见 Base64 订阅，以及 SS、VMess、VLESS、Trojan、Hysteria2、TUIC、AnyTLS、SOCKS 和 HTTP(S) 的常用分享格式。链接每行一条。协议扩展各异，复杂传输参数优先用服务商的完整 YAML。文件、粘贴内容与订阅响应上限均为 8 MiB。
- 订阅默认每 6 小时检查一次，可选仅手动、每 15 分钟至每周等间隔。检查在客户端运行期间执行。若后台更新失败，保留原配置，在 30 分钟内按计划重试。支持 ETag、上次修改时间、自定义 User-Agent。额度与到期时间取决于服务商的响应头。
- 只有节点的订阅会补齐手动「节点选择」组和基本的内网直连规则。已有的订阅策略组按原配置保留。服务商定义的「订阅自动策略」、故障转移或负载均衡可能自行改变出口，如需固定节点，请在手动组中选择具体节点。远程代理集合可按需加载。支持 HTTP(S) 和 inline 集合，不会按订阅指定的本地路径读取文件。OneClash 管理监听端口、控制器、接入方式及其他网络设置，部分上游顶层配置会被忽略或覆盖。
- 规则页可设置域名、进程、地址段、端口等分流规则。个人规则优先于订阅规则，按配置保存，刷新后保留。直接编辑远程订阅正文可能被下次更新覆盖，可先另存为本地副本。
- 节点页支持筛选、收藏、手选节点和批量延迟测试。连接中手动测速使用独立的临时内核，结果不会写入当前内核的策略组测速历史。延迟测试默认访问 `www.gstatic.com/generate_204`，可改地址、并发和超时。下载测速单独启动临时内核，默认向 Cloudflare 请求最多 5 MiB 测试数据，可改为可信文件直链。测速会消耗流量。
- 「连接」页可查看实际的进程、目标、命中规则和代理链，支持关闭连接。「日志」可筛选、暂停和清空。实时图表可切换 1、5、15 分钟，显示本次内核会话数据，与服务商计费统计可能不同。

## Windows 数据与维护

- 在 `%LOCALAPPDATA%\OneClash` 保存本机数据。`profiles.dat`、最近备份与代理恢复记录经 Windows [DPAPI](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.protecteddata?view=windowsdesktop-10.0) 当前用户范围保护。主配置通过标准输入交给内核，控制器只在回环地址监听，并使用每次启动生成的令牌。`engine` 中的集合缓存可能含明文节点，导出的原始配置也可能包含密钥，请勿分享整个目录或未经检查的日志。
- 「设置 → 内核与关于 → 备份」生成本机加密的 `.oneclash` 文件，需用同一台电脑的同一 Windows 账户恢复。恢复时合并新配置，跳过重复项，并保留收藏、节点选择和个人规则。不会替换当前的网络设置或开机启动项。
- 首次需要时会把内核释放到 `versions\v1.19.36` 并校验 SHA-256。内置地理数据可离线使用。「设置 → 内核与关于」可手动检查官方稳定版、升级和切回内置版。「设置 → 测速与 DNS」可配置 DNS、清缓存、手动或自动更新 GEO 数据。
- TUN 在配置未指定上游 DNS 且没有自定义服务器时使用阿里 DNS 和 DNSPod 的 DoH。局域网共享默认关闭。如需开启，只在可信网络使用，并为私网设备设置独立强密码。
- 若端口冲突，到「设置 → 网络」更改混合端口。若异常退出后代理仍指向 OneClash，先重新打开程序，让它检查恢复记录。仍有问题时，先核对 Windows 当前代理与之前的代理或 PAC 配置，再手动还原。
- 停用时先关闭开机自启并断开连接。如安装了虚拟网卡服务，请先在「设置 → 网络」中卸载服务，再完全退出。移除应用文件后，本机数据会保留。清理本机数据前请先备份需要的订阅与规则。

## Windows 快捷键

在「设置 → 常规 → 键盘快捷键」录入、清除或恢复 25 项操作的绑定。保存时会检查冲突。快捷键在应用窗口内生效。下表列出部分默认值。

| 操作 | 快捷键 |
| --- | --- |
| 快捷操作、搜索当前组节点 | `Ctrl+K` |
| 连接或断开 | `Ctrl+T` |
| 添加订阅、导入文件 | `Ctrl+N`、`Ctrl+O` |
| 节点页测速、订阅页更新 | `F5` |
| 切换页面、打开设置 | `Ctrl+1` 至 `Ctrl+7`、`Ctrl+,` |
| 关闭弹窗或取消任务、完全退出 | `Esc`、`Ctrl+Q` |

## 保持本地项目整洁

- 将每次构建、调试和试画的中间文件集中在独立的临时目录。结束时关闭测试进程，清理临时文件、日志、废弃素材和预览，失败或取消时也要清理。
- 验证最新交付物后，仅保留本地当前版本和必要的正式素材。移除本地旧安装包、历史构建目录、重复副本和无用缓存。提交前用 `git status --short --ignored` 检查残留。
- 先核对项目路径和文件用途。保护签名密钥、源文件、配置及运行中的程序。清理范围仅限本地项目，不删除 GitHub 上的历史发布、附件或版本标签。

## 从源码构建

在 Windows x64 上使用 PowerShell 7.2+，首次构建可将依赖下载到项目的 `.cache` 目录。仅在自己信任的源码目录内执行构建脚本。

```powershell
# 桌面端，.NET SDK 10.0.405、NuGet 锁文件、NSIS 3.13 离线安装包
.\tools\Build.ps1 -BootstrapSdk -Test -Arm64 -SourceArchive
# 额外检查上游版本、全新 GEO 数据、图表和持续传输，导出截图
.\tools\Build.ps1 -FullCheck -Screens -Arm64 -SourceArchive
# 安卓开发版，首次下载 JDK、SDK、NDK、Go 工具链和对应内核源码
.\tools\Build-Android.ps1 -BootstrapSdk -Abi x86_64
# 构建全部架构和通用 APK
.\tools\Build-Android.ps1 -BootstrapSdk
```

- 两端构建脚本使用 `tools/GeoData.ps1` 下载固定版本的四份数据库并核对哈希值。源码包包含清单、下载脚本和许可。已有校验通过的缓存时将直接复用。
- 输出在 `artifacts\1.2.6`。Android 原生界面使用 Java，JNI 负责传递 VpnService 的文件描述符，Mihomo 作为子进程运行。开发版使用本地生成的测试签名，不能覆盖官方 APK。新开发密钥存于 `%LOCALAPPDATA%\OneClash-Development`。若 `.cache\android` 中已有旧开发密钥，会优先沿用，清理缓存前请妥善保存该密钥和对应的密码文件。
- `tools/Build-MobileEngine.ps1` 中的 Go overlay 是安卓内核相对上游的改动。详细来源、构建选项和许可见[第三方声明](THIRD-PARTY.md)。Windows 直接使用上游压缩包。
- 发行方使用 `Build-Android.ps1 -Release` 和 `Release.ps1 -Notes '…'` 构建签名文件。私钥不在仓库或源码包中。分支若需独立发布，请替换更新仓库、验证公钥、应用标识和签名身份。
- `-FullCheck` 另编译隔离安装向导，验证安装、迁移、回滚与卸载，全程不写入真实安装目录和启动项。桌面测试使用真实 Mihomo 和本机回环服务。WinINet 只读，代理写入使用测试替身。TUN 测试使用真实命名管道和回环代理替身，无需注册服务或更改操作系统路由。Windows ARM64 经过交叉构建与 PE 校验，尚未在 ARM 电脑上运行。
- 安卓测试在一次性 AOSP x86_64 模拟器执行。启动空白模拟器后执行 `.\tools\Test-Android.ps1 -Serial emulator-5554 -BootstrapSdk`，替换实际的模拟器编号，确保可以运行 `adb.exe`，仅在该模拟器内确认 VPN。测试包使用独立应用 ID、本地开发签名和回环测试流量。覆盖 Android 9、15、16，ARM 真机和华为系统仍需实测。
- `tests/OneVPN.example.yaml` 从示例配置生成，节点仅指向回环，凭据为占位值，远程规则集替换成本地测试数据。截图来自隔离的测试订阅。

[查看节点页](docs/nodes.png) · [第三方声明及对应源码](THIRD-PARTY.md)
