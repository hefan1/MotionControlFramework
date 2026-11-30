using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;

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
        private readonly List<AppliedStationRow> _appliedStations = new List<AppliedStationRow>();

        private sealed class AppliedStationRow
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public string TaskName { get; set; }
            public string Mode { get; set; }
            public string State { get; set; }
            public string Step { get; set; }
            public string Reason { get; set; }
        }

        private Border CreateAppliedStationsCard()
        {
            var content = new Grid();
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _appliedStationsTitle = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center };
            _appliedStationsCount = new TextBlock { Foreground = Brush("#596B7D"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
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
            _appliedStationsGrid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false,
                CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
                SelectionMode = DataGridSelectionMode.Single, MinRowHeight = 38, MaxHeight = 390 };
            _appliedStationsGrid.SelectionChanged += (sender, args) => RefreshAppliedStationDetail();
            _appliedStationsGrid.Columns.Add(new DataGridTextColumn { Header = "工位", Binding = new Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            _appliedStationsGrid.Columns.Add(new DataGridTextColumn { Header = "状态", Binding = new Binding("State"), Width = new DataGridLength(90) });
            _appliedStationsGrid.Columns.Add(new DataGridTextColumn { Header = "步骤", Binding = new Binding("Step"), Width = new DataGridLength(85) });
            _appliedStationsGrid.Columns.Add(new DataGridTextColumn { Header = "等待 / 原因", Binding = new Binding("Reason"), Width = new DataGridLength(1.1, DataGridLengthUnitType.Star) });
            columns.Children.Add(_appliedStationsGrid);
            _appliedStationsDetail = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush("#40536A") };
            var detailCard = new Border { Child = _appliedStationsDetail, Padding = new Thickness(14),
                Background = Brush("#F7F9FC"), BorderBrush = Brush("#D8E2EE"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Top, MinHeight = 140 };
            Grid.SetColumn(detailCard, 2); columns.Children.Add(detailCard);
            Grid.SetRow(columns, 1); content.Children.Add(columns);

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
            _appliedStationsTitle.Text = PageText("已应用工位 · 只读", "Applied stations · read only");
            _appliedStationSearch.ToolTip = PageText("查找工位或任务", "Find station or task");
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
                    _appliedStationsDetail.Text = PageText("尚未应用设备任务清单。请在任务配置页完成应用。",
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
                foreach (StationTaskConfiguration station in applied.Machine.Stations ?? new List<StationTaskConfiguration>())
                {
                    string taskName = station.TaskId != null && names.TryGetValue(station.TaskId, out var found)
                        ? (string.IsNullOrWhiteSpace(found) ? station.TaskId : found) : station.TaskId;
                    bool missingTask = station.TaskId == null || !names.ContainsKey(station.TaskId);
                    _appliedStations.Add(new AppliedStationRow
                    {
                        Id = station.StationId,
                        Name = string.IsNullOrWhiteSpace(station.Name) ? station.StationId : station.Name,
                        TaskName = taskName,
                        Mode = station.Mode == StationTaskMode.Cyclic ? PageText("循环", "Cyclic")
                            : station.Mode == StationTaskMode.OnRequest ? PageText("请求触发", "On request") : PageText("单次", "Once"),
                        State = PageText("未读取", "Not loaded"),
                        Step = "—",
                        Reason = !station.Enabled ? PageText("配置未启用", "Disabled in configuration")
                            : missingTask ? PageText("任务定义缺失，需检查配置", "Task definition missing; inspect configuration")
                            : PageText("尚无运行反馈", "No runtime feedback")
                    });
                }
                if (_appliedStations.Count == 0)
                    _appliedStationsDetail.Text = PageText("已应用清单没有生产工位；初始化任务不计入生产工位。",
                        "The applied manifest has no production stations; initialization is a separate task.");
            }
            catch (Exception error)
            {
                _appliedStations.Clear();
                _appliedStationsDetail.Text = PageText("已应用工位配置读取失败：", "Unable to read applied stations: ")
                    + error.GetBaseException().Message;
            }
            FilterAppliedStations();
        }

        private void FilterAppliedStations()
        {
            if (_appliedStationsGrid == null) return;
            string query = _appliedStationSearch.Text.Trim();
            var visible = _appliedStations.Where(row => query.Length == 0
                || ContainsAppliedText(row.Name, query) || ContainsAppliedText(row.Id, query)
                || ContainsAppliedText(row.TaskName, query)).ToArray();
            _appliedStationsGrid.ItemsSource = visible;
            _appliedStationsCount.Text = string.Format(PageText("{0} / {1} 个工位", "{0} / {1} stations"),
                visible.Length, _appliedStations.Count);
            if (visible.Length > 0) _appliedStationsGrid.SelectedIndex = 0;
            else if (_appliedStations.Count > 0)
                _appliedStationsDetail.Text = PageText("没有符合当前查找条件的工位。", "No stations match the search.");
        }

        private void RefreshAppliedStationDetail()
        {
            if (!(_appliedStationsGrid.SelectedItem is AppliedStationRow row)) return;
            _appliedStationsDetail.Text = row.Name + " [" + row.Id + "]\n"
                + PageText("任务：", "Task: ") + (row.TaskName ?? PageText("未配置", "Not configured")) + "\n"
                + PageText("运行方式：", "Run mode: ") + row.Mode + "\n"
                + PageText("状态：未读取。读取设备流程后，才显示当前步骤、等待和反馈。",
                    "State: not loaded. Load the equipment flow to see the current step, waits and feedback.");
        }

        private static bool ContainsAppliedText(string text, string query)
        { return text != null && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0; }
    }
}
