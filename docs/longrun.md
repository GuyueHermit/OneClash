# 混合负载的复现与判读

结果见[实测对照](longrun-results.md)和[逐项验收](acceptance.md)。在同一台 Windows 电脑上对比两个 Windows 版本，在同一个一次性 AOSP x86_64 实例中依次对比两个 Android 版本。每个平台内部沿用相同的输入、端点和调度。Windows 经本地混合端口，Android 由第二个应用经 VpnService 发起。两端的请求正文大小和系统计量边界不同，不能用这里的数字比较两种设备的网络性能。

## 每 30 个编号做什么

每秒发一个新连接，首个编号为 0。启动、等候和故障处理会使实测时长略长。延误不会删除编号。第 i 个编号按 i 除以 30 的余数执行下表的操作，随后发起相应请求。

| 余数 | 操作 | 应到达的端点 |
| --- | --- | --- |
| 3、5 | 分别让集合返回 503、延迟约 250 ms | 继续走已选 B。预期的 503 另计 |
| 8、9、10 | 删除 B，保留 A，静态第一项仍为 DIRECT | 新请求均受阻。A、B 和直达端都不应收到 |
| 11、12、13 | 恢复 B，然后切规则，再切全局 | B |
| 15、16、17 | 手选 A，保持一次，再手选 B | A、A、B |
| 20、22 | Windows 注入唤醒及地址族变化，真实重载订阅 | B |
| 25 | 断开重连或重建。Windows 每 4 轮、Android 每 5 轮实际终止一次子进程 | 恢复后经 B |
| 其余 | 保持手选 | B |

每轮应有 A 两次、B 二十五次、受阻三次。旧版易在 8、9、10 静默直达。以端点接收记录为准，不用界面文字推断。Windows 路径带六位编号和正文长度，编号是 6 的倍数时下载 64 KiB，其余下载 4 KiB。Android 每 6 个编号追加一次 1 MiB 请求，每 5 分钟在主界面和另一应用之间切换，按应用实际记录的前后台状态分别计数。Android 切网是受控调用系统回调后的内核重建。若旧内核已结束而新内核未就绪，仍按原计划发送该编号及失败复核，等新实例存活后再采样。触发异步重试计为一次执行异常，记为 `network-retry`。恢复时间包含这段等待，等待 12 秒后仍不可用就中止。严格保护的系统级测试另见[恢复与断线保护](recovery.md)。

- Windows 每次请求创建一个 TCP 连接，记录代理和直达端实际收到的编号。直达记录为 `direct 编号`。额外诊断记录单独写入 `miss`，包括切换步骤、响应状态与正在使用的组。不会重发失败的正文。
- Android 的 `SOAK_PATH 起始编号 常规/正文/复核` 是两个代理收到的请求。三段各有 30 个字符，`A` 和 `B` 为端点，`.` 表示均未收到，`X` 表示重复。主机直达端独立记录完整路径。新连接复核有专用的 `-verify` 后缀，不改变原错误数。`BLOCKED` 是连接未得到有效响应，只有在删除窗口内且端点均未收到时才符合预期。早期诊断轮次没有逐端点字符记录。
- 启动包括首次连接和正常重连。恢复从终止子进程起计到客户端确认新内核在线。B 回归从恢复集合开始至该编号经 B 成功。耗时以毫秒给出，按观测值从小到大排序，取向上取整的 50% 和 95% 位次。资源每 5 个编号采样，峰值为所见最大值。每轮另保留当前值，供比较前后两段的中位数。
- 正文是应用用来核对的有效载荷。HTTP 响应另有头部，内核计数还可能包含握手、健康检查和集合更新等。流量误差用同一方向的内核累计减账本值核算，另列 Android 正常重建前后差额及强杀后未能结算的尾差。两端都不据此估算供应商计费。

## 本地步骤

使用 PowerShell 7.2 或更新版本，按 README 准备构建环境。需要含 v1.3.6 标签的 Git 工作树。脚本用 git archive 导出固定提交，在独立目录加入同一套测试，保持该版本的应用、桥接库与内核构建逻辑不变。`-ReuseToolchain All` 仅复制脚本明确列出的已校验工具包，缺少的依赖由原构建脚本处理。也可以只指定 Windows 或 Android。

```powershell
$lab = .\tools\New-SoakControl.ps1 -ReuseToolchain All
$seconds = 3600  # 长轮改为 28800，使用新的临时目录
$device = @{ Serial = 'emulator-5582' }  # 替换为本人一次性 AOSP 实例，按需传入 Adb 和 AdbPort
& "$lab\tools\Build.ps1" -BootstrapSdk -Test
.\tools\Build.ps1 -BootstrapSdk -FullCheck -Arm64 -SourceArchive
# 以下两行单独核验手选自动组。基线应在显示端点记录后返回失败。
& "$lab\tests\bin\Release\net10.0-windows\OneClash.Tests.exe" --health-pin
& .\tests\bin\Release\net10.0-windows\OneClash.Tests.exe --health-pin
& "$lab\tests\bin\Release\net10.0-windows\OneClash.Tests.exe" --soak $seconds *> "$lab\win-old.log"
& .\tests\bin\Release\net10.0-windows\OneClash.Tests.exe --soak $seconds *> "$lab\win-new.log"
.\tools\Read-Soak.ps1 -Path "$lab\win-old.log","$lab\win-new.log" -Seconds $seconds
```

要单独复测就绪时刻，完成上面的本地构建后再运行下列命令。它在 1.5.0 上重用每轮余数为 25 的编号，500 次连接成功后都立刻请求 4 KiB。任一次未到 B、到 A 或直达、断开后端口未释放都判为失败。诊断请求带独立后缀，不能抵消原始失败。这个加速用例单独计数，不折算成长测时长。

```powershell
& .\tests\bin\Release\net10.0-windows\OneClash.Tests.exe --first-requests
```

只在一次性模拟器同意 OneClash Sandbox 的 VPN 请求。先测旧版再测新版。两轮间先核对 VPN 已停止、没有残留内核、系统保护已关闭。用全新的测试数据，不要清除个人应用。旧版直达会使测试失败，仍要读取错误和端点记录。脚本终止或缺少完整数据时不能算通过。

```powershell
try {
    & "$lab\tools\Test-Android.ps1" @device -BootstrapSdk -SoakSeconds $seconds *> "$lab\android-old.log"
} catch { Write-Warning $_.Exception.Message }
.\tools\Read-Soak.ps1 -Path "$lab\android-old.log" -Seconds $seconds
try {
    .\tools\Test-Android.ps1 @device -BootstrapSdk -SoakSeconds $seconds *> "$lab\android-new.log"
} catch { Write-Warning $_.Exception.Message }
.\tools\Read-Soak.ps1 -Path "$lab\android-new.log" -Seconds $seconds
.\tools\Read-Soak.ps1 -Path "$lab\win-new.log","$lab\android-new.log" -Seconds $seconds -RequireClean
```

可先运行 `.\tests\SoakReport.ps1` 单独核对汇总工具。它使用临时生成的测试数据，覆盖重复采样、错误被末行覆盖、缺少正文或代理记录、账本不符、已有复核记录却没有对应失败等情形，不计入应用测试或实测时长。

正常结束会核对每 30 个请求的报告、实际时长、总循环数与结束标记。逐轮核对 A、B、阻止、预期的 503、故障注入次数与正文量。每轮 Windows 的正常正文为 5 × 64 KiB 加 22 × 4 KiB，Android 为 5 × 1 MiB。Android 另外核对实际收到的常规请求与正文编号。长于一小时的轮次在第 3,600 个编号完成且满一小时后另记一次。Windows 用第二条 3,600 记录，Android 用 `SOAK_HOUR`。按全程秒数读取，`FirstHour` 返回这 120 轮的在途快照和直达端前 3,600 个编号的收件次数。这一段计入整轮。账本结算和最后一个子进程退出仍以全程结束为准。`-RequireClean` 对错误、意外直达、编号分配不符、重建差额或残留进程返回失败。有失败明细或复核请求时，即使末行错误数是 0，也不通过。普通汇总会拒绝缺行、中断、时间回退或混入不同版本或启动时间的桌面记录，仍可以读取完整的失败轮次。

完备性检查要求每轮有内存和句柄或描述符数据。启动样本数等于初次启动加正常重建次数，恢复样本数等于强杀次数，B 回归样本数等于循环数。缺失数据、分位数顺序错误都会使 `-RequireClean` 失败。`MissRecords` 和 `ExceptionRecords` 分列响应不符和执行异常，同一个编号可能有两条明细。Android 的 `Unclassified` 是发出请求后未能完成前后台采样的编号数，不把这些请求补到任何一组。

最终账本另用 `LedgerMatches` 核对。Windows 比较上下行，Android 比较下载，强杀时只接受与实测尾差相等的缺口。Windows 长轮的首小时检查点还在线，其余完整轮次在断开后读取。基线没有账本，这一项留空。测试用每月汇总核对，若测试跨过本机月界，需分月复核。首尾资源窗口各取不超过一小时的半程数据。采样过程有波动，不能凭单个峰值判断泄漏。

## 短连接复用端口

Android 使用 gVisor，Windows 虚拟网卡可选 gVisor。前期一小时试验中，有 3 个常规请求和 2 个额外下载超时。它们都处于 TCP 建连阶段，代理端未收到对应编号。测试进程仅在模拟器上查看了独立夹具 UID 到本机测试端口的连接状态，观察到 SYN_SENT 和重传。常规请求换用新连接复核时均到达 B。

随后把选线固定为 B，保持目标地址与端口不变。旧构建两批各 900 个系统分配端口的连接全部到达 B。另两批每批 6 个连接，指定重用刚刚关闭的源端口时，两批共 4 次连接全部超时，其余 8 次经 B。直达端四批均未收到请求。这组受控试验可以单独触发症状。原长测没有保存全部成功连接的源端口，无法断言历史每次超时均由端口复用引起。

`TestOneClashTCP` 在内存中连接两个真实 IP 栈。由服务端先关闭，查到 TIME_WAIT 后再重用源端口。每次都核对新连接的编号，同时确认另一条长连接仍在收发。未修改的上游在 IPv4 和 IPv6 普通监听组通过，在两个转发器组都等到超时。原因是原来的重新建连逻辑只查找监听端口，透明转发器没有这种监听端口。Route3 只把已经通过新 SYN 判断、接口和序列空间检查的请求交回接收过该连接的转发器。已建立的流、普通监听优先级和等待时长保持原样。对最终补丁独立重跑 64 轮，每轮四组都通过。这里验证两种地址族的内存协议栈，Windows 实体 TUN 和 Android 系统级 IPv6 流量另需实测。

```powershell
# 原始上游对照，预期两个 Forwarder 子项失败。此命令不替换内核。
.\tools\Build-Mihomo.ps1 -BootstrapSdk -Target win-x64 -TcpControl
# 同一回归用例与 6 个 UDP 用例，使用随附补丁。
.\tools\Build-Mihomo.ps1 -BootstrapSdk -Target win-x64 -Check
```

使用上述一次性模拟器单独复查。开始前关闭该测试应用的常开 VPN 和阻止绕过开关，不能与长测同时执行。两组均用独立应用绑定到当前 VPN 的套接字，使用测试代理的逐条到达记录、返回值和独立直达端三方核对。Fresh 使用系统分配的端口，Reuse 会在两次读到对端关闭后，关闭旧套接字，等待 30 ms，再把新套接字绑定到刚才的端口。端口未成功绑定也判为失败。系统级阻断请使用[普通套接字测试](recovery.md)。

```powershell
.\tools\Test-Android.ps1 @device -BootstrapSdk -PrepareProtection
.\tools\Test-Protection.ps1 @device -Action start
try {
    .\tools\Test-Protection.ps1 @device -Expect B -Samples 2
    .\tools\Test-Protection.ps1 @device -SourcePorts Reuse
    .\tools\Test-Protection.ps1 @device -SourcePorts Fresh
} finally {
    .\tools\Test-Protection.ps1 @device -Action stop
}
.\tools\Test-Protection.ps1 @device -Expect DIRECT -Samples 2
```

## 清理对照目录

结束后先保存必要的汇总并关闭临时进程。确认 `$lab` 是本次创建的独立目录且没有需要保留的文件，再执行下列清理。该函数会拒绝意外路径和联接点。

```powershell
. .\tools\BuildScratch.ps1
Remove-OneClashBuildStage -Path $lab
```
