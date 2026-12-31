# 1.8.2 回环样本与对照索引

本地 Windows x64，build 26300，Route4 v1.19.36。使用已校验的内置内核、独立数据目录、回环监听、关闭 TUN、受控的不可用回环上游和保留后缀随机子域。无外部解析。计时包含建套接字及完整请求，单位为毫秒。详见[实验条件及限制](dns-182.md)。

每行 1,000 个独立随机名字，分位数按最近秩取值。disabled 关闭全局及 DNS IPv6，pool-requested 开启两项并提供池。两组均提交地址池配置。当前环境无可用 IPv6 源，后者仍未合成 AAAA。所有响应 RCODE 为 0，9501 表示未得到所查类型，未计为超时。各组超时、取消、错误、≥1 秒及 11–13 秒样本数均为 0。此处没有系统应用查询或活动 TUN 的延迟数据。

|配置|类型|传输|有答|空答|P50|P95|P99|最大|
|---|---|---|---:|---:|---:|---:|---:|---:|
|disabled|1|UDP|1000|0|0.2481|0.3515|0.4239|6.7956|
|disabled|28|UDP|0|1000|0.2347|0.3181|0.4128|0.8618|
|disabled|64|UDP|0|1000|0.1829|0.2576|0.3264|0.4228|
|disabled|65|UDP|0|1000|0.1775|0.2624|0.3250|0.4060|
|disabled|1|TCP|1000|0|0.3323|0.4969|0.6754|1.9263|
|disabled|28|TCP|0|1000|0.3258|0.4757|0.5929|0.8595|
|disabled|64|TCP|0|1000|0.2750|0.4096|0.4963|0.7683|
|disabled|65|TCP|0|1000|0.2728|0.3772|0.5035|0.6032|
|pool-requested|1|UDP|1000|0|0.2378|0.3750|0.4815|6.2330|
|pool-requested|28|UDP|0|1000|0.2270|0.3458|0.4281|0.5924|
|pool-requested|64|UDP|0|1000|0.1767|0.2645|0.3584|0.6532|
|pool-requested|65|UDP|0|1000|0.1709|0.2608|0.3522|0.4437|
|pool-requested|1|TCP|1000|0|0.3727|0.6614|1.0037|1.6561|
|pool-requested|28|TCP|0|1000|0.3631|0.5850|0.8261|1.3534|
|pool-requested|64|TCP|0|1000|0.3130|0.4813|0.6280|1.1413|
|pool-requested|65|TCP|0|1000|0.3103|0.4635|0.6302|1.3994|

## 每组最慢的一条原始脱敏记录

下列子集仅用于复核最大值和状态。完整批次用 `--dns-loopback 1000` 生成，随机标识与时间不会重复。

```jsonl
{"phase":"disabled","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"7899532ed4a3432a90d85c0e76567b3b","Type":1,"Path":"UDP","Code":0,"Ms":6.7956,"Count":1,"Types":[1],"Rcode":0,"physical":"unverified"}
{"phase":"disabled","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"47e7f72ac5bd4a80b0578593fe501eb9","Type":28,"Path":"UDP","Code":9501,"Ms":0.8618,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
{"phase":"disabled","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"4d6d8c5b2e6849c4bc49aa7444cd6ed3","Type":64,"Path":"UDP","Code":9501,"Ms":0.4228,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
{"phase":"disabled","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"2fd09e0518804b718564852412869fec","Type":65,"Path":"UDP","Code":9501,"Ms":0.406,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
{"phase":"disabled","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"f315e6601d7e44c3ac20dce6fdce4571","Type":1,"Path":"TCP","Code":0,"Ms":1.9263,"Count":1,"Types":[1],"Rcode":0,"physical":"unverified"}
{"phase":"disabled","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"03b2fd6d224d4a3f98c992cf649296f2","Type":28,"Path":"TCP","Code":9501,"Ms":0.8595,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
{"phase":"disabled","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"ca933681a17141918a5d66d2e60bfce6","Type":64,"Path":"TCP","Code":9501,"Ms":0.7683,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
{"phase":"disabled","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"44e1090bd5864408b6f3699c5d66a6ea","Type":65,"Path":"TCP","Code":9501,"Ms":0.6032,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
{"phase":"pool-requested","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"2d63201cf2ce4e298e79c2a183cc5ded","Type":1,"Path":"UDP","Code":0,"Ms":6.233,"Count":1,"Types":[1],"Rcode":0,"physical":"unverified"}
{"phase":"pool-requested","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"31ebc8d6369149238a37ca23392ba3c2","Type":28,"Path":"UDP","Code":9501,"Ms":0.5924,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
{"phase":"pool-requested","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"675d204f1f9d4f5d888c246790918b2e","Type":64,"Path":"UDP","Code":9501,"Ms":0.6532,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
{"phase":"pool-requested","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"1cbfab0fee524b069290225020446814","Type":65,"Path":"UDP","Code":9501,"Ms":0.4437,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
{"phase":"pool-requested","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"9b6f0b57225f4e549bc66ce4e7335a6b","Type":1,"Path":"TCP","Code":0,"Ms":1.6561,"Count":1,"Types":[1],"Rcode":0,"physical":"unverified"}
{"phase":"pool-requested","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"00edbb4a418d417db1ea861b53127d46","Type":28,"Path":"TCP","Code":9501,"Ms":1.3534,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
{"phase":"pool-requested","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"17f489b31b1f4f439a17276506780c1a","Type":64,"Path":"TCP","Code":9501,"Ms":1.1413,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
{"phase":"pool-requested","version":"1.8.2","core":"v1.19.36 · OneClash Route4","Id":"75d7d759b3a84a6099da0ba00a6726b1","Type":65,"Path":"TCP","Code":9501,"Ms":1.3994,"Count":0,"Types":[],"Rcode":0,"physical":"unverified"}
```

## 受控回环上游

另在同一固定内核上使用本地 UDP 解析器。测试进程只绑定回环，关闭 TUN，禁止默认转发。客户端分别经 UDP 和 TCP 发 11 种请求，每个配置共 22 条。三个配置合计 66 条，传输间没有状态或记录数差异。所有名称均在保留的 invalid 后缀下随机生成。

|上游场景|类型|redir-host 和 Fake-IP 排除区|Fake-IP 合成区|
|---|---|---|---|
|仅 A|1、28|A 有答，AAAA 空答|A 合成，AAAA 空答|
|仅 AAAA|1、28|A 空答，AAAA 有答|A 合成，AAAA 空答|
|双记录|1、28|两类均有答|A 合成，AAAA 空答|
|空答|1、64、65|三类均空答|A 合成，64、65 空答|
|NXDOMAIN、SERVFAIL|1|分别返回 RCODE 3、2|A 合成，未查询上游|

合成区未观察到上游请求。排除区和真实解析能收到受控 AAAA，说明在本环境中真实 AAAA 与虚拟池是两项不同的能力。此对照不包含应用解析、连接或物理出口。

## 观察端证据

|位置|本轮证据|判定|
|---|---|---|
|Route4 DNS 回环|上表和测试用例|仅本地语义通过|
|CLI 无目标|退出 3、标准输出无样本|通过|
|适配器和路由|脱敏合成夹具、只读路由表|真实双栈未验证|
|DNS Client、TUN、WFP|无同步事件|未知|
|独立物理出口、权威解析、代理和目的站|无四路正对照或双侧日志|未验证|
|时序和观察端导入|合成成功、缺失、重复、泄漏记录|仅判定工具通过|
