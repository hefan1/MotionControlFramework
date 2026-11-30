using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.Host.Wpf.Tasks
{
    /// <summary>按已装载设备流程显示工位按钮；实际准入和停轴由任务操作入口执行。</summary>
    internal sealed class StationOperatorActionsView : UserControl
    {
        private readonly TaskMonitorLauncher _launcher;
        private readonly StackPanel _stations = new StackPanel();
        private readonly TextBlock _summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _notice = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkRed };
        private readonly Button _stop = new Button { MinHeight = 34 };
        private readonly Button _configure;
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        private string _lastSignature;
        private bool _running;
        private bool _stopping;

        internal StationOperatorActionsView(TaskMonitorLauncher launcher)
        {
            _launcher = launcher;
            Background = new SolidColorBrush(Color.FromRgb(243, 246, 250));
            var root = new DockPanel { Margin = new Thickness(14, 8, 14, 12) };
            var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            var load = Button("读取设备流程", async (_, __) => await LoadAsync());
            _configure = Button("配置工位操作", (_, __) => _launcher.ShowOperatorActionConfiguration());
            _stop.Content = "停止当前操作";
            _stop.Padding = new Thickness(11, 6, 11, 6);
            _stop.Click += Stop_Click;
            toolbar.Children.Add(load);
            toolbar.Children.Add(_configure);
            toolbar.Children.Add(_stop);
            DockPanel.SetDock(toolbar, Dock.Top);
            root.Children.Add(toolbar);
            var status = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            status.Children.Add(_summary);
            status.Children.Add(_notice);
            DockPanel.SetDock(status, Dock.Top);
            root.Children.Add(status);
            var scroll = new ScrollViewer { Content = _stations, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            root.Children.Add(scroll);
            Content = root;
            _timer.Tick += (_, __) => Refresh();
            Loaded += (_, __) => { Refresh(); _timer.Start(); };
            Unloaded += (_, __) => _timer.Stop();
        }

        private static Button Button(string label, RoutedEventHandler click)
        {
            var button = new Button { Content = label, MinHeight = 34, Padding = new Thickness(11, 6, 11, 6),
                Margin = new Thickness(0, 0, 8, 0) };
            button.Click += click;
            return button;
        }

        private async Task LoadAsync()
        {
            try { await _launcher.EnsureTaskSessionAsync(); _notice.Text = "设备流程已读取；操作前请核对工位和现场。"; }
            catch (Exception error) { _notice.Text = error.Message; }
            Refresh(true);
        }

        private async void Run_Click(object sender, RoutedEventArgs e)
        {
            if (_running || !(sender is Button button) || !(button.Tag is ActionKey key)) return;
            _running = true;
            _notice.Text = "工位操作已提交，正在等待设备反馈。";
            Refresh(true);
            try
            {
                TaskRunSnapshot result = await _launcher.RunOperatorActionAsync(key.StationId, key.ActionId,
                    () => Dispatcher.BeginInvoke(new Action(() => Refresh(true))));
                _notice.Text = result.State == TaskRunState.Completed
                    ? "操作完成，轴停稳与资源状态已确认。" : "操作未完成，请核查现场与当前报警。";
            }
            catch (Exception error) { _notice.Text = "工位操作未完成：" + error.Message; }
            finally { _running = false; Refresh(true); }
        }

        private async void Stop_Click(object sender, RoutedEventArgs e)
        {
            if (_stopping) return;
            _stopping = true;
            _notice.Text = "已请求停止，正在确认轴和工步收尾。";
            Refresh(true);
            try { await _launcher.StopOperatorActionAsync(); _notice.Text = "停止请求已收尾；请核查现场后再操作。"; }
            catch (Exception error) { _notice.Text = "停止状态未确认：" + error.Message; }
            finally { _stopping = false; Refresh(true); }
        }

        internal void Refresh(bool force = false)
        {
            OperatorActionPageState state;
            try { state = _launcher.ReadOperatorActionPageState(); }
            catch (Exception error)
            {
                _summary.Text = "工位操作状态读取失败：" + error.Message;
                _stations.Children.Clear();
                _stop.IsEnabled = true;
                return;
            }
            _summary.Text = state.Message;
            bool canConfigure = _launcher.CanConfigureOperatorActions;
            _configure.Visibility = canConfigure ? Visibility.Visible : Visibility.Collapsed;
            var run = state.Operation?.Run;
            bool active = run != null && (run.State == TaskRunState.Running || run.State == TaskRunState.Paused
                || run.State == TaskRunState.Cancelling);
            _stop.IsEnabled = (active || _running) && !_stopping;
            string signature = state.Message + "|" + canConfigure + "|" + _running + "|" + _stopping + "|" + state.Operation?.StationId
                + "|" + state.Operation?.ActionId + "|" + state.Operation?.ReviewRequired + "|" + run?.State
                + "|" + string.Join(";", run?.Nodes.Select(node => node.Name + node.State + node.Detail) ?? Array.Empty<string>())
                + "|" + string.Join(";", state.Stations.Select(station => station.StationId + station.Enabled
                    + string.Join(",", station.Actions.Select(action => action.ActionId + action.Name))));
            if (!force && signature == _lastSignature) return;
            _lastSignature = signature;
            _stations.Children.Clear();
            if (state.Stations.Count == 0)
            {
                _stations.Children.Add(new TextBlock { Text = state.EmptyMessage, TextWrapping = TextWrapping.Wrap,
                    Foreground = Brushes.SlateGray, Margin = new Thickness(6, 16, 6, 0) });
                return;
            }
            foreach (TaskOperatorStation station in state.Stations)
            {
                if (station.Actions.Count == 0) continue;
                var panel = new StackPanel();
                panel.Children.Add(new TextBlock { Text = station.Name + (station.Enabled ? "" : " · 已停用"),
                    FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 8) });
                var buttons = new WrapPanel();
                foreach (TaskOperatorActionDefinition action in station.Actions)
                {
                    var button = Button(action.Name, Run_Click);
                    button.Tag = new ActionKey(station.StationId, action.ActionId);
                    button.IsEnabled = state.CanStart && station.Enabled && !_running && !active;
                    button.ToolTip = button.IsEnabled ? "执行已应用的单次任务"
                        : !station.Enabled ? "此工位已停用。"
                        : _running || active ? "工位操作正在执行或停止中，请等待收尾。"
                        : state.BlockReason;
                    buttons.Children.Add(button);
                }
                panel.Children.Add(buttons);
                if (canConfigure)
                {
                    var configureStation = Button("配置此工位", (_, __) => _launcher.ShowOperatorActionConfiguration(station.StationId));
                    configureStation.Margin = new Thickness(0, 7, 0, 0);
                    configureStation.HorizontalAlignment = HorizontalAlignment.Left;
                    panel.Children.Add(configureStation);
                }
                if (state.Operation?.StationId == station.StationId && run != null)
                {
                    var step = run.Nodes.LastOrDefault(node => node.State == TaskNodeState.Waiting
                        || node.State == TaskNodeState.Moving || node.State == TaskNodeState.Running);
                    string status = state.Operation.ReviewRequired ? "待核查"
                        : run.State == TaskRunState.Completed ? "已完成" : run.State == TaskRunState.Running ? "执行中"
                        : run.State == TaskRunState.Cancelling ? "正在停止" : run.State.ToString();
                    string detail = step == null ? run.Error?.Message : step.Name + " · " + step.Detail;
                    panel.Children.Add(new TextBlock { Text = status + (string.IsNullOrWhiteSpace(detail) ? "" : " · " + detail),
                        TextWrapping = TextWrapping.Wrap, Foreground = state.Operation.ReviewRequired ? Brushes.DarkRed : Brushes.SlateGray,
                        Margin = new Thickness(0, 6, 0, 0) });
                }
                _stations.Children.Add(new Border { Child = panel, Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(216, 226, 238)), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 9) });
            }
            if (_stations.Children.Count == 0)
                _stations.Children.Add(new TextBlock { Text = state.EmptyMessage, TextWrapping = TextWrapping.Wrap,
                    Foreground = Brushes.SlateGray, Margin = new Thickness(6, 16, 6, 0) });
        }

        private sealed class ActionKey
        {
            internal ActionKey(string stationId, string actionId) { StationId = stationId; ActionId = actionId; }
            internal string StationId { get; }
            internal string ActionId { get; }
        }
    }
}
