# TIA Portal Source Bridge v4.17.1

## 本版更新

- **工具使用说明**　在顶栏打开说明，按关键词查找加入 Siemens TIA Openness 组、配置 Agent 和使用各项看板功能的步骤。工具清单随当前服务更新。
- **后台刷新**　工程列表、执行日志、MCP 状态、气缸变更记录和浏览器心跳的周期调整为 10 分钟。切回前台后补刷到期内容。需要立即确认状态时，点击顶栏刷新按钮。
- **浏览器连接**　浏览器会话保活窗口延长至 15 分钟，避免两次心跳之间误判页面已关闭。

## 下载与升级

- [Windows 便携版 ZIP](https://github.com/qiap/TiaPortalSourceBridge/releases/download/v4.17.1/TiaPortalSourceBridge-4.17.1-Portable.zip)　解压到独立目录，双击 `WebDashboard.cmd`。需要桌面图标时运行 `创建快捷方式.bat`。
- [Windows 安装版 EXE](https://github.com/qiap/TiaPortalSourceBridge/releases/download/v4.17.1/TiaPortalSourceBridge-4.17.1-Setup.exe)　可在安装时勾选桌面快捷方式。安装包未进行代码签名。
- [SHA-256 校验清单](https://github.com/qiap/TiaPortalSourceBridge/releases/download/v4.17.1/SHA256SUMS.txt)　可用 PowerShell 的 `Get-FileHash -Algorithm SHA256` 核对下载文件。

升级前请保留原配置和工程备份，等正在执行的任务结束后再退出旧服务。若更换了安装目录，请检查 AI 客户端中的 MCP 启动路径。

## 验证范围

发布检查覆盖两个引擎的构建、离线回归、浏览器交互、便携包启动及文件完整性。本版发布验证未连接生产 PLC，未进行现场写入或设备联调。使用前请在对应版本的工程副本上验证导入结果。若导入中断，请按操作编号查阅记录并核对工程，避免重复提交。
