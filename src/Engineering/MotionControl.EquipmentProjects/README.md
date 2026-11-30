# 单机设备工程（v2）

设备工程的身份和名称只保存在根目录 `EquipmentProject.json`：

```json
{
  "schemaVersion": 2,
  "format": "MotionControlEquipmentProject",
  "machineId": "Machine01",
  "equipmentId": "DeviceA",
  "name": "设备 A"
}
```

`machineId` 是配置和任务运行目录编号，`equipmentId` 是独立设备标识。新建工程另有 `initialLoad` 资格证据；它只证明配置和草稿仍为初始内容，不授予运行许可。v2 工程不创建 `Parameters/Equipment.json`，也不通过 `definition` 或 `executionOwner` 选择 C# 工位流程。设备工艺使用任务列表；设备专属 C# 类库只登记具名动作供任务节点调用。

`MachineProjectCreationService.Create(destinationRoot, settings)` 在不存在的绝对目录生成工程。硬件容量、轴与 IO 行、控制器后端和空参数文件沿用现有格式；工位只进入禁用且未绑定任务的 `Drafts/TaskWorkspace.json`，不生成自动运行任务或运行记录。`ReadProjectIdentity(projectFilePath)` 返回根入口的设备身份和名称；`ReadProjectRoot(projectFilePath)` 还检查基础控制器配置。旧 v1 入口会明确拒绝，服务不会迁移、删除或覆盖旧工程。

工程包 `MotionControlDeviceProject` 的 `version` 为 2，顶层 `project` 是根入口的身份快照，`projectHash` 校验该快照。其余 `files` 和 `hashes` 保存已登记的 `HardwareConfig`、`Parameters` 和 `Tasks` JSON。包不含 `Runtime`、`Drafts`、`Backups` 或 `ProjectSession.id`。旧 v1 包、旧 `Parameters/Equipment.json` 和缺失的设备具名动作在预检中拒绝。导出也要求当前根入口是 v2，发现未登记的参数文件时拒绝冒称完整工程。

Host 创建 `MachineProjectPackageService` 时提供当前实际安装的后端、`validateCard`、设备专用参数路径、`DeviceActionRegistry`，以及按候选后端返回真实任务能力的 `resolveTaskCapabilities` 回调。含任务的工程未提供能力时拒绝预检；Virtual 的插补能力应按 Host 实际单卡装配声明。公开的 `ValidateTaskOnlyProject()` 使用同一组能力离线校验当前工程。空白工程可编辑；是否具备运行条件还要由任务控制器和现场反馈判断。`Parameters/TaskMachine.json` 的 `schemaVersion` 仍为 1，它是独立的任务清单文件版本，与工程入口和工程包的 v2 版本分开。

`Preview`、`PreviewInitialLoad`、`Apply` 及 `Import` 只接纳 v2/task-only。向既有工程应用时，包内 `equipmentId` 和 `name` 必须与目标根入口一致；应用前再次核对身份、根入口原字节及设备配置快照。独立导入从包内 `project` 建立新的根入口。应用事务按原字节备份配置，保留包外硬件文件、任务草稿与运行恢复证据；中断时通过 `HasPendingApply` 和 `RecoverPendingApply` 处理，不会自动回滚正常应用或删除旧配置。Host 应在连接、任务启动和应用命令之间保持原有互斥与安全门禁。

局部检查位于验证工具的 `MotionControl.MachineProject.Checks --task-only-v2`。该检查使用隔离文件目录，不能代替正式 Host 与实物安全回路验收。
