# 任务列表单路径架构

本仓库是一套通用的单机运动控制上位机。设备的自动工艺由任务列表定义；设备专属 C# 类库只能提供由任务节点调用的具名动作。手动调试仍是独立操作方式，不构成第二套自动工艺调度器。

## 从哪里找代码

| 要处理的事情 | 主要位置 | 责任边界 |
| --- | --- | --- |
| 逻辑轴、IO、报警、安全等公共约定 | `src/Core/MotionControl.Framework.Contracts` | 不依赖 WPF、厂商 SDK 或设备项目 |
| 整机状态、动作准入、准备、清料、停止与恢复门禁 | `src/Core/MotionControl.Framework.Runtime` | 不编排设备专属工艺 |
| 任务定义、校验、节点执行、工位调度及资源 | `src/Tasks/MotionControl.TaskEngine` | 只调用逻辑设备端口 |
| 正式任务设备、控制权、命令收尾及资源记录 | `src/Application/MotionControl.TaskEngine.MachineDevice` | 桥接任务和 Runtime，不含页面 |
| 工程创建、导入、导出、预检 | `src/Engineering/MotionControl.EquipmentProjects` | 只处理工程配置，不启动设备 |
| 轴、IO 和任务编辑及监控控件 | `src/UI/MotionControl.Framework.Wpf`、`src/UI/MotionControl.TaskEngine.Wpf` | 显示与用户输入，不能绕过执行入口的准入检查 |
| 设备装配、顶栏、导航、当前工程及会话交接 | `src/Host/MotionControl.Host.Wpf` | 唯一组合根；显式登记适配器和设备动作 |
| 控制卡 SDK 与设备通信 | `src/Adapters` | 转换工程单位、硬件状态和错误码 |

要从页面追踪一次动作：从 `MainWindow` 或 `TaskMonitorLauncher` 找到 `TaskMachineOperations`，再读 `TaskMachineController`、`MachineTaskDevice`、`MachineRuntime`，最后才进入具体适配器。轴映射、IO 映射、轴手动和 IO 监控页面的布局与交互已确认，未经用户明确要求不改变。

## 依赖方向

```text
Host ────────> UI / Engineering / Application / Adapters
UI ──────────> Tasks / Core
Engineering ─> Tasks / Core
Application ─> Tasks / Core
Tasks ───────> Core
Adapters ────> Core
Core.Contracts  （无上层依赖）
```

`Runtime` 不引用任务编辑器、设备专属动作或厂商程序集。一个控制器会话只能由当前正式任务设备持有自动控制权；UI 按钮可灰显，但真正的状态、权限、反馈、互锁和停止代次检查在执行入口再次进行。现场启动输入和屏幕启动进入同一任务会话。

当前正式 WPF Host 的连接接口只装配一张控制卡；两卡工程在连接前明确拒绝，不能只接首卡继续运行。底层 `MotionCardGroup` 支持跨卡逻辑轴，但这不等于正式 Host 已支持多卡设备。增加正式多卡能力时，需同时设计 Host 控制权与断连、跨卡逻辑 IO、每卡连接参数及工程配置编辑；不能在当前单卡入口隐式拼接。

## 页面与功能模块如何协作

页面负责显示只读快照、收集输入和提交操作意图。`Host` 负责把当前设备、人员身份和导航接到功能模块；`Application`、`Tasks` 与 `Runtime` 负责执行、校验和收尾。换一种 WPF 布局时，不应在新页面重新写任务流程或设备安全判断。

工位操作是一个现成例子：`src/UI/MotionControl.TaskEngine.Wpf/Monitoring/StationOperatorActionsView.cs` 只依赖 `IStationOperatorActions`；`src/Host/MotionControl.Host.Wpf/Tasks/TaskMonitorLauncher.OperatorActions.cs` 将接口接到当前已发布任务会话；`TaskMachineOperations`、`TaskMachineController` 和 `MachineRuntime` 保留真实命令、持权、互锁与停止处理。后续改按钮卡片和布局，先改 UI 项目；改变动作语义才进入底层模块。

通讯工程参数由 `src/Engineering/MotionControl.EquipmentProjects/Communications` 校验、版本化保存，`src/UI/MotionControl.EquipmentProjects.Wpf/Communications` 负责编辑。物料位置的绑定与反馈判断在 `src/Core/MotionControl.Framework.Runtime/Materials`，页面在 `src/UI/MotionControl.Framework.Wpf/Materials`。两者都由 `src/Host/MotionControl.Host.Wpf/App.OperatorConfigurationWorkspaces.cs` 接入当前工程、身份和设备会话；保存配置不等于建立通讯或确认现场无料。

新增交互先查是否已有功能入口。若只有页面外观而没有对应服务、配置模型或设备反馈，先补所属模块再接页面；不能在 `MainWindow` 事件里实现一套临时设备逻辑。跨多个模块的真实能力变化可以修改多个文件，重点是每个文件只承担清楚的职责。

## 自动工艺与设备专属代码

设备准备、整机初始化、工位协作和正常生产都由任务定义组织。`TaskMachineController` 运行已发布的任务快照，多工位通过显式请求/完成信号及资源范围协作；同工位节点顺序执行。暂停和停机要等待在途设备动作收尾；同一会话可以在条件复核后继续，重启后不能凭旧内存步骤自动续跑。

普通运动、IO、等待、条件和报警使用任务内置节点。某个设备确实需要特殊动作时，在设备项目类库实现 `DeviceActionHandler`，声明动作 ID、参数、资源及需要的能力，在 `src/Host/MotionControl.Host.Wpf/HostDeviceActionRegistration.cs` 编译期明确登记。任务文件只保存动作 ID 与参数，不保存 CLR 类型名、不扫描 DLL。编辑、工程包预检和执行复用同一登记表；缺少动作或能力时拒绝应用和装载。

动作实现只能经由 `ITaskDevice` 使用逻辑轴与逻辑 IO。取消必须等待已经接受的运动或输出按设备规则收尾，结果反馈未知时不能返回已完成。动作本身不创建隐藏的第二个工位循环、报警复位或控制器连接。

具名动作执行失败后，任务机在保留原工步和停止其他工位时向共享报警服务写入 `TASK_DEVICE_ACTION_FAILED`，当前报警页可查看工位、步骤、动作和原始原因；若停轴失败，报警详情还会标出停稳未确认。正常暂停并由 handler 确认停止时不生成故障报警。设备项目仍负责核对实际反馈和待确认资源，复位不会替它自动重发未知动作。

## 工程配置与恢复

`EquipmentProject.json` 是 v2 工程根入口，也是设备 ID 和名称的唯一来源。`Machine01` 是本机配置实例目录；任务、轴、IO、报警等文件各有自己的 `schemaVersion`，不要求与工程包版本相同。工程包 v2 包含配置快照并在应用前验证后端、映射、任务引用、动作登记及完整性；旧 v1 工程不会静默迁移。创建新设备时从空工程开始，旧配置和恢复证据先归档。

配置文件不等于现场状态。草稿、运行记录、报警连续性、资源记录和恢复证据不会被工程包覆盖。应用中断时恢复导入前的配置；若旧运行或清料的现场状态不明，保留记录并阻断自动运行。操作员核查、清料、回零、复位之后仍须显式启动。

正式 Host 关闭前两次读取已映射逻辑 DO；两次一致且控制器声明断连保持后，在 `Machine01/Runtime/ShutdownOutputs/` 追加带连接会话、采样时间、逻辑名、通道与极性的观察记录。记录失败或映射变化会阻止关窗。该记录只说明控制器 API 返回的状态，不代替夹具反馈、实际接线或安全回路；有料或资源待核查时旧恢复记录继续保留。

## 新人常见改动

1. **加一个任务节点**：先确认能否复用已有节点；新通用节点改 `Tasks` 的定义、校验、执行，再接任务编辑控件。设备专属动作走具名动作登记。
2. **改准备或停止规则**：在 `Core/Runtime` 找状态转换与准入；检查任务设备的持权和收尾，不要只改 WPF 按钮状态。
3. **接一款控制卡**：在 `Adapters` 加驱动实现，Host 显式选择；任务和 Runtime 仍只用逻辑轴、IO 与工程单位。
4. **加工程字段**：在 `Engineering` 做读取、预检、导入导出和失败恢复；运行记录不混入工程包。
5. **排查某页不显示状态**：先看 Host 是否装载并发布任务会话，再看 UI 的只读快照；未读取和反馈失败不能显示为正常。

修改动作准入、停止、恢复或互锁时，分别验证正常、故障和反馈未知路径。构建与内存检查只能证明代码行为；涉及控制卡返回和页面交互时，还要用本轮 Release 正式 Host 与软件控制器核对。软件模型不替代现场机械干涉、电气接线与安全回路验收。
