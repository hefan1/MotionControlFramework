using System.Collections.Generic;

namespace MotionControl.Communications
{
    /// <summary>标准 Modbus 请求。地址从 0 开始；读取使用数量，写入使用 Values。</summary>
    public sealed class ModbusCommand
    {
        /// <summary>支持 1/2/3/4 读取、5/6 单点写入、15/16 多点写入。</summary>
        public byte FunctionCode { get; set; } = 3;
        public ushort Address { get; set; }
        public ushort Quantity { get; set; } = 1;
        public ushort[] Values { get; set; }
    }

    /// <summary>经事务号、单元号、功能码、长度或 CRC 核对后的实际反馈。</summary>
    public sealed class ModbusResult
    {
        public IReadOnlyList<ushort> Values { get; }
        public bool IsWriteAcknowledged { get; }
        internal ModbusResult(ushort[] values, bool isWriteAcknowledged)
        { Values = values; IsWriteAcknowledged = isWriteAcknowledged; }
    }
}
