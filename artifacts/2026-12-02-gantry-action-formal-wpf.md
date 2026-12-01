# Gantry 具名 C# 动作：正式 WPF 与软件控制器验收

日期：2026-12-02。产品源码基线 `3621379`；正式 Host 使用隔离产品工作树 `F:\Work\运动控制框架\worktrees\device-action-proof-20261202` 的 Release `MotionControl.Host.Wpf.exe`。该工作树仅为本轮设备验收，显式引用 `MotionControl.GantryActions` 并在 `HostDeviceActionRegistration` 登记 `gantry.closeGrip`；这两处设备专属改动不并入通用产品。所有工程、模型和运行记录位于该工作树的 `artifacts\device-scenarios\`，各轮使用不同工程目录和软件控制器端口。

## 契约与样例边界

- `GantryCycle.json` 的 `step-3` 是 `DeviceAction`，`actionId=gantry.closeGrip`；原来的夹爪 `SetOutput(true)` 被唯一替换，其他任务节点不代替它发夹紧输出。通用空注册表加载同一任务明确拒绝；隔离 Host 显式登记后加载成功。
- 样例仅在收到 `SourcePresent` 后占用 `TransferArea`，完成搬运并退出区域后才执行 3000 ms 周期间隔。等待、作业区和间隔是三个顺序兄弟节点。夹爪 C# 模块只核对 Z 轴取料位置、读输出与双到位反馈、下发夹紧并等待反馈；写输出前复查取消。
- 以上是设备样例，不是通用 Host 的焊接或龙门硬编码，也不构成第二套调度器。轴映射、IO 映射、轴手动和 IO 监控页面未修改。

## 正式窗口结果

| 工程 | 正式 WPF 操作与设备反馈 | 退出与恢复结论 |
| --- | --- | --- |
| `GantryActionWpfNormal-20261202-05` | 完成 3 次模型确认的放料；顶栏停止确认双轴停稳、无待处理报警。 | 当时的 3000 ms 间隔仍在 `TransferArea` Scope 内，停止取消该 Scope，留下 5 个 `.guard`。Host PID 36380 退出，断卡前 `ShutdownOutputs` 为 Grip=false，控制器 PID 40684 经模型确认关闭。**这是停稳后的保留交接，不是干净资源关闭。** |
| `GantryActionWpfFault-20261202-06` | 在启动前仅向软件控制器注入夹爪反馈卡滞。正式“当前报警”页显示 1 条 `TASK_DEVICE_ACTION_FAILED`，含工位“双轴龙门上下料”、任务 `GantryCycle`、步骤 `C#夹爪夹紧并确认 (step-3)`、动作 `gantry.closeGrip`、原始原因“夹爪夹紧超时，保持输出并等待现场核查”。 | 常规“终止任务并关闭会话”因资源 Blocked 拒绝后，同会话仍能打开只读资源核查；X=0、Z=10 且均停稳，Grip 输出有效，GripClosed/GripReleased 均无效，解除隔离按钮禁用。顶栏停止再次确认轴停稳。Host PID 51196 关窗退出并留 `ShutdownOutputs` Grip=true；模型拒绝把有效输出当安全关闭。随后独立恢复工具先保存 DO/DI/轴/5 个 guard，再解除卡滞、令 DO4=false，确认 DI4=false/DI5=true 后关闭控制器 PID 29916。原资源与报警证据未删除，**这不是产品清料或产品资源恢复验收**。 |
| `GantryActionWpfClean-20261202-07` | 修订样例后，正式 Host 运行并由模型确认 9 次完整放料。顶栏停止时工位停在 Scope 外的“等待下一周期间隔”，无待处理报警；在运行工作台诊断中执行“终止任务并关闭会话”，UI 显示“任务已停止，会话已关闭，设备控制权已归还”。 | 当前会话的 `.guard` 文件由 5 降为 0。正式 Host PID 40008 关窗退出，断卡前快照 Grip=false；软件模型 `settled=true`、控制器 PID 39952 退出。重开同工程的 Host PID 41848 可连接同一控制器且无资源 guard，但仍弹“设备恢复状态”；原 `AutomaticRun.pending` 未退役。重开窗口也已退出。**任务资源清洁关闭通过；重新启动自动生产未验收。** |

恢复模块核对时间线表明，`AlarmContinuity.pending` 的修改发生在同工程重开之后：新 Host 将原 `.clean` 标记转为本会话 `.pending`。不能把它归为首次正常关窗后遗留的文件。

`GantryActionWpfNormal-20261202-02` 在占用区域内等待来料时超时；`-03` 和 `-04` 两轮在夹取进行中由测试脚本过早撤去来料，造成夹持物料反馈超时。三轮均保留为失败证据，不计入正常退出。之后正常短测始终保持 DI1 有效，避免改变在途物料。

## 证据定位

证据根：`F:\Work\运动控制框架\worktrees\device-action-proof-20261202\artifacts\device-scenarios\`。

- `GantryActionWpfClean-20261202-07\CleanTaskSessionFormalWpf.jpg` 与 `CleanTaskSessionAccessibility.txt`：正式窗口显示会话关闭与控制权归还。
- 同目录 `DeviceModelEvidence.json`：9 次放料、模型 settled；`Machine01\Runtime\ShutdownOutputs\*.json`：断卡前 Grip=false；`RestartRecoveryPromptFormalWpf.jpg`、`RestartConnectedAccessibility.txt`：重开恢复提示与重新连接；`Machine01\Runtime\ResourceGuards\`：任务会话关闭后无 `.guard`。
- `GantryActionWpfFault-20261202-06\CurrentAlarmFormalWpf.jpg` / `CurrentAlarmAccessibility.txt`：正式当前报警；`BlockedResourceInspectionFormalWpf.jpg` / `.txt`：同会话轴与 IO 核查、输出有效时禁解除；`CloseFailureAccessibility.txt`、`StoppedFaultAccessibility.txt`：常规关闭被拒与顶栏停稳。
- 同故障目录 `Machine01\Runtime\ShutdownOutputs\*.json`：断卡前 Grip=true；`GantryActionFailureBeforeRecovery.json`、`GantryActionRecovery.json`：恢复前 DO4=true、DI4=false、DI5=false、轴停稳以及独立释放结果。
- `GantryActionWpfNormal-20261202-05\NormalStopAccessibility.txt`、`DeviceModelEvidence.json` 和 `Machine01\Runtime\StateTransitions\*.jsonl`：早期停稳但资源保留的过程。

## 定向检查与边界

- 验证工具 Release 构建成功、0 错误；隔离 Host Release 构建成功、0 错误。隔离树缺少 ZMotion 原生 DLL 的既有警告不影响本轮 Virtual 软件控制器。
- `create-gantry-action` 对新工程检查通过；`MotionControl.GantryActions.Checks` 验证“通用 Host 未登记时拒绝，显式登记后加载成功”。模型进度文件只在确实放料完成时增加，不把仅启动任务记为循环完成。
- 软件控制器证据仅证明框架的任务、C# 动作、轴和 IO API 链路；不证明机械干涉、实际接线、安全回路和真实伺服制动。重开时的 `AutomaticRun.pending` 属于当前保守恢复契约，应由产品恢复模块按现场要求决定收尾，不得为测试直接删除。
