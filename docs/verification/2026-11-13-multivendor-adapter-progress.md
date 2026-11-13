# 三家总线运动卡接入进度与验证记录

## 目的与边界

设备工艺继续使用 `IMotionCard`、`IAxis` 和 `ILogicalIo`，不引用厂商 SDK。Host 根据设备配置显式选择 Virtual、ZMotion、Leadshine 或 GoogolGen 后端；轴号、IO、单位换算和厂商参数由设备配置与相应适配器处理。连接失败、状态未知或停止未确认时，不得按成功处理。不同厂商、SDK 家族和驱动器的行为仍须分别核验。

本轮编写和检查的厂商路径尚未经过对应厂商软件控制器或实体设备的动态验证，不可作为设备现场验收结论。

## 修改与当前状态

- 正运动：增加显式实体网口连接配置；默认仍限定本机仿真。轴运动从发令到原等待任务结束期间持有轴动作所有权，停止可穿透动作；停止失败保留锁存并允许再次停止确认。实体连接及运动尚未经过动态验证，驱动器总线回零模式 21 尚未接入。入口见 `src/Adapters/MotionCards/ZMotion/Adapter/ZMotionAxis.cs` 和 `ZMotionCardConfiguration.cs`。
- 雷赛：新增 LTDMC 总线卡、轴和逻辑 IO 适配器及 Host 显式后端。连接按配置核对总线、当量、回零参数及轴状态；伺服切换、运动和停止异常不假报成功。工程包导入时对导入包临时配置进行同样的离线校验。轴参数从卡读取和写入、多轴插补、硬限位后的低速脱离尚未实现；开启软件限位的点动被明确拒绝。SDK、厂商软件控制器及实体设备均未动态验证。入口见 `src/Adapters/MotionCards/Leadshine/Adapter/` 和 `src/MotionControl.Host.Wpf/LeadshineAxisMappingCardConnection.cs`。
- 固高：新增 GEN SDK 家族的配置、适配器和 Host 选择入口。连接会在调用原生 SDK 前拒绝，尚待核验全局关闭涉及的其他内核和未映射轴能否确认停稳。控制轴与规划器绑定尚无法确认，回零、定位和点动保留拒绝门禁。DO 已有 PDO 读写路径，动态回读、限位锁存恢复和轴映射页第 64 轴仍待验证或接入。入口见 `src/Adapters/MotionCards/Googol/Gen/Adapter/` 与 `src/Adapters/MotionCards/Googol/README.md`。
- 三家连接未确认清理时，Host 保留相应会话，阻止工程、任务配置应用和安全退出被误判为完成。工程包预检读取导入包自身的暂存配置，不借用当前现场配置掩盖缺失。

## 本轮验证

- Release 解决方案构建通过，构建环境缺少正运动 `zauxdll.dll` 和 `zmotion.dll`，存在相应警告。
- 正运动轴所有权、停止收尾及报警配置检查；雷赛配置与 Host、工程包检查；固高配置、Host 及未连接拒绝检查均为离线检查，未调用厂商 SDK。
- 在 Windows Sandbox 内运行构建好的 Virtual 软件控制器与适配器检查，通过单控制器定位、点动、停止、异常回读及任务协调，以及双控制器轴与 IO 路由隔离。检查脚本完成后确认本轮软件控制器进程均已退出并关闭 Sandbox。日志中“构建”提示为脚本原有文字，实际构建发生在宿主机，沙盒内运行的是已构建程序。
- 本轮未取得 Sandbox 交互桌面，未在正式 Host 主窗口完成屏幕操作和截图验证；也未执行厂商 SDK、厂商软件控制器、实体电机或独立安全回路验证。

## 正运动回零完成判定补充

问题：回零命令刚返回而控制器尚未开始运动时，轴仍可能为空闲，先前 `WaitForHomingAsync` 将空闲且 `ZAux_Direct_GetHomeStatus` 返回 1 或 2 直接当作本次回零成功。参考的 [zmcaux.cpp 实现](https://github.com/RealMarco/fp2at_ur_real/blob/0471d1662007b2cc3a9c80243f649aff577f4c16/src/learning_joy/src/zmcaux.cpp) 中，该接口的成功值由空闲及停止原因生成；[正运动 PC 函数库手册](https://www.zmotion.com.cn/upload/ZMotion%20PC%E5%87%BD%E6%95%B0%E5%BA%93%E7%BC%96%E7%A8%8B%E6%89%8B%E5%86%8CV2.1.2.pdf)示例只将 1 用作成功值。这些资料不保证所有 SDK 版本内部实现完全相同。

处理：`WaitForHomingAsync` 要求本次观察到轴运动，再收到已停止且结果为 1，并通过原有的反馈、伺服和报警检查，才确认回零完成。无法识别的空闲状态或回零结果会报错，取消、异常和超时仍走停止收尾。`--axis-alarm-gate-check` 离线检查覆盖未启动、运动中、失败、未知及成功组合；`--axis-motion-ownership-check` 复核停止收尾。本项没有调用厂商 SDK。20 毫秒轮询可能错过极短回零，届时会保守报错，需在对应厂商软件控制器上进一步验证可用的过程状态接口。

## 后续处理

固高 GEN 输出接入补充：固高手册的 PDO 读写指令与 GitHub GEN 工程的输出调用顺序已对照。Host 工程预检现在接受完整的输出 PDO 映射并拒绝缺失或冲突地址，适配器写入前读原字节、仅改目标位并回读。静态检查本地参考库确认 `gen.dll` 导出了这组 GTN 入口，参考文件为 x86。Release 构建和离线检查覆盖配置与断连拒绝，厂商 SDK 动态调用、实物输出、全卡关闭与规划器绑定仍待验证。配置与资料见 [固高接入说明](../../src/Adapters/MotionCards/Googol/README.md)。

先查明固高 GEN 可可靠核验轴与规划器绑定、所有相关轴停稳以及输出回读的 SDK 能力，完成对应实现和软件控制器回归后，才能逐项考虑解除拒绝门禁。雷赛需补齐未实现操作，并使用对应 LTDMC 软件控制器或受控设备核验连接、回零、运动、停止和 IO。正运动实体模式及总线回零也需要对应 SDK 路径核验。正式 Host UI 应在不占用本机鼠标的 Sandbox 交互桌面中逐项核对。
