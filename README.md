# 运动控制框架验证工具

本仓库保存正式上位机旁边的检查程序、独立软件控制器、厂商诊断和历史离线样例。生产代码在同级 `MotionControlFramework`；正式自动工艺现为任务列表单路径，工程根文件为 v2 `EquipmentProject.json`。

## 当前版本的验证入口

| 目标 | 工具 |
| --- | --- |
| 正式 Host 构建与 CI 使用的 15 套内部检查 | `tools/Verify-V18.ps1`（已适配当前任务单路径和模块目录） |
| 四个已确认页面及 Host 骨架布局基线 | `tools/Verify-ProtectedUi.ps1` |
| 任务定义、设备动作、暂停与资源 | `tools/MotionControl.TaskEngine.Checks`、`tools/MotionControl.MachineDevice.Checks` |
| 工程创建、导入、清料配置 | `tools/MotionControl.MachineProject.Checks` |
| 准备、报警、整机门禁 | `tools/MotionControl.Preparation.Checks` |
| Host 隔离工程与旧恢复证据 | `tools/MotionControl.HostIsolation.Checks` |
| 任务编辑器 | `tools/MotionControl.TaskEditing.Checks` |
| 正式 Virtual 适配器、任务运行与 Release Host 启动 | [任务单路径烟测](tools/MotionControl.TaskOnlyHostSmoke/README.md) |

在普通并列目录，生产根目录默认为 `..\MotionControlFramework`；在独立 worktree，先设置 `MOTIONCONTROL_FRAMEWORK_ROOT`。本机如果并发恢复图无文本报错，使用 `-m:1`。例：

```powershell
$production = if ($env:MOTIONCONTROL_FRAMEWORK_ROOT) { $env:MOTIONCONTROL_FRAMEWORK_ROOT } else { (Resolve-Path '..\MotionControlFramework').Path }
$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = '1'
dotnet restore .\tools\MotionControl.TaskOnlyHostSmoke\MotionControl.TaskOnlyHostSmoke.csproj -m:1 -p:MotionControlProductionRoot=$production -p:NuGetAudit=false --disable-build-servers
dotnet build .\tools\MotionControl.TaskOnlyHostSmoke\MotionControl.TaskOnlyHostSmoke.csproj -c Release -m:1 -p:MotionControlProductionRoot=$production --no-restore --disable-build-servers
```

正式代码在 `src/Core / Tasks / Application / Engineering / UI / Host / Adapters`；各检查通过 `MotionControlProductionRoot` 引用这些类库。软件控制器是长期维护的独立组件，不依赖 ZDevelop 点击操作。正式 Host 与控制器的测试使用隔离工程；软件反馈只能证明框架动作及状态处理，不能替代实物机械、电气和安全回路验收。

## 历史检查

`MotionControlFramework.Development.sln`、`tools/OfflineSupport/Equipment.Demo` 与部分厂商旧检查仍保存原 C# 工位流程的历史用例，不能作为当前任务单路径版本的全量通过门槛，也不能重新接入生产项目。需要重用某项历史验证时，先按当前公共契约改写该项并单独验收，不为通过旧检查恢复已删除的 C# 工位调度器。

本地 `artifacts/` 只保存测试输出，不随源码提交。旧恢复记录、配置和草稿不能通过删除来冒充安全收尾。
