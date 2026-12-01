using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Validation;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.TaskEngine.Wpf.Views;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    /// <summary>具体的列表步骤编辑器，原任务对象和运行会话不会被直接修改。</summary>
    public partial class TaskEditorView : UserControl
    {
        /// <summary>本次编辑独占的任务副本。</summary>
        public TaskDefinition Definition { get; private set; }
        /// <summary>尚未保存到设备草稿包的修改，同时更新可见的未保存标记。</summary>
        public bool IsDirty
        {
            get { return _isDirty; }
            private set
            {
                _isDirty = value;
                DirtyIndicator.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
                EditorDraftText.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
                if (value) ReadCurrentFlowButton.Visibility = Visibility.Collapsed;
                RefreshSourceSummary();
            }
        }
        /// <summary>调用方持有的工作区及文件快照说明，不被当作当前会话来源。</summary>
        private string _sourceSummary;
        /// <summary>只替换来源显示，不读表单、不保存或更新文件。</summary>
        public void SetSourceSummary(string summary) { _sourceSummary = summary; RefreshSourceSummary(); }
        /// <summary>只呈现所属工作区和当前会话的真实身份，不从草稿推断设备已读取。</summary>
        public void SetWorkspaceContext(string context) { WorkspaceContextText.Text = context ?? string.Empty; }
        /// <summary>文件更新成功后提示人工核对会话；跳转本身不加载任务或启动设备。</summary>
        public void ShowUpdatedNotice(string warning)
        {
            _updateWarning = warning;
            StatusText.Text = T("更新后读取提示") + (string.IsNullOrWhiteSpace(warning) ? string.Empty : "\n" + warning);
            ReadCurrentFlowButton.Visibility = Visibility.Visible;
        }
        private string _updateWarning;
        /// <summary>当前编辑副本的dirty状态优先于上次完整工作区保存时间。</summary>
        private void RefreshSourceSummary()
        {
            if (EditorSourceSummaryText == null) return;
            TaskVersionText.Text = string.Format(T("任务活动时限格式"), Definition.Root.TimeoutMs)
                + " · " + T("草稿基准版本") + " R" + Definition.Revision;
            EditorSourceSummaryText.Text = (_language == "en-US"
                ? "Current task draft: " + Definition.TaskId + " R" + Definition.Revision + (IsDirty ? " · unsaved task edits" : " · no pending task edits")
                : "当前任务草稿：" + Definition.TaskId + " R" + Definition.Revision + (IsDirty ? " · 当前任务有未保存修改" : " · 当前任务无待保存编辑"))
                + "\n" + (_sourceSummary ?? (_language == "en-US" ? "Workspace / file snapshot / current session metadata not provided." : "工作区 / 文件快照 / 当前会话元数据未提供。"));
        }
        /// <summary>编辑副本的未保存状态。</summary>
        private bool _isDirty;
        /// <summary>保存草稿时通知所属任务配置页持久化完整草稿包。</summary>
        public event EventHandler DraftSaved;
        /// <summary>请求所属工作区保存、检查整机任务并更新任务文件；编辑器自身不写运行文件。</summary>
        public event EventHandler CheckAndUpdateRequested;
        /// <summary>请求所属页面导出包含当前未保存任务的设备任务备份。</summary>
        public event EventHandler BackupExportRequested;
        /// <summary>请求所属页面打开完整工作区备份与恢复入口。</summary>
        public event EventHandler BackupRestoreRequested;
        /// <summary>请求 Host 显示当前任务运行页，不更改会话。</summary>
        public event EventHandler ReadCurrentFlowRequested;
        /// <summary>返回所属任务配置页。</summary>
        public event EventHandler BackRequested;
        /// <summary>请求 Host 只读定位已有页面。</summary>
        public event EventHandler<TaskReferenceEventArgs> ReferenceRequested;
        /// <summary>编辑用的最新轴、IO、变量和示教点目录。</summary>
        private TaskResourceCatalog _catalog;
        /// <summary>按当前设备配置重新读取任务资源目录。</summary>
        private readonly Func<TaskResourceCatalog> _loadCurrentCatalog;
        /// <summary>供子任务引用校验使用的其他定义。</summary>
        private readonly List<TaskDefinition> _others;
        private readonly DeviceActionRegistry _actions;
        /// <summary>当前界面语言。</summary>
        private string _language = "zh-CN";
        /// <summary>当前选择节点及树行。</summary>
        private TaskNode _selected;
        /// <summary>当前选中树行，用于无效输入时恢复选择。</summary>
        private TreeViewItem _selectedItem;
        /// <summary>创建控件或恢复选择期间不产生编辑修改。</summary>
        private bool _building;
        /// <summary>超出当前表单能力的既有节点只读保留，不能用默认参数覆盖。</summary>
        private bool _readOnlyDetails;
        /// <summary>树行显示序号与稳定 ID 分开，用于修改动作名称后刷新行文字。</summary>
        private readonly Dictionary<string, string> _rowPrefixes = new Dictionary<string, string>();
        /// <summary>最近保存的定义快照，离开时兜底检查未被控件事件标记的改动。</summary>
        private string _savedDefinitionJson;
        /// <summary>当前具体表单字段，键名与读取方法直接对应。</summary>
        private readonly Dictionary<string, FrameworkElement> _fields = new Dictionary<string, FrameworkElement>();
        /// <summary>允许下一相邻简单字段使用的当前双列表单行。</summary>
        private Grid _parameterRow;
        /// <summary>导航只引用当前工作区条目，切换仍由所属配置页处理未保存草稿。</summary>
        private IReadOnlyList<TaskWorkspaceTask> _navigatorTasks;
        private Func<string, bool> _openNavigatorTask;
        private bool _updatingTaskNavigator;

        /// <summary>复制定义后建立列表，并保留重新读取当前设备资源目录的入口；构造不运行任何步骤。</summary>
        public TaskEditorView(TaskDefinition definition, TaskResourceCatalog catalog,
            Func<TaskResourceCatalog> loadCurrentCatalog, IEnumerable<TaskDefinition> others,
            DeviceActionRegistry actions = null)
        {
            Definition = TaskEditorNodes.CopyTask(definition);
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _loadCurrentCatalog = loadCurrentCatalog ?? throw new ArgumentNullException(nameof(loadCurrentCatalog));
            _others = others.ToList();
            _actions = actions;
            InitializeComponent(); UpdateHeaders(); IssuesGrid.Visibility = Visibility.Collapsed; _building = true; TaskNameBox.Text = Definition.Name; _building = false;
            AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(ContentChanged));
            AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler(ChoiceChanged));
            AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(ToggleChanged));
            AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(ToggleChanged));
            AddHandler(Button.ClickEvent, new RoutedEventHandler(DetailAction));
            RebuildTree(TaskEditorNodes.Children(Definition.Root).FirstOrDefault()?.Id ?? Definition.Root.Id);
            RefreshSourceSummary();
            _savedDefinitionJson = TaskDefinitionJson.Serialize(Definition);
        }

        /// <summary>提供当前工程任务列表；独立编辑器未提供时保持原有两栏。</summary>
        internal void SetTaskNavigator(IEnumerable<TaskWorkspaceTask> tasks, Func<string, bool> openTask)
        {
            _navigatorTasks = tasks.ToList();
            _openNavigatorTask = openTask;
            RefreshTaskNavigator();
            UpdateTaskNavigatorLayout(EditorWorkspace.ActualWidth);
        }

        private void EditorWorkspace_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateTaskNavigatorLayout(e.NewSize.Width);
        }

        /// <summary>窗口太窄时保留返回任务库入口，避免挤压步骤和参数。</summary>
        private void UpdateTaskNavigatorLayout(double width)
        {
            bool show = _navigatorTasks != null && width >= 950;
            EditorTaskColumn.Width = new GridLength(show ? 190 : 0);
            EditorTaskGap.Width = new GridLength(show ? 12 : 0);
            EditorTaskNavigator.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void EditorTaskSearchChanged(object sender, TextChangedEventArgs e)
        {
            if (_navigatorTasks != null) RefreshTaskNavigator();
        }

        /// <summary>搜索只过滤显示，不改变当前任务或工作区。</summary>
        private void RefreshTaskNavigator()
        {
            string query = (EditorTaskSearch.Text ?? string.Empty).Trim();
            var visible = _navigatorTasks.Where(task => query.Length == 0
                || (task.Definition.Name ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                || (task.Definition.TaskId ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                || (task.FileName ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            _updatingTaskNavigator = true;
            try
            {
                EditorTaskList.ItemsSource = visible;
                EditorTaskList.SelectedItem = visible.FirstOrDefault(task => string.Equals(task.Definition.TaskId, Definition.TaskId, StringComparison.OrdinalIgnoreCase));
            }
            finally { _updatingTaskNavigator = false; }
        }

        /// <summary>切换通过配置页已有的草稿确认和保存入口；取消时恢复原选择。</summary>
        private void EditorTaskSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingTaskNavigator || !(EditorTaskList.SelectedItem is TaskWorkspaceTask task)
                || string.Equals(task.Definition.TaskId, Definition.TaskId, StringComparison.OrdinalIgnoreCase)) return;
            bool opened = false;
            try { opened = _openNavigatorTask != null && _openNavigatorTask(task.Definition.TaskId); }
            catch (Exception error) { StatusText.Text = error.GetBaseException().Message; }
            if (!opened) RefreshTaskNavigator();
        }
        /// <summary>切换语言前提交有效字段；无效输入仍原样保留，避免语言切换丢数据。</summary>
        public void SetLanguage(string language)
        {
            _language = language; TaskEditingUi.SetLanguage(this, language);
            if (ReadCurrentFlowButton.Visibility == Visibility.Visible)
                StatusText.Text = T("更新后读取提示") + (string.IsNullOrWhiteSpace(_updateWarning) ? string.Empty : "\n" + _updateWarning);
            RefreshSourceSummary();
            UpdateHeaders();
            if (TryRead()) { RebuildTree(_selected?.Id); }
        }
        /// <summary>按中文界面原文查资源。</summary>
        private string T(string text) { return TaskEditingUi.T(this, text); }
        /// <summary>用户修改输入时标记未保存，构造和选中列表不算编辑。</summary>
        private void ContentChanged(object sender, TextChangedEventArgs e)
        {
            if (!_building && !ReferenceEquals(e.OriginalSource, StepSearchBox)
                && !ReferenceEquals(e.OriginalSource, EditorTaskSearch)) IsDirty = true;
        }
        /// <summary>只把人员正在操作的下拉变化作为修改，延后显示绑定值不算编辑。</summary>
        private void ChoiceChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_building && e.OriginalSource is ComboBox box && Details.IsAncestorOf(box)
                && (box.IsKeyboardFocusWithin || box.IsMouseOver)) IsDirty = true;
        }
        /// <summary>详情中的勾选改动属于草稿修改。</summary>
        private void ToggleChanged(object sender, RoutedEventArgs e)
        { if (!_building && e.OriginalSource is CheckBox box && (box.IsKeyboardFocusWithin || box.IsMouseOver)) IsDirty = true; }

        /// <summary>新增或移除子条件、联锁行也属于编辑，查看关联对象不算修改。</summary>
        private void DetailAction(object sender, RoutedEventArgs e)
        {
            var button = e.OriginalSource as Button;
            if (_building || button == null || !Details.IsAncestorOf(button) || button.Tag is TaskReferenceEventArgs || button.Tag is TaskNode) return;
            string text = button.Content as string;
            if (text != T("查看轴手动") && text != T("查看轴映射")) IsDirty = true;
        }

        /// <summary>DataGridColumn 不继承局部资源，表头明确翻译。</summary>
        private void UpdateHeaders()
        {
            string[] labels = { "等级", "步骤", "字段", "说明" };
            for (int i = 0; i < labels.Length; i++) IssuesGrid.Columns[i].Header = T(labels[i]);
            RootSettingsButton.Content = _language == "en-US" ? "Edit task timeout and sequence" : "编辑任务时限与顺序段";
            InsertAfterButton.Content = _language == "en-US" ? "Insert after this step" : "在此步后插入";
        }
        /// <summary>读取原选择的表单后再切换到新节点；无效数值阻止切换。</summary>
        private void SelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (_building || !(e.NewValue is TreeViewItem item)) return;
            if (!TryRead()) { _building = true; if (_selectedItem != null) _selectedItem.IsSelected = true; _building = false; return; }
            _selectedItem = item;
            _selected = (TaskNode)item.Tag;
            ApplyStepSearch();
            BuildDetails();
        }
        /// <summary>从定义重新建立层次，按稳定 ID 恢复选中行。</summary>
        private void RebuildTree(string selectedId)
        {
            _building = true;
            var expandedSteps = new Dictionary<string, bool>();
            foreach (var pair in _stepItems)
                expandedSteps[pair.Key.Id] = _unfilteredExpansion.TryGetValue(pair.Value, out bool originalExpansion)
                    ? originalExpansion : pair.Value.IsExpanded;
            StepsTree.Items.Clear();
            _rowPrefixes.Clear();
            _stepItems.Clear();
            _unfilteredExpansion.Clear();
            _selectedItem = null;
            AddTree(Definition.Root, StepsTree.Items, "", selectedId, expandedSteps);
            if (_selectedItem == null) _selectedItem = (TreeViewItem)StepsTree.Items[0];
            _selectedItem.IsSelected = true; _selected = (TaskNode)_selectedItem.Tag;
            ExpandSelectedPath(Definition.Root, _selected);
            ApplyStepSearch();
            _building = false; BuildDetails();
            _selectedItem.BringIntoView();
        }
        /// <summary>每个树行直接关联原节点，层次序号只是阅读标记。</summary>
        private void AddTree(TaskNode node, ItemCollection owner, string number, string selectedId, IDictionary<string, bool> expandedSteps)
        {
            var item = new TreeViewItem { Header = CreateStepHeader(node, number), Tag = node, ToolTip = node.Id,
                IsExpanded = ReferenceEquals(node, Definition.Root) || expandedSteps.TryGetValue(node.Id, out bool expanded) && expanded,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            if (ReferenceEquals(node, Definition.Root) && node is SequenceNode)
            {
                item.Template = (ControlTemplate)FindResource("任务顺序根模板");
                item.Focusable = false;
                item.IsTabStop = false;
            }
            owner.Add(item); if (node.Id == selectedId) _selectedItem = item;
            _stepItems.Add(node, item);
            _rowPrefixes[node.Id] = number;
            int count = 0;
            foreach (TaskNode child in TaskEditorNodes.Children(node))
            {
                count++; string prefix = count.ToString();
                if (node is ConditionBranchNode branch) prefix = ReferenceEquals(child, branch.WhenTrue) ? T("成立时") : T("不成立时");
                AddTree(child, item.Items, prefix, selectedId, expandedSteps);
            }
        }
        /// <summary>搜索定位和问题定位只展开到当前对象的路径，其他复杂段保持人员的折叠状态。</summary>
        private bool ExpandSelectedPath(TaskNode current, TaskNode target)
        {
            if (ReferenceEquals(current, target)) return true;
            foreach (TaskNode child in TaskEditorNodes.Children(current))
                if (ExpandSelectedPath(child, target))
                {
                    _stepItems[current].IsExpanded = true;
                    return true;
                }
            return false;
        }
        /// <summary>保持分支标签与顺序号，动作名称下方显示类型和主要对象。</summary>
        private FrameworkElement CreateStepHeader(TaskNode node, string number)
        {
            var content = new DockPanel { Margin = new Thickness(0, 6, 8, 6) };
            if (!string.IsNullOrEmpty(number))
            {
                var position = new Border
                {
                    Style = (Style)FindResource("编辑徽标"),
                    MinWidth = 23, Height = 23, Padding = new Thickness(4, 0, 4, 0),
                    CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 10, 0),
                    Child = new TextBlock
                    {
                        Text = number, Style = (Style)FindResource("编辑徽标文字"),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                };
                DockPanel.SetDock(position, Dock.Left);
                content.Children.Add(position);
            }
            var labels = new StackPanel();
            labels.Children.Add(new TextBlock { Text = node.Name, ToolTip = node.Name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
            string description = StepDescription(node);
            labels.Children.Add(new TextBlock { Text = description, ToolTip = description, TextWrapping = TextWrapping.Wrap,
                FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0x52, 0x69, 0x87)) });
            if (node is ConditionBranchNode branch)
            {
                AddBranchCaption(labels, _language == "en-US" ? "True" : "成立", branch.WhenTrue);
                AddBranchCaption(labels, _language == "en-US" ? "False" : "不成立", branch.WhenFalse);
            }
            else if (node is ParallelGroupNode parallel)
                labels.Children.Add(new TextBlock { Text = _language == "en-US" ? parallel.Branches.Count + " branches · join when complete"
                    : parallel.Branches.Count + " 分支同时执行 · 完成后汇合", FontSize = 11, Foreground = Brushes.SlateGray });
            content.Children.Add(labels);
            return content;
        }
        /// <summary>条件段收起时仍看得见两个去向，名称很长时可悬停查看全文。</summary>
        private void AddBranchCaption(Panel panel, string label, TaskNode target)
        {
            string text = label + " → " + (target?.Name ?? (_language == "en-US" ? "Continue" : "继续后续步骤"));
            panel.Children.Add(new TextBlock { Text = text, ToolTip = text, TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0x27, 0x59, 0x88)), Margin = new Thickness(0, 3, 0, 0) });
        }
        /// <summary>当前草稿选中对象的只读路径与摘要，不参与表单解析。</summary>
        private TextBlock _selectionSummaryText;
        /// <summary>接受表单修改后刷新只读摘要，不改变已接受的草稿。</summary>
        private void RefreshSelectionSummary()
        {
            if (_selectionSummaryText == null || _selected == null) return;
            _selectionSummaryText.Text = TaskEditorSelectionSummary.Build(Definition, _selected, _language == "en-US");
            _selectionSummaryText.ToolTip = _selectionSummaryText.Text;
        }
        /// <summary>公用字段后按明确节点类型创建专属表单。</summary>
        private void BuildDetails()
        {
            _building = true; _readOnlyDetails = false; Details.Children.Clear(); _fields.Clear(); _motionRows.Clear(); _motionTargetsGrid = null;
            _parameterRow = null;
            var siblings = TaskEditorNodes.ParentList(Definition.Root, _selected);
            int selectedIndex = siblings == null ? -1 : siblings.IndexOf(_selected);
            CopyButton.IsEnabled = DeleteButton.IsEnabled = siblings != null;
            InsertAfterButton.Visibility = siblings == null ? Visibility.Collapsed : Visibility.Visible;
            UpButton.IsEnabled = selectedIndex > 0; DownButton.IsEnabled = siblings != null && selectedIndex >= 0 && selectedIndex + 1 < siblings.Count;
            RefreshStepNavigation(siblings, selectedIndex);
            StepDetailsScroll.ScrollToTop();
            try
            {
                var nameLabel = AddField("Name", "步骤名称", TaskEditingUi.Text(_selected.Name));
                nameLabel.Margin = new Thickness(0, 4, 0, 4);
                Details.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 10, 0, 0), Background = new SolidColorBrush(Color.FromRgb(0xE9, 0xEF, 0xF5)) });
                if (_selected is MoveAxisNode || _selected is MoveAxisGroupNode || _selected is CoordinatedMoveNode || _selected is AxisCommandNode) BuildMotion();
                else if (_selected is DeviceActionNode) BuildDeviceAction();
                else if (_selected is WaitInputNode || _selected is WaitOutputNode || _selected is ReadInputNode || _selected is ReadInputWordNode || _selected is WriteRecordNode || _selected is WaitAxisPositionNode || _selected is WaitExclusiveInputsNode || _selected is SetOutputNode || _selected is SetVariableNode || _selected is DelayNode) BuildSignals();
                else BuildFlow();
                if (!_fields.ContainsKey("Timeout")) AddField("Timeout", "步骤超时(ms)", TaskEditingUi.Text(_selected.TimeoutMs.ToString()));
                _selectionSummaryText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray };
                var summary = new ScrollViewer { Name = "SelectionSummaryScroll", MaxHeight = 120,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = _selectionSummaryText };
                Details.Children.Add(new Expander { Header = T("步骤路径与参数摘要"), Content = summary, Margin = new Thickness(0, 10, 0, 0),
                    Style = (Style)FindResource("编辑披露") });
                RefreshSelectionSummary();
            }
            catch (Exception error)
            {
                _readOnlyDetails = true; Details.Children.Clear(); _fields.Clear();
                Details.Children.Add(new TextBlock { Text = _selected.Name + "\n" + T("当前步骤暂时只读，原定义保留") + "\n" + error.Message, TextWrapping = TextWrapping.Wrap });
                ShowEditorError("步骤显示失败", error);
            }
            finally { _building = false; }
        }
        /// <summary>相邻的单行输入和下拉并排，复杂编辑器独占一行。字段键与控件保留供原表单读取。</summary>
        private TextBlock AddField(string key, string label, FrameworkElement control)
        {
            var text = TaskEditingUi.Label(this, label);
            text.FontSize = 12;
            _fields.Add(key, control);
            if (key == "Name" || (key == "Variable" && _selected is SetVariableNode)
                || !(control is ComboBox || control is TextBox input && !input.AcceptsReturn))
            {
                Details.Children.Add(text);
                Details.Children.Add(control);
                _parameterRow = null;
                return text;
            }
            if (_parameterRow == null || !ReferenceEquals(Details.Children[Details.Children.Count - 1], _parameterRow))
            {
                _parameterRow = new Grid();
                _parameterRow.ColumnDefinitions.Add(new ColumnDefinition());
                _parameterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                _parameterRow.ColumnDefinitions.Add(new ColumnDefinition());
                _parameterRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                _parameterRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Details.Children.Add(_parameterRow);
            }
            int column = _parameterRow.Children.Count == 0 ? 0 : 2;
            Grid.SetColumn(text, column);
            Grid.SetColumn(control, column);
            Grid.SetRow(control, 1);
            _parameterRow.Children.Add(text);
            _parameterRow.Children.Add(control);
            if (column == 2) _parameterRow = null;
            return text;
        }
        /// <summary>收纳等待类步骤的报警关联，下拉外显示实际选中的报警代码。</summary>
        private void AddTimeoutAlarmField(IEnumerable<string> codes)
        {
            AddField("Timeout", "步骤超时(ms)", TaskEditingUi.Text(_selected.TimeoutMs.ToString()));
            var selector = new TaskAlarmSelector(_catalog.AlarmDefinitions, codes,
                code => T("报警库不存在") + code, T("当前设备报警库为空，请先维护报警代码"),
                T("已关联 {0} 条报警"), T("停机报警"), T("非停机报警"), T("检查："), T("恢复："));
            var expander = new Expander
            {
                Name = "TimeoutAlarmsExpander",
                Content = selector,
                Margin = new Thickness(0, 8, 0, 4),
                Padding = new Thickness(6),
                Style = (Style)FindResource("编辑披露")
            };
            var header = new TextBlock { TextWrapping = TextWrapping.Wrap };
            expander.Header = header;
            void UpdateHeader()
            {
                var selected = selector.SelectedCodes;
                header.Text = T("超时报警") + " · " + (selected.Count == 0 ? T("请选择报警") : string.Join(", ", selected));
            }
            selector.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((sender, args) => UpdateHeader()));
            selector.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((sender, args) => UpdateHeader()));
            UpdateHeader();
            _fields.Add("TimeoutAlarms", selector);
            Details.Children.Add(expander);
        }
        /// <summary>读取选中节点的具体字段，不自动执行或校验运动状态。</summary>
        private void ReadDetails()
        {
            if (_selected == null || _readOnlyDetails) { Definition.Name = TaskNameBox.Text; return; }
            string name = ((TextBox)_fields["Name"]).Text;
            int timeout = TaskEditingUi.Integer((TextBox)_fields["Timeout"], "步骤超时(ms)");
            if (_selected is MoveAxisNode || _selected is MoveAxisGroupNode || _selected is CoordinatedMoveNode || _selected is AxisCommandNode) ReadMotion();
            else if (_selected is DeviceActionNode) ReadDeviceAction();
            else if (_selected is WaitInputNode || _selected is WaitOutputNode || _selected is ReadInputNode || _selected is ReadInputWordNode || _selected is WriteRecordNode || _selected is WaitAxisPositionNode || _selected is WaitExclusiveInputsNode || _selected is SetOutputNode || _selected is SetVariableNode || _selected is DelayNode) ReadSignals();
            else ReadFlow();
            _selected.Name = name; _selected.TimeoutMs = timeout; Definition.Name = TaskNameBox.Text;
            if (ReferenceEquals(_selected, Definition.Root)) RefreshSourceSummary();
            RefreshSelectionSummary();
            if (_selectedItem != null && _rowPrefixes.ContainsKey(_selected.Id))
                _selectedItem.Header = CreateStepHeader(_selected, _rowPrefixes[_selected.Id]);
        }
        /// <summary>解析失败时在原页保留输入，不用旧值悄悄保存。</summary>
        private bool TryRead()
        {
            try { ReadDetails(); return true; }
            catch (Exception error) { StatusText.Text = error.Message; return false; }
        }
        /// <summary>左侧新增追加到当前顺序末尾；并行组仍直接新增顺序分支。</summary>
        private void Add_Click(object sender, RoutedEventArgs e)
        {
            if (!TryRead()) return;
            TaskNode added;
            if (_selected is ParallelGroupNode) added = TaskEditorNodes.New("Sequence");
            else
            {
                var picker = new TaskStepTypeDialog(_language, TaskEditorSelectionSummary.InsertionContext(Definition, _selected, _language == "en-US"), _actions) { Owner = Window.GetWindow(this) };
                if (picker.ShowDialog() != true) return;
                added = picker.SelectedKind == "DeviceAction" ? TaskEditorNodes.NewDeviceAction(_actions) : TaskEditorNodes.New(picker.SelectedKind);
            }
            AppendStep(added);
        }
        /// <summary>将已选类型追加到当前实际父列表或容器内部，不跨越条件分支和资源范围边界。</summary>
        private void AppendStep(TaskNode added)
        {
            List<TaskNode> list = _selected is SequenceNode sequence ? sequence.Children
                : _selected is ResourceScopeNode scope && scope.Body is SequenceNode body ? body.Children
                : _selected is ParallelGroupNode parallel ? parallel.Branches
                : TaskEditorNodes.ParentList(Definition.Root, _selected);
            if (list == null) { StatusText.Text = T("请先选择顺序段或分支内部步骤"); return; }
            list.Add(added);
            IsDirty = true; RebuildTree(added.Id);
        }
        /// <summary>工具栏明确插入同级下一项，不把新节点放进选中的容器或条件分支内。</summary>
        private void InsertAfter_Click(object sender, RoutedEventArgs e)
        {
            if (!TryRead()) return;
            var siblings = TaskEditorNodes.ParentList(Definition.Root, _selected);
            if (siblings == null) return;
            string context = (_language == "en-US" ? "Insert after: " : "插入位置：") + _selected.Name
                + (_language == "en-US" ? " · same sequence" : " 之后 · 同一级步骤");
            var picker = new TaskStepTypeDialog(_language, context, _actions) { Owner = Window.GetWindow(this) };
            if (picker.ShowDialog() != true) return;
            var added = picker.SelectedKind == "DeviceAction" ? TaskEditorNodes.NewDeviceAction(_actions) : TaskEditorNodes.New(picker.SelectedKind);
            siblings.Insert(siblings.IndexOf(_selected) + 1, added);
            IsDirty = true;
            RebuildTree(added.Id);
        }
        /// <summary>从任务设置进入顺序根参数，列表仍保持实际工艺步骤的层次。</summary>
        private void RootSettings_Click(object sender, RoutedEventArgs e) { FocusNode(Definition.Root.Id); }
        /// <summary>上移只在同一实际父列表内改变顺序。</summary>
        private void Up_Click(object sender, RoutedEventArgs e) { Move(-1); }
        /// <summary>下移不跨越分支或资源范围边界。</summary>
        private void Down_Click(object sender, RoutedEventArgs e) { Move(1); }
        /// <summary>保持所有节点 ID 不变地移动当前步骤。</summary>
        private void Move(int offset)
        {
            if (!TryRead()) return; var list = TaskEditorNodes.ParentList(Definition.Root, _selected);
            if (list == null) return; int index = list.IndexOf(_selected), next = index + offset;
            if (next < 0 || next >= list.Count) return; list.RemoveAt(index); list.Insert(next, _selected); IsDirty = true; RebuildTree(_selected.Id);
        }
        /// <summary>复制当前步骤及内部步骤，全部生成新 ID。</summary>
        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            if (!TryRead()) return; var list = TaskEditorNodes.ParentList(Definition.Root, _selected); if (list == null) return;
            TaskNode copy = TaskEditorNodes.CopyNode(_selected); list.Insert(list.IndexOf(_selected) + 1, copy); IsDirty = true; RebuildTree(copy.Id);
        }
        /// <summary>删除所选草稿节点需要确认，不要求将该节点尚未填完的参数解析成功；结构根仍不可移除。</summary>
        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            TaskNode selected = _selected;
            var list = TaskEditorNodes.ParentList(Definition.Root, selected);
            if (list == null) { StatusText.Text = T("结构根不能删除"); return; }
            if (MessageBox.Show(T("删除此步骤及全部子步骤") + "：" + selected.Name, T("删除"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            int index = list.IndexOf(selected);
            if (index < 0 || !ReferenceEquals(_selected, selected)) return;
            list.RemoveAt(index);
            Definition.Name = TaskNameBox.Text;
            IsDirty = true;
            RebuildTree(list.Count == 0 ? Definition.Root.Id : list[Math.Min(index, list.Count - 1)].Id);
        }
        /// <summary>将任务副本提交给所属页面保存完整草稿；失败时仍保持未保存状态。</summary>
        private void Save_Click(object sender, RoutedEventArgs e) { SaveDraft(); }
        /// <summary>由所属工作区执行整机检查和文件更新，失败时仍保留当前输入。</summary>
        private void CheckAndUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (CheckAndUpdateRequested == null) { StatusText.Text = T("未配置任务文件更新入口"); return; }
            try { CheckAndUpdateRequested.Invoke(this, EventArgs.Empty); }
            catch (Exception error) { ShowEditorError("检查并更新失败", error); }
        }
        private void BackupRestore_Click(object sender, RoutedEventArgs e)
        {
            BackupRestoreRequested?.Invoke(this, EventArgs.Empty);
        }
        private void ReadCurrentFlow_Click(object sender, RoutedEventArgs e)
        {
            ReadCurrentFlowRequested?.Invoke(this, EventArgs.Empty);
        }
        /// <summary>保存只写草稿，不更新仿真任务文件或设备。</summary>
        public bool SaveDraft()
        {
            if (!TryRead()) return false;
            try { if (DraftSaved == null) throw new InvalidOperationException("未配置草稿保存入口。"); DraftSaved.Invoke(this, EventArgs.Empty); IsDirty = false;
                _savedDefinitionJson = TaskDefinitionJson.Serialize(Definition); StatusText.Text = T("草稿已保存，未改变运行版本");
                if (_navigatorTasks != null) RefreshTaskNavigator();
                RebuildTree(_selected.Id); return true; }
            catch (Exception error) { ShowEditorError("保存草稿失败", error); return false; }
        }
        /// <summary>把当前任务编辑内容交给所属页面导出为设备任务备份。</summary>
        private void ExportBackup_Click(object sender, RoutedEventArgs e)
        {
            if (!TryRead()) return;
            try
            {
                if (BackupExportRequested == null) throw new InvalidOperationException("未配置任务备份导出入口。");
                BackupExportRequested.Invoke(this, EventArgs.Empty);
            }
            catch (Exception error) { ShowEditorError("导出任务备份失败", error); }
        }
        /// <summary>现场显示可读原因，完整异常和任务标识保留在诊断日志。</summary>
        private void ShowEditorError(string action, Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("任务 '{0}' {1}：{2}", Definition?.TaskId, action, error);
            StatusText.Text = T(action) + "：" + error.Message;
        }
        /// <summary>显示任务备份的实际路径，未保存标记仍保留。</summary>
        public void ShowBackupExported(string path)
        { StatusText.Text = T("任务配置备份已导出") + "\n" + path; }
        /// <summary>外部来源变化只撤销检查呈现，保留任务名、步骤与尚未输入完整的数字。</summary>
        public void InvalidateSourceCheck(string message)
        {
            IssuesGrid.ItemsSource = null;
            IssuesGrid.Visibility = Visibility.Collapsed;
            IssuesRow.Height = new GridLength(0);
            StatusText.Text = message;
        }
        /// <summary>读取最新设备资源目录检查当前任务，并说明结果不会保存草稿或更新设备级检查状态。</summary>
        private void Check_Click(object sender, RoutedEventArgs e)
        {
            if (!TryRead()) return;
            try
            {
                _catalog = _loadCurrentCatalog();
                if (_catalog == null) throw new InvalidOperationException("当前设备没有可用的任务资源目录。");

                // 先把已输入值读入任务定义，再用新目录重建当前步骤的下拉选项。
                BuildDetails();
                var issues = new TaskDefinitionValidator(_actions).Validate(Definition, _catalog, _others);
                IssuesGrid.ItemsSource = issues.Select(issue => new TaskEditingIssueRow(issue, issue.TaskId == Definition.TaskId ? Definition : _others.FirstOrDefault(task => task.TaskId == issue.TaskId), T(issue.Severity == TaskIssueSeverity.Error ? "错误" : "提醒"), T)).ToList();
                IssuesGrid.Visibility = issues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                IssuesRow.Height = new GridLength(issues.Count > 0 ? 110 : 0);
                StatusText.Text = T("检查结果") + "：" + issues.Count + " · " + Definition.TaskId
                    + "；" + T("当前任务检查范围");
            }
            catch (Exception error)
            {
                IssuesGrid.ItemsSource = null;
                IssuesGrid.Visibility = Visibility.Collapsed;
                IssuesRow.Height = new GridLength(0);
                StatusText.Text = T("任务检查失败") + "：" + error.Message;
            }
        }
        /// <summary>选择检查项时定位当前任务问题，跨任务问题提示返回清单双击打开。</summary>
        private void IssueSelected(object sender, SelectionChangedEventArgs e)
        {
            if (!(IssuesGrid.SelectedItem is TaskEditingIssueRow row)) return;

            if (row.Issue.TaskId == Definition.TaskId)
            {
                FocusIssue(row.Issue);
                return;
            }

            StatusText.Text = string.Format(
                T("该问题来自其他任务“{0}”，当前任务未切换。请返回任务配置页，在检查清单中双击该问题定位。"),
                row.TaskName);
        }
        /// <summary>供任务配置页定位清单检查发现的任务节点。</summary>
        public void FocusNode(string nodeId) { if (TryRead()) RebuildTree(nodeId); }
        /// <summary>定位步骤后用现场可读字段名完整显示问题，长消息不会被表格截断。</summary>
        public void FocusIssue(TaskValidationIssue issue) { FocusNode(issue.NodeId); StatusText.Text = TaskEditingIssueRow.GetReadableField(issue.Field, T) + "：" + issue.Message; }
        /// <summary>关闭或返回时仅对未保存内容确认一次。</summary>
        public bool ConfirmLeave()
        {
            if (!IsDirty) IsDirty = !TryRead() || TaskDefinitionJson.Serialize(Definition) != _savedDefinitionJson;
            if (!IsDirty) return true;
            var answer = MessageBox.Show(T("是否保存当前任务草稿"), T("未保存修改"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            return answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && SaveDraft();
        }
        /// <summary>返回后由所属页面继续显示任务库，保留设备级草稿。</summary>
        private void Back_Click(object sender, RoutedEventArgs e) { if (ConfirmLeave()) BackRequested?.Invoke(this, EventArgs.Empty); }
        /// <summary>所有引用按钮都只发送定位事件。</summary>
        private void Reference_Click(object sender, RoutedEventArgs e)
        {
            if (!(((Button)sender).Tag is TaskReferenceEventArgs reference)) return;
            string name = reference.Name;
            if (name.StartsWith("@")) name = ((ComboBox)_fields[name.Substring(1)]).SelectedItem as string ?? "";
            if (string.IsNullOrWhiteSpace(name)) { StatusText.Text = T("未选择或引用失效"); return; }
            ReferenceRequested?.Invoke(this, new TaskReferenceEventArgs(reference.Page, name, reference.Direction));
        }
        /// <summary>创建带明确对象的只读关联入口。</summary>
        private void AddReference(string page, string name, string direction = null)
        {
            var button = TaskEditingUi.Button(this, page, Reference_Click); button.Tag = new TaskReferenceEventArgs(page, name, direction); Details.Children.Add(button);
        }
    }
}
