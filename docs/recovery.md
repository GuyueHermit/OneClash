# OneClash 1.5.0 · 恢复和断线保护

## 接入能力矩阵

下表区分新连接选线、会话恢复和系统断线保护。内核拒绝失效的手选项只对交给该内核的流量有效。重新连接需要时间，且可能失败。对无法验证的系统范围不提供严格保护开关。

| 接入方式 | 正常运行时 | 进程或服务中断后 | 严格保护与退出 |
| --- | --- | --- | --- |
| Windows 系统代理 | 遵守系统代理且未命中例外的应用。外部接管优先 | 正常断开还原原设置。意外退出由独立助手尝试恢复，失败时可能暂留失效端口，下次启动核对归属再恢复。应用自行绕过代理时客户端无法阻止 | 保护不可用。断开后检查原代理设置，冲突时保留外部设置 |
| Windows 仅本地端口 | 明确把连接发到监听端口的程序 | 端口关闭后是否尝试直连由调用方决定 | 保护不可用。断开后由调用方恢复自己的设置 |
| Windows 虚拟网卡 | 服务或管理员进程持有的网卡所接入的流量。网卡的严格路由只在该网卡运行时生效 | 服务失联、网卡消失或系统重启期间可能恢复原路由。服务升级会短暂断开 | 保护不可用。客户端只可停止或重连，未安装常驻阻断策略 |
| Android VPN | 当前用户交给 VPN 的 IPv4 和 IPv6 流量。OneClash 自身排除在外，用于出站、集合获取和恢复 | 仅内核退出时可保留 VPN 设备。应用进程退出或系统撤权时设备可能立即释放。常开 VPN 与阻止绕过由系统管理 | 在一次性 Android 16 AOSP x86_64 核验了系统阻止功能。退出入口为「系统设置 → VPN → OneClash」，先关闭「阻止未使用 VPN 的连接」，再取消「始终开启」 |

系统 VPN 接管不改变订阅的分流含义。主动 DIRECT、局域网规则及显式例外仍按订阅执行。系统阻止绕过的作用是限制受保护应用在 VPN 之外发起连接。VPN 应用自身连接、系统豁免与其他用户或工作资料的流量不在保证范围。

Android 由 [VpnService](https://developer.android.com/reference/android/net/VpnService#isLockdownEnabled()) 的公开接口报告实际常开和阻止状态。撤权后按系统已停用 VPN 处理。退出保护可能立刻恢复原网络，请在可接受该结果时操作。

## 如何选择

- Windows 在「设置 → 常规 → 断线恢复」选择模式。「保护范围」解释当前方式的局限。保留原有 `Reconnect` 偏好和开机自启选项。Android 在「设置 → 断线恢复与严格保护」管理。老数据没有 `reconnect` 时延续默认自动重连。升级不会自行开启常开 VPN、阻止绕过或系统防火墙策略。
- 普通恢复会在内核异常退出时结束会话。Windows 尝试还原属于本次连接的代理设置。Android 结束 VPN。两端等待用户重新连接。主动切换配置、更新服务和正常切网仍可在原来在线时重建当前会话。
- 自动重连在内核异常时有限重试。Windows 按 1、2、3 秒退避，Android 按 1、2、4 秒退避。短时间内密集失败也受重试次数限制。Android 的常开模式由系统管理，会优先于应用内的普通恢复偏好。Windows 重连前再次核对系统代理，发现其他应用接管即停止。
- 「正在恢复」表示正在重试。Windows 选线失效时「已阻止流量」只指明示的组和新连接。Android 在系统确认阻止绕过并保留 VPN 设备且重试用尽时，可点首页状态提示或电源键重试，也可以进入系统设置。「已断开」说明客户端已释放会话，不能据此推断网络被阻止。「保护不可用」说明无法验证严格保护条件。

## 操作和中断

| 触发 | Windows | Android |
| --- | --- | --- |
| 主动断开 | 立即取消启动和重试，排队中的旧操作不能接管。保留外部修改过的设置 | 取消重试，作废旧的授权结果和启动命令，释放设备。若系统常开，先退出系统保护 |
| 切网、唤醒 | 重新检查本地控制器和地址族。稳定变化后按需重载，忽略一次失联 | 持有原 VPN 设备，随网络情况重建内核。重建失败时按恢复偏好处理 |
| 切换订阅 | 验证后热重载，失败回退，主动断开优先 | 优先验证暂存版本与当前规则，失败保留上次可用配置和未生效内容 |
| 服务更新 | 仅已确认的网卡会话会先断开再恢复。取消、退出或较新的断开指令阻止旧任务恢复 | 系统重建 VPN 服务时核对常开或未结束的连接意图。普通恢复不因应用请求自行重连 |
| 退出界面或进程 | 收入托盘保留会话，退出程序释放会话。进程突亡由作业对象回收子进程 | 离开界面保留前台服务。进程终止由系统处理，应用无法承诺重启时间 |
| 被其他程序接管、撤权 | 停止写入其他应用的代理值 | 撤权后关闭自有子进程与描述符，等待重新授权。系统阻止状态需到系统设置确认 |

## 复现范围

Windows 用真实 Mihomo、独立数据目录和代理替身。测试程序会终止自己启动的测试客户端和内核，检查子进程、端口和恢复记录。命名管道失联与网卡服务更新由独立测试进程和控制回调验证。地址族、唤醒为注入事件。没有更改日用系统代理、网卡、DNS 或服务。

```powershell
.\tests\bin\Release\net10.0-windows\OneClash.Tests.exe --recovery
.\tests\bin\Release\net10.0-windows\OneClash.Tests.exe --tunnel
.\tests\bin\Release\net10.0-windows\OneClash.Tests.exe --soak 3600
.\tools\Test-Android.ps1 -Serial emulator-5582 -BootstrapSdk -Regression
.\tools\Test-Android.ps1 -Serial emulator-5582 -BootstrapSdk -SoakSeconds 3600
```

长测参数换成 28800 即运行八小时。Android 每五分钟在 OneClash 与独立测试应用间切换，避免持续后台供流超过 [Android 前台服务时限](https://developer.android.com/develop/background-work/services/fgs/timeout)。仅在可丢弃的 AOSP x86_64 模拟器运行。设备测试脚本支持用 `-AdbPort` 指定专用 adb 服务端口，模拟器编号请按实际情况替换。

## Android 16 隔离系统核验

测试只使用一次性 AOSP x86_64、API 36、开发包 `app.oneclash.sandbox` 和独立应用 `app.oneclash.fixture`。系统的两个开关都由模拟器的设置界面操作。开机时用户无锁屏密码，启动完成后为已解锁状态。没有在实体设备、其他系统版本、工作资料、凭据锁屏启动前或 OEM 后台管理器上核验。

独立应用为每次尝试新建一个**不绑定 VPN 的普通 TCP 套接字**，向模拟器宿主别名 `10.0.2.2` 的随机端口发起带 12 位唯一标识的 HTTP 请求。走 B 时由回环代理返回标记，直达时宿主只在 `127.0.0.1` 上接收并记录编号。每组均比对实际路径和宿主编号。异常或超时记录为请求受阻，缺少测试回报直接失败。对已停止的进程还核对系统开关、进程表和服务日志。这个试验覆盖 IPv4 的受控测试流量，无法据此承诺所有协议、系统例外和所有设备都具备同样的断网效果。

| 触发与观察 | 实际去向 | 如何恢复 |
| --- | --- | --- |
| 无 VPN、连接普通 VPN、开启两项系统保护 | 无 VPN 时直达 2/2，普通 VPN 时 B 2/2，两个开关均开启后 B 3/3。服务读到常开与阻止均为真 | 保持 B |
| 严格模式下明确选 DIRECT，再选 B 并注入地址族变化 | 授权直达 2/2，换回 B 后 2/2。VPN 内的分流仍生效 | 原 VPN 设备保留，内核实际更换 |
| 连续四次终止子进程，自动重试用尽 | 10.70 秒内进入「已阻止流量」，跨过重试与暂停窗口的请求受阻 9/9，宿主收到 0。首页电源按钮可进入弹窗，状态文字另行复测 | 点「重新连接」后 B 3/3 |
| 终止整个测试客户端 | 首次崩溃后系统约 1 秒拉起新实例并重新建立 VPN。约 15 秒后再次终止，跨窗口 25 个编号中 B 5、受阻 20，宿主收到 0。第二次至少 20 秒未自动重启 | 主动打开应用并点击连接，B 2/2。不能承诺系统对连续崩溃的拉起时间 |
| 系统强停测试客户端 | 客户端与内核都消失，两个保护开关仍有效，4/4 受阻，宿主收到 0 | 再次发起连接后 B 2/2 |
| 系统休眠、唤醒、重启 | 电源状态为 Asleep 和 Awake 时各 B 2/2。重启后 boot ID 已变化，系统在 BOOT_COMPLETED 阶段启动 VPN 并建立 tun0，进程号与重启前不同 | 手动启动独立流量夹具后 B 3/3，未手动启动客户端 |
| 应用内点「退出严格保护」，在系统关掉阻止和常开 | 系统释放设备，内核退出，主动退出后直达 2/2。重新连接时两个系统状态均为假，B 2/2 | 关闭保护会恢复原网络 |
| 先后使用系统「断开」「忘记 VPN」 | 断开保留授权，忘记后授权状态为 ignore。两次内核均退出，各有 2/2 预期直达。忘记后首页为「已断开」，再次申请时点取消仍保持断开 | 再次点连接，明确同意后 B 2/2，最后主动停止 |

首次进程崩溃只取了系统日志。该轮探针传入 32 次，超出脚本单批 30 次上限，未运行，未计入转发样本。第二次采用上表的 25 次。休眠、崩溃和重启是模拟器里的真实系统动作，网络地址族变化由回调注入。

### 修正首页重试提示后复测

初稿「点此重试或退出保护」只有相邻的电源按钮能用。新增 `-Action prompt` 在初稿报「retry prompt is not clickable」。改为整块两行文字可点，在点按时再次核对服务实例与连接状态。打开、关闭弹窗均不会自动连接。用界面检查和实际触控分别验证了以下操作。

- 在同一台一次性模拟器关闭两个系统开关时，未连接的两个编号均直达，连接后两个编号均经 B。启用系统常开与阻止后 B 2/2，主动选 DIRECT 直达 2/2，重新选 B 并注入切网后 B 2/2。
- 连续四次终止内核，10.34 秒后进入「已阻止流量」。从第一次终止前到暂停后，20 个编号中 B 7、连接异常 3、超时 10，直达端收到 0。执行 `-Action prompt` 验证重试和退出入口，关闭弹窗仍阻止。再点提示文字和「重新连接」，B 3/3。
- 终止整个客户端，跨窗口 22 个编号中 B 7、受阻 15。等到崩溃后第 20 至 23 秒另测 8 个，全部受阻，两批直达合计 0。至少 25 秒没有自动拉起客户端，不能依赖固定的自动恢复时间。手动打开时显示「未连接」，服务未运行时可到系统 VPN 设置核对保护状态。点电源连接后 B 2/2。主动关闭两个系统开关并停止，直达对照 2/2。

### 复测系统保护

只在一次性、没有用户订阅的 API 36 模拟器上运行。先确认普通模式直达对照有效，再在系统 VPN 设置里手动为 OneClash Sandbox 启用常开和「阻止未使用 VPN 的连接」。将下面的设备编号改为当前一次性模拟器的编号。测试动作只编入 `-EmulatorCheck` 测试包。

```powershell
$device = @{ Serial = 'emulator-5582' }
.\tools\Test-Android.ps1 @device -BootstrapSdk -PrepareProtection
.\tools\Test-Protection.ps1 @device -Expect DIRECT -Samples 2
.\tools\Test-Protection.ps1 @device -Action start
.\tools\Test-Protection.ps1 @device -Expect B -Samples 2
# 手动启用上述两个开关
.\tools\Test-Protection.ps1 @device -Action check
.\tools\Test-Protection.ps1 @device -Action direct
.\tools\Test-Protection.ps1 @device -Expect DIRECT -Samples 2
.\tools\Test-Protection.ps1 @device -Action proxy
.\tools\Test-Protection.ps1 @device -Action roam
.\tools\Test-Protection.ps1 @device -Expect B -Samples 2
.\tools\Test-Protection.ps1 @device -Action exhaust
.\tools\Test-Protection.ps1 @device -Expect BLOCKED -Samples 4
# 检查提示本身能打开重试与退出入口，关闭弹窗后仍然受保护
.\tools\Test-Protection.ps1 @device -Action prompt
# 在应用内重试，也可运行下一行
.\tools\Test-Protection.ps1 @device -Action retry
.\tools\Test-Protection.ps1 @device -Expect B -Samples 3
```

在第二个 PowerShell 窗口同时运行 `-Expect Guarded -Samples 25`，再在第一个窗口执行 `-Action crash` 或 `-Action exhaust`，覆盖中断前后。Guarded 仅接受 B 或明确的连接异常，且宿主不能收到任何编号。用模拟器系统操作复测强停、休眠与重启。系统重启后先观察 VPN 自启动，再启动独立夹具 `app.oneclash.fixture/.Fixture`，运行 `-Action check` 和 `-Expect B`。若设备没有自动重连，先测阻止效果，再主动连接。结束时通过应用入口关闭系统阻止和常开，执行 `-Action stop`，复测 `-Expect DIRECT`。系统撤权需另在普通连接时从设置中点「忘记 VPN」。
