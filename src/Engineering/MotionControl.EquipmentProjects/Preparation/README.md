# 受控清料配置

正式 Host 在连接控制器前读取 `Parameters/TaskClearance.json`，由 `TaskControlledClearanceLoader.Load(store, machineId)` 装配固定动作。文件可选；没有文件时设备准备页说明无可用清料方案，不能将缺失解释成“清料条件已满足”。工程包导出、预检和导入复用同一装配器。

文件格式为 `schemaVersion: 1` 和 `profiles` 数组。每个方案必须明确写出：

- `id`、`axisLimits`（逻辑轴行程和速度上限）、`sharedResources` 与相同名称的 `sharedFeedback`、`recovery`；
- 按顺序执行的 `actions`，只允许 `MoveAbsolute` 和 `SetOutput`。每步必须有 `inputs`、`axes`、`maintainInputs`、`maintainAxes`、`maintainOutputs` 和 `timeoutMs`；
- `SetOutput` 另写 `beforeValue`、`value`、`completionInputs`、`completionConflicts`；`MoveAbsolute` 另写 `axis`、`target`、`tolerance`、`speed`、`acceleration`、`deceleration`。

输入、输出、轴与共享资源名称使用设备任务清单及硬件映射中的逻辑名称。轴目标和条件使用该轴的工程单位。清料配置存在时，引用未映射、持续条件缺失、目标超出安全边界、反馈不完整、版本或字段未知都会拒绝装配。恢复条件必须覆盖清料涉及的输入、轴、输出和共享区域；清料结束不能替代设备准备或自动启动。

具体清料步骤和物料处理由设备工程填写。本目录不提供固定焊接、压合或旋转台动作。
