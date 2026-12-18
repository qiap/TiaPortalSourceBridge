# TIA Portal Source Bridge v4.18.0

## 选择工具清单

打开看板的「MCP 工具字典 → Agent 工具清单」，选择模式和版本，点击「保存本机清单设置」。断开并重新连接 Agent 的 MCP 服务，必要时重启客户端。原有连接不会被强制断开。下方字典始终显示完整目录。

- 默认 `full` 和自动版本。统一入口保留 4.17.1 的 97 个工具、本机在线联合诊断以及 3 个新入口，默认共 101 项。
- `compact` 在默认配置下列出 24 个常用工具及 3 个发现入口。精简模式包含部分写入工具，仍须遵守原有授权、预检和确认条件。工具数量可能受 V21 工具组配置影响。
- 同时打开不同版本工程时选自动，调用时指定工程完整路径。固定版本时，工具参数与对应引擎一致。V21 使用原生交叉引用和 SD 文档读写，V16–V20 使用本机文件导入。自动精简清单仅直接列出两代通用入口。
- 看板设置只保存在本安装目录的 `mcp-client-catalog.txt`，供不带选项的 `mcp-client` 新进程读取。命令行独立指定时优先使用显式选项。可在看板改回完整、自动。未修改客户端配置、Openness 权限或工具组。

## 单个 Agent 指定

保留原 command。args 示例为 `["mcp-client","--profile","compact","--portal-version","V17"]`。跨版本可省略后两项。独立 stdio 入口可用 `mcp --config <本机配置路径> --profile compact`。版本可填 V16 至 V21。完整模式用 `--profile full`。与此独立的 `response_mode=compact` 控制单次结果中源码的重复返回。

## 发现与调用

1. 调用 `tia_find_tools`，传入 `{"query":"报警","portal_version":"V17"}`。分页时沿用查询条件和返回的 `next_offset`。目录查询不连接博途。
2. 调用 `tia_get_tool_usage`，例如 `{"tool_name":"tia_simulation_download","portal_version":"V21"}`。检查 inputSchema、required 和 access。也可传 project_path 从扩展名确定版本。查询不会执行下载。
3. 仅对 can_proxy 为 true 的工具使用 `tia_call_readonly_tool`。例如 `{"tool_name":"tia_list_process_library","arguments":{"limit":5}}`。代理使用原目标工具的参数校验、审计及版本路由。禁止嵌套、非白名单工具、写入确认和刷新索引。在线操作、编译、写入、恢复及下载只使用专用入口。若 access 为 full，切回完整模式并重连。
4. 对只读查询也要核对目标。缓存与在线诊断不能替代写入前实时回读。固定版本不替代多工程的路径核对。

## 版本差异

- 仿真启动在主引擎需要 project_path 与 confirm，V21 需要 confirm。
- 仿真下载在主引擎需要 project_path 和 instance_name，默认只读预检。V21 需要 ip 和 confirm，拒绝 dry_run=true，默认编译并启动虚拟 PLC。须按目标版本核对参数，不能用实际下载来代替预检。
- 看板后台的工程列表、日志、MCP 状态、气缸历史和浏览器心跳继续以 10 分钟为周期。切换清单不启动新的轮询。
