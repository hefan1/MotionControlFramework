using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using MotionControl.Communications;
using MotionControl.EquipmentProjects.Communications;
using MotionControl.EquipmentProjects.Wpf.Communications;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Identity;

// 编译真实 Host 装配 partial，以真实配置文件和身份服务复核绑定；不创建 Host 窗口或控制卡。
// 测试外壳只提供组合文件需要的持有者字段；整机状态门禁用可控原因核对调用，不代表现场状态验证。
namespace MotionControl.Host.Wpf
{
    public partial class App : IDisposable
    {
        private const string MachineId = "Machine01";
        private readonly MachineConfigurationStore _configurationStore;
        private readonly IdentityHolder _mainWindow;
        private readonly Dispatcher _uiDispatcher = Dispatcher.CurrentDispatcher;
        public Dispatcher Dispatcher => _uiDispatcher;
        internal string PreparationBlockReason;
        internal App(MachineConfigurationStore store, LocalIdentityService identity)
        { _configurationStore = store; _mainWindow = new IdentityHolder { IdentityService = identity }; }
        internal CommunicationRuntime CreateRuntime() { CreateCommunicationConfigurationPage(); return _communicationRuntime; }
        private string GetPreparationUpdateBlockedReason() => PreparationBlockReason;
        public void Dispose() => DisposeCommunicationRuntime();
        private sealed class IdentityHolder { internal LocalIdentityService IdentityService; }
        private sealed class CommunicationConfigurationWorkspace : ICommunicationConfigurationWorkspace
        {
            private readonly App _app;
            internal CommunicationConfigurationWorkspace(App app) { _app = app; }
            public MachineCommunicationConfiguration Load() => new MachineCommunicationConfigurationStore(_app._configurationStore).Load(MachineId);
            public Task<MachineCommunicationConfiguration> SaveAsync(MachineCommunicationConfiguration configuration) => throw new NotSupportedException();
            public string GetEditBlockReason() => _app.GetPreparationUpdateBlockedReason();
        }
    }
}

internal static class HostCommunicationChecks
{
    internal static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "MotionCommunicationHostReview-" + Guid.NewGuid().ToString("N"));
        var files = new MachineConfigurationStore(root);
        var identity = new LocalIdentityService(Path.Combine(root, "Identity"));
        identity.BeginLocalAdministratorSession();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var document = new MachineCommunicationConfiguration
            {
                Connections = new List<CommunicationConnectionConfiguration>
                { new CommunicationConnectionConfiguration { Id = "host", Name = "Host 实际端点", Transport = "tcp-client", Host = "127.0.0.1", Port = port } }
            };
            var configuration = new MachineCommunicationConfigurationStore(files);
            configuration.Save("Machine01", document);
            using (var app = new MotionControl.Host.Wpf.App(files, identity))
            {
                CommunicationRuntime runtime = app.CreateRuntime();
                await runtime.ConnectAsync(configuration.Load("Machine01").Connections[0], CancellationToken.None);
                using (var peer = await listener.AcceptTcpClientAsync())
                {
                    app.PreparationBlockReason = "设备未停稳";
                    await ExpectRejectedAsync(runtime.SendTextAsync("host", "BLOCKED", CancellationToken.None), "设备未停稳");
                    app.PreparationBlockReason = null;
                    await runtime.SendTextAsync("host", "LIVE", CancellationToken.None);
                    Equal("LIVE\r\n", Encoding.UTF8.GetString(await ReadAsync(peer.GetStream(), 6)), "Host 状态门禁拒绝时不发送，解除后只发送当前命令");
                    Console.WriteLine("PASS: 真实 Host 装配回调在实际发送前重核设备门禁");

                    document = configuration.Load("Machine01");
                    document.Connections[0].Port = port == 65535 ? port - 1 : port + 1;
                    configuration.Save("Machine01", document);
                    await ExpectRejectedAsync(runtime.SendTextAsync("host", "STALE", CancellationToken.None), "配置已变化");
                    Equal(0, await peer.GetStream().ReadAsync(new byte[16], 0, 16), "保存端点变化后 Host 拒绝并关闭旧实际连接");
                    Console.WriteLine("PASS: 真实 Host 装配读取工程配置并拒绝旧端点会话");
                }
                document = configuration.Load("Machine01");
                document.Connections[0].Port = port;
                configuration.Save("Machine01", document);
                await runtime.ConnectAsync(configuration.Load("Machine01").Connections[0], CancellationToken.None);
                using (var peer = await listener.AcceptTcpClientAsync())
                {
                    Task first = runtime.ExchangeTextAsync("host", "OLD", CancellationToken.None);
                    await ReadAsync(peer.GetStream(), 5);
                    Task queued = runtime.SendTextAsync("host", "QUEUED", CancellationToken.None);
                    // 前后均有 Configure 权限，只有身份会话版本变化，旧排队动作也必须失效。
                    identity.Logout(identity.CurrentSession.Version);
                    identity.BeginLocalAdministratorSession();
                    await ExpectRejectedAsync(first, "失效");
                    await ExpectRejectedAsync(queued, "失效");
                    Equal(0, await peer.GetStream().ReadAsync(new byte[32], 0, 32), "身份变化关闭实际旧连接且不发送排队请求");
                    Equal(CommunicationState.Disconnected, runtime.GetStatus("host").State, "身份变化后必须重新连接");
                    Console.WriteLine("PASS: 真实 Host 身份版本变化使执行和排队会话失效，即使新用户仍有权限");
                }
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task ExpectRejectedAsync(Task task, string context)
    {
        if (await Task.WhenAny(task, Task.Delay(5000)) != task) throw new TimeoutException("Host 通讯拒绝没有收尾。");
        try { await task; }
        catch (InvalidOperationException error) when (error.ToString().Contains(context)) { return; }
        throw new InvalidOperationException("预期 Host 拒绝：" + context);
    }
    private static async Task<byte[]> ReadAsync(NetworkStream stream, int length)
    {
        var bytes = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int count = await stream.ReadAsync(bytes, offset, length - offset);
            if (count == 0) throw new IOException("检查对端提前断开。");
            offset += count;
        }
        return bytes;
    }
    private static void Equal<T>(T expected, T actual, string message)
    { if (!Equals(expected, actual)) throw new InvalidOperationException(message + "；期望 " + expected + "，实际 " + actual); }
}
