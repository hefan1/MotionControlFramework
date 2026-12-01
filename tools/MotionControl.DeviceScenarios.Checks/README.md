# 多设备结构验收

本工具建立三个可由正式 WPF Host 打开的独立 v2 工程。设备工艺只在这个验证目录；产品不识别这些场景名称，不增加第二套自动调度器。

| 场景 | 设备与验收重点 |
| --- | --- |
| `gantry` | Gantry_X/Z 双轴取放料；夹紧/释放双反馈、独立夹料传感器，Z 停稳让位后才横移。 |
| `buffer` | Infeed_X/Sort_X 两工位共享单个缓存；取料离区后让出BufferZone，区外持料等出口，上料可补一件缓存；堵塞时实际保留分拣夹爪和缓存中的两个产品并逐级等待。 |
| `path` | Process_X/Y/Z；Z 让位后 XY 直线、圆弧和空移，段边界加工输出与独立检测完成信号。不是连续缓冲插补。 |

配置生成使用正式工程创建、任务草稿检查/应用及准备配置模块。自动运行通过正式 Host 的 `HostTaskSessionLoader.Load/LoadPreparations` 建立会话，使用真实 `VirtualMotionCard` 与既有 `MotionControl.VirtualController.exe` 的 TCP API；没有创建假控制卡、内存任务设备或新控制器协议。为了调用 Host 内部组合入口，只有验证工具使用反射；产品代码不增加测试入口。

能力声明也读取正式 Host 的 `HostTaskCapabilities.ForCurrentProject`，不由夹具自行放宽。目前单卡 Virtual 支持当前线弧/多段路径，**不支持任务级轴组分别定位和 ResourceScope 的 EntryInterlock/ExitInterlock/ExitCondition**。缓存交接使用范围正文末尾的停稳位置、夹紧与有料/无料步骤确认，再让出区域；这不等于提供连续硬件安全联锁。每次 create/check 都在内存副本加入不支持的 ResourceInterlock 作负控，确认检查和应用拒绝且运行文件保持原字节。

外部机构模型只读取实际控制器轴位置、运动状态与机构到位输入，再设置独立物料传感器；不读取 Host 的步骤、变量或周期数来制造反馈。夹紧、释放、检测延时和可注入故障由原软件控制器规则提供。它是软件设备模型，不能代替机械干涉、电气接线及安全回路现场验证。

设备模型与检查线程共用一条持久TCP连接，请求/响应整帧加锁。断线或超时会关闭连接并报告原始错误，不自动重发可能已执行的命令。`verify-transport <root> <controller-exe>` 在已有同工程控制器上执行5000次四线程混合只读请求，核对始终一条连接及响应归属；不配置机构或写任何设备状态。

## 创建与检查

先构建正式 Release Host，再构建此项目。并列目录默认可解析产品位置；其他位置设置 `MotionControlProductionRoot`。

```powershell
dotnet build .\tools\MotionControl.DeviceScenarios.Checks\MotionControl.DeviceScenarios.Checks.csproj -c Release -p:MotionControlIncludeOfflineSupport=false
$tool = '.\tools\MotionControl.DeviceScenarios.Checks\bin\Release\net48\MotionControl.DeviceScenarios.Checks.exe'
$env:MOTIONCONTROL_SCENARIOS_ROOT = 'F:\Work\运动控制框架\MotionControlFramework\artifacts\device-scenarios'
New-Item -ItemType Directory -Path $env:MOTIONCONTROL_SCENARIOS_ROOT -Force | Out-Null
$project = Join-Path $env:MOTIONCONTROL_SCENARIOS_ROOT ('Gantry-' + (Get-Date -Format yyyyMMdd-HHmmss))
& $tool create gantry $project 19571 # 使用一个未占用端口
& $tool check $project
```

工具拒绝覆盖既有目录，失败工程保留排查。轴、IO、模式来源、安全配置、任务、报警及准备均随设备工程生成；`Machine01` 只是该隔离工程内部实例，不是用户 AppData 中的默认配置。DO 与 DI 独立建模，只有夹具对应动作才共用编号；急停、来料、出口条件没有同号输出。修改物理映射后，本设备反馈夹具会拒绝继续使用旧通道约定。

## 自动流程检查

```powershell
$controller = 'F:\Work\运动控制框架\MotionControlFramework\src\Host\MotionControl.Host.Wpf\bin\Release\net48\MotionControl.VirtualController.exe'
& $tool exercise $project $controller 5
```

此命令核对控制器 PID、协议、工程会话和端口空闲，运行当前模式切换、回零、指定正常周期、暂停与显式继续、反馈故障/停机报警/修复续跑；buffer 另检查两产品背压、两站计数静止及恢复，path 核对实际加工输出的开关边沿和最终关闭。最后撤去来料，让在途产品完成，确认全部轴停稳和样例输出关闭，再结束自己启动的控制器。`DeviceScenarioResult.json` 记录实际周期，`DeviceModelEvidence.json` 记录实际位置采样、加工输出与交接次数。位置/输出20ms轮询不是精确段边界同步或伺服到位性能证明。发生未确认收尾则保留进程与 `DeviceScenarioUnconfirmed.json`，不能删除记录冒充成功。

与正式Host一致，独立验收入口连接后会从当前 SafetyInterlock 的急停名称和 IoMapping 的通道/极性解析并调用真实卡的插补急停绑定 API。Runtime 的逻辑急停监控不替代这项绑定。Path 的保步续跑只在轨迹已完成的实际检测等待阶段验证：冻结独立检测反馈、暂停、解除反馈后继续，并确认加工输出上升沿没有增加。已开始的多段轨迹若被中断，当前产品会保留资源并拒绝自动重放，需要现场核查和清料重建会话；本工具没有把该保护改成支持续跑。正式控制器上的中段中断验收仍单列待办，现有组件检查不代替该实测。

## 正式窗口验收

```powershell
& $tool serve $project $controller
```

`serve` 保持同一个设备反馈模型，打开伺服但不回零、不替 Host 下运动命令；在另一进程用正式 Host 打开 `$project/EquipmentProject.json`。操作员通过界面连接 → 手动 → 读取流程/准备 → 确认初始化 → 自动 → 启动。模式来自工程中明确的 `modeSource=screen`，不是自动设置 Runtime 私有状态。

先在 Host 排空、停止并确认所有轴停稳、输出关闭，再正常关闭 Host；在工程根创建 `StopDeviceScenario.flag`，`serve` 才结束自身控制器。预览、内部检查和自动 API 成功均不代替这项正式窗口验收。

模型程序异常退出但原控制器和Host仍保留时，可用 `attach <root> <实际controller-exe>` 恢复同一工程的外部模型。附加前核对PID、实际exe、协议及projectSession，只读取已有机构/物料状态；双反馈未知或冲突即拒绝。不重配规则、不清空物料、不设置伺服或来料，也不发送运动。附加模型结束时不会杀掉原控制器；未确认记录按时间另存，不覆盖原故障证据。

## 已知缓存现场的独立受控清料

`recover-buffer <旧工程根> <原控制器exe> <明确PID>` 是样例层的固定处置，限于 Infeed_X=20、推杆伸出、缓存有料，Sort_X=40、分拣松开且无料的已核对现场；条件有任何不同均拒绝。它复用正式 Runtime 的 `ControlledClearanceProfile`、前置/持续反馈检查及完成核查，不启动自动工位、不回零、不更改生产计数。附加原反馈模型后，收推杆、上料退出、分拣夹取原缓存产品、持料送出口、释放并空夹返回，才验证停稳/输出关闭/双料空，正常断连并关闭指定旧控制器。异常及旧资源记录逐字节核对保留；新清料记录独立存入 `IndependentClearance-*`，不代表旧任务资源恢复已验收。

2026-12-02，`BufferDeclared-20261202-012027` 的 PID 49048 已按此入口实际完成清料，退出码0；证据位于该工程的 `IndependentClearance-20261202-013843-141`。本轮附加没有调用 Initialize 或直接清空物料传感器。另在既有 Gantry 控制器上通过两次各5000条的四线程只读传输回归，始终复用一条TCP连接；独立 `TransportIdle-20261202-013015` 已验证空闲模型正常收尾。

本轮 `GantrySettled-20261202`、`BufferSettled-20261202`、`PathBound-20261202` 已通过正式装载、实际运动/反馈、暂停、报警恢复和停稳收尾，分别记录 4、7、7 个完成周期。Path 的暂停续跑在加工已结束的检测等待处验证；加工输出边沿证明未重放路径，不代表加工中断可续跑。Gantry 另完成正式 Release 窗口的准备、模式、运行、停止保步及普通复位交互验收。完整边界见产品仓库 `docs/ai/2026-12-02-multi-device-verification.md`；不因此宣称 13 轴全流程或三类设备全部页面已验收。
