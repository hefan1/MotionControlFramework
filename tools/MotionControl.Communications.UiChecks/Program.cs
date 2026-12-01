using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MotionControl.Communications;
using MotionControl.EquipmentProjects.Communications;
using MotionControl.EquipmentProjects.Wpf.Communications;
using Newtonsoft.Json;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        int result = 0;
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try { await CheckResponseAndReloadAsync(); await HostCommunicationChecks.RunAsync(); }
            catch (Exception error) { result = 1; Console.WriteLine("FAIL: " + error); }
            finally { dispatcher.InvokeShutdown(); }
        }));
        Dispatcher.Run();
        return result;
    }

    private static async Task CheckResponseAndReloadAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var connection = new CommunicationConnectionConfiguration
            { Id = "peer", Name = "真实本地对端", Transport = "tcp-client", Host = "127.0.0.1", Port = port };
            var workspace = new Workspace
            {
                Current = new MachineCommunicationConfiguration
                {
                    Connections = new List<CommunicationConnectionConfiguration> { connection },
                    Templates = new List<CommunicationTemplateConfiguration>
                    { new CommunicationTemplateConfiguration { Id = "read", Name = "读取", ConnectionId = "peer", Request = "READ", Response = "不能当实际反馈" } }
                }
            };
            using (var runtime = new CommunicationRuntime())
            {
                // 仅在进程内创建页面控件与 Dispatcher，不创建窗口、不占用桌面。
                var view = new CommunicationConfigurationView(workspace, runtime);
                Invoke(view, "ReadWorkspace");
                var draft = Field<MachineCommunicationConfiguration>(view, "_draft");
                string unchangedConnection = JsonConvert.SerializeObject(draft.Connections[0]);
                Invoke(view, "TryCaptureEditor");
                Equal(unchangedConnection, JsonConvert.SerializeObject(draft.Connections[0]),
                    "未编辑就切换对象不能改写连接的空值或默认参数，否则 Host 会误报已保存配置变化");
                Equal(false, view.HasUnsavedChanges, "只查看和切换对象不应产生修改");
                Console.WriteLine("PASS: 未编辑的连接查看和切换保持已保存快照一致");
                SetField(view, "_selectedConnection", null);
                SetField(view, "_selectedTemplate", draft.Templates[0]);
                Invoke(view, "ShowEditor");
                await runtime.ConnectAsync(draft.Connections[0], CancellationToken.None);
                using (var client = await listener.AcceptTcpClientAsync())
                {
                    Invoke(view, "RefreshRuntimeFeedback");
                    Field<Button>(view, "SendReceiveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    byte[] request = new byte[6];
                    int offset = 0;
                    while (offset < request.Length) offset += await client.GetStream().ReadAsync(request, offset, request.Length - offset);
                    Equal("READ\r\n", Encoding.UTF8.GetString(request), "页面实际模板发送");
                    byte[] response = Encoding.UTF8.GetBytes("ONE\r\nTWO\r\n");
                    await client.GetStream().WriteAsync(response, 0, response.Length);
                    await WaitAsync(() => runtime.GetStatus("peer").PendingFrames == 1 && Field<object>(view, "_communicationOperation") == null);
                    Invoke(view, "RefreshRuntimeFeedback");
                    Equal("TWO", runtime.GetStatus("peer").LastReceived, "后台确实已接收下一帧");
                    Equal("ONE", Field<TextBox>(view, "RuntimeReceivedBox").Text, "页面必须展示本次事务返回的 ONE，不能错指为 TWO");
                    Console.WriteLine("PASS: 页面通过真实 TCP 发送模板，粘包反馈展示本次实际回复，不使用示例");

                    Equal("TWO", await runtime.ReceiveTextAsync("peer", CancellationToken.None), "先处理缓存的第二帧");
                    Field<Button>(view, "SendReceiveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    offset = 0;
                    while (offset < request.Length) offset += await client.GetStream().ReadAsync(request, offset, request.Length - offset);
                    connection.Port = port == 65535 ? port - 1 : port + 1;
                    Invoke(view, "ReadWorkspace");
                    await WaitAsync(() => Field<object>(view, "_communicationOperation") == null);
                    Equal(CommunicationState.Disconnected, runtime.GetStatus("peer").State, "重读新配置必须关闭旧连接");
                    Equal(0, await client.GetStream().ReadAsync(new byte[1], 0, 1), "页面重读实际关闭旧端点");
                    Equal(string.Empty, Field<TextBlock>(view, "RuntimeResultText").Text, "旧异步操作不能把处理中或错误结果留给同 ID 的新配置");
                    Console.WriteLine("PASS: 页面重读同 ID 新配置关闭旧端点，旧异步结果不留在新配置");
                }
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task WaitAsync(Func<bool> completed)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!completed() && DateTime.UtcNow < deadline) await Task.Delay(10);
        if (!completed()) throw new TimeoutException("页面异步操作没有收尾。");
    }
    private static void Invoke(object target, string name) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, null);
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
    private static void SetField(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
    private static void Equal<T>(T expected, T actual, string message)
    { if (!Equals(expected, actual)) throw new InvalidOperationException(message + "；期望 " + expected + "，实际 " + actual); }

    private sealed class Workspace : ICommunicationConfigurationWorkspace
    {
        internal MachineCommunicationConfiguration Current;
        public MachineCommunicationConfiguration Load() => JsonConvert.DeserializeObject<MachineCommunicationConfiguration>(JsonConvert.SerializeObject(Current));
        public Task<MachineCommunicationConfiguration> SaveAsync(MachineCommunicationConfiguration configuration)
            => throw new NotSupportedException("此检查不保存实际工程。");
        public string GetEditBlockReason() => null;
    }
}
