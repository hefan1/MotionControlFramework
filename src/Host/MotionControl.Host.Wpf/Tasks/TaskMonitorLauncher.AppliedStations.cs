using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.Host.Wpf.Tasks
{
    /// <summary>未读取执行会话时，只展示磁盘上已应用的工位目录；不读取草稿或推断现场反馈。</summary>
    internal sealed partial class TaskMonitorLauncher
    {
        private Border _appliedStationsCard;
        private DataGrid _appliedStationsGrid;
        private TextBox _appliedStationSearch;
        private TextBlock _appliedStationsTitle;
        private TextBlock _appliedStationsCount;
        private TextBlock _appliedStationsDetail;
        private Button _appliedRefreshButton;
        private Expander _appliedSourceExpander;
        private TextBlock _appliedSelectedName;
        private TextBlock _appliedSelectedState;
        private TextBlock _appliedSelectedStep;
        private TextBlock _appliedSelectedReason;
        private TextBlock _appliedSelectedSource;
        private TextBlock _appliedFilterNotice;
        private StackPanel _appliedSelectedFields;
        private readonly Button[] _appliedFilterButtons = new Button[4];
        private int _appliedFilterIndex;
        private string _selectedAppliedStationId;
        private string _appliedStationsIssue;
        private IReadOnlyDictionary<string, TaskDefinition> _appliedTaskLibrary = new Dictionary<string, TaskDefinition>();
        private Expander _appliedStepsExpander;
        private TextBlock _appliedStepsNotice;
        private TreeView _appliedStepsTree;
        private readonly List<AppliedStationRow> _appliedStations = new List<AppliedStationRow>();

        private sealed class AppliedStationRow
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public string TaskId { get; set; }
            public string TaskName { get; set; }
            public string Mode { get; set; }
            public bool Enabled { get; set; }
            public string State { get; set; }
            public string Step { get; set; }
            public string Reason { get; set; }
        }

        private Border CreateAppliedStationsCard()
        {
            var content = new Grid();
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _appliedStationsTitle = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center };
            _appliedStationsCount = new TextBlock { Foreground = Brush("#596B7D"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            _appliedRefreshButton = new Button { Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(8, 0, 0, 0),
                MinHeight = 30 };
            _appliedRefreshButton.Click += (sender, args) => RefreshAppliedStations();
            _appliedRefreshButton.Content = PageText("刷新工位", "Refresh stations");
            _appliedRefreshButton.ToolTip = PageText("重新读取已应用工位配置；不启动设备，也不清除报警。",
                "Reload applied station configuration; does not start equipment or clear alarms.");
            DockPanel.SetDock(_appliedRefreshButton, Dock.Right);
            toolbar.Children.Add(_appliedRefreshButton);
            _appliedStationSearch = new TextBox { Width = 215, MinHeight = 30, Padding = new Thickness(7, 4, 7, 4),
                VerticalContentAlignment = VerticalAlignment.Center };
            _appliedStationSearch.TextChanged += (sender, args) => FilterAppliedStations();
            DockPanel.SetDock(_appliedStationSearch, Dock.Right);
            toolbar.Children.Add(_appliedStationSearch);
            toolbar.Children.Add(_appliedStationsTitle);
            toolbar.Children.Add(_appliedStationsCount);
            content.Children.Add(toolbar);

            var columns = new Grid();
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var list = new Grid();
            list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            list.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            for (int index = 0; index < _appliedFilterButtons.Length; index++)
            {
                int selected = index;
                var button = new Button { Padding = new Thickness(9, 5, 9, 5),
                    Margin = new Thickness(0, 0, 5, 0), MinHeight = 30 };
                button.Click += (sender, args) => { _appliedFilterIndex = selected; FilterAppliedStations(); };
                _appliedFilterButtons[index] = button;
                filters.Children.Add(button);
            }
            list.Children.Add(filters);
            _appliedStationsGrid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false,
                CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
                SelectionMode = DataGridSelectionMode.Single, MinRowHeight = 38, MaxHeight = 520 };
            _appliedStationsGrid.SelectionChanged += (sender, args) => RefreshAppliedStationDetail();
            _appliedStationsGrid.Columns.Add(new DataGridTextColumn { Header = "工位", Binding = new Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            _appliedStationsGrid.Columns.Add(new DataGridTextColumn { Header = "状态", Binding = new Binding("State"), Width = new DataGridLength(90) });
            _appliedStationsGrid.Columns.Add(new DataGridTextColumn { Header = "步骤", Binding = new Binding("Step"), Width = new DataGridLength(85) });
            _appliedStationsGrid.Columns.Add(new DataGridTextColumn { Header = "等待 / 原因", Binding = new Binding("Reason"), Width = new DataGridLength(1.1, DataGridLengthUnitType.Star) });
            Grid.SetRow(_appliedStationsGrid, 1); list.Children.Add(_appliedStationsGrid);
            columns.Children.Add(list);
            var detailContent = new StackPanel();
            _appliedStationsDetail = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush("#40536A") };
            detailContent.Children.Add(_appliedStationsDetail);
            _appliedSelectedFields = new StackPanel { Visibility = Visibility.Collapsed };
            _appliedSelectedName = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap };
            _appliedSelectedState = new TextBlock { Foreground = Brush("#845B0A"),
                Background = Brush("#FFF5D9"), Padding = new Thickness(6, 3, 6, 3),
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 9, 0, 0) };
            _appliedSelectedStep = new TextBlock { FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 0) };
            _appliedSelectedReason = new TextBlock { Foreground = Brush("#596B7D"),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 0) };
            _appliedFilterNotice = new TextBlock { Foreground = Brush("#596B7D"),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 0), Visibility = Visibility.Collapsed };
            _appliedSelectedSource = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 4, 0, 0) };
            _appliedSelectedFields.Children.Add(_appliedSelectedName);
            _appliedSelectedFields.Children.Add(_appliedSelectedState);
            _appliedSelectedFields.Children.Add(_appliedSelectedStep);
            _appliedSelectedFields.Children.Add(_appliedSelectedReason);
            _appliedSelectedFields.Children.Add(_appliedFilterNotice);
            _appliedSourceExpander = new Expander { Header = PageText("执行来源与位置", "Source and position"),
                Content = _appliedSelectedSource, Margin = new Thickness(0, 12, 0, 0) };
            _appliedSelectedFields.Children.Add(_appliedSourceExpander);
            detailContent.Children.Add(_appliedSelectedFields);
            var detailCard = new Border { Child = detailContent, Padding = new Thickness(14),
                Background = Brush("#F7F9FC"), BorderBrush = Brush("#D8E2EE"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Top, MinHeight = 140 };
            Grid.SetColumn(detailCard, 2); columns.Children.Add(detailCard);
            Grid.SetRow(columns, 1); content.Children.Add(columns);

            _appliedStepsNotice = new TextBlock { TextWrapping = TextWrapping.Wrap,
                Foreground = Brush("#596B7D"), Margin = new Thickness(0, 0, 0, 7) };
            _appliedStepsTree = new TreeView { MaxHeight = 260 };
            var stepTemplate = new HierarchicalDataTemplate(typeof(TaskStepRow))
            { ItemsSource = new Binding("Children") };
            var stepLabel = new FrameworkElementFactory(typeof(StackPanel));
            stepLabel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            var stepNumber = new FrameworkElementFactory(typeof(TextBlock));
            stepNumber.SetBinding(TextBlock.TextProperty, new Binding("Number"));
            stepNumber.SetValue(TextBlock.WidthProperty, 38.0);
            stepLabel.AppendChild(stepNumber);
            var stepName = new FrameworkElementFactory(typeof(TextBlock));
            stepName.SetBinding(TextBlock.TextProperty, new Binding("Name"));
            stepLabel.AppendChild(stepName);
            stepTemplate.VisualTree = stepLabel;
            _appliedStepsTree.ItemTemplate = stepTemplate;
            var stepContent = new StackPanel();
            stepContent.Children.Add(_appliedStepsNotice);
            stepContent.Children.Add(_appliedStepsTree);
            _appliedStepsExpander = new Expander { Content = stepContent, Margin = new Thickness(0, 10, 0, 0),
                Padding = new Thickness(9, 7, 9, 7), Background = Brush("#FFFFFF"),
                BorderBrush = Brush("#D8E2EE"), BorderThickness = new Thickness(1) };
            Grid.SetRow(_appliedStepsExpander, 2); content.Children.Add(_appliedStepsExpander);

            _appliedStationsCard = new Border { Child = content, Background = Brush("#FFFFFF"),
                BorderBrush = Brush("#D8E2EE"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5), Padding = new Thickness(14),
                VerticalAlignment = VerticalAlignment.Top };
            return _appliedStationsCard;
        }

        /// <summary>读取已应用文件；待恢复应用、损坏配置均显示错误，不回退到编辑草稿。</summary>
        private void RefreshAppliedStations()
        {
            if (_appliedStationsGrid == null) return;
            _appliedStations.Clear();
            _appliedTaskLibrary = new Dictionary<string, TaskDefinition>();
            _appliedStationsIssue = null;
            _appliedStationsTitle.Text = PageText("工位列表", "Stations");
            _appliedStationSearch.ToolTip = PageText("查找工位或任务", "Find station or task");
            _appliedRefreshButton.Content = PageText("刷新工位", "Refresh stations");
            _appliedRefreshButton.ToolTip = PageText("重新读取已应用工位配置；不启动设备，也不清除报警。",
                "Reload applied station configuration; does not start equipment or clear alarms.");
            _appliedSourceExpander.Header = PageText("执行来源与位置", "Source and position");
            _appliedStationsGrid.Columns[0].Header = PageText("工位", "Station");
            _appliedStationsGrid.Columns[1].Header = PageText("状态", "State");
            _appliedStationsGrid.Columns[2].Header = PageText("步骤", "Step");
            _appliedStationsGrid.Columns[3].Header = PageText("等待 / 原因", "Wait / reason");
            try
            {
                var workspace = new TaskWorkspaceStore(_store);
                workspace.RequireNoPendingApply(_machineId);
                string machineFile = Path.Combine(_store.GetMachineDirectory(_machineId), "Parameters", "TaskMachine.json");
                if (!File.Exists(machineFile))
                {
                    _appliedStationsIssue = PageText("尚未应用设备任务清单。请在任务配置页完成应用。",
                        "No equipment task manifest has been applied. Apply it on the task configuration page.");
                    FilterAppliedStations();
                    return;
                }
                var applied = workspace.Load(_machineId, useDraft: false);
                if (!string.Equals(applied.Machine?.MachineId, _machineId, StringComparison.Ordinal))
                    throw new InvalidDataException(PageText("已应用清单的设备编号与当前设备不一致。",
                        "The applied manifest belongs to another machine."));
                var names = applied.Tasks.Where(item => item.Definition != null && !string.IsNullOrWhiteSpace(item.Definition.TaskId))
                    .ToDictionary(item => item.Definition.TaskId, item => item.Definition.Name, StringComparer.OrdinalIgnoreCase);
                _appliedTaskLibrary = applied.Tasks.Where(item => item.Definition != null && !string.IsNullOrWhiteSpace(item.Definition.TaskId))
                    .ToDictionary(item => item.Definition.TaskId, item => item.Definition, StringComparer.OrdinalIgnoreCase);
                foreach (StationTaskConfiguration station in applied.Machine.Stations ?? new List<StationTaskConfiguration>())
                {
                    string taskName = station.TaskId != null && names.TryGetValue(station.TaskId, out var found)
                        ? (string.IsNullOrWhiteSpace(found) ? station.TaskId : found) : station.TaskId;
                    bool missingTask = station.TaskId == null || !names.ContainsKey(station.TaskId);
                    _appliedStations.Add(new AppliedStationRow
                    {
                        Id = station.StationId,
                        Name = string.IsNullOrWhiteSpace(station.Name) ? station.StationId : station.Name,
                        TaskId = station.TaskId,
                        TaskName = taskName,
                        Enabled = station.Enabled,
                        Mode = station.Mode == StationTaskMode.Cyclic ? PageText("循环", "Cyclic")
                            : station.Mode == StationTaskMode.OnRequest ? PageText("请求触发", "On request") : PageText("单次", "Once"),
                        State = station.Enabled ? PageText("反馈未确认", "Feedback unconfirmed")
                            : PageText("不参与", "Not participating"),
                        Step = "—",
                        Reason = !station.Enabled ? PageText("配置未启用", "Disabled in configuration")
                            : missingTask ? PageText("任务定义缺失，需检查配置", "Task definition missing; inspect configuration")
                            : PageText("设备流程未读取", "Equipment flow not loaded")
                    });
                }
                if (_appliedStations.Count == 0)
                    _appliedStationsIssue = PageText("已应用清单没有生产工位；初始化任务不计入生产工位。",
                        "The applied manifest has no production stations; initialization is a separate task.");
            }
            catch (Exception error)
            {
                _appliedStations.Clear();
                _appliedTaskLibrary = new Dictionary<string, TaskDefinition>();
                _appliedStationsIssue = PageText("已应用工位配置读取失败：", "Unable to read applied stations: ")
                    + error.GetBaseException().Message;
            }
            FilterAppliedStations();
        }

        private void FilterAppliedStations()
        {
            if (_appliedStationsGrid == null) return;
            string query = _appliedStationSearch.Text.Trim();
            string selectedId = _selectedAppliedStationId;
            // 未读取执行会话时，启用工位的反馈待确认；禁用工位不参与，也不算待处理。
            var visible = _appliedStations.Where(row => (_appliedFilterIndex == 0
                || _appliedFilterIndex == 1 && row.Enabled) && (query.Length == 0
                || ContainsAppliedText(row.Name, query) || ContainsAppliedText(row.Id, query)
                || ContainsAppliedText(row.TaskName, query))).ToArray();
            _appliedStationsGrid.ItemsSource = visible;
            _appliedStationsCount.Text = string.Format(PageText("{0} / {1} 个工位", "{0} / {1} stations"),
                visible.Length, _appliedStations.Count);
            UpdateAppliedFilterLabels();
            if (selectedId == null || !_appliedStations.Any(row => string.Equals(row.Id, selectedId, StringComparison.Ordinal)))
                selectedId = visible.FirstOrDefault()?.Id ?? _appliedStations.FirstOrDefault()?.Id;
            _selectedAppliedStationId = selectedId;
            var selectedVisible = visible.FirstOrDefault(row => string.Equals(row.Id, selectedId, StringComparison.Ordinal));
            if (selectedVisible != null) _appliedStationsGrid.SelectedItem = selectedVisible;
            RenderAppliedStationDetail(visible.Any(row => string.Equals(row.Id, selectedId, StringComparison.Ordinal)));
        }

        private void RefreshAppliedStationDetail()
        {
            if (!(_appliedStationsGrid.SelectedItem is AppliedStationRow row)) return;
            _selectedAppliedStationId = row.Id;
            RenderAppliedStationDetail(true);
        }

        private void UpdateAppliedFilterLabels()
        {
            string[] names = { PageText("全部", "All"), PageText("需处理", "Needs attention"),
                PageText("等待", "Waiting"), PageText("运行", "Running") };
            int[] counts = { _appliedStations.Count, _appliedStations.Count(row => row.Enabled), 0, 0 };
            for (int index = 0; index < _appliedFilterButtons.Length; index++)
            {
                var button = _appliedFilterButtons[index];
                button.Content = names[index] + " " + counts[index];
                button.Background = Brush(index == _appliedFilterIndex ? "#E7F1FE" : "#FFFFFF");
                button.BorderBrush = Brush(index == _appliedFilterIndex ? "#8BB6E3" : "#CFDAE7");
                button.Foreground = Brush(index == _appliedFilterIndex ? "#14558D" : "#40536A");
            }
        }

        private void RenderAppliedStationDetail(bool selectedVisible)
        {
            var row = _appliedStations.FirstOrDefault(item => string.Equals(item.Id, _selectedAppliedStationId, StringComparison.Ordinal));
            _appliedSelectedFields.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
            _appliedStationsDetail.Visibility = row == null ? Visibility.Visible : Visibility.Collapsed;
            if (row == null)
            {
                _appliedStationsDetail.Text = _appliedStationsIssue ?? PageText("没有可显示的工位。", "No station to display.");
                _appliedStepsExpander.Visibility = Visibility.Collapsed;
                return;
            }
            _appliedSelectedName.Text = row.Name;
            _appliedSelectedState.Text = row.State;
            _appliedSelectedStep.Text = row.Enabled
                ? PageText("当前步骤：未提供", "Current step: unavailable")
                : PageText("当前步骤：不参与", "Current step: not participating");
            _appliedSelectedReason.Text = row.Enabled
                ? row.Reason + PageText("；运行反馈未确认。", "; runtime feedback is unconfirmed.")
                : row.Reason;
            _appliedSelectedSource.Text = PageText("任务：", "Task: ") + (row.TaskName ?? PageText("未配置", "Not configured")) + "\n"
                + PageText("运行方式：", "Run mode: ") + row.Mode + "\n"
                + PageText("实际位置：未读取", "Actual position: not read");
            _appliedFilterNotice.Text = PageText("所选工位不符合当前筛选，仍显示其详情。",
                "The selected station is outside the current filter; its details remain visible.");
            _appliedFilterNotice.Visibility = selectedVisible ? Visibility.Collapsed : Visibility.Visible;
            RefreshAppliedSteps(row);
        }

        private void RefreshAppliedSteps(AppliedStationRow row)
        {
            _appliedStepsExpander.Visibility = Visibility.Visible;
            _appliedStepsExpander.Header = PageText("查看任务步骤 · ", "View task steps · ")
                + (row.TaskName ?? PageText("未配置", "Not configured"));
            _appliedStepsNotice.Text = PageText("仅查看已应用任务定义；设备流程尚未读取，不代表当前执行位置。",
                "Applied task definition only. The equipment flow is not loaded; these are not current execution positions.");
            try
            {
                // 任务显示名称未必等于稳定标识，步骤按工位配置的 TaskId 查找。
                _appliedStepsTree.ItemsSource = row.TaskId != null && _appliedTaskLibrary.ContainsKey(row.TaskId)
                    ? TaskStepTree.Build(row.TaskId, _appliedTaskLibrary) : null;
                if (_appliedStepsTree.ItemsSource == null)
                    _appliedStepsNotice.Text += PageText(" 任务定义缺失。", " Task definition is missing.");
            }
            catch (Exception error)
            {
                _appliedStepsTree.ItemsSource = null;
                _appliedStepsNotice.Text += " " + PageText("无法读取步骤：", "Unable to read steps: ")
                    + error.GetBaseException().Message;
            }
        }

        private static bool ContainsAppliedText(string text, string query)
        { return text != null && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0; }
    }
}
