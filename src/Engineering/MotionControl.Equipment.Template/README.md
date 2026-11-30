# Equipment.Template

通用设备项目模板保存硬件映射、可选参数和设备专属动作代码。设备工艺由 `Tasks` 任务列表编排；设备专属 C# 类库只通过 Host 显式登记具名动作，供任务节点调用，不创建第二套工位流程。

- `HardwareConfig/`：控制卡、轴、IO 与安全联锁。
- `Parameters/`：设备工艺参数，按设备需要扩展。
- `Communications/`：PLC 或其他设备的协议与握手。
- `Alarms/`：设备报警定义。
- `Actions/`：设备专属具名动作的登记示意；见 [最小示例](Actions/README.md)。
- `TraceData/`：确有追溯需求的设备才使用。

新工程通过 `MachineProjectCreationService` 建立。根目录 `EquipmentProject.json` 的 `schemaVersion` 为 2，是设备标识和名称的唯一来源。任务草稿、硬件配置、运行记录和恢复证据各有自己的保存位置；旧版工程应单独归档，不自动迁移或删除。轴与 IO 使用逻辑名称，实际连接、运动能力和互锁条件仍由当前设备及 Host 在执行前核对。
