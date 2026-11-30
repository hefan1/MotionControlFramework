# 正式 Host v2 任务工程冒烟夹具

先将 `MOTIONCONTROL_SMOKE_ROOT` 指向生产源码目录下已存在的 `artifacts\smoke`。工具只在该目录的直接子目录新建独立工程，并拒绝 AppData、目录链接和其他目录形状。创建使用 `MachineProjectCreationService`，然后通过设备任务草稿检查和应用、独立准备配置检查和应用发布两份任务。它不读取或改写用户 AppData 配置，也不会连接 ZDevelop。

配置包含一根 `Load_X` 轴（0，-5 至 100 mm）、`EmergencyStop`（DI0）、`PartPresent`（DI1）、`ClampClosed`（DI2）和 `Clamp`（DO0）。`PrepareLoad` 回零并停到 0 mm；`LoadCycle` 等待来料、夹紧反馈、定位至 20 mm、返回、松夹并等待释放。等待来料、夹紧、释放各自关联独立停机报警。`IoFeedbackAssociations.json` 只用于页面显示对应关系；输入电平由软件控制器单独配置的反馈规则产生。

构建（在 validation 工作树中执行，生产树应保持当前同一分支）：

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_HOME = Join-Path $env:TEMP 'motioncontrol-dotnet-cli'
$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = '1'
$production = $env:MOTIONCONTROL_PRODUCTION_ROOT
if (-not $production) { throw '请先设置 MOTIONCONTROL_PRODUCTION_ROOT 为生产源码目录的绝对路径。' }
dotnet restore .\tools\MotionControl.TaskOnlyHostSmoke\MotionControl.TaskOnlyHostSmoke.csproj -p:MotionControlProductionRoot=$production -p:RestoreIgnoreFailedSources=true -m:1 --disable-build-servers
dotnet build .\tools\MotionControl.TaskOnlyHostSmoke\MotionControl.TaskOnlyHostSmoke.csproj -c Release -p:MotionControlProductionRoot=$production -m:1 --disable-build-servers --no-restore
```

创建时须使用一个尚不存在的新目录；失败的工程保留用于排查，不覆盖或自动恢复：

```powershell
$env:MOTIONCONTROL_SMOKE_ROOT = Join-Path $production 'artifacts\smoke'
New-Item -ItemType Directory -Path $env:MOTIONCONTROL_SMOKE_ROOT -Force | Out-Null
$project = Join-Path $env:MOTIONCONTROL_SMOKE_ROOT ('TaskSmoke-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$port = 19592 # 请换成空闲的本机端口；控制器正在使用时不要接管
$smoke = '.\tools\MotionControl.TaskOnlyHostSmoke\bin\Release\net48\MotionControl.TaskOnlyHostSmoke.exe'
& $smoke create $project $port
& $smoke check $project
```

已经创建工程时，直接运行 `check`；再次运行 `create` 会因目标已存在而拒绝。实际软件控制器与适配器检查从正式 Host Release 输出目录读取控制器程序，核验程序路径和项目会话；执行完只终止自身启动的控制器进程：

```powershell
$controller = Join-Path $production 'src\Host\MotionControl.Host.Wpf\bin\Release\net48\MotionControl.VirtualController.exe'
& $smoke exercise $project $controller
```

2026-11-30 已在一份隔离工程的本机端口 19592 完成：正式 Virtual adapter + `TaskMachineController` 的设备准备回零和待机、循环、受控暂停与显式继续、夹具反馈冻结产生停机报警、反馈恢复后复位继续、终止与关闭。两次场景各自启动的控制器由工具关闭。此项检查经过自动审查允许在本机回环网络运行；受限沙盒自身禁止 TCP 客户端连接。正式 Host 的窗口点击和屏幕状态仍需单独验收。

正式 Host 使用 `src\Host\MotionControl.Host.Wpf\bin\Release\net48\MotionControl.Host.Wpf.exe`。先构建其 Release exe，再执行：

```powershell
& '.\tools\MotionControl.TaskOnlyHostSmoke\RunFormalHost.ps1' -ProjectRoot $project -HostExe (Join-Path $production 'src\Host\MotionControl.Host.Wpf\bin\Release\net48\MotionControl.Host.Wpf.exe')
```

操作员屏幕验收：设备工程连接 → 轴使能 → 设备准备回零 → 复位 → 明确启动；在软件控制器 DI1 来料、DO0→DI2 反馈规则下观察循环；暂停后核对轴停稳和原工步保留，再继续；冻结 DI2 反馈检查停机报警与恢复；最后停止，确认轴和输出状态，正常关闭 Host。软件模型不证明真实安全回路、机械干涉和接线。
