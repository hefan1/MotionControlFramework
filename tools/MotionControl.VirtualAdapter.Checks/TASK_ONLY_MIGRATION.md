# VirtualAdapter 检查的任务列表迁移

2026-12-01 移除 `Program.cs`、`Program.Commands.cs`、`Program.PanelAlarms.cs` 中已无意义的空 `IStationFlow[]` 构造参数。没有恢复旧接口，也未修改 `Program.Coordinated.cs`。

`Program.RuntimeTransitions.cs` 还依赖旧工位复位回调、`Runtime.StartAsync` 与 C# 工位状态，因此不是只删一个参数即可运行。迁移前源码保存在 `HistoricalChecks/Program.RuntimeTransitions.cs.txt`（验证仓库基线 `9fe9e149b54f45ef5ef5959b3abdb697b515afe9`）。

- 并发/重复停止、停止核查门禁、并发报警、复位期间短时新报警、末次急停复核、重连旧回调作废、失效连接不得发布就绪和有序状态通知均继续执行。
- 旧 C# 复位暂停点改为延迟本次复位的第二次安全采样；释放后仍读取真实 `LogicalIoEmergencyStopStatus` 与 Virtual DI，不返回伪造安全值。
- 旧 C# 工位启动/暂停断言改为真实 `MachineTaskDevice`、`TaskMachineController`、`TaskMachineOperations` 执行任务列表中的等待步骤；检查原运行 ID、节点调用、暂停状态和停止结算保留。

## 本轮运行

```powershell
dotnet build tools/MotionControl.VirtualAdapter.Checks/MotionControl.VirtualAdapter.Checks.csproj -nologo -v:q
# 在本轮独立启动的软件控制器端口上运行：
dotnet run --project tools/MotionControl.VirtualAdapter.Checks/MotionControl.VirtualAdapter.Checks.csproj --no-build -- --runtime-transitions 18647
dotnet run --project tools/MotionControl.VirtualAdapter.Checks/MotionControl.VirtualAdapter.Checks.csproj --no-build -- --coordinated 18647
```

本轮构建 0 警告/0 错误；`--runtime-transitions` 的 7 组均通过，`--coordinated` 通过。日志分别为 `runtime-transition-migration.log`、`coordinated-migration.log`。测试使用正式 Virtual 适配器和本轮独立软件控制器，不替代实物验证。

收尾重新取得本轮控制器会话，请求两轴停止，读回轴 0、1 的 `moving=false`、`velocity=0`，归还会话后关闭本轮控制器进程；证据 `migration-final-stop.log`。上述 18647 控制器已关闭，重跑前须另行启动独立控制器。
