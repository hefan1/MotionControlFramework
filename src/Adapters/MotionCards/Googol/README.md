# 固高总线运动卡接入核对

目前未登记固高控制器后端，也未完成固高适配器。设备项目继续通过 `IMotionCard`、`IAxis` 和逻辑 IO 使用运动能力。固高的轴号、总线状态、参数编码和错误码由未来选定的具体型号适配器处理。

## SDK 系列差异

参考项目 [MotionCalibrationStudio 的 GoogolCardApi](https://github.com/qiao33128/MotionCalibrationStudio/blob/main/src/MotionCore.Vendors/GoogolCardApi.cs) 声明 `gts.dll` 和 `GT_*` 接口，其 `GT_GetSts` 使用两个参数。固高官方 [iDEABOX 3 手册](https://www.googoltech.com.cn/Uploads/file/20200414/20200414143110_49604.pdf) 中同名函数包含轴号、状态、数量和时钟四个参数。不同产品或 SDK 的函数声明需要核对，不能据此认定任一声明适用于目标卡。P/Invoke 必须与目标 SDK 头文件、DLL、调用约定和位数一致。

固高官方 [GEN 系列手册](https://www.googoltech.com.cn/Uploads/file/20220412/20220412141416_18530.pdf) 的 EtherCAT 控制使用 `GTN_*` 接口。手册要求配置 ENI 文件，打开控制器后初始化并启动总线，再读取总线就绪状态。其回零、总线 IO 与轴状态有对应接口，回零模式和工程单位还取决于所连接的驱动器。

## GEN SDK 状态读取入口

Gen/VendorApi 声明已核对的 GTN API，Gen/Diagnostics 的 GenBusDiagnostics 在调用者已建立同进程会话的前提下读取总线就绪和单轴原始状态，遇到厂商错误或未知状态会报错。它不会建立连接、初始化总线、修改参数或发出运动命令。当前项目中尚无正式 Host 调用入口。
## 下一步所需资料

- 目标控制器的完整型号、固件和连接方式，确认所属的 SDK/API 家族。
- 对应该型号和版本的官方 SDK 头文件、原生 DLL、C# 声明、开发手册及可用的软件控制器或仿真环境。
- 总线配置方式、从站和驱动器信息，以及回零、编码器比例、信号极性和错误码说明。

获得资料后，逐项验证连接、总线就绪、轴使能和报警、回零、定位、点动、停止、实际反馈与 IO 读写。下发动作前按框架规则核对状态。反馈读取失败和未知状态需要明确报告。未能确认的能力应拒绝执行。
