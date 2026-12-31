# Windows 外部适配器协议 v1

限普通用户、本机 TCP 和已明确授权的本机 HTTP 转发目标。适配器与内核是独立程序，进程隔离不提供沙箱。未核实发布者身份的程序可以获得当前用户的文件和网络权限。不要安装来源不明的扩展。订阅、更新清单和网页不能注册扩展。管理员与 SYSTEM 路径拒绝此入口。

## 生成和安装

在 Windows x64 上使用 PowerShell 7.2 和 Go 1.22 或更新版本。两份 Go 源文件各自独立构建，只用标准库。请指定一个新的目录。

~~~powershell
$out = Join-Path $env:TEMP ('oc-' + [guid]::NewGuid().ToString('N'))
.\docs\engine-api\v1\Build-Example.ps1 -OutputDirectory $out
Get-FileHash "$out\*.zip"
~~~

生成时随机分配一个 engineId。打开「设置 → 维护与关于 → 内核管理 → 安装外部适配器」，选择 v1.0.0.zip，核对来源和摘要，确认信任。清单只说明包内一致性，作者身份需通过独立渠道验证。安装后默认不执行。启用「本地端口」与「规则」，使用单一 MATCH 指向本机无认证 HTTP 节点或指向该节点的手选组，再从扩展管理页切换。目标端口必须在 1024 到 65535 之间，且不能是业务或候选监听端口。仅在隔离环境使用本示例。

v1.0.1.zip 是可升级版本。v1.0.2.zip 故意返回错序编号，用来验证失败时保留旧线路。回滚从版本列表选择旧版。停用与移除前先解除全局及各订阅的引用。相同 ID 与版本禁止覆盖。此版不能从扩展目录自动发现程序，也不支持静默升级。

## 包与调用

扁平 ZIP 最多 128,000,000 字节，仅含 UTF-8 的 [manifest.json](manifest.schema.json)、adapter.exe 和 engine.exe。清单最多 4096 字节，两个 PE 各不超过 64,000,000 字节。禁止路径、链接、重复字段和未声明文件。按目标 CPU 核验两个 PE。解析器区分大小写。宿主按安装时确认的整包摘要和各文件 SHA-256 锁定版本。

宿主在新工作目录中启动 adapter.exe --stdio。使用换行分隔的 UTF-8 JSON-RPC 2.0，单帧含换行最多 16384 字节，嵌套深度最多 8。单个适配器只处理一代计划，最多一个未完成请求，直接响应，不接受主动通知。标准错误仅用作独立日志通道。收到 EOF 即取消整代。超过 6 秒、响应过大、协议错误或进程退出会中止准备并回收子进程树。

~~~json
{"jsonrpc":"2.0","id":1,"method":"hello","params":{"generation":"<64位随机小写十六进制>","data":{"protocol":1}}}
~~~

每个响应带相同的 jsonrpc 和整数 id，result.generation 原样回显本次代号。支持可选响应字段。返回 error 时该计划失败，建议使用 -32601 表示未知方法，-32602 表示参数不支持。宿主不会向用户透传适配器错误文本。

|id|调用|params.data|result 额外字段|
|---|---|---|---|
|1|hello|protocol|protocol、engineId、version、adapterId、adapterVersion、capability 与清单相同|
|2|prepare|listen 和 target，均为整数端口|config 为不含 NUL 的 1 到 4096 字符文本|
|3|close|空对象|closed 为 true，此后以 0 退出|

宿主只向适配器提供端口信息。计划不能指定环境变量、可执行路径或额外参数。配置写到会话目录的 input.cfg。宿主依次执行 engine.exe --version、--check input.cfg 和 --serve input.cfg。版本首项必须是与清单相同的完整版本文本，校验成功返回 0。监听必须绑定 127.0.0.1，宿主检查进程、端口归属和 SOCKS5 无认证握手，再交接入口。停止时宿主回收 Job Object 及会话目录。用户需信任内核确实执行所声明的转发语义。

示例配置为 FORWARD <监听端口> VIA <本机代理端口>。HTTP 原样转交给所选本机代理，SOCKS5 TCP CONNECT 通过该代理的 HTTP CONNECT 建立。只供短连接测试。没有 UDP、TUN、系统代理接管、任意订阅格式转换、权限代理或控制器转发。

## 验证

~~~powershell
.\tools\Build.ps1 -BootstrapSdk -EngineCheck
~~~

构建后才生成 ID。测试驱动加载与安装包相同的应用程序库，调用与界面共用的静态核验、安装、切换、禁用和卸载方法。测试会比较三个已发布文件的前后摘要。此步骤未操作已安装的窗口，未安装系统服务。证据见构建目录的 evidence/frozen.json 和 extension.txt。
