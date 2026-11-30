# Framework.Runtime

设备运行时持有单机状态、控制权、安全门禁、手动操作、准备与受控清料。具体工艺由任务配置和任务执行器提供。

## 自动任务与停止

`MachineRuntime` 的自动入口只接受 `MachineControlOwner.TaskEngine`。连接、复位和准备后，Host 取得当前任务控制权，Runtime 在自动启动前复核连接会话、实际控制权、准备、报警、急停和全部映射轴的实时反馈；未知、读取失败或运动未停稳均拒绝启动。任务执行器须提供 `IAutomaticProductionPause` 及资源恢复状态。`MachineControlOwner.None` 用于仅手动的配置。

机台启动输入经 `SetTaskStartHandler(Func<CancellationToken, Task>)` 回调 Host，与屏幕任务启动共用同一准入路径。停止请求优先登记，已排队的旧启动不能越过停止代次。`StopAutomaticProductionAsync` 请求任务受控暂停并核实轴停稳与资源收尾；失败、超时或状态未知保留核查门禁。停止保留任务会话、资源与输出，复位不会自动清料或启动任务。`StateTransitioned` 按提交顺序发布整机状态变化，Host 将其写入诊断日志。

## 准备、手动和清料

`IStationPreparation` 可由任务准备适配器实现。准备前复核当前连接、操作员身份、模式、停止代次、报警、急停、轴反馈和任务资源；完成准备只赋予本连接内的就绪资格。普通手动轴与 IO 操作也使用 Runtime 的控制权、互锁和实时反馈门禁。急停由硬件安全回路执行，逻辑 DI 用于监控与联锁。

连接前调用 `ConfigureControlledClearanceProfiles` 注册固定方案，并用 `SetClearanceRecordCallbacks` 配置独立持久证据。人工清料使用 `StartControlledClearanceAsync(profileId, expectedSession, identityVersion, stopGeneration, token)`；Runtime 复核身份、连接、报警、急停、轴停稳、完整资源独占与证据落盘。`ControlledClearanceProfiles` 供界面只读展示，`ActiveControlledClearanceProfileId` 标识实际执行或隔离的方案。失败后保持隔离；`ConfirmControlledClearanceRecoveryAsync` 再次核查后台收尾和方案声明的现场反馈，不能借核查删除旧生产资源或快照。

## 变量与恢复

`DeviceVariableStore` 按名称维护带类型的运行值。Host 在本机 `Runtime/RecoverySnapshot.json` 保存 v2 变量快照和核查原因；该文件不提供跨进程工步续跑。当前进程内的任务继续资格由任务执行器、会话身份和完整收尾屏障决定。旧版工位快照仅作为历史证据保留，不能转换为 v2 或直接续跑。配置签名、变量定义或持久资源记录不可信时，启动和清料继续保持阻断。