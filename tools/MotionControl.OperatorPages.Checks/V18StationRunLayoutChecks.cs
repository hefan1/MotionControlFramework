using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Host.Wpf;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Projection;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Views;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>核对任务工位运行与流程调试的宽窄布局、选择和真实状态边界。</summary>
    internal static class V18StationRunLayoutChecks
    {
        /// <summary>先显示工位列表和实时详情，需要时展开任务步骤。</summary>
        internal static void TaskLayout()
        {
            var session = TaskMonitorExample.Create();
            try
            {
                var view = new TaskMonitorView(session);
                view.Refresh();
                var stations = (DataGrid)view.FindName("StationsGrid");
                var list = (FrameworkElement)view.FindName("TaskStationListCard");
                var status = (FrameworkElement)view.FindName("TaskStationStatusCard");
                var flow = (Expander)view.FindName("TaskFlowExpander");
                var steps = (FrameworkElement)view.FindName("TaskStepsCard");
                var detail = (FrameworkElement)view.FindName("TaskStepDetailsCard");
                Require(list != null && steps != null && detail != null, "任务运行缺少工位、步骤和详情分区。");
                Layout(view, 1200, 760);
                Require(!flow.IsExpanded && Bounds(list, view).Right <= Bounds(status, view).Left
                    && Bounds(flow, view).Top >= Bounds(list, view).Bottom, "工位运行首屏应并排显示清单和详情，再按需查看步骤。");
                flow.IsExpanded = true;
                Layout(view, 1200, 760);
                CheckTaskStepColumns(view);
                var stationText = Descendants(stations).OfType<TextBlock>().ToArray();
                Require(stationText.Any(item => item.Name == "StationActionText")
                    && stationText.Any(item => item.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path?.Path == "Detail"),
                    "工位概览未保留各工位的真实动作及等待或异常摘要。");
                Require(double.IsNaN(stations.RowHeight), "工位摘要被固定行高截断。");
                Layout(view, 660, 760);
                Require(stations.Items.Count > 1 && stations.Visibility == Visibility.Visible
                    && Bounds(list, view).Bottom <= Bounds(status, view).Top
                    && Bounds(steps, view).Bottom <= Bounds(detail, view).Top, "窄屏未按工位、详情、步骤顺序保留可浏览内容。");
                stations.SelectedIndex = 1;
                var selected = (TaskStationRow)stations.SelectedItem;
                Require(((TextBlock)view.FindName("StepsTitle")).Text.Contains(selected.Name), "切换工位后步骤仍属于旧工位。");
                var search = (TextBox)view.FindName("StationSearchBox");
                search.Text = "inspect";
                view.Refresh();
                Require(stations.Items.Count == 1 && ((TaskStationRow)stations.Items[0]).Id == "inspect"
                    && stations.SelectedItem == null
                    && ((TextBlock)view.FindName("StationDetailsTitle")).Text == selected.Name
                    && ((TextBlock)view.FindName("StepsTitle")).Text.Contains(selected.Name)
                    && ((TextBlock)view.FindName("StationFilterNotice")).Visibility == Visibility.Visible,
                    "筛选结果混入不匹配工位，或右侧详情/步骤丢失了原查看工位上下文。");
                search.Clear();
                Layout(view, 660, 350);
                var workspaceScroll = view.FindName("TaskWorkspaceScroll") as ScrollViewer;
                Require(workspaceScroll != null && workspaceScroll.ScrollableHeight > 0
                    && steps.ActualHeight >= 200 && steps.ActualHeight <= 400
                    && detail.ActualHeight >= 200 && detail.ActualHeight <= 400,
                    "短窗口中步骤或详情被压缩，无法滚动阅读。");
                Layout(view, 1200, 760);
                Require(ReferenceEquals(selected, stations.SelectedItem) && stations.Visibility == Visibility.Visible,
                    "恢复宽屏时丢失当前工位选择。");
                // 测试中注入一条工程级投影诊断，不能混入当前步骤字段。
                var projectionConstructor = typeof(TaskProjectProjection).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
                var projection = (TaskProjectProjection)projectionConstructor.Invoke(new object[] { "已加载会话", "test", null, null,
                    session.Projection.References.ToList(), new List<string> { "其他任务的工程诊断" } });
                typeof(TaskMonitorSession).GetField("<Projection>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(session, projection);
                stations.SelectedIndex = 2;
                var tree = (TreeView)view.FindName("StepsTree");
                var branch = TaskStepTree.Flatten(((IEnumerable<TaskStepRow>)tree.ItemsSource).ToList()).Single(item => item.Node.Id == "judge");
                tree.RaiseEvent(new RoutedPropertyChangedEventArgs<object>(null, branch, TreeView.SelectedItemChangedEvent));
                var fields = ((ItemsControl)view.FindName("FlowDetails")).ItemsSource.Cast<TaskDetailField>().ToArray();
                Require(fields.Any(item => item.Name == "判断条件（定义）")
                    && ((TextBlock)view.FindName("RecordNote")).Text.Contains("尚无执行采样"), "定义条件与真实采样没有区分。");
                var globalDiagnostics = (ItemsControl)view.FindName("GlobalProjectionDiagnostics");
                var diagnosticsExpander = (Expander)view.FindName("GlobalProjectionDiagnosticsExpander");
                Require(!fields.Any(item => item.Value.Contains("其他任务的工程诊断"))
                    && globalDiagnostics.ItemsSource.Cast<TaskDetailField>().Any(item => item.Value.Contains("其他任务的工程诊断"))
                    && diagnosticsExpander.Visibility == Visibility.Visible && !diagnosticsExpander.IsExpanded,
                    "工程级诊断未与当前步骤区分并收纳。 ");
                var diagnosticItems = globalDiagnostics.ItemsSource;
                diagnosticsExpander.IsExpanded = true;
                view.Refresh();
                Require(ReferenceEquals(diagnosticItems, globalDiagnostics.ItemsSource) && diagnosticsExpander.IsExpanded,
                    "定时刷新重建了工程诊断列表或关闭了正在查看的详情。");

                // 流程调试复用真实工位与步骤数据，宽屏按工位、步骤、现场详情排列。
                view.SetStepDebugPage(true, null);
                Layout(view, 1440, 760);
                Require(flow.IsExpanded && Bounds(list, view).Right <= Bounds(flow, view).Left
                    && Bounds(flow, view).Right <= Bounds(status, view).Left
                    && ReferenceEquals(((FrameworkElement)view.FindName("TaskStepDetailsExpander")).Parent, view.FindName("StationStatusFields")),
                    "流程调试未按工位、任务步骤、现场详情三列排列。");
                Layout(view, 660, 760);
                Require(Bounds(list, view).Bottom <= Bounds(flow, view).Top
                    && Bounds(flow, view).Bottom <= Bounds(status, view).Top,
                    "流程调试窄屏未按工位、步骤、详情顺序排列。");
                view.SetStepDebugPage(false, null);
                Layout(view, 1200, 760);
                Require(!flow.IsExpanded && ReferenceEquals(((FrameworkElement)view.FindName("TaskStepDetailsExpander")).Parent, view.FindName("TaskFlowWorkspace"))
                    && Bounds(list, view).Right <= Bounds(status, view).Left,
                    "退出流程调试后未恢复工位运行的布局。");
            }
            finally { session.Machine.CloseAsync().GetAwaiter().GetResult(); }
        }

        /// <summary>步骤、类型、执行位置和查看状态各占独立列，层级行不能相互挤占或溢出。</summary>
        private static void CheckTaskStepColumns(FrameworkElement view)
        {
            var tree = (TreeView)view.FindName("StepsTree");
            var names = Descendants(tree).OfType<TextBlock>().Where(item => item.Name == "StepNameText").ToList();
            Require(names.Count > 0, "未找到实际生成的步骤名称列。");
            foreach (TextBlock name in names)
            {
                var grid = (name.Parent as DockPanel)?.Parent as Grid;
                var kind = grid?.Children.OfType<TextBlock>().FirstOrDefault(item => item.Name == "StepKindText");
                var position = grid?.Children.OfType<TextBlock>().FirstOrDefault(item => item.Name == "StepPositionText");
                var viewed = grid?.Children.OfType<TextBlock>().FirstOrDefault(item => item.Name == "StepViewedText");
                Require(kind != null && position != null && viewed != null && name.ClipToBounds
                    && name.TextTrimming == TextTrimming.CharacterEllipsis
                    && kind.TextTrimming == TextTrimming.CharacterEllipsis
                    && position.TextTrimming == TextTrimming.CharacterEllipsis,
                    "步骤名称没有限定宽度，或缺少类型、执行位置和查看状态独立列。");
                Rect nameBounds = Bounds(name, tree), kindBounds = Bounds(kind, tree);
                Rect positionBounds = Bounds(position, tree), viewedBounds = Bounds(viewed, tree);
                Require(nameBounds.Width > 0 && kindBounds.Width > 0 && positionBounds.Width > 0 && viewedBounds.Width > 0
                    && nameBounds.Right + 6 <= kindBounds.Left && kindBounds.Right <= positionBounds.Left + 1
                    && positionBounds.Right <= viewedBounds.Left + 1 && viewedBounds.Right <= tree.ActualWidth + 1
                    && viewedBounds.Left >= tree.ActualWidth - 112,
                    "步骤的名称、类型、执行位置和查看状态列发生挤占、错位或超出步骤区域：tree=" + tree.ActualWidth
                    + " name=" + nameBounds + " kind=" + kindBounds + " position=" + positionBounds
                    + " viewed=" + viewedBounds + " grid=" + grid.ActualWidth + " parents=" + DescribeAncestors(grid, tree));
            }
        }

        private static string DescribeAncestors(DependencyObject element, DependencyObject stop)
        {
            var result = new List<string>();
            for (; element != null && element != stop; element = VisualTreeHelper.GetParent(element))
                if (element is FrameworkElement item)
                    result.Add(item.GetType().Name + ":" + item.ActualWidth + ":" + item.HorizontalAlignment);
            return string.Join("/", result);
        }

        /// <summary>枚举 WPF 已生成的实际步骤元素。</summary>
        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                yield return child;
                foreach (DependencyObject nested in Descendants(child)) yield return nested;
            }
        }

        /// <summary>隐藏内部来源路径时，不能同时隐藏任务故障和恢复提示。</summary>
        internal static void TaskWarnings()
        {
            var session = TaskMonitorExample.Create();
            var state = typeof(TaskMachineController).GetField("_state", BindingFlags.Instance | BindingFlags.NonPublic);
            var original = session.Machine.GetSnapshot().State;
            try
            {
                var view = new TaskMonitorView(session);
                view.HideSourcePath();
                state.SetValue(session.Machine, TaskMachineState.Faulted);
                view.Refresh();
                var source = (TextBlock)view.FindName("SourceText");
                Require(source.Visibility == Visibility.Visible && source.Text.Contains("故障已锁存")
                    && !source.Text.Contains(session.Source), "隐藏来源路径时隐藏了真实故障提示或泄露来源路径。");
                var warningScroll = view.FindName("WarningScroll") as ScrollViewer;
                Require(warningScroll != null && warningScroll.VerticalScrollBarVisibility == ScrollBarVisibility.Auto
                    && source.TextTrimming == TextTrimming.None, "长故障及资源核查提示不能滚动阅读。");
                state.SetValue(session.Machine, original);
                view.Refresh();
                Require(source.Visibility == Visibility.Visible && source.Text.Contains("执行来源：任务列表")
                    && !source.Text.Contains("故障已锁存") && !source.Text.Contains(session.Source),
                    "故障解除后来源摘要缺失、旧故障未清除或暴露了内部路径。");
            }
            finally
            {
                state.SetValue(session.Machine, original);
                session.Machine.CloseAsync().GetAwaiter().GetResult();
            }
        }

        /// <summary>执行真实 WPF 测量与排列，不调用设备动作。</summary>
        private static void Layout(FrameworkElement view, double width, double height)
        { view.Measure(new Size(width, height)); view.Arrange(new Rect(0, 0, width, height)); view.UpdateLayout(); }

        /// <summary>取得控件相对页面的实际位置和尺寸。</summary>
        private static Rect Bounds(FrameworkElement element, FrameworkElement page)
        { return new Rect(element.TransformToAncestor(page).Transform(new Point(0, 0)), element.RenderSize); }

        /// <summary>输出可定位的检查失败说明。</summary>
        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
    }
}
