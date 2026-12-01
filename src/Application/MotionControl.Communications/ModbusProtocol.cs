using System;
using System.IO;
using System.Linq;
using MotionControl.EquipmentProjects.Communications;

namespace MotionControl.Communications
{
    internal static class ModbusProtocol
    {
        internal static byte[] BuildRequest(ModbusCommand command)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            int count;
            byte function = command.FunctionCode;
            if (function >= 1 && function <= 4)
            {
                count = command.Quantity;
                int maximum = function <= 2 ? 2000 : 125;
                if (count < 1 || count > maximum) throw new ArgumentException("Modbus 读取数量须为 1–" + maximum + "。");
            }
            else if (function == 5 || function == 6 || function == 15 || function == 16)
            {
                count = command.Values?.Length ?? 0;
                int maximum = function == 15 ? 1968 : function == 16 ? 123 : 1;
                if (count < 1 || count > maximum) throw new ArgumentException("Modbus 写入数据数量须为 1–" + maximum + "。");
                if ((function == 5 || function == 15) && command.Values.Any(value => value > 1))
                    throw new ArgumentException("Modbus 线圈只能写入 0 或 1。");
            }
            else throw new NotSupportedException("当前支持 Modbus 功能码 1、2、3、4、5、6、15、16。");
            if (command.Address + count > 65536) throw new ArgumentException("Modbus 地址及数量超出 0–65535 协议地址范围。");

            var pdu = new byte[function == 15 ? 6 + (count + 7) / 8 : function == 16 ? 6 + count * 2 : 5];
            pdu[0] = function;
            WriteWord(pdu, 1, command.Address);
            if (function == 5 || function == 6)
                WriteWord(pdu, 3, function == 5 ? (ushort)(command.Values[0] == 1 ? 0xFF00 : 0) : command.Values[0]);
            else WriteWord(pdu, 3, (ushort)count);
            if (function == 15)
            {
                pdu[5] = (byte)((count + 7) / 8);
                for (int index = 0; index < count; index++)
                    if (command.Values[index] != 0) pdu[6 + index / 8] |= (byte)(1 << (index % 8));
            }
            else if (function == 16)
            {
                pdu[5] = (byte)(count * 2);
                for (int index = 0; index < count; index++) WriteWord(pdu, 6 + index * 2, command.Values[index]);
            }
            return pdu;
        }

        internal static byte[] WrapRequest(CommunicationConnectionConfiguration configuration, ushort transaction, byte[] pdu)
        {
            if (configuration.Transport == "modbus-tcp")
            {
                var frame = new byte[7 + pdu.Length];
                WriteWord(frame, 0, transaction);
                WriteWord(frame, 4, (ushort)(pdu.Length + 1));
                frame[6] = (byte)configuration.UnitId.Value;
                Array.Copy(pdu, 0, frame, 7, pdu.Length);
                return frame;
            }
            var rtu = new byte[3 + pdu.Length];
            rtu[0] = (byte)configuration.UnitId.Value;
            Array.Copy(pdu, 0, rtu, 1, pdu.Length);
            ushort crc = Crc16(rtu, rtu.Length - 2);
            rtu[rtu.Length - 2] = (byte)crc;
            rtu[rtu.Length - 1] = (byte)(crc >> 8);
            return rtu;
        }

        internal static ModbusResult ParseResponse(CommunicationConnectionConfiguration configuration, ushort transaction,
            ModbusCommand command, byte[] requestPdu, byte[] frame)
        {
            byte[] pdu;
            if (configuration.Transport == "modbus-tcp")
            {
                if (frame.Length < 9 || ReadWord(frame, 0) != transaction || ReadWord(frame, 2) != 0
                    || ReadWord(frame, 4) != frame.Length - 6 || frame[6] != configuration.UnitId.Value)
                    throw new InvalidDataException("Modbus TCP 事务号、协议号、单元号或报文长度不匹配。");
                pdu = frame.Skip(7).ToArray();
            }
            else
            {
                if (frame.Length < 5 || frame[0] != configuration.UnitId.Value
                    || Crc16(frame, frame.Length - 2) != (frame[frame.Length - 2] | frame[frame.Length - 1] << 8))
                    throw new InvalidDataException("Modbus RTU 单元号或 CRC 校验失败。");
                pdu = frame.Skip(1).Take(frame.Length - 3).ToArray();
            }
            if (pdu[0] == (command.FunctionCode | 0x80))
            {
                if (pdu.Length != 2) throw new InvalidDataException("Modbus 异常反馈长度无效。");
                throw new InvalidDataException("Modbus 对端拒绝功能码 " + command.FunctionCode + "，异常码 0x" + pdu[1].ToString("X2") + "。");
            }
            if (pdu[0] != command.FunctionCode) throw new InvalidDataException("Modbus 回复功能码与请求不匹配。");
            if (command.FunctionCode >= 1 && command.FunctionCode <= 4)
            {
                int byteCount = command.FunctionCode <= 2 ? (command.Quantity + 7) / 8 : command.Quantity * 2;
                if (pdu.Length != byteCount + 2 || pdu[1] != byteCount)
                    throw new InvalidDataException("Modbus 回复数据长度与请求数量不匹配。");
                var values = new ushort[command.Quantity];
                for (int index = 0; index < values.Length; index++)
                    values[index] = command.FunctionCode <= 2 ? (ushort)((pdu[2 + index / 8] >> (index % 8)) & 1)
                        : ReadWord(pdu, 2 + index * 2);
                return new ModbusResult(values, false);
            }
            if (pdu.Length != 5 || !pdu.SequenceEqual(requestPdu.Take(5)))
                throw new InvalidDataException("Modbus 写入确认的地址、数量或数据与请求不匹配。");
            return new ModbusResult((ushort[])command.Values.Clone(), true);
        }

        private static void WriteWord(byte[] target, int offset, ushort value)
        { target[offset] = (byte)(value >> 8); target[offset + 1] = (byte)value; }
        private static ushort ReadWord(byte[] source, int offset) => (ushort)(source[offset] * 256 + source[offset + 1]);
        private static ushort Crc16(byte[] bytes, int count)
        {
            ushort crc = 0xFFFF;
            for (int index = 0; index < count; index++)
            {
                crc ^= bytes[index];
                for (int bit = 0; bit < 8; bit++) crc = (ushort)((crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1);
            }
            return crc;
        }
    }
}
