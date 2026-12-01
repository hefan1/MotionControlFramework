# 龙门设备具名动作样例

这是独立验证工具中的**设备项目代码**，不会进入通用 Host 默认构建。工艺顺序仍在任务列表中；`GantryGripActions` 只处理夹爪夹紧、Z 轴到位复核和两路夹具反馈。

设备专用 Host 的编译期登记示例：

```csharp
var actions = new DeviceActionRegistry();
GantryGripActions.Register(actions);
return actions;
```

同时在该 Host 项目中显式引用 `MotionControl.GantryActions.csproj`。任务节点使用 `kind: "DeviceAction"`、`actionId: "gantry.closeGrip"` 和空 `parameters`；所属资源范围须持有 `Axis:Gantry_Z` 与 `Output:Grip`。缺少登记的通用 Host 会在装载前拒绝该任务，不会默默运行一段缺失的 C# 代码。

从验证工具的独立入口创建工程：`MotionControl.DeviceScenarios.Checks.exe create-gantry-action <新工程目录> <端口>`；先设置 `MOTIONCONTROL_SCENARIOS_ROOT` 为 `artifacts/device-scenarios`。此入口显式生成 `gantry.closeGrip` 任务，之后用 `serve-gantry-action <工程目录> <软件控制器exe>` 提供设备反馈。普通 `create` 和 `serve` 入口保持原样，也不会向其他设备注入这项动作。正式 WPF 需使用已显式引用本类库并登记动作的设备项目构建；通用产品的默认登记表仍为空。

动作先核对 Z 轴已回零、使能、停稳且在 10±0.05 mm；再核对夹爪当前松开反馈，写入夹紧 DO 并等待夹紧到位、松开到位两路有效且互斥。暂停、超时或反馈未知时保留夹紧输出和未确认资源供现场核查，不自动松夹。设备坐标、IO 名称、保持方式和超时须由目标设备项目重新定义；不要直接复制本样例到其他机台。
