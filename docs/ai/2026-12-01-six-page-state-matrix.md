# 六页状态、正式入口与原型截图边界（2026-12-01）

## 对照范围与证据口径

- 原型固定为 `F:/Work/运动控制框架/backups/browser-prototype/second-round-f01-f02-f06-worktree`，已读取该目录的 `AGENTS.md`，`git rev-parse --short HEAD` 为 **73e5b5d**。以下简称 P。
- WPF 为 `F:/Work/运动控制框架/MotionControlFramework` 当前共享工作树；初审 HEAD 为 **2678ac0**，下文当前状态已更新为 G1/G2/G3 软件补齐后的源码与检查结果，本轮未提交改动也属于审阅对象。以下简称 W。后续提交号应以主任务交付记录为准。
- 本文通过本地源码、现有原始图片和针对检查核对；没有访问浏览器或桌面，没有重建网页、拼接页面或生成缺失截图。初审遵守正在运行的 Host PID47180 的构建禁令；主任务确认退出后，共用机构功能实施才做了获准的 Debug 集成构建。
- “源码已核对”表示入口、状态来源与调用链存在且相符；“针对检查通过”表示所列软件检查经过实际执行；两者都不等于已取得同状态的原型/WPF截图或完成实物验收。
- 此处核对六页的主要查看、配置、执行、拒绝、停止及恢复方向，不扩大为全部任务步骤、全部运动卡/通讯接口或连续缓冲控制器能力的全量验收。
- **最新正式窗口状态统一标为“待主任务补充”**。已有正常路径或通讯窗口的阶段观察不在此推断为最终版本结果；新增共享机构空值/名称窄修已在窗口退出后强制刷新标准UI及Host/检查复制并通过专项，仍不以软件通过替代最终窗口记录。

## 确定差异及本轮处理

| 项 | 审阅发现 | 当前处理与边界 |
| --- | --- | --- |
| G1 工位操作的共用机构 | P `views-engineering.js` 的 `pages.stationActions` 有“工位动作 / 共用机构动作”；`module-workbench.js` 有机构配置、关联反馈、任务动作与核查上下文。初审 W 只有工位按钮。 | **软件已完成**：`TaskMachineConfiguration.SharedMechanisms`、配置控件、只读反馈与操作分组已接入；动作引用原工位 `OperatorActions`，不新增自动状态机或控制权。配置、冻结、执行/拒绝/停止、输出与资源保持的检查通过；随后显式 null 保留及名称显示两项窄修也已红→绿。最新正式窗口：待主任务补充。 |
| G2 插补轨迹保存与复用 | P `interpolation-page.js` 有“保存到任务库草稿 / 更新任务中的轨迹”；初审 W 只有页面内存段、预演和手动执行。 | **软件已完成**：`InterpolationMotionView.TaskDrafts.cs`、`CoordinatedPathNode`、`CoordinatedPathTaskDraftStore` 接入新建/更新/读取草稿、来源及修订保护、原任务其余步骤保留和冻结执行图。路径专项26项、MachineDevice56组及页面专项通过；默认页面集成回归0失败。最新正式窗口：待主任务补充。 |
| G3 报警的精确步骤入口 | P `views-core.js` 在存在可靠 `alarmStepLocations` 时显示“定位报警步骤”，进入流程调试选择具体工步；初审 W 仅能可靠定位工位和关联输入。 | **软件已完成**：当前发布会话的唯一执行映射生成 `TaskStepNavigationRequest`，报警页重新核对来源，Host 导航前后再核对发布身份及唯一调用，最终以 `FocusExecutedStep` 选中实际工步。旧会话、历史/歧义来源仍拒绝定向，既有工位与输入链保持覆盖；当前默认集成回归通过。最新正式窗口：待主任务补充。 |

共用机构配置复用任务工作区的保存、来源冲突检查、应用事务和发布冻结。机构动作明确引用“工位ID + 操作ID”；执行仍由 `TaskMachineOperations.RunOperatorActionAsync` 进入原工位任务作用域。资源占用、异常隔离与释放仍由任务的 `ResourceScope` 执行；关联清单本身不授予资源或运动许可。原有独立操作互斥、自动生产互斥、权限/准备/连接复核和整机停止路径继续生效。

配置契约为 `Parameters/TaskMachine.json` 中可省略的 `sharedMechanisms` 列表；旧工程省略时默认为空，不生成机构或动作。显式空值、重复/失效引用在校验中拒绝。现有 `schemaVersion=1`、工位按钮和任务正文格式继续使用；保存了机构字段的配置需使用理解该字段的新版程序，旧版严格解析器不应被绕过。

### 共享机构与工位入口的边界复核

复核范围仅为本轮新增机构模型、配置编辑、只读反馈及工位操作入口，未扩展到其他页面。

| 边界 | 源码结论 |
| --- | --- |
| 通用框架与设备工艺 | 模型只引用逻辑工位/轴/IO/准备/资源/示教点和已有动作；设备专用双轴名称仅出现在验证工程。未恢复 `IStationFlow`，未新增自动工位状态机或厂商专用核心判断。 |
| 动作准入与互斥 | 配置发布使用原工作区事务与会话冻结；执行/停止仍进入原 `TaskMachineOperations` 和 Runtime。分组、反馈文字及按钮状态不授予设备许可，也不自动解除隔离或关闭输出。 |
| 页面职责与保护页 | 配置控件仅编辑草稿，反馈读取为只读，主窗口新增 partial 仅调用既有导航。机构功能未改主窗口 XAML、原型或轴映射/IO映射/轴手动/IO监控四个保护页。 |
| 本次发现并窄修 | 编辑器原来把显式 null 列表补空；现构造、选择及采集前拒绝 null 机构/子集合/空记录，沿既有目录错误入口显示，原草稿保持。两个机构选择框现以明确名称文本显示，对象只存 `Tag`，避免显示类型名。两项独立输出针对检查红→绿，未重建正在运行的正式 Host。 |

上述范围未发现其他确定的框架边界或保护页偏离；正常配置的最新正式画面仍待主任务补充。

## 1. 工位操作

原型入口：P `views-engineering.js` → `pages.stationActions`，共用机构部分进入 `module-workbench.js`。W 入口为 `StationOperatorActionsView`；分组只改变查看范围，不读取新会话或自动启动。

| 状态 | 适用行为与当前 W 核对结果 | 原型截图证据 |
| --- | --- | --- |
| 未连接 / 未读取 | 明确连接或流程未确认；已应用按钮不能从磁盘草稿猜测。机构反馈读取失败或连接变化时清空旧反馈并显示未知。可进入配置查看。 | 未取得工位操作页本身的此状态截图。 |
| 已加载 / 待操作 | 从当前已发布会话读取冻结工位按钮和机构关联；按手动、准备有效、整机就绪等条件显示可操作性，点击仍重新准入。没有按钮/机构时分别说明。 | `75-单机构回零完成.jpg` 只证明从工位操作进入准备页的关联上下文，不是工位操作就绪画面。 |
| 执行中 / 停止收尾 | 原独立任务执行器提供步骤和结果；当前操作运行、取消、暂停或待核查优先于“下次需准备”。停止复用整机停止，不能另开第二个机构动作。 | 未取得工位操作页执行或停止的直接截图。 |
| 完成 | 由任务完成及轴/资源收尾确认后显示完成；完成后再说明下次操作需重新准备，不能在执行中误报“请先准备”。 | `75` 为准备完成，不能当成工位单次操作完成。 |
| 错误 / 未知 | 报错、断连或停止未确认明确显示；已有操作或资源待核查时禁止后续独立动作和自动启动。机构关联失效在正式配置检查中拒绝，不静默丢弃。 | 无本页同状态直接图。 |
| 恢复 | 保留操作上下文、输出与资源；先停止/核对现场、按原资源核查和会话结束路径处理，再重新读取和准备。机构分组不自动清输出、解锁或重启。 | `79/81/85` 等是流程/请求核查的历史图片，不能替代机构操作恢复画面。 |

真实入口与源文件：

- W `src/UI/MotionControl.TaskEngine.Wpf/Monitoring/StationOperatorActionsView.cs`、`SharedMechanismActionsPanel.cs`：查看、执行意图、停止、配置导航。
- W `src/Host/MotionControl.Host.Wpf/Tasks/TaskMonitorLauncher.OperatorActions.cs`、`TaskMonitorLauncher.SharedMechanisms.cs`：发布会话映射、状态优先级、后台只读轴/IO采样及返回时会话复核。
- W `src/UI/MotionControl.TaskEngine.Wpf/Editing/SharedMechanismConfigurationEditor.cs`、`TaskConfigurationView.SharedMechanisms.cs`：同一工作区内配置机构、工位、动作、轴/IO、准备、资源与示教点。
- W `src/Tasks/MotionControl.TaskEngine/Machine/TaskSharedMechanismValidator.cs`、`TaskMachineController.SharedMechanisms.cs`：引用校验与会话副本。
- W `src/Application/MotionControl.TaskEngine.MachineDevice/TaskMachineOperations.cs` → `RunOperatorActionAsync`；`TaskMachineController.OperatorActions.cs` → `ExecuteOperatorActionAsync/StopOperatorActionAsync`；Runtime → `RunTaskOperatorActionAsync/StopPanelAsync`。

## 2. 当前报警

原型入口：P `views-core.js` → `pages.alarms`。W `CurrentAlarmsView` 读取运行时报警记录，区分软件记录、当前有效连接和现场输入。

| 状态 | 适用行为与当前 W 核对结果 | 原型截图证据 |
| --- | --- | --- |
| 未连接 / 读取失败 | 未提供运行时显示未读取；断连已有记录显示留存记录和当前状态未知。读取失败不伪装为零报警，不沿用旧定位。 | 未取得当前报警页直接图。 |
| 已加载 / 无记录 | 搜索、清除筛选、刷新、稳定选择和详情可用；无记录仅表示软件服务无记录，启动条件另外核对。 | `96/97` 是流程页，不能证明报警空态。 |
| 报警活动中 | 停机/非停机分类、原因、时间、关联输入记录和设备处理指导来自实际报警服务。唯一当前调用可进入流程调试并精确选择实际步骤；任务/节点显示名称不替代发布身份和执行Id。 | `85-多任务步骤报警定位.jpg` 显示流程页的报警步骤与原因，只覆盖定位后的目的页。 |
| 条件解除 / 已完成处理 | 停机报警可保留为待复位；非停机提示按服务恢复规则消失。详情恢复指导不能覆盖当前条件仍有效的事实。 | 无报警列表条件解除或清除后的直接图。 |
| 错误 / 歧义来源 | 历史或多来源同码记录不能凭同名工位或输入猜测定位；只打开通用页面。连接代次变化阻止旧页面提交导航。 | 无旧会话/聚合歧义来源的直接图；已有软件针对覆盖。 |
| 恢复 | 显示维护核查方向；清警/复位走正式设备控制入口，复位不自动启动。恢复拦截与无报警可以同时存在。 | `81/85/114` 属流程核查或复位对话，不是报警页恢复详情的同状态图。 |

真实入口与源文件：

- W `src/Host/MotionControl.Host.Wpf/Operation/CurrentAlarmsView.xaml(.cs)` → `RefreshDisplay/ShowDetails/Navigate`。
- W `OperationSnapshot.cs`、`Tasks/TaskMonitorLauncher.Overview.cs`：当前只读工位、发布会话身份及执行调用到任务/节点的映射。
- W `src/Core/MotionControl.Framework.Contracts/Alarms/MachineAlarmRecord.cs` 的 `SourceConditionKey` 与 Runtime `MachineAlarmService`：保留唯一来源证据，同码聚合歧义不恢复为虚假的唯一调用。
- W `MainWindow.OperationPages.cs` 接 `TaskStepNavigationRequest`；`CanFocusAlarmStep/FocusAlarmStep` 和监控器 `CanFocusExecutedStep/FocusExecutedStep` 在导航目标复核唯一调用。此路径只选择/滚动工步，不读取或启动任务；无精确证据仍保留普通页面查看。

## 3. 流程调试

原型入口：P `views-operation.js` → `pages.flowDebug`；`full-app.js` 处理显式进入、单步和核查。W 复用任务监控器，不恢复已删除的 C# 工位流程入口。

| 状态 | 适用行为与当前 W 核对结果 | 原型截图证据 |
| --- | --- | --- |
| 未连接 / 未读取 | 显示连接、读取流程和准备方向；页面导航不发动作。未读取时不以磁盘任务树充当执行进度。 | `96-流程未读取提示.jpg` 直接覆盖“控制器已连接但流程未读取”，**不覆盖真正未连接**。 |
| 已加载 / 只读查看 | 可选工位、浏览任务树和详情；查看节点与执行节点分开。进入流程调试是显式动作，需要正式许可。 | `97-流程读取后步骤.jpg` 覆盖已读取、待启动、步骤列表；不是已进入单步运行。 |
| 执行中 / 等待一步 | 调试会话使用实际任务执行器；只放行该工位当前待授权步骤，不把树中任意所选节点变成执行指令。自动运行会话不能直接切成单步。 | `88/89/107/121` 文件涉及暂停、资源等待或耗时；本审阅未把未逐张确认的文件直接认定为单步执行证据。 |
| 完成 | 实际节点与工位结果保留为完成；列表浏览或跳转不会改变执行状态。 | `85` 中仅第一步显示完成、第二步报警，不能当成整个任务完成。 |
| 错误 / 中断 | 等待、超时、资源与轴/IO质量来自结构化快照；当前查看位置不覆盖真实错误工步。错误显示原信息，失败不自动跳到下一步。 | `85` 直接覆盖多任务第二步骤等待超时、故障停机及核查方向。 |
| 恢复 / 结束调试 | 同会话继续需复核原状态；停止、结束会话及资源核查走原任务操作入口；跨重启不凭旧树恢复许可。 | 现有文件名涉及 `81/92/114/115`，未在本审阅逐张确认，不作为已取得完整恢复同状态截图。 |

真实入口与源文件：W `Tasks/TaskMonitorLauncher.StepDebug.cs` → `StartStepDebug_Click/ExecuteDebugStepAsync`；`src/UI/MotionControl.TaskEngine.Wpf/Views/TaskMonitorView.StepDebug.cs` → `CanExecuteDebugStep`；正式命令为 `TaskMachineOperations.StartStepDebugAsync/ReleaseDebugStepAsync`，底层仍为当前 `TaskMachineController`。

## 4. 插补运动

原型入口：P `interpolation-page.js`，任务轨迹模型在 `continuous-path-model.js`。W 路径编排和画图不直接下发设备动作；真实执行通过正式任务设备及 Runtime 许可。

| 状态 | 适用行为与当前 W 核对结果 | 原型截图证据 |
| --- | --- | --- |
| 未连接 / 能力不明 | 轴、位置、后端能力或当前任务会话未确认时说明原因并拒绝实际执行；不能用默认坐标补齐未知反馈。 | 已核对图片均有有效来源，未取得未连接同状态图。 |
| 已加载 / 编辑 | 根据当前卡、实际映射与单位选择参与轴；支持段编辑、绝对/相对坐标、圆弧方向、输出事件、复制/排序/删除与示教取值。可保存新任务草稿、更新既有轨迹并重新读取；其他草稿内容和原任务未编辑元数据保持。 | `浏览器-双S与段输出.jpg` 覆盖相对圆弧、空移、段列表和预演输出记录；不证明真实 DO。 |
| 预演 / 执行中 | 预演仅画图并模拟事件，不写轴/DO。实际执行由 Runtime 操作许可进入 `MachineTaskDevice`；停止沿顶栏正式停止路径。当前已执行轨迹与后续草稿修改需分开显示。 | `浏览器-圆弧试走.jpg` 明示“手动插补命令未接入”、图形预演不向设备下发；不能作为实际运动证据。 |
| 完成 | 真实位置及停稳反馈才构成设备完成；绘图结束仅为预演完成。完成后说明下一次动作需要重新准备。保存草稿不改运行任务，须检查应用后重新读取。 | `浏览器-圆弧轨迹.jpg` 仅覆盖图形预演完成。没有当前正式控制器执行完成的原型截图。 |
| 错误 | 几何、单位、限位、旧输出映射、会话、权限、准备或执行错误明确拒绝；保存冲突不覆盖当前任务或丢弃其他草稿。 | 无几何错误、来源失效、任务保存冲突同状态直接图。 |
| 恢复 | 停止后先核对轴、输出、资源与任务会话，重新准备；失败不把重画轨迹当成恢复许可。路径持久化使用起点/容差和正式任务运行规则，不能凭上次画面继续。 | 无实际设备停止/恢复或保存后重载执行的原型同状态直接图。 |

真实入口与源文件：

- W `Operation/InterpolationMotionView.xaml(.cs)` → `StartTrial_Click/StartInterpolation_Click`；`InterpolationMotionView.TaskDrafts.cs` → `SavePathTaskAsync/LoadLinkedPath_Click`。
- W `src/Tasks/MotionControl.TaskEngine/Editing/CoordinatedPathTaskDraftStore.cs`、`Definitions/CoordinatedPathNode.cs` 及相应校验/执行文件：复用任务模型和草稿事务。
- W `src/Application/MotionControl.TaskEngine.MachineDevice/MachineTaskDevice.Coordinated.cs`、`CoordinatedPath/MachineTaskDevice.CoordinatedPath.cs`：正式路径、组停止、DO读写与资源收尾，不能由原型几何图替代。

范围差异明确保留：原型还有更多曲线、PWM/距离事件等编辑类型；本轮主链为已实现且已声明能力的直线、圆弧、空移与段起终点 DO，以及路径保存/任务执行。不将逐段到位停稳写成连续缓冲路径，不以一个软件后端通过代表全部实物卡。

## 5. 设备配置

原型入口：P `views-configuration.js` → `pages.deviceConfig`，汇总设备工程、轴映射、IO映射、安全联锁。W `EquipmentConfigurationWorkspace` 集中复用现有四页，没有重写受保护映射页。

| 状态 | 适用行为与当前 W 核对结果 | 原型截图证据 |
| --- | --- | --- |
| 未连接 / 新工程 | 正式创建 v2 工程、打开、载入配置；连接来源与参数可查看。读取失败显示具体错误，不偷偷换用另一个工程。 | `125-完整工程交接范围拦截.jpg` 覆盖设备配置未连接与导入错误对话。 |
| 已加载 / 查看或编辑 | 当前工程身份、控制卡/资源、保存快照、导入导出、预览差异、备份与变更记录入口存在。各原页面保留自身保存准入。 | `125` 背景仅部分设备工程区域，不能据此验证四个区域的全部内容。 |
| 执行中 | 本页“执行中”指文件/工程事务或连接处理；配置应用需设备停止并安全断连。设备正在运动时不允许用本页改运行配置。 | 无工程事务进行中的直接图。 |
| 完成 | 文件保存和应用结果明确；应用后旧进程上下文锁定，要求正常关闭再重开，不能宣称当前运行会话已经热更新。 | 无保存、成功应用或重开后的同状态图。 |
| 错误 | 引用、后端、权限、任务草稿冲突、恢复记录或文件写入错误明确显示；候选预检失败不覆盖现场配置。 | `125` 直接覆盖旧原型不支持某多任务导入的拒绝；该旧限制本身不是要求 W 复刻的功能。 |
| 恢复 | 处理未完成应用时使用事务记录和备份；恢复失败禁止连接，保留诊断。备份列表查看不等于自动恢复。 | 无工程应用中断/备份恢复的直接图。 |

真实入口与源文件：W `Operation/EquipmentConfigurationWorkspace.xaml(.cs)`；`Configuration/EquipmentProjectView*.cs` 的创建、打开、导入、预览、`ApplyProjectCandidateAsync/ApplyAndReportAsync`、历史与备份；`App.EquipmentProject.cs` → 正式 `MachineProjectCreationService/MachineProjectPackageService`，应用门禁与 `RecoverPendingApply`；控制器连接由 `App.EquipmentProject.Connection.cs` 接入。

已确认结构差异：P 以连续区块和快捷定位组织四个区域，W 以四个页签复用已有页面。主配置入口没有因此缺失；此报告不将两种布局称为像素或逐项交互一致。

## 6. 通讯配置

原型入口：P `views-communication.js`、`communication-config.js`，区分配置对象、模板、测试和结果。W 的工程通讯独立于运动卡连接；“运动控制器未连接”与“选中通讯对象未连接”不能混为一个状态。

| 状态 | 适用行为与当前 W 核对结果 | 原型截图证据 |
| --- | --- | --- |
| 未连接 / 未读取 | 可读当前工程配置和对象树；未选连接、配置读取失败、运行时缺失或传输不支持均有原因。不能以回复示例填实际接收区。 | 固定快照目录未提供本审阅已核对的通讯页直接截图。 |
| 已加载 / 待连接 | 配置连接和模板、校验、保存/放弃；联机只用已保存配置。脏草稿须先保存，参数保存会关闭旧会话并要求重连。 | 无已保存对象/模板的同状态图。 |
| 执行中 / 监听 | 异步连接、TCP服务端监听、发送、接收、请求回复或 Modbus 事务；有忙碌和取消状态。发送前复核当前工程、身份、已保存连接及停止/恢复门禁。 | 无联机收发或取消的同状态图。 |
| 完成 | 显示实际读取报文/数据；发送写入传输层与外部设备执行结果分开。Modbus写入必须显示实际确认。 | 无真实回复或事务确认的同状态图。 |
| 错误 | 超时、远端关闭、连接故障、参数错误、配置/身份变化明确报错；旧回调不能写到另一个对象的结果区，不能把错误当空回复成功。 | 无超时、断连、旧回调或解析错误的同状态图。 |
| 恢复 | 取消/断开作废原会话，按已保存端点重新连接；身份、配置或权限变化后旧连接不再发送。无寄存器映射的 Modbus 服务端明确拒绝启动。 | 无故障后重连同状态图；不将客户端软件回归等同全部服务端/串口实物验收。 |

真实入口与源文件：W `src/UI/MotionControl.EquipmentProjects.Wpf/Communications/CommunicationConfigurationView.xaml.cs/.Tree.cs/.Runtime.cs` → `Save_Click/RunCommunicationAsync/Connect_Click/SendReceive_Click/Receive_Click/ExecuteModbus_Click`；`App.OperatorConfigurationWorkspaces.cs` → 当前工程保存；`App.CommunicationRuntime.cs` → 当前身份/配置/状态门禁；`src/Application/MotionControl.Communications/CommunicationRuntime.cs` 与 `CommunicationSession.cs` → 实际独立传输与取消/断开。

## 已实际打开核对的原型图片

以下路径均相对于 P。图片包含于固定快照不表示拍摄时就是 73e5b5d 的最新画面；多张图片的顶栏仍是早期版本，不能据此声称与本轮六项固定面板或当前 WPF 同状态。

| 原图片 | 实际可见内容 | 不可据此推出 |
| --- | --- | --- |
| `evidence/96-流程未读取提示.jpg` | 流程调试、控制器已连接、流程未读取，读取入口与未读取说明 | 真正断连、单步模式已建立、执行许可已取得 |
| `evidence/97-流程读取后步骤.jpg` | 流程调试、已读取、待启动，工位和步骤/详情 | 单步已运行、任务已完成 |
| `evidence/85-多任务步骤报警定位.jpg` | 流程调试中第二任务等待检测允许超时，前一步完成，当前报警步骤和停机核查方向 | 当前报警页列表/详情、报警清除或本轮 WPF 精确定位的正式窗口结果 |
| `evidence/75-单机构回零完成.jpg` | 设备准备页，来自工位操作，所选搬运机构回零已准备，其他准备未完成 | 工位操作页的执行、完成、恢复画面；整机已准备 |
| `evidence/125-完整工程交接范围拦截.jpg` | 设备配置未连接，导入对话对某旧多任务能力拒绝 | 成功导入、应用、四个配置区域完整布局或全部当前能力 |
| `docs/evidence/2026-11-26/浏览器-圆弧轨迹.jpg` | 圆弧几何图与预演完成说明 | 设备实际圆弧、位置或停稳反馈 |
| `docs/evidence/2026-11-26/浏览器-圆弧试走.jpg` | 圆弧编辑/试走，主操作禁用并写明手动命令未接入 | 正式设备启动或完成 |
| `docs/evidence/2026-11-26/浏览器-双S与段输出.jpg` | 相对圆弧、空移、轨迹段顺序和离线输出事件记录 | 实际DO切换、任务草稿保存/重新读取、控制器连续缓冲路径 |

其余既有图片已列目录定位，但未在本审阅逐张打开确认；不根据文件名扩张覆盖。`WPF-插补与顶栏.jpg`、`WPF-双S轨迹.png` 是历史 WPF 图片，不当作浏览器原型截图，也不当作本轮正式 Host 结果。

## 检查结果与尚需的画面

- 共用机构针对检查已通过：`MotionControl.OperatorPages.Checks.exe --shared-mechanisms`。覆盖正式保存/载入、失效动作/准备引用拒绝、发布冻结、正常执行、并发独立操作拒绝、停止后输出保持与资源隔离、实际新增配置控件、分组按钮和停止分发。
- 默认整套检查新增共用机构组；共享机构阶段日志为 `artifacts/shared-mechanisms-operator-suite-final.log`，随后路径/精准定位集成日志为 `artifacts/operator-pages-with-path-drafts.log`，均为 **77 条“运行”分组、82 条“通过”回执、0 失败**。82包含既有嵌套回执，不能写成82个独立组。首轮旧恢复文案断言已从“复位→启动”更新为验证当前显式继续与不自动清料语义，未改产品迎合旧文字。
- G2 已存软件结果：路径完整26项0失败（`artifacts/coordinated-path-with-task-drafts-final.log`）、MachineDevice默认56组0失败（`artifacts/path-task-machine-device-regression.log`）及页面专项（`artifacts/interpolation-page-task-drafts.log`）。详细过程在验证仓库 `docs/ai/2026-12-01-path-task-drafts.md`。本次收尾只读取现有记录，没有重复这些检查。
- G1 最后的 null 配置保留及名称显示问题另以独立输出项目验证，入口为 `--shared-mechanism-null`、`--shared-mechanism-display`。日志为 `artifacts/shared-mechanism-null-red.log` → `shared-mechanism-null-green.log`、`shared-mechanism-display-red.log` → `shared-mechanism-display-green.log`；两项均红→绿，包含旧工程缺省空列表、12种 null 形状、原草稿不变、已有错误提示入口、两个选择框名称文本及多机构切换不串名。最终标准Release输出曾保留旧方法导致名称专项失败；比对方法IL确认旧产物后，强制重编译UI、刷新Host/检查复制，`--shared-mechanisms` 已通过（`artifacts/shared-mechanisms-release-final.log`），三处标准UI程序集SHA256一致。没有改断言迎合旧产物，也没有把此前整套日志当成此窄修后的整套复跑。
- 双轴正式 Host 工具以 `modeSource=screen/startSource=both` 创建新 v2 工程，带 `PathPlatform` 共用平台和明确工位操作。工具初始只使能、不回零，模型收尾核对实际停稳并先保存位置/DO；该工具不是画面验收的替代。
- 尚缺逐状态的原型直接图主要是：工位操作及共用机构的正常执行/停止/恢复，当前报警页自身的活动/解除/未知状态，流程调试的真实单步许可，插补真实执行和持久化重载，设备工程成功应用/中断恢复，以及通讯真实收发/超时/重连。
- 本轮正式 Host 已有或后续补拍的画面应另存主任务验收记录；没有对应原型状态图时，只能分别报告正式功能观察与原型源码对照，不能写成已经完成同状态截图对齐。

## 主任务最终正式窗口补验

本节为根会话在最终集成构建中的实际观察，独立于上方源码/现有原型图审阅。

- 正式 Release Host 路径为 `src/Host/MotionControl.Host.Wpf/bin/Release/net48/MotionControl.Host.Wpf.exe`。设备控制器来自该输出目录并绑定各自独立工程会话；未用预览窗口代替。
- 工位操作的双轴核查任务实际完成，完成后要求重新准备；最终 PID16104 窗口中，共用机构显示“双轴共用平台”，轴/IO/准备反馈正常，配置入口显示同名机构及关联分组。手动核查与自动运行不能同时执行。
- 正式插补页读取三段已发布任务，实际更新草稿、另存新任务，并提示运行任务未改变。手动页实际执行直线、顺时针圆弧、退回空移；最终图形标记“上次执行”。流程调试中等待许可后执行同一完整多段工步，顶栏自动入口又在最终 PID16104 中执行同一任务。
- 三次路径由独立只读 API 采样，分别取得30、29、30条实际DO=true记录；最终均双轴0且停稳、DO=false。路径按段停稳，不据此声称连续路径。软件模型执行结果和正式窗口观察分别保留。
- 通讯页正式 PID46692 对实际 TCP 对端执行 STATUS，显示 ACK:READY，回复示例没有覆盖；SILENT超时1000ms后关闭旧连接，重连后再次实际收发成功。窗口复验覆盖TCP客户端，其他协议按各专项范围记录。
- 精准报警最终 PID20916：十三轴工程真实焊接请求等待超时；当前报警点击“定位报警步骤”后，流程调试直接选中本次“等待焊接请求”。保留故障/资源记录后请求停止，正常退出，十三轴模型确认停稳后关闭。未把跳转变成进入单步或执行动作。
- 十三轴另有50件适配器自动轮和58件正式Host轮的证据，包含独立反馈交接、并行、OK/NG、堵塞与恢复；不是本次精准导航短轮产生的产量。

真实截图、API摘要和模块报告在同级验证仓库 `docs/ai/evidence/2026-12-01/` 及 `docs/ai/2026-12-01-wpf-six-page-parity.md`。没有对应原型图的状态仍然保持未完成成对视觉核对；设备工程每种成功/失败导入分支、实体串口和实物运动卡没有扩大为均已屏幕验收。

浏览器异常原因已分开确认：8776最初未监听，先恢复原服务；之后用户确认允许，内置浏览器仍明确返回已保存权限拒绝。前者不是权限问题，后者不通过换端口/浏览器绕过。原服务的源码版本也不能替换本报告的73e5b5d基线。

交付时验证工具本地提交为 `af6ef2c869c06682278b55d7c8d4c733461b658f`，产品CI引用同步到该版本。两仓仅本地提交，未推送或声称远端CI通过；未来发布须先让两仓对应提交可被远端取得。新增通讯类库已放入解决方案 Application 分组，最终整个解决方案 Release 构建0警告/0错误。
