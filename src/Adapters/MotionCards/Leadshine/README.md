# 雷赛运动卡接入边界

当前目录提供 `LTDMC` 原生声明和 `LeadshineBusMotionCard` 总线适配器，Host 可显式选择 `Leadshine`。实现仅按雷赛 EtherCAT 手册和示例完成软件接入，尚未经过雷赛 SDK、厂商仿真器或实体卡验证，不能视为所有型号可用。

## 设备配置与安全边界

`HardwareConfig/MotionCards.json` 的卡配置需指向单机配置目录下的 `HardwareConfig/LeadshineBus.json`。示例（数值仅说明格式，不代表实际设备）：

```json
{"schemaVersion":1,"cardNumber":0,"busPort":2,"supportedHomeModes":[33],"axes":[{"name":"X","homeOffset":0,"slaveAddress":1,"subAddress":0}]}
```

每根轴的 `slaveAddress`、`subAddress` 须由设备人员依据实际总线节点填写；连接时读取轴类型和节点地址比对，不接受虚拟轴或未配置节点的旧配置。`AxisParameters.json` 还需提供轴号、脉冲当量、行程、软限位、手动速度、回零模式与速度、加减速度。回零参数只与控制器已有设置核对，不自动写入。

运动前核对状态及规划指令与编码器反馈的位置偏差；回零完成也核对两者一致。回零偏移对应的最终物理坐标、真实卡的停止和异常语义仍须依据具体驱动器、SDK 和现场实测确认。点动的软件限位保护尚未验证：启用或未知时拒绝点动；硬限位退出、轴参数读取写入和多轴插补未实现。待清理会话阻止旧引用继续下发动作和输出，但允许读取状态及安全停车。

## 参考工程结论

- `Leadshine.CNC.POL_V2.2.05-20210929` 为 DMC5610 和 DMC5410 分别建立卡/运动对象，并分别维护运动参数集合。它说明同一厂商的不同卡型也可能需要不同的配置和实现。
- `版本库_202400613-V1.0.1.7_修改真空检测_恢复版` 中的 `PrimLESI` 调用 `LTDMC.dmc_*` 完成定位、停止和回零参数设置，并在运动调用前把工程距离、速度换算到脉冲量。该工程还包含其他控制卡实现，不能把其中一个实现当作所有雷赛卡型的统一方式。
- 两个参考工程都可以帮助理解雷赛脉冲卡 API，但不能据此推断某个未确认型号的总线卡使用相同 SDK、回零语义或报警处理方式。

## 总线示例核对

本机参考目录的雷赛官方 Demo“例12_总线操作”调用 dmc_board_init、dmc_get_CardInfList、nmc_get_total_axes、nmc_get_axis_state_machine、nmc_get_errcode 和 nmc_set_axis_enable / nmc_set_axis_disable，展示 EtherCAT 卡、轴状态和使能的调用路径。仓库的 LTDMC 原生声明中已有部分 nmc 接口。

该示例与现有脉冲卡工程使用不同的状态与调用路径。仍需选定总线卡型号及匹配 SDK，核对轴状态、从站、IO、回零、报警、停止和单位换算，完成软件或实物验证。示例中的接口使用方式须按对应 SDK 头文件及手册核对返回值，不把示例代码直接当作准入判据。
## LTDMC 总线诊断入口

同级验证目录 `tools/MotionControl.Leadshine.BusDiagnostics/MotionControl.Leadshine.BusDiagnostics.csproj` 提供显式指定卡号、总线端口和轴号的诊断程序。它调用 SDK 初始化并在结束时关闭 SDK，读取卡列表、总线错误、从站数量、轴状态和原始单位的编码器位置与速度。应在隔离测试环境并核对设备会话后使用，当前尚未在雷赛 DLL 或软件控制器上验证，也未接入正式 Host。
## 新适配器应负责的内容

1. 在 `VendorApi` 层保留厂商 DLL 声明和原始返回码。
2. 在具体 `Adapter` 层实现框架的 `IMotionCard`、`IAxis` 与逻辑 IO 契约。
3. 在适配器配置中保存物理轴/IO 通道、工程单位换算、回零模式、信号极性和该型号独有参数。
4. 把厂商轴状态、停止原因、报警码和错误码映射为框架约定的状态，同时保留原始诊断信息。
5. 按目标型号逐项完成适配器验收清单；未验证的能力明确标记，不根据 DLL 声明推断为可用。

若后续型号使用不同 SDK 或不同的总线初始化/状态语义，应建立独立的适配器实现；只有确认共用的 SDK 行为一致后，才复用同一个适配器。
