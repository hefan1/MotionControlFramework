# 参考工程中的运动卡 API

本轮从参考代码中抽出了厂商原生 API 声明，分别放入独立项目。API 文件只负责 P/Invoke 声明，不承担设备流程、逻辑轴映射、运行状态管理或 WPF 页面。

| 厂商 | API 项目 | 参考来源 | 原生依赖及观察结果 |
| --- | --- | --- | --- |
| 雷赛 | `MotionControl.VendorApi.Leadshine` | `Leadshine.CNC.POL.../Leadshine.CNC.POL.Motion/LTDMC.cs` | 导入 `LTDMC.dll`。参考目录中同时存在 x86、x64 两种 DLL，不能混用。 |
| 正运动 | `MotionControl.VendorApi.ZMotion` | `HLAMotion_X8222/HLAMotion.Motion/Zmotion/Zmcaux.cs` | 导入 `zauxdll.dll`、`zmotion.dll`。参考运行目录中的版本为 x64。 |
| ADLINK | `MotionControl.VendorApi.ADLink` | `版本库.../Lead.Detect.PrimMotionADLink/ADLink/APS168.cs` | 声明导入 `APS168x64.dll`。参考目录找到的 x64 文件名为 `APS168.dll`，名称和声明不一致，不能直接当成可部署依赖。 |

从这些文件及其调用工程中能看到，三类 API 都涉及卡初始化、轴运动、回零、停止和 IO；雷赛与 ADLINK 还展示了较多插补/总线相关声明，正运动 API 还涉及网口或 PCI 连接。具体卡型是否支持某个函数，仍以对应型号的厂商 SDK 手册为准。

## 当前适配器进度

正运动适配器默认仅连接本机 ZDevelop 仿真控制器并检查控制器身份；新增的实体网口连接需要显式配置，尚未经过实体设备验证。仿真回零与实体回零分别处理。雷赛 LTDMC 总线适配器及 Host 配置入口已经编写；固高 GEN 已有 Host 选择入口，但连接和运动因安全条件尚不能确认而明确拒绝。两者均尚未经过对应厂商 SDK 或控制器的动态验证，不能视为已完成现场适配。ADLINK 仍只有 API 声明。

正运动适配器的逻辑 DI/DO 映射使用单个物理 IO 点号，读写调用单点 `ZAux_Direct_GetIn`、`ZAux_Direct_GetOp` 和 `ZAux_Direct_SetOp`。不同参考项目对端口分组的封装方式不完全一致，首期适配器依照厂商 API 单点调用及当前参考实现，具体硬件点号仍需按控制器 IO 表核对。

## 只读核对正运动控制器身份

需要核对可用网口控制器的 SDK 身份时，可显式运行 tools/MotionControl.ZMotionSimulatorCheck/bin/Release/net48/MotionControl.ZMotionSimulatorCheck.exe --controller-identity <IPv4地址>。工具仅为本次检查打开一个 SDK 句柄、读取控制器类型、版本及标识，并关闭本次句柄。它不会主动改变其他程序的句柄，也不发送轴、参数或 IO 命令。检查前应确认控制器允许新的 SDK 连接，保留当前设备会话及状态；如无法确认连接不会干扰其他应用，应在隔离测试环境使用。

返回成功只证明该进程使用当前 DLL 读取到控制器身份，不代表已核验总线、从站、轴、运动或 IO 功能，也不会自动启用正式 Host 的实体控制器连接。必须先按 SDK 要求部署对应的 zauxdll.dll 和 zmotion.dll，失败时保留 SDK 错误或异常信息；检查只接受单独的该选项和 IPv4 地址。

## 控制卡 DI/DO 数量查询

数量能力通过可选契约 `IMotionCardIoCapabilityProvider` 提供，不扩充所有运动卡都必须实现的 `IMotionCard`。IO 映射页连接控制卡后会读取并显示板卡自带点数、板卡报告的最大支持点数，以及总线扫描到的从站节点与 DI/DO 合计数；用户也可以手动刷新。没有实现该可选能力的厂商适配器会显示“未提供”，不会伪造点数。

正运动实现通过只读在线命令 `?*MAX` 解析 `max_in`、`max_out` 和 `max_slot`。正运动手册说明 `max_in`、`max_out` 的第一项分别为控制器本体 IN/OUT 数量，第二项为最大支持数量；`max_slot` 为总线数量。适配器再逐槽调用 `ZAux_BusCmd_GetNodeNum`，并用 `ZAux_BusCmd_GetNodeInfo` 的 selector 10/11 查询节点 DI/DO 数后累加。总线扫描失败时仍保留本体和最大规格数据，同时把扫描错误显示出来。

这些数值是控制器和已扫描节点的能力信息，不会自动生成 `IoMapping.json` 通道，也不把“最大支持数”误当成当前接线数。可参考正运动[RTSys 使用手册](https://file.zmotion.com.cn/upload/RTSys%E4%BD%BF%E7%94%A8%E6%89%8B%E5%86%8CV1.3.1.pdf)中 `?*MAX` 规格字段说明，以及[PC 函数库编程手册](https://www.zmotion.com.cn/upload/ZMotion%20PC%E5%87%BD%E6%95%B0%E5%BA%93%E7%BC%96%E7%A8%8B%E6%89%8B%E5%86%8CV2.1.2.pdf)中总线节点查询函数说明。具体型号或固件若不支持这些查询，页面会报告读取状态，不改变映射配置。

## 定位完成与后端接入

Virtual 和正运动共用 AxisStatus.HasReachedPositionFeedback，通过同一次有效回读确认停稳和实际位置到位。各适配器负责发令前的本卡检查、读回状态、超时和失败停车。正运动另核对指令位置、脉冲分辨率及运动启动反馈。IO 读取故障要带回原始错误，低电平必须来自成功读取。

新增厂商适配器时，Host 显式选择后端，设备项目沿用逻辑轴、逻辑 IO 和工程单位。先使用 tools/Verify-ControllerApi.ps1 验证现有 Virtual 路径，再针对选定卡型与 SDK 核对连接、使能、报警、回零、定位、停止和 IO。雷赛 LTDMC 与固高 GTS 的函数和行为需按目标卡型确认。

## 接入边界

```text
MotionControl.Framework.Runtime
             │ 只依赖厂商无关契约
             ▼
MotionControl.Adapter.MotionCard.*  ──>  MotionControl.VendorApi.*  ──> 厂商原生 DLL
```

适配器通过独立项目引用低层 API 声明，没有将任何厂商 SDK 类型放进 `Framework.Contracts`。已通过正运动 x64 原生 DLL 从上位机进程连接本机 `127.0.0.1` 仿真器，并读到控制器身份 `VPLC5xx-Simu`。厂商 DLL 不提交到 Git；开发机应按 SDK 许可将匹配位数的 `zauxdll.dll` 和 `zmotion.dll` 放入 `src/Adapters/MotionCards/ZMotion/Adapter/Runtime/x64/`。Host 默认以 x64 运行，构建时会从此目录自动复制 DLL 到应用输出目录。若使用 x86 SDK，需将对应文件放入 `Runtime/x86/` 并显式以 x86 构建。此前只把 DLL 手动放入旧的 `bin/x64` 输出目录会在重建或切换输出目录后丢失，因此不能作为部署方式。本次未执行运动和 IO 写入。

参考工程中的 `IMC100API.cs` 位于机器人/PLC 辅助模块，现有代码不足以确认它是通用运动控制卡 SDK，因此本轮没有把它列为运动卡 API。若后续有该厂商控制卡 SDK 或实际调用代码，可以再按同一目录边界增加。
