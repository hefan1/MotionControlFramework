using System;
using System.Runtime.InteropServices;

namespace MotionControl.VendorApi.Googol.Gen
{
    /// <summary>
    /// GEN 系列 EtherCAT 控制器的原生 API 声明。
    /// 返回值是厂商原始错误码，调用方负责检查并报告。
    /// 此声明对应 gts.dll 的 GTN 接口族，须按实际 SDK 版本验证。
    /// </summary>
    public static class GenNative
    {
        /// <summary>固高 GEN 接口依赖的原生库名称。</summary>
        private const string LibraryName = "gts.dll";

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

        /// <summary>读取总线轴的原始回零过程状态。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_GetEcatHomingStatus(short core, short axis, out ushort status);

        /// <summary>读取总线轴原始编码器计数，工程单位换算由适配器负责。</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.StdCall)]
        public static extern short GTN_GetEcatEncPos(short core, short axis, out int encoderPosition);
    }
}