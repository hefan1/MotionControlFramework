# 设备工程通讯运行时

CommunicationRuntime 拥有连接、真实传输和每个连接的事务互斥；WPF 页面仅收集输入、调用入口和展示结果。配置仍由 MachineCommunicationConfigurationStore 保存到设备工程的 Parameters/Communication.json。

| 配置类型 | 内置运行范围 |
| --- | --- |
| tcp-client | 实际 TCP 客户端，文本双向收发 |
| tcp-server | 实际 TCP 监听；每次启动接入一个对端，接入前状态为“正在监听” |
| serial | System.IO.Ports.SerialPort 实际端口，文本双向收发 |
| modbus-tcp | 标准 TCP 客户端，功能码 01/02/03/04/05/06/15/16 |
| modbus-rtu | 标准 RTU 客户端，同上；CRC 校验、主站发送前静默间隔 |
| Modbus server 角色 | 未有寄存器映射契约，明确拒绝启动 |
| custom / file-transfer / simulation | 缺少协议驱动，明确拒绝启动；不生成成功或替代反馈 |

文本编码为 UTF-8、ASCII 或 GB18030，终止符为 CRLF、LF 或 CR；默认 UTF-8 和 CRLF。分包保留未完整尾帧，粘包分别排入接收队列。单帧最多 65536 字节，队列最多 256 帧，溢出明确报错并关闭连接。回复示例不参与执行，模板按原文发送，不进行任务变量替换。

TimeoutMilliseconds 是从调用开始、包含互斥排队的总超时，默认 3000ms，范围 100–120000ms。执行开始后的超时或取消会关闭实际端口并使原会话失效，需要明确重连；调用前已取消的请求不影响原连接。请求之后不会自动重试，也不自动重连。新的连接、保存或重读连接参数、工程失效或退出会关闭旧会话；旧异步反馈不能覆盖新会话状态。

同一连接的事务串行执行，实际发送前再次调用构造时传入的操作门禁。第二个构造参数可提供当前工程连接参数的复核入口；排队后、实际写入前和返回结果前会核对连接快照。Disconnect 和 InvalidateAll 不经过发送门禁。工程联机页面由 Host 的 App.CommunicationRuntime.cs 注入权限、设备状态及当前已保存配置核对；身份或页面权限版本变化也使旧连接失效。当前沿用工程调试的设备停止、控制卡断连及恢复门禁。设备任务的通讯入口须提供自身的动作准入，不能借调试页面绕过。

SendTextAsync 只证明写入传输层。ExchangeTextAsync 发送后等待完整文本反馈，ReceiveTextAsync 读取队列或等待新报文；队列存在未读取文本时不能把它作为下一次请求的回复。LastReceived 记录最近到达的原始报文，LastReadReceived 记录最近一次完成读取及会话核对的报文，不能把后续粘包帧展示为前一次事务回复。断线前已完整接收的文本仍可读取，不完整帧不作为成功反馈。

ExecuteModbusAsync 使用从 0 开始的协议地址，位数据为 0/1，寄存器为无符号 16 位值。读取数量及写入数据在下发前校验；收到反馈后核对事务号、协议号、单元号、功能码、长度、写入回显或 RTU CRC。协议异常保留对端异常码并关闭该会话。协议依据 [Modbus Organization 规范目录](https://www.modbus.org/modbus-specifications) 的应用协议 V1.1b3 和串行协议 V1.02。

验证项目位于同级验证仓库的 tools/MotionControl.Communications.Checks，包含真实本地 TCP 及 Modbus TCP 对端检查。串口不存在的失败分支与 RTU 标准帧 CRC 有软件检查，物理串口、RTU 总线、Windows 调度、RS-485 方向切换和现场设备尚须实物核验。
