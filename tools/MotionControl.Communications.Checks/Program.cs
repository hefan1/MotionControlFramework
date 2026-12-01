using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Communications;
using MotionControl.EquipmentProjects.Communications;

internal static class Program
{
    private static int Main()
    {
        try { RunAsync().GetAwaiter().GetResult(); return 0; }
        catch (Exception error) { Console.WriteLine("FAIL: " + error); return 1; }
    }

    private static async Task RunAsync()
    {
        await TextExchangeAsync();
        await ModbusReadAsync();
        await RuntimeLifecycleChecks.RunAsync();
        await ModbusProtocolChecks.RunAsync();
        await RuntimeReviewChecks.RunAsync();
    }

    private static async Task TextExchangeAsync()
    {
        // 若入口只保存参数或伪造回复，这个真实套接字对端不会收到 PING，检查必须失败。
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var peerTask = Task.Run(async () =>
            {
                using (var peer = await listener.AcceptTcpClientAsync())
                {
                    var data = new byte[32];
                    int length = await peer.GetStream().ReadAsync(data, 0, data.Length);
                    Equal("PING\r\n", Encoding.UTF8.GetString(data, 0, length), "真实 TCP 发送内容及终止符");
                    byte[] reply = Encoding.UTF8.GetBytes("PONG\r\n");
                    await peer.GetStream().WriteAsync(reply, 0, 3);
                    await Task.Delay(20);
                    await peer.GetStream().WriteAsync(reply, 3, reply.Length - 3);
                }
            });
            using (var runtime = new CommunicationRuntime())
            {
                await runtime.ConnectAsync(new CommunicationConnectionConfiguration
                { Id = "client", Name = "本地真实 TCP 对端", Transport = "tcp-client", Host = "127.0.0.1", Port = port }, CancellationToken.None);
                Equal("PONG", await runtime.ExchangeTextAsync("client", "PING", CancellationToken.None), "分包回复按终止符完整接收");
            }
            await peerTask;
            Console.WriteLine("PASS: 真实 TCP 发送和分包回复");
        }
        finally { listener.Stop(); }
    }

    private static async Task ModbusReadAsync()
    {
        // 若 MBAP 长度、单元号、读保持寄存器功能码或大端字节序错误，真实对端拒绝。
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var peerTask = Task.Run(async () =>
            {
                using (var peer = await listener.AcceptTcpClientAsync())
                {
                    byte[] request = await ReadExactlyAsync(peer.GetStream(), 12);
                    Equal("00-01-00-00-00-06-01-03-00-10-00-02", BitConverter.ToString(request), "Modbus TCP 实际请求");
                    byte[] reply = { 0, 1, 0, 0, 0, 7, 1, 3, 4, 0x12, 0x34, 0xAB, 0xCD };
                    await peer.GetStream().WriteAsync(reply, 0, 4);
                    await Task.Delay(10);
                    await peer.GetStream().WriteAsync(reply, 4, reply.Length - 4);
                }
            });
            using (var runtime = new CommunicationRuntime())
            {
                await runtime.ConnectAsync(new CommunicationConnectionConfiguration
                { Id = "modbus", Name = "Modbus 对端", Transport = "modbus-tcp", Host = "127.0.0.1",
                    Port = ((IPEndPoint)listener.LocalEndpoint).Port, Role = "client", UnitId = 1 }, CancellationToken.None);
                var reply = await runtime.ExecuteModbusAsync("modbus", new ModbusCommand
                    { FunctionCode = 3, Address = 16, Quantity = 2 }, CancellationToken.None);
                Equal(2, reply.Values.Count, "寄存器数量");
                Equal((ushort)0x1234, reply.Values[0], "第一寄存器");
                Equal((ushort)0xABCD, reply.Values[1], "第二寄存器");
            }
            await peerTask;
            Console.WriteLine("PASS: Modbus TCP 真实读保持寄存器及分包反馈");
        }
        finally { listener.Stop(); }
    }

    private static async Task<byte[]> ReadExactlyAsync(NetworkStream stream, int count)
    {
        var buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int received = await stream.ReadAsync(buffer, offset, count - offset);
            if (received == 0) throw new InvalidOperationException("测试对端提前断开。");
            offset += received;
        }
        return buffer;
    }

    private static void Equal<T>(T expected, T actual, string name)
    {
        if (!Equals(expected, actual)) throw new InvalidOperationException(name + "：期望 " + expected + "，实际 " + actual);
    }
}
