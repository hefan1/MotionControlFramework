using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Clearance;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Contracts.Safety;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Host.Wpf.Operation;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>同一 Runtime 重连后，准备页必须显示本次工程的清料方案。</summary>
    internal static class PreparationPageStateChecks
    {
        /// <summary>准备记录仍为完成时，停机报警应优先说明阻断，不显示等待检查或通过。</summary>
        internal static void RunAlarmedBanner()
        {
            var card = new SessionCard();
            var alarms = new MachineAlarmService();
            var runtime = new MachineRuntime(new MotionCardGroup(new IMotionCard[] { card }),
                alarms, new SafeSafety());
            runtime.ConfigurePreparations(new[] { new PreparedStation() });
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            runtime.PrepareAsync(null, CancellationToken.None).GetAwaiter().GetResult();
            var page = new EquipmentPreparationView(null, null);
            page.SetRuntime(runtime);
            page.SetAutomaticStartReadiness(null, false, true);
            var summary = (TextBlock)page.FindName("SummaryText");
            var guidance = (TextBlock)page.FindName("GuidanceText");
            Require(summary.Text.Contains("通过"), "测试未建立准备完成且启动检查通过的前提。");

            alarms.ReportCondition(new MachineAlarmDefinition("PREP_CHECK_ALARM", "测试停机报警",
                MachineAlarmKind.StopMachine, "检查现场", "解除后复位"), "测试工位", true, "测试停机条件有效");
            page.SetAutomaticStartReadiness(null, false, false);
            Require(runtime.State == MachineRunState.Alarmed && runtime.PreparationStations.Single().IsPrepared,
                "测试未建立停机报警与旧准备记录同时存在的前提。");
            Require(summary.Text.Contains("报警") || summary.Text.Contains("受阻"),
                "整机报警后设备准备摘要没有说明启动受阻。");
            Require(!summary.Text.Contains("待核对") && !summary.Text.Contains("通过")
                && !guidance.Text.Contains("等待当前检查"),
                "整机报警后仍将状态显示为启动条件待核对或通过。");
        }

        /// <summary>步骤没有变化的只读刷新须保留人工滚动位置。</summary>
        internal static void RunStepScrollStability()
        {
            var card = new SessionCard();
            var runtime = new MachineRuntime(new MotionCardGroup(new IMotionCard[] { card }),
                new MachineAlarmService(), new SafeSafety());
            runtime.ConfigurePreparations(new[] { new FeedbackStation() });
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            runtime.PrepareAsync(null, CancellationToken.None).GetAwaiter().GetResult();
            var page = new EquipmentPreparationView(null, null);
            page.SetRuntime(runtime);
            var window = new Window { Content = page, Width = 1350, Height = 800,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -2500, Top = -2500,
                ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            page.UpdateLayout();
            var steps = (ListBox)page.FindName("PreparationActionsList");
            var scroll = Descendant<ScrollViewer>(steps);
            Require(steps.Items.Count == 48 && steps.SelectedIndex == 47
                && scroll != null && scroll.ScrollableHeight > 0,
                "测试未建立可滚动的实际准备步骤列表。");
            var rootIndent = (Thickness)steps.Items[0].GetType().GetProperty("Indent").GetValue(steps.Items[0]);
            var childIndent = (Thickness)steps.Items[1].GetType().GetProperty("Indent").GetValue(steps.Items[1]);
            Require(rootIndent.Left == 0 && childIndent.Left == 12,
                "根步骤的空父编号或子步骤层级未正确显示。");
            scroll.ScrollToBottom();
            page.UpdateLayout();
            page.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
            page.UpdateLayout();
            Require(scroll.VerticalOffset > 0, "测试未证明当前步骤位于列表底部。");
            scroll.ScrollToTop();
            page.UpdateLayout();
            Require(scroll.VerticalOffset < 1, "测试未回到步骤列表顶部。");
            page.SetAutomaticStartReadiness(null, false, false);
            page.UpdateLayout();
            Require(scroll.VerticalOffset < 1,
                "实际步骤未变化的只读刷新仍把人工浏览位置拉回当前步骤。");
            window.Close();
            runtime.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        private static T Descendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T found) return found;
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = Descendant<T>(VisualTreeHelper.GetChild(root, index));
                if (child != null) return child;
            }
            return null;
        }

        /// <summary>筛选只改变清单，不丢失仍属于当前准备范围的工位详情与选择。</summary>
        internal static void RunSelectionOutsideFilter()
        {
            var card = new SessionCard();
            var selected = new PreparedStation("selected", "选中工位");
            var other = new PreparedStation("other", "其他工位");
            var runtime = new MachineRuntime(new MotionCardGroup(new IMotionCard[] { card }),
                new MachineAlarmService(), new ReadOnlySafety());
            runtime.ConfigurePreparations(new[] { selected, other });
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();

            var page = new EquipmentPreparationView(null, null);
            page.SetRuntime(runtime);
            var stations = (DataGrid)page.FindName("StationsGrid");
            var search = (TextBox)page.FindName("PreparationSearchBox");
            var heading = (TextBlock)page.FindName("PreparationDetailHeadingText");
            var fields = (FrameworkElement)page.FindName("PreparationDetailsFields");
            var outside = (TextBlock)page.FindName("PreparationSelectionOutsideFilterText");
            object selectedRow = stations.Items.Cast<object>().Single(row =>
                Equals(row.GetType().GetProperty("Id").GetValue(row), selected.StationId));
            stations.SelectedItem = selectedRow;
            Require(heading.Text == selected.StationName, "所选工位详情未显示。");

            search.Text = other.StationName;
            Require(stations.Items.Count == 1 && stations.SelectedItem == null
                && heading.Text == selected.StationName && fields.Visibility == Visibility.Visible
                && outside.Visibility == Visibility.Visible && outside.Text.Contains("筛选结果之外"),
                "已选工位被筛掉后，右侧详情或范围外提示丢失。");

            search.Text = string.Empty;
            Require(stations.Items.Count == 2 && ReferenceEquals(stations.SelectedItem, selectedRow)
                && outside.Visibility == Visibility.Collapsed && heading.Text == selected.StationName,
                "清除筛选后未恢复原工位的列表选中状态。");
            Require(selected.ExecuteCalls == 0 && other.ExecuteCalls == 0 && card.ConnectCalls == 1,
                "只读筛选意外执行设备准备或连接控制卡。");
            runtime.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>准备记录完成不等于启动条件已通过；横幅只接受 Host 明确的检查结论。</summary>
        internal static void RunReadinessBanner()
        {
            var card = new SessionCard();
            var runtime = new MachineRuntime(new MotionCardGroup(new IMotionCard[] { card }),
                new MachineAlarmService(), new SafeSafety());
            runtime.ConfigurePreparations(new[] { new PreparedStation() });
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            runtime.PrepareAsync(null, CancellationToken.None).GetAwaiter().GetResult();

            var page = new EquipmentPreparationView(null, null);
            page.SetRuntime(runtime);
            var summary = (TextBlock)page.FindName("SummaryText");
            var guidance = (TextBlock)page.FindName("GuidanceText");
            var mark = (TextBlock)page.FindName("PreparationMarkText");
            var accent = (Border)page.FindName("PreparationAccent");
            Require(summary.Text.Contains("待核对") && !IsGreen(accent) && mark.Text != "✓",
                "准备完成但 Host 尚未提供启动结论时，横幅错误显示通过。");

            page.SetAutomaticStartReadiness(null, true, false);
            Require(summary.Text.Contains("正在核对") && !summary.Text.Contains("通过")
                && !IsGreen(accent) && mark.Text != "✓", "Host 检查中时，横幅错误显示通过。");

            page.SetAutomaticStartReadiness(null, false, true);
            Require(summary.Text.Contains("通过") && IsGreen(accent) && mark.Text == "✓",
                "Host 已完成且通过检查时，横幅没有显示通过。");

            page.SetAutomaticStartReadiness("启动许可输入无效", false, true);
            Require(summary.Text.Contains("受阻") && guidance.Text.Contains("启动许可输入无效")
                && !IsGreen(accent) && mark.Text != "✓", "Host 已完成但有阻断时，横幅错误显示通过或未说明原因。");
            runtime.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        private static bool IsGreen(Border accent)
        { return (accent.Background as SolidColorBrush)?.Color == Color.FromRgb(56, 152, 115); }

        internal static void Run()
        {
            var card = new SessionCard();
            var runtime = new MachineRuntime(new MotionCardGroup(new IMotionCard[] { card }),
                new MachineAlarmService(), new ReadOnlySafety());
            var original = Profile("原清料动作");
            runtime.ConfigureControlledClearanceProfiles(new[] { original });
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();

            var page = new EquipmentPreparationView(null, null);
            page.SetRuntime(runtime);
            var profiles = (ComboBox)page.FindName("ClearanceProfileBox");
            var preview = (TextBlock)page.FindName("ClearancePreviewText");
            Require(ReferenceEquals(profiles.SelectedItem, original) && preview.Text.Contains("原清料动作"),
                "首次连接未展示当前工程的清料动作。");

            // 页面在后台时可能未观察到断连；重连后的只读刷新必须丢弃旧方案。
            runtime.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            var replacement = Profile("新清料动作");
            runtime.ConfigureControlledClearanceProfiles(new[] { replacement });
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            page.SetLanguage("zh-CN");

            Require(ReferenceEquals(profiles.SelectedItem, replacement) && preview.Text.Contains("新清料动作")
                && !preview.Text.Contains("原清料动作"), "同数量的清料方案更新后，页面仍显示旧动作。");
            Require(card.ConnectCalls == 2 && card.DisconnectCalls == 1,
                "页面刷新不应额外连接或断开控制卡。");
            runtime.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        private static ControlledClearanceProfile Profile(string actionName)
        {
            var inputs = new[] { new ClearanceInputCondition("清料许可", true) };
            var axes = new[] { new ClearanceAxisCondition("X", 0, 1) };
            var plan = new ControlledClearancePlan(new ControlledClearanceAction[] {
                new ClearanceAbsoluteMove(actionName, "X", 0.5, 0.1, new AxisMotionProfile(1, 2, 2),
                    inputs, axes, TimeSpan.FromSeconds(2), inputs) });
            var recovery = new ControlledClearanceRecovery(inputs, axes, Array.Empty<ClearanceRecoveryOutput>());
            return new ControlledClearanceProfile("fixture", plan, recovery,
                new[] { new ClearanceAxisLimit("X", 0, 1, 1, 2, 2) });
        }

        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }

        private sealed class SessionCard : IMotionCard
        {
            public string ControllerId => "PreparationProfileCheck";
            public bool IsConnected { get; private set; }
            public IReadOnlyCollection<IAxis> Axes => Array.Empty<IAxis>();
            public int ConnectCalls { get; private set; }
            public int DisconnectCalls { get; private set; }
            public Task ConnectAsync(CancellationToken token)
            { ConnectCalls++; IsConnected = true; return Task.CompletedTask; }
            public Task DisconnectAsync(CancellationToken token)
            { DisconnectCalls++; IsConnected = false; return Task.CompletedTask; }
        }

        private sealed class ReadOnlySafety : IMachineSafetyStatus
        {
            public Task<bool> ReadEmergencyStopActiveAsync(CancellationToken token)
            { throw new InvalidOperationException("设备准备页面不应读取安全硬件。"); }
        }

        private sealed class SafeSafety : IMachineSafetyStatus
        {
            public Task<bool> ReadEmergencyStopActiveAsync(CancellationToken token)
            { return Task.FromResult(false); }
        }

        private sealed class PreparedStation : IStationPreparation, IPreparationActionPreview
        {
            internal PreparedStation(string id = "ready-station", string name = "准备项")
            { StationId = id; StationName = name; }
            public string StationId { get; }
            public string StationName { get; }
            public IReadOnlyCollection<string> Dependencies => Array.Empty<string>();
            public IReadOnlyList<string> PreparationActions => new[] { "确认机构位置" };
            internal int ExecuteCalls { get; private set; }
            public Task ValidateStartAsync(CancellationToken token) => Task.CompletedTask;
            public Task ExecuteAsync(IProgress<StationPreparationProgress> progress, CancellationToken token)
            { ExecuteCalls++; return Task.CompletedTask; }
            public Task ValidateReadyAsync(CancellationToken token) => Task.CompletedTask;
        }

        private sealed class FeedbackStation : IStationPreparation, IPreparationActionPreview, IPreparationStepFeedback
        {
            private readonly DateTime _reportedAt = DateTime.UtcNow;
            public string StationId => "feedback";
            public string StationName => "步骤测试工位";
            public IReadOnlyCollection<string> Dependencies => Array.Empty<string>();
            public IReadOnlyList<string> PreparationActions => new[] { "按配置准备" };
            public Task ValidateStartAsync(CancellationToken token) => Task.CompletedTask;
            public Task ExecuteAsync(IProgress<StationPreparationProgress> progress, CancellationToken token) => Task.CompletedTask;
            public Task ValidateReadyAsync(CancellationToken token) => Task.CompletedTask;
            public PreparationStepReport ReadPreparationStepReport()
            {
                var steps = Enumerable.Range(1, 48).Select(number => new PreparationStepEntry(
                    "execution-" + number, number == 1 ? null : "execution-1", "prepare", "node-" + number,
                    "步骤 " + number, number == 48 ? PreparationStepState.Running : PreparationStepState.Completed,
                    string.Empty, _reportedAt.AddSeconds(-48 + number)));
                return new PreparationStepReport(PreparationStepAvailability.Available, "测试准备任务",
                    "run-1", PreparationStepRunState.Running, null, steps);
            }
        }
    }
}
