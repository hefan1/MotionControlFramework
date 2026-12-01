# 通讯运行时实施与复核记录

范围：正式产品新增 MotionControl.Communications 类库，现有通讯工程配置页调用该运行时；Host 通过 App.CommunicationRuntime.cs 持有和关闭连接。测试检查位于本仓库 tools/MotionControl.Communications.Checks 与 tools/MotionControl.Communications.UiChecks。本记录可由 Git 跟踪，不依赖被忽略的 artifacts 文件。

## 通讯收发检查

原有专项 18 组通过，覆盖实际本地 TCP 客户端/单对端服务端、CRLF/LF、分包粘包、断线与尾帧错误、完整报文保留、超时、取消、工程失效及权限排队复核。Modbus TCP 对真实本地套接字对端执行功能码 01/02/03/04/05/06/15/16，并核对错误事务号、单元号、异常码、数据长度及发送前参数拒绝。RTU 覆盖标准固定帧 CRC 正反例，不表示物理串口已验证。

既有 MotionControl.MachineProject.Checks --communication 也通过，覆盖配置版本、引用、备份和损坏文件拒绝。

## 会话、配置与权限复核

新增 6 组运行时复核。首次运行出现 4 个失败，定位并修复后全部通过：

- 调用前已经取消的重连或发送不再关闭有效旧会话。执行开始后的取消或超时仍关闭原会话，禁止迟到回复串入下一请求。
- 主动断开清空旧会话的待接收计数，保留最近真实接收证据。
- Dispose 使执行中及排队事务失效，实际套接字关闭，监听端口可重新绑定；重复 Dispose 可安全返回。
- 同 ID 重连关闭旧端点，在新端点收发，旧请求不能把反馈交给新会话。
- 当前已保存连接参数与连接快照不一致时，禁止旧会话及其排队请求下发。运行时在排队后、实际写入前以及接纳返回结果前复核配置来源；Host 读取当前工程的真实配置文件，读取失败也明确拒绝。

Host 还订阅真实身份服务变化。登录会话版本或页面权限版本变化时关闭原通讯会话，避免新用户同样有配置权限时继续执行前一用户的排队指令。该订阅在 Dispose 时解除。

## 页面与 Host 装配检查

新增无窗口检查 6 组通过：在进程内创建 WPF 页面控件和 Dispatcher，通过真实 TCP 对端及真实配置/身份服务复核，不显示窗口、不操作桌面、不启动完整 Host 或生产控制器。

- 页面按已保存模板实际发送；回复示例不参与执行。
- 粘包 ONE/TWO 场景先复现“事务返回 ONE，但页面错显后台最新 TWO”。现在运行时分别保存最近到达的原始报文与最近一次完成读取的报文，页面显示实际读取结果，后续帧保留待接收计数。
- 待回复时重新读取同 ID 的新连接配置，实际关闭旧端点；配置读取代次阻止旧异步反馈覆盖新配置，并清除旧的“正在处理”文字。该检查先失败后通过。
- 链接编译真实 App.CommunicationRuntime.cs，验证实际发送前设备门禁和工程文件参数变化拒绝。
- 使用独立临时身份资料，登出后重新进入仍有配置权限的会话，执行中和排队操作均失效，旧端点收到关闭而非排队报文。
- 正式窗口复验发现，仅切换模板会把未编辑连接的可选空值写成空字符串，触发 Host 配置来源不一致拒绝。先加入失败检查，再让未编辑的编辑器不回写配置；保持 Host 发送前来源复核不变，检查转绿。

装配检查的外壳只提供 Host partial 所需的持有者字段，设备状态门禁用可控禁止原因验证调用；它不替代正式 Host 窗口验收，也不代表物理设备状态验证。

## 复现命令

在验证仓库执行：

    dotnet build tools/MotionControl.Communications.Checks/MotionControl.Communications.Checks.csproj --nologo -v:q -p:MotionControlIncludeOfflineSupport=false
    tools/MotionControl.Communications.Checks/bin/Debug/net48/MotionControl.Communications.Checks.exe
    dotnet build tools/MotionControl.Communications.UiChecks/MotionControl.Communications.UiChecks.csproj --nologo -v:q -p:MotionControlIncludeOfflineSupport=false
    tools/MotionControl.Communications.UiChecks/bin/Debug/net48/MotionControl.Communications.UiChecks.exe
    dotnet build tools/MotionControl.MachineProject.Checks/MotionControl.MachineProject.Checks.csproj --nologo -v:q -p:MotionControlIncludeOfflineSupport=false
    tools/MotionControl.MachineProject.Checks/bin/Debug/net48/MotionControl.MachineProject.Checks.exe --communication

最终结果：原专项 18 组 + 运行时复核 6 组 + 无窗口页面/装配检查 6 组均通过；相关构建 0 警告、0 错误。

## 正式 Host 窗口复验

正式 Release Host PID46692，路径为产品 `src/Host/MotionControl.Host.Wpf/bin/Release/net48/MotionControl.Host.Wpf.exe`。独立工程 `artifacts/smoke/CommFormalHost-20261201`，设备运动卡保持断连。真实本地 TCP 对端 PID47396 监听 `127.0.0.1:19785`，不是页面内置回复。

- 在通讯页连接、发送 `STATUS`，实际接收 `ACK:READY`。配置中的“这是配置中的回复示例”没有被当作真实回复，也没有被实际反馈覆盖。
- 选择 `SILENT` 模板，1000ms 无回复后显示超时、原会话关闭和重新连接提示；旧的最近回复明确标为历史读取报文。
- 重新连接，选择 `STATUS` 再次接收 `ACK:READY`。模板切换未改写保存配置，未再出现配置来源误判。
- 正常关闭本轮 Host，确认进程退出；对端通过结束标记正常收尾。配置、三条请求/回复日志及截图保留。

截图在本仓库 `artifacts/2026-12-01-final-host/communication-actual-reply.jpg`、`communication-timeout-session-closed.jpg`、`communication-reconnected-reply.jpg`；可跟踪原始对端记录在 `docs/ai/evidence/2026-12-01/communication-frames.jsonl`。该窗口复验覆盖 TCP 客户端，不扩大为所有协议、串口或现场设备已验。

## 准确支持范围

内置 TCP 文本客户端/单对端服务端、实际串口文本和 Modbus TCP/RTU 客户端。Modbus server 角色缺少寄存器映射契约，custom、file-transfer 和本地测试类型缺少实际协议驱动，均明确拒绝；不会生成成功或替代反馈。模板按原文发送，不提供任务变量替换。

工程联机调试入口沿用设备停止、控制卡断连及恢复门禁。设备任务的通讯入口须提供自身的动作准入，不能借调试页面绕过。

未连接实物串口或 RTU 设备，物理端口、RS-485 方向切换、Windows 调度与现场设备响应未验。正式 Host 屏幕验收由本轮根会话统一记录。
