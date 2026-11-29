# 固高总线运动卡接入核对

Host 已登记 `GoogolGen` 显式后端及固高 GEN EtherCAT 适配器代码，设备项目仍通过 `IMotionCard`、`IAxis` 和逻辑 IO 调用。由于 `GTN_Close` 全局关闭会影响未映射轴，目前无法证明所有内核和轴均已停稳，因此连接入口在调用 SDK 前明确拒绝，避免建立无法安全收尾的会话。该实现尚未完成厂商 SDK 或实物验证，不能作为可投产的运动卡适配宣称。

## SDK 系列差异

参考项目 [MotionCalibrationStudio 的 GoogolCardApi](https://github.com/qiao33128/MotionCalibrationStudio/blob/main/src/MotionCore.Vendors/GoogolCardApi.cs) 声明 `gts.dll` 和 `GT_*` 接口，其 `GT_GetSts` 使用两个参数。固高官方 [iDEABOX 3 手册](https://www.googoltech.com.cn/Uploads/file/20200414/20200414143110_49604.pdf) 中同名函数包含轴号、状态、数量和时钟四个参数。不同产品或 SDK 的函数声明需要核对，不能据此认定任一声明适用于目标卡。P/Invoke 必须与目标 SDK 头文件、DLL、调用约定和位数一致。

固高官方 [GEN 系列手册](https://www.googoltech.com.cn/Uploads/file/20220412/20220412141416_18530.pdf) 的 EtherCAT 控制使用 `GTN_*` 接口。手册要求配置 ENI 文件，打开控制器后初始化并启动总线，再读取总线就绪状态。其回零、总线 IO 与轴状态有对应接口，回零模式和工程单位还取决于所连接的驱动器。

## GEN SDK 状态读取入口

Gen/VendorApi 使用 `gen.dll` 中的 GTN 接口。已静态核对本地参考工程中的 DLL，`gen.dll` 导出了 `GTN_Open`、`GTN_Close` 和 PDO 读写入口，同目录的 `gts.dll` 未导出这些入口。参考 DLL 为 x86，默认 Host 为 x64，实际部署需要与 Host 位数一致的 GEN SDK。同级验证目录 tools/MotionControl.Googol.Gen.Diagnostics 的 GenBusDiagnostics 在调用者已建立同进程会话的前提下读取总线就绪和单轴原始状态。
## GEN 轴适配基础

Gen/Adapter 的 GenMotionCard 接入 IMotionCard 和 IAxis。调用方提供控制器编号、GEN 通道、打开参数、内核号和轴配置，轴配置必须提供控制器反馈位置与设备工程单位的换算比例。连接会打开进程级 GEN SDK 会话并检查现有总线状态，不自动初始化或启动 EtherCAT。

已编写状态、位置、速度、伺服、受控停止、报警状态复位及 EtherCAT 从站输入读取代码。已编写的回零、绝对和相对定位、点动代码目前全部被安全门禁拒绝：尚无法读取并核实控制轴与规划器的真实绑定，单靠配置一致或位置相同不能证明绑定。回零后坐标同步和 CSP 切换也尚未验证。停止时分别尝试规划停止和必要的回零停止，任何失败保持未确认状态。GEN 限位状态可能锁存，目前无法可靠区分实时输入与锁存位，限位触发后即使现场恢复也可能无法由本框架清除。

DO 通过 `GTN_GetEcatRawData` 与 `GTN_SetEcatRawData` 访问控制器输出 PDO 映像。写入在会话锁内先读一个字节，仅修改目标位，并回读核对整个字节。使用此路径的设备配置须确认地址属于输出 PDO，且同一字节只有一个写入程序。回读是控制器过程数据，端子实际电平需现场核对。实现依据为[固高 GEN 手册](https://www.googoltech.com.cn/Uploads/file/20240611/20240611111501_26829.pdf)的指令 67、132 和 [GEN 应用源码](https://github.com/J-HuaQin/6931-Magneticflux/blob/675d8626bc891b5109ca0046013770690b5c049a/SDK/BoardSDK/Googol/Gen/GenCard.cs)。工程预检已覆盖有效映射、地址缺失及 PDO 位冲突。连接门禁尚未解除，本轮未动态验证 PDO 调用。

## Host 显式配置

工程 `Parameters/ControllerBackend.json` 使用 `backend: "GoogolGen"`；`HardwareConfig/MotionCards.json` 的卡选择固高、总线型和适配器 `GoogolGen`，并用 `ConnectionConfigurationFile` 指向 `HardwareConfig` 内专属 JSON。配置版本 `schemaVersion` 为 1，须提供 `channel`、`parameter`、`core`、`supportedHomeModes`、`axes` 和 `inputs`。每轴按逻辑 `name` 显式填写 `axisNumber`、`profileNumber`、`profileUnitsPerEngineeringUnit`、`driveEncoderUnitsPerEngineeringUnit` 和 `homingConfigured`；启用回零配置时还须填写 `homingMethod`、`homingSpeedHigh`、`homingSpeedLow`、`homingAcceleration`、`homingOffset` 和 `homingProbeFunction`。输入需按名称提供 `slave`、`byteOffset` 和 `bit`，有效电平来自 IO 映射。

轴映射页通道必须与专属配置中的 GEN 实际轴号完全相同，适配器不会自动加一；GEN 轴号范围为 1 至 64，而当前页面通道从 0 开始并受配置数量限制，因此通道 0 无效、轴号 64 在当前页面不能配置。工程导入和连接前会离线核对映射，但配置通过不代表控制器绑定、单位或安全性已经验证。连接功能目前被上述全局关闭门禁拒绝；将来解除门禁前还须验证其他内核及未映射轴的安全状态。

有数字输出的工程须在专属 JSON 中提供 `outputs`，例如 `[{"name":"Lamp","pdoByteOffset":10,"bit":0}]`。示例地址仅用于说明格式。按工程的实际 ENI 输出映像填写绝对字节偏移，有效电平沿用 `IoMapping.json`。同一字节可映射不同位，每个逻辑输出与 PDO 位须唯一对应。无输出的旧工程可以省略 `outputs`。
## 规划器绑定与关闭范围的资料核对

- [LDED_Controler 的 SDK 头文件](https://github.com/Zeezy1/LDED_Controler/blob/92782fb369bc4839ba5341f4c1b3535103af79e3/gts.h)声明 `GTN_GetAxisConfig`，返回的 `TAxisConfig` 含 `prfMap`、`encMap` 及各自的当量参数。[MotionEasy 的结构声明](https://github.com/q510130010q/MotionEasy/blob/05d89a4b8dc2dd597045a3b09fc1a56d77f4e83d/GenMotionEasyCpp/include/GenMotionEasyCpp/GtnTypes.h#L100)和[原生调用](https://github.com/q510130010q/MotionEasy/blob/05d89a4b8dc2dd597045a3b09fc1a56d77f4e83d/GenMotionEasyCpp/src/GenMotionEasyCpp_export.cpp)提供交叉参考。本地参考工程的 x86 `gen.dll` 也导出此函数。公开的 [GTS 配置样例](https://github.com/HSF721/test_interpolation/blob/a8643a3ce8349ee304948a6f05e25a99a5bc75b7/3_axis.cfg)按轴使用 `0x1`、`0x2`、`0x4` 等映射值，支持将其作为位掩码的验证假设。接入前须用目标 GEN SDK 核对结构体布局、每内核的位序，以及同一规划器是否影响其他轴。
- 本地参考库导出 `GTN_GetResMax`、`GTN_GetResCount` 和 `GTN_GetMcEcatAxisNum`。[SolutionProber2](https://github.com/bodomliu/SolutionProber2/blob/5ac6e3691240eae12c649fc223afdd12b760fbc8/MotionLibrary/Motion.cs)分别读取内核 1、2 的轴资源上限。[固高 GEN 补充指令手册](https://www.googoltech.com.cn/Uploads/file/20240611/20240611112033_15429.pdf)区分单核与双核系列，并说明 `GTN_GetMcAxisGap` 可识别占位轴以及控制卡轴号对应的驱动器轴号。关闭核对需要覆盖实际存在的内核和未映射到设备工程的轴。资源上限、EtherCAT 伺服轴数及有效轴号分别核对，存在占位轴时不能按伺服轴数假设通道连续。
- [MotionEasy 的关闭方法](https://github.com/q510130010q/MotionEasy/blob/05d89a4b8dc2dd597045a3b09fc1a56d77f4e83d/GenMotionEasyCpp/src/MotionControlManager.cpp)发送固定掩码的停止命令。[6931-Magneticflux 的 GEN 关闭方法](https://github.com/J-HuaQin/6931-Magneticflux/blob/675d8626bc891b5109ca0046013770690b5c049a/SDK/BoardSDK/Googol/Gen/GenCard.cs)依次终止 EtherCAT 通讯并关闭 SDK。这两个示例没有覆盖全卡停稳回读。现有门禁保留，待对目标 SDK 核实内核、有效轴枚举及关闭后的连接和输出行为。

## 下一步所需资料

- 目标控制器的完整型号、固件和连接方式，确认所属的 SDK/API 家族。
- 对应该型号和版本的官方 SDK 头文件、原生 DLL、C# 声明、开发手册及可用的软件控制器或仿真环境。
- 总线配置方式、从站和驱动器信息，以及回零、编码器比例、信号极性和错误码说明。

获得资料后，逐项验证连接、总线就绪、轴使能和报警、回零、定位、点动、停止、实际反馈与 IO 读写。下发动作前按框架规则核对状态。反馈读取失败和未知状态需要明确报告。未能确认的能力应拒绝执行。
