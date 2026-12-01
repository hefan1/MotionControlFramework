# MotionControlFramework

面向非标单机设备的通用 WPF 运动控制框架（.NET Framework 4.8）。自动工艺只有**任务列表**一条执行路径；轴和 IO 手动调试继续独立提供。设备专属 C# 代码可以实现具名动作，由任务节点调用，不再另建 C# 工位调度器。

## 从哪里开始

| 目标 | 入口 |
| --- | --- |
| 看整体依赖和新人维护路径 | [架构说明](docs/architecture.md) |
| 改任务步骤、工位协作或资源 | [任务引擎](src/Tasks/MotionControl.TaskEngine/README.md) |
| 改正式任务会话和操作员入口 | [Host 任务入口](src/Host/MotionControl.Host.Wpf/Tasks/TaskMonitorLauncher.cs) |
| 接设备专属 C# 动作 | [Host 动作登记](src/Host/MotionControl.Host.Wpf/HostDeviceActionRegistration.cs) 与 [设备模板](src/Engineering/MotionControl.Equipment.Template/README.md) |
| 改工程创建、导入、导出 | [工程模块](src/Engineering/MotionControl.EquipmentProjects/README.md) |
| 改状态、动作准入、停止或回零 | [整机 Runtime](src/Core/MotionControl.Framework.Runtime/Machine/MachineRuntime.cs) |
| 改控制卡适配 | [适配器目录](src/Adapters/MotionCards) |

生产源码按 `Core / Tasks / Application / Engineering / UI / Host / Adapters` 放在 `src`。每个大模块是独立类库或正式 Host 项目，页面只接入模块公开的状态和命令；厂商原生 API 不进入任务或 Runtime。轴映射、IO 映射、轴手动、IO 监控四页保持已确认的布局和交互。

## 一台设备怎样运行

1. 工程师创建 v2 设备工程，配置控制器、轴和 IO、报警、任务及工位，保存草稿并通过检查后应用。
2. 正式 Host 连接当前控制器，读取已应用任务。读取不启动轴或输出。
3. 操作员按设备准备要求回零或初始化，核查互锁、报警和现场反馈，然后用顶栏或现场配置的启动输入明确启动。
4. `TaskMachineController` 管理工位、步骤和资源，`MachineTaskDevice` 把逻辑动作交给当前 Runtime 与控制器。暂停、停止、报警和断连都要等待设备动作的真实收尾；反馈未知时保持待核查。
5. 同会话可在条件复核后继续。重启后不自动续跑旧工步；保留恢复证据，由操作员按设备规则核查、清料、回零及重新启动。

工程根文件 `EquipmentProject.json` 的 `schemaVersion` 为 2，保存设备 ID 和名称。工程包 `version` 为 2；各轴、IO 和任务文件独立维护自己的格式版本。旧 v1 配置、恢复和草稿不静默迁移或删除。导入工程会先预检并备份，运行与恢复记录不随包覆盖。

## 构建

在 Visual Studio 中统一打开 `MotionControlFramework.sln`；在 Windows 命令行执行：

```powershell
dotnet build MotionControlFramework.sln -c Release
```

正式程序为 `src/Host/MotionControl.Host.Wpf/bin/Release/net48/MotionControl.Host.Wpf.exe`。默认构建在存在同级验证工具源码时附带本机软件控制器；无实物卡时可用它调试正式 Host。正运动原生运行库是单独部署项，未安装时不影响任务和软件控制器模块构建。

验证工具和离线历史示例位于同级 `MotionControlFramework-验证工具`，不参与生产路径。构建、内存检查、正式 Host 窗口操作和控制器反馈应分别记录；软件模型结果不等于实体设备的机械、电气和安全回路验收。[多类设备验证记录](docs/ai/2026-12-02-multi-device-verification.md) 区分了正式 WPF 窗口和后台 API 的十三轴结果。

开发规则见 [AGENTS.md](AGENTS.md)。维护旧会话或配置前，请先保留现场证据；不要用删除恢复文件或强制结束程序代替安全停机。
