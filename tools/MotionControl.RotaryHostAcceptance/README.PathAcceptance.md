# 正式 Host 双轴插补与工位操作验收

`PathAcceptance.cs` 为独立双轴验收工具，不装配十三轴旋转生产模型。它只创建工程、建立设备反馈模型及保存收尾证据；轴回零、插补和工位操作由正式 Host 执行。

供 `Program.Main` 接线的方法为 `CreatePathProject(string root, int port)` 和 `ServePath(string root, string exe)`，均为 `private static`。对应命令约定为 `create-path`、`serve-path`；本文件不改既有入口。

## 工具命令

在验证仓库根目录运行。使用尚不存在的绝对工程目录及空闲端口；每轮验收保留独立工程。

```powershell
dotnet build tools/MotionControl.RotaryHostAcceptance/MotionControl.RotaryHostAcceptance.csproj -c Release -nologo -v:q

$tool = 'F:\Work\运动控制框架\MotionControlFramework-验证工具\tools\MotionControl.RotaryHostAcceptance\bin\Release\net48\MotionControl.RotaryHostAcceptance.exe'
$project = 'F:\Work\运动控制框架\MotionControlFramework-验证工具\artifacts\formal-host-path-20261201'
$controller = 'F:\Work\运动控制框架\MotionControlFramework\src\Host\MotionControl.Host.Wpf\bin\Release\net48\MotionControl.VirtualController.exe'

& $tool create-path $project 19782
& $tool serve-path $project $controller
```

`serve-path` 持续运行，控制器隐藏启动。看到 `PathControllerReady.json` 后再用正式 Host 打开工程。控制器身份绑定该工程的 `ProjectSession.id` 和目录，不能把另一个工程或已经占用端口的进程用于本轮验收。

## 工程内容与引用检查

创建使用正式 `MachineProjectCreationService` 的 v2 工程格式，并通过正式任务、准备配置及工程包校验。

| 项目 | 明确配置 |
| --- | --- |
| 控制卡 | `PathCard`，Virtual 单卡，2 个物理轴 |
| 轴 | `Path_X` / 通道 0、`Path_Y` / 通道 1；mm；软件范围 −40～40 |
| 真实反馈模型 | X 原点/负限位/正限位 DI100/101/102；Y 为 DI103/104/105；模型物理限位 −45～45 |
| 急停输入 | `路径急停` / DI0；本独立模型初值 false |
| 实际输出 | `路径输出` / DO0，activeHigh=true；插补段输出事件使用此逻辑名 |
| 面板来源 | `modeSource=screen`、`startSource=both`；未配置实体启动 DI，本轮使用屏幕启动 |
| 自动工位 | `PathStation` / 路径验收工位，单次 `PathIdle` 任务，只等待 200ms |
| 准备任务 | `PathPrepare`：关闭路径输出、X 回零、Y 回零；`PathReady` 核对两轴零点、原点、限位、急停与 DO |
| 工位操作 | `CheckStart` / 检查双轴起点与停稳，绑定独立 `PathCheckStart` |
| 共用机构 | `PathPlatform` / 双轴共用平台，关联真实双轴、实际 IO、`PathReady` 准备及同一个 `CheckStart` 操作 |

正式工位操作配置保存在 `StationTaskConfiguration.OperatorActions`，由现有 `TaskWorkspaceStore` 发布。`PathCheckStart` 使用 `WaitAxisPosition` 检查两轴已回零、已使能、无报警且在 0±0.02 停稳，再以 `WaitOutput` 读取 DO=false；任务不移动轴，也不改变输出。三项等待分别关联明确的停机报警，未知或不满足不会变成通过。

工具仅给两轴配置传感器并初始使能；初始证据必须是已停稳、`homed=false`。不执行回零，不配置执行器/物料反馈，不启用十三轴生产模型。DO 初值来自新控制器实际回读。

## 预期正式 Host 操作

1. 打开新工程的 `EquipmentProject.json`，按当前授权账户登录，连接该工程控制器并读取设备流程。核对两个轴、实际 DO 与路径验收工位；选择手动。
2. 点击顶栏“初始化”，核对一次确认中列出的关闭输出、X/Y 回零任务，再执行。通过后应是设备就绪、准备有效、两轴实际 `homed=true` 且位置 0。
3. 打开“工位操作”。“工位动作”下应出现“检查双轴起点与停稳”；“共用机构动作”下应出现“双轴共用平台”、相同操作及真实轴/IO/准备反馈。在手动且准备有效时可执行，执行中优先显示正在执行/停止收尾，完成后才提示下次操作需重新准备。两组复用同一个任务入口，不能同时执行。可从“配置共用机构”进入同一任务草稿编辑关联，检查并更新后须重新读取流程。自动模式、未就绪或准备无效时应显示实际阻止原因。此路径不需要启动自动生产。
4. 再次准备后打开“插补运动”，选择 `PathCard` 并勾选 `Path_X`、`Path_Y`。表格应出现两根轴；输出事件可选择 `路径输出`。例如绝对坐标直线到 `(10,0)`，速度 10mm/s、加减速度 50mm/s²；设置起点 DO=ON、终点 DO=OFF，添加轨迹并预演。预演仅画图，轴位置和实际 DO 不应改变。
5. 点击“执行轨迹”走正式共享插补入口，核对实际位置到 `(10,0)` 且轴已停稳、实际 DO0=false。需要观察运动中 DO 时读取实际 IO，不能以预演事件记录代替。
6. 可在一次完整轨迹中增加圆弧：直线 `(0,0)→(10,0)` 后，逆时针圆弧到 `(20,10)`、圆心 `(10,10)`。这是一段半径 10mm 的四分之一圆；整段位于软限位内。按段到位停稳，不能据此宣称连续缓冲路径能力。
7. 每次独立工位操作或设备路径执行都会使准备失效；下次动作前重新准备。切换自动后可以顶栏启动单次 `PathIdle`，验证屏幕启动和完成；插补与工位操作仍须按手动准入操作。

本工具自检不代替正式 Host 窗口操作和截图验收，也不代表实物、驱动时序或安全回路验收。

## 结束与证据

在正式 Host 点击停止，确认轴实际停稳，再断开控制器、结束本轮窗口。随后在另一终端创建结束标记：

```powershell
[IO.File]::WriteAllText((Join-Path $project 'EndPathAcceptanceController.flag'), 'Host 已停止、核查并断开。', [Text.UTF8Encoding]::new($false))
```

工具再次核对本轮控制器的进程/工程会话身份、两轴实际 `moving=false`、有限位置及零速度，并读取原点、限位、实际 DO0。先持久保存 `PathAcceptanceEvidence/<本轮>/final.json` 和 `FormalHostPathControllerResult.json`，再关闭本轮控制器。不会为收尾擅自复位 DO。

结束标记出现时若轴未确认停稳，记录 `end-request-unsettled.json` 并继续保留模型，等待正式停止；读取或保存失败会明确报错并保留控制器，不能据此报告收尾成功。配置、任务草稿、初始/最终证据及结束标记全部保留。已有就绪或结束证据的工程不会被重新用于下一轮。

## 工具自检记录

2026-12-01：构建 0 警告/0 错误。正式 Host 验收发现 Runtime 只接受启动来源 both/field，初版工具使用 screen 不合法；工具已改为 both，不扩充产品枚举。随后通过当前 CLI 重新创建并检查 `artifacts/path-host-tool-selfcheck-20261201-e`（2 轴、7 DI、1 DO、3 任务、1 工位、1 独立操作、1 共用机构及准备）。独立控制器初始证据为双轴已使能、未回零、停稳且 DO=false，未启用十三轴模型；结束时保存 API 位置与 DO 后确认 PID39768 已退出。旧自检工程保留原始配置；自检未执行回零或 Host 运动，正式窗口复验由主任务另建工程。
