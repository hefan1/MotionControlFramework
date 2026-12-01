using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.TaskEngine.Wpf.Views
{
    /// <summary>工位清单的搜索和状态筛选，只使用工位行和已加载的任务名称。</summary>
    public partial class TaskMonitorView
    {
        /// <summary>按运行状态决定筛选项，不比较界面文字。</summary>
        private enum StationFilter { All, Running, Waiting, Attention }

        /// <summary>用同一个视图保留刷新前的行对象与选中项。</summary>
        private ICollectionView _stationListView;
        /// <summary>按固定顺序显示筛选入口和匹配数量。</summary>
        private readonly Dictionary<StationFilter, RadioButton> _stationFilterButtons =
            new Dictionary<StationFilter, RadioButton>();
        /// <summary>现用状态筛选。搜索工位和任务时继续应用此筛选。</summary>
        private StationFilter _stationFilter;
        /// <summary>保留正在查看的工位；筛选移除列表行时，右侧仍跟踪此工位的真实反馈。</summary>
        private TaskStationRow _viewedStation;

        /// <summary>绑定只读视图。所有过滤操作都留在当前页。</summary>
        private void InitializeStationFilters()
        {
            _stationListView = CollectionViewSource.GetDefaultView(_stations);
            _stationListView.Filter = item => IsStationVisible((TaskStationRow)item);
            foreach (StationFilter filter in new[] { StationFilter.All, StationFilter.Attention, StationFilter.Waiting, StationFilter.Running })
            {
                var button = new RadioButton { Tag = filter, Margin = new Thickness(0, 3, 5, 3),
                    Style = (Style)FindResource("StationStatusFilter"), IsChecked = filter == StationFilter.All };
                button.Checked += StationFilterChanged;
                StationFilters.Children.Add(button);
                _stationFilterButtons.Add(filter, button);
            }
            RefreshStationFilters();
        }

        /// <summary>列表列定义在控件树之外，随界面语言显式刷新。</summary>
        private void UpdateStationColumnHeaders()
        {
            StationNameColumn.Header = T("工位");
            StationStateColumn.Header = T("状态");
            StationStepColumn.Header = T("步骤");
            StationReasonColumn.Header = T("等待 / 原因");
        }

        /// <summary>切换筛选条件，保留正在查看的工位。</summary>
        private void StationFilterChanged(object sender, RoutedEventArgs e)
        {
            _stationFilter = (StationFilter)((RadioButton)sender).Tag;
            RefreshStationFilters();
        }

        /// <summary>搜索只过滤已经显示的配置名称，不读取其他文件或访问控制器。</summary>
        private void StationSearchChanged(object sender, TextChangedEventArgs e) { RefreshStationFilters(); }

        /// <summary>正常轮询时仅在筛选结果确实变化时刷新列表，避免反复重建选择。</summary>
        private void RefreshStationFilters()
        {
            if (_stationListView == null) return;
            string query = StationSearchBox.Text.Trim();
            var listed = _stations.Where(row => MatchesStationSearch(row, query)).ToList();
            foreach (var pair in _stationFilterButtons)
                pair.Value.Content = T(FilterLabel(pair.Key)) + " · " + listed.Count(row => MatchesStationFilter(row, pair.Key));
            if (!_stationListView.Cast<TaskStationRow>().SequenceEqual(_stations.Where(IsStationVisible)))
                _stationListView.Refresh();
            if (_viewedStation != null && IsStationVisible(_viewedStation) && StationsGrid.SelectedItem == null)
                StationsGrid.SelectedItem = _viewedStation;
            int matchingCount = listed.Count(row => MatchesStationFilter(row, _stationFilter));
            bool includesInitialization = _showStepDebug && _snapshot?.Initialization != null;
            StationMatchCount.Text = matchingCount + " / " + _stations.Count
                + (includesInitialization
                    ? (_guidanceEnglish ? " entries (includes initialization)" : " 项（含初始化）")
                    : (_guidanceEnglish ? " stations" : " 个工位"));
            StationEmptyText.Text = _stations.Count == 0
                ? _showStepDebug
                    ? (_guidanceEnglish ? "No station or initialization task is configured." : "未配置工位或初始化任务。")
                    : (_guidanceEnglish ? "No production station is configured. Initialization is a separate task." : "未配置生产工位；初始化任务单独管理。")
                : (_guidanceEnglish ? "No stations match the current filters." : "没有符合当前筛选的工位。");
            StationEmptyText.Visibility = matchingCount == 0 ? Visibility.Visible : Visibility.Collapsed;
            StationFilterNotice.Visibility = _viewedStation is TaskStationRow selected
                && (!MatchesStationSearch(selected, query) || !MatchesStationFilter(selected, _stationFilter))
                ? Visibility.Visible : Visibility.Collapsed;
            UpdateStepDebugControls();
        }

        /// <summary>保留当前工位作为查看目标，定位时只重置挡住目标的筛选。</summary>
        private void ShowStationForNavigation(TaskStationRow row)
        {
            if (IsStationVisible(row)) return;
            StationSearchBox.Clear();
            _stationFilterButtons[StationFilter.All].IsChecked = true;
            RefreshStationFilters();
        }

        /// <summary>列表仅显示匹配项；查看对象另行保存，避免把不符合筛选的选中行混入结果。</summary>
        private bool IsStationVisible(TaskStationRow row)
        {
            return MatchesStationSearch(row, StationSearchBox.Text.Trim()) && MatchesStationFilter(row, _stationFilter);
        }

        /// <summary>搜索内容与设备工艺无关，使用当前会话里已有的标识和名称。</summary>
        private bool MatchesStationSearch(TaskStationRow row, string query)
        {
            return query.Length == 0 || ContainsStationText(row.Name, query) || ContainsStationText(row.Id, query)
                || ContainsStationText(row.Snapshot.TaskId, query)
                || (row.Snapshot.TaskId != null && _session.Library.TryGetValue(row.Snapshot.TaskId, out var task)
                    && ContainsStationText(task.Name, query));
        }

        /// <summary>工位名称和任务名称均可按部分文字匹配。</summary>
        private static bool ContainsStationText(string value, string query)
        { return value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0; }

        /// <summary>故障和等待使用本工位信号。旧数据不会参与当前运行或等待计数。</summary>
        private bool MatchesStationFilter(TaskStationRow row, StationFilter filter)
        {
            if (filter == StationFilter.All) return true;
            if (_refreshFailed || !_sessionIdentityCurrent) return false;
            if (filter == StationFilter.Attention) return row.NeedsAttention;
            if (_snapshot?.State != TaskMachineState.Running) return false;
            return filter == StationFilter.Waiting ? row.HasActiveWait : row.HasActiveAction;
        }

        /// <summary>本地化仅在显示时应用，筛选值使用固定枚举。</summary>
        private static string FilterLabel(StationFilter filter)
        {
            switch (filter)
            {
                case StationFilter.Running: return "运行";
                case StationFilter.Waiting: return "等待";
                case StationFilter.Attention: return "需处理";
                default: return "全部工位";
            }
        }
    }
}
