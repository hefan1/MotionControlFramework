using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.EquipmentProjects.Communications;

namespace MotionControl.Communications
{
    /// <summary>拥有一个物理连接及接收循环；连接代次由外层运行时核对。</summary>
    internal sealed class CommunicationSession
    {
        private const int MaximumFrameBytes = 65536;
        private readonly object _sync = new object();
        private readonly Queue<byte[]> _frames = new Queue<byte[]>();
        private readonly SemaphoreSlim _available = new SemaphoreSlim(0);
        private readonly Encoding _encoding;
        private readonly byte[] _terminator;
        private readonly Action _beforeWrite;
        private TcpClient _client;
        private TcpListener _listener;
        private SerialPort _serial;
        private Stream _stream;
        private CommunicationState _state = CommunicationState.Connecting;
        private string _detail = "正在连接";
        private string _lastSent;
        private string _lastReceived;
        private string _lastReadReceived;
        private byte[] _pendingReadReceipt;
        private Exception _readError;
        private bool _stopped;
        private ushort _transaction;
        private long _lastActivityTicks = Stopwatch.GetTimestamp();

        internal CommunicationConnectionConfiguration Configuration { get; }
        internal SemaphoreSlim Commands { get; } = new SemaphoreSlim(1, 1);
        internal CancellationTokenSource Lifetime { get; } = new CancellationTokenSource();

        internal CommunicationSession(CommunicationConnectionConfiguration configuration, Action beforeWrite)
        {
            Configuration = configuration;
            _beforeWrite = beforeWrite;
            _encoding = Encoding.GetEncoding(configuration.TextEncoding, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            _terminator = _encoding.GetBytes(configuration.TextTerminator);
        }

        internal async Task OpenAsync(CancellationToken token)
        {
            if (Configuration.Transport == "tcp-server")
            {
                IPAddress address;
                if (Configuration.Host == "localhost") address = IPAddress.Loopback;
                else if (!IPAddress.TryParse(Configuration.Host, out address))
                    throw new InvalidOperationException("TCP 监听地址须为本机 IP 或 localhost。");
                var listener = new TcpListener(address, Configuration.Port.Value);
                lock (_sync) { token.ThrowIfCancellationRequested(); _listener = listener; listener.Start(1); _state = CommunicationState.Listening; _detail = "正在监听，等待外部对端连接"; }
                _ = AcceptPeerAsync(listener);
                return;
            }
            if (Configuration.Transport == "tcp-client" || Configuration.Transport == "modbus-tcp")
            {
                var client = new TcpClient { NoDelay = true };
                lock (_sync) { token.ThrowIfCancellationRequested(); _client = client; }
                await AwaitOpenAsync(client.ConnectAsync(Configuration.Host, Configuration.Port.Value), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                StartReader(client.GetStream(), "已连接 " + Configuration.Host + ":" + Configuration.Port);
                return;
            }
            Parity parity = Configuration.Parity == "even" ? Parity.Even : Configuration.Parity == "odd" ? Parity.Odd : Parity.None;
            var serial = new SerialPort(Configuration.PortName, Configuration.BaudRate.Value, parity,
                Configuration.DataBits.Value, Configuration.StopBits == 2 ? StopBits.Two : StopBits.One)
            {
                ReadTimeout = SerialPort.InfiniteTimeout, WriteTimeout = Configuration.TimeoutMilliseconds
            };
            lock (_sync) { token.ThrowIfCancellationRequested(); _serial = serial; }
            await AwaitOpenAsync(Task.Run(() => serial.Open(), token), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            StartReader(serial.BaseStream, "已打开串口 " + Configuration.PortName);
        }

        private async Task AwaitOpenAsync(Task opening, CancellationToken token)
        {
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetResult(true)))
            {
                if (await Task.WhenAny(opening, cancelled.Task).ConfigureAwait(false) != opening)
                {
                    // DNS 或串口驱动可能晚于取消返回。资源已由 Stop 关闭，记录迟到异常而不接纳旧连接。
                    _ = opening.ContinueWith(task => Trace.TraceInformation("连接 " + Configuration.Name
                        + " 的旧打开操作结束：" + task.Exception.GetBaseException().Message),
                        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                    token.ThrowIfCancellationRequested();
                }
                await opening.ConfigureAwait(false);
            }
        }

        private async Task AcceptPeerAsync(TcpListener listener)
        {
            try
            {
                TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                lock (_sync)
                {
                    if (_stopped) { client.Close(); return; }
                    _client = client;
                    client.NoDelay = true;
                    listener.Stop();
                    _listener = null;
                }
                StartReader(client.GetStream(), "已连接对端 " + client.Client.RemoteEndPoint);
            }
            catch (Exception error)
            {
                if (!Lifetime.IsCancellationRequested) Fail("监听失败：" + error.Message);
            }
        }

        private void StartReader(Stream stream, string detail)
        {
            lock (_sync)
            {
                if (_stopped) { stream.Dispose(); return; }
                _stream = stream;
                _state = CommunicationState.Connected;
                _detail = detail;
            }
            _ = Task.Run(() => ReadLoop(stream));
        }

        private void ReadLoop(Stream stream)
        {
            try
            {
                if (Configuration.Transport == "modbus-tcp") ReadModbusTcp(stream);
                else if (Configuration.Transport == "modbus-rtu") ReadModbusRtu(stream);
                else ReadText(stream);
            }
            catch (Exception error)
            {
                if (!Lifetime.IsCancellationRequested) Fail("接收结束：" + error.Message);
            }
        }

        private void ReadText(Stream stream)
        {
            var pending = new List<byte>();
            var buffer = new byte[4096];
            while (!Lifetime.IsCancellationRequested)
            {
                int count = stream.Read(buffer, 0, buffer.Length);
                if (count == 0) throw new EndOfStreamException(pending.Count == 0
                    ? "对端已断开。" : "对端断开，尚有 " + pending.Count + " 字节未到终止符，未作为完整报文。");
                for (int index = 0; index < count; index++)
                {
                    pending.Add(buffer[index]);
                    if (pending.Count > MaximumFrameBytes) throw new InvalidDataException("文本报文超过 65536 字节，未收到终止符。");
                    if (pending.Count < _terminator.Length) continue;
                    bool terminated = true;
                    for (int offset = 0; offset < _terminator.Length; offset++)
                        if (pending[pending.Count - _terminator.Length + offset] != _terminator[offset]) terminated = false;
                    if (!terminated) continue;
                    Deliver(pending.Take(pending.Count - _terminator.Length).ToArray());
                    pending.Clear();
                }
            }
        }

        private void ReadModbusTcp(Stream stream)
        {
            while (!Lifetime.IsCancellationRequested)
            {
                byte[] header = ReadExactly(stream, 6);
                int length = header[4] * 256 + header[5];
                if (header[2] != 0 || header[3] != 0 || length < 3 || length > 254)
                    throw new InvalidDataException("Modbus TCP MBAP 协议号或长度无效。");
                Deliver(header.Concat(ReadExactly(stream, length)).ToArray());
            }
        }

        private void ReadModbusRtu(Stream stream)
        {
            while (!Lifetime.IsCancellationRequested)
            {
                byte[] header = ReadExactly(stream, 3);
                int length;
                if ((header[1] & 0x80) != 0) length = 5;
                else if (header[1] >= 1 && header[1] <= 4) length = 5 + header[2];
                else if (header[1] == 5 || header[1] == 6 || header[1] == 15 || header[1] == 16) length = 8;
                else throw new InvalidDataException("Modbus RTU 返回不支持的功能码：" + header[1]);
                if (length > 256) throw new InvalidDataException("Modbus RTU 报文过长。");
                Deliver(header.Concat(ReadExactly(stream, length - header.Length)).ToArray());
            }
        }

        private byte[] ReadExactly(Stream stream, int count)
        {
            var buffer = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int received = stream.Read(buffer, offset, count - offset);
                if (received == 0) throw new EndOfStreamException(offset == 0 ? "对端已断开。" : "对端已断开，Modbus 帧尚未完整。");
                if (Configuration.Transport == "modbus-rtu") Interlocked.Exchange(ref _lastActivityTicks, Stopwatch.GetTimestamp());
                offset += received;
            }
            return buffer;
        }

        private void Deliver(byte[] frame)
        {
            lock (_sync)
            {
                if (_stopped) return;
                if (_frames.Count >= 256) throw new InvalidDataException("未读取报文超过 256 条，接收已关闭；请处理对端发送速率。");
                _lastReceived = IsModbus ? BitConverter.ToString(frame).Replace("-", " ") : DecodeText(frame);
                _frames.Enqueue(frame);
                _available.Release();
            }
        }

        internal async Task<byte[]> ReceiveAsync(CancellationToken token)
        {
            while (true)
            {
                await _available.WaitAsync(token).ConfigureAwait(false);
                lock (_sync)
                {
                    if (_frames.Count > 0)
                    {
                        _pendingReadReceipt = _frames.Dequeue();
                        return _pendingReadReceipt;
                    }
                    if (_readError != null) throw new IOException(_readError.Message, _readError);
                }
            }
        }

        internal async Task SendTextAsync(string text, CancellationToken token)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 16384)
                throw new InvalidOperationException("发送文本不能为空且最多 16384 字符。");
            string frame = text.EndsWith(Configuration.TextTerminator, StringComparison.Ordinal) ? text : text + Configuration.TextTerminator;
            await WriteAsync(_encoding.GetBytes(frame), token).ConfigureAwait(false);
        }

        internal async Task WriteAsync(byte[] bytes, CancellationToken token)
        {
            if (Configuration.Transport == "modbus-rtu") await WaitForRtuSilenceAsync(token).ConfigureAwait(false);
            // 排队及 RTU 静默等待结束后，在触碰传输层前核对最新权限和设备状态。
            _beforeWrite();
            Stream stream;
            lock (_sync) { RequireConnected(); stream = _stream; }
            token.ThrowIfCancellationRequested();
            await stream.WriteAsync(bytes, 0, bytes.Length, token).ConfigureAwait(false);
            if (Configuration.Transport == "modbus-rtu") Interlocked.Exchange(ref _lastActivityTicks, Stopwatch.GetTimestamp());
            lock (_sync) _lastSent = IsModbus ? BitConverter.ToString(bytes).Replace("-", " ") : _encoding.GetString(bytes);
        }

        private async Task WaitForRtuSilenceAsync(CancellationToken token)
        {
            // 主站发送前至少等待 3.5 字符间隔；高波特率采用规范建议的 1.75ms，
            // 向上取整为毫秒。Windows 调度和物理 RS-485 方向切换仍须现场核验。
            int bitsPerCharacter = 1 + Configuration.DataBits.Value + Configuration.StopBits.Value
                + (Configuration.Parity == "none" ? 0 : 1);
            double requiredMilliseconds = Configuration.BaudRate.Value > 19200
                ? 1.75 : 3500.0 * bitsPerCharacter / Configuration.BaudRate.Value;
            while (true)
            {
                long lastActivity = Interlocked.Read(ref _lastActivityTicks);
                double elapsed = (Stopwatch.GetTimestamp() - lastActivity) * 1000.0 / Stopwatch.Frequency;
                if (elapsed >= requiredMilliseconds) return;
                await Task.Delay((int)Math.Ceiling(requiredMilliseconds - elapsed), token).ConfigureAwait(false);
            }
        }

        internal string DecodeText(byte[] bytes) => _encoding.GetString(bytes);
        internal void ConfirmReadReceipt()
        {
            lock (_sync)
            {
                if (_pendingReadReceipt == null) return;
                _lastReadReceived = IsModbus ? BitConverter.ToString(_pendingReadReceipt).Replace("-", " ") : DecodeText(_pendingReadReceipt);
                _pendingReadReceipt = null;
            }
        }
        private bool IsModbus => Configuration.Transport == "modbus-tcp" || Configuration.Transport == "modbus-rtu";
        internal void RequireText() { if (IsModbus) throw new InvalidOperationException("Modbus 连接须使用结构化读写入口，不能发送文本模板。"); }
        internal void RequireModbus() { if (!IsModbus) throw new InvalidOperationException("当前连接不是 Modbus 客户端。"); }
        internal void RequireNoPendingFrames()
        {
            lock (_sync)
                if (_frames.Count > 0) throw new InvalidOperationException(IsModbus
                    ? "连接存在请求之外的 Modbus 报文，不能作为新请求反馈，请重新连接。"
                    : "连接存在未读取报文，请先接收；不把先前报文当作新请求的回复。");
        }
        internal void RequireConnected()
        {
            lock (_sync)
                if (_state != CommunicationState.Connected || _stopped)
                    throw new InvalidOperationException("当前连接不可收发：" + _detail);
        }
        internal void RequireReceivable()
        {
            lock (_sync) { if (_frames.Count > 0 && !_stopped) return; }
            RequireConnected();
        }
        internal ushort NextTransaction() { _transaction++; return _transaction; }
        internal CommunicationStatus GetStatus()
        { lock (_sync) return new CommunicationStatus(Configuration.Id, _state, _detail, _lastSent, _lastReceived, _frames.Count, _lastReadReceived); }

        internal void Stop(string reason)
        {
            lock (_sync)
            {
                if (_stopped) return;
                _stopped = true;
                _state = CommunicationState.Disconnected;
                _detail = reason;
                _frames.Clear();
            }
            Lifetime.Cancel();
            CloseResources();
        }

        internal void Fail(string reason)
        {
            lock (_sync)
            {
                if (_stopped) return;
                _state = CommunicationState.Faulted;
                _detail = reason;
                _readError = new IOException(reason);
                _available.Release();
            }
            CloseResources();
        }

        private void CloseResources()
        {
            lock (_sync)
            {
                try { _listener?.Stop(); _client?.Close(); _serial?.Dispose(); }
                catch (Exception error) { _detail += " 关闭端口失败：" + error.Message; }
                _listener = null;
                _client = null;
                _serial = null;
            }
        }
    }
}
