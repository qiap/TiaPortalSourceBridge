(() => {
  'use strict';
  const {node, copyText} = window.BridgeUI;
  const topics = [
    {
      group: '开始使用', title: '第一次连接博途', tab: 'dashboard',
      intro: '先让看板识别本机已打开的工程和目标 PLC，再用一次只读查询检查连接。仅使用看板时可以跳过 Agent 配置。',
      sections: [
        ['打开工程与看板',
          '在安装了对应版本 TIA Portal 和 Openness 的 Windows 电脑上，用日常工程账号打开项目。等博途加载完设备树，处理前台弹窗。',
          '双击 TIA Portal Source Bridge 桌面快捷方式。看板打开后，核对右侧「本机 MCP 服务」显示的账号和运行状态。组权限异常时，先看「加入 Openness 组」。',
          '点顶部工程名，从已打开工程中选目标。存在同名工程时，展开核实完整路径。再看「当前目标 PLC」的名称与型号，多台 PLC 时选定目标。'],
        ['验证一次只读查询',
          '打开「I/O 点位与引用」，点「从博途重新读取」。核对读取时间、变量表和一个已知输入地址，例如 %I0.0。无变量时先看读取范围和提示。',
          '回到控制中心查看执行日志。确认任务成功、工程和 PLC 匹配。若只想看离线代码，至此即可，连接实机另有入口。']
      ],
      note: '「博途在线」表示 Bridge 识别到打开的 TIA 工程。控制器的在线连接、程序下载和运行状态须分别确认。',
      next: '加入 Openness 组'
    },
    {
      group: '开始使用', title: '加入 Openness 组', tab: 'dashboard', anchor: 'mcpPermissions',
      intro: '先在「控制中心 → 本机 MCP 服务 → Openness 权限与白名单」核对当前 Windows 用户。已显示“当前登录已具备组权限”时，可直接核对首次访问授权。',
      sections: [
        ['方法一 · 计算机管理',
          '在运行 Bridge 的电脑按 Win + R，输入 compmgmt.msc 并按回车。使用有本机管理权限的账号操作。',
          '展开「系统工具 → 本地用户和组 → 组」，双击 Siemens TIA Openness。点击「添加」，输入看板显示的目标账号，点「检查名称」后确认。',
          '保存正在编辑的工程，注销目标用户并重新登录，也可以重启电脑。重新打开博途和看板，展开权限栏确认生效。'],
        ['方法二 · Windows PowerShell',
          '在日常使用 Bridge 的账号下运行 whoami，记下完整账号。以管理员身份打开 64 位 Windows PowerShell。先复制下面的命令，再按提示输入刚才确认的账号。'],
        {code: `$group = 'Siemens TIA Openness'
$account = Read-Host '输入运行 Bridge 的账号（电脑名或域名\\用户名）'
Add-LocalGroupMember -Group $group -Member $account -ErrorAction Stop
Get-LocalGroupMember -Group $group`, label:'复制加组命令'},
        ['验证权限和白名单',
          '名单中出现目标账号后，注销并重新登录。若提示“未找到主体”，重新核对 whoami 的结果。若找不到组，先通过对应版本 TIA 安装程序检查 Openness 组件。',
          '看板分别核对各版本引擎的路径、文件指纹和修改时间。迁移目录或更新后，先核实程序路径，点「注册白名单」，核对 Windows 管理员提示，再点「重新核对」。首次连接若有博途提示，请核对实际应用后再授权。']
      ],
      note: '用其他管理员账号提权时，仍应把实际运行 Bridge 的工程账号加入组。组成员资格与应用白名单要分别核对。',
      links:[['西门子加组说明','https://docs.tia.siemens.cloud/r/en-us/v20/tia-portal-openness-api-for-automation-of-engineering-workflows/basics/installation/adding-users-to-the-siemens-tia-openness-user-group'],['微软 PowerShell 命令说明','https://learn.microsoft.com/zh-cn/powershell/module/microsoft.powershell.localaccounts/add-localgroupmember']],
      next:'接入 Agent 与 MCP'
    },
    {
      group:'开始使用', title:'接入 Agent 与 MCP', tab:'tools', anchor:'aiSkillTitle',
      intro:'MCP 让 Agent 调用 Bridge 的工具。安装 tia-portal 技能可以补充工程操作指引。先保持看板运行，确认「本机 MCP 服务」显示运行中。',
      sections:[
        ['Codex · 使用内置注册',
          '打开「MCP 工具字典 → 安装 AI 技能和连接 MCP」，AI 客户端选择 Codex，点「刷新安装状态」。',
          '点击「注册 Codex MCP」。若已注册，核对显示的程序路径和 mcp-client 参数。遇到同名自定义配置时，先检查原配置和备份位置。',
          '需要工程操作指引时点「安装技能」或「备份并更新技能」。重启 Codex，在新会话中检查 tia-portal 的工具列表。安装了 Codex CLI 时可用下面的命令核对注册信息。'],
        {code:'codex mcp get tia-portal', label:'复制检查命令'},
        ['Claude Code、DeepSeek DSH 与其他客户端',
          '在同一页选择对应客户端，按需安装技能。点击「复制通用 MCP JSON 配置」，其中已带本机 Bridge 的实际程序路径。',
          '支持 mcpServers 的客户端，把 tia-portal 条目合并到原有 mcpServers 下。采用表单的客户端选择本地标准输入输出（stdio），命令填 JSON 中的 command，参数单独填 mcp-client。保留其余服务配置。',
          '保存客户端配置并重新加载 MCP。localhost:18980 是看板地址。跨电脑使用时，命令需要在安装 Bridge 的 Windows 主机上执行。'],
        ['选择完整或精简清单',
          '在「MCP 工具字典 → Agent 工具清单」选择模式和版本，保存后重连客户端。默认 full 保留完整目录，compact 在默认工具组下列出 24 项常用操作和 3 项发现工具。多版本同时使用时保留自动。固定版本会拒绝不匹配的工程。',
          '可在客户端独立指定 mcp-client --profile compact --portal-version V17。显式选项替代本机默认设置。独立进程用 mcp --config 加配置路径并附同样选项。参数分开填写。',
          '使用 tia_find_tools 按名称或用途查找，tia_get_tool_usage 加 tool_name 和 portal_version 查看参数。仅 can_proxy=true 的白名单工具可经 tia_call_readonly_tool 透传。未列出的写入请切回 full，使用原专用入口。'],
        ['查看参数示例和阶段回执',
          '指定 portal_version 后，tia_get_tool_usage 会在 examples 中列出参数模板。自动模式可看 examples_by_version，按实际工程选择引擎。先替换样例路径、名称和占位内容。确认项默认不授权。',
          '本机文件预检通过后，查看 _meta.nextStep 中的 carry、reuse 和 required_confirmation。核对原工程、PLC、文件内容和顺序。文件变动须重新预检。提示不会执行下一步。',
          '在「控制中心 → 执行日志」展开「阶段详情」，分别查看写入、编译、回读、保存及仿真下载。阶段只对应这一次调用，运行行为须独立验证。待核实或部分完成时，先查任务回执和实时状态，避免重复写入。'],
        {code:'请用 tia_get_tool_usage 查询 tia_import_local_files 在 V17 的参数示例，只展示预检参数，不执行导入。',label:'复制示例查询'},
        ['验证工具确实能用',
          '在 Agent 新会话中发送下面的只读请求。将回复中的工程路径、版本和 PLC 名称与看板对照，再看执行日志中的查询记录。'],
        {code:'请通过 TIA Bridge 调用 tia_list_open_projects 列出打开的博途工程。若只有一个工程，用它的完整 project_path 调用 tia_list_plcs 列出 PLC。若有多个工程，先让我选择。全程只读。',label:'复制验证请求'}
      ],
      links:[['Codex MCP 配置说明','https://developers.openai.com/codex/mcp/']],
      note:'注册成功只说明配置已写入。能在新会话中列出实际工程与 PLC，才完成连接验证。',
      next:'常见问题与恢复'
    },
    {
      group:'看板操作', title:'控制中心', tab:'dashboard',
      intro:'查看目标、执行常用任务和检查运行结果。顶部「搜索功能」支持 Ctrl + K，可按操作名跳转。',
      sections:[
        ['切换目标与刷新',
          '工程列表、执行日志、本机 MCP 状态、气缸变更记录和浏览器心跳每 10 分钟更新一次。看板隐藏时保留心跳，到期的页面更新在返回前台后补一次。要立即查看任务结果，点顶栏刷新按钮。',
          'PLC 卡片的刷新按钮重读设备列表。改变工程或 PLC 后，在业务页重新读取点表、画面或程序块。'],
        ['编译与源码往返',
          '点「编译 PLC」，核实确认框中的工程与 PLC，再看任务控制台中的错误、警告及块路径。',
          '点「导出全部源码」生成本地副本。编辑前核实导出时间、路径和版本，保留原副本。需要导回时，先比对改动范围，确认「导回博途」的目标。',
          '导入后在博途中核对接口和网络，检查编译结果以及保存回执。用「查看备份差异」查看写入前后的变化。'],
        ['服务和操作记录',
          '「本机 MCP 服务」中可查看进程、启动或停止服务。停止前确认没有执行中的任务。「服务控制」中的退出会影响共用这台服务的客户端。',
          '「PLC 编程偏好」设置新任务的默认语言和组织方式。「执行日志」可按结果和关键字筛选，×数字表示相邻成功查询已合并展示。']
      ]
    },
    {
      group:'工程分析', title:'工程检索', tab:'index',
      intro:'按块名、符号或对象类别定位程序，查看网络内容与来源。索引用于快速查找，修改前要读取当前工程。',
      sections:[
        ['建立和更新索引','在控制中心选 PLC、HMI、硬件或全部，点「增量更新索引」。首次使用时等待任务完成。','进入「工程检索」查看各范围的覆盖情况。缺失或失效时，在索引设置中选择范围，执行增量刷新或全量重建。'],
        ['找块和查逻辑','选程序块、UDT、变量表或 HMI 画面，输入部分名称。核对结果所在的程序组和类型。','选中对象查看可读网络或 XML，按页检查后续网络。关注缓存时间、读取警告和未解析部分。需要当前版本时选实时读取。']
      ]
    },
    {
      group:'工程分析', title:'I/O 点位与引用', tab:'io',
      intro:'从 PLC 声明的变量查地址、读写位置和交叉引用，也可与电气 Excel 点表对账。',
      sections:[
        ['查点与导出','点「从博途重新读取」，或载入本地源码快照。按区域、变量表、地址、名称或注释筛选。','点击某个变量的引用入口，核对读写块与网络。点「导出 Excel」保存当前筛选的全部分页、引用明细和读取范围。'],
        ['Excel 对账与写回','进入 Excel 对账，读取 PLC 点表并选择 .xlsx。选工作表、表头行，更新表头预览，指定地址和名称列，再按需对应类型、注释。','选原始变量表或映射点位，点击「开始只读对账」。按原表行号核对重复、仅一侧存在、地址重叠和字段差异，可导出完整报告。','支持写回时，限定一个普通变量表，选中可处理行并预览。检查重命名对 PLC 和 HMI 引用的影响，再确认写入和整工程保存。V21 在这里使用只读对账。']
      ],
      note:'未声明的硬件通道、间接寻址及部分跨单元引用可能未被覆盖。零条引用仍需结合程序与接线核实。'
    },
    {
      group:'工程分析', title:'程序体检', tab:'audit',
      intro:'检查程序中的可疑引用、调用路径和未覆盖对象，为人工审查定位线索。',
      sections:[
        ['检查与追踪','选择「从博途重新读取并体检」或「读取本地源码并体检」。已有快照可选「检查当前快照」。','在「发现与证据」中筛选问题，查看对象、命中位置与证据。切到「调用关系」，从 OB 追踪到目标块，检查是否存在可达调用。','展开「检查范围与未覆盖项」，核实读取失败和间接调用。点击「导出 Excel 报告」，保留检查范围和结果。']
      ]
    },
    {
      group:'工程分析', title:'变更审查与对比', tab:'diff',
      intro:'比较备份、源码快照或两套工程，查出接口、网络和引用范围的变化。',
      sections:[
        ['AI 变更审批','打开「AI 变更审批」并核对当前工程和 PLC，刷新列表。默认保留原确认流程。预检时可传 require_approval=true，也可勾选并保存当前目标的审批要求。',
          '审批仅覆盖 V16–V20 本机文件导入、受限触点修改和 V16–V21 的 GRAPH 补丁。开启时会在本机 logs/ai-review 保留待审前后源码与决定，请按工程资料管理。',
          '点击「查看方案」，逐个选择全部对象，对照指纹和源码。批准只记录决定。Agent 用 tia_get_change_review 查询，状态为 approved 后，仍要按原工具要求保留目标、参数和指纹并取得本次写入授权。已使用的方案不要重放。'],
        ['LAD 离线对照','点击「试用示例」再点「遍历全部组合」，可看到 8 组布尔输入中有 2 组输出改变。实际使用时选择同名块的改前和改后 XML，点击「分析网络」。只测一个块时留空改后文件。',
          '选择网络，核对触点、线圈和连线。勾选输入后点击「试算当前输入」。至多 10 个输入可自动枚举，更多输入请填自定义用例。expected 只校验改后或单块输出。使用「导出结果 JSON」保留证据。',
          '每个网络独立求值，置位和复位线圈的原值必须包含在输入内。边沿、定时器、调用和动态地址等无法直接计算的网络会单独标记。实际扫描、时序和安全行为仍需独立验证。'],
        ['同一工程的改动','在修改前后分别更新索引并保存源码快照。选择“之前”和“之后”版本，执行「比较与影响分析」。','打开变化项，从结构化变化切换到原始文本，核实接口、网络和调用路径。需要交接时导出所选版本资料。历史备份可按块查看差异。'],
        ['双工程与受限触点','进入「双工程对比」，分别选择两侧工程、PLC 和程序组。按相对组路径和同名块核对。缺少缓存时重新读取，再判断是否确有增删。','受限触点修改仅适用于支持的 LAD 或 GRAPH 触点。实时选取网络或转换、触点及目标符号，核对修改前后接线，再决定是否应用。记录方案编号。','若结果为 verified_unsaved，代表回读核验通过且尚未保存。复核后在博途中保存。']
      ]
    },
    {
      group:'编辑与生成', title:'机构生成', tab:'cylinder',
      intro:'从当前工程已有的 FB 调用提取样板，批量生成同类气缸、阀门等机构。',
      sections:[
        ['建立模板','选择「从博途重新读取」，选定样板块和已有实例。逐项确认输入、输出、方向、到位反馈、互锁和命名后缀。','点击「确认并保存项目模板」。可导出模板规则供复用，跨工程使用时重新核对接口、工位及点位。'],
        ['生成与检查','填写机构名、程序实例名、数组索引和空闲 I/O。先看名称与接线预览，多台相同模板可加入批量清单，每批最多 20 台。','点「预览生成结果」，检查重名、重复地址、程序组和调用顺序。可先下载调用草稿。确认范围后再选择写入，逐块查看编译、回读、保存记录。','需要 V17 HMI 联动时，带入机构名，选择 HMI 和报警模板，核对编号、触发字和位号。单独预览并确认 HMI 结果。PLC 和 HMI 各有执行记录。']
      ]
    },
    {
      group:'编辑与生成', title:'HMI 页面编辑', tab:'hmi-editor',
      intro:'在 V17 离线工程中查找画面、模板和控件，调整当前编辑器支持的属性。',
      sections:[
        ['定位画面','点「读取 HMI 设备」，按完整设备名选触摸屏，点「读取页面目录」。通过名称或路径找到画面，点击「打开页面」。','在控件列表按名称或文字检索，配合缩放检查选中对象的位置、大小和属性。留意只读提示及受保护对象。'],
        ['修改与验收','编辑允许的属性，先检查变更预览，确认只包含目标控件。写入后查看任务记录、编译和回读，再到博途核对真实画面。','涉及 AlarmView 时先核实导出完整性。只需修改离散报警文字时用报警专用工具 tia_read_hmi_alarms 和 tia_write_hmi_alarms，按 ID、触发变量、位号与语言核实记录。']
      ],
      note:'画布供布局参考。图片、动态颜色、模板叠加和按钮事件还需在博途或仿真中验证。'
    },
    {
      group:'编辑与生成', title:'文本与初始值', tab:'maintenance',
      intro:'基于选定的源码快照批量校对 PLC 文字、翻译及参数初始值。',
      sections:[
        ['准备并预览','选择基准快照，核对时间、工程与 PLC。翻译时导出翻译表，只修改需要更新的目标语言内容，载入后点击「预览翻译回填」。','参数回填时选择已归档参数，逐条核对 DB、符号、偏移、类型和单位。点击「预览参数初始值」检查旧值与新值。'],
        ['确认与回查','确认预览中的对象和范围。此类操作可保存整个离线工程，包括其他未保存的修改，提交前与协作者核对。','记录执行编号，用「查询执行结果」查看逐项回读。若中断，先核对当前版本，再预览继续或恢复。']
      ]
    },
    {
      group:'调试与仿真', title:'在线监测与归档', tab:'monitor',
      intro:'按配置读取控制器变量、记录变化趋势，并将参数快照用于后续比对。',
      sections:[
        ['读取与归档','确认已获现场读取授权，选择 S7ONLINE 或 S7 TCP，核对连接目标。为每个变量填名称、DB 号、字节偏移和数据类型，BOOL 另填位号。','点「连接只读监测」和「读取一次」，检查质量和时间戳。核对后选择「归档当前参数」，在快照列表中下载记录。'],
        ['录波与 GRAPH 条件','设置采样间隔和时长，开始录波，观察曲线与变化事件。结束时点「停止录波」，导出完整记录。','GRAPH 条件监测中选择源码快照、块和目标步，读取条件并绑定监测名称。重新采样后按最近一次读取值核对，查看未知项。结束后断开监测。']
      ],
      note:'所选 GRAPH 步用于核对条件。短脉冲可能落在两次采样之间，质量异常或过期的数值应按未知处理。'
    },
    {
      group:'调试与仿真', title:'仿真驾驶舱', tab:'simulation',
      intro:'管理本机仿真实例、核对仿真装载条件并运行可重复的测试。',
      sections:[
        ['本机实例与装载','在「本机实例」刷新列表，核对仿真版本、实例名和虚拟网卡。选定专用测试实例，确认工程与 CPU 匹配。','在「下载预检与装载」运行预检，查看阻塞原因、目标 IP 和编译结果。仅对已核实的受管仿真实例确认装载，再按任务编号查询回执。'],
        ['自动流程与外设','在「自动流程测试」选源码快照和 GRAPH 块，选择步骤，设置测试条件并追加路径。核对目标及激励后运行到目标步。','在「外设仿真」定义监视变量、条件、超时与反馈规则，预览当前配置后再运行。观察步骤统计与失败快照，导出当前报告。','停止后续激励时，检查仿真实例中已写入的值和实例状态。中断时先查询原任务。']
      ]
    },
    {
      group:'任务与工具', title:'任务中心', tab:'tasks',
      intro:'跟踪长任务、复核写入结果，查找备份和执行凭证。',
      sections:[
        ['定位任务','按操作时间、工程、类型或执行编号找到记录。打开详情，核对当前阶段、逐项结果、编译报告、回读与保存状态。','遇到“结果待确认”，先刷新或查询原任务，检查是否仍在执行。核对已写入的块、备份路径与当前工程。','有恢复入口时先执行「核对当前工程」，按证据查看继续或恢复方案。确认不会覆盖后续修改，再决定是否执行。']
      ],
      note:'关闭浏览器或请求超时后，后台任务仍可能完成。结果不明时重复提交会增加重复写入的风险。'
    },
    {
      group:'任务与工具', title:'运行日志', tab:'logs',
      intro:'排查宿主连接、编译警告及请求失败。按发生时间把运行日志和控制中心的执行记录对应起来。',
      sections:[
        ['查找原因','点「刷新日志」，按问题选择「MCP 宿主」「编译诊断」或「错误记录」。用块名、工具名或错误关键词搜索。','找到首次报错，核对工程路径、目标设备、网络号和错误描述。编译结束时分别看错误数与警告数。','对照控制中心的执行日志，保留任务编号、出错阶段和相关片段。对外分享前去除账号、令牌和业务数据。']
      ]
    },
    {
      group:'任务与工具', title:'MCP 工具字典', tab:'tools', anchor:'toolCatalog',
      intro:'下面按名称列出这台 Bridge 公布的工具。搜索工具名或用途，展开查看具体说明。通过 Agent 调用时，先核对客户端提供的参数定义。',
      sections:[
        ['怎样选择工具','先用 tia_list_open_projects 和 tia_list_plcs 确认工程与设备。随后用 tia_get_task_context 缩小读取范围，按版本选择块或文档读取工具。','修改前请 Agent 实时读取目标并出示差异。支持预检的写入先检查计划，再明确是否允许写入、保存。完成后检查编译和回读。','打开完整字典可按用途、来源等筛选工具。工具列表与实际安装的版本有关。']
      ],
      catalog:true
    },
    {
      group:'排查', title:'常见问题与恢复', tab:'dashboard',
      intro:'按最先出现异常的位置排查，保留原任务编号。',
      sections:[
        ['已加组仍提示无权限','核对看板账号和组内的完整账号是否一致。确认已注销后重新登录，并从新会话启动看板和博途。检查访问授权弹窗和白名单中的程序路径。'],
        ['看板正常，Agent 找不到工具','检查「本机 MCP 服务」是否运行，进入「MCP 工具字典」刷新安装状态。核对命令路径和 mcp-client 参数，重新加载客户端。若工具字典有记录而客户端没有，核对该客户端是否启用了相应服务。'],
        ['状态待确认或读不到 PLC','点顶部刷新，等后台返回。确认 TIA 窗口已打开正确工程，检查版本与弹窗。工程名正确但 PLC 未列出时，点 PLC 卡片刷新，并在执行日志中查 tia_list_plcs 的错误。'],
        ['写入中断或显示有差异','回到任务中心查原操作，逐项核对导入、编译、回读和保存。对比备份与实际块，遇到后续变更先重新读取和预览。']
      ]
    }
  ];

  const dialog = node('dialog');
  dialog.id = 'userGuide';
  dialog.setAttribute('aria-label', '工具使用说明');
  const top = node('div', null, 'guide-top');
  const search = node('input');
  search.type = 'search';
  search.placeholder = '搜索步骤、功能或 MCP 工具名';
  search.setAttribute('aria-label', '搜索使用说明');
  const close = node('button', '×', 'guide-close');
  close.setAttribute('aria-label', '关闭使用说明');
  close.onclick = () => dialog.close();
  top.append(node('strong', '工具使用说明'), search, close);
  const layout = node('div', null, 'guide-layout');
  const list = node('div', null, 'guide-list');
  const body = node('article', null, 'guide-body');
  body.tabIndex = 0;
  layout.append(list, body);
  dialog.append(top, layout);
  document.body.append(dialog);

  let selected = topics[0];
  let tools = [];
  let catalogStatus = '';
  const catalog = topics.find(topic => topic.catalog);
  const searchIndex = new Map(topics.map(topic => [topic, JSON.stringify(topic).toLowerCase()]));

  function example(section) {
    const box = node('div', null, 'guide-code');
    const button = node('button', section.label, 'btn btn-sm');
    button.onclick = async () => {
      try {
        await copyText(section.code);
        button.textContent = '已复制';
      } catch {
        button.textContent = '请选中上方内容手动复制';
      }
    };
    box.append(node('pre', section.code), button);
    return box;
  }

  function renderTools(matches, filtering) {
    body.append(node('h3', catalogStatus || '工具列表（' + matches.length + '）'));
    for (const item of matches) {
      const row = node('details', null, 'guide-tool');
      row.open = filtering && matches.length <= 5;
      row.append(node('summary', item.name), node('p', item.description));
      body.append(row);
    }
  }

  function openPage(topic) {
    dialog.close();
    document.querySelector('.nav-tabs [data-tab="' + topic.tab + '"]').click();
    if (!topic.anchor) return;
    const anchor = document.getElementById(topic.anchor);
    if (anchor instanceof HTMLDetailsElement) anchor.open = true;
    anchor?.scrollIntoView({block:'start'});
  }

  function show(topic, matches, filtering) {
    selected = topic;
    for (const button of list.querySelectorAll('button')) {
      if (button.textContent === topic.title) {
        button.setAttribute('aria-current', 'page');
        button.scrollIntoView({block:'nearest', inline:'nearest'});
      } else button.removeAttribute('aria-current');
    }
    body.replaceChildren(node('h2', topic.title), node('p', topic.intro, 'guide-desc'));
    for (const section of topic.sections) {
      if (section.code) {
        body.append(example(section));
        continue;
      }
      const [title, ...steps] = section;
      const ol = node('ol');
      for (const step of steps) ol.append(node('li', step));
      body.append(node('h3', title), ol);
    }
    if (topic.note) body.append(node('p', topic.note, 'guide-note'));
    if (topic.links) {
      const links = node('div', null, 'guide-links');
      for (const [label, href] of topic.links) {
        const link = node('a', label + ' ↗');
        Object.assign(link, {href, target:'_blank', rel:'noopener noreferrer'});
        links.append(link);
      }
      body.append(links);
    }
    const actions = node('div', null, 'guide-go');
    const page = document.querySelector('.nav-tabs [data-tab="' + topic.tab + '"]');
    if (page) {
      const go = node('button', '前往' + page.title, 'btn btn-primary');
      go.onclick = () => openPage(topic);
      actions.append(go);
    }
    if (topic.next) {
      const next = node('button', topic.next + ' →', 'btn');
      next.onclick = () => {
        search.value = '';
        render(topics.find(t => t.title === topic.next));
        body.focus();
      };
      actions.append(next);
    }
    body.append(actions);
    if (topic.catalog) renderTools(matches, filtering);
    body.scrollTop = 0;
  }

  function render(preferred) {
    const query = search.value.trim().toLowerCase().replace(/openess/g, 'openness');
    const words = query.split(/\s+/);
    const hits = text => words.every(word => text.includes(word));
    const matches = tools.filter(t => hits((t.name + ' ' + t.description).toLowerCase()));
    const visible = topics.filter(t => hits(searchIndex.get(t)) || (t.catalog && matches.length));
    list.replaceChildren();
    if (!visible.length) {
      body.replaceChildren(node('p', '没有匹配的内容。试试“加组”“Codex”或“报警”。'));
      return;
    }
    let group;
    for (const topic of visible) {
      if (topic.group !== group) {
        group = topic.group;
        list.append(node('p', group));
      }
      const button = node('button', topic.title);
      button.onclick = () => show(topic, matches, !!query);
      list.append(button);
    }
    const best = visible.find(t => hits(t.title.toLowerCase()));
    const match = query.startsWith('tia_') && matches.length ? catalog : best || visible[0];
    show(visible.includes(preferred) ? preferred : match, matches, !!query);
  }

  async function openGuide() {
    if (dialog.open) return;
    search.value = '';
    dialog.showModal();
    search.focus();
    catalogStatus = '正在读取本机工具列表…';
    render(selected);
    try {
      const response = await fetch('/api/tools', {cache:'no-store'});
      if (!response.ok) throw Error('工具读取失败');
      const data = await response.json();
      if (!Array.isArray(data)) throw Error('工具列表格式异常');
      tools = data.filter(t => t && typeof t.name === 'string');
      catalogStatus = '';
    } catch {
      tools = [];
      catalogStatus = '工具列表暂不可用，重新打开说明可重试。';
    }
    if (dialog.open && (search.value || selected.catalog)) render(search.value ? null : selected);
  }

  document.getElementById('openUserGuide').onclick = openGuide;
  search.oninput = () => render();
  dialog.addEventListener('keydown', event => {
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
      event.preventDefault();
      event.stopPropagation();
      search.select();
    }
  });
})();
