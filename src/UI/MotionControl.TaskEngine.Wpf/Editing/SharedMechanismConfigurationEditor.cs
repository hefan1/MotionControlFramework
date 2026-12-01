using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    /// <summary>只编辑任务工作区中的机构关联；保存、检查、应用与权限仍由任务配置页处理。</summary>
    internal sealed class SharedMechanismConfigurationEditor : UserControl
    {
        private readonly TaskMachineConfiguration _machine;
        private readonly TaskResourceCatalog _catalog;
        private readonly IReadOnlyDictionary<string, string> _preparations;
        private readonly Func<Action, bool> _mutate;
        private readonly ComboBox _selection = new ComboBox { MinWidth = 240 };
        private readonly TextBox _newName = new TextBox { MinWidth = 180 };
        private readonly StackPanel _details = new StackPanel();
        private readonly Dictionary<string, List<CheckBox>> _choices = new Dictionary<string, List<CheckBox>>();
        private TaskSharedMechanismConfiguration _selected;
        private TextBox _name;
        private bool _loading;
        internal event Action Changed;

        internal SharedMechanismConfigurationEditor(TaskMachineConfiguration machine, TaskResourceCatalog catalog,
            IReadOnlyDictionary<string, string> preparations, Func<Action, bool> mutate)
        {
            RequireCollectionShape(machine);
            _machine = machine; _catalog = catalog; _preparations = preparations; _mutate = mutate;
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = "共用机构配置", FontSize = 16, FontWeight = FontWeights.SemiBold });
            body.Children.Add(new TextBlock { Text = "关联本设备已有的轴、IO、准备项与工位操作。动作沿用所属工位的任务和互锁；配置更新后须重新读取设备流程。",
                TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray, Margin = new Thickness(0, 5, 0, 8) });
            var addRow = new WrapPanel();
            _newName.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "新共用机构名称");
            _newName.TextChanged += (_, args) => args.Handled = true;
            addRow.Children.Add(_newName);
            addRow.Children.Add(Command("新增共用机构", () =>
            {
                string name = _newName.Text.Trim();
                if (name.Length == 0) throw new InvalidOperationException("请填写共用机构名称。");
                var item = new TaskSharedMechanismConfiguration { Id = "Mechanism_" + Guid.NewGuid().ToString("N").Substring(0, 8), Name = name };
                if (_machine.SharedMechanisms.Count >= 64) throw new InvalidOperationException("共用机构最多 64 项。");
                _machine.SharedMechanisms.Add(item); _newName.Clear(); Select(item.Id);
            }));
            body.Children.Add(addRow);
            _selection.Margin = new Thickness(0, 8, 0, 8);
            _selection.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "选择共用机构配置");
            _selection.SelectionChanged += (_, args) =>
            { if (!_loading) { Capture(); _selected = (_selection.SelectedItem as ComboBoxItem)?.Tag as TaskSharedMechanismConfiguration; BuildDetails(); } args.Handled = true; };
            body.Children.Add(_selection); body.Children.Add(_details); Content = body;
            Select(null);
        }

        private Button Command(string name, Action action)
        {
            var button = new Button { Content = name, Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(7, 0, 0, 0) };
            button.Click += (_, __) => _mutate(action);
            return button;
        }

        internal void Select(string id)
        {
            RequireCollectionShape(_machine);
            _loading = true;
            // 显式名称文本作为显示内容，配置对象只放 Tag，不让选择框回退显示 CLR 类型名。
            var choices = _machine.SharedMechanisms.Select(item => new ComboBoxItem { Content = item.Name, Tag = item }).ToArray();
            _selection.ItemsSource = choices;
            _selection.SelectedItem = choices.FirstOrDefault(item => ((TaskSharedMechanismConfiguration)item.Tag).Id == id) ?? choices.FirstOrDefault();
            _selected = (_selection.SelectedItem as ComboBoxItem)?.Tag as TaskSharedMechanismConfiguration;
            _loading = false; BuildDetails();
        }

        /// <summary>省略字段使用模型缺省空列表；显式 null 是损坏配置，打开或采集表单都不能静默补空。</summary>
        private static void RequireCollectionShape(TaskMachineConfiguration machine)
        {
            if (machine == null) throw new ArgumentNullException(nameof(machine));
            if (machine.SharedMechanisms == null)
                throw new InvalidOperationException("共用机构 sharedMechanisms 为 null；请核查源配置，原草稿未改变。");
            foreach (var mechanism in machine.SharedMechanisms)
            {
                if (mechanism == null)
                    throw new InvalidOperationException("共用机构清单包含 null 记录；请核查源配置，原草稿未改变。");
                if (mechanism.StationIds == null || mechanism.AxisNames == null || mechanism.InputNames == null || mechanism.OutputNames == null
                    || mechanism.PreparationIds == null || mechanism.ResourceNames == null || mechanism.Actions == null || mechanism.TeachPoints == null)
                    throw new InvalidOperationException("共用机构「" + mechanism.Name + "」的关联列表包含 null；请核查源配置，原草稿未改变。");
                if (mechanism.Actions.Any(action => action == null) || mechanism.TeachPoints.Any(point => point == null))
                    throw new InvalidOperationException("共用机构「" + mechanism.Name + "」的动作或示教点包含 null 记录；请核查源配置，原草稿未改变。");
            }
        }

        private void BuildDetails()
        {
            _choices.Clear(); _details.Children.Clear(); _name = null;
            if (_selected == null) { _details.Children.Add(new TextBlock { Text = "尚无共用机构，请新增并关联操作。", Foreground = Brushes.SlateGray }); return; }
            _name = new TextBox { Text = _selected.Name ?? "" };
            _name.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "共用机构名称");
            _details.Children.Add(_name);
            AddChoices("工位", _machine.Stations.Select(station => Pair(station.StationId, station.Name)), _selected.StationIds);
            AddChoices("轴", _catalog.Axes.Keys.Select(name => Pair(name, name)), _selected.AxisNames);
            AddChoices("输入", _catalog.Inputs.Select(name => Pair(name, name)), _selected.InputNames);
            AddChoices("输出", _catalog.Outputs.Select(name => Pair(name, name)), _selected.OutputNames);
            AddChoices("准备项", _preparations, _selected.PreparationIds);
            AddChoices("资源", _catalog.Resources.Select(name => Pair(name, name)), _selected.ResourceNames);
            var actions = new List<KeyValuePair<string, string>>();
            foreach (var station in _machine.Stations)
                foreach (var action in station.OperatorActions ?? new List<StationOperatorActionConfiguration>())
                    actions.Add(Pair(ActionKey(station.StationId, action.ActionId), station.Name + " · " + action.Name));
            AddChoices("操作", actions, (_selected.Actions ?? new List<TaskSharedMechanismAction>()).Select(action => ActionKey(action.StationId, action.ActionId)));
            _details.Children.Add(new TextBlock { Text = "如无可选操作，先在本页上方为工位新增独立任务按钮，再关联到机构。已勾选操作的所属工位会一并关联。",
                TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray, Margin = new Thickness(0, 5, 0, 5) });
            AddChoices("示教点", _catalog.TeachPoints.Select(point => Pair(ActionKey(point.AxisName, point.PointId), point.AxisName + " · " + point.Name)),
                (_selected.TeachPoints ?? new List<TaskSharedMechanismTeachPoint>()).Select(point => ActionKey(point.AxisName, point.PointId)));
            _details.Children.Add(Command("删除所选共用机构", () => { _machine.SharedMechanisms.Remove(_selected); Select(null); }));
        }

        private static KeyValuePair<string, string> Pair(string key, string value) => new KeyValuePair<string, string>(key, value);
        private static string ActionKey(string owner, string id) => owner.Length + ":" + owner + id;
        private static string[] SplitKey(string key) { int colon = key.IndexOf(':'); int length = int.Parse(key.Substring(0, colon)); return new[] { key.Substring(colon + 1, length), key.Substring(colon + 1 + length) }; }

        private void AddChoices(string title, IEnumerable<KeyValuePair<string, string>> values, IEnumerable<string> selected)
        {
            var selectedKeys = new HashSet<string>(selected ?? new string[0], StringComparer.OrdinalIgnoreCase);
            var body = new WrapPanel(); var boxes = new List<CheckBox>();
            foreach (var pair in values)
            {
                var box = new CheckBox { Content = pair.Value, Tag = pair.Key, IsChecked = selectedKeys.Remove(pair.Key), Margin = new Thickness(0, 4, 14, 4) };
                box.Checked += (_, __) => Changed?.Invoke(); box.Unchecked += (_, __) => Changed?.Invoke();
                body.Children.Add(box); boxes.Add(box);
            }
            foreach (string missing in selectedKeys)
            {
                var box = new CheckBox { Content = "引用已失效：" + missing, Tag = missing, IsChecked = true, Foreground = Brushes.DarkRed };
                box.Checked += (_, __) => Changed?.Invoke(); box.Unchecked += (_, __) => Changed?.Invoke();
                body.Children.Add(box); boxes.Add(box);
            }
            if (boxes.Count == 0) body.Children.Add(new TextBlock { Text = "暂无可关联的" + title, Foreground = Brushes.SlateGray });
            _choices.Add(title, boxes);
            _details.Children.Add(new Expander { Header = "关联" + title, Content = body, IsExpanded = title == "操作", Margin = new Thickness(0, 4, 0, 3) });
        }

        private List<string> Selected(string title) => _choices[title].Where(box => box.IsChecked == true).Select(box => (string)box.Tag).ToList();

        internal void Capture()
        {
            RequireCollectionShape(_machine);
            if (_selected == null || _name == null) return;
            _selected.Name = _name.Text;
            var namedChoice = _selection.Items.Cast<ComboBoxItem>().FirstOrDefault(item => ReferenceEquals(item.Tag, _selected));
            if (namedChoice != null) namedChoice.Content = _selected.Name;
            _selected.StationIds = Selected("工位"); _selected.AxisNames = Selected("轴");
            _selected.InputNames = Selected("输入"); _selected.OutputNames = Selected("输出");
            _selected.PreparationIds = Selected("准备项"); _selected.ResourceNames = Selected("资源");
            _selected.Actions = Selected("操作").Select(key => { var pair = SplitKey(key); return new TaskSharedMechanismAction { StationId = pair[0], ActionId = pair[1] }; }).ToList();
            foreach (string owner in _selected.Actions.Select(action => action.StationId))
                if (!_selected.StationIds.Contains(owner, StringComparer.OrdinalIgnoreCase))
                {
                    _selected.StationIds.Add(owner);
                    var choice = _choices["工位"].FirstOrDefault(box => string.Equals((string)box.Tag, owner, StringComparison.OrdinalIgnoreCase));
                    if (choice != null) choice.IsChecked = true;
                }
            _selected.TeachPoints = Selected("示教点").Select(key => { var pair = SplitKey(key); return new TaskSharedMechanismTeachPoint { AxisName = pair[0], PointId = pair[1] }; }).ToList();
        }
    }
}
