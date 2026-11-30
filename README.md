# 运动控制框架验证工具

本目录与 `MotionControlFramework` 正式代码目录并列保存，包含检查程序、厂商诊断、软件控制器和离线样例。正式设备项目、运行时、WPF 页面和运动卡适配器位于同级 `MotionControlFramework/src`。

| 位置 | 用途 |
| --- | --- |
| `MotionControlFramework.Development.sln` | 打开全部验证项目及其引用的正式项目 |
| `tools/MotionControl.*.Checks` | 任务、设备、界面和适配器的独立回归检查 |
| `tools/MotionControl.*Diagnostics` | 厂商 SDK 诊断工具，运行前核对控制器和会话 |
| `tools/MotionControl.VirtualController` | 可长期维护的软件控制器；无实物控制器时供正式 Host 调试轴、IO 和设备流程 |
| `tools/OfflineSupport` | 内存设备、旧离线预览和焊接/转盘验证示例的源码 |
| `tools/Samples` | 任务、设备及控制器的离线验证样例 |
| `artifacts` | 本机检查输出，不属于源代码 |

[迁移清单](迁移清单.tsv)列出从正式项目迁出的原路径、新路径和迁移前 SHA-256。项目引用及脚本路径已在迁移后调整，因此部分文件当前摘要会不同。

正式构建默认不编译 `OfflineSupport` 中的内存设备和设备示例，也不提供旧预览启动参数。软件控制器与这些检查代码独立：同级目录包含控制器源码时，正式 Host 默认构建并携带它；指定 `-p:MotionControlIncludeVirtualController=false` 会跳过构建和复制，已有输出文件不会删除，如需完全不携带请使用新的空输出目录。没有控制器源码时 Host 仍能构建，但使用软件控制器需要另行提供组件。旧 Demo、焊接和转盘示例仅在显式验证构建中使用。

两个目录默认并列放置。正式项目改名或移到其他位置时，设置环境变量 `MOTIONCONTROL_FRAMEWORK_ROOT` 指向正式项目，同时设置环境变量或 MSBuild 全局属性 `MotionControlValidationRoot` 指向本验证目录；两个路径都需要传递，正式项目才能找到离线源码。也可通过 MSBuild 全局属性 `MotionControlProductionRoot` 指定正式项目路径。

在本目录构建和运行相关检查：

```powershell
dotnet build .\MotionControlFramework.Development.sln -c Release -p:MotionControlIncludeOfflineSupport=true
.\tools\Verify-ProtectedUi.ps1
.\tools\Verify-V18.ps1
.\tools\Verify-ControllerApi.ps1
```

界面实际屏幕验收按正式项目规则优先在 Windows Sandbox 执行。运行厂商诊断、安装样例或改变虚拟 IO 前，先确认目标会话和配置；离线测试结果不能代替实际设备验收。

`Verify-V18.ps1` 包含会创建 WPF 窗口的检查；需要避免干扰主机桌面时，请在 Windows Sandbox 内执行这部分检查。它也不能代替正式 Host 的屏幕走查。

## 已发现、待处理

- 任务轴运动与暂停交错时，停轴已完成但任务可能仍等待在途操作；原有 `MotionControl.MachineDevice.Checks` 的整机停止检查偶发失败。确定性复现保留在该检查程序的 `--pause-cancellation-race` 参数中，目前预期失败，不应绕过停轴或资源隔离。不同适配器的取消返回语义不同，修复须逐一验证。
- 全新默认软件工程能够连接软件控制器，但当前会因缺少可信报警交接记录而显示恢复未确认；不能靠补写或删除既有记录解除。新工程首次载入、软件会话与切换实物控制器的边界需要一起处理。

验证项目直接构建时同样传入全局属性 `-p:MotionControlIncludeOfflineSupport=true`，确保所有被引用的正式项目使用一致的验证构建；验证输出位于本目录 `artifacts/build`，与正式输出隔离。需要在 Visual Studio 中打开验证解决方案时，可从设置了环境变量 `MotionControlIncludeOfflineSupport=true` 的终端启动 Visual Studio；普通正式开发不要设置该变量。

本目录独立使用 `codex/motion-validation-tools-20261129` 分支。远端 CI 使用的验证工具提交必须先按用户授权发布，然后再发布引用它的正式代码；本机可直接使用两个并列目录。
