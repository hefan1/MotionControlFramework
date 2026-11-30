using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MotionControl.TaskEngine.Device.Actions;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    /// <summary>按现场用途分类选择步骤；目录仅包含正式任务编辑器已支持的类型。</summary>
    internal partial class TaskStepTypeDialog : Window
    {
        /// <summary>确认后返回稳定的节点类型，不使用显示名称创建任务。</summary>
        internal string SelectedKind { get; private set; }
        /// <summary>当前语言用于类型说明和筛选提示。</summary>
        private readonly bool _english;
        /// <summary>当前支持的步骤及其分类、说明，不注册任何执行能力。</summary>
        private readonly List<StepChoice> _choices = new List<StepChoice>();
        /// <summary>构造中的选择变化不触发筛选。</summary>
        private bool _ready;
        /// <summary>与原型一致的常用项；仅列出当前正式节点工厂已经支持的类型。</summary>
        private static readonly string[] CommonKinds = { "MoveAxis", "WaitInput", "SetOutput", "WaitOutput", "Delay", "CallTask", "WaitAxisPosition", "ConditionBranch" };

        /// <summary>将新增步骤入口呈现为可搜索的两列目录，并明确显示插入位置。</summary>
        internal TaskStepTypeDialog(string language, string insertionContext = null)
        {
            InitializeComponent();
            _english = language == "en-US";
            TaskEditingUi.SetLanguage(this, language);
            Title = Heading.Text = _english ? "Add step" : "新增步骤";
            InsertionContext.Text = insertionContext ?? (_english ? "Choose a step to add." : "点击步骤卡片添加。" );
            SearchBox.Tag = _english ? "Search name, purpose or type" : "搜索步骤名称、用途或类型";
            System.Windows.Automation.AutomationProperties.SetName(SearchBox, (string)SearchBox.Tag);
            CancelButton.Content = TaskEditingUi.T(this, "取消");
            EmptyText.Text = _english ? "No matching step types" : "没有匹配的步骤类型";
            foreach (var group in new[] { "常用", "全部", "运动", "IO 与反馈", "流程组织", "数据", "资源协作" })
                CategoryBox.Items.Add(new ComboBoxItem { Tag = group, Content = GroupName(group) });
            CategoryBox.SelectedIndex = 0;
            Add("MoveAxis", "运动", "选择逻辑轴、目标点位和速度", "Axis, target position and speed");
            Add("MoveAxisGroup", "运动", "各轴分别定位，全部到位后继续", "Position each axis and wait for all");
            Add("CoordinatedMove", "运动", "多轴沿直线同时运动到目标位置", "Move axes along a coordinated straight line");
            Add("Home", "运动", "按轴配置执行回零", "Home with configured axis parameters");
            Add("Stop", "运动", "按任务定义执行轴停止命令", "Execute the configured axis stop command");
            Add("WaitAxisPosition", "运动", "核对目标位置与到位容差", "Check target position and tolerance");
            Add("WaitInput", "IO 与反馈", "等待逻辑输入达到期望状态", "Wait for an expected input state");
            Add("WaitOutput", "IO 与反馈", "核对输出读回，不代替机构反馈", "Check output readback, not mechanism feedback");
            Add("ReadInput", "IO 与反馈", "把输入反馈保存到设备变量", "Store input feedback in a variable");
            Add("ReadInputWord", "IO 与反馈", "读取有效的多路输入编码", "Read a valid multi-input code");
            Add("WaitExclusiveInputs", "IO 与反馈", "等待两路输入的互斥结果", "Wait for mutually exclusive inputs");
            Add("SetOutput", "IO 与反馈", "设置逻辑输出 ON 或 OFF", "Set a logical output ON or OFF");
            Add("Sequence", "流程组织", "按照顺序执行一组步骤", "Execute steps in order");
            Add("ParallelGroup", "流程组织", "多分支同时执行，完成后汇合", "Run branches together and join");
            Add("ConditionBranch", "流程组织", "按条件选择成立或不成立分支", "Choose the true or false branch");
            Add("WaitCondition", "流程组织", "等待变量比较或组合条件成立", "Wait for a comparison or combined condition");
            Add("CallTask", "流程组织", "复用任务库中的已有任务", "Reuse a task from the library");
            Add("Delay", "流程组织", "等待设定的工艺时间", "Wait for a configured duration");
            Add("SetVariable", "数据", "为设备变量设置明确的值", "Assign a value to a device variable");
            Add("WriteRecord", "数据", "通过配置的存储服务保存记录", "Write using the configured record service");
            Add("ResourceScope", "资源协作", "占用共享资源，退出核对后释放", "Claim resources and verify before release");
            _ready = true;
            RefreshChoices();
        }

        /// <summary>存在已登记动作时才在设备步骤目录提供具名动作入口。</summary>
        internal TaskStepTypeDialog(string language, string insertionContext, DeviceActionRegistry actions)
            : this(language, insertionContext)
        {
            if (actions?.Descriptors.Count > 0)
            {
                Add("DeviceAction", "IO 与反馈", "执行设备登记的具名动作并等待反馈", "Run a registered device action and wait for feedback");
                RefreshChoices();
            }
        }

        /// <summary>登记展示资料，节点名称与既有工厂保持一致。</summary>
        private void Add(string kind, string group, string chinese, string english)
        { _choices.Add(new StepChoice { Kind = kind, Group = group, Name = TaskEditingUi.T(this, TaskEditorNodes.NewName(kind)), Note = _english ? english : chinese }); }

        /// <summary>翻译少量固定分类，分类值保持稳定。</summary>
        private string GroupName(string group)
        {
            if (!_english) return group == "常用" ? "常用步骤" : group == "全部" ? "全部步骤" : group;
            switch (group)
            {
                case "常用": return "Common steps";
                case "运动": return "Motion";
                case "IO 与反馈": return "IO and feedback";
                case "流程组织": return "Flow";
                case "数据": return "Data";
                case "资源协作": return "Resources";
                default: return "All types";
            }
        }

        /// <summary>搜索立即刷新目录，不创建步骤。</summary>
        private void FilterChanged(object sender, TextChangedEventArgs e) { if (_ready) RefreshChoices(); }
        /// <summary>分类筛选只控制可见类型。</summary>
        private void CategoryChanged(object sender, SelectionChangedEventArgs e) { if (_ready) RefreshChoices(); }

        /// <summary>保留仍在筛选结果内的选择；名称和用途都能搜索。</summary>
        private void RefreshChoices()
        {
            string selected = (StepTypes.SelectedItem as ListBoxItem)?.Tag as string;
            string category = CategoryBox.SelectedValue as string;
            string query = SearchBox.Text.Trim();
            StepTypes.Items.Clear();
            foreach (var choice in _choices.Where(item => (category == "全部" || item.Group == category
                || category == "常用" && (query.Length > 0 || CommonKinds.Contains(item.Kind)))
                && (item.Name + " " + item.Kind + " " + item.Note).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                var content = new StackPanel();
                content.Children.Add(new TextBlock { Text = choice.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                content.Children.Add(new TextBlock { Text = choice.Note, TextWrapping = TextWrapping.Wrap, FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0x75, 0x8B)), Margin = new Thickness(0, 5, 0, 0) });
                var layout = new DockPanel();
                var group = new TextBlock { Text = GroupName(choice.Group), FontSize = 11, Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0x75, 0x8B)) };
                DockPanel.SetDock(group, Dock.Right);
                layout.Children.Add(group);
                layout.Children.Add(content);
                var card = new Button { Content = layout, Tag = choice.Kind, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0), Padding = new Thickness(10, 8, 10, 8), MinHeight = 58, Focusable = false };
                card.Click += Choose_Click;
                var row = new ListBoxItem { Content = card, Tag = choice.Kind, ToolTip = GroupName(choice.Group) + " · " + choice.Name };
                StepTypes.Items.Add(row);
                if (choice.Kind == selected) row.IsSelected = true;
            }
            EmptyText.Visibility = StepTypes.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        /// <summary>点击可见类型卡片即确认；筛选和键盘移动选择都不会触发插入。</summary>
        private void Choose_Click(object sender, RoutedEventArgs e)
        {
            var row = StepTypes.Items.Cast<ListBoxItem>().FirstOrDefault(item => ReferenceEquals(item.Content, sender));
            if (row == null) return;
            row.IsSelected = true;
            AcceptSelection();
        }
        /// <summary>在类型列表按 Enter 确认当前项，方向键只浏览。</summary>
        private void Choose_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || StepTypes.SelectedItem == null) return;
            e.Handled = true;
            AcceptSelection();
        }
        /// <summary>只返回目录中当前明确选择的类型，由调用方放入正确列表。</summary>
        private void AcceptSelection()
        {
            if (!(StepTypes.SelectedItem is ListBoxItem row)) return;
            SelectedKind = row.Tag as string;
            DialogResult = true;
        }
        /// <summary>取消保持任务定义不变。</summary>
        private void Cancel(object sender, RoutedEventArgs e) { DialogResult = false; }

        /// <summary>目录的展示项，不承担执行或验证。</summary>
        private sealed class StepChoice
        {
            /// <summary>节点工厂使用的稳定类型。</summary>
            internal string Kind { get; set; }
            /// <summary>固定用途分组。</summary>
            internal string Group { get; set; }
            /// <summary>当前语言的步骤名称。</summary>
            internal string Name { get; set; }
            /// <summary>现场可读的用途描述。</summary>
            internal string Note { get; set; }
        }
    }
}
