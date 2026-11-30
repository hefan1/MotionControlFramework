using System;
using System.Windows.Data;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.Framework.Wpf.Monitoring
{
    /// <summary>只读显示当前设备已映射逻辑轴的运行状态，不提供运动控制操作。</summary>
    public partial class AxisMonitorView : UserControl
    {
        /// <summary>按轴映射顺序保存当前设备的逻辑轴状态行。</summary>
        private readonly ObservableCollection<AxisMonitorRow> _axisRows = new ObservableCollection<AxisMonitorRow>();

        /// <summary>当前已连接运动卡提供的逻辑轴集合；离线时为空。</summary>
        private readonly Dictionary<string, IAxis> _axesByName = new Dictionary<string, IAxis>(StringComparer.OrdinalIgnoreCase);

        /// <summary>标记创建页面时是否已有控制卡连接。</summary>
        private readonly bool _initialConnectionAvailable;
        /// <summary>观察宿主已有卡组的当前连接，不创建连接。</summary>
        private readonly MotionCardGroup _motionCards;
        /// <summary>正式 Host 的 Runtime 连接会话，由已有连接的拥有者提供。</summary>
        private readonly Func<Guid?> _getConnectionSession;
        /// <summary>同时检查初始资格与当前连接状态。</summary>
        private bool _isCardConnected { get { return _initialConnectionAvailable && _motionCards != null && _motionCards.IsConnected && (_getConnectionSession == null || _getConnectionSession().HasValue); } }

        /// <summary>页面可见时每 500 毫秒读取一次轴状态。</summary>
        private readonly DispatcherTimer _refreshTimer;

        /// <summary>防止上一次状态读取未结束时启动下一轮刷新。</summary>
        private bool _refreshInProgress;
        /// <summary>当前显示行所属的连接；用于在下一轮驱动读数开始前清除旧反馈。</summary>
        private Guid? _displaySession;
        /// <summary>离页后拒绝上一可见周期的迟到结果。</summary>
        private int _visibilityGeneration;

        /// <summary>保存界面读取轮次完成时间；不是设备采样或最后成功采样时间。</summary>
        private DateTime? _lastRefreshTime;

        /// <summary>使用当前连接卡与轴映射创建只读状态页；不连接控制卡或发送运动命令。</summary>
        public AxisMonitorView(
            bool isCardConnected,
            MotionCardGroup motionCards,
            IEnumerable<AxisHardwareDefinition> axisConfigurations)
            : this(isCardConnected, motionCards, axisConfigurations, null)
        {
        }

        /// <summary>按宿主提供的连接会话拒绝重连前的旧轴读数。</summary>
        public AxisMonitorView(bool isCardConnected, MotionCardGroup motionCards,
            IEnumerable<AxisHardwareDefinition> axisConfigurations, Func<Guid?> getConnectionSession)
        {
            InitializeComponent();
            _getConnectionSession = getConnectionSession;

            _motionCards = motionCards;
            _initialConnectionAvailable = isCardConnected && motionCards != null && motionCards.IsConnected;
            if (motionCards != null)
            {
                foreach (IAxis axis in motionCards.Axes)
                {
                    if (axis != null && !string.IsNullOrWhiteSpace(axis.Name))
                    {
                        _axesByName[axis.Name] = axis;
                    }
                }
            }

            BuildAxisRows(axisConfigurations);
            // 将同一个受控视图直接交给表格，避免过滤默认视图却刷新另一层ItemCollection。
            var axisView = CollectionViewSource.GetDefaultView(_axisRows);
            axisView.Filter = value => MatchesAxisFilter((AxisMonitorRow)value);
            AxisStatusGrid.ItemsSource = axisView;
            RefreshLocalizedText();

            _refreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _refreshTimer.Tick += RefreshTimer_Tick;
            Loaded += AxisMonitorView_Loaded;
            Unloaded += AxisMonitorView_Unloaded;
        }

        /// <summary>切换界面语言后重新生成列标题并重绘最近一次轴状态。</summary>
        public void RefreshLocalizedText()
        {
            BuildColumns();
            foreach (AxisMonitorRow row in _axisRows)
            {
                if (row.IsControllerFallback) row.PhysicalAxisText = GetText("轴监控未配置物理轴");
                ApplyCachedStatus(row);
            }

            UpdateMonitorStatusText(_axisRows.Count(row => row.HasReadError));
            RefreshFilteredRows();
        }

        /// <summary>页面显示时立即读取轴状态，并启动页面可见期间的定时刷新。</summary>
        private async void AxisMonitorView_Loaded(object sender, RoutedEventArgs e)
        {
            _refreshTimer.Start();
            await RefreshAxisStatusesAsync().ConfigureAwait(true);
        }

        /// <summary>离开轴监控页后暂停状态轮询，避免后台占用控制卡通信。</summary>
        private void AxisMonitorView_Unloaded(object sender, RoutedEventArgs e)
        {
            _refreshTimer.Stop();
            _visibilityGeneration++;
            foreach (AxisMonitorRow row in _axisRows) SetReadError(row, GetText("轴监控状态未知"));
            RefreshFilteredRows();
        }

        /// <summary>按固定周期刷新当前设备已配置轴的状态。</summary>
        private async void RefreshTimer_Tick(object sender, EventArgs e)
        {
            await RefreshAxisStatusesAsync().ConfigureAwait(true);
        }

        /// <summary>按硬件映射建立显示行，并把逻辑名称关联到当前连接卡的轴对象。</summary>
        private void BuildAxisRows(IEnumerable<AxisHardwareDefinition> axisConfigurations)
        {
            if (axisConfigurations != null)
            {
                foreach (AxisHardwareDefinition definition in axisConfigurations)
                {
                    if (definition == null || string.IsNullOrWhiteSpace(definition.Name))
                    {
                        continue;
                    }

                    IAxis axis;
                    _axesByName.TryGetValue(definition.Name, out axis);
                    _axisRows.Add(new AxisMonitorRow
                    {
                        Axis = axis,
                        LogicalAxisName = definition.Name,
                        PhysicalAxisText = FormatPhysicalAxis(definition.ControllerId, definition.AxisNumber),
                        EngineeringUnit = string.IsNullOrWhiteSpace(definition.EngineeringUnit)
                            ? string.Empty
                            : definition.EngineeringUnit.Trim()
                    });
                }
            }

            if (_axisRows.Count == 0 && _axesByName.Count > 0)
            {
                foreach (IAxis axis in _axesByName.Values.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
                {
                    _axisRows.Add(new AxisMonitorRow
                    {
                        Axis = axis,
                        LogicalAxisName = axis.Name,
                        IsControllerFallback = true,
                        PhysicalAxisText = GetText("轴监控未配置物理轴"),
                        EngineeringUnit = string.Empty
                    });
                }
            }

            foreach (AxisMonitorRow row in _axisRows)
            {
                if (!_isCardConnected)
                {
                    SetDisconnectedState(row);
                }
                else if (row.Axis == null)
                {
                    SetReadError(row, GetText("轴监控轴未连接到控制卡"));
                }
                else
                {
                    // 连接存在不代表已经取得该轴反馈；首轮读取前按未知显示。
                    SetReadError(row, GetText("轴监控等待刷新"));
                    row.HasReadError = false;
                    row.PositionText = GetText("轴监控无数据");
                    row.VelocityText = GetText("轴监控无数据");
                    row.ReadStateText = GetText("轴监控等待刷新");
                }
            }
        }

        /// <summary>与原型一致，仅显示现场常看的反馈，所有状态来自同一次轴读取。</summary>
        private void BuildColumns()
        {
            AxisStatusGrid.Columns.Clear();
            AddTextColumn(_axisRows.Any(row => row.IsControllerFallback) ? "轴监控控制器轴列" : "轴监控逻辑轴列", "LogicalAxisName", 110);
            AddAlarmColumn();
            AddTextColumn("轴监控伺服状态列", "ServoStateText", 85);
            AddTextColumn("轴监控运动状态列", "MotionStateText", 90);
            AddTextColumn("轴监控回零状态列", "HomedStateText", 80);
            AddTextColumn("轴监控实际位置列", "PositionText", 100);
            AddTextColumn("轴监控当前速度列", "VelocityText", 100);
            AddTextColumn("轴监控硬限位列", "HardLimitText", 110, "HardLimitActive");
            AddTextColumn("轴监控软限位列", "SoftLimitText", 110, "SoftLimitActive");
            foreach (DataGridColumn column in AxisStatusGrid.Columns)
            {
                column.MinWidth = 72;
                column.Width = new DataGridLength(column.Width.Value / 100, DataGridLengthUnitType.Star);
            }
        }

        /// <summary>添加左对齐的只读列；较长轴名和限位状态可通过工具提示查看。</summary>
        private void AddTextColumn(string headerKey, string bindingPath, double width, string activeProperty = null)
        {
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Left));
            textStyle.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
            textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            textStyle.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(7, 0, 4, 0)));
            if (bindingPath == "LogicalAxisName" || bindingPath == "HardLimitText" || bindingPath == "SoftLimitText")
                textStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(bindingPath)));
            if (!string.IsNullOrEmpty(activeProperty))
            {
                var activeTrigger = new DataTrigger { Binding = new Binding(activeProperty), Value = true };
                activeTrigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, System.Windows.Media.Brushes.Firebrick));
                textStyle.Triggers.Add(activeTrigger);
            }
            AxisStatusGrid.Columns.Add(new DataGridTextColumn
            {
                Header = GetText(headerKey),
                Binding = new System.Windows.Data.Binding(bindingPath),
                Width = new DataGridLength(width),
                IsReadOnly = true,
                ElementStyle = textStyle
            });
        }

        /// <summary>添加异常报警使用红色提示的轴报警列。</summary>
        private void AddAlarmColumn()
        {
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Left));
            textStyle.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
            textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            textStyle.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(7, 0, 4, 0)));
            textStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, System.Windows.Media.Brushes.DarkGreen));

            var disconnectedTrigger = new DataTrigger
            {
                Binding = new System.Windows.Data.Binding("IsConnected"),
                Value = false
            };
            disconnectedTrigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, System.Windows.Media.Brushes.Gray));
            textStyle.Triggers.Add(disconnectedTrigger);

            var alarmTrigger = new DataTrigger
            {
                Binding = new System.Windows.Data.Binding("HasAlarm"),
                Value = true
            };
            alarmTrigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, System.Windows.Media.Brushes.Firebrick));
            textStyle.Triggers.Add(alarmTrigger);

            var errorTrigger = new DataTrigger
            {
                Binding = new System.Windows.Data.Binding("HasReadError"),
                Value = true
            };
            errorTrigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, System.Windows.Media.Brushes.Gray));
            textStyle.Triggers.Add(errorTrigger);

            AxisStatusGrid.Columns.Add(new DataGridTextColumn
            {
                Header = GetText("轴监控报警状态"),
                Binding = new System.Windows.Data.Binding("AlarmStateText"),
                Width = new DataGridLength(130),
                IsReadOnly = true,
                ElementStyle = textStyle
            });
        }

        /// <summary>串行读取各轴当前状态，并在单轴读取失败时保留其他轴的监控结果。</summary>
        private async Task RefreshAxisStatusesAsync()
        {
            if (!IsLoaded) return;
            Guid? session = _getConnectionSession?.Invoke();
            if (_displaySession != session)
            {
                IsReadSessionCurrent(_displaySession);
                _displaySession = session;
            }
            if (!IsReadSessionCurrent(session) || _refreshInProgress) return;
            _refreshInProgress = true;
            int failedAxisCount = 0;
            int generation = _visibilityGeneration;
            try
            {
                foreach (AxisMonitorRow row in _axisRows)
                {
                    if (!IsReadSessionCurrent(session)) return;
                    if (row.Axis == null)
                    {
                        failedAxisCount++;
                        continue;
                    }

                    try
                    {
                        AxisStatus status = await row.Axis.ReadStatusAsync(CancellationToken.None).ConfigureAwait(true);
                        if (status == null)
                        {
                            throw new InvalidOperationException("控制卡没有返回轴状态数据。");
                        }

                        if (!IsLoaded || generation != _visibilityGeneration) return;
                        if (!IsReadSessionCurrent(session)) return;
                        row.LastStatus = status;
                        row.ReadErrorMessage = string.Empty;
                        row.HasReadError = false;
                        row.IsConnected = true;
                        ApplyAxisStatus(row, row.LastStatus);
                    }
                    catch (Exception error)
                    {
                        if (!IsLoaded || generation != _visibilityGeneration) return;
                        if (!IsReadSessionCurrent(session)) return;
                        Trace.TraceWarning("读取逻辑轴 '" + row.LogicalAxisName + "' 状态失败：" + error);
                        SetReadError(row, error.Message);
                        failedAxisCount++;
                    }
                }

                _lastRefreshTime = DateTime.Now;
                RefreshFilteredRows();
                UpdateMonitorStatusText(failedAxisCount);
            }
            finally
            {
                _refreshInProgress = false;
            }
        }

        /// <summary>丢弃读取期间断连或更换会话的整轮状态；已重连时显示未知，等待新轮次。</summary>
        private bool IsReadSessionCurrent(Guid? session)
        {
            bool connected = _isCardConnected;
            if (connected && session == _getConnectionSession?.Invoke()) return true;
            _lastRefreshTime = null;
            foreach (AxisMonitorRow row in _axisRows)
            {
                if (connected) SetReadError(row, GetText("轴监控状态未知"));
                else SetDisconnectedState(row);
            }
            RefreshFilteredRows();
            UpdateMonitorStatusText(connected ? _axisRows.Count : 0);
            return false;
        }

        /// <summary>将通用轴状态转换成带工程单位的现场显示文字。</summary>
        private void ApplyAxisStatus(AxisMonitorRow row, AxisStatus status)
        {
            if (row == null || status == null)
            {
                return;
            }

            row.PositionText = FormatPosition(status.Position, row.EngineeringUnit);
            row.VelocityText = IsFinite(status.Velocity)
                ? FormatPosition(status.Velocity, row.EngineeringUnit) + "/s"
                : GetText("轴监控状态未知");
            row.ServoStateText = status.ServoEnabled ? GetText("轴监控伺服已使能") : GetText("轴监控伺服未使能");
            bool stopped = AxisStopFeedback.IsConfirmedStopped(status);
            row.MotionStateText = GetText(status.Moving ? "轴监控运动中" : stopped ? "轴监控已停止" : "轴监控停稳未知");
            row.HomedStateText = status.Homed ? GetText("轴监控已回零") : GetText("轴监控未回零");
            row.HardLimitText = FormatDirectionalLimit(status.PositiveLimitActive, status.NegativeLimitActive);
            row.SoftLimitText = FormatDirectionalLimit(status.PositiveSoftLimitActive, status.NegativeSoftLimitActive);
            row.HardLimitActive = status.PositiveLimitActive == true || status.NegativeLimitActive == true;
            row.SoftLimitActive = status.PositiveSoftLimitActive == true || status.NegativeSoftLimitActive == true;
            row.AlarmStateText = GetText(status.AlarmActive ? "轴监控轴报警" : "轴监控无报警");
            row.HasAlarm = status.AlarmActive;
            row.HasUncertainFeedback = !IsFinite(status.Position) || !IsFinite(status.Velocity)
                || (status.CommandPosition.HasValue && !IsFinite(status.CommandPosition.Value))
                || (!status.Moving && !stopped);
            row.ReadStateText = GetText(row.HasUncertainFeedback ? "轴监控部分反馈待确认" : "轴监控读取正常");
            row.ReadErrorMessage = string.IsNullOrWhiteSpace(status.LimitStatusSource)
                ? string.Empty
                : GetText("轴监控限位来源格式").Replace("{0}", status.LimitStatusSource);
        }

        /// <summary>使用缓存状态刷新页面文字，语言切换时不额外访问控制卡。</summary>
        private void ApplyCachedStatus(AxisMonitorRow row)
        {
            if (!_isCardConnected)
            {
                SetDisconnectedState(row);
                return;
            }

            if (row.HasReadError)
            {
                SetReadError(row, row.ReadErrorMessage);
                return;
            }

            if (row.LastStatus != null)
            {
                ApplyAxisStatus(row, row.LastStatus);
            }
        }

        /// <summary>将断开连接或尚未连接时的状态全部显示为未知，不伪装成轴空闲。</summary>
        private void SetDisconnectedState(AxisMonitorRow row)
        {
            row.HasUncertainFeedback = false;
            row.LastStatus = null;
            row.HasReadError = false;
            row.IsConnected = false;
            row.ReadErrorMessage = string.Empty;
            row.PositionText = GetText("轴监控无数据");
            row.VelocityText = GetText("轴监控无数据");
            row.ServoStateText = GetText("轴监控状态未知");
            row.MotionStateText = GetText("轴监控状态未知");
            row.HomedStateText = GetText("轴监控状态未知");
            row.HardLimitText = GetText("轴监控状态未知");
            row.SoftLimitText = GetText("轴监控状态未知");
            row.HardLimitActive = false;
            row.SoftLimitActive = false;
            row.AlarmStateText = GetText("轴监控状态未知");
            row.HasAlarm = false;
            row.ReadStateText = GetText("轴监控未连接");
        }

        /// <summary>清除过期的轴数值并显示读取错误，避免旧状态看起来仍是实时数据。</summary>
        private void SetReadError(AxisMonitorRow row, string errorMessage)
        {
            row.HasUncertainFeedback = false;
            row.LastStatus = null;
            row.HasReadError = true;
            row.IsConnected = true;
            row.ReadErrorMessage = string.IsNullOrWhiteSpace(errorMessage)
                ? GetText("轴监控状态未知")
                : errorMessage;
            row.PositionText = GetText("轴监控读取失败");
            row.VelocityText = GetText("轴监控读取失败");
            row.ServoStateText = GetText("轴监控状态未知");
            row.MotionStateText = GetText("轴监控状态未知");
            row.HomedStateText = GetText("轴监控状态未知");
            row.HardLimitText = GetText("轴监控状态未知");
            row.SoftLimitText = GetText("轴监控状态未知");
            row.HardLimitActive = false;
            row.SoftLimitActive = false;
            row.AlarmStateText = GetText("轴监控状态未知");
            row.HasAlarm = false;
            row.ReadStateText = GetText("轴监控读取失败");
        }

        /// <summary>分别汇总正负方向；已触发与另一方向未知可以同时出现。</summary>
        private string FormatDirectionalLimit(bool? positive, bool? negative)
        {
            if (positive == false && negative == false) return GetText("轴监控限位正常");
            if (!positive.HasValue && !negative.HasValue) return GetText("轴监控状态未知");
            var parts = new List<string>();
            if (positive != false) parts.Add(GetText("轴监控方向正") + GetText(positive == true ? "轴监控限位触发" : "轴监控状态未知"));
            if (negative != false) parts.Add(GetText("轴监控方向负") + GetText(negative == true ? "轴监控限位触发" : "轴监控状态未知"));
            return string.Join(" · ", parts);
        }

        /// <summary>非有限数值不能作为有效的轴反馈显示。</summary>
        private static bool IsFinite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }

        /// <summary>按轴工程单位格式化位置、速度或指令位置数值。</summary>
        private string FormatPosition(double? value, string engineeringUnit)
        {
            if (!value.HasValue)
            {
                return GetText("轴监控无数据");
            }

            if (!IsFinite(value.Value)) return GetText("轴监控状态未知");
            string number = value.Value.ToString("0.###", CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(engineeringUnit)
                ? number
                : number + " " + engineeringUnit;
        }

        /// <summary>将控制卡标识和物理轴号组合成现场可核对的轴地址。</summary>
        private string FormatPhysicalAxis(string controllerId, int axisNumber)
        {
            string controllerName = string.IsNullOrWhiteSpace(controllerId)
                ? GetText("轴监控控制卡未命名")
                : controllerId.Trim();
            return controllerName + " / " + axisNumber.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>报警筛选不改变设备采集，未知反馈始终保留在结果中。</summary>
        private bool _alarmFilterOnly;

        private static bool IsAlarmUnknown(AxisMonitorRow row)
        {
            return !row.IsConnected || row.LastStatus == null || row.HasReadError;
        }

        private bool MatchesAxisFilter(AxisMonitorRow row)
        {
            string query = AxisSearchBox.Text.Trim();
            bool matchesName = (row.LogicalAxisName ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            return matchesName && (!_alarmFilterOnly || row.HasAlarm || IsAlarmUnknown(row));
        }

        /// <summary>只更新显示与报警汇总；未知不计为零报警。</summary>
        private void RefreshFilteredRows()
        {
            if (AxisStatusGrid == null || AxisStatusGrid.ItemsSource == null) return;
            ((System.ComponentModel.ICollectionView)AxisStatusGrid.ItemsSource).Refresh();
            int count = _axisRows.Count(MatchesAxisFilter);
            AxisStatusGrid.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
            AxisListEmptyText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AxisListEmptyText.Text = GetText(_axisRows.Count > 0 ? "轴筛选无匹配" : "轴监控映射未提供");
            AxisMatchText.Text = count == _axisRows.Count ? string.Empty : string.Format(GetText("轴筛选数量"), count, _axisRows.Count);
            int alarms = _axisRows.Count(row => row.HasAlarm && !IsAlarmUnknown(row));
            bool unknown = _axisRows.Count == 0 || _axisRows.Any(IsAlarmUnknown);
            string summary = unknown
                ? (alarms == 0 ? GetText("轴监控报警未确认") : string.Format(GetText("轴监控报警数及未确认"), alarms))
                : string.Format(GetText("轴监控报警数"), alarms);
            AlarmFilterButton.Content = _alarmFilterOnly ? string.Format(GetText("轴监控筛选中格式"), summary) : summary;
            AlarmFilterButton.ToolTip = GetText(_alarmFilterOnly ? "轴监控显示全部" : "轴监控只看报警");
            AlarmFilterButton.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(_alarmFilterOnly ? "#E7F1FE" : "#FFFFFF"));
            ClearAxisFilterButton.Visibility = AxisSearchBox.Text.Length > 0 || _alarmFilterOnly ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AxisFilterChanged(object sender, TextChangedEventArgs e) { RefreshFilteredRows(); }
        private void AlarmFilter_Click(object sender, RoutedEventArgs e) { _alarmFilterOnly = !_alarmFilterOnly; RefreshFilteredRows(); }
        private void ClearAxisFilter_Click(object sender, RoutedEventArgs e)
        {
            _alarmFilterOnly = false;
            AxisSearchBox.Clear();
            RefreshFilteredRows();
        }

        /// <summary>根据连接、轴数量、刷新时间和失败数更新页面顶部状态提示。</summary>
        private void UpdateMonitorStatusText(int failedAxisCount)
        {
            if (_axisRows.Count == 0)
            {
                MonitorStatusText.Text = GetText("轴监控映射未提供");
                return;
            }

            if (!_isCardConnected)
            {
                MonitorStatusText.Text = string.Format(
                    GetText("轴监控断开状态格式"),
                    _axisRows.Count) + ControllerFallbackStatus();
                return;
            }

            string refreshTime = _lastRefreshTime.HasValue
                ? _lastRefreshTime.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                : GetText("轴监控等待刷新");
            MonitorStatusText.Text = string.Format(
                GetText("轴监控连接状态格式"),
                _axisRows.Count,
                failedAxisCount,
                refreshTime) + ControllerFallbackStatus() + (GetText("轴监控读取失败") == "读取失败" ? " · 界面轮次完成时间；设备采样时间/逐字段质量未提供" : " · UI round completion; device sample time / field quality not provided");
        }

        /// <summary>存在控制器回退行时说明来源；语言刷新只重绘文字，不采集设备。</summary>
        private string ControllerFallbackStatus()
        {
            return _axisRows.Any(row => row.IsControllerFallback) ? " · " + GetText("轴监控未配置物理轴") : string.Empty;
        }

        /// <summary>按中文资源键读取当前语言对应的文字。</summary>
        private string GetText(string resourceKey)
        {
            object value = FindResource(resourceKey);
            return value == null ? resourceKey : value.ToString();
        }
    }
}
