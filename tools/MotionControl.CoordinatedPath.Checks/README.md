# 多段轨迹实际执行专项

本工具自动启动独立端口的软件控制器，经过正式 Virtual 适配器、MachineTaskDevice、任务持权和 Runtime 手动任务准入执行。结束前逐轴停止并回读确认停稳，再断开、关闭本工具启动的进程；不连接现场控制卡，不使用用户的设备项目。

```powershell
dotnet build tools/MotionControl.VirtualController/MotionControl.VirtualController.csproj -c Release
dotnet run --project tools/MotionControl.CoordinatedPath.Checks/MotionControl.CoordinatedPath.Checks.csproj -c Release -p:MotionControlIncludeOfflineSupport=true
```

可在末尾加 `-- 传感器`、`-- 迟到` 等标题片段，仅运行相关检查。诊断和身份文件保留在本次创建的系统临时目录，名称以 `MotionControl.CoordinatedPath.Checks-` 开头。

当前26组：原14组运动检查、3组边界复核、9组任务草稿与正式任务执行检查。`-- 任务轨迹` 只运行后9组。草稿检查经过正式工作区保存/应用，随后通过正式任务引擎和真实Virtual适配器执行；更新核对来源签名、草稿签名、所选节点内容及任务修订，并保留原节点的时限与超时报警关联，保存不会自动应用。保存起点仅作核对，不隐式定位。路径超时在真实停组收尾后上报已配置的关联报警，保留调用归属和全部资源。

`CoordinatedPath` 任务节点通过可选 `ITaskCoordinatedPathMotion` 端口执行同一个路径核心，整条路径持有轴和边界DO资源。暂停意图在任务锁内只写 `TaskPathStopRequest`，各边界与实际派发前核对；当前段在锁外取消并受控收尾。中断后保留资源与不可重放原因，不重发可能已经执行的运动或DO。正常暂停可继续的其他节点不因此改变。

执行入口为 `MachineTaskDevice.RunCoordinatedPathAsync`，输入是不可变的 `CoordinatedPathRequest`。支持同卡、有序的两根毫米轴，直线、圆心终点式圆弧、空移、绝对或相对坐标，以及段起点和终点的逻辑输出。每段必须真实轴组到位停稳，输出写入并读回确认后才继续。空移使用同组直线和填写的速度，不自动改变输出。不提供连续缓冲、段间速度平滑、整圆或螺旋插补。

圆弧使用可选的 `ICoordinatedArcMotionCard`，本轮只接入并验证 Virtual；未验证的厂商仍拒绝，不根据原生函数声明自动放行。定义前核对了产品中的厂商原始声明：

- `ZMotion/VendorApi/Native/Zmcaux.cs` 的 `ZAux_Direct_MoveCirc` / `ZAux_Direct_MoveCircAbs` 分别使用相对/绝对终点与圆心，原始方向值为 0 逆时针、1 顺时针。
- `Leadshine/Native/LTDMC.cs` 分别声明单段 `dmc_arc_move_center_unit` 和连续路径 `dmc_conti_arc_move_center_unit`；卡型、坐标模式、方向及停止缓冲行为仍须由对应适配器验证。

因此本轮契约只表达按有序平面的绝对终点、绝对圆心、方向和独立动作凭证；保留原有命令身份、固定租约、迟到停止墓碑和在途结算。控制器根据同一个弧长时钟推进两轴位置和切向速度，未使用两次单轴定位来代替圆弧。

软件控制器带轴传感器时，端点和圆弧解析极值须在物理硬限位范围内；每次轨迹更新前确认全组伺服、可信回零、报警与限位。限位异常整组故障停并保留重新回零要求。十三轴示例的专用机构模型没有声明组动作，模型启用时明确拒绝；插补使用独立的通用轴组配置。

这些检查验证软件轴反馈及任务收尾，不替代实体卡、机械安全回路或现场时序验证。正式 Host 的页面观察由主会话单独完成。
