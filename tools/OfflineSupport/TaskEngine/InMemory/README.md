# 内存设备（InMemory）

本目录只有一个东西：`InMemoryTaskDevice`。它实现 `ITaskDevice` 端口，把轴位置、DI/DO 和变量都放在内存字典里，**不连接任何控制卡**。

## 为什么存在

1. `tools/MotionControl.TaskEngine.Checks` 用它在毫秒级跑完任务定义、节点执行和整机运行检查。
2. 本验证目录 `tools/OfflineSupport/TaskEngine.Wpf` 的离线预览窗口（`--task-simulation`、`--task-editing-preview`）用它显示任务步骤。

## 它不是什么

- **属于验证支持**：开发构建为兼容既有检查和预览，将本目录链接进任务引擎程序集；设备发布构建指定 `-p:MotionControlIncludeOfflineSupport=false` 后不包含这些代码。任务执行器通过设备端口访问设备。
- **不能替代设备验收**：具体控制器与适配器由实际项目配置决定，软件检查不能证明实物、接线或安全回路的行为。
- **不是完整设备模型**：它按"速度算时长"推进位置，没有伺服动力学、限位电路、原点信号和厂商回零模式。

## 改动规则

- 修改本目录只允许为了保持离线检查可用，不能为了"让检查变绿"而伪造到位、绕过资源占用或跳过报警。
- 设备端口 `ITaskDevice` 在 `src/MotionControl.TaskEngine/Device/`。新增真实设备实现放在设备工程里，不放在本目录。
- 需要验证设备行为时，按实际后端走正式 Host 的验证流程，不要把这里的检查结果当成设备验收。
