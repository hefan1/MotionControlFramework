using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.TaskEngine.Wpf.Views
{
    /// <summary>工作台工位详情复用工位操作端口；准入、互锁和停轴仍由 Host 的任务入口负责。</summary>
    public partial class TaskMonitorView
    {
        private IStationOperatorActions _operatorActions;
        private string _operatorActionsSignature;
        private bool _operatorActionSubmitting;
        private bool _operatorActionStopping;
        private string _operatorActionNotice;

        public void SetOperatorActions(IStationOperatorActions actions)
        {
            _operatorActions = actions;
            _operatorActionsSignature = null;
            UpdateStationOperatorActions(_viewedStation);
        }

        private void UpdateStationOperatorActions(TaskStationRow row)
        {
            if (_operatorActions == null || row == null)
            {
                StationActionsCard.Visibility = Visibility.Collapsed;
                StationActionButtons.Children.Clear();
                _operatorActionsSignature = null;
                return;
            }

            StationOperatorActionPageState page;
            try { page = _operatorActions.ReadState(); }
            catch (Exception error)
            {
                StationActionsCard.Visibility = Visibility.Visible;
                StationActionButtons.Children.Clear();
                StationActionFeedback.Text = "工位操作状态读取失败：" + error.Message;
                _operatorActionsSignature = null;
                return;
            }

            StationOperatorStationDisplay station = page.Stations.FirstOrDefault(item =>
                string.Equals(item.StationId, row.Id, StringComparison.Ordinal));
            bool currentOperation = string.Equals(page.Operation?.StationId, row.Id, StringComparison.Ordinal);
            bool canConfigure = _operatorActions.CanConfigure;
            if (station == null || station.Actions.Count == 0)
            {
                StationActionsCard.Visibility = currentOperation || canConfigure ? Visibility.Visible : Visibility.Collapsed;
                StationActionButtons.Children.Clear();
                StationActionFeedback.Text = currentOperation ? DescribeOperation(page.Operation) : page.EmptyMessage;
                if (canConfigure)
                    AddConfigurationButton(row.Id);
                _operatorActionsSignature = null;
                return;
            }

            StationActionsCard.Visibility = Visibility.Visible;
            string feedback = currentOperation ? DescribeOperation(page.Operation)
                : _operatorActionNotice ?? (!page.CanStart ? page.BlockReason : string.Empty);
            StationActionFeedback.Text = feedback;
            StationActionFeedback.Foreground = page.Operation?.ReviewRequired == true ? Brushes.DarkRed : Brushes.SlateGray;
            string signature = row.Id + "|" + page.CanStart + "|" + page.BlockReason + "|" + station.Enabled
                + "|" + currentOperation + "|" + page.Operation?.IsActive + "|" + canConfigure
                + "|" + _operatorActionSubmitting + "|" + _operatorActionStopping
                + "|" + string.Join(";", station.Actions.Select(action => action.ActionId + "=" + action.Name));
            if (signature == _operatorActionsSignature) return;
            _operatorActionsSignature = signature;
            StationActionButtons.Children.Clear();
            bool active = page.Operation?.IsActive == true;
            foreach (StationOperatorButtonDisplay action in station.Actions)
            {
                var button = CreateOperatorButton(action.Name, StationAction_Click);
                button.Tag = new OperatorActionKey(row.Id, action.ActionId);
                button.IsEnabled = page.CanStart && station.Enabled && !active
                    && !_operatorActionSubmitting && !_operatorActionStopping;
                button.ToolTip = button.IsEnabled ? "执行已应用的工位操作"
                    : !station.Enabled ? "此工位已停用。"
                    : active || _operatorActionSubmitting ? "工位操作正在执行，请等待反馈。" : page.BlockReason;
                StationActionButtons.Children.Add(button);
            }
            if (currentOperation && (active || _operatorActionSubmitting))
            {
                var stop = CreateOperatorButton("停止设备（所有工位）", StationActionStop_Click);
                stop.ToolTip = "沿顶栏整机停止路径处理，会停止其他正在运行的工位。";
                stop.IsEnabled = !_operatorActionStopping;
                StationActionButtons.Children.Add(stop);
            }
            if (canConfigure) AddConfigurationButton(row.Id);
        }

        private void AddConfigurationButton(string stationId)
        {
            var configure = CreateOperatorButton("配置操作", (_, __) => _operatorActions.OpenConfiguration(stationId));
            StationActionButtons.Children.Add(configure);
        }

        private static Button CreateOperatorButton(string text, RoutedEventHandler click)
        {
            var button = new Button { Content = text, MinHeight = 32, Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 6, 4) };
            button.Click += click;
            return button;
        }

        private static string DescribeOperation(StationOperatorRunDisplay operation)
        {
            if (operation == null) return string.Empty;
            return operation.Status + (string.IsNullOrWhiteSpace(operation.Detail) ? string.Empty : " · " + operation.Detail);
        }

        private async void StationAction_Click(object sender, RoutedEventArgs e)
        {
            if (_operatorActionSubmitting || !(sender is Button button) || !(button.Tag is OperatorActionKey key)) return;
            _operatorActionSubmitting = true;
            _operatorActionNotice = "操作已提交，正在等待设备反馈。";
            UpdateStationOperatorActions(_viewedStation);
            try
            {
                await _operatorActions.RunAsync(key.StationId, key.ActionId,
                    () => Dispatcher.BeginInvoke(new Action(() => UpdateStationOperatorActions(_viewedStation))));
                _operatorActionNotice = "操作完成，请核对设备状态。";
            }
            catch (Exception error) { _operatorActionNotice = "工位操作未完成：" + error.Message; }
            finally { _operatorActionSubmitting = false; UpdateStationOperatorActions(_viewedStation); }
        }

        private async void StationActionStop_Click(object sender, RoutedEventArgs e)
        {
            if (_operatorActionStopping) return;
            _operatorActionStopping = true;
            _operatorActionNotice = "已请求整机停止，正在确认所有工位收尾。";
            UpdateStationOperatorActions(_viewedStation);
            try { await _operatorActions.StopAsync(); _operatorActionNotice = "整机停止请求已收尾，请核查现场。"; }
            catch (Exception error) { _operatorActionNotice = "停止状态未确认：" + error.Message; }
            finally { _operatorActionStopping = false; UpdateStationOperatorActions(_viewedStation); }
        }

        private sealed class OperatorActionKey
        {
            internal OperatorActionKey(string stationId, string actionId)
            { StationId = stationId; ActionId = actionId; }
            internal string StationId { get; }
            internal string ActionId { get; }
        }
    }
}
