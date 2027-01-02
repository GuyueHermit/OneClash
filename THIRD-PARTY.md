# OneClash 的第三方组件

## Mihomo v1.19.36

Windows 和 Android 随附 [MetaCubeX/mihomo 官方正式版](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.36)的原始可执行文件。两个平台均未修改或重新编译 Mihomo。进程通过标准输入接收配置，OneClash 使用本机鉴权 [REST API](https://wiki.metacubex.one/api/) 控制它。

- [上游代码](https://github.com/MetaCubeX/mihomo/tree/v1.19.36) · [对应源码存档](https://github.com/GuyueHermit/OneClash/releases/download/v2.0.0/mihomo-v1.19.36-source.zip) · [GPL 第 3 版全文](vendor/LICENSE-mihomo.txt)
- [下载与校验脚本](tools/Build-Mihomo.ps1)根据[文件清单](vendor/mihomo.json)核对归档和解压后的 SHA-256。用户选装其他正式版时，源码与许可证见对应的 [Mihomo 发布标签](https://github.com/MetaCubeX/mihomo/releases)。
- Android 的 [VPN 接入组件](android/vpn/)独立编译，处理 VpnService 网卡和本机转发。它按 GPL 第 3 版分发，使用 Go 1.26.12 和 NDK r30。[依赖版本](android/vpn/go.mod) · [组件声明与许可](vendor/NOTICES-AndroidVPN.txt) · [构建脚本](tools/Build-VpnAdapter.ps1)

| 文件 | SHA-256 |
| --- | --- |
| 上游源码 ZIP | `fad45cd58fb5f1633daada332d7441a2f8235f7ae0183261ca80acadd2297f1c` |
| Windows x64 内核 | `2f36ba5c4168001334f949a3017a6baed7a31dafe106a0d5ac3f492eb1cebcad` |
| Windows ARM64 内核 | `f1ba16dab497f398c0117555eaffce0f63aee952353fa731ebee71c7f82572fd` |
| Android arm64-v8a 内核 | `c6ed981640f62fe43befc6c455558c1b594869ee152199764465ef9b660f0f40` |
| Android armeabi-v7a 内核 | `91a26b797fbb54c9a9734f3e0eb3b2ff6e5f68232dcf1758753b400630a86a2b` |
| Android x86_64 内核 | `96f027fccdbd5e53f00b124a4f177b4547f7204cc0f8806628225aa935be83eb` |

## GeoIP、GeoSite 与 ASN 数据

Windows 与 Android 随附 [MetaCubeX/meta-rules-dat 的 2026-12-28 快照](https://github.com/MetaCubeX/meta-rules-dat/tree/5c441ce8182db57b8b7ae07faf36e5a95505a419)。文件内容保持原样，`GeoLite2-ASN.mmdb` 以 Mihomo 使用的名称 `ASN.mmdb` 分发。构建时使用[版本与 SHA-256 清单](vendor/geodata.json)校验文件。各上游的归属与许可见[随包声明](vendor/NOTICES-geodata.txt)。

IP 数据来自 [Loyalsoldier/geoip](https://github.com/Loyalsoldier/geoip) 与 [xishang0128/geoip](https://github.com/xishang0128/geoip)，上游采用 [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/)。This product includes GeoLite2 data created by MaxMind, available from [MaxMind](https://www.maxmind.com/). 使用和再分发时请遵守 [GeoLite 条款](https://www.maxmind.com/en/geolite/eula)，及时更新和移除旧数据。域名分类包含 [v2fly/domain-list-community](https://github.com/v2fly/domain-list-community) 与上游列出的其他来源。

## SnakeYAML 2.7

Android 通过 [SnakeYAML](https://repo.maven.apache.org/maven2/org/yaml/snakeyaml/2.7/) 安全构造器解析 YAML。使用 [Apache License 2.0](vendor/LICENSE-SnakeYAML.txt)，APK 内含许可文件。Java 和 JNI 代码、依赖摘要与打包参数见 [Android 构建脚本](tools/Build-Android.ps1)。

## YamlDotNet 18.1.2

YAML 解析与序列化使用 [YamlDotNet](https://www.nuget.org/packages/YamlDotNet/18.1.2)。[MIT 许可全文](vendor/LICENSE-YamlDotNet.txt)随客户端内嵌。版本与内容摘要见 NuGet 锁文件。

Windows 通过 [ZstdSharp.Port 0.9.1](https://www.nuget.org/packages/ZstdSharp.Port/0.9.1) 读取 MRS 规则集。[MIT 许可](vendor/LICENSE-ZstdSharp.txt)随客户端内嵌。

## .NET 10 与 Windows Desktop

使用 [.NET SDK 10.0.405](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0) 构建。离线安装包包含对应架构的 Windows x64 或 ARM64 .NET 与 Windows Desktop 10.0.16 运行时，桌面程序从安装目录直接加载。虚拟网卡服务组件独立运行。通过 [System.ServiceProcess.ServiceController 10.0.16](https://www.nuget.org/packages/System.ServiceProcess.ServiceController/10.0.16) 实现 Windows 服务生命周期管理，使用 .NET 的 MIT 许可及第三方声明。

[.NET 许可](vendor/LICENSE-dotnet.txt) · [Windows Desktop 许可](vendor/LICENSE-WindowsDesktop.txt) · [第三方声明](vendor/NOTICES-dotnet.txt)

「设置 → 维护与关于 → 开源许可」可离线阅读以上许可。运行时使用的第三方网络服务由用户选择的订阅、测速地址、DNS 和 GEO 配置决定。内置的可选下载测速使用 [Cloudflare Speed Test](https://github.com/cloudflare/speedtest) 的测试端点。

## Windows 安装程序

使用 [NSIS 3.13](https://nsis.sourceforge.io/Download/) 和 Modern UI 2 生成每用户安装程序。编译器 ZIP 的 SHA-256 为 `ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8`。NSIS 及其 LZMA 压缩组件的版权和许可见 [NSIS 许可全文](vendor/LICENSE-NSIS.txt)。[上游源码](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/)和[安装脚本](tools/Setup/OneClash.nsi)可供查阅。

## 界面字体

Windows 与 Android 的正文、标题、按钮和输入框统一使用 [荆南麦圆体 KN Maiyuan](https://github.com/maoken-fonts/KNMaiyuan) 的原版 KNMaiyuan-Regular.ttf（SHA-256 94ea78c51086b1ea58c1744784b2335dea2c5ef1c5193b80e02c7d46b8e0283f）。Windows 的 OneClash 字标另外使用 [Fredoka](https://github.com/google/fonts/tree/main/ofl/fredoka) 的 555 字重、100 字宽 ASCII 子集 OneClash Pebble；Android 字标同样使用荆南麦圆体。两款字体均按 SIL OFL 1.1 提供，详见[麦圆体许可](assets/fonts/OFL-Maiyuan.txt)和 [Fredoka 许可](assets/fonts/OFL-Fredoka.txt)。Windows 构建直接嵌入成品，Android 随 APK 打包字体文件，不安装系统字体。

## 界面图像

桌面图标、早期宽幅原图与小头像来自本项目委托人提供的素材，保存在 `assets`。新版静态立绘以这些图像为参考，使用内置图像工具制作，选用委托人确认的彩铅稿和对应的夜间配色。详见[插画记录](docs/illustration.md)。上述开源组件的许可证不包含图像。素材版权归各自权利人所有，继续使用或分发时请自行确认授权范围。
