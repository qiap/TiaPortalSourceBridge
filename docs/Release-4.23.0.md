# TIA Portal Source Bridge 4.23.0

本版优先处理 MCP 突发请求、后台进程恢复和 Openness 白名单。完整清单保留 103 个工具，精简清单保留 27 个。看板的五类周期刷新仍为 10 分钟，手动刷新立即执行。

## MCP 请求与恢复

- 每条管道最多保留 32 个普通在途请求。队列满时，心跳和过载回复共用一个额外位置。超出数量或队列总容量时，仅拒绝该请求，返回原始 ID、错误码 `-32001` 和 `error.data.executed=false`。等待队列超时返回 `-32000` 和相同的未执行标记。可在其他任务完成后只重提被拒的请求。
- 一般只读工程任务最多排队 90 秒。写入、编译、未知操作和工程发现仍限 30 秒。排队时间和已开始执行的超时分别计算。Agent 自身的超时设置也会影响等待时间。
- 同一连接执行长编译、建索引或读取快照时，只有 `ping` 可以越过正在执行和排队的任务。各响应按请求 ID 匹配。初始化和工具列表仍按本连接的顺序处理，工程操作保持串行。服务断开时，客户端会通知 Agent 重新连接。不会自行启动已停止的服务。
- 本地参数序列化失败和有匹配 ID 的只读 RPC 错误不会使后台进程失效。只读进程断开或响应错位时，下一次独立读取可重新建立该进程。原请求不会自动重放。
- 请求执行超时后，先用 `tia_connection_status` 查询 `pending_tool` 和 `late_result`。写入回执不明时，核实工程再显式连接，避免重复导入或保存。
- 各版本分别记录发现失败，退避 5 秒。期间可主动调用一次 `tia_list_open_projects`。若原请求还在运行，先等它结束。此处不增加定时轮询。

## 更新或移动目录后的白名单

1. 在「控制中心 → 本机 MCP 服务 → Openness 权限与白名单」核对 Windows 组和每个已安装版本的程序路径。
2. 程序路径、SHA-256 指纹或 UTC 修改时间不匹配时，确认是本次安装目录，再点「注册白名单」并核对 Windows 授权提示。V16 至 V20 使用各版本的 Whitelist，V21 使用独立引擎和 AllowList。已有的其他程序记录会保留。
3. 点「重新核对」读取登记状态，不发起博途工程扫描。也可以在 64 位 PowerShell 中运行 `.\TrustThisTool.ps1 -CheckOnly`。没有白名单记录时仍可在博途窗口核对访问申请。
4. 登记匹配只说明本机记录和程序一致。实际连接需在对应博途版本打开工程后验证。工具不会自动更改 Windows 用户组。

[西门子 V20 防火墙说明](https://docs.tia.siemens.cloud/r/en-us/v20/tia-portal-openness-api-for-automation-of-engineering-workflows/tia-portal-openness-api/general-functions/tia-portal-openness-firewall) · [西门子 V21 变更说明](https://docs.tia.siemens.cloud/r/en-us/v21/readme-tia-portal-openness/major-changes-for-long-term-stability-in-tia-portal-openness-v21)

## 复验

运行 `tests/Run-Checks.ps1` 进行隔离验证。重点包括同一连接慢任务与排队期间的心跳、快照与工程同时繁忙、满队列心跳、40 个请求的突发负载、取消与排队超时、丢失回执、独立工程进程恢复、版本退避、白名单多条记录匹配，以及看板刷新间隔。离线回归不连接客户项目，不授权实机操作。
