# OneVPN 脱敏参考结构

这两份 YAML 只定义输入结构。占位符不能用于登录。运行测试时在隔离目录内生成新身份、临时证书与本地服务，测试后清理。不要把模板直接交给代理程序。

来源为 OneVPN v2.7.1 的 Git 对象。仅维护时需要读取该仓库。脚本先核对对象，再选取常量、纯配置函数和规则名。它不会导入 OneVPN 的模块、调用安装程序或向仓库写入文件。

| 参考文件 | Git 对象 |
|---|---|
| profiles.py | d9b44deb5387eda5b1f7abb78c6d3db36b83614f |
| downloads.py | d8752fd28c2499c34638500350e0df384dfd8e99 |

使用 Python 3.11 以上版本及 PyYAML 6.0.3，在 OneClash 根目录运行以下命令。第一条以只读方式核对规范化模板。维护参考版本时先审查代码，再用额外参数 `--write` 重生成两份模板，人工核对差异和结构摘要。第二条不需要 Python。

```powershell
python -B tests/fixtures/onevpn/reference.py ..\OneVPN
.\tests\bin\Release\net10.0-windows\OneClash.Tests.exe --fixture-check
```

| 可替换位置 | 类型与用途 |
|---|---|
| proxies[].server、sni、servername、port | 回环地址、临时证书名、整数端口 |
| proxies[].ports | 用字符串保留首端口和跳端口范围。固定端口另作变体 |
| proxies[].uuid、password、psk、reality-opts.*、公私钥、预共享密钥、ca、cert、key、tls-crypt | 一次性认证材料，字段类型与验证行为不变 |
| proxies[].dns[] | 隧道节点的隔离解析器地址 |
| proxy-groups[].url | 受控 HTTPS 健康服务 |
| dns 中各类解析器 | 等价本地 HTTPS 服务、系统分组，保留路由后缀与顺序 |
| rule-providers.*.url | HTTPS 本地镜像，保留 HTTP 提供器、DIRECT、MRS、行为与更新间隔 |

模板选择双栈、默认检测、广告过滤及一个允许例外。基准条件保留 Hysteria 2 跳端口，检测全部、关闭、指定列表和固定端口另验。两种 Naive 使用相同地址和端口，按传输类型区分。完整模板保留 HTTPS CONNECT 的 UDP 同条件拒绝。

MRS 字节样本固定在 tests/ProfileContracts.cs。使用未修改的 Mihomo v1.19.36 执行 `convert-ruleset <domain|ipcidr> text <source> <target>`。每项占一行，UTF-8 编码，用 LF 换行。可用对应的 mrs 输入转换命令反查。

| 名称 | 行 |
|---|---|
| onevpn-geosite-cn | +.inside.test、exact.local.test |
| onevpn-geoip-cn | 192.0.2.0/24、2001:db8:42::/48 |
| onevpn-proxy-web | +.business.test、+.double.invalid、probe.invalid |
| onevpn-ads | +.denied.test、+.ads.invalid、+.double.invalid |

现场正文摘要只比较同一轮的各阶段，模板摘要按 LF 和 UTF-8 计算。公共双线路、历史简化样例、原格式专项的编号分开计算。
