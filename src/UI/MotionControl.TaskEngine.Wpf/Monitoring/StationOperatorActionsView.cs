using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace MotionControl.TaskEngine.Wpf.Monitoring
{
    /// <summary>按已装载设备流程显示工位按钮；实际准入和停轴由任务操作入口执行。</summary>
    public sealed class StationOperatorActionsView : UserControl
    {
        private readonly IStationOperatorActions _actions;
        private readonly StackPanel _stations = new StackPanel();
        private readonly TextBlock _summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _notice = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray };
        private readonly TextBlock _blockReason = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SaddleBrown };
        private readonly Button _stop = new Button { MinHeight = 34 };
        private readonly Button _configure;
        private readonly SharedMechanismActionsPanel _sharedMechanisms;
        private bool _showSharedMechanisms;
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        private string _lastSignature;
        private bool _running;
        private bool _stopping;

        public StationOperatorActionsView(IStationOperatorActions actions)
        {
            _actions = actions ?? throw new ArgumentNullException(nameof(actions));
            Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/MotionControl.Framework.Wpf;component/Styles/PrototypeStyles.xaml", UriKind.Relative)
            });
            Background = new SolidColorBrush(Color.FromRgb(243, 246, 250));
            var root = new DockPanel { Margin = new Thickness(14, 8, 14, 12) };
            var toolbar = new WrapPanel();
            var load = Button("读取设备流程", async (_, __) => await LoadAsync());
            var sharedActions = actions as ISharedMechanismOperatorActions;
            if (sharedActions != null)
                _sharedMechanisms = new SharedMechanismActionsPanel(sharedActions, RunActionAsync);
            _configure = Button("配置工位操作", (_, __) =>
            { if (_showSharedMechanisms) sharedActions?.OpenSharedMechanismConfiguration(); else _actions.OpenConfiguration(); });
            _stop.Content = "停止设备（所有工位）";
            _stop.ToolTip = "沿顶栏整机停止路径处理，会停止其他正在运行的工位。";
            _stop.Padding = new Thickness(11, 6, 11, 6);
            _stop.Click += Stop_Click;
            toolbar.Children.Add(load);
            toolbar.Children.Add(Button("工位动作", (_, __) => { _showSharedMechanisms = false; Refresh(true); }));
            if (_sharedMechanisms != null)
                toolbar.Children.Add(Button("共用机构动作", (_, __) => { _showSharedMechanisms = true; Refresh(true); }));
            toolbar.Children.Add(_configure);
            toolbar.Children.Add(_stop);
            var toolbarCard = new Border { Child = toolbar, Background = new SolidColorBrush(Color.FromRgb(247, 249, 252)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(216, 226, 238)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(7), Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(toolbarCard, Dock.Top);
            root.Children.Add(toolbarCard);
            var status = new StackPanel();
            status.Children.Add(_summary);
            status.Children.Add(_blockReason);
            status.Children.Add(_notice);
            var statusCard = new Border { Child = status, Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(216, 226, 238)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(statusCard, Dock.Top);
            root.Children.Add(statusCard);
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
            try { await _actions.LoadCurrentFlowAsync(); ShowNotice("设备流程已读取；操作前请核对工位和现场。", Brushes.SeaGreen); }
            catch (Exception error) { ShowNotice(error.Message, Brushes.DarkRed); }
            Refresh(true);
        }

        private void ShowNotice(string text, Brush color) { _notice.Text = text; _notice.Foreground = color; }

        private async void Run_Click(object sender, RoutedEventArgs e)
        {
            if (_running || !(sender is Button button) || !(button.Tag is ActionKey key)) return;
            await RunActionAsync(key.StationId, key.ActionId);
        }

        private async Task RunActionAsync(string stationId, string actionId)
        {
            if (_running) return;
            _running = true;
            ShowNotice("工位操作已提交，正在等待设备反馈。", Brushes.SlateGray);
            Refresh(true);
            try
            {
                await _actions.RunAsync(stationId, actionId,
                    () => Dispatcher.BeginInvoke(new Action(() => Refresh(true))));
                ShowNotice("操作完成，轴停稳与资源状态已确认。", Brushes.SeaGreen);
            }
            catch (Exception error) { ShowNotice("工位操作未完成：" + error.Message, Brushes.DarkRed); }
            finally { _running = false; Refresh(true); }
        }

        private async void Stop_Click(object sender, RoutedEventArgs e)
        {
            if (_stopping) return;
            _stopping = true;
            ShowNotice("已请求停止，正在确认轴和工步收尾。", Brushes.SlateGray);
            Refresh(true);
            try { await _actions.StopAsync(); ShowNotice("整机停止请求已收尾；请核查现场后再操作。", Brushes.SeaGreen); }
            catch (Exception error) { ShowNotice("停止状态未确认：" + error.Message, Brushes.DarkRed); }
            finally { _stopping = false; Refresh(true); }
        }

        internal void Refresh(bool force = false)
        {
            StationOperatorActionPageState state;
            try { state = _actions.ReadState(); }
            catch (Exception error)
            {
                _summary.Text = "工位操作状态读取失败：" + error.Message;
                _blockReason.Text = string.Empty;
                _stations.Children.Clear();
                _lastSignature = null;
                _stop.IsEnabled = true;
                return;
            }
            _summary.Text = state.Message;
            _blockReason.Text = !state.CanStart && !string.IsNullOrWhiteSpace(state.BlockReason)
                && !string.Equals(state.Message?.Trim(), state.BlockReason.Trim(), StringComparison.Ordinal)
                ? "暂不可操作：" + state.BlockReason : string.Empty;
            bool canConfigure = _actions.CanConfigure;
            _configure.Visibility = canConfigure ? Visibility.Visible : Visibility.Collapsed;
            _configure.Content = _showSharedMechanisms ? "配置共用机构" : "配置工位操作";
            bool active = state.Operation?.IsActive == true;
            _stop.IsEnabled = (active || _running) && !_stopping;
            if (_showSharedMechanisms)
            {
                _lastSignature = null;
                if (_stations.Children.Count != 1 || !ReferenceEquals(_stations.Children[0], _sharedMechanisms))
                { _stations.Children.Clear(); _stations.Children.Add(_sharedMechanisms); }
                _sharedMechanisms.Refresh(state, _running || _stopping);
                return;
            }
            string signature = state.Message + "|" + state.EmptyMessage + "|" + state.BlockReason + "|" + state.CanStart
                + "|" + canConfigure + "|" + _running + "|" + _stopping + "|" + state.Operation?.StationId
                + "|" + state.Operation?.ActionId + "|" + state.Operation?.ReviewRequired + "|" + state.Operation?.Status
                + "|" + state.Operation?.Detail + "|" + state.Operation?.IsActive
                + "|" + string.Join(";", state.Stations.Select(station => station.StationId + station.Name + station.Enabled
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
            foreach (StationOperatorStationDisplay station in state.Stations)
            {
                if (station.Actions.Count == 0) continue;
                var panel = new StackPanel();
                panel.Children.Add(new TextBlock { Text = station.Name + (station.Enabled ? "" : " · 已停用"),
                    FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 8) });
                var buttons = new WrapPanel();
                foreach (StationOperatorButtonDisplay action in station.Actions)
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
                    var configureStation = Button("配置此工位", (_, __) => _actions.OpenConfiguration(station.StationId));
                    configureStation.Margin = new Thickness(0, 7, 0, 0);
                    configureStation.HorizontalAlignment = HorizontalAlignment.Left;
                    panel.Children.Add(configureStation);
                }
                if (state.Operation?.StationId == station.StationId)
                {
                    panel.Children.Add(new TextBlock { Text = state.Operation.Status
                        + (string.IsNullOrWhiteSpace(state.Operation.Detail) ? "" : " · " + state.Operation.Detail),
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
