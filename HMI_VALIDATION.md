# HMI 导入校验（2026-11-03）

适用于 `tia_write_hmi_configuration` 的经典 HMI 路径，主引擎与 V21 共用校验代码。不是 Unified HMI 支持声明。

## 调用变化

`dry_run` 默认 `true`，只执行整批预检查。实际写入需要显式 `dry_run=false, confirm=true`。已有调用方必须同步调整；只传 `confirm=true` 不再执行导入。

预检查失败返回 `preflight.issues`，并明确 `mutation_started=false`。缺失类型、冲突对象、不能验证的引用会阻止整批写入。预检查与导入之间不要并发手工修改工程。

## 覆盖与局限

- 查询与索引提供 `coverage`，明确不包含集成连接及不可导出的 HMI 控件。空结果是“在当前覆盖范围未找到”，不证明不存在。HMI 查询另外提供各类别的 `scope_status`。
- 变量必须明确 `DataType`、`HmiDataType`；字符串必须明确 `Length`。模型生成支持 `data_type`、可选 `hmi_data_type`，以及 `attributes.Length`。`plc_tag` 输出为原生 `ControllerTag` 链接。
- 新绑定使用调用方提供的连接与 PLC 对应关系，读取目标 PLC 全局 DB 的实际导出。支持一维定长数组、内嵌 Struct 和命名 UDT。UDT 优先使用 DB 导出中的展开定义，缺失时读取同一 PLC 中唯一匹配的类型。无法确定布局会阻止写入。
- 目标 HMI 尚无同型样例时，经 PLC 核验的基础类型白名单、同形基础数组和完整命名结构可通过预检。数组校验上下界、元素类型和长度；结构核对成员和可访问性。预检通过后仍需原生导入、回读和编译验证。
- 画面先匹配完整变量或成员名，再按导出的 HMI 数组上下界验证固定下标。删除变量或调整类型和范围时也检查保留画面的显式引用。间接下标、脚本和不可导出控件的运行行为不在验证范围内。
- 绝对地址要求标准访问 DB 和匹配的基础类型。不会将字符缓冲区推定为带长度头的 S7 String。

## 回读与成功含义

每个实际导入对象立即重新导出，比较请求中的变量 `DataType/HmiDataType/Connection/ControllerTag/Length/AddressAccessMode/LogicalAddress` 以及可导出的页面 `Tag/TextList` 绑定。编号和缩进不参与比较。

不一致返回 `verification_differences`（字段、预期值、实际值、mismatch/unverified），该项失败并停止后续导入。只有整批未失败才执行可选编译。`verification_status=requested_fields_verified` 表示这些请求字段通过核对，不表示全部工程语义或运行时通信已验证。

保持原有严格 XML 相等判定用于跳过未变化的对象；没有把语义比较用于决定是否省略真实导入。

## 故障诊断

保留原生异常链、失败阶段、备份路径和 `may_have_changed`。主引擎不自动回滚。V21 此路径要求成功建立事务，不允许无事务降级写入；不能确认提交或事务结束失败时报告错误，不声称成功回滚。

`save_state=not_saved_by_this_operation` 不代表工程没有此前的未保存修改。`connection_state=not_probed_after_operation`、`rollback_state=not_verified` 明确尚未核验的状态。计数仅描述导入过程中的观察结果，不代表回滚后的最终状态。

## 验证和交付

`tests/Test-HmiGuard.ps1` 在两套引擎运行类型默认值、字符串长度、绑定丢失、编号/格式变化、名称冲突、未验证类型和新 PLC 绑定等离线回归测试，已纳入 `tests/Run-Checks.ps1`。

候选程序在 `.work/hmi-guard-build/main` 与 `.work/hmi-guard-build/v21`；未替换当前运行的程序，未连接或写入用户工程。真实工程导入及事务行为仍需在测试工程中验收。
