using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Communications;
using MotionControl.EquipmentProjects.Communications;

internal static class RuntimeLifecycleChecks
{
    internal static async Task RunAsync()
    {
        await CoalescedFramesAsync();
        await CompleteFramesSurviveDisconnectAsync();
        await ServerAcceptsRealPeerAsync();
        await TimeoutClosesSessionAsync();
        await CancellationClosesSessionAsync();
        await InvalidationRejectsOldResponseAsync();
        await IncompleteDisconnectAsync();
        await PermissionIsRecheckedAsync();
        await UnsupportedDriverAndMissingSerialAsync();
    }

    private static async Task CompleteFramesSurviveDisconnectAsync()
    {
        using (var peer = new TcpPeer())
        using (var runtime = new CommunicationRuntime())
        {
            await runtime.ConnectAsync(peer.Configuration(), CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                byte[] response = Encoding.UTF8.GetBytes("SAVED\r\nSECOND\r\n");
                await client.GetStream().WriteAsync(response, 0, response.Length);
            }
            for (int attempt = 0; attempt < 100 && runtime.GetStatus("peer").State != CommunicationState.Faulted; attempt++)
                await Task.Delay(10);
            Equal(CommunicationState.Faulted, runtime.GetStatus("peer").State, "对端断开");
            Equal("SAVED", await runtime.ReceiveTextAsync("peer", CancellationToken.None), "断线前完整帧保留");
            Equal("SECOND", await runtime.ReceiveTextAsync("peer", CancellationToken.None), "断线前粘包帧保留");
        }
        Pass("对端断开后仍能读取已完整接收的报文");
    }

    private static async Task CoalescedFramesAsync()
    {
        using (var peer = new TcpPeer())
        using (var runtime = new CommunicationRuntime())
        {
            await runtime.ConnectAsync(peer.Configuration(), CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                Task<string> exchange = runtime.ExchangeTextAsync("peer", "READ", CancellationToken.None);
                Equal("READ\r\n", Encoding.UTF8.GetString(await ReadAsync(client.GetStream(), 6)), "实际请求");
                byte[] response = Encoding.UTF8.GetBytes("ONE\r\nTWO\r\n");
                await client.GetStream().WriteAsync(response, 0, response.Length);
                Equal("ONE", await exchange, "粘包第一帧");
                Equal("TWO", await runtime.ReceiveTextAsync("peer", CancellationToken.None), "粘包第二帧");
            }
        }
        Pass("TCP 粘包保留独立报文");
    }

    private static async Task ServerAcceptsRealPeerAsync()
    {
        int port;
        using (var reservation = new TcpPeer()) port = reservation.Port;
        using (var runtime = new CommunicationRuntime())
        using (var peer = new TcpClient())
        {
            await runtime.ConnectAsync(new CommunicationConnectionConfiguration
            { Id = "server", Name = "服务端", Transport = "tcp-server", Host = "127.0.0.1", Port = port, TextTerminator = "\n" }, CancellationToken.None);
            Equal(CommunicationState.Listening, runtime.GetStatus("server").State, "没有对端时只能显示监听");
            await peer.ConnectAsync(IPAddress.Loopback, port);
            for (int attempt = 0; attempt < 100 && runtime.GetStatus("server").State != CommunicationState.Connected; attempt++)
                await Task.Delay(10);
            Equal(CommunicationState.Connected, runtime.GetStatus("server").State, "对端接入后显示已连接");
            await runtime.SendTextAsync("server", "HELLO", CancellationToken.None);
            Equal("HELLO\n", Encoding.UTF8.GetString(await ReadAsync(peer.GetStream(), 6)), "TCP 服务端真实发送");
            byte[] response = Encoding.UTF8.GetBytes("ACK\n");
            await peer.GetStream().WriteAsync(response, 0, response.Length);
            Equal("ACK", await runtime.ReceiveTextAsync("server", CancellationToken.None), "LF 终止符接收");
            runtime.Disconnect("server");
            Equal(0, await peer.GetStream().ReadAsync(new byte[1], 0, 1), "断开关闭实际对端");
        }
        Pass("TCP 服务端真实监听、接入、双向收发和断开");
    }

    private static async Task TimeoutClosesSessionAsync()
    {
        using (var peer = new TcpPeer())
        using (var runtime = new CommunicationRuntime())
        {
            var configuration = peer.Configuration();
            configuration.TimeoutMilliseconds = 150;
            await runtime.ConnectAsync(configuration, CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                Task<string> exchange = runtime.ExchangeTextAsync("peer", "WAIT", CancellationToken.None);
                await ReadAsync(client.GetStream(), 6);
                await ExpectAsync<TimeoutException>(exchange, "超时");
                Equal(CommunicationState.Disconnected, runtime.GetStatus("peer").State, "超时使会话失效");
                Equal(0, await client.GetStream().ReadAsync(new byte[1], 0, 1), "超时关闭实际连接");
                await ExpectAsync<InvalidOperationException>(runtime.SendTextAsync("peer", "LATE", CancellationToken.None), "失效");
            }
        }
        Pass("超时关闭实际套接字并拒绝旧会话发送");
    }

    private static async Task CancellationClosesSessionAsync()
    {
        using (var peer = new TcpPeer())
        using (var runtime = new CommunicationRuntime())
        using (var cancellation = new CancellationTokenSource())
        {
            await runtime.ConnectAsync(peer.Configuration(), CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                Task<string> exchange = runtime.ExchangeTextAsync("peer", "WAIT", cancellation.Token);
                await ReadAsync(client.GetStream(), 6);
                cancellation.Cancel();
                await ExpectAsync<OperationCanceledException>(exchange, "取消");
                Equal(CommunicationState.Disconnected, runtime.GetStatus("peer").State, "取消后未连接");
                Equal(0, await client.GetStream().ReadAsync(new byte[1], 0, 1), "取消关闭实际连接");
            }
        }
        Pass("取消待回复事务并关闭实际连接");
    }

    private static async Task InvalidationRejectsOldResponseAsync()
    {
        using (var first = new TcpPeer())
        using (var second = new TcpPeer())
        using (var runtime = new CommunicationRuntime())
        {
            await runtime.ConnectAsync(first.Configuration(), CancellationToken.None);
            using (var oldClient = await first.AcceptAsync())
            {
                Task<string> oldExchange = runtime.ExchangeTextAsync("peer", "OLD", CancellationToken.None);
                await ReadAsync(oldClient.GetStream(), 5);
                runtime.InvalidateAll("切换工程");
                await ExpectAsync<InvalidOperationException>(oldExchange, "失效");
                Equal(0, await oldClient.GetStream().ReadAsync(new byte[1], 0, 1), "切换工程关闭旧连接");
                await runtime.ConnectAsync(second.Configuration(), CancellationToken.None);
                using (var newClient = await second.AcceptAsync())
                {
                    Task<string> exchange = runtime.ExchangeTextAsync("peer", "NEW", CancellationToken.None);
                    await ReadAsync(newClient.GetStream(), 5);
                    byte[] reply = Encoding.UTF8.GetBytes("CURRENT\r\n");
                    await newClient.GetStream().WriteAsync(reply, 0, reply.Length);
                    Equal("CURRENT", await exchange, "新会话只返回新对端反馈");
                    Equal("CURRENT", runtime.GetStatus("peer").LastReceived, "旧反馈不覆盖当前状态");
                }
            }
        }
        Pass("工程失效取消旧请求，重连不接纳旧会话反馈");
    }

    private static async Task IncompleteDisconnectAsync()
    {
        using (var peer = new TcpPeer())
        using (var runtime = new CommunicationRuntime())
        {
            await runtime.ConnectAsync(peer.Configuration(), CancellationToken.None);
            Task<string> exchange;
            using (var client = await peer.AcceptAsync())
            {
                exchange = runtime.ExchangeTextAsync("peer", "READ", CancellationToken.None);
                await ReadAsync(client.GetStream(), 6);
                byte[] partial = Encoding.UTF8.GetBytes("PARTIAL");
                await client.GetStream().WriteAsync(partial, 0, partial.Length);
            }
            await ExpectAsync<InvalidOperationException>(exchange, "未到终止符");
            Equal(CommunicationState.Faulted, runtime.GetStatus("peer").State, "断线是故障");
            Equal<string>(null, runtime.GetStatus("peer").LastReceived, "不完整帧不得作为真实完整反馈");
        }
        Pass("断线保留不完整帧错误，不冒充完整报文");
    }

    private static async Task PermissionIsRecheckedAsync()
    {
        bool permitted = true;
        using (var peer = new TcpPeer())
        using (var runtime = new CommunicationRuntime(() => permitted ? null : "工程权限已失效"))
        {
            await runtime.ConnectAsync(peer.Configuration(), CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                Task<string> first = runtime.ExchangeTextAsync("peer", "FIRST", CancellationToken.None);
                await ReadAsync(client.GetStream(), 7);
                Task second = runtime.SendTextAsync("peer", "FORBIDDEN", CancellationToken.None);
                permitted = false;
                byte[] reply = Encoding.UTF8.GetBytes("OK\r\n");
                await client.GetStream().WriteAsync(reply, 0, reply.Length);
                Equal("OK", await first, "先前已提交的请求反馈");
                await ExpectAsync<InvalidOperationException>(second, "权限已失效");
                Equal(0, await client.GetStream().ReadAsync(new byte[64], 0, 64), "排队请求实际下发前权限拒绝，未发送数据");
            }
        }
        Pass("排队后实际提交再次核对权限，拒绝时不发报文");
    }

    private static async Task UnsupportedDriverAndMissingSerialAsync()
    {
        using (var runtime = new CommunicationRuntime())
        {
            await ExpectAsync<NotSupportedException>(runtime.ConnectAsync(new CommunicationConnectionConfiguration
            { Id = "custom", Name = "自定义", Transport = "custom", CustomType = "vendor-driver" }, CancellationToken.None), "未登记");
            await ExpectAsync<NotSupportedException>(runtime.ConnectAsync(new CommunicationConnectionConfiguration
            { Id = "server", Name = "Modbus 服务端", Transport = "modbus-tcp", Host = "127.0.0.1", Port = 1502, UnitId = 1, Role = "server" },
                CancellationToken.None), "寄存器映射");
            await ExpectAsync<InvalidOperationException>(runtime.ConnectAsync(new CommunicationConnectionConfiguration
            { Id = "serial", Name = "不存在的串口", Transport = "serial", PortName = "COM65535", BaudRate = 9600,
                DataBits = 8, Parity = "none", StopBits = 1 }, CancellationToken.None), "失败");
            Equal(CommunicationState.Faulted, runtime.GetStatus("serial").State, "串口不存在必须故障");
        }
        Pass("缺失设备驱动、Modbus 服务端点表和串口均明确拒绝");
    }

    internal static async Task<byte[]> ReadAsync(NetworkStream stream, int length)
    {
        var bytes = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int count = await stream.ReadAsync(bytes, offset, length - offset);
            if (count == 0) throw new InvalidOperationException("检查对端提前关闭。");
            offset += count;
        }
        return bytes;
    }

    internal static async Task ExpectAsync<TException>(Task task, string message) where TException : Exception
    {
        try { await task; }
        catch (TException error)
        {
            if (!error.ToString().Contains(message)) throw new InvalidOperationException("错误缺少上下文 " + message, error);
            return;
        }
        throw new InvalidOperationException("预期 " + typeof(TException).Name + "，操作却成功。");
    }

    internal static void Equal<T>(T expected, T actual, string name)
    { if (!Equals(expected, actual)) throw new InvalidOperationException(name + "：期望 " + expected + "，实际 " + actual); }
    internal static void Pass(string name) => Console.WriteLine("PASS: " + name);

    internal sealed class TcpPeer : IDisposable
    {
        private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
        internal int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        internal TcpPeer() { _listener.Start(); }
        internal CommunicationConnectionConfiguration Configuration() => new CommunicationConnectionConfiguration
        { Id = "peer", Name = "真实本地对端", Transport = "tcp-client", Host = "127.0.0.1", Port = Port };
        internal Task<TcpClient> AcceptAsync() => _listener.AcceptTcpClientAsync();
        public void Dispose() => _listener.Stop();
    }
}
