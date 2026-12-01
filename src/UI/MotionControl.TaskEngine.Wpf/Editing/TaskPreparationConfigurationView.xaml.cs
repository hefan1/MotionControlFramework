using System;
using MotionControl.Framework.Runtime.Identity;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Preparation;
using MotionControl.TaskEngine.Validation;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    /// <summary>编辑独立准备清单，并从已有任务、逻辑轴、IO 和变量目录选择引用。</summary>
    internal partial class TaskPreparationConfigurationView : UserControl
    {
        /// <summary>来自任务配置页的本机身份服务。</summary>
        internal LocalIdentityService OperatorIdentity { get; set; }
        /// <summary>本页工作稿及读取时的文件来源。</summary>
        private TaskStationPreparationEditDocument _document;
        /// <summary>准备文件服务和本设备运行实例标识。</summary>
        private TaskStationPreparationStore _store;
        private string _machineId;
        /// <summary>Host 提供的当前更新许可。</summary>
        private Func<string> _getBlockedReason;
        /// <summary>与控制器连接、工程应用和关窗共用的 Host 操作门。</summary>
        private Func<Task<IDisposable>> _acquireGate;
        /// <summary>可选对象来自当前设备，保存时由准备服务重校验正式来源。</summary>
        private TaskResourceCatalog _catalog;
        private TaskWorkspaceDocument _tasks;
        private TaskWorkspaceDocument _published;
        /// <summary>当前项、列表更新保护及检查状态。</summary>
        private TaskStationPreparationDefinition _selected;
        private bool _refreshingList;
        private bool _checked;
        private bool _workspaceUnavailable;
        private string _state;
        /// <summary>保留还没形成数值的输入，切换准备项不会丢失。</summary>
        private readonly Dictionary<(TaskPreparationAxis Axis, bool Position), string> _axisInput
            = new Dictionary<(TaskPreparationAxis, bool), string>();
        private readonly Dictionary<string, bool> _advancedExpanded = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        /// <summary>供 Host 正常切换工程检查准备草稿是否已保存。</summary>
        internal bool IsDirty { get; private set; }
        /// <summary>打开所选准备任务的编辑器。</summary>
        internal event Action<string> OpenTask;
        /// <summary>准备文件更新后使父页的任务检查与来源提示失效。</summary>
        internal event Action Applied;

        /// <summary>加载布局，数据在进入页面时才读取。</summary>
        public TaskPreparationConfigurationView() { InitializeComponent(); }

        /// <summary>进入准备标签时读取来源，已有未提交编辑完整保留。</summary>
        internal void ShowDocument(TaskStationPreparationStore store, string machineId, TaskResourceCatalog catalog,
            TaskWorkspaceDocument tasks, TaskWorkspaceDocument published, Func<string> getBlockedReason,
            Func<Task<IDisposable>> acquireGate)
        {
            if (_workspaceUnavailable)
            {
                _state = IsDirty ? "有未保存修改" : "已读取";
                Notice(IsDirty ? T("准备配置草稿已修改；不会改变当前运行会话。") : null);
            }
            _workspaceUnavailable = false;
            PreparationContent.IsEnabled = true;
            _store = store;
            _machineId = machineId;
            _catalog = catalog;
            _tasks = tasks;
            _published = published;
            _getBlockedReason = getBlockedReason;
            _acquireGate = acquireGate;
            if (_document == null || !IsDirty && !_checked)
            {
                try
                {
                    string selectedId = _selected?.Id;
                    _document = _store.LoadForEditing(_machineId);
                    // 文件中显式 null 需要提示修复，避免编辑界面访问空集合时崩溃。
                    if (_document.Configuration?.Stations == null || _document.Configuration.Stations.Any(item =>
                        item == null || item.StationIds == null || item.Dependencies == null || item.Axes == null
                        || item.Inputs == null || item.Outputs == null || item.EmptyVariables == null
                        || item.Axes.Any(axis => axis == null) || item.Inputs.Any(input => input == null)
                        || item.Outputs.Any(output => output == null)))
                        throw new InvalidDataException("准备配置包含空的准备项或条件，请检查准备配置文件。");
                    _selected = _document.Configuration.Stations.FirstOrDefault(item =>
                        string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                        ?? _document.Configuration.Stations.FirstOrDefault();
                    _axisInput.Clear();
                    _state = _selected == null ? "未配置" : "已读取";
                }
                catch (Exception error)
                {
                    _document = null;
                    _selected = null;
                    _state = "读取失败";
                    Notice(error.Message);
                }
            }
            RefreshLanguage();
        }

        /// <summary>来源不可用时保留输入，显示原因并阻止使用旧数据更新。</summary>
        internal void ShowWorkspaceUnavailable(string reason)
        {
            _workspaceUnavailable = true;
            _state = "读取失败";
            RefreshLanguage();
            PreparationContent.IsEnabled = false;
            Notice(T("任务配置读取失败，请先在任务配置中查看原因。")
                + (string.IsNullOrWhiteSpace(reason) ? string.Empty : "\n" + reason));
        }

        /// <summary>按稳定标识定位已载入的准备项，不修改准备草稿。</summary>
        internal bool FocusPreparationItem(string id)
        {
            if (_workspaceUnavailable || _document?.Configuration?.Stations == null || string.IsNullOrWhiteSpace(id))
                return false;

            var item = _document.Configuration.Stations.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));
            if (item == null) return false;

            _selected = item;
            RefreshList();
            ShowDetails();
            if (ItemsList.SelectedItem != null) ItemsList.ScrollIntoView(ItemsList.SelectedItem);
            return true;
        }

        /// <summary>刷新显示语言和动态字段，不修改当前输入。</summary>
        internal void RefreshLanguage()
        {
            Heading.Text = T("设备准备");
            ListHeading.Text = T("准备项");
            AddItemButton.Content = T("新增准备项");
            CheckButton.Content = T("检查准备配置");
            UpdateButton.Content = T("更新准备文件");
            ListEmptyText.Text = T("需要自定义回零或待机流程时，新增准备项。");
            AddItemButton.IsEnabled = CheckButton.IsEnabled = UpdateButton.IsEnabled = _document != null && !_workspaceUnavailable;
            RefreshList();
            ShowDetails();
        }

        /// <summary>使用稳定引用更新选中行，保留当前输入区域。</summary>
        private void RefreshList()
        {
            var items = _document?.Configuration.Stations ?? new List<TaskStationPreparationDefinition>();
            var rows = items.Select(item => new PreparationRow
            {
                Item = item,
                Title = string.IsNullOrWhiteSpace(item.Name) ? item.Id : item.Name,
                Detail = TaskName(item.TaskId) ?? T("未选择准备任务")
            }).ToList();
            _refreshingList = true;
            ItemsList.ItemsSource = rows;
            ItemsList.SelectedItem = rows.FirstOrDefault(row => ReferenceEquals(row.Item, _selected));
            _refreshingList = false;
            ItemsList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            CountText.Text = rows.Count + " " + T("项");
            StateText.Text = T(_state ?? "未配置");
        }

        /// <summary>从草稿或已发布任务按标识取名称，失效引用显示原标识。</summary>
        private string TaskName(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return _tasks?.Tasks.FirstOrDefault(task => task.Definition.TaskId == id)?.Definition.Name
                ?? _published?.Tasks.FirstOrDefault(task => task.Definition.TaskId == id)?.Definition.Name ?? id;
        }

        /// <summary>选中已有准备项后刷新右栏。</summary>
        private void SelectItem(object sender, SelectionChangedEventArgs e)
        {
            if (_refreshingList) return;
            _selected = (ItemsList.SelectedItem as PreparationRow)?.Item;
            ShowDetails();
        }

        /// <summary>添加一项空白准备任务，保留待配置字段。</summary>
        private void Add_Click(object sender, RoutedEventArgs e)
        {
            if (_document == null) return;
            var items = _document.Configuration.Stations;
            if (items.Count >= 64) { Notice(T("当前设备最多配置 64 个准备项。")); return; }
            int index = 1;
            while (items.Any(item => item.Id == "Prepare" + index)) index++;
            _selected = new TaskStationPreparationDefinition { Id = "Prepare" + index, Name = T("准备项") + " " + index };
            items.Add(_selected);
            StructureChanged();
        }

        /// <summary>已有依赖必须先解除，移除只改变本页草稿。</summary>
        private void RemoveSelected()
        {
            var items = _document.Configuration.Stations;
            var dependents = items.Where(item => item.Dependencies.Contains(_selected.Id, StringComparer.OrdinalIgnoreCase)).ToList();
            if (dependents.Count != 0)
            {
                Notice(T("请先解除这些准备项的依赖：") + string.Join("、", dependents.Select(item => item.Name)));
                return;
            }
            int index = items.IndexOf(_selected);
            foreach (var axis in _selected.Axes) { _axisInput.Remove((axis, true)); _axisInput.Remove((axis, false)); }
            if (!string.IsNullOrWhiteSpace(_selected.Id)) _advancedExpanded.Remove(_selected.Id);
            items.RemoveAt(index);
            _selected = items.ElementAtOrDefault(Math.Min(index, items.Count - 1));
            StructureChanged();
        }

        /// <summary>独立检查与存盘分开，查看草稿无副作用。</summary>
        private void Check_Click(object sender, RoutedEventArgs e)
        {
            if (_document == null) return;
            _checked = false;
            try
            {
                var errors = _store.Check(_document).Where(issue => issue.Severity == TaskIssueSeverity.Error).ToList();
                _checked = errors.Count == 0;
                _state = _checked ? "检查通过" : "检查未通过";
                Notice(_checked ? T("准备配置检查通过；尚未更新文件或运行会话。")
                    : string.Join(Environment.NewLine, errors.Select(issue => issue.ToString())));
            }
            catch (Exception error) { _state = "检查未通过"; Notice(error.Message); }
            StateText.Text = T(_state);
        }

        /// <summary>复核 Host 门禁和已检查内容，写入后保留准备文件的版本边界。</summary>
        private async void Update_Click(object sender, RoutedEventArgs e)
        {
            if (_document == null) return;
            long identityVersion;
            try { identityVersion = OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure, "taskPreparations"); }
            catch (Exception error) { Notice(error.Message); return; }
            if (_acquireGate == null || _getBlockedReason == null) { Notice(T("未接入准备文件更新入口。")); return; }
            string blocked = _getBlockedReason?.Invoke();
            if (!string.IsNullOrEmpty(blocked)) { Notice(blocked); return; }
            if (!_checked) { Notice(T("请先检查当前准备配置。")); return; }
            IsEnabled = false;
            bool written = false;
            var warnings = new List<string>();
            try
            {
                using (await _acquireGate())
                {
                    OperatorPermissionCheck.Ensure(OperatorIdentity, identityVersion, IdentityPermission.Configure, "taskPreparations");
                    blocked = _getBlockedReason();
                    if (!string.IsNullOrEmpty(blocked)) { Notice(blocked); return; }
                    string selectedId = _selected?.Id;
                    _document = _store.Apply(_document, () => OperatorIdentity != null
                        && OperatorIdentity.IsCurrent(identityVersion, IdentityPermission.Configure, "taskPreparations")
                        && string.IsNullOrEmpty(_getBlockedReason()), _tasks);
                    written = true;
                    _selected = _document.Configuration.Stations.FirstOrDefault(item => item.Id == selectedId);
                }
            }
            catch (Exception error)
            {
                if (!written) { _checked = false; _state = "检查未通过"; StateText.Text = T(_state); Notice(error.Message); return; }
                warnings.Add(error.Message);
            }
            finally { IsEnabled = true; }

            // Apply 已返回即记录写入成功；刷新或通知失败只能作为后续警告，不能声称写入失败。
            _axisInput.Clear();
            IsDirty = _checked = false;
            _state = "准备文件已更新";
            if (!string.IsNullOrEmpty(_document.TaskDraftSyncWarning))
                warnings.Add(T("准备文件已更新，任务草稿来源需要核查：") + _document.TaskDraftSyncWarning);
            try { RefreshList(); ShowDetails(); }
            catch (Exception error) { warnings.Add(error.Message); }
            try { Applied?.Invoke(); }
            catch (Exception error) { warnings.Add(error.Message); }
            StateText.Text = T(_state);
            Notice(warnings.Count == 0 ? null : T("准备文件已更新，请重新打开并核查后续状态：") + string.Join(Environment.NewLine, warnings));
        }

        /// <summary>字段输入作废旧检查，更新状态且不刷新正在编辑的控件。</summary>
        private void Dirty()
        {
            IsDirty = true;
            _checked = false;
            _state = "有未保存修改";
            StateText.Text = T(_state);
            Notice(T("准备配置草稿已修改；不会改变当前运行会话。"));
        }

        /// <summary>新增或移除对象后重建当前表单和列表。</summary>
        private void StructureChanged()
        {
            Dirty();
            RefreshList();
            ShowDetails();
        }

        /// <summary>展示检查、更新和拒绝的实际结果。</summary>
        private void Notice(string text)
        {
            NoticeText.Text = text;
            NoticePanel.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>右栏按基本信息、完成验收、附加检查的顺序呈现可配置项。</summary>
        private void ShowDetails()
        {
            DetailFields.Children.Clear();
            var item = _selected;
            DetailHeading.Text = item == null ? T("配置准备项") : item.Name;
            if (item == null)
            {
                DetailFields.Children.Add(TaskEditingUi.Label(this, "每个准备项选择一个任务，并设置该项完成时要确认的反馈。"));
                return;
            }
            var name = TaskEditingUi.Text(item.Name);
            name.TextChanged += (sender, args) =>
            {
                item.Name = name.Text;
                DetailHeading.Text = item.Name;
                Dirty();
                RefreshList();
            };
            var tasks = (_tasks?.Tasks ?? new List<TaskWorkspaceTask>())
                .Concat(_published?.Tasks ?? new List<TaskWorkspaceTask>())
                .GroupBy(task => task.Definition.TaskId, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
            var publishedIds = new HashSet<string>(_published?.Tasks.Select(task => task.Definition.TaskId) ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var taskChoice = Lookup(tasks.Select(task => task.Definition.TaskId), item.TaskId, id =>
                TaskName(id) + (publishedIds.Contains(id) ? string.Empty : T(" · 待更新任务文件")), id =>
                {
                    item.TaskId = id;
                    StructureChanged();
                });
            DetailFields.Children.Add(TaskEditingUi.FieldsSideBySide(this, new[] { "准备项名称", "准备任务" }, new FrameworkElement[] { name, taskChoice }));
            if (tasks.Any(task => task.Definition.TaskId == item.TaskId))
            {
                var open = TaskEditingUi.Button(this, "打开准备任务", (sender, args) =>
                {
                    if (OpenTask == null || !(_tasks?.Tasks.Any(task =>
                        string.Equals(task.Definition.TaskId, item.TaskId, StringComparison.OrdinalIgnoreCase)) ?? false))
                    {
                        Notice(T("该准备任务不在当前任务草稿中，无法打开；请先恢复或重新选择任务。"));
                        return;
                    }
                    OpenTask.Invoke(item.TaskId);
                });
                open.HorizontalAlignment = HorizontalAlignment.Left;
                open.Margin = new Thickness(0, 10, 0, 0);
                DetailFields.Children.Add(open);
            }

            var acceptance = new StackPanel();
            acceptance.Children.Add(SectionTitle("完成验收",
                TaskEditingUi.Button(this, "加轴到待机位条件", (sender, args) => { item.Axes.Add(new TaskPreparationAxis()); StructureChanged(); }),
                TaskEditingUi.Button(this, "加输入达到预期条件", (sender, args) => { item.Inputs.Add(new TaskPreparationSignal()); StructureChanged(); })));
            if (item.Axes.Count + item.Inputs.Count == 0)
                acceptance.Children.Add(TaskEditingUi.Label(this, "添加至少一项轴到位或输入条件。"));
            foreach (var axis in item.Axes) ShowAxisRow(acceptance, item, axis);
            foreach (var input in item.Inputs) ShowSignalRow(acceptance, item.Inputs, input, _catalog?.Inputs, "输入达到预期");
            DetailFields.Children.Add(new Border
            {
                Child = acceptance,
                BorderBrush = System.Windows.Media.Brushes.LightSteelBlue,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 10, 0, 10)
            });

            var advanced = new StackPanel();
            ShowAssociations(advanced, "先完成的准备项", _document.Configuration.Stations
                .Where(other => other != item).Select(other => (other.Id, other.Name)), item.Dependencies);
            advanced.Children.Add(SectionTitle("执行前后检查",
                TaskEditingUi.Button(this, "加输出保持指定状态条件", (sender, args) => { item.Outputs.Add(new TaskPreparationSignal()); StructureChanged(); }),
                TaskEditingUi.Button(this, "加确认无料条件", (sender, args) => { item.EmptyVariables.Add(string.Empty); StructureChanged(); })));
            foreach (var output in item.Outputs) ShowSignalRow(advanced, item.Outputs, output, _catalog?.Outputs, "输出保持指定状态");
            var variables = _catalog?.Variables.Where(variable => variable.Value == DeviceVariableType.Boolean).Select(variable => variable.Key);
            for (int i = 0; i < item.EmptyVariables.Count; i++)
            {
                int index = i;
                var pick = Lookup(variables, item.EmptyVariables[index], id => id, id => { item.EmptyVariables[index] = id; Dirty(); });
                advanced.Children.Add(FieldRow(new[] { "确认无料" }, new FrameworkElement[] { pick },
                    () => { item.EmptyVariables.RemoveAt(index); StructureChanged(); }));
            }
            var stations = _published?.Machine.Stations.Select(station => (station.StationId, station.Name));
            ShowAssociations(advanced, "关联工位（用于显示）", stations, item.StationIds);
            bool expanded;
            if (string.IsNullOrWhiteSpace(item.Id) || !_advancedExpanded.TryGetValue(item.Id, out expanded))
                expanded = item.Dependencies.Count + item.Outputs.Count + item.EmptyVariables.Count + item.StationIds.Count > 0;
            var disclosure = new Expander
            {
                Header = T("前置依赖与附加检查") + "   " + T("选填"),
                Content = advanced,
                Style = (Style)FindResource("编辑披露"),
                IsExpanded = expanded,
                Padding = new Thickness(8)
            };
            disclosure.Expanded += (sender, args) => { if (!string.IsNullOrWhiteSpace(item.Id)) _advancedExpanded[item.Id] = true; };
            disclosure.Collapsed += (sender, args) => { if (!string.IsNullOrWhiteSpace(item.Id)) _advancedExpanded[item.Id] = false; };
            DetailFields.Children.Add(disclosure);
            var remove = TaskEditingUi.Button(this, "移除准备项", (sender, args) => RemoveSelected());
            remove.HorizontalAlignment = HorizontalAlignment.Right;
            remove.Margin = new Thickness(0, 8, 0, 0);
            remove.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x96, 0x3B, 0x3B));
            DetailFields.Children.Add(new Border
            {
                Child = remove,
                BorderBrush = System.Windows.Media.Brushes.LightSteelBlue,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Margin = new Thickness(0, 10, 0, 0)
            });
        }

        /// <summary>显示稳定标识对应的标签，失效引用保留供处理。</summary>
        private ComboBox Lookup(IEnumerable<string> available, string selected, Func<string, string> label, Action<string> change)
        {
            var keys = (available ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var box = new ComboBox { MinHeight = 32, SelectedValuePath = "Tag" };
            box.Items.Add(new ComboBoxItem { Tag = string.Empty, Content = T("请选择") });
            foreach (string key in keys)
            {
                string value = string.Equals(key, selected, StringComparison.OrdinalIgnoreCase) ? selected : key;
                box.Items.Add(new ComboBoxItem { Tag = value, Content = label(key) });
            }
            if (!string.IsNullOrEmpty(selected) && !keys.Contains(selected, StringComparer.OrdinalIgnoreCase))
                box.Items.Add(new ComboBoxItem { Tag = selected, Content = T("引用失效：") + selected });
            box.SelectedValue = selected ?? string.Empty;
            box.SelectionChanged += (sender, args) => { if (box.SelectedValue is string value) change(value); };
            return box;
        }

        /// <summary>轴验收使用逻辑轴目录和单位，允许填写不同待机坐标。</summary>
        private void ShowAxisRow(Panel host, TaskStationPreparationDefinition item, TaskPreparationAxis axis)
        {
            var axes = _catalog?.Axes;
            var pick = Lookup(axes?.Keys, axis.Name, id => id, id => { axis.Name = id; Dirty(); ShowDetails(); });
            string unit = axes != null && !string.IsNullOrEmpty(axis.Name) && axes.TryGetValue(axis.Name, out TaskAxisInfo info)
                ? " (" + info.EngineeringUnit + ")" : string.Empty;
            var position = AxisNumber(axis, true);
            var tolerance = AxisNumber(axis, false);
            host.Children.Add(FieldRow(new[] { "轴到待机位", T("待机位置") + unit, T("允许误差") + unit },
                new FrameworkElement[] { pick, position, tolerance }, () =>
                {
                    item.Axes.Remove(axis);
                    _axisInput.Remove((axis, true));
                    _axisInput.Remove((axis, false));
                    StructureChanged();
                }));
        }

        /// <summary>保留原输入文本，空或非有限数字不会进入有效的候选数值。</summary>
        private TextBox AxisNumber(TaskPreparationAxis axis, bool position)
        {
            var key = (axis, position);
            double? value = position ? axis.Position : axis.Tolerance;
            var box = TaskEditingUi.Text(_axisInput.TryGetValue(key, out string text) ? text : value?.ToString(CultureInfo.InvariantCulture));
            box.TextChanged += (sender, args) =>
            {
                _axisInput[key] = box.Text;
                double? parsed = double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                    && !double.IsNaN(number) && !double.IsInfinity(number) ? (double?)number : null;
                if (position) axis.Position = parsed;
                else axis.Tolerance = parsed;
                Dirty();
            };
            return box;
        }

        /// <summary>输入输出按各自目录选择，ON/OFF 保留逻辑电平。</summary>
        private void ShowSignalRow(Panel host, IList<TaskPreparationSignal> rows, TaskPreparationSignal signal,
            IEnumerable<string> names, string title)
        {
            var pick = Lookup(names, signal.Name, id => id, id => { signal.Name = id; Dirty(); });
            string value = signal.Expected.HasValue ? signal.Expected.Value ? "on" : "off" : string.Empty;
            var expected = TaskEditingUi.Choices(this, new object[] { string.Empty, "on", "off" },
                new[] { "请选择", "ON / 有效", "OFF / 无效" }, value);
            expected.SelectionChanged += (sender, args) =>
            {
                string selected = expected.SelectedValue as string;
                signal.Expected = selected == "on" ? true : selected == "off" ? (bool?)false : null;
                Dirty();
            };
            host.Children.Add(FieldRow(new[] { title, "期望状态" }, new FrameworkElement[] { pick, expected },
                () => { rows.Remove(signal); StructureChanged(); }));
        }

        /// <summary>用独立按钮移除当前条件，不影响其他同类条件。</summary>
        private FrameworkElement FieldRow(string[] labels, FrameworkElement[] controls, Action remove)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var button = TaskEditingUi.Button(this, "移除", (sender, args) => remove());
            button.VerticalAlignment = VerticalAlignment.Bottom;
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            row.Children.Add(TaskEditingUi.FieldsSideBySide(this, labels, controls));
            return row;
        }

        /// <summary>准备依赖和显示关联独立维护，失效的已选项也可取消。</summary>
        private void ShowAssociations(Panel host, string heading, IEnumerable<(string Id, string Name)> options, List<string> selected)
        {
            host.Children.Add(TaskEditingUi.Label(this, heading));
            var rows = (options ?? Array.Empty<(string Id, string Name)>()).ToList();
            rows.AddRange(selected.Where(id => !rows.Any(row => string.Equals(row.Id, id, StringComparison.OrdinalIgnoreCase)))
                .Select(id => (id, T("引用失效：") + id)).ToArray());
            var list = new WrapPanel();
            foreach (var row in rows)
            {
                string persistedId = selected.FirstOrDefault(id => string.Equals(id, row.Id, StringComparison.OrdinalIgnoreCase));
                var box = new CheckBox { Content = row.Name ?? row.Id, IsChecked = persistedId != null, Margin = new Thickness(0, 0, 12, 6) };
                box.Checked += (sender, args) => { if (!selected.Contains(row.Id, StringComparer.OrdinalIgnoreCase)) selected.Add(row.Id); Dirty(); };
                box.Unchecked += (sender, args) => { selected.RemoveAll(id => string.Equals(id, row.Id, StringComparison.OrdinalIgnoreCase)); Dirty(); };
                list.Children.Add(box);
            }
            if (list.Children.Count == 0) list.Children.Add(TaskEditingUi.Label(this, "无"));
            host.Children.Add(list);
        }

        /// <summary>按原型把小节标题与添加按钮排在同一行。</summary>
        private FrameworkElement SectionTitle(string label, params Button[] buttons)
        {
            var panel = new DockPanel();
            var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(actions, Dock.Right);
            foreach (var button in buttons) actions.Children.Add(button);
            panel.Children.Add(actions);
            var title = TaskEditingUi.Label(this, label);
            title.FontWeight = FontWeights.SemiBold;
            title.Margin = new Thickness(0, 6, 10, 5);
            panel.Children.Add(title);
            return panel;
        }

        /// <summary>使用父页的语言字典。</summary>
        private string T(string value) { return TaskEditingUi.T(this, value); }

        /// <summary>准备项行包含引用对象和两行可读摘要。</summary>
        private sealed class PreparationRow
        {
            /// <summary>本行对应的准备项。</summary>
            public TaskStationPreparationDefinition Item { get; set; }
            /// <summary>首行显示名称。</summary>
            public string Title { get; set; }
            /// <summary>次行显示准备任务。</summary>
            public string Detail { get; set; }
        }
    }
}
