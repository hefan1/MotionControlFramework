# 操作员页面检查：任务列表架构迁移

当前入口只使用正式任务列表、`MachineRuntime`、`MachineTaskDevice`、`TaskMachineController` 和现有页面只读提供器。工程不再依赖旧 `OfflineSupport/Equipment.Demo`，没有恢复 `IStationFlow`、`IEquipmentDefinition` 或另一套 C# 自动流程入口。

## 运行

在 `MotionControlFramework-验证工具` 根目录运行：

```powershell
dotnet build tools/MotionControl.OperatorPages.Checks/MotionControl.OperatorPages.Checks.csproj -nologo -v:q
dotnet run --project tools/MotionControl.OperatorPages.Checks/MotionControl.OperatorPages.Checks.csproj --no-build
```

默认入口运行全部当前检查，不使用按文件排除或跳过开关。`--check-filter` 仅用于明确选择的局部复现；无此参数时全部执行。例如：

```powershell
dotnet run --project tools/MotionControl.OperatorPages.Checks/MotionControl.OperatorPages.Checks.csproj --no-build -- --check-filter '真实超时报警|Host导航'
```

原有专项参数继续可用。`--station-layout` 现在只检查正式任务工位；产品已无 C# 工位运行页。

## 本轮结果与边界

- 构建通过，0 个警告、0 个错误。
- 2026-12-01 默认入口初始迁移运行 76 组，失败 0；日志 `run-current-suite.log`。新增共用机构后最终完整运行 **77 组，失败 0**；日志位于仓库根目录 `artifacts/shared-mechanisms-operator-suite-final.log`。
- 真实任务超时来源导航和 Host 跨页返回分别通过；局部日志 `alarm-source-regression.log`、`navigation-regression.log`。
- 独立 `MotionControl.CurrentAlarms.Checks` 也通过；日志 `current-alarms-standalone.log`。未编辑该专项工程。
- `--interpolation-page`、`--project-preparation-buttons`（含初始化确认专项）和 `--open-project-authorization` 均通过；分别保存同名 `*-migration.log`。
- 替代旧 C# 清料提供器覆盖的 `MotionControl.MachineProject.Checks --task-only-v2` 已独立运行通过（包含 `CheckTaskClearanceConfiguration`），日志 `task-clearance-successor.log`，不计入默认 77 组。
- 首次构建在旧 Demo 项目产生 44 个缺失契约错误。移除该依赖后，进一步迁移本工程过时构造、装载夹具、控件名称和页面层级；保留拒绝、未知反馈、资源隔离及收尾断言。

本入口的控制卡为有调用保护的只读内存卡或专用内存生命周期卡。任务装载/启停检查使用真实 `MachineTaskDevice` 与 `TaskMachineController`；超时报警回归让真实任务执行器在纯内存 DI 上产生 `WaitInput` 超时。WPF 控件会真实测量、排列与处理事件；`bin/.../Previews` 为离屏补充图。本入口没有连接实物卡，不代表正式窗口视觉验收、实物时序或安全回路验收。正式 Host 桌面验收由本轮主任务统一完成。

## 当前覆盖

| 范围 | 当前检查入口 |
| --- | --- |
| 未知、断连、重连、同名新会话、提供器失败、工位身份与只读定位 | `TaskStationProviderChecks`、`EquipmentOverviewSessionChecks`、`OperatorStationOverviewChecks`、`V14StationOverviewChecks` |
| 真实 Runtime/任务装载、持权、撤销发布、准备安装回滚、关闭重试、在途装载、退出原上下文、恢复证据不被覆盖 | `BoundTaskLoadChecks`、`PendingTaskLoadCloseChecks`、`ShutdownLifecycleChecks`、`LauncherCloseTimeoutChecks`、`ShutdownEvidenceChecks`、`ProjectGateContinuationChecks` |
| 启动观察的连接/控制权/映射归属、迟到急停、当前读取失败、启动持锁期间急停锁存、安全配置保存互斥 | `AutomaticStartReadinessSessionChecks`；真实 Host 任务入口的成功/失败状态由 `BoundTaskLoadChecks` 接替 |
| 当前报警、待复位、读取失败、恢复阻断、搜索、稳定选择、指导与来源定位 | `AlarmRestartRecoveryChecks`、`AlarmGuidanceChecks`、`AlarmNavigationSourceChecks`、`V18CurrentAlarmsLayoutChecks`、`TaskAlarmGridChecks` |
| 安全联锁保存/未保存冲突、准备范围/依赖/确认、防止旧版本提交、启动横幅、清料状态、资源恢复 | `V14Safety*`、`PreparationDependencyPreviewChecks`、`PreparationPageStateChecks`、`PreparationStartConditionsChecks`、`StartConditionsObservationChecks`、`ResourceRecoveryUiChecks` |
| 工程身份、明确后端、连接失败清理、重启门禁、工程窗口与保存回执、配置变更记录 | `HostBackendSelectionChecks`、`HostConnectionSynchronizationChecks`、`HostFailedConnectionCleanupChecks`、`EquipmentProject*`、`ConfigurationChangeEntryChecks` |
| 轴/IO 只读、未知与读取失败、异步迟到、输出切换前重读、反馈关联、保护页复用 | `AxisMonitor*`、`V14AxisListChecks`、`IoMonitor*`、`IoFeedback*`、`DisconnectedManualMotionChecks` |
| 当前工作台/报警/IO/配置跳转和原页返回、唯一导航入口 | `HostNavigationChecks`、`MotionControlNavigationChecks`、`PreparationWorkspaceChecks` |
| 任务/工位/变量筛选、投影缓存、编辑选择、插入上下文、独立轴参数、草稿版本、布局 | `V14*`、`V18TaskConfigurationLayoutChecks`、`V18StationRunLayoutChecks`、`Program.EditorIntegration`、`Program.RenderWorkspaces` |
| 任务记录只读、同件不同阶段、未知时间、损坏文件、查询与截断、旧设备记录不混入 | `ProductRecordChecks` |
| 共用机构正式保存/载入、失效引用拒绝、发布冻结、实际任务执行互斥、停止保留输出和资源隔离、真实配置控件与分组分发 | `SharedMechanismChecks`；可单独运行 `--shared-mechanisms` |

插补页面保留 `--interpolation-page` 专项入口并已通过；轴选择夹具现在从实际 `AxisChoices` 选择轴，再检查所选轴参数表，适配当前页面的选择/参数分区。该专项没有混入默认 77 组。

## 归档说明：没有静默删检查

`HistoricalChecks/*.cs.txt` 是迁移前源码文本快照，取自验证仓库提交 `9fe9e149b54f45ef5ef5959b3abdb697b515afe9`。它们可审阅和检索，扩展名明确表示不再编译旧产品入口。项目文件没有 `Compile Remove` 或大批排除项；其余现有检查继续处于当前默认入口。

| 历史源码/断言 | 迁移或停止运行的原因 | 接替覆盖 |
| --- | --- | --- |
| `Program.VerifyCSharpStationView`、旧 `ReadOnlyFlow/InspectableFlow/ReadOnlyInputFlow`、旧 Host 导航中的 `FlowStatusView` 分支 | 产品已删除可执行 C# 工位及 `FlowStatusView`，保留这些假入口会重新引入第二套自动工艺 | `TaskStationProviderChecks`、`EquipmentOverviewSessionChecks`、`HostNavigationChecks`、`AlarmNavigationSourceChecks`；总览与任务未读取检查仍保留 |
| `V18StationRunLayoutChecks.CSharpLayout/CompletedFlow` | 已删除页面的三栏布局无当前验收对象 | 同文件 `TaskLayout`、`TaskWarnings` 检查真实任务工位、步骤、状态、宽窄布局、失败与断连提示；独立状态边界由总览检查保留 |
| `FlowStatusSessionChecks` | 旧页面和只读工位接口已删除 | 改为 `TaskStationProviderChecks`：真实控制器快照经过 `TaskMonitorLauncher.ReadStationOverview` 到 `OperationSnapshot`；报警未知由报警专项保留 |
| `AutomaticStartReadinessSessionChecks` 的旧 Runtime.Start/Host 异步读工位路径 | Host 当前从任务运行入口取得启动提示，实际动作仍由 Runtime 复核；已无 C# Start | 同名检查改用任务持权及 `BeginTaskEngineRunAsync`；`BoundTaskLoadChecks` 检查正式 Host 入口状态 |
| `EquipmentOverviewSessionChecks` 的可执行工位夹具 | 工位来源改为明确的当前任务只读提供器 | 同名检查保留连接变化、读取中失联、同对象重连、身份变化、恢复摘要、旧定位作废等场景 |
| `HostBackendSelectionChecks.CheckConfiguredTaskMachine` 的 `HostEquipmentSelection/Equipment.json` 断言 | 当前设备身份来自 v2 工程清单 | 同名检查用 `MachineProjectCreationService` 读取实际工程，保留空变量、缺文件不补模板、后端选择与只读保护 |
| `HostClearanceCompositionChecks` 的 `IEquipmentClearanceProvider` 协议 | C# 设备定义装配入口已删除 | 当前同名检查使用 `TaskControlledClearanceLoader` 拒绝损坏配置、缺省不创建动作；`MotionControl.MachineProject.Checks/TaskClearanceChecks` 覆盖有效动作顺序、范围与映射、持续条件、共享资源和工程包。后者为独立命令，不计入本入口 77 组 |
| `V14AlarmCatalogSearchChecks` 的独立指导搜索区、`V14AlarmCatalogDisplayChecks` 的 `SearchEmptyText` | 当前产品使用同一报警定义筛选；载入损坏时已禁止覆盖原文件 | 当前两检查覆盖目录空态/零匹配/未知、原文件不变、草稿筛选与隐藏目标、选择、类型资源与损坏文件保护 |
| `ProductRecordChecks` 的 Demo C# 产品记录来源 | 正式产品读取器当前只读取任务记录 | 同名检查保留任务记录全部读取边界，并验证历史 `EquipmentRecords` 仍保留而不作为当前任务记录显示 |

其他夹具修正：任务装载显式提供具名动作注册表、工程验证回调与后端配置；原 UI 线程自旋等待改为在已安装准备通知中精确制造回滚占用。所有失败清理仍等待原对象，测试先停生产、再关闭任务、再核对并断开内存连接。准备版本变化后，旧提交仍被拒绝；页面允许自动展示本版首项，断言检查旧选择对象不被复用，而非要求界面必须空选。

## 报警导航新增的只读来源契约

`MachineAlarmRecord.SourceConditionKey` 为单一上报条件的原始标识；未提供、旧接口或同一留存报警聚合不同条件时为空。原有 6 参数和 8 参数构造继续保留，新构造仅附加来源证据，`IMachineAlarmService` 的方法不变。

任务执行器已为每次节点调用生成全新 GUID，并用 `task-node:<ExecutionId>` 上报条件。本轮把这个既有标识保存在报警快照，并由工位只读提供器公开当前周期的 `StationOverviewData.NodeExecutionIds`。报警页在点击时重读当前提供器，复核连接/控制权观察版本；只有条件标识唯一命中当前工位节点才定位工位或记录的 DI。缺失、历史、换会话或聚合歧义时仍可打开普通页面，原始输入保留供核查。部分聚合条件恢复后不会重新猜测唯一归属。此元数据不发设备命令、不改变报警条件/复位规则，也不作为运动许可。

## 共用机构的任务配置与检查

`Parameters/TaskMachine.json` 新增可省略的 `sharedMechanisms` 关联清单。旧工程默认没有机构；机构只引用已有工位操作、轴/IO、准备项、资源与示教点。动作依然以工位ID/动作ID进入原独立任务，资源和停止规则保持原语义。配置经过同一任务草稿及应用事务，已发布会话保存冻结副本，不热更新执行。

专项命令：

```powershell
dotnet run --project tools/MotionControl.OperatorPages.Checks/MotionControl.OperatorPages.Checks.csproj --no-build -- --shared-mechanisms
```

该检查使用真实 `TaskMachineController` 和内存设备验证任务、资源与停止逻辑，再检查真实 WPF 配置和操作控件的分发；正式控制器反馈及屏幕行为由主任务使用双轴 Host 工程验证。停止用例明确断言输出仍保持、资源仍 Blocked，随后只对本检查内存区域显式核查后关闭，不把自动清输出或解锁作为“收尾成功”。
