using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using MotionControl.Communications;
using MotionControl.EquipmentProjects.Communications;

namespace MotionControl.EquipmentProjects.Wpf.Communications
{
    public partial class CommunicationConfigurationView
    {
        private readonly CommunicationRuntime _communicationRuntime;
        private DispatcherTimer _runtimeFeedbackTimer;
        private CancellationTokenSource _communicationOperation;
        private string _feedbackConnectionId;
        private long _configurationReadVersion;

        private void InitializeRuntimeFeedback()
        {
            _runtimeFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _runtimeFeedbackTimer.Tick += (_, __) => RefreshRuntimeFeedback();
            Loaded += (_, __) => _runtimeFeedbackTimer.Start();
            Unloaded += (_, __) =>
            {
                _runtimeFeedbackTimer.Stop();
                _communicationOperation?.Cancel();
            };
        }

        private CommunicationConnectionConfiguration GetRuntimeOwner()
        {
            string id = _selectedConnection?.Id ?? _selectedTemplate?.ConnectionId;
            return _draft?.Connections.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        private void RefreshRuntimeFeedback()
        {
            if (CommunicationRuntimePanel == null) return;
            var owner = GetRuntimeOwner();
            CommunicationRuntimePanel.Visibility = owner == null ? Visibility.Collapsed : Visibility.Visible;
            if (owner == null) return;
            if (!string.Equals(_feedbackConnectionId, owner.Id, StringComparison.OrdinalIgnoreCase))
            {
                _feedbackConnectionId = owner.Id;
                RuntimeResultText.Text = string.Empty;
            }
            bool modbus = owner.Transport == "modbus-tcp" || owner.Transport == "modbus-rtu";
            bool busy = _communicationOperation != null;
            string issue = _communicationRuntime == null ? "Host 没有绑定通讯运行时。"
                : _dirty ? "请先保存通讯配置，再连接和收发。"
                : _saving ? "正在保存通讯参数。"
                : CommunicationRuntime.GetUnsupportedReason(owner) ?? ReadRuntimeBlockReason();
            CommunicationStatus status = _communicationRuntime?.GetStatus(owner.Id);
            bool available = issue == null && !busy;
            bool connected = status?.State == CommunicationState.Connected;
            string state = status?.State == CommunicationState.Connected ? "已连接"
                : status?.State == CommunicationState.Listening ? "正在监听"
                : status?.State == CommunicationState.Connecting ? "正在连接"
                : status?.State == CommunicationState.Faulted ? "连接故障" : "未连接";
            RuntimeStatusText.Text = owner.Name + " · " + state + "；" + (issue ?? status?.Detail)
                + (status?.PendingFrames > 0 ? "；待接收 " + status.PendingFrames + " 条" : "");
            RuntimeStatusText.Foreground = status?.State == CommunicationState.Faulted
                ? new SolidColorBrush(Color.FromRgb(166, 62, 62)) : new SolidColorBrush(Color.FromRgb(64, 83, 106));
            ConnectButton.IsEnabled = available && !connected && status?.State != CommunicationState.Listening;
            ConnectButton.ToolTip = issue ?? "打开当前已保存连接；TCP 服务端会等待对端接入";
            DisconnectButton.IsEnabled = _communicationRuntime != null
                && (connected || busy || status?.State == CommunicationState.Listening || status?.State == CommunicationState.Connecting);
            SendReceiveButton.Visibility = SendOnlyButton.Visibility = !modbus && _selectedTemplate != null
                ? Visibility.Visible : Visibility.Collapsed;
            SendReceiveButton.IsEnabled = SendOnlyButton.IsEnabled = available && connected;
            SendReceiveButton.ToolTip = SendOnlyButton.ToolTip = issue ?? (connected ? "发送当前已保存模板" : "请先连接所属通讯对象");
            ReceiveButton.Visibility = modbus ? Visibility.Collapsed : Visibility.Visible;
            ReceiveButton.IsEnabled = available && (connected || status?.PendingFrames > 0);
            ReceiveButton.ToolTip = issue ?? (connected ? "接收一条完整报文" : "请先连接通讯对象");
            CancelCommunicationButton.IsEnabled = busy;
            ModbusOperationFields.Visibility = modbus ? Visibility.Visible : Visibility.Collapsed;
            ExecuteModbusButton.IsEnabled = available && connected;
            ExecuteModbusButton.ToolTip = issue ?? (connected ? "按当前地址执行一次标准 Modbus 事务" : "请先连接 Modbus 客户端");
            RuntimeReceivedHeading.Text = status?.LastReadReceived != null
                ? "最近一次读取的真实报文（不会写入回复示例）"
                : "最近到达的原始报文（尚未确认事务结果）";
            string received = status?.LastReadReceived ?? status?.LastReceived ?? string.Empty;
            if (RuntimeReceivedBox.Text != received) RuntimeReceivedBox.Text = received;
        }

        private bool RequireRuntimeOperation(out CommunicationConnectionConfiguration owner)
        {
            owner = GetRuntimeOwner();
            if (_communicationOperation != null) { ShowError("当前通讯操作尚未收尾，请等待或取消。"); return false; }
            if (_communicationRuntime == null) { ShowError("Host 没有绑定通讯运行时。"); return false; }
            if (_dirty || _saving) { ShowError("请先保存当前通讯配置，再连接或收发。"); return false; }
            if (owner == null) { ShowError("请选择通讯连接或所属报文模板。"); return false; }
            string issue = _communicationRuntime.GetOperationBlockReason();
            if (!string.IsNullOrWhiteSpace(issue)) { ShowError(issue); return false; }
            return true;
        }

        private string ReadRuntimeBlockReason()
        {
            try { return _communicationRuntime?.GetOperationBlockReason(); }
            catch (Exception error) { return "无法核对通讯操作条件：" + error.Message; }
        }

        private async Task RunCommunicationAsync(Func<CommunicationConnectionConfiguration, CancellationToken, Task<string>> operation)
        {
            try
            {
                if (!RequireRuntimeOperation(out var owner)) return;
                var cancellation = new CancellationTokenSource();
                long configurationVersion = _configurationReadVersion;
                _communicationOperation = cancellation;
                RefreshRuntimeFeedback();
                RuntimeResultText.Text = "正在处理 " + owner.Name + "…";
                try
                {
                    string result = await operation(owner, cancellation.Token);
                    if (_configurationReadVersion == configurationVersion && GetRuntimeOwner()?.Id == owner.Id)
                    {
                        RuntimeResultText.Text = result;
                        ErrorText.Visibility = Visibility.Collapsed;
                    }
                }
                catch (Exception error)
                {
                    if (_configurationReadVersion == configurationVersion && GetRuntimeOwner()?.Id == owner.Id)
                    {
                        RuntimeResultText.Text = "操作未完成：" + error.Message;
                        ShowError(error.Message);
                    }
                }
                finally
                {
                    _communicationOperation = null;
                    cancellation.Dispose();
                    RefreshRuntimeFeedback();
                }
            }
            catch (Exception error) { ShowError("通讯操作入口失败：" + error.Message); }
        }

        private async void Connect_Click(object sender, RoutedEventArgs e)
            => await RunCommunicationAsync(async (owner, token) =>
            {
                await _communicationRuntime.ConnectAsync(owner, token);
                return _communicationRuntime.GetStatus(owner.Id).Detail;
            });

        private void Disconnect_Click(object sender, RoutedEventArgs e)
        {
            var owner = GetRuntimeOwner();
            if (owner == null || _communicationRuntime == null) return;
            _communicationRuntime.Disconnect(owner.Id);
            RuntimeResultText.Text = "已请求断开 " + owner.Name + "，原会话不能继续发送。";
            RefreshRuntimeFeedback();
        }

        private async void SendReceive_Click(object sender, RoutedEventArgs e)
        {
            string request = _selectedTemplate?.Request;
            await RunCommunicationAsync(async (owner, token) =>
            {
                string response = await _communicationRuntime.ExchangeTextAsync(owner.Id, request, token);
                return "已收到完整回复（" + response.Length + " 字符）；见真实接收区。";
            });
        }

        private async void SendOnly_Click(object sender, RoutedEventArgs e)
        {
            string request = _selectedTemplate?.Request;
            await RunCommunicationAsync(async (owner, token) =>
            {
                await _communicationRuntime.SendTextAsync(owner.Id, request, token);
                return "报文已写入传输层，外部设备执行结果仍须依据实际反馈。";
            });
        }

        private async void Receive_Click(object sender, RoutedEventArgs e)
            => await RunCommunicationAsync(async (owner, token) =>
            {
                string response = await _communicationRuntime.ReceiveTextAsync(owner.Id, token);
                return "已读取完整报文（" + response.Length + " 字符）；见真实接收区。";
            });

        private void CancelCommunication_Click(object sender, RoutedEventArgs e)
        {
            _communicationOperation?.Cancel();
            RuntimeResultText.Text = "已请求取消；原连接会话关闭后才能重新连接。";
        }

        private async void ExecuteModbus_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var command = new ModbusCommand
                {
                    FunctionCode = byte.Parse(ModbusFunctionBox.SelectedValue as string ?? "3"),
                    Address = ushort.Parse(ModbusAddressBox.Text),
                    Quantity = 1
                };
                if (command.FunctionCode >= 1 && command.FunctionCode <= 4)
                    command.Quantity = ushort.Parse(ModbusQuantityBox.Text);
                if (command.FunctionCode == 5 || command.FunctionCode == 6 || command.FunctionCode == 15 || command.FunctionCode == 16)
                    command.Values = ModbusValuesBox.Text.Split(new[] { ',', '，', ' ', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(ushort.Parse).ToArray();
                await RunCommunicationAsync(async (owner, token) =>
                {
                    ModbusResult result = await _communicationRuntime.ExecuteModbusAsync(owner.Id, command, token);
                    return (result.IsWriteAcknowledged ? "已收到写入确认，数据：" : "实际读取值：")
                        + string.Join(", ", result.Values);
                });
            }
            catch (Exception error) { ShowError("Modbus 输入无效：" + error.Message); }
        }
    }
}
