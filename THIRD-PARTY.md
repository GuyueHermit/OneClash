# OneClash 的第三方组件

## Mihomo v1.19.36

OneClash 将 MetaCubeX 发布的原始内核压缩包嵌入桌面客户端。校验、解包后，Mihomo 作为独立子进程运行。OneClash 使用标准输入传递配置并通过回环地址的 [REST API](https://wiki.metacubex.one/api/) 管理进程。Windows 版本使用上游二进制文件。Android 版使用同版本源码和下述适配。

- [官方发布页](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.36) · [Windows amd64-v1 原始压缩包](https://github.com/MetaCubeX/mihomo/releases/download/v1.19.36/mihomo-windows-amd64-v1-v1.19.36.zip)
- [GPL 第 3 版全文](vendor/LICENSE-mihomo.txt) · [对应版本源码与构建文件](https://github.com/MetaCubeX/mihomo/tree/v1.19.36) · [官方源码存档](https://codeload.github.com/MetaCubeX/mihomo/zip/refs/tags/v1.19.36)
- 发布目录提供同版本 [Mihomo 源码副本](https://github.com/GuyueHermit/OneClash/releases/download/v1.3.0/mihomo-v1.19.36-source.zip)，依赖见其中的 `go.mod` 和 `go.sum`。单独下载 OneClash 客户端源码时可使用上面的官方存档。

| 文件 | SHA-256 |
| --- | --- |
| Windows x64 官方 ZIP | `a8d1ed596cf647bcc6075a4b277c75b5a11335e4c8d894efc3d663c412f99da1` |
| Windows x64 内核 | `2f36ba5c4168001334f949a3017a6baed7a31dafe106a0d5ac3f492eb1cebcad` |
| [Windows ARM64 官方 ZIP](https://github.com/MetaCubeX/mihomo/releases/download/v1.19.36/mihomo-windows-arm64-v1.19.36.zip) | `814bfafc43d5d5ddc51b7cf9d8c97f8a083a84b8ba9aab1a002d6ca4a69a96ed` |
| Windows ARM64 内核 | `f1ba16dab497f398c0117555eaffce0f63aee952353fa731ebee71c7f82572fd` |
| 上游源码 ZIP | `fad45cd58fb5f1633daada332d7441a2f8235f7ae0183261ca80acadd2297f1c` |

### Android 版 Mihomo 的修改

2026-12-28，OneClash 在 `listener/sing_tun/server_android.go` 的 `buildAndroidRules` 增加了条件判断。当 Android VpnService 已提供有效文件描述符且关闭内核自动路由时，由系统 VPN 负责应用排除和路由配置，跳过需要系统权限的包列表读取。该修改与 Mihomo 一样按 GPL 第 3 版分发。

[完整适配与构建脚本](tools/Build-MobileEngine.ps1) 使用 Go 1.26.12、Android NDK r30、CGO、`with_gvisor` 和 Go overlay 生成三个架构的独立进程。原始源码保持不变。使用上表的源码压缩包和 [OneClash 对应版本源码](https://github.com/GuyueHermit/OneClash/tree/v1.3.0) 即可查看并重新构建。APK 内含 `LICENSE-mihomo.txt`。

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
