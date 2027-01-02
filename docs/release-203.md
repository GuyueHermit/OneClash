# OneClash 2.0.3 发布验证

2.0.3 是界面与交互改进版，同时补上旧版虚拟网卡服务的升级兼容。节点页、订阅页和 Android 字体/卡片布局变化见 [README](../README.md)。

## 发布验证

### 已执行的本地回归（Windows x64）

- 默认回归套件：`PASS 1191 checks`。包含真实 Mihomo 回环、服务与更新校验、README/安装包版本一致性检查，以及 2.0.0、2.0.1、2.0.2 旧虚拟网卡服务的识别、升级和运行时兼容检查。
- WPF 交互回归：`PASS 432 WPF checks`，包含新增的离线追加订阅默认仅添加、当前订阅删除接管提示、新规则默认代理组、连接中重载提示等检查。
- 节点交互回归：`PASS 50 node checks`；键盘交互回归：`PASS 36 keyboard checks`。
- 服务链路回归：`PASS 314 service checks`。

本轮没有 Android 模拟器或真机可执行环境，Android 只做编译、签名和包内容检查；详见下方构建与发布核验。

### 构建与发布核验

完整发布构建、Android 四个正式 APK、Windows 安装器、2.0.2 → 2.0.3 隔离升级验证、更新清单签名与 GitHub 附件核验结果在发布完成后补充到本节。

### 验证边界

- Windows ARM64 为交叉构建和安装器编译检查，未在 ARM64 电脑上运行。
- 未注册真实 Windows 虚拟网卡服务或改动本机路由/DNS；TUN 相关测试使用命名管道与回环替身。
- Android 的 APK 编译、签名与内容校验不等同于真机运行；Android 9、10、11、15、16 等历史覆盖不能替代本版实机复验。
- Windows 安装包未做 Authenticode 签名。
