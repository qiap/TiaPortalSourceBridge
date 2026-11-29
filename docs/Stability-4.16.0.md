# TIA Portal Source Bridge 4.16.0 稳定性专项验收

本次以 4.16.0 发布源码为基线，同版本重新构建。可用压缩包 SHA-256 区分本次交付。解压到独立目录后使用 WebDashboard.cmd 或创建快捷方式.bat 启动。使用目标版本工程前，电脑须具备匹配的 Siemens 组件。便携包不分发 Siemens SDK 或驱动。

## 修改与验证范围

| 环节 | 实际修改 | 验证与适用条件 |
| --- | --- | --- |
| 调度与进程 | 看板复用托管 MCP host，校验配置、进程及启动代次。交互请求与后台工作分级，有界排队，排队请求可取消。独立 CLI、stdio 与受托 worker 共同遵守工程占用记录，显式离线快照有独立读取通道。 | 并发客户端、队列拥塞、取消、断连、进程身份变化、操作结果未知等走不同分支。独立进程可以各有自己的 STA 会话。 |
| 连接与恢复 | 按工程和引擎复用 Openness 会话。连接关闭、工程已经关闭或切换时重新检查目标。父进程退出后回收只读 worker。处理中写入保留结果未知记录，供工程师核对。 | 在实际 V17 OP280 工程完成一次授权、连接、读取 PLC。另有离线故障注入覆盖父进程退出、断管和超时。 |
| 索引与依赖 | 原子持久化 catalog 和检查点，合并批次写。复核源戳、内容哈希、失效标记和发布代次。限定内容缓存，校验缓存目录所属工程。查询调用、声明类型和点位地址时给出已解析、过期、缺失及歧义证据。 | classic、V21 各 78 项检查。覆盖断点续建、另一进程置脏、内容损坏、成员改名删除、UDT 修改及跨单元重名。相同路径替换整份同名工程后须强制重建。 |
| S7 会话 | 一条连接同一时刻只有一个在途 PDU。匹配响应引用，超时或错配后使旧会话失效，释放非托管资源，限制挂起的 x86 helper 退出时间。 | 八个并发读取方下峰值在途数由 8 降至 1。超时或响应错配后旧连接额外发包由 1 降为 0。10 万次模拟交换覆盖序号回绕。测试未接入实体 PLC。 |
| 看板 | 集中处理请求时限、取消、相同只读请求合并、目标切换及瞬态读错误退避。日志仅在可见时轮询，空闲降低频率，读取尾部时只扫必要字节。修正日志页变量错误、退出误报、旧请求与新工程混用、同名 PLC 候选误选。 | 32 个并发相同工具目录请求合并为 1 个。浏览器测试覆盖独立响应、超时、切换及单次提交。退出按钮区分请求已受理和结果未知。 |
| 工程写入 | 工程级保护记录已开始及未确定结果。旧版批量 PLC/HMI 清单增加预检、对象备份和回读。逐对象导入失败停止推进。PLC 清单按实际寻址身份去重，同一个块用不同组名或不同导出格式重复出现时，在首个备份或写入前拒绝清单。支持的源码、气缸和已审变更路径继续使用其指纹、编译、回读和保存规则。 | 存量写入按对象类型验证。硬件、HMI、运行值和模拟器缺少共同的回滚/编译语义。详见下文。 |
| MCP 输出 | 保留原有协议和 full/compact 约定。减少为生成文本摘要对同一大结构反复序列化，在条目和字符预算内渲染。 | 对 2 MiB XML 的数字为文本摘要耗时。用户明确请求完整 XML 时仍返回完整结果，缓存、分页和批量查询可降低传输量。 |
| 启动与诊断 | 便携包增加运行组件 SHA-256 清单，启动时检查完整性。保留支持版本的引擎路由。宿主和工程 worker 普通诊断日志按大小轮转。启动看板前校验端口上的程序及配置身份。 | 工程变更与恢复凭证独立保留。完整性用来发现文件损坏、漏拷贝及混版，交付 ZIP 可另外核对 SHA-256。 |

### 工程变更与进程边界

- 经典版及 V21 的旧清单导入均检查目标、保存可导出对象前像，PLC 普通块和 UDT 依组及对象身份回读。V21 还按 Software Unit 核实身份，并要求适用的导入路径取得事务。提交和编译完成后才比对回读。核对失败保留证据。
- XML 批量导入、HMI 编辑、工程级恢复和气缸恢复分别保留各自可用的原始数据。经典硬件操作保存属性、拓扑和计划，V21 硬件写入要求事务。硬件编译是独立操作。单块通用接口仍尊重调用方已有的备份、编译选项。
- 写指令已发送但连接中断、事务提交不确定或回读未完成时，应先查看工程活动和实际对象。CLI 可使用 project-activity 查看记录，人工核对后按工程路径和 operation-id 使用 resolve-operation --confirm 解除指定的已停止操作。只读任务可取消或超时回收。已派发的写入不能靠结束等待推断为撤销。
- 托管 host 最多接入 12 个客户端，每客户端最多 8 个待处理请求。队列上限按字符和等待时间控制，后台任务等待后可获得调度机会。Web 与 CLI 只在可执行文件、PID、启动时间和配置身份相符时复用宿主。工程级互斥在独立进程间仍有效。
- V17 模拟器下载保留预检，V21 按唯一 PLCSIM 网卡和实例 IP 核对。V21 不支持的预检会明确返回。两版均保护下载前编译导致的索引失效。

### 源码定位

| 内容 | 仓库中的主要文件 |
| --- | --- |
| 调度、互斥与退出 | shared/Mcp/HostRequestQueue.cs、ProjectOperationGuard.cs、ProjectWorker.cs、WorkerParentLifetime.cs、CliEngineering.cs、SnapshotDispatch.cs，主/V21 引擎的 PipeTransport.cs 和 ProjectRouter.cs |
| 看板与宿主复用 | src/TiaPortalSourceBridge/Mcp/SharedDashboardHost.cs、McpHostProcess.cs，Web/DashboardLiveData.cs、WebServer.cs，scripts/LocalMcpHost.ps1 |
| 增量索引 | shared/Indexing/ProjectIndexStore.cs、IndexSourceStamp.cs、IndexLookup.cs、CachedBlockRead.cs。两个引擎的 LiveIndexSource.cs 和 ProjectIndexTools.cs |
| S7 与进程内存 | shared/Online/S7Connection.cs，两引擎的 online-helper/Program.cs 及 vendor/PlcS7onlineMsgPump*.cs |
| 工程写入 | shared/Openness/ManifestImport.cs、PlcManifestVerification.cs、SemanticDiff.cs，主/V21 引擎的 PlcImporter.cs、HmiImporter.cs 及对应的 MCP 写入入口 |
| 前端、日志与自检 | web/dashboard-requests.js、execution.js、index.html。shared/Mcp/ToolTextSummary.cs、DiagnosticLogWriter.cs、RuntimeIntegrity.cs。scripts/Build-Installer.ps1 |
| 专项验收 | tests/IndexChecks.cs、S7SessionChecks.cs、ProjectOperationGuardChecks.cs、ManifestImportChecks.cs、Test-DashboardRequests.cjs、Test-DashboardSoak.py、Test-PortableShortcut.ps1、Measure-Stability.ps1 |

## 同机性能数据

| 工作负载 | 原 4.16.0 | 专项构建 | 测量方法 |
| --- | ---: | ---: | --- |
| classic 索引持久化 | 4,836 ms | 1,407 ms | 2,000 个目录对象，48 次持久检查点，3 次中位数，下降 70.9% |
| V21 索引持久化 | 4,252 ms | 1,488 ms | 同样本、相同持久化要求，下降 65.0% |
| 看板读取 16 MiB 日志末 100 行 | 58.818 ms | 0.949 ms | 11 次中位数，预热后测量 |
| 2 MiB XML 的 MCP 文本摘要 | 52.075 ms | 0.438 ms | 11 次中位数，预热后测量 |
| 256 个历史写凭证下获取及释放 100 次工程读租约 | 9,997 ms | 242–541 ms | 同负载对照，不含 Siemens 接口用时 |

日志和摘要数据对比本机原 4.16.0 EXE 与本次打包暂存目录的 EXE。索引指标测量本地元数据的持久化。博途实际导出用时还会受到工程大小、授权等待、磁盘与 Openness 调用的影响。

## 运行测试

- **真实工程**　V17 的 HD2303_OP280-OP3000PLC_V17.ap17。通过 MCP stdio 发现工程约 0.44 秒。用户在博途中允许一次后成功连接，同一会话读取到 PLC_CPU1513 约 0.02 秒。工程连接等待包含人工授权时间。验证操作为读取。同一真实项目的本地目录含 764 个对象。对一个仍有 XML 的过期程序块，批读接口返回 known_stale 及 write_baseline=false。对一个只有目录记录的程序块，接口返回 CACHE_SOURCE_UNAVAILABLE。
- **真实看板进程**　使用独立配置、临时端口，8 路客户端轮流读取构建身份和日志。5 分钟内 10,664 次请求全部成功，中位 15 ms，P95 为 16 ms。进程私有内存 26.9–33.1 MiB，约第 5 秒和结束时均为 32.6 MiB，句柄 425–463。结束请求后检查进程退出。
- **S7 通信夹具**　最终 180.068 秒完成 3,810,304 次模拟交换。用同样的取样顺序，强制 GC 后托管内存从 1,322,856 降至 1,321,224 字节，句柄从 423 降至 413。模拟卡死的实际子进程在约 3.1 秒被回收。
- **版本覆盖**　主引擎与 V21 引擎均构建并运行离线测试。本机已安装的 V17、V18、V21 API 做了本地兼容性检查。真实工程连接覆盖 V17。V16、V19、V20 缺少本机对应安装。
- **复现**　在源码根目录运行 tests/Run-Checks.ps1。使用 tests/Measure-Stability.ps1 -Executable <exe> 可单独对比日志与 MCP 摘要。使用 python tests/Test-DashboardSoak.py <exe> --seconds 86400 可延长看板负载。scripts/Build-Installer.ps1 -PortableOnly 会构建双引擎、运行回归、检查压缩包并测试解压后的启动入口。

## 遗留问题与适用范围

1. 本次有分钟级并发和故障注入数据。连续 24 小时以上、真实多工程切换和厂商驱动长期运行仍需单独验证。内存区间仅代表本次负载。
2. S7 验证覆盖本地模拟响应、封包和 helper 生命周期。真实驱动、网卡重插、设备固件及生产网异常未做现场联测。
3. 工程写入覆盖由接口决定。HMI、硬件与 PLC 程序的备份、编译和保存粒度不同。新建对象缺少可恢复的前像，既有外部资源、不可导出对象和在线操作需要人工核对。发生未知写入结果时先读取目标和活动凭证，确认后再解除占用。工程级凭证不提供整座工程的事务回滚。
4. 可靠的静态依赖覆盖导出文件中显式调用、类型和地址。动态寻址、隐藏接口、无可靠变化戳及外部系统修改需要保守重读或重建。
