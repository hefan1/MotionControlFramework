using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Wpf.ManualDebug;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Operation;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>当前任务工作台、报警和 IO 复用原页面，关联返回不重建控件或改变设备。</summary>
    internal static class HostNavigationChecks
    {
        internal static void Run()
        {
            var card = new GuardCard { IsConnected = true };
            var alarms = new MachineAlarmService();
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }), alarms, new GuardSafety(),
                controlOwner: MachineControlOwner.TaskEngine);
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            alarms.ReportCondition(new MachineAlarmDefinition("REVIEW", "核查测试输入", MachineAlarmKind.NonStop),
                "未验证来源", true, "当前报警记录");
            var window = new MainWindow();
            try
            {
                var taskRun = new UserControl { Content = new TextBlock { Text = "当前任务工位" } };
                var io = new IoMonitorView(false, runtime, null, null, null, null);
                window.SetTaskMonitorPage(taskRun); window.SetIoMonitorPage(io);
                window.SetMachineRuntime(runtime); window.SetMotionCardConnectionStatus(true);
                var sidebar = (StackPanel)window.FindName("SidebarNavigation");
                var content = (ContentControl)window.FindName("ManualDebugContent");
                Select(sidebar, "当前报警");
                var page = content.Content as CurrentAlarmsView;
                Require(page != null, "当前报警导航没有使用正式页面。");
                var grid = (DataGrid)page.FindName("AlarmGrid");
                Require(grid.Items.Count == 1, "Host 没有接入同一 Runtime 的报警。");
                string selected = ((AlarmDisplayRow)grid.SelectedItem).Key;
                OperatorNavigationEventArgs request = null;
                page.NavigationRequested += (sender, args) => request = args;
                ((Button)page.FindName("IoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var tabs = ((UserControl)content.Content).FindName("AxisIoTabs") as TabControl;
                Require(tabs?.SelectedIndex == 1 && ReferenceEquals(tabs.SelectedContent, io)
                    && request?.Page == "IO监控" && request.IoPointName == null && request.StationName == null,
                    "未验证报警没有打开原 IO 页面，或凭名称定向信号。");
                Require(((TextBlock)window.FindName("PageDescription")).Text.Contains("未自动定位"),
                    "普通报警导航没有提示人员核对先前选择。");
                Return(window);
                Require(ReferenceEquals(content.Content, page) && ((AlarmDisplayRow)grid.SelectedItem).Key == selected,
                    "从 IO 返回后重建了报警页或改变选择。");
                request = null;
                ((Button)page.FindName("FlowButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(Contains(content, taskRun) && request?.Page == "工位运行" && request.StationName == null,
                    "报警查看工位没有进入同一任务工作台，或错误定向。");
                Return(window);
                Require(ReferenceEquals(content.Content, page) && ((AlarmDisplayRow)grid.SelectedItem).Key == selected,
                    "从任务工位返回后没有恢复原报警对象。");
                var configuration = new UserControl(); window.SetTaskConfigurationPage(configuration);
                Select(sidebar, "工位配置");
                Require(ReferenceEquals(content.Content, configuration), "工位配置没有使用当前页面。");
                window.ShowTaskRun();
                Require(Contains(content, taskRun), "从配置查看运行没有使用同一任务页。");
                Return(window);
                Require(ReferenceEquals(content.Content, configuration) && card.Calls == 0 && alarms.Alarms.Count == 1,
                    "关联返回没有恢复配置，或只读导航改变了设备/报警。");
            }
            finally { runtime.InvalidateConnectionSessionOnLoss(); window.Close(); }
        }
        private static void Select(StackPanel sidebar, string name)
        { sidebar.Children.OfType<ToggleButton>().Single(button => Equals(button.Tag, name)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }
        private static void Return(MainWindow window)
        { ((Button)window.FindName("OperationReturnButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        private static bool Contains(DependencyObject root, DependencyObject wanted)
        {
            if (ReferenceEquals(root, wanted)) return true;
            return LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().Any(child => Contains(child, wanted));
        }
        private static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); }
    }
}
