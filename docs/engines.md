# OneClash 2.0 开发验证

起点 `ebc9be880d99c25c87a9cf23e0d48b67b9e90265` 与 v1.8.2 一致。开发分支不改变正式版下载。实机接管只能在可恢复的独立系统上验证。测试使用随机回环端口及本地 A、B、直连观察器，不使用私人订阅。

## 工作记录

|任务|现有契约|验证方法|状态|
|---|---|---|---|
|B1|Route1 阻止未确认的首包，Route4 绑定成员来源|`tools/Build.ps1 -BootstrapSdk -Test -Arm64 -SourceArchive` 和 `tests/FirstRequest.cs`|基线启动|
|B2、W1、X01、X10|原路径只记录 Mihomo 版本和文件摘要|核验官方发行归档、整包及进程身份，依次升降版本|进行中|
|X04、X07、X08、X09、X11|订阅、节点与规则不能被切换静默改写|`tests/EngineMatrix.cs` 追踪不同接收端、端口所有者与失败恢复|先加回归|
|R1–R3、M1–M2|集合快照、选线保护、独立测速、流量守恒|原 `tests/RouteWindow.cs`、`Measurements.cs`、`Usage.cs` 与新增原版用例分开记录|待验|
|N1–N2、W2、X06|Route3、UDP 443、双栈和高权限服务|需隔离 Windows 与独立物理观察端|未验证|
|A1–A2、X12|独立进程、VPN fd 和 APK 安装链|各 ABI 分别构建，另验同一安装内轮换|待验|

仅发布分支满足所有核心验收后才能替换稳定版。保留 1.8.2 回退路径。
