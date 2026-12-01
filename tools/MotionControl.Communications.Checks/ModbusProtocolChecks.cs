using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Communications;
using MotionControl.EquipmentProjects.Communications;

internal static class ModbusProtocolChecks
{
    internal static async Task RunAsync()
    {
        await AllFunctionCodesAsync();
        await RejectedReplyAsync(new byte[] { 0, 7, 0, 0, 0, 5, 1, 3, 2, 0, 1 }, "事务号");
        await RejectedReplyAsync(new byte[] { 0, 1, 0, 0, 0, 3, 1, 0x83, 2 }, "异常码 0x02");
        await RejectedReplyAsync(new byte[] { 0, 1, 0, 0, 0, 5, 2, 3, 2, 0, 1 }, "单元号");
        await RejectedReplyAsync(new byte[] { 0, 1, 0, 0, 0, 5, 1, 3, 3, 0, 1 }, "数据长度");
        await InvalidCommandsDoNotSendAsync();
        CheckRtuCodecAgainstKnownFrame();
    }

    private sealed class Fixture
    {
        internal ModbusCommand Command;
        internal byte[] Request;
        internal byte[] Reply;
        internal ushort[] Values;
        internal bool Written;
    }

    private static async Task AllFunctionCodesAsync()
    {
        // 请求和反馈为手工按协议编写的固定帧，不能使用生产编码器生成期望值。
        var fixtures = new[]
        {
            new Fixture { Command = new ModbusCommand { FunctionCode = 1, Address = 19, Quantity = 10 },
                Request = new byte[] { 1, 0, 19, 0, 10 }, Reply = new byte[] { 1, 2, 0x4D, 3 },
                Values = new ushort[] { 1,0,1,1,0,0,1,0,1,1 } },
            new Fixture { Command = new ModbusCommand { FunctionCode = 2, Quantity = 8 },
                Request = new byte[] { 2, 0, 0, 0, 8 }, Reply = new byte[] { 2, 1, 0xA5 },
                Values = new ushort[] { 1,0,1,0,0,1,0,1 } },
            new Fixture { Command = new ModbusCommand { FunctionCode = 4, Address = 20, Quantity = 2 },
                Request = new byte[] { 4, 0, 20, 0, 2 }, Reply = new byte[] { 4, 4, 0, 42, 0xFF, 0xFF },
                Values = new ushort[] { 42, 65535 } },
            new Fixture { Command = new ModbusCommand { FunctionCode = 5, Address = 3, Values = new ushort[] { 1 } },
                Request = new byte[] { 5, 0, 3, 0xFF, 0 }, Reply = new byte[] { 5, 0, 3, 0xFF, 0 },
                Values = new ushort[] { 1 }, Written = true },
            new Fixture { Command = new ModbusCommand { FunctionCode = 6, Address = 7, Values = new ushort[] { 0x1234 } },
                Request = new byte[] { 6, 0, 7, 0x12, 0x34 }, Reply = new byte[] { 6, 0, 7, 0x12, 0x34 },
                Values = new ushort[] { 0x1234 }, Written = true },
            new Fixture { Command = new ModbusCommand { FunctionCode = 15, Address = 19, Values = new ushort[] { 1,0,1,1,0,0,1,0,1,1 } },
                Request = new byte[] { 15, 0, 19, 0, 10, 2, 0x4D, 3 }, Reply = new byte[] { 15, 0, 19, 0, 10 },
                Values = new ushort[] { 1,0,1,1,0,0,1,0,1,1 }, Written = true },
            new Fixture { Command = new ModbusCommand { FunctionCode = 16, Address = 1, Values = new ushort[] { 10, 258 } },
                Request = new byte[] { 16, 0, 1, 0, 2, 4, 0, 10, 1, 2 }, Reply = new byte[] { 16, 0, 1, 0, 2 },
                Values = new ushort[] { 10, 258 }, Written = true }
        };
        using (var peer = new RuntimeLifecycleChecks.TcpPeer())
        using (var runtime = new CommunicationRuntime())
        {
            var configuration = peer.Configuration();
            configuration.Transport = "modbus-tcp"; configuration.Role = "client"; configuration.UnitId = 1;
            await runtime.ConnectAsync(configuration, CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                int transaction = 0;
                foreach (Fixture fixture in fixtures)
                {
                    transaction++;
                    Task<ModbusResult> operation = runtime.ExecuteModbusAsync("peer", fixture.Command, CancellationToken.None);
                    byte[] request = await RuntimeLifecycleChecks.ReadAsync(client.GetStream(), 7 + fixture.Request.Length);
                    RuntimeLifecycleChecks.Equal("00-" + transaction.ToString("X2") + "-00-00-00-"
                        + (fixture.Request.Length + 1).ToString("X2") + "-01-" + BitConverter.ToString(fixture.Request),
                        BitConverter.ToString(request), "功能码 " + fixture.Command.FunctionCode + " 实际请求");
                    byte[] response = new byte[] { 0, (byte)transaction, 0, 0, 0, (byte)(fixture.Reply.Length + 1), 1 }
                        .Concat(fixture.Reply).ToArray();
                    await client.GetStream().WriteAsync(response, 0, response.Length);
                    ModbusResult result = await operation;
                    RuntimeLifecycleChecks.Equal(fixture.Written, result.IsWriteAcknowledged, "读写反馈类型");
                    RuntimeLifecycleChecks.Equal(string.Join(",", fixture.Values), string.Join(",", result.Values), "实际数据");
                }
            }
        }
        RuntimeLifecycleChecks.Pass("Modbus TCP 功能码 01/02/04/05/06/15/16 真实收发和确认");
    }

    private static async Task RejectedReplyAsync(byte[] response, string reason)
    {
        using (var peer = new RuntimeLifecycleChecks.TcpPeer())
        using (var runtime = new CommunicationRuntime())
        {
            var configuration = peer.Configuration();
            configuration.Transport = "modbus-tcp"; configuration.Role = "client"; configuration.UnitId = 1;
            await runtime.ConnectAsync(configuration, CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                Task<ModbusResult> operation = runtime.ExecuteModbusAsync("peer", new ModbusCommand(), CancellationToken.None);
                await RuntimeLifecycleChecks.ReadAsync(client.GetStream(), 12);
                await client.GetStream().WriteAsync(response, 0, response.Length);
                await RuntimeLifecycleChecks.ExpectAsync<InvalidOperationException>(operation, reason);
                RuntimeLifecycleChecks.Equal(CommunicationState.Faulted, runtime.GetStatus("peer").State, "协议失败应明确故障");
            }
        }
        RuntimeLifecycleChecks.Pass("Modbus 拒绝错误反馈：" + reason);
    }

    private static async Task InvalidCommandsDoNotSendAsync()
    {
        using (var peer = new RuntimeLifecycleChecks.TcpPeer())
        using (var runtime = new CommunicationRuntime())
        {
            var configuration = peer.Configuration();
            configuration.Transport = "modbus-tcp"; configuration.Role = "client"; configuration.UnitId = 1;
            await runtime.ConnectAsync(configuration, CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                var invalid = new[]
                {
                    new ModbusCommand { Quantity = 0 },
                    new ModbusCommand { Address = 65535, Quantity = 2 },
                    new ModbusCommand { FunctionCode = 5, Values = new ushort[] { 2 } },
                    new ModbusCommand { FunctionCode = 16, Values = new ushort[124] }
                };
                foreach (ModbusCommand command in invalid)
                {
                    bool rejected = false;
                    try { await runtime.ExecuteModbusAsync("peer", command, CancellationToken.None); }
                    catch (ArgumentException) { rejected = true; }
                    RuntimeLifecycleChecks.Equal(true, rejected, "无效 Modbus 参数拒绝");
                }
                runtime.Disconnect("peer");
                RuntimeLifecycleChecks.Equal(0, await client.GetStream().ReadAsync(new byte[64], 0, 64), "无效参数不能发送任何数据");
            }
        }
        RuntimeLifecycleChecks.Pass("Modbus 无效数量、地址、线圈值在发送前拒绝");
    }

    private static void CheckRtuCodecAgainstKnownFrame()
    {
        Type codec = typeof(CommunicationRuntime).Assembly.GetType("MotionControl.Communications.ModbusProtocol", true);
        var configuration = new CommunicationConnectionConfiguration { Transport = "modbus-rtu", UnitId = 1 };
        MethodInfo wrap = codec.GetMethod("WrapRequest", BindingFlags.Static | BindingFlags.NonPublic);
        byte[] request = (byte[])wrap.Invoke(null, new object[] { configuration, (ushort)1, new byte[] { 3, 0, 0, 0, 10 } });
        RuntimeLifecycleChecks.Equal("01-03-00-00-00-0A-C5-CD", BitConverter.ToString(request), "已知 RTU CRC 请求帧");
        MethodInfo parse = codec.GetMethod("ParseResponse", BindingFlags.Static | BindingFlags.NonPublic);
        var command = new ModbusCommand { Quantity = 1 };
        var result = (ModbusResult)parse.Invoke(null, new object[]
        { configuration, (ushort)1, command, new byte[] { 3, 0, 0, 0, 1 }, new byte[] { 1, 3, 2, 0, 42, 0x39, 0x9B } });
        RuntimeLifecycleChecks.Equal((ushort)42, result.Values[0], "已知 RTU CRC 反馈帧");
        bool rejected = false;
        try
        {
            parse.Invoke(null, new object[]
            { configuration, (ushort)1, command, new byte[] { 3, 0, 0, 0, 1 }, new byte[] { 1, 3, 2, 0, 42, 0x39, 0x9A } });
        }
        catch (TargetInvocationException error) when (error.InnerException is System.IO.InvalidDataException)
        { rejected = true; }
        RuntimeLifecycleChecks.Equal(true, rejected, "CRC 错误必须拒绝");
        RuntimeLifecycleChecks.Pass("RTU 标准帧编码与 CRC 正反例（未验证物理串口）");
    }
}
