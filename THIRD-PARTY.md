# OneClash 的第三方组件

## Mihomo v1.19.36

OneClash 1.3.5 在 Windows 和 Android 上均从 MetaCubeX 的 v1.19.36 源码构建随附内核，标识为 `OneClash-UDP1`。Mihomo 作为独立子进程运行。OneClash 通过标准输入传递配置，使用回环地址的 [REST API](https://wiki.metacubex.one/api/) 管理进程。Windows 用户手动更新桌面内核时下载的是上游发布的版本，虚拟网卡服务仍使用随附版本。

- [官方发布页](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.36) · [上游代码](https://github.com/MetaCubeX/mihomo/tree/v1.19.36) · [GPL 第 3 版全文](vendor/LICENSE-mihomo.txt)
- 本次发布提供未经修改的 [Mihomo 源码存档](https://github.com/GuyueHermit/OneClash/releases/download/v1.3.5/mihomo-v1.19.36-source.zip)，依赖见其中的 `go.mod` 和 `go.sum`。也可从[上游下载](https://codeload.github.com/MetaCubeX/mihomo/zip/refs/tags/v1.19.36)。
- [完整修改与构建脚本](tools/Build-Mihomo.ps1)和[内核测试](tests/mihomo/udp_test.go)随 [OneClash 源码](https://github.com/GuyueHermit/OneClash/releases/download/v1.3.5/OneClash-1.3.5-source.zip)提供。所有对 Mihomo 的修改与内核一同按 GPL 第 3 版分发。许可也包含在应用内。

### 2026-12-28 的修改

- `tunnel/tunnel.go` 对虚拟网卡及 SOCKS5 入口发往 Fake IP 的 UDP 443 数据报，在原有 NAT 键中加入虚拟目标地址。隔离不同地址的解析队列和回包映射。同一目标仍顺序发送，其他流量沿用原有逻辑。
- Android 另在 `listener/sing_tun/server_android.go` 的 `buildAndroidRules` 增加条件判断。Android VpnService 已提供有效文件描述符且关闭内核自动路由时，由系统 VPN 负责应用排除和路由配置，跳过需要系统权限的包列表读取。

按 [README 中的构建步骤](README.md#从源码构建)运行脚本。脚本校验源存档，通过 Go overlay 应用上述修改。使用 Go 1.26.12、`-trimpath`、`-buildvcs=false` 和 `with_gvisor` 标签，Windows 关闭 CGO，Android 启用 CGO 并使用 NDK r30。下表为原始压缩包和本次各平台随附内核的 SHA-256。

| 文件 | SHA-256 |
| --- | --- |
| 上游源码 ZIP | `fad45cd58fb5f1633daada332d7441a2f8235f7ae0183261ca80acadd2297f1c` |
| Windows x64 内核 | `dd13951ce64f3abef05aa97b04d60d739434eb90020179dfe014b4d38a67f748` |
| Windows ARM64 内核 | `edc089ffe6ccdb10d2d8680a3a0502551afec9821cc4814b3ced58437dbca0dc` |
| Android arm64-v8a 内核 | `236f19f3a6e9782720315ad722633c9f44f8493774653de6ccb3d1b66c8e7fe8` |
| Android armeabi-v7a 内核 | `f22bcd972fd633be31f66397df9687da262cc52854d3f8bf8ca4499aa679dd85` |
| Android x86_64 内核 | `0a9234904dbb1ae1522ece832cf6841230873b9b71dfe6fd5ccbd95348ae1b67` |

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

## 界面图像

图标、宽幅插图和小头像来自本项目委托人提供的图片，保存在 `assets` 中。上述开源组件的许可证不包含这些图片。素材版权归各自权利人所有，继续使用或分发时请自行确认授权范围。
