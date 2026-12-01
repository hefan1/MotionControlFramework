# 当前报警精确步骤导航

对照来源：用户指定的固定本地原型快照 second-round-f01-f02-f06-worktree，基线 73e5b5d；views-core.js 的“定位报警步骤”进入现有流程调试并选择真实报警步骤。此记录不把普通工位导航视为精确步骤对齐。

## 实现

- 复用 MachineAlarmRecord.SourceConditionKey 的 task-node:ExecutionId 来源，以及 StationOverviewData.NodeExecutionIds 的当前任务周期证明。
- TaskMonitorLauncher.ReadStationOverview 从当前正式发布会话给出独立 PublishedSessionId 和同源的 StationId、TaskId、NodeId、ExecutionId。未发布、已撤销或连接变化时不提供精确目标。
- 最小不可变 TaskStepNavigationRequest 仅传递导航身份，不包含复位、启动或单步执行许可。原有 OperatorNavigationEventArgs 三参构造保持可用，四参重载携带精确请求。
- 当前报警页在点击时保留原有连接周期、安全观察版本和报警记录身份复核，并再次取得来源。精确证明唯一时显示“定位报警步骤”，进入已有流程调试页面；仍保留普通“查看报警工位”及关联 IO 入口。
- 接收端 TaskMonitorLauncher 和原 TaskMonitorView 再次核对当前发布身份、执行冻结定义、工位和唯一节点调用，然后按 ExecutionId 选中现有步骤树行。重复调用同一子任务时不按同名或同 NodeId 猜选。
- 旧发布、旧运行调用、失效目标、被替换的显示定义或同码多来源报警不接受精确目标。普通无定向查看入口仍可使用。

主任务根 Sequence 在既有步骤树中不显示，因此该不可见容器不提供精确目标，也不会替它选择任一子步骤；可显示的主任务步骤、嵌套节点及子任务节点使用同一证明链。

## 验证

独立专项先建立失败检查，再接通目标定位：

    dotnet build tools/MotionControl.AlarmStepNavigation.Checks/MotionControl.AlarmStepNavigation.Checks.csproj --nologo -v:q -p:MotionControlIncludeOfflineSupport=true
    tools/MotionControl.AlarmStepNavigation.Checks/bin/Debug/net48/MotionControl.AlarmStepNavigation.Checks.exe

专项使用真实任务执行器，主任务连续调用同一子任务两次，第一次完成、第二次等待超时，形成同 TaskId/NodeId、不同 ExecutionId 的两个调用。确认精确选中第二次调用；旧发布、旧调用、失效目标及不再等同执行器的显示定义全部拒绝。导航前后输入采样计数、写入计数及任务状态不变。

正式 Host Release 由本轮插补模块会话统一集成构建通过，0 警告、0 错误。随后仅编译检查工具，不重复构建 Host：

    dotnet build tools/MotionControl.OperatorPages.Checks/MotionControl.OperatorPages.Checks.csproj -c Release --nologo -v:q -p:BuildProjectReferences=false -p:MotionControlIncludeOfflineSupport=false
    tools/MotionControl.OperatorPages.Checks/bin/Release/net48/MotionControl.OperatorPages.Checks.exe --check-filter 真实超时报警调用归属与旧会话隔离
    tools/MotionControl.OperatorPages.Checks/bin/Release/net48/MotionControl.OperatorPages.Checks.exe --check-filter 报警
    tools/MotionControl.OperatorPages.Checks/bin/Release/net48/MotionControl.OperatorPages.Checks.exe --motion-navigation

集成检查以真实绑定的 MachineTaskDevice 和正式任务发布元数据贯穿 Host 提供器、当前报警按钮、MainWindow 路由及原 TaskMonitorView，确认实际页面为“流程调试”且所选行的 ExecutionId 就是本次报警调用。另验证普通工位和关联 IO 入口、接收端旧发布拒绝、同码多来源降级，以及导航不读取硬件、不写输出、不复位、不运行任务、不改变单步运行模式。

结果：来源集成针对检查通过；报警相关 11 组及集中导航 3 组全部通过。独立专项和页面检查均不操作桌面，不代表正式 Host 屏幕验收或物理设备验收。
