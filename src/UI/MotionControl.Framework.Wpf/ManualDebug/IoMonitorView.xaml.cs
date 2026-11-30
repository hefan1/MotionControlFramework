using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Configuration;

namespace MotionControl.Framework.Wpf.ManualDebug
{
    /// <summary>按物理 DI/DO 通道显示状态，并允许调试人员点击 DO 灯切换输出。</summary>
    public partial class IoMonitorView : UserControl
    {
        /// <summary>仅报告最近一轮可见 DI 或 DO 采样是否有失败，不代表所有物理通道状态。</summary>
        public event Action<bool, bool> VisibleReadStatusChanged;

        /// <summary>通道行的固定显示高度，用于计算每列可容纳的通道数。</summary>
        private const double ChannelRowHeight = 30.0;

        /// <summary>每列外框、内边距和上下留白占用的高度。</summary>
        private const double ChannelColumnChromeHeight = 12.0;

        /// <summary>提供连接卡的可读取 DI/DO 通道范围。</summary>
        private readonly IMotionCardIoCapabilityProvider _capabilityProvider;

        /// <summary>提供厂商适配器实现的原始物理通道读写。</summary>
        private readonly IPhysicalDigitalIoMonitor _physicalIoMonitor;

        /// <summary>执行 DO 手动写入时检查连接、自动流程和急停联锁。</summary>
        private readonly MachineRuntime _machineRuntime;

        /// <summary>当前设备配置的 DI 映射，用于给物理通道显示逻辑名称和极性。</summary>
        private readonly IReadOnlyList<DigitalIoHardwareDefinition> _digitalInputs;

        /// <summary>当前设备配置的 DO 映射，用于显示名称并按有效电平切换输出。</summary>
        private readonly IReadOnlyList<DigitalIoHardwareDefinition> _digitalOutputs;

        /// <summary>按逻辑名读取反馈输入；由设备连接提供，可正确跨控制卡读取。</summary>
        private readonly ILogicalIo _logicalIo;

        /// <summary>输出逻辑名到反馈输入名称的映射，仅用于监控显示。</summary>
        private readonly Dictionary<string, List<string>> _feedbackAssociations;

        /// <summary>关联配置文件或失效输出的错误，供操作员查看。</summary>
        private readonly string _feedbackConfigurationError;

        /// <summary>右侧反馈面板当前选择的输出行。</summary>
        private IoMonitorChannel _selectedFeedbackOutput;

        /// <summary>选择或页面变化后递增，使已失效的异步反馈不能覆盖当前显示。</summary>
        private int _feedbackVersion;

        /// <summary>当前是否已经在后台读取选中输出的反馈。</summary>
        private bool _feedbackRefreshInProgress;

        /// <summary>按物理通道顺序保存完整 DI 列表，供列布局和状态轮询使用。</summary>
        private readonly ObservableCollection<IoMonitorChannel> _inputChannels =
            new ObservableCollection<IoMonitorChannel>();

        /// <summary>按物理通道顺序保存完整 DO 列表，供列布局和状态轮询使用。</summary>
        private readonly ObservableCollection<IoMonitorChannel> _outputChannels =
            new ObservableCollection<IoMonitorChannel>();

        /// <summary>按页面高度分组后的 DI 列表；每组显示为一列并可横向浏览。</summary>
        private readonly ObservableCollection<ObservableCollection<IoMonitorChannel>> _inputColumns =
            new ObservableCollection<ObservableCollection<IoMonitorChannel>>();

        /// <summary>按页面高度分组后的 DO 列表；每组显示为一列并可横向浏览。</summary>
        private readonly ObservableCollection<ObservableCollection<IoMonitorChannel>> _outputColumns =
            new ObservableCollection<ObservableCollection<IoMonitorChannel>>();

        /// <summary>每 500 毫秒刷新当前标签页中已经显示的物理通道。</summary>
        private readonly DispatcherTimer _refreshTimer;

        /// <summary>标记卡连接状态；页面不连接或断开控制卡。</summary>
        private readonly bool _isCardConnected;

        /// <summary>是否已根据适配器报告的可读范围建立通道列表。</summary>
        private bool _channelsInitialized;

        /// <summary>标记当前是否正在执行通道范围加载或状态刷新。</summary>
        private bool _refreshInProgress;

        /// <summary>缓存最近一次通道范围读取错误，用于页面状态栏说明。</summary>
        private string _capabilityError;

        /// <summary>页面尚未完成通道加载时暂存的流程目标 DI。</summary>
        private string _pendingInputFocusName;

        /// <summary>当前适配器报告的 DI 可读通道数。</summary>
        private int _inputChannelCount;

        /// <summary>当前适配器报告的 DO 可读通道数。</summary>
        private int _outputChannelCount;

        /// <summary>每列显示的通道行数；页面高度变化时重新计算。</summary>
        private int _rowsPerColumn;

        /// <summary>最近一轮可见通道读取的总数；零表示尚未取得可显示的结果。</summary>
        private int _visibleReadCount;

        /// <summary>最近一轮可见通道读取失败的数量。</summary>
        private int _visibleReadFailureCount;

        /// <summary>最近一轮失败中的第一条诊断信息。</summary>
        private string _visibleReadFirstError;

        /// <summary>最近一轮读取所属标签页；true 为 DI，false 为 DO。</summary>
        private bool _visibleReadIsInput;

        /// <summary>当前视口的版本；读取期间切换标签或滚动时不能把旧结果称为当前显示结果。</summary>
        private int _visibleViewportVersion;

        /// <summary>创建物理 IO 监控页；此页面只使用现有连接，不创建或重连控制卡。</summary>
        public IoMonitorView(
            bool isCardConnected,
            MachineRuntime machineRuntime,
            IMotionCardIoCapabilityProvider capabilityProvider,
            IPhysicalDigitalIoMonitor physicalIoMonitor,
            IEnumerable<DigitalIoHardwareDefinition> digitalInputs,
            IEnumerable<DigitalIoHardwareDefinition> digitalOutputs,
            ILogicalIo logicalIo = null,
            IoFeedbackAssociationConfiguration feedbackConfiguration = null,
            string feedbackConfigurationError = null)
        {
            _logicalIo = logicalIo;
            _feedbackAssociations = (feedbackConfiguration?.Associations ?? new List<IoFeedbackAssociation>())
                .Where(item => item != null && !string.IsNullOrWhiteSpace(item.OutputName))
                .ToDictionary(item => item.OutputName, item => item.InputNames ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            var outputNames = new HashSet<string>((digitalOutputs ?? Enumerable.Empty<DigitalIoHardwareDefinition>())
                .Where(point => point != null && !string.IsNullOrWhiteSpace(point.Name)).Select(point => point.Name), StringComparer.OrdinalIgnoreCase);
            string[] missingOutputs = _feedbackAssociations.Keys.Where(name => !outputNames.Contains(name)).ToArray();
            _feedbackConfigurationError = string.Join("；", new[] { feedbackConfigurationError,
                missingOutputs.Length == 0 ? null : "关联输出未映射：" + string.Join("、", missingOutputs) }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            InitializeComponent();
            FeedbackPanelColumn.Width = new GridLength(_feedbackAssociations.Count > 0 ? 300 : 0);

            _isCardConnected = isCardConnected;
            _machineRuntime = machineRuntime;
            _capabilityProvider = capabilityProvider;
            _physicalIoMonitor = physicalIoMonitor;
            _digitalInputs = digitalInputs == null
                ? new List<DigitalIoHardwareDefinition>().AsReadOnly()
                : digitalInputs.ToList().AsReadOnly();
            _digitalOutputs = digitalOutputs == null
                ? new List<DigitalIoHardwareDefinition>().AsReadOnly()
                : digitalOutputs.ToList().AsReadOnly();

            RefreshLocalizedText();
            UpdateOutputControlAvailability();

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _refreshTimer.Tick += RefreshTimer_Tick;
            Loaded += IoMonitorView_Loaded;
            Unloaded += IoMonitorView_Unloaded;
        }

        /// <summary>选择 DI 标签页，供流程状态跳转后直接核对输入信号。</summary>
        public void SelectDigitalInputs()
        {
            if (MonitorTabs.SelectedIndex != 0)
            {
                MonitorTabs.SelectedIndex = 0;
            }
        }

        /// <summary>选择 DI 页，滚动到指定逻辑输入并高亮，不读取或写入任何输出。</summary>
        public void FocusDigitalInputByName(string logicalName)
        {
            if (string.IsNullOrWhiteSpace(logicalName))
            {
                return;
            }

            _pendingInputFocusName = logicalName.Trim();
            SelectDigitalInputs();
            if (_channelsInitialized)
            {
                TryFocusPendingDigitalInput();
            }
        }

        /// <summary>重新应用当前语言资源，更新通道地址、状态和页签数量。</summary>
        public void RefreshLocalizedText()
        {
            foreach (IoMonitorChannel channel in _inputChannels)
            {
                RefreshChannelLocalizedText(channel, true);
            }

            foreach (IoMonitorChannel channel in _outputChannels)
            {
                RefreshChannelLocalizedText(channel, false);
            }

            DigitalInputTab.Header = string.Format(
                GetText("IO监控分页标题格式"),
                GetText("数字输入"),
                _inputChannelCount);
            DigitalOutputTab.Header = string.Format(
                GetText("IO监控分页标题格式"),
                GetText("数字输出"),
                _outputChannelCount);
            UpdateMonitorStatusText();
            UpdateDisplayedRangeText();
        }

        /// <summary>页面首次显示时读取通道范围并启动可见行状态刷新。</summary>
        private async void IoMonitorView_Loaded(object sender, RoutedEventArgs e)
        {
            _refreshTimer.Start();
            if (!_channelsInitialized)
            {
                await LoadChannelRangesAsync().ConfigureAwait(true);
            }

            await RefreshVisibleChannelsAsync().ConfigureAwait(true);
        }

        /// <summary>离开监控页后暂停轮询，减少对控制卡通信的占用。</summary>
        private void IoMonitorView_Unloaded(object sender, RoutedEventArgs e)
        {
            _refreshTimer.Stop();
            _visibleViewportVersion++;
            _feedbackVersion++;
            ResetFeedbackStates();
        }

        /// <summary>按当前 DI/DO 标签页定时刷新屏幕中可见的通道行。</summary>
        private async void RefreshTimer_Tick(object sender, EventArgs e)
        {
            await RefreshVisibleChannelsAsync().ConfigureAwait(true);
        }

        /// <summary>用户点击刷新时重新获取范围，或轮询当前可见通道状态。</summary>
        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            OperationMessageText.Text = string.Empty;
            OperationMessageText.Foreground = new SolidColorBrush(Color.FromRgb(89, 107, 125));
            if (!_channelsInitialized)
            {
                await LoadChannelRangesAsync().ConfigureAwait(true);
            }

            await RefreshVisibleChannelsAsync().ConfigureAwait(true);
        }

        /// <summary>切换 DI/DO 标签页后立即读取新页面中可见的通道。</summary>
        private async void MonitorTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || !ReferenceEquals(sender, MonitorTabs))
            {
                return;
            }

            _visibleViewportVersion++;
            _feedbackVersion++;
            ResetFeedbackStates();
            _visibleReadCount = 0;
            UpdateMonitorStatusText();
            UpdateDisplayedRangeText();
            if (MonitorTabs.SelectedIndex == 1 && _selectedFeedbackOutput != null)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    var column = _outputColumns.FirstOrDefault(group => group.Contains(_selectedFeedbackOutput));
                    if (column != null) DigitalOutputList.ScrollIntoView(column);
                }));
            }
            await RefreshVisibleChannelsAsync().ConfigureAwait(true);
        }

        /// <summary>窗口高度变化时重新分组通道，保证每列在可视区域内完整显示。</summary>
        private void ChannelViewport_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_channelsInitialized || e.NewSize.Height <= 0)
            {
                return;
            }

            int rowsPerColumn = GetRowsPerColumn(e.NewSize.Height);
            if (rowsPerColumn == _rowsPerColumn)
            {
                return;
            }

            _rowsPerColumn = rowsPerColumn;
            _visibleViewportVersion++;
            ResetFeedbackStates();
            _visibleReadCount = 0;
            RebuildChannelColumns(_inputChannels, _inputColumns, _rowsPerColumn);
            RebuildChannelColumns(_outputChannels, _outputColumns, _rowsPerColumn);
            UpdateMonitorStatusText();
            UpdateDisplayedRangeText();
        }

        /// <summary>水平滚动后更新顶部显示的物理通道号范围。</summary>
        private void ChannelColumns_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.HorizontalChange != 0)
            {
                _visibleViewportVersion++;
                ResetFeedbackStates();
                _visibleReadCount = 0;
                UpdateMonitorStatusText();
                UpdateDisplayedRangeText();
            }
        }

        /// <summary>读取适配器报告的连续可读通道数，并建立 DI/DO 物理通道列表。</summary>
        private async Task LoadChannelRangesAsync()
        {
            if (_refreshInProgress)
            {
                return;
            }

            if (!_isCardConnected)
            {
                _capabilityError = null;
                UpdateMonitorStatusText();
                return;
            }

            if (_capabilityProvider == null || _physicalIoMonitor == null)
            {
                _capabilityError = GetText("IO监控适配器不支持");
                UpdateMonitorStatusText();
                return;
            }

            _refreshInProgress = true;
            MonitorStatusText.Text = GetText("IO监控读取通道中");
            try
            {
                MotionCardIoCapabilities capabilities = await _capabilityProvider
                    .ReadIoCapabilitiesAsync(CancellationToken.None)
                    .ConfigureAwait(true);
                if (capabilities == null)
                {
                    throw new InvalidOperationException(GetText("IO监控能力为空"));
                }

                _inputChannelCount = GetReadableChannelCount(capabilities.DigitalInputChannelRange, "DI");
                _outputChannelCount = GetReadableChannelCount(capabilities.DigitalOutputChannelRange, "DO");
                BuildChannelRows(_inputChannels, _digitalInputs, _inputChannelCount, true);
                BuildChannelRows(_outputChannels, _digitalOutputs, _outputChannelCount, false);
                _rowsPerColumn = GetRowsPerColumn(DigitalInputViewport.ActualHeight);
                RebuildChannelColumns(_inputChannels, _inputColumns, _rowsPerColumn);
                RebuildChannelColumns(_outputChannels, _outputColumns, _rowsPerColumn);
                DigitalInputList.ItemsSource = _inputColumns;
                DigitalOutputList.ItemsSource = _outputColumns;
                SelectFeedbackOutput(_outputChannels.FirstOrDefault(channel => channel.FeedbackNames.Count > 0)
                    ?? _outputChannels.FirstOrDefault());
                NoDigitalInputsText.Visibility = _inputChannelCount == 0 ? Visibility.Visible : Visibility.Collapsed;
                NoDigitalOutputsText.Visibility = _outputChannelCount == 0 ? Visibility.Visible : Visibility.Collapsed;
                _channelsInitialized = true;
                _capabilityError = null;
                RefreshLocalizedText();
                await Dispatcher.InvokeAsync(
                    () =>
                    {
                        UpdateDisplayedRangeText();
                        TryFocusPendingDigitalInput();
                    },
                    DispatcherPriority.Loaded);
            }
            catch (Exception error)
            {
                _capabilityError = error.Message;
                UpdateMonitorStatusText();
            }
            finally
            {
                _refreshInProgress = false;
            }
        }

        /// <summary>检查适配器报告的可读通道数，缺少范围时给出明确错误。</summary>
        private int GetReadableChannelCount(MotionCardIoChannelRange range, string ioType)
        {
            if (range == null || !range.MappableChannelCount.HasValue)
            {
                throw new InvalidOperationException(string.Format(
                    GetText("IO监控通道范围未提供"),
                    ioType));
            }

            if (range.MappableChannelCount.Value < 0)
            {
                throw new InvalidOperationException(string.Format(
                    GetText("IO监控通道范围无效"),
                    ioType,
                    range.MappableChannelCount.Value));
            }

            return range.MappableChannelCount.Value;
        }

        /// <summary>为适配器可读范围内的每路通道匹配 IO 映射名称和有效电平。</summary>
        private void BuildChannelRows(
            ObservableCollection<IoMonitorChannel> destination,
            IReadOnlyList<DigitalIoHardwareDefinition> mappings,
            int channelCount,
            bool isInput)
        {
            destination.Clear();
            Dictionary<int, DigitalIoHardwareDefinition> mappingByChannel = mappings
                .Where(point => point != null && point.Channel >= 0 && point.Channel < channelCount)
                .GroupBy(point => point.Channel)
                .ToDictionary(group => group.Key, group => group.First());

            for (int channel = 0; channel < channelCount; channel++)
            {
                DigitalIoHardwareDefinition mapping;
                bool isMapped = mappingByChannel.TryGetValue(channel, out mapping)
                    && !string.IsNullOrWhiteSpace(mapping.Name);
                var row = new IoMonitorChannel(
                    channel,
                    isMapped ? mapping.Name : string.Empty,
                    isMapped && mapping.ActiveHigh,
                    isMapped,
                    !isInput);
                if (!isInput && isMapped && _feedbackAssociations.TryGetValue(mapping.Name, out List<string> feedbackNames))
                    row.SetFeedbackNames(feedbackNames, GetFeedbackAddress, GetText("IO等待读取"));
                RefreshChannelLocalizedText(row, isInput);
                row.SetOutputControlAvailable(!isInput && _isCardConnected && _physicalIoMonitor != null
                    && _machineRuntime != null);
                destination.Add(row);
            }
        }

        /// <summary>刷新当前标签页已显示列中的通道，避免轮询未显示的 IO 点。</summary>
        private async Task RefreshVisibleChannelsAsync()
        {
            UpdateOutputControlAvailability();
            if (_refreshInProgress || !_isCardConnected || _physicalIoMonitor == null || !_channelsInitialized)
            {
                UpdateMonitorStatusText();
                return;
            }

            _refreshInProgress = true;
            try
            {
                bool isInput = MonitorTabs.SelectedIndex == 0;
                int viewportVersion = _visibleViewportVersion;
                ListBox channelList = isInput ? DigitalInputList : DigitalOutputList;
                List<IoMonitorChannel> visibleChannels = GetVisibleChannels(channelList);
                if (visibleChannels.Count == 0)
                {
                    _visibleReadCount = 0;
                    UpdateMonitorStatusText();
                    return;
                }

                var batchMonitor = _physicalIoMonitor as IPhysicalDigitalIoBatchMonitor;
                if (batchMonitor != null)
                {
                    try
                    {
                        int[] channels = visibleChannels.Select(channel => channel.Channel).ToArray();
                        IReadOnlyDictionary<int, bool> physicalStates = isInput
                            ? await batchMonitor.ReadDigitalInputChannelsAsync(channels, CancellationToken.None)
                                .ConfigureAwait(true)
                            : await batchMonitor.ReadDigitalOutputChannelsAsync(channels, CancellationToken.None)
                                .ConfigureAwait(true);

                        foreach (IoMonitorChannel channel in visibleChannels)
                        {
                            bool physicalHigh;
                            if (physicalStates.TryGetValue(channel.Channel, out physicalHigh))
                            {
                                SetChannelReadSuccess(channel, physicalHigh);
                            }
                            else
                            {
                                channel.SetReadFailure("批量读取结果缺少该通道。", GetText("IO读取失败"));
                            }
                        }
                    }
                    catch (Exception)
                    {
                        await ReadVisibleChannelsIndividuallyAsync(visibleChannels, isInput)
                            .ConfigureAwait(true);
                    }
                }
                else
                {
                    await ReadVisibleChannelsIndividuallyAsync(visibleChannels, isInput)
                        .ConfigureAwait(true);
                }

                if (!isInput)
                    StartFeedbackRefresh();

                if (viewportVersion == _visibleViewportVersion
                    && isInput == (MonitorTabs.SelectedIndex == 0))
                {
                    _visibleReadIsInput = isInput;
                    _visibleReadCount = visibleChannels.Count;
                    _visibleReadFailureCount = visibleChannels.Count(channel => channel.HasReadFailure);
                    _visibleReadFirstError = visibleChannels.FirstOrDefault(channel => channel.HasReadFailure)?.ReadError;
                    VisibleReadStatusChanged?.Invoke(isInput, _visibleReadFailureCount > 0);
                }
                UpdateMonitorStatusText();
            }
            finally
            {
                _refreshInProgress = false;
            }
        }

        /// <summary>将旧反馈清为空闲等待状态，避免滚动或离页后把旧采样当作当前值。</summary>
        private void ResetFeedbackStates()
        {
            foreach (IoMonitorChannel channel in _outputChannels)
                foreach (string name in channel.FeedbackNames)
                    channel.SetFeedbackState(name, GetText("IO等待读取"));
        }

        /// <summary>从输出行选择反馈，点击名称或空白处不会执行 DO 操作。</summary>
        private void OutputRow_SelectFeedback(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is IoMonitorChannel channel)
                SelectFeedbackOutput(channel);
        }

        /// <summary>显示指定输出的关联输入，并使前一个选择的迟到采样失效。</summary>
        private void SelectFeedbackOutput(IoMonitorChannel channel)
        {
            if (ReferenceEquals(channel, _selectedFeedbackOutput)) return;
            _selectedFeedbackOutput?.SetFeedbackSelection(false);
            _selectedFeedbackOutput = channel;
            _selectedFeedbackOutput?.SetFeedbackSelection(true);
            _feedbackVersion++;
            ResetFeedbackStates();
            FeedbackSelectionText.Text = channel == null ? string.Empty : channel.Address + "  " + channel.DisplayName;
            FeedbackDetails.ItemsSource = channel?.FeedbackItems;
            FeedbackEmptyText.Visibility = channel == null || channel.FeedbackNames.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            StartFeedbackRefresh();
        }

        /// <summary>由逻辑名称查找反馈地址；跨卡时同时显示卡号，失效映射不猜测通道。</summary>
        private string GetFeedbackAddress(string name)
        {
            DigitalIoHardwareDefinition point = _digitalInputs.FirstOrDefault(item => item != null
                && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (point == null) return GetText("IO反馈未映射");
            return "DI" + point.Channel + (string.IsNullOrWhiteSpace(point.ControllerId) ? string.Empty : " / " + point.ControllerId);
        }

        /// <summary>独立启动反馈采样；不占用物理输出刷新互斥，以免慢输入影响 DO 操作。</summary>
        private void StartFeedbackRefresh()
        {
            if (_feedbackRefreshInProgress || !IsLoaded || MonitorTabs.SelectedIndex != 1
                || _selectedFeedbackOutput == null || _selectedFeedbackOutput.FeedbackNames.Count == 0) return;
            _ = RefreshSelectedFeedbackAsync(_selectedFeedbackOutput, _feedbackVersion);
        }

        /// <summary>有界并发读取右侧所有实际 DI，逐路显示失败、超时和等待。</summary>
        private async Task RefreshSelectedFeedbackAsync(IoMonitorChannel channel, int version)
        {
            _feedbackRefreshInProgress = true;
            foreach (string name in channel.FeedbackNames) channel.SetFeedbackState(name, GetText("IO等待读取"));
            try
            {
                string[] names = channel.FeedbackNames.ToArray();
                for (int start = 0; start < names.Length; start += 4)
                {
                    string[] group = names.Skip(start).Take(4).ToArray();
                    Task<FeedbackInputReadResult>[] requests = group.Select(name =>
                        !_digitalInputs.Any(point => point != null && string.Equals(point.Name, name, StringComparison.OrdinalIgnoreCase))
                        ? Task.FromResult(new FeedbackInputReadResult { Status = FeedbackInputReadStatus.Error,
                            Error = new InvalidOperationException("未映射") })
                        : _logicalIo == null
                        ? Task.FromResult(new FeedbackInputReadResult { Status = FeedbackInputReadStatus.Error,
                            Error = new InvalidOperationException("逻辑输入未连接") })
                        : FeedbackInputReadCoordinator.For(_logicalIo).ReadAsync(name)).ToArray();
                    FeedbackInputReadResult[] results = await Task.WhenAll(requests).ConfigureAwait(false);
                    bool stillCurrent = false;
                    await Dispatcher.InvokeAsync(() =>
                    {
                        stillCurrent = version == _feedbackVersion && IsLoaded && MonitorTabs.SelectedIndex == 1
                            && ReferenceEquals(channel, _selectedFeedbackOutput);
                        if (!stillCurrent) return;
                        for (int index = 0; index < group.Length; index++)
                        {
                            FeedbackInputReadResult result = results[index];
                            string state = result.Status == FeedbackInputReadStatus.Success
                                ? GetText(result.Value == true ? "IO有效" : "IO无效")
                                : result.Status == FeedbackInputReadStatus.Timeout ? GetText("IO反馈读取超时")
                                : result.Status == FeedbackInputReadStatus.Busy ? GetText("IO反馈读取繁忙")
                                : string.Format(GetText("IO读取失败"), result.Error?.Message ?? GetText("IO反馈读取异常"));
                            channel.SetFeedbackState(group[index], state, result.Value, result.Status != FeedbackInputReadStatus.Success);
                        }
                    }).Task.ConfigureAwait(false);
                    if (!stillCurrent) return;
                }
            }
            catch (Exception error)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (version == _feedbackVersion && ReferenceEquals(channel, _selectedFeedbackOutput))
                        foreach (string name in channel.FeedbackNames)
                            channel.SetFeedbackState(name, string.Format(GetText("IO读取失败"), error.Message), null, true);
                }).Task.ConfigureAwait(false);
            }
            finally { await Dispatcher.InvokeAsync(() => _feedbackRefreshInProgress = false).Task.ConfigureAwait(false); }
        }

        /// <summary>逐路读取当前可见通道；批量接口不支持或读取失败时仍保留单路监控。</summary>
        private async Task ReadVisibleChannelsIndividuallyAsync(
            IReadOnlyList<IoMonitorChannel> visibleChannels,
            bool isInput)
        {
            foreach (IoMonitorChannel channel in visibleChannels)
            {
                try
                {
                    bool physicalHigh = isInput
                        ? await _physicalIoMonitor.ReadDigitalInputChannelAsync(channel.Channel, CancellationToken.None)
                            .ConfigureAwait(true)
                        : await _physicalIoMonitor.ReadDigitalOutputChannelAsync(channel.Channel, CancellationToken.None)
                            .ConfigureAwait(true);
                    SetChannelReadSuccess(channel, physicalHigh);
                }
                catch (Exception error)
                {
                    channel.SetReadFailure(error.Message, GetText("IO读取失败"));
                }
            }
        }

        /// <summary>返回当前滚动视口内全部可见列的通道，包含视口边缘的部分列。</summary>
        private static List<IoMonitorChannel> GetVisibleChannels(ListBox channelList)
        {
            var visibleChannels = new List<IoMonitorChannel>();
            ScrollViewer scrollViewer = FindVisualChild<ScrollViewer>(channelList);
            Rect viewportBounds = scrollViewer == null
                ? new Rect(new Point(0, 0), channelList.RenderSize)
                : new Rect(new Point(0, 0), new Size(scrollViewer.ViewportWidth, scrollViewer.ViewportHeight));

            for (int index = 0; index < channelList.Items.Count; index++)
            {
                var container = channelList.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
                if (container == null || !container.IsVisible)
                {
                    continue;
                }

                if (scrollViewer != null)
                {
                    Rect containerBounds = container
                        .TransformToAncestor(scrollViewer)
                        .TransformBounds(new Rect(new Point(0, 0), container.RenderSize));
                    if (!viewportBounds.IntersectsWith(containerBounds))
                    {
                        continue;
                    }
                }

                var columnChannels = container.DataContext as ObservableCollection<IoMonitorChannel>;
                if (columnChannels != null)
                {
                    visibleChannels.AddRange(columnChannels);
                }
            }

            return visibleChannels;
        }

        /// <summary>在通道列表的可视树中查找滚动视口，用于判断列是否真的显示在窗口内。</summary>
        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null)
            {
                return null;
            }

            int childCount = VisualTreeHelper.GetChildrenCount(parent);
            for (int index = 0; index < childCount; index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                T target = child as T;
                if (target != null)
                {
                    return target;
                }

                T descendant = FindVisualChild<T>(child);
                if (descendant != null)
                {
                    return descendant;
                }
            }

            return null;
        }

        /// <summary>按页面可用高度计算每列行数，并预留水平滚动条和列边框空间。</summary>
        private static int GetRowsPerColumn(double viewportHeight)
        {
            double availableHeight = viewportHeight
                - SystemParameters.HorizontalScrollBarHeight
                - ChannelColumnChromeHeight;
            return Math.Max(1, (int)Math.Floor(availableHeight / ChannelRowHeight));
        }

        /// <summary>把连续物理通道按每列行数分组，通道号按列从上到下递增。</summary>
        private static void RebuildChannelColumns(
            IReadOnlyList<IoMonitorChannel> channels,
            ObservableCollection<ObservableCollection<IoMonitorChannel>> columns,
            int rowsPerColumn)
        {
            columns.Clear();
            if (rowsPerColumn <= 0)
            {
                return;
            }

            for (int firstChannel = 0; firstChannel < channels.Count; firstChannel += rowsPerColumn)
            {
                var column = new ObservableCollection<IoMonitorChannel>();
                int lastChannelExclusive = Math.Min(firstChannel + rowsPerColumn, channels.Count);
                for (int index = firstChannel; index < lastChannelExclusive; index++)
                {
                    column.Add(channels[index]);
                }

                columns.Add(column);
            }
        }

        /// <summary>显示当前标签页已呈现的首末通道号，便于操作员横向查找 IO 点。</summary>
        private void UpdateDisplayedRangeText()
        {
            if (MonitorRangeText == null || MonitorTabs == null)
            {
                return;
            }

            bool isInput = MonitorTabs.SelectedIndex == 0;
            ListBox channelList = isInput ? DigitalInputList : DigitalOutputList;
            List<IoMonitorChannel> visibleChannels = GetVisibleChannels(channelList);
            if (visibleChannels.Count == 0)
            {
                MonitorRangeText.Text = string.Empty;
                return;
            }

            int firstChannel = visibleChannels.Min(channel => channel.Channel);
            int lastChannel = visibleChannels.Max(channel => channel.Channel);
            string addressPrefix = GetText(isInput ? "DI通道地址前缀" : "DO通道地址前缀");
            MonitorRangeText.Text = string.Format(
                GetText("IO监控当前显示范围格式"),
                addressPrefix,
                firstChannel,
                lastChannel);
        }

        /// <summary>定位流程提供的逻辑 DI 名称；未映射时在页面提示操作员检查映射配置。</summary>
        private void TryFocusPendingDigitalInput()
        {
            if (string.IsNullOrWhiteSpace(_pendingInputFocusName) || !_channelsInitialized)
            {
                return;
            }

            IoMonitorChannel target = _inputChannels.FirstOrDefault(channel =>
                string.Equals(channel.DisplayName, _pendingInputFocusName, StringComparison.OrdinalIgnoreCase));
            foreach (IoMonitorChannel channel in _inputChannels)
            {
                channel.SetNavigationTarget(ReferenceEquals(channel, target));
            }

            if (target == null)
            {
                OperationMessageText.Foreground = new SolidColorBrush(Color.FromRgb(163, 59, 53));
                OperationMessageText.Text = string.Format(
                    GetText("IO监控流程输入未找到"),
                    _pendingInputFocusName);
                return;
            }

            int columnIndex = _rowsPerColumn <= 0 ? -1 : target.Channel / _rowsPerColumn;
            if (columnIndex < 0 || columnIndex >= _inputColumns.Count)
            {
                return;
            }

            DigitalInputList.ScrollIntoView(_inputColumns[columnIndex]);
            DigitalInputList.UpdateLayout();
            UpdateDisplayedRangeText();
            OperationMessageText.Foreground = new SolidColorBrush(Color.FromRgb(39, 118, 77));
            OperationMessageText.Text = string.Format(
                GetText("IO监控流程输入已定位"),
                _pendingInputFocusName,
                "DI" + target.Channel.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>把原始物理电平转换为映射有效状态或未映射的高低电平显示。</summary>
        private void SetChannelReadSuccess(IoMonitorChannel channel, bool physicalHigh)
        {
            channel.SetReadSuccess(
                physicalHigh,
                GetText("IO有效"),
                GetText("IO无效"),
                GetText("IO物理高电平"),
                GetText("IO物理低电平"));
        }

        /// <summary>按当前 Runtime 状态设置各个 DO 灯能否操作。</summary>
        private void UpdateOutputControlAvailability()
        {
            bool available = _isCardConnected
                && _physicalIoMonitor != null
                && _machineRuntime != null
                && _machineRuntime.State != MachineRunState.Running
                && _machineRuntime.State != MachineRunState.Pausing;
            foreach (IoMonitorChannel channel in _outputChannels)
            {
                channel.SetOutputControlAvailable(available);
            }
        }

        /// <summary>点击 DO 灯时同步选择反馈，并在手动保护内重读电平、反向写入和回读确认。</summary>
        private async void OutputIndicator_Click(object sender, RoutedEventArgs e)
        {
            Button indicatorButton = sender as Button;
            IoMonitorChannel channel = indicatorButton == null
                ? null
                : indicatorButton.Tag as IoMonitorChannel;
            if (channel == null)
            {
                return;
            }

            // 按钮会处理鼠标事件，外层行未必收到选择事件；先同步右侧反馈，避免显示其他输出。
            SelectFeedbackOutput(channel);

            if (_refreshInProgress)
            {
                OperationMessageText.Foreground = new SolidColorBrush(Color.FromRgb(163, 101, 28));
                OperationMessageText.Text = GetText("IO监控正在刷新请重试");
                return;
            }

            if (!channel.PhysicalHigh.HasValue || _machineRuntime == null
                || _physicalIoMonitor == null)
            {
                return;
            }

            bool targetPhysicalHigh = false;
            bool actualPhysicalHigh = false;
            bool readbackAvailable = false;
            bool readStarted = false;
            string readbackMismatchText = GetText("DO写入后读回不一致");
            _refreshInProgress = true;
            channel.SetWriting(true);
            OperationMessageText.Text = string.Empty;
            try
            {
                long identityVersion = _machineRuntime.CaptureOperatorPermission(IdentityPermission.Manual, "io");
                ManualOperationBlockReason blockReason = await _machineRuntime.RunManualOperationAsync(async () =>
                {
                    // 页面显示值可能在等待关联反馈时过期；先读取当前输出再决定反向目标。
                    readStarted = true;
                    bool currentPhysicalHigh = await _physicalIoMonitor
                        .ReadDigitalOutputChannelAsync(channel.Channel, CancellationToken.None)
                        .ConfigureAwait(false);
                    bool currentState = channel.IsMapped
                        ? currentPhysicalHigh == channel.ActiveHigh
                        : currentPhysicalHigh;
                    bool nextState = !currentState;
                    targetPhysicalHigh = channel.IsMapped
                        ? nextState == channel.ActiveHigh
                        : nextState;
                    _machineRuntime.EnsureOperatorPermission(identityVersion, IdentityPermission.Manual, "io");
                    await _physicalIoMonitor.WriteDigitalOutputChannelAsync(
                        channel.Channel,
                        targetPhysicalHigh,
                        CancellationToken.None).ConfigureAwait(false);
                    actualPhysicalHigh = await _physicalIoMonitor
                        .ReadDigitalOutputChannelAsync(channel.Channel, CancellationToken.None)
                        .ConfigureAwait(false);
                    readbackAvailable = true;
                    if (actualPhysicalHigh != targetPhysicalHigh)
                    {
                        throw new InvalidOperationException(readbackMismatchText);
                    }
                }, CancellationToken.None).ConfigureAwait(true);

                if (blockReason != ManualOperationBlockReason.None)
                {
                    throw new InvalidOperationException(GetManualOperationBlockText(blockReason));
                }

                SetChannelReadSuccess(channel, actualPhysicalHigh);
                OperationMessageText.Foreground = new SolidColorBrush(Color.FromRgb(39, 118, 77));
                OperationMessageText.Text = string.Format(
                    GetText("IO监控DO切换成功"),
                    channel.Address,
                    GetText(targetPhysicalHigh ? "IO物理高电平" : "IO物理低电平"));
            }
            catch (Exception error)
            {
                if (readbackAvailable)
                {
                    SetChannelReadSuccess(channel, actualPhysicalHigh);
                }
                else if (readStarted)
                {
                    channel.SetReadFailure(error.Message, GetText("IO读取失败"));
                }

                OperationMessageText.Foreground = new SolidColorBrush(Color.FromRgb(163, 59, 53));
                OperationMessageText.Text = string.Format(
                    GetText("操作失败"),
                    channel.Address,
                    error.Message);
            }
            finally
            {
                channel.SetWriting(false);
                _refreshInProgress = false;
                UpdateOutputControlAvailability();
            }
        }

        /// <summary>把 Runtime 手动操作拦截原因转换成操作员能读懂的提示。</summary>
        private string GetManualOperationBlockText(ManualOperationBlockReason reason)
        {
            switch (reason)
            {
                case ManualOperationBlockReason.MotionCardDisconnected:
                    return GetText("运动卡未连接操作被拒绝");
                case ManualOperationBlockReason.AutomaticFlowActive:
                    return GetText("自动流程期间禁止手动操作");
                case ManualOperationBlockReason.TaskExecutionEntryClaimed:
                    return GetText("任务执行期间禁止手动操作");
                case ManualOperationBlockReason.EmergencyStopInputActive:
                    return GetText("急停输入有效禁止手动操作");
                case ManualOperationBlockReason.EmergencyStopAlarmNotReset:
                    return GetText("急停报警未复位禁止手动动作");
                case ManualOperationBlockReason.EmergencyStopStatusUnavailable:
                    return GetText("急停状态读取失败禁止手动操作");
                case ManualOperationBlockReason.ManualModeNotConfirmed:
                    return GetText("手动模式未确认禁止动作");
                default:
                    return GetText("软件手动条件未通过");
            }
        }

        /// <summary>更新单个通道行的本地化物理地址、名称和状态。</summary>
        private void RefreshChannelLocalizedText(IoMonitorChannel channel, bool isInput)
        {
            channel.RefreshLocalizedText(
                GetText(isInput ? "DI通道地址前缀" : "DO通道地址前缀"),
                GetText("IO未命名"),
                GetText("IO有效"),
                GetText("IO无效"),
                GetText("IO物理高电平"),
                GetText("IO物理低电平"),
                GetText("IO等待读取"),
                GetText("IO读取失败"));
        }

        /// <summary>区分已探测通道范围和当前可见通道的实际读取结果。</summary>
        private void UpdateMonitorStatusText()
        {
            MonitorStatusText.Foreground = new SolidColorBrush(Color.FromRgb(49, 95, 140));
            if (!_isCardConnected)
            {
                MonitorStatusText.Text = GetText("控制卡未连接");
                return;
            }

            if (_capabilityProvider == null || _physicalIoMonitor == null)
            {
                MonitorStatusText.Text = GetText("IO监控适配器不支持");
                return;
            }

            if (!string.IsNullOrWhiteSpace(_capabilityError))
            {
                MonitorStatusText.Text = string.Format(GetText("IO监控能力读取失败"), _capabilityError);
                return;
            }

            if (!_channelsInitialized)
            {
                MonitorStatusText.Text = GetText("IO监控读取通道中");
                return;
            }

            MonitorStatusText.Text = string.Format(
                GetText("IO监控通道数量格式"),
                _inputChannelCount,
                _outputChannelCount);
            if (!string.IsNullOrWhiteSpace(_feedbackConfigurationError))
            {
                MonitorStatusText.Foreground = new SolidColorBrush(Color.FromRgb(163, 59, 53));
                MonitorStatusText.Text += "\nIO 反馈关联：" + _feedbackConfigurationError;
            }
            if (_visibleReadCount > 0 && _visibleReadFailureCount > 0
                && _visibleReadIsInput == (MonitorTabs.SelectedIndex == 0))
            {
                MonitorStatusText.Foreground = new SolidColorBrush(Color.FromRgb(163, 59, 53));
                MonitorStatusText.Text += "\n" + string.Format(
                    GetText("IO监控可见通道读取失败格式"),
                    _visibleReadIsInput ? "DI" : "DO",
                    _visibleReadFailureCount,
                    _visibleReadCount,
                    _visibleReadFirstError ?? string.Empty);
            }
        }

        /// <summary>读取当前页面语言资源，资源缺失时返回资源键以便定位。</summary>
        private string GetText(string resourceKey)
        {
            object resourceValue = TryFindResource(resourceKey);
            return resourceValue == null ? resourceKey : resourceValue.ToString();
        }
    }
}
