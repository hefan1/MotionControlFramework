# 设备工程原型对照记录（2026-11-15）

本轮修复设备工程主页面偏离浏览器原型的问题，并补充从零创建独立设备工程的基础能力。验收基准为 `http://127.0.0.1:8776/full/preview.html`。本轮不是全部页面一致或整机生产流程通过的结论。

## 实际界面对照

浏览器使用 GPT 内置浏览器；WPF 使用本轮 Release 构建的正式 Host，正常启动并操作主窗口。两端均创建“通用对照验证机”，使用 2 轴、4 DI、2 DO、2 工位。WPF 控制器容量为 32，与使用轴数分开。

设备工程主页面已整理为顶部操作栏、当前设备信息、控制器连接三块。软件/实物控制器卡片并排显示，点击只选择本页方式；实物控制器的厂商、卡型、预期轴通道数横向排列。原工程文件预览、备份与历史不再默认占据主页面，仅在相关操作后出现。原型与 WPF 的连接状态来自各自会话，未伪造一致状态。

实际完成的操作：

- 浏览器打开新建窗口并创建设备，进入设备工程，切换实物控制器卡片。
- WPF 打开新建窗口，创建独立目录，之后以该目录正常启动 Host；显示名称及轴/IO/工位数正确。
- WPF 切换软件/实物控制器卡片，确认不因此连接控制器、不直接打开配置弹窗。
- WPF 点击“保存设备配置”，磁盘生成 `EquipmentPair/Machine01.mcpkg.json`，实测 4860 字节。保存包含已提交配置，不替其他页面提交编辑、不包含任务草稿及 Runtime 现场记录。
- 正常关闭本轮临时 WPF 窗口，保留工程与证据。本轮未执行连接、运动或 IO 输出。

截图位于仓库本地未提交的 `tmp/wpf-from-zero-20261115/evidence/`：`wpf-equipment-software.png`、`wpf-equipment-hardware.png`、`browser-equipment-hardware.jpg`。截图后仅调整了有消息时提示区域的位置及已连接分支的配置重检；截图中的无消息布局没有改变。

## 已知差异与待验收项

- 浏览器有“载入配置到此设备”入口，WPF 尚未复现该入口，仍沿用工程导入/候选应用路径。不能称主页面及其全部操作完全一致。
- WPF 新建弹窗仍含本地目录、容量、端口等字段，与浏览器弹窗存在差异，需继续按原型梳理对应交互。
- 浏览器创建默认示例任务；WPF 创建空任务库及未启用、未绑定任务的请求触发工位，避免新工程自动执行示例动作。后续从零测试需两端配置同一流程，不能拿这些默认值直接比较运行结果。
- 正式新工程尚有首次部署报警连续性/现场核查阻碍，未完成从新建到运行的全链路；不删除恢复记录、不增加未经原型确认的主页面核查面板来绕过。
- 实际发现旧版本正常关闭后没有自动打开新工程。已修复同步关闭成功时 `IsLoaded` 仍为真导致撤销打开请求的问题；修复后实际自动重开仍未完成窗口复测。后一次新建窗口操作因原生窗口工具定位失败取消，未创建第二个工程。
- 本轮没有验证实物控制卡，没有完成 WPF 任务配置、准备、生产和单步调试的两端逐动作验收。

## 代码入口与维护说明

- `MotionControl.EquipmentProjects/MachineProjectCreationService.cs`：校验独立目录、参数范围和工程标记，先写临时同级目录再整体移动，不覆盖已有工程。生成空逻辑资源和任务草稿，缺少安全映射/运动参数时仍拒绝运行。
- `MotionControl.Host.Wpf/Configuration/EquipmentProjectView.*`：主页面布局、模式选择、创建/打开/保存和真实连接结果。保存通过 Host 回调执行；无回调、异常或未知状态不会显示成功。
- `App.NewEquipmentProject.cs`、`App.Shutdown.cs`：正常退出检查完成、进程锁释放后再打开新工程；取消或失败时撤销请求，保留旧配置及恢复证据。
- `ConfiguredTaskEquipmentDefinition.cs`、`HostEquipmentSelection.cs`、`App.xaml.cs`：配置驱动的空设备定义，缺少配置时不能补入示例设备；原 C# 设备入口保留。
- `App.EquipmentProject.Connection.cs`：使用当前实际后端和项目会话检查连接；初始化失败时拒绝误报连接成功，断开前按实际状态确认停止和保持输出能力。
- `App.ConnectionSynchronization.cs`：相同连接/IO/运行时归属重复通知不重建 Runtime；过期通知不覆盖新连接，异步发布前复核归属。
- `TaskConfigurationView.xaml.cs`、`TaskEditorView.xaml.cs`：空工程新增未启用的请求触发工位；未完成步骤可以删除，检查后刷新外部新增变量，不放宽运行校验。

未修改顶部/左侧/底部固定布局及四个受保护页面源码。没有发布 Sites，没有推送 GitHub。

## 验证

Release 构建通过。以下检查退出码均为 0：

- `MotionControl.OperatorPages.Checks`：69 组，失败 0；包含空白工程入口、控制器模式与实际连接失败、重复通知和过期通知回归。
- `MotionControl.HostIsolation.Checks`：27 项通过。
- `MotionControl.MachineProject.Checks`：工程创建边界、工程包、候选配置与回滚检查通过。
- `MotionControl.TaskEditing.Checks`：28 组，失败 0。

检查覆盖代码行为与离屏 UI，不代替以上实际窗口验收，不证明实物安全。

保留的本地工程路径：`F:\Work\运动控制框架\MotionControlFramework\tmp\wpf-from-zero-20261115\EquipmentPair`；浏览器设备标识 `PAIR261115`。本轮结束时 WPF Host 与软件控制器测试进程均已退出，浏览器原型和本地服务保留。
