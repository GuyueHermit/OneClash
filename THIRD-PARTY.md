# OneClash 的第三方组件

## 2.0.0 开发分支的可选组件

Windows 与 Android 主包仅携带下述 Mihomo 路径。安装程序不捆绑其他内核运行时。Windows 可从各上游获取以下原始发行包。版本、源提交、架构和归档 SHA-256 见 [Windows 固定记录](vendor/engines.json)。摘要用于比对内容，不能证明发布者签名。

- [Concord](https://github.com/concord-net/concord/tree/v0.1.1%2B3) 的 Windows 归档含 GPL v3 文本、THIRD_PARTY_NOTICES.md、dist.json 和 concord_tsnet.dll。保留原包声明。
- [sing-box](https://github.com/SagerNet/sing-box/tree/v1.14.13) 的归档标明 GPL v3 或更新版本，随附 libcronet.dll 与 LICENSE。未从其他图形客户端提取组件。
- [Xray-core](https://github.com/XTLS/Xray-core/tree/v26.12.31) 采用 MPL 2.0。Windows 包里的 Wintun 另附 LICENSE-Wintun。geoip.dat、geosite.dat 来源与该版归档一致，不与 Mihomo 共用。Android Xray 测试插件使用官方 Android 归档中的原生程序，附 LICENSE。两个 ABI 的归档和原生文件摘要见 [Android 固定记录](vendor/android-plugins.json)。

本分支的桌面原版测试与随附 Route4 分开记录。当前仍保留 Route4 构建和对应源码。详情见 [验证和迁移说明](docs/engines.md)。

## Mihomo v1.19.36

OneClash 在 Windows 和 Android 上均从 MetaCubeX 的 v1.19.36 源码构建随附内核，标识为 `OneClash-Route4`。Mihomo 作为独立子进程运行。OneClash 通过标准输入传递配置，使用回环地址的 [REST API](https://wiki.metacubex.one/api/) 管理进程。Windows 用户手动更新桌面内核时下载的是上游发布的版本，虚拟网卡服务仍使用随附版本。

- [官方发布页](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.36) · [上游代码](https://github.com/MetaCubeX/mihomo/tree/v1.19.36) · [GPL 第 3 版全文](vendor/LICENSE-mihomo.txt)
- 本版附带未修改的 [Mihomo 源码存档](https://github.com/GuyueHermit/OneClash/releases/download/v1.8.2/mihomo-v1.19.36-source.zip)，依赖见其中的 `go.mod` 和 `go.sum`。也可从[上游下载](https://codeload.github.com/MetaCubeX/mihomo/zip/refs/tags/v1.19.36)。
- 修改随本仓库源码分发，包括[构建脚本](tools/Build-Mihomo.ps1)、[选线补丁](tools/Build-Guard.ps1)、[Go 源码](tools/mihomo/)与[内核测试](tests/mihomo/udp_test.go)。所有对 Mihomo 的修改与内核一同按 GPL 第 3 版分发。许可也包含在应用内。

### 随附版本的修改

- Route4 为[目录成员](tools/mihomo/identity.go)生成同一客户端进程内可比对的来源标记。[测速](tools/mihomo/measure.go)派发前复核动态成员的标记，避免代理集合中同名节点已换源时误测。标记不进入用户配置、日志或订阅。
- Route3 修复 gVisor 接收短连接时，旧连接进入 TIME_WAIT 后相同端口的新连接超时。修改仅用于由转发器接收的连接。沿用原来的序列号检查、监听端口优先级和超时计时器，额外核对时间戳和旧响应占用的序列空间。见[构建补丁](tools/Build-Forwarder.ps1)、[转发条件](tools/mihomo/reopen.go)和[双栈回归](tests/mihomo/tcp_test.go)。
- [MetaCubeX/gVisor](https://github.com/MetaCubeX/gvisor/tree/e2cbcd6e7400) 版本 v0.0.0-20260922041103-e2cbcd6e7400 来自 Mihomo 锁定的 Go 模块。上游[许可与声明](vendor/LICENSE-gVisor.txt)随两端应用提供。构建时校验 Go 模块摘要和 ZIP 的 SHA-256，以独立临时副本应用修改。原存档和模块缓存保持原样。
- Route2 增加 [独立测速](tools/mihomo/measure.go)和[流量汇总](tools/mihomo/usage.go)。前者仅在独立探测子进程开启，复用同一出站适配器和全批预算。后者按连接绑定节点、集合与可识别进程，随内核统计快照返回累计字节。两者都使用鉴权控制器。
- 沿用 Route1，以来源区分集合成员。在每次建立连接时重新解析手选项，缺失时拒绝转发。通过受原控制器鉴权保护的选线接口返回精简目录、集合版本和配置代次，客户端恢复选择并确认本代配置后，才处理外部应用的全局和规则分流请求。控制接口在内核仅允许内部连接时先返回未就绪状态。Windows 用轻量请求确认转发状态，Android 在同一接口获取目录。只有内核进入可处理外部连接的状态，才接受配置确认。内核用于拉取集合的内部连接仍可建立。未固定的自动策略继续由内核选择。

- `tunnel/tunnel.go` 对虚拟网卡及 SOCKS5 入口发往 Fake IP 的 UDP 443 数据报，在原有 NAT 键中加入虚拟目标地址。隔离不同地址的解析队列和回包映射。同一目标仍顺序发送，其他流量沿用原有逻辑。
- Android 另在 `listener/sing_tun/server_android.go` 的 `buildAndroidRules` 增加条件判断。Android VpnService 已提供有效文件描述符且关闭内核自动路由时，由系统 VPN 负责应用排除和路由配置，跳过需要系统权限的包列表读取。

按 [README 中的构建步骤](README.md#从源码构建)运行脚本。脚本校验源存档，通过 Go overlay 应用上述修改。使用 Go 1.26.12、`-trimpath`、`-buildvcs=false` 和 `with_gvisor` 标签，Windows 关闭 CGO，Android 启用 CGO 并使用 NDK r30。下表为原始压缩包和本次各平台随附内核的 SHA-256。

| 文件 | SHA-256 |
| --- | --- |
| 上游源码 ZIP | `fad45cd58fb5f1633daada332d7441a2f8235f7ae0183261ca80acadd2297f1c` |
| gVisor 依赖 ZIP | `6679b838ea3de94250bd6c29ecf3008029992e54ca7a6bb3f762dd1d8276b680` |
| Windows x64 内核 | `d57f3db13d685e5998c75d48ab2eb9a0cee66247610e2a759d46c5b0dcaeec50` |
| Windows ARM64 内核 | `94bc6f24101d15f4fb94bc56a2185c2756a0f5d64e0d2fa2b761f021eedf4ac7` |
| Android arm64-v8a 内核 | `c4f459887b4d4ee78e20f9894b06c251af528384b994a194b25ca9358f699387` |
| Android armeabi-v7a 内核 | `1710fa10783cef1c69b0cd163e2a85719128ac8b7e4b63569eb8208cbe3d2987` |
| Android x86_64 内核 | `5e98b763b385268655ac85a922fe1409f64d0795c11a758f674f186d6e118b35` |

## GeoIP、GeoSite 与 ASN 数据

Windows 与 Android 随附 [MetaCubeX/meta-rules-dat 的 2026-12-28 快照](https://github.com/MetaCubeX/meta-rules-dat/tree/5c441ce8182db57b8b7ae07faf36e5a95505a419)。文件内容保持原样，`GeoLite2-ASN.mmdb` 以 Mihomo 使用的名称 `ASN.mmdb` 分发。构建时使用[版本与 SHA-256 清单](vendor/geodata.json)校验文件。各上游的归属与许可见[随包声明](vendor/NOTICES-geodata.txt)。

IP 数据来自 [Loyalsoldier/geoip](https://github.com/Loyalsoldier/geoip) 与 [xishang0128/geoip](https://github.com/xishang0128/geoip)，上游采用 [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/)。This product includes GeoLite2 data created by MaxMind, available from [MaxMind](https://www.maxmind.com/). 使用和再分发时请遵守 [GeoLite 条款](https://www.maxmind.com/en/geolite/eula)，及时更新和移除旧数据。域名分类包含 [v2fly/domain-list-community](https://github.com/v2fly/domain-list-community) 与上游列出的其他来源。

## SnakeYAML 2.7

Android 通过 [SnakeYAML](https://repo.maven.apache.org/maven2/org/yaml/snakeyaml/2.7/) 安全构造器解析 YAML。使用 [Apache License 2.0](vendor/LICENSE-SnakeYAML.txt)，APK 内含许可文件。Java 和 JNI 代码、依赖摘要与打包参数见 [Android 构建脚本](tools/Build-Android.ps1)。

## YamlDotNet 18.1.2

YAML 解析与序列化使用 [YamlDotNet](https://www.nuget.org/packages/YamlDotNet/18.1.2)。[MIT 许可全文](vendor/LICENSE-YamlDotNet.txt)随客户端内嵌。版本与内容摘要见 NuGet 锁文件。

## .NET 10 与 Windows Desktop

使用 [.NET SDK 10.0.405](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0) 构建。离线安装包包含对应架构的 Windows x64 或 ARM64 .NET 与 Windows Desktop 10.0.16 运行时，桌面程序从安装目录直接加载。虚拟网卡服务组件独立运行。通过 [System.ServiceProcess.ServiceController 10.0.16](https://www.nuget.org/packages/System.ServiceProcess.ServiceController/10.0.16) 实现 Windows 服务生命周期管理，使用 .NET 的 MIT 许可及第三方声明。

[.NET 许可](vendor/LICENSE-dotnet.txt) · [Windows Desktop 许可](vendor/LICENSE-WindowsDesktop.txt) · [第三方声明](vendor/NOTICES-dotnet.txt)

「设置 → 内核与关于 → 查看许可」可离线阅读以上许可。运行时使用的第三方网络服务由用户选择的订阅、测速地址、DNS 和 GEO 配置决定。内置的可选下载测速使用 [Cloudflare Speed Test](https://github.com/cloudflare/speedtest) 的测试端点。

## Windows 安装程序

使用 [NSIS 3.13](https://nsis.sourceforge.io/Download/) 和 Modern UI 2 生成每用户安装程序。编译器 ZIP 的 SHA-256 为 `ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8`。NSIS 及其 LZMA 压缩组件的版权和许可见 [NSIS 许可全文](vendor/LICENSE-NSIS.txt)。[上游源码](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/)和[安装脚本](tools/Setup/OneClash.nsi)可供查阅。

## 界面字体

Windows 1.8.2 使用 [荆南麦圆体 KN Maiyuan](https://github.com/maoken-fonts/KNMaiyuan) 的原版 KNMaiyuan-Regular.ttf（SHA-256 94ea78c51086b1ea58c1744784b2335dea2c5ef1c5193b80e02c7d46b8e0283f），以及 [Fredoka](https://github.com/google/fonts/tree/main/ofl/fredoka) 的 555 字重、100 字宽 ASCII 子集 OneClash Pebble。均按 SIL OFL 1.1 提供，详见[麦圆体许可](assets/fonts/OFL-Maiyuan.txt)和 [Fredoka 许可](assets/fonts/OFL-Fredoka.txt)。重制时，将 Fredoka 变量文件命名为 Fredoka.ttf 放在下述输入目录中。Windows 构建直接嵌入成品，不安装系统字体。

### Android 与旧版桌面

标题与按钮使用 [Resource Han Rounded CN 0.990](https://github.com/CyanoHao/Resource-Han-Rounded/releases/tag/v0.990) 地区版静态 Bold 和 Medium。字标用 [Nunito](https://github.com/google/fonts/tree/main/ofl/nunito) 3.602 正体变量字库的 800 字重。两者均按 SIL Open Font License 1.1 分发。随包提供[资源圆体的原许可](assets/fonts/OFL-Rounded.txt)与 [Nunito 原许可](assets/fonts/OFL-Nunito.txt)，可在开源许可页查看。

仅针对界面内固定标题、短标签和字标制作了子集，分别改名为 OneClash Round、OneClash Soft 和 OneClash Label。字标只含 OneClash 八个字形，微调了 C 后的间距。原文件摘要与构建方法见 [Subset-Fonts.py](tools/Subset-Fonts.py)。日常编译直接使用仓库中的成品。需要重制时将对应版本的 `ResourceHanRoundedCN-Bold.ttf`、`ResourceHanRoundedCN-Medium.ttf` 和 `Nunito.ttf` 放入同一输入目录，使用 fontTools 4.69.1（[MIT 许可](https://github.com/fonttools/fonttools/blob/main/LICENSE)）运行 `python tools/Subset-Fonts.py 输入目录`。工具本身没有打包到客户端。对照中另试用了[猫啃网糖圆体](https://www.maoken.com/tangyuan)，未随安装包分发。

## 界面图像

桌面图标、早期宽幅原图与小头像来自本项目委托人提供的素材，保存在 `assets`。新版静态立绘以这些图像为参考，使用内置图像工具制作，选用委托人确认的彩铅稿和对应的夜间配色。详见[插画记录](docs/illustration.md)。上述开源组件的许可证不包含图像。素材版权归各自权利人所有，继续使用或分发时请自行确认授权范围。
