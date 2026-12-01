using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.EquipmentProjects.Communications;
using Newtonsoft.Json;

namespace MotionControl.Communications
{
    /// <summary>
    /// 设备工程通讯的连接与收发入口。每个连接串行执行事务，执行前再次核对权限。
    /// 超时或取消使原会话失效；不能把迟到回复作为下一条指令的反馈。
    /// </summary>
    public sealed class CommunicationRuntime : IDisposable
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, CommunicationSession> _sessions =
            new Dictionary<string, CommunicationSession>(StringComparer.OrdinalIgnoreCase);
        private readonly Func<string> _getBlockReason;
        private readonly Func<CommunicationConnectionConfiguration, string> _getConfigurationBlockReason;
        private bool _disposed;

        public CommunicationRuntime(Func<string> getBlockReason = null,
            Func<CommunicationConnectionConfiguration, string> getConfigurationBlockReason = null)
        { _getBlockReason = getBlockReason; _getConfigurationBlockReason = getConfigurationBlockReason; }

        /// <summary>页面可展示当前阻止原因；执行入口仍会在实际提交前重新调用。</summary>
        public string GetOperationBlockReason()
        {
            lock (_sync) { if (_disposed) return "通讯运行时已经关闭。"; }
            return _getBlockReason?.Invoke();
        }

        /// <summary>返回真实已知状态；不存在的连接按未连接处理，不依据参数猜测联机。</summary>
        public CommunicationStatus GetStatus(string connectionId)
        {
            lock (_sync)
                return connectionId != null && _sessions.TryGetValue(connectionId, out var session)
                    ? session.GetStatus() : new CommunicationStatus(connectionId, CommunicationState.Disconnected, "未连接", null, null);
        }

        /// <summary>TCP 服务端进入监听即返回，实际收到对端连接后才显示已连接；一次只受理一个对端。</summary>
        public async Task ConnectAsync(CommunicationConnectionConfiguration configuration, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureAllowed();
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));
            var snapshot = JsonConvert.DeserializeObject<CommunicationConnectionConfiguration>(JsonConvert.SerializeObject(configuration));
            // 工程保存入口负责本地对端引用的完整性。单连接运行时既不自动打开对端，也不冒充对端。
            string localPeerId = snapshot.LocalPeerId;
            snapshot.LocalPeerId = null;
            var issues = MachineCommunicationConfigurationValidator.Validate(new MachineCommunicationConfiguration
            {
                Connections = new List<CommunicationConnectionConfiguration> { snapshot }
            });
            snapshot.LocalPeerId = localPeerId;
            if (issues.Count > 0) throw new InvalidOperationException(string.Join("；", issues));
            string unsupported = GetUnsupportedReason(snapshot);
            if (unsupported != null) throw new NotSupportedException(unsupported);
            EnsureConfigurationCurrent(snapshot);
            CommunicationSession session = null;
            session = new CommunicationSession(snapshot, () => EnsureSessionAllowed(session));
            lock (_sync)
            {
                EnsureNotDisposed();
                cancellationToken.ThrowIfCancellationRequested();
                if (_sessions.TryGetValue(snapshot.Id, out var previous)) previous.Stop("已由新的连接会话替代。");
                _sessions[snapshot.Id] = session;
            }
            await RunWithTimeoutAsync(session, async token =>
            {
                EnsureSessionAllowed(session);
                await session.OpenAsync(token).ConfigureAwait(false);
                EnsureCurrent(session);
                EnsureConfigurationCurrent(session.Configuration);
                return true;
            }, cancellationToken, "连接").ConfigureAwait(false);
        }

        /// <summary>停止不受启动权限门禁阻挡；关闭端口并取消旧会话的排队请求。</summary>
        public void Disconnect(string connectionId)
        {
            lock (_sync)
                if (connectionId != null && _sessions.TryGetValue(connectionId, out var session))
                    session.Stop("已断开。");
        }

        /// <summary>切换工程、保存连接参数、退出 Host 时调用，旧异步反馈不再被接纳。</summary>
        public void InvalidateAll(string reason)
        {
            lock (_sync)
            {
                foreach (var session in _sessions.Values) session.Stop(reason ?? "通讯会话已失效。");
                _sessions.Clear();
            }
        }

        /// <summary>按原文发送模板并接收一个完整报文；回复示例不参与执行，不替换变量。</summary>
        public Task<string> ExchangeTextAsync(string connectionId, string request, CancellationToken cancellationToken)
            => ExecuteAsync(connectionId, async (session, token) =>
            {
                session.RequireText();
                session.RequireNoPendingFrames();
                await session.SendTextAsync(request, token).ConfigureAwait(false);
                return session.DecodeText(await session.ReceiveAsync(token).ConfigureAwait(false));
            }, cancellationToken, "发送并接收");

        /// <summary>只发送完整文本帧；成功仅表示写入传输层，不表示外部设备已经执行。</summary>
        public Task SendTextAsync(string connectionId, string request, CancellationToken cancellationToken)
            => ExecuteAsync(connectionId, async (session, token) =>
            {
                session.RequireText();
                await session.SendTextAsync(request, token).ConfigureAwait(false);
                return true;
            }, cancellationToken, "发送");

        public Task<string> ReceiveTextAsync(string connectionId, CancellationToken cancellationToken)
            => ExecuteAsync(connectionId, async (session, token) =>
            {
                session.RequireText();
                return session.DecodeText(await session.ReceiveAsync(token).ConfigureAwait(false));
            }, cancellationToken, "接收", false);

        /// <summary>标准 Modbus 客户端事务，地址为从零开始的协议地址，数据为位值或 16 位寄存器。</summary>
        public Task<ModbusResult> ExecuteModbusAsync(string connectionId, ModbusCommand command, CancellationToken cancellationToken)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            command = new ModbusCommand { FunctionCode = command.FunctionCode, Address = command.Address,
                Quantity = command.Quantity, Values = command.Values == null ? null : (ushort[])command.Values.Clone() };
            byte[] pdu = ModbusProtocol.BuildRequest(command);
            return ExecuteAsync(connectionId, async (session, token) =>
            {
                session.RequireModbus();
                session.RequireNoPendingFrames();
                ushort transaction = session.NextTransaction();
                byte[] request = ModbusProtocol.WrapRequest(session.Configuration, transaction, pdu);
                await session.WriteAsync(request, token).ConfigureAwait(false);
                byte[] response = await session.ReceiveAsync(token).ConfigureAwait(false);
                return ModbusProtocol.ParseResponse(session.Configuration, transaction, command, pdu, response);
            }, cancellationToken, "Modbus 事务");
        }

        private async Task<T> ExecuteAsync<T>(string id, Func<CommunicationSession, CancellationToken, Task<T>> action,
            CancellationToken cancellationToken, string operation, bool requiresConnected = true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureAllowed();
            CommunicationSession session;
            lock (_sync)
            {
                EnsureNotDisposed();
                if (id == null || !_sessions.TryGetValue(id, out session))
                    throw new InvalidOperationException("通讯连接 " + id + " 尚未连接。");
            }
            return await RunWithTimeoutAsync(session, async token =>
            {
                await session.Commands.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    EnsureSessionAllowed(session);
                    if (requiresConnected) session.RequireConnected();
                    else session.RequireReceivable();
                    T result = await action(session, token).ConfigureAwait(false);
                    EnsureCurrent(session);
                    EnsureConfigurationCurrent(session.Configuration);
                    session.ConfirmReadReceipt();
                    return result;
                }
                finally { session.Commands.Release(); }
            }, cancellationToken, operation).ConfigureAwait(false);
        }

        private async Task<T> RunWithTimeoutAsync<T>(CommunicationSession session,
            Func<CancellationToken, Task<T>> action, CancellationToken callerToken, string operation)
        {
            using (var timeout = new CancellationTokenSource(session.Configuration.TimeoutMilliseconds))
            using (var combined = CancellationTokenSource.CreateLinkedTokenSource(callerToken, timeout.Token, session.Lifetime.Token))
            using (combined.Token.Register(() => session.Stop(callerToken.IsCancellationRequested
                ? operation + "已取消；请重新连接。" : timeout.IsCancellationRequested
                ? operation + "超时；请重新连接。" : "原通讯会话已失效。")))
            {
                try
                {
                    combined.Token.ThrowIfCancellationRequested();
                    T result = await action(combined.Token).ConfigureAwait(false);
                    combined.Token.ThrowIfCancellationRequested();
                    return result;
                }
                catch (Exception error)
                {
                    if (callerToken.IsCancellationRequested)
                    {
                        session.Stop(operation + "已取消；请重新连接。");
                        throw new OperationCanceledException("连接 " + session.Configuration.Name + "：" + operation + "已取消，原会话已关闭。", error, callerToken);
                    }
                    if (timeout.IsCancellationRequested)
                    {
                        session.Stop(operation + "超时；请重新连接。");
                        throw new TimeoutException("连接 " + session.Configuration.Name + "：" + operation + "超时，超过 "
                            + session.Configuration.TimeoutMilliseconds + " 毫秒，原会话已关闭。", error);
                    }
                    if (session.Lifetime.IsCancellationRequested)
                        throw new InvalidOperationException("连接 " + session.Configuration.Name + "：原会话已失效，请重新连接。", error);
                    session.Fail(operation + "失败：" + error.Message);
                    throw new InvalidOperationException("连接 " + session.Configuration.Name + " [" + session.Configuration.Id
                        + "] " + operation + "失败：" + error.Message, error);
                }
            }
        }

        private void EnsureAllowed()
        {
            string issue = GetOperationBlockReason();
            if (!string.IsNullOrWhiteSpace(issue)) throw new InvalidOperationException(issue);
        }

        private void EnsureConfigurationCurrent(CommunicationConnectionConfiguration configuration)
        {
            string issue = _getConfigurationBlockReason?.Invoke(configuration);
            if (!string.IsNullOrWhiteSpace(issue)) throw new InvalidOperationException(issue);
        }

        private void EnsureSessionAllowed(CommunicationSession session)
        {
            EnsureCurrent(session);
            EnsureAllowed();
            EnsureConfigurationCurrent(session.Configuration);
            EnsureCurrent(session);
        }

        private void EnsureCurrent(CommunicationSession session)
        {
            lock (_sync)
            {
                EnsureNotDisposed();
                if (!_sessions.TryGetValue(session.Configuration.Id, out var current) || !ReferenceEquals(current, session)
                    || session.Lifetime.IsCancellationRequested)
                    throw new InvalidOperationException("原通讯会话已失效，请重新连接。");
            }
        }

        public static string GetUnsupportedReason(CommunicationConnectionConfiguration configuration)
        {
            if (configuration == null) return "没有选择通讯连接。";
            if ((configuration.Transport == "modbus-tcp" || configuration.Transport == "modbus-rtu") && configuration.Role != "client")
                return "当前 Modbus 运行时支持客户端读写；服务端尚未配置寄存器映射，不能启动。";
            switch (configuration.Transport)
            {
                case "tcp-client": case "tcp-server": case "serial": case "modbus-tcp": case "modbus-rtu": return null;
                case "custom": return "自定义通讯类型 " + configuration.CustomType + " 未登记设备协议驱动，不能建立连接。";
                case "file-transfer": return "文件传输未登记传输协议与驱动，不能建立连接。";
                case "simulation": return "本地测试类型没有实际通讯驱动；请使用 TCP 连接真实本地对端。";
                default: return "通讯类型不支持：" + configuration.Transport;
            }
        }

        private void EnsureNotDisposed() { if (_disposed) throw new ObjectDisposedException(nameof(CommunicationRuntime)); }
        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                InvalidateAll("通讯运行时已关闭。");
                _disposed = true;
            }
        }
    }
}
