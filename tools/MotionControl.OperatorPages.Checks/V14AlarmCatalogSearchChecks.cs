using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Host.Wpf.Configuration;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>隔离验证报警搜索与编辑、文件、语言展示的边界。</summary>
    internal static class V14AlarmCatalogSearchChecks
    {
        /// <summary>搜索真实定义及未提交输入，核对选择、指导和原文件不受影响。</summary>
        internal static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "AlarmSearch-" + Guid.NewGuid().ToString("N"));
            try
            {
                var configuration = new MachineConfigurationStore(root);
                var store = new MachineAlarmCatalogStore(configuration);
                var document = new MachineAlarmCatalogDocument();
                document.Alarms.Add(new MachineAlarmCatalogEntry { Code = "CLAMP_TIMEOUT", Message = "夹紧超时", CheckGuidance = "检查真实夹紧反馈" });
                document.Alarms.Add(new MachineAlarmCatalogEntry { Code = "OTHER", Message = "另一报警" });
                store.Save("SearchMachine", document);
                string path = Path.Combine(configuration.GetMachineDirectory("SearchMachine"), MachineAlarmCatalogStore.RelativeFilePath);
                string original = File.ReadAllText(path);
                var view = new AlarmCatalogConfigurationView(store, "SearchMachine") { OperatorIdentity = TestIdentity.Engineer() };
                var grid = (DataGrid)view.FindName("AlarmGrid");
                var filter = (TextBox)view.FindName("CatalogFilterBox");
                var message = (TextBox)view.FindName("MessageTextBox");
                Pump(view);
                Require(grid.Items.Count == 2 && ReferenceEquals(view.SelectedAlarm, view.Alarms[0]),
                    "当前报警库没有载入并选择第一条定义。");
                grid.SelectedItem = null;
                Require(((FrameworkElement)view.FindName("AlarmEditorEmpty")).Visibility == Visibility.Visible
                    && ((FrameworkElement)view.FindName("AlarmEditorFields")).Visibility == Visibility.Collapsed,
                    "明确取消选择后未显示设置空态。");
                grid.SelectedItem = view.Alarms[0];
                Require(((TextBox)view.FindName("CheckGuidanceBox")).Text == "检查真实夹紧反馈", "选中后没有显示真实检查指导。");
                filter.Text = "clamp_timeout";
                Require(grid.Items.Count == 1 && ReferenceEquals(view.SelectedAlarm, view.Alarms[0]) && !view.HasUnsavedChanges,
                    "代码筛选改变草稿或未忽略大小写。");
                filter.Text = "夹紧";
                Require(grid.Items.Count == 1 && !view.HasUnsavedChanges, "说明筛选修改了草稿。");
                message.Text = "尚未提交的草稿";
                filter.Text = "尚未提交";
                Require(grid.Items.Count == 1 && view.HasUnsavedChanges && view.Alarms[0].Message == "夹紧超时",
                    "当前表单草稿不能筛选，或筛选提交了表单。");
                filter.Text = "NO_MATCH";
                Require(grid.Visibility == Visibility.Collapsed && ((TextBlock)view.FindName("CatalogEmptyText")).Visibility == Visibility.Visible
                    && ReferenceEquals(view.SelectedAlarm, view.Alarms[0]) && message.Text == "尚未提交的草稿",
                    "零匹配没有显示空态，或丢失编辑对象和草稿。");
                ((Button)view.FindName("ClearCatalogFilterButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(filter.Text.Length == 0 && grid.Items.Count == 2 && ReferenceEquals(grid.SelectedItem, view.Alarms[0])
                    && view.HasUnsavedChanges && File.ReadAllText(path) == original, "清除筛选没有还原选择或改变了文件。");
                view.RefreshLocalizedText();
                Require(message.Text == "尚未提交的草稿" && view.HasUnsavedChanges, "语言刷新丢失草稿。");
                CheckHiddenSelectionAndSave(store);
                store.Save("Empty", new MachineAlarmCatalogDocument());
                var empty = new AlarmCatalogConfigurationView(store, "Empty");
                Require(((DataGrid)empty.FindName("AlarmGrid")).Visibility == Visibility.Collapsed, "空报警库仍显示表头。");
                typeof(AlarmCatalogConfigurationView).GetMethod("AddStopAlarm_Click", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(empty, new object[] { empty, new RoutedEventArgs() });
                Pump(empty);
                Require(empty.Alarms.Count == 1 && ReferenceEquals(empty.SelectedAlarm, empty.Alarms[0])
                    && ((FrameworkElement)empty.FindName("AlarmEditorFields")).Visibility == Visibility.Visible,
                    "新增报警没有选择并显示编辑字段。");
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
        private static void Pump(FrameworkElement view)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            view.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            ((DataGrid)view.FindName("AlarmGrid")).GetBindingExpression(ItemsControl.ItemsSourceProperty).UpdateTarget();
        }

        /// <summary>隐藏选中项后保存或选择其他报警时，仍以原编辑对象为目标并保留草稿。</summary>
        private static void CheckHiddenSelectionAndSave(MachineAlarmCatalogStore store)
        {
            var document = new MachineAlarmCatalogDocument();
            document.Alarms.Add(new MachineAlarmCatalogEntry { Code = "FIRST", Message = "第一条" });
            document.Alarms.Add(new MachineAlarmCatalogEntry { Code = "SECOND", Message = "第二条" });
            store.Save("HiddenSelection", document);
            var view = new AlarmCatalogConfigurationView(store, "HiddenSelection");
            view.OperatorIdentity = TestIdentity.Engineer();
            var grid = (DataGrid)view.FindName("AlarmGrid");
            var filter = (TextBox)view.FindName("CatalogFilterBox");
            var message = (TextBox)view.FindName("MessageTextBox");
            var frame = new System.Windows.Threading.DispatcherFrame();
            view.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            grid.GetBindingExpression(ItemsControl.ItemsSourceProperty).UpdateTarget();
            grid.SelectedItem = view.Alarms[0];
            message.Text = "隐藏时保存的草稿";
            filter.Text = "SECOND";
            Require(ReferenceEquals(view.SelectedAlarm, view.Alarms[0]) && ((Button)view.FindName("DeleteButton")).IsEnabled,
                "筛选隐藏后编辑或删除目标发生变化。");
            typeof(AlarmCatalogConfigurationView).GetMethod("SaveAlarms_Click", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(view, new object[] { view, new RoutedEventArgs() });
            var saved = store.Load("HiddenSelection");
            Require(saved.Alarms[0].Message == "隐藏时保存的草稿" && saved.Alarms[1].Message == "第二条",
                "隐藏时保存丢失编辑或写到了其他报警。");
            filter.Clear();
            message.Text = "切换前未保存的草稿";
            filter.Text = "SECOND";
            grid.SelectedItem = view.Alarms[1];
            Require(ReferenceEquals(view.SelectedAlarm, view.Alarms[1]) && view.Alarms[0].Message == "切换前未保存的草稿"
                && message.Text == "第二条" && view.HasUnsavedChanges, "隐藏后切换其他行丢失原草稿或切错编辑目标。");
            Require(store.Load("HiddenSelection").Alarms[0].Message == "隐藏时保存的草稿", "切换选择意外保存了未提交草稿。");
        }

        /// <summary>按明确事件处理方法找到页面清除按钮，不依赖显示语言。</summary>
        private static Button FindClearButton(DependencyObject parent)
        {
            foreach (object child in LogicalTreeHelper.GetChildren(parent))
            {
                var button = child as Button;
                if (button != null && (button.Content as string) == ((parent as FrameworkElement)?.TryFindResource("报警库清除搜索") as string)) return button;
                var element = child as DependencyObject;
                if (element == null) continue;
                var found = FindClearButton(element);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>失败时给出具体边界诊断。</summary>
        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
