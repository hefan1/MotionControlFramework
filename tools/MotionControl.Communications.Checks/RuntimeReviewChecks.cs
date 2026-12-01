using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Communications;
using MotionControl.EquipmentProjects.Communications;

internal static class RuntimeReviewChecks
{
    internal static async Task RunAsync()
    {
        int failures = 0;
        var checks = new Dictionary<string, Func<Task>>
        {
            { "预先取消的重连保留有效旧会话", PreCancelledConnectPreservesCurrentAsync },
            { "预先取消的发送保留有效连接", PreCancelledSendPreservesCurrentAsync },
            { "主动断开清空失效队列计数", DisconnectInvalidatesQueuedFramesAsync },
            { "Dispose 取消执行和排队事务并释放监听端口", DisposeStopsPendingAndListenerAsync },
            { "同 ID 重连实际切换端点并拒绝旧反馈", ReconnectReplacesEndpointAsync },
            { "配置源变更拒绝旧会话和排队发送", ConfigurationChangeRejectsPendingAsync }
        };
        foreach (var check in checks)
        {
            try { await check.Value(); RuntimeLifecycleChecks.Pass(check.Key); }
            catch (Exception error) { failures++; Console.WriteLine("FAIL REVIEW: " + check.Key + "：" + error.Message); }
        }
        if (failures > 0) throw new InvalidOperationException("通讯复核失败 " + failures + " 项。");
    }

    private static async Task PreCancelledConnectPreservesCurrentAsync()
    {
        using (var peer = new RuntimeLifecycleChecks.TcpPeer())
        using (var runtime = new CommunicationRuntime())
        using (var cancelled = new CancellationTokenSource())
        {
            await runtime.ConnectAsync(peer.Configuration(), CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                cancelled.Cancel();
                await RuntimeLifecycleChecks.ExpectAsync<OperationCanceledException>(
                    runtime.ConnectAsync(peer.Configuration(), cancelled.Token), "");
                RuntimeLifecycleChecks.Equal(CommunicationState.Connected, runtime.GetStatus("peer").State, "未开始的重连不能关闭旧会话");
                await runtime.SendTextAsync("peer", "LIVE", CancellationToken.None);
                RuntimeLifecycleChecks.Equal("LIVE\r\n", Encoding.UTF8.GetString(await RuntimeLifecycleChecks.ReadAsync(client.GetStream(), 6)), "旧连接仍实际可用");
            }
        }
    }

    private static async Task PreCancelledSendPreservesCurrentAsync()
    {
        using (var peer = new RuntimeLifecycleChecks.TcpPeer())
        using (var runtime = new CommunicationRuntime())
        using (var cancelled = new CancellationTokenSource())
        {
            await runtime.ConnectAsync(peer.Configuration(), CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                cancelled.Cancel();
                await RuntimeLifecycleChecks.ExpectAsync<OperationCanceledException>(
                    runtime.SendTextAsync("peer", "CANCELLED", cancelled.Token), "");
                RuntimeLifecycleChecks.Equal(CommunicationState.Connected, runtime.GetStatus("peer").State, "未开始的发送不能关闭有效连接");
                await runtime.SendTextAsync("peer", "LIVE", CancellationToken.None);
                RuntimeLifecycleChecks.Equal("LIVE\r\n", Encoding.UTF8.GetString(await RuntimeLifecycleChecks.ReadAsync(client.GetStream(), 6)), "只发送未取消内容");
            }
        }
    }

    private static async Task DisconnectInvalidatesQueuedFramesAsync()
    {
        using (var peer = new RuntimeLifecycleChecks.TcpPeer())
        using (var runtime = new CommunicationRuntime())
        {
            await runtime.ConnectAsync(peer.Configuration(), CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                byte[] response = Encoding.UTF8.GetBytes("ONE\r\nTWO\r\n");
                await client.GetStream().WriteAsync(response, 0, response.Length);
                for (int count = 0; count < 100 && runtime.GetStatus("peer").PendingFrames != 2; count++) await Task.Delay(10);
                RuntimeLifecycleChecks.Equal(2, runtime.GetStatus("peer").PendingFrames, "断开前实际排入两条报文");
                runtime.Disconnect("peer");
                RuntimeLifecycleChecks.Equal(0, runtime.GetStatus("peer").PendingFrames, "断开后旧会话报文不再显示可接收");
                RuntimeLifecycleChecks.Equal("TWO", runtime.GetStatus("peer").LastReceived, "保留最近真实接收证据");
                RuntimeLifecycleChecks.Equal(0, await client.GetStream().ReadAsync(new byte[1], 0, 1), "实际关闭对端");
            }
        }
    }

    private static async Task DisposeStopsPendingAndListenerAsync()
    {
        using (var peer = new RuntimeLifecycleChecks.TcpPeer())
        using (var runtime = new CommunicationRuntime())
        {
            await runtime.ConnectAsync(peer.Configuration(), CancellationToken.None);
            using (var client = await peer.AcceptAsync())
            {
                Task first = runtime.ExchangeTextAsync("peer", "WAIT", CancellationToken.None);
                await RuntimeLifecycleChecks.ReadAsync(client.GetStream(), 6);
                Task queued = runtime.SendTextAsync("peer", "QUEUED", CancellationToken.None);
                runtime.Dispose();
                await BoundedAsync(RuntimeLifecycleChecks.ExpectAsync<InvalidOperationException>(first, "失效"));
                await BoundedAsync(RuntimeLifecycleChecks.ExpectAsync<InvalidOperationException>(queued, "失效"));
                RuntimeLifecycleChecks.Equal(0, await client.GetStream().ReadAsync(new byte[64], 0, 64), "Dispose 后排队请求没有下发");
                runtime.Dispose();
            }
        }
        int port;
        using (var reservation = new RuntimeLifecycleChecks.TcpPeer()) port = reservation.Port;
        using (var runtime = new CommunicationRuntime())
        {
            await runtime.ConnectAsync(new CommunicationConnectionConfiguration
            { Id = "server", Name = "监听", Transport = "tcp-server", Host = "127.0.0.1", Port = port }, CancellationToken.None);
            runtime.Dispose();
            var listener = new TcpListener(IPAddress.Loopback, port);
            try { listener.Start(); }
            finally { listener.Stop(); }
        }
    }

    private static async Task ReconnectReplacesEndpointAsync()
    {
        using (var oldPeer = new RuntimeLifecycleChecks.TcpPeer())
        using (var newPeer = new RuntimeLifecycleChecks.TcpPeer())
        using (var runtime = new CommunicationRuntime())
        {
            await runtime.ConnectAsync(oldPeer.Configuration(), CancellationToken.None);
            using (var oldClient = await oldPeer.AcceptAsync())
            {
                Task oldRequest = runtime.ExchangeTextAsync("peer", "OLD", CancellationToken.None);
                await RuntimeLifecycleChecks.ReadAsync(oldClient.GetStream(), 5);
                await runtime.ConnectAsync(newPeer.Configuration(), CancellationToken.None);
                await BoundedAsync(RuntimeLifecycleChecks.ExpectAsync<InvalidOperationException>(oldRequest, "失效"));
                RuntimeLifecycleChecks.Equal(0, await oldClient.GetStream().ReadAsync(new byte[1], 0, 1), "替换会话关闭旧端点");
                using (var newClient = await newPeer.AcceptAsync())
                {
                    Task<string> request = runtime.ExchangeTextAsync("peer", "NEW", CancellationToken.None);
                    await RuntimeLifecycleChecks.ReadAsync(newClient.GetStream(), 5);
                    byte[] response = Encoding.UTF8.GetBytes("NEW-PEER\r\n");
                    await newClient.GetStream().WriteAsync(response, 0, response.Length);
                    RuntimeLifecycleChecks.Equal("NEW-PEER", await request, "只返回新端点反馈");
                }
            }
        }
    }

    private static async Task ConfigurationChangeRejectsPendingAsync()
    {
        using (var peer = new RuntimeLifecycleChecks.TcpPeer())
        {
            int currentPort = peer.Port;
            using (var runtime = new CommunicationRuntime(null, connection =>
                connection.Port == currentPort ? null : "已保存通讯配置已变化，请重新读取并连接。"))
            {
                await runtime.ConnectAsync(peer.Configuration(), CancellationToken.None);
                using (var client = await peer.AcceptAsync())
                {
                    Task first = runtime.ExchangeTextAsync("peer", "OLD", CancellationToken.None);
                    await RuntimeLifecycleChecks.ReadAsync(client.GetStream(), 5);
                    Task queued = runtime.SendTextAsync("peer", "FORBIDDEN", CancellationToken.None);
                    currentPort = peer.Port == 65535 ? peer.Port - 1 : peer.Port + 1;
                    byte[] response = Encoding.UTF8.GetBytes("STALE\r\n");
                    await client.GetStream().WriteAsync(response, 0, response.Length);
                    await RuntimeLifecycleChecks.ExpectAsync<InvalidOperationException>(first, "配置已变化");
                    await RuntimeLifecycleChecks.ExpectAsync<InvalidOperationException>(queued, "配置已变化");
                    RuntimeLifecycleChecks.Equal(0, await client.GetStream().ReadAsync(new byte[64], 0, 64), "配置变更后排队请求不得发往旧端点");
                }
            }
        }
    }

    private static async Task BoundedAsync(Task task)
    {
        if (await Task.WhenAny(task, Task.Delay(3000)) != task) throw new TimeoutException("通讯检查等待收尾超时。");
        await task;
    }
}
