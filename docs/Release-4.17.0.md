# TIA Portal Source Bridge v4.17.0

## 本版更新

- **看板与桌面图标**　控制中心集中展示工程状态、连接和执行记录。按 `Ctrl+K` 查找功能，按状态或关键字筛选任务。工程检索、I/O、HMI 编辑、仿真和工具字典等页面统一了布局。桌面启动器与看板使用深色底、青色连接线图标。
- **本地 XML / SCL 导入**　V16–V20 新增 `tia_import_local_files`。可在桥接服务所在电脑上选择最多 50 个本地文件，总计不超过 32 MiB。先预检，确认清单后用同一操作编号与签名提交。已有块在写入前备份，导入后统一编译并逐块回读。V21 沿用独立引擎的事务导入流程。
- **索引刷新**　写入后利用回读结果更新受影响的块，将后续索引维护安排在空闲时执行。检索页面可以查看目录、内容覆盖情况和刷新状态。
- **HMI 变量检查**　改进结构体成员和 PLC 变量绑定校验，区分明确的引用错误和缺少校验证据的情况。
- **Codex 接入**　可在看板的 MCP 工具字典中注册本机服务，安装或更新操作指引。已有配置在修改前备份。

## 下载与升级

- [Windows 便携版 ZIP](https://github.com/qiap/TiaPortalSourceBridge/releases/download/v4.17.0/TiaPortalSourceBridge-4.17.0-Portable.zip)　解压到独立目录，双击 `WebDashboard.cmd`。需要桌面图标时运行 `创建快捷方式.bat`。
- [Windows 安装版 EXE](https://github.com/qiap/TiaPortalSourceBridge/releases/download/v4.17.0/TiaPortalSourceBridge-4.17.0-Setup.exe)　可在安装时勾选桌面快捷方式。安装包未进行代码签名。
- [SHA-256 校验清单](https://github.com/qiap/TiaPortalSourceBridge/releases/download/v4.17.0/SHA256SUMS.txt)　可用 PowerShell 的 `Get-FileHash -Algorithm SHA256` 核对下载文件。

升级前请保留原配置和工程备份，等正在执行的任务结束后再退出旧服务。若更换了安装目录，请检查 AI 客户端中的 MCP 启动路径。

## 验证范围

发布检查覆盖两个引擎的构建、离线回归、浏览器交互、便携包启动及文件完整性。本版发布验证未连接生产 PLC，未进行现场写入或设备联调。使用前请在对应版本的工程副本上验证导入结果。若导入中断，请按操作编号查阅记录并核对工程，避免重复提交。
