using System;
using System.Runtime.InteropServices;

namespace MotionControl.VendorApi.Googol.Gen
{
    /// <summary>
    /// GEN 系列 EtherCAT 控制器的原生 API 声明。
    /// 返回值是厂商原始错误码，调用方负责检查并报告。
    /// 此声明对应 gen.dll 的 GTN 接口族，须按实际 SDK 版本验证。
    /// </summary>
    public static class GenNative
    {
        /// <summary>固高 GEN 接口依赖的原生库名称。</summary>
        private const string LibraryName = "gen.dll";

        /// <summary>GEN 手册的坐标系参数；调用前须按目标 SDK 头文件核对 ABI 与轴映射。</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct CoordinateParameters
        {
            /// <summary>坐标维数。</summary>
            public short Dimension;
            /// <summary>八个规划轴到坐标轴的映射；长度必须为 8。</summary>
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public short[] Profile;
            /// <summary>最大合成速度，控制器脉冲每毫秒。</summary>
            public double MaxVelocity;
            /// <summary>最大合成加速度，控制器脉冲每平方毫秒。</summary>
            public double MaxAcceleration;
            /// <summary>最短匀速段时间，毫秒。</summary>
            public short EvenTime;
            /// <summary>是否设置坐标系原点。</summary>
            public short SetOriginFlag;
            /// <summary>八个坐标原点，控制器脉冲；长度必须为 8。</summary>
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] OriginPosition;
        }

        /// <summary>建立坐标系；使用前须核对目标 SDK 和全轴停止状态。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_SetCrdPrm(short core, short coordinate, ref CoordinateParameters parameters);
        /// <summary>清空坐标系指定 FIFO，属于有副作用的动作。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_CrdClear(short core, short coordinate, short fifo);
        /// <summary>向 FIFO 添加二维直线段；位置用脉冲，速度和加速度分别用脉冲/ms、脉冲/ms²。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_LnXY(short core, short coordinate, int x, int y, double velocity, double acceleration, double endVelocity, short fifo);
        /// <summary>按位掩码启动坐标系及其 FIFO。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_CrdStart(short core, short mask, short option);
        /// <summary>读取指定 FIFO 运行状态与完成段数；空闲不等同于轴反馈已到位。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_CrdStatus(short core, short coordinate, out short running, out int segment, short fifo);

        /// <summary>打开 GEN 控制器，参数由设备项目配置。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_Open(short channel, short parameter);

        /// <summary>关闭当前进程的 GEN 控制器连接。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_Close();

        /// <summary>按已安装的 ENI 配置初始化指定内核的 EtherCAT 总线。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_InitEcatComm(short core);

        /// <summary>启动已初始化的 EtherCAT 总线通讯。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_StartEcatComm(short core);

        /// <summary>读取总线通讯状态，1 表示完全建立，0 表示未完全建立。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_IsEcatReady(short core, out short status);

        /// <summary>结束指定内核的 EtherCAT 总线通讯。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_TerminateEcatComm(short core);

        /// <summary>读取单轴状态的原生入口，count 必须为 1 以匹配单个输出值。</summary>
        [DllImport(LibraryName, EntryPoint = "GTN_GetSts", CallingConvention = CallingConvention.StdCall)]
        private static extern short GTN_GetSts(
            short core, short axis, out int status, short count, out uint clock);

        /// <summary>读取一个轴的原始状态位和控制器时钟，返回厂商原始错误码。</summary>
        public static short GetSingleAxisStatus(short core, short axis, out int status, out uint clock)
        {
            return GTN_GetSts(core, axis, out status, 1, out clock);
        }

        /// <summary>读取单轴经过控制器当量换算的实际编码器位置，单位由控制器配置决定。</summary>
        [DllImport(LibraryName, EntryPoint = "GTN_GetAxisEncPos", CallingConvention = CallingConvention.StdCall)]
        private static extern short GTN_GetAxisEncPos(short core, short axis, out double value, short count, out uint clock);

        /// <summary>读取单轴实际编码器速度，单位为控制器位置单位每毫秒。</summary>
        [DllImport(LibraryName, EntryPoint = "GTN_GetAxisEncVel", CallingConvention = CallingConvention.StdCall)]
        private static extern short GTN_GetAxisEncVel(short core, short axis, out double value, short count, out uint clock);

        /// <summary>读取一根轴的实际位置和时钟，返回原始错误码。</summary>
        public static short GetSingleAxisEncoderPosition(short core, short axis, out double value, out uint clock)
        {
            return GTN_GetAxisEncPos(core, axis, out value, 1, out clock);
        }

        /// <summary>读取一根轴的实际速度和时钟，返回原始错误码。</summary>
        public static short GetSingleAxisEncoderVelocity(short core, short axis, out double value, out uint clock)
        {
            return GTN_GetAxisEncVel(core, axis, out value, 1, out clock);
        }
        /// <summary>请求清除一个轴的可清除状态字标志，仍需读取状态确认。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_ClrSts(short core, short axis, short count);
        /// <summary>请求使能指定轴，控制器将结果体现在轴状态字。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_AxisOn(short core, short axis);

        /// <summary>请求关闭指定轴伺服，调用前必须确认已停稳。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_AxisOff(short core, short axis);
        /// <summary>按轴掩码停止规划运动，选项位指定每根轴停止方式。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_Stop(short core, int mask, int option);
        /// <summary>固高 GEN 点位规划器速度曲线参数，速度单位为脉冲每毫秒。</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct TrapParameters
        {
            /// <summary>加速度，单位为脉冲每平方毫秒。</summary>
            public double Acceleration;
            /// <summary>减速度，单位为脉冲每平方毫秒。</summary>
            public double Deceleration;
            /// <summary>起跳速度，单位为脉冲每毫秒。</summary>
            public double StartVelocity;
            /// <summary>平滑时间，单位为毫秒。</summary>
            public short SmoothTime;
        }

        /// <summary>固高 GEN 点动曲线，速度和加速度使用规划脉冲单位。</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct JogParameters
        {
            /// <summary>加速度，单位为脉冲每平方毫秒。</summary>
            public double Acceleration;
            /// <summary>减速度，单位为脉冲每平方毫秒。</summary>
            public double Deceleration;
            /// <summary>平滑系数，范围为 0 到小于 1。</summary>
            public double Smooth;
        }
        /// <summary>设置规划器为连续点动模式。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_PrfJog(short core, short profile);
        /// <summary>设置点动加减速参数。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_SetJogPrm(short core, short profile, ref JogParameters parameters);
        /// <summary>设置规划器为点位模式。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_PrfTrap(short core, short profile);
        /// <summary>设置点位规划器加减速参数。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_SetTrapPrm(short core, short profile, ref TrapParameters parameters);
        /// <summary>设置规划器目标速度。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_SetVel(short core, short profile, double velocity);
        /// <summary>设置规划器绝对目标位置。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_SetPos(short core, short profile, int position);
        /// <summary>读取一个规划器当前脉冲位置，数量固定为 1。</summary>
        [DllImport(LibraryName, EntryPoint = "GTN_GetPrfPos", CallingConvention = CallingConvention.StdCall)]
        private static extern short GTN_GetPrfPos(short core, short profile, out double position, short count, out uint clock);

        /// <summary>固定单规划器读取，避免缓冲区与返回轴数不一致。</summary>
        public static short GetSinglePrfPos(short core, short profile, out double position, out uint clock)
        {
            return GTN_GetPrfPos(core, profile, out position, 1, out clock);
        }
        /// <summary>将停止中的规划器位置设为指定脉冲坐标。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_SetPrfPos(short core, short profile, int position);
        /// <summary>启动掩码对应的规划器。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_Update(short core, int mask);
        /// <summary>读取从站输入区域中的一个字节，偏移以字节计。</summary>
        [DllImport(LibraryName, EntryPoint = "GTN_EcatIOReadInput", CallingConvention = CallingConvention.StdCall)]
        private static extern short GTN_EcatIOReadInput(short core, ushort slave, ushort offset, ushort size, out byte value);

        /// <summary>固定读取一个字节，避免 SDK 返回数据超出缓冲区。</summary>
        public static short ReadSingleEcatInputByte(short core, ushort slave, ushort offset, out byte value)
        {
            return GTN_EcatIOReadInput(core, slave, offset, 1, out value);
        }

        /// <summary>读取控制器 PDO 映像，缓冲区长度固定由单字节封装传入。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        private static extern short GTN_GetEcatRawData(short core, ushort offset, ushort size, out byte value);

        /// <summary>写入控制器 PDO 映像，缓冲区长度固定由单字节封装传入。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        private static extern short GTN_SetEcatRawData(short core, ushort offset, ushort size, ref byte value);

        /// <summary>读取一个 PDO 映像字节，返回厂商错误码。</summary>
        public static short ReadSinglePdoByte(short core, ushort offset, out byte value)
        {
            return GTN_GetEcatRawData(core, offset, 1, out value);
        }

        /// <summary>写入一个 PDO 映像字节，返回厂商错误码。</summary>
        public static short WriteSinglePdoByte(short core, ushort offset, byte value)
        {
            return GTN_SetEcatRawData(core, offset, 1, ref value);
        }
        /// <summary>读取 EtherCAT 驱动器当前运行模式。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_GetEcatAxisMode(short core, short axis, out short mode);
        /// <summary>设置 EtherCAT 驱动器运行模式，例如 6 表示回零模式。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_SetEcatAxisMode(short core, short axis, short mode);

        /// <summary>设置驱动器回零参数，数值单位由驱动器配置决定。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_SetEcatHomingPrm(short core, short axis, short method,
            double speed1, double speed2, double acceleration, int offset, ushort probeFunction);

        /// <summary>请求驱动器执行已经配置的 EtherCAT 回零。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_StartEcatHoming(short core, short axis);
        /// <summary>请求停止指定 EtherCAT 轴的驱动器回零过程。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_StopEcatHoming(short core, short axis);
        /// <summary>读取总线轴的原始回零过程状态。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_GetEcatHomingStatus(short core, short axis, out ushort status);

        /// <summary>读取总线轴原始编码器计数，工程单位换算由适配器负责。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_GetEcatEncPos(short core, short axis, out int encoderPosition);
    }
}
