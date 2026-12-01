using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Operation;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>核对现场宽屏并排、窄屏上下排列，并避免详情和表格互相遮挡。</summary>
    internal static class V18OperatorLayoutChecks
    {
        /// <summary>使用真实操作页检查两个视口下的主要内容位置。</summary>
        internal static void CheckPreparation()
        {
            var preparation = new EquipmentPreparationView(null, null);
            Require(preparation.FindName("PreparationSearchBox") is TextBox
                && !((Expander)preparation.FindName("ChecksExpander")).IsExpanded,
                "设备准备首屏应显示清单筛选，诊断按需展开。");
            CheckPage(preparation, (FrameworkElement)preparation.FindName("PreparationListCard"),
                (FrameworkElement)preparation.FindName("PreparationDetailsCard"), "设备准备");
        }

        /// <summary>检查设备总览的工位列表与选中详情位置。</summary>
        internal static void CheckOverview()
        {
            var overview = new EquipmentOverviewView();
            overview.SetPreview(FourWorkspacesPreviewWindow.CreateExampleSnapshot());
            var cards = (ListView)overview.FindName("StationTable");
            var disclosure = (Expander)overview.FindName("OverviewDetailsExpander");
            var stationPanel = (Border)overview.FindName("StationStatusCard");
            var allStations = (Button)overview.FindName("AllStationsButton");
            var startup = (Expander)overview.FindName("StartupPathExpander");
            foreach (double width in new[] { 1200d, 700d })
            {
                Layout(overview, width, 760);
                Require(!disclosure.IsExpanded && cards.ActualWidth > width - 70
                    && Bounds(cards, overview).Bottom <= Bounds(disclosure, overview).Top,
                    "总览首屏应优先显示宽幅工位卡片，详细证据按需展开。");
                Require(stationPanel.ActualHeight < 250 && Equals(allStations.Content, "查看全部工位")
                    && Bounds((Border)overview.FindName("AlertBanner"), overview).Bottom <= Bounds(startup, overview).Top,
                    "总览工位卡应按内容排布，报警和启动路径依次显示。");
            }

            var runtime = new MachineRuntime(new MotionCardGroup(new[] { new GuardCard { IsConnected = true } }), new MachineAlarmService(), new GuardSafety(), controlOwner: MachineControlOwner.TaskEngine);
            runtime.ConfigurePreparations(new[] { new UnpreparedStation() });
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            var liveOverview = new EquipmentOverviewView();
            liveOverview.SetConnectionStatus(true, null);
            liveOverview.SetTaskSessionIdentityProvider(() => runtime);
            liveOverview.SetTaskSessionStateProvider(() => true);
            liveOverview.SetTaskPreparationScopeProvider((current, session) => true);
            liveOverview.SetTaskStationProvider(() => new[] { new StationOverviewData { Id = "station", Name = "当前工位", CurrentStep = "待准备" } });
            liveOverview.SetRuntime(runtime);
            string action = ((TextBlock)liveOverview.FindName("NextActionText")).Text;
            Require(action.Contains("设备准备") && action.Contains("启动条件") && !action.Contains("复位后启动"),
                "未完成设备准备时，总览没有提示先完成准备并核对启动条件。实际提示：" + action);
            var reasonMethod = typeof(EquipmentOverviewView).GetMethod("BuildStationReason", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var readySnapshot = new OperationSnapshot { State = MachineRunState.Ready, ControlOwner = MachineControlOwner.TaskEngine };
            string Reason() => (string)reasonMethod.Invoke(liveOverview, new object[] { readySnapshot });
            Require(Reason().Contains("设备准备未完成") && !Reason().Contains("已满足启动检查"),
                "查看原因声称已满足启动检查，覆盖了尚未完成的设备准备。");
            liveOverview.SetAutomaticStartReadiness("轴未使能", false);
            Require(Reason().Contains("轴未使能"), "查看原因覆盖了具体启动拦截。");
            liveOverview.SetAutomaticStartReadiness(null, true);
            Require(Reason().Contains("正在检查"), "查看原因覆盖了正在检查的状态。");
            liveOverview.SetAutomaticStartReadiness(null, false);
            liveOverview.SetAxisMappingStatus(0, 13);
            Require(((TextBlock)liveOverview.FindName("NextActionText")).Text.Contains("轴映射"),
                "准备提示覆盖了缺少轴映射的当前处理指引。");
            Require(((Button)liveOverview.FindName("AutomaticStartActionButton")).Visibility == Visibility.Collapsed,
                "缺少轴映射时仍显示设备准备快捷入口。");
            liveOverview.SetAxisMappingStatus(13, 13);
            var safetyChanging = typeof(MachineRuntime).GetField("_onlineSafetyInputsChanging", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            safetyChanging.SetValue(runtime, true);
            liveOverview.RefreshDisplay();
            Require(((Button)liveOverview.FindName("AutomaticStartActionButton")).Visibility == Visibility.Collapsed
                && ((TextBlock)liveOverview.FindName("NextActionText")).Text.Contains("准备范围待确认"),
                "任务入口安全输入变更期间仍把准备范围当作已确认。");
            safetyChanging.SetValue(runtime, false);
            var clearing = typeof(MachineRuntime).GetField("_clearing", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            clearing.SetValue(runtime, true);
            liveOverview.RefreshDisplay();
            Require(((TextBlock)liveOverview.FindName("NextActionText")).Text.Contains("停止清料"),
                "准备提示覆盖了清料进行中的操作指引。");
            Require(((Button)liveOverview.FindName("AutomaticStartActionButton")).Visibility == Visibility.Collapsed,
                "清料进行中仍显示准备或轴手动快捷入口。");
            clearing.SetValue(runtime, false);
            liveOverview.SetConnectionStatus(false, "断连");
            Require(!((TextBlock)liveOverview.FindName("NextActionText")).Text.Contains("完成设备准备"),
                "连接失效时仍把准备状态显示为已确认。");

            var taskRuntime = new MachineRuntime(new MotionCardGroup(new[] { new GuardCard { IsConnected = true } }), new MachineAlarmService(), new GuardSafety(), controlOwner: MachineControlOwner.TaskEngine);
            taskRuntime.ConfigurePreparations(new[] { new UnpreparedStation() });
            taskRuntime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            var taskOverview = new EquipmentOverviewView();
            taskOverview.SetConnectionStatus(true, null);
            taskOverview.SetRuntime(taskRuntime);
            taskOverview.SetTaskSessionIdentityProvider(() => null);
            taskOverview.SetTaskSessionStateProvider(() => false);
            var taskAction = (Button)taskOverview.FindName("StatusActionButton");
            Require(taskAction.Visibility == Visibility.Visible && Equals(taskAction.Content, "查看工位运行")
                && ((TextBlock)taskOverview.FindName("MachineStateText")).Text == "设备流程待读取"
                && ((ListView)taskOverview.FindName("StationTable")).Visibility == Visibility.Collapsed,
                "任务未读取时应显示单一操作入口和已确认的工位空态。");
            taskOverview.SetLanguage("en-US");
            Require(Equals(taskAction.Content, "View station operation"), "工位运行入口缺少英文资源。");
            taskOverview.SetLanguage("zh-CN");
            taskOverview.SetTaskSessionStateProvider(null);
            Require(!((TextBlock)taskOverview.FindName("NextActionText")).Text.Contains("完成设备准备"),
                "任务会话身份未确认时，仍把旧配置准备状态显示为当前结论。");
            Require(((Button)taskOverview.FindName("AutomaticStartActionButton")).Visibility == Visibility.Collapsed,
                "任务会话身份未确认时仍按旧准备配置显示快捷入口。");
            object validTaskSession = new object();
            taskOverview.SetTaskSessionIdentityProvider(() => validTaskSession);
            Require(((Button)taskOverview.FindName("AutomaticStartActionButton")).Visibility == Visibility.Collapsed,
                "任务准备范围尚未确认发布时仍显示快捷入口。");
            bool published = true;
            taskOverview.SetTaskPreparationScopeProvider((current, session) => published);
            Require(((Button)taskOverview.FindName("AutomaticStartActionButton")).Visibility == Visibility.Visible,
                "确认当前任务会话后没有恢复设备准备快捷入口。");
            safetyChanging.SetValue(taskRuntime, true);
            taskOverview.RefreshDisplay();
            Require(((Button)taskOverview.FindName("AutomaticStartActionButton")).Visibility == Visibility.Collapsed
                && ((TextBlock)taskOverview.FindName("NextActionText")).Text.Contains("准备范围待确认"),
                "任务入口的安全输入变更期间仍把准备范围当作已确认。");
            safetyChanging.SetValue(taskRuntime, false);
            published = false;
            taskOverview.RefreshDisplay();
            Require(((Button)taskOverview.FindName("AutomaticStartActionButton")).Visibility == Visibility.Collapsed
                && ((TextBlock)taskOverview.FindName("NextActionText")).Text.Contains("准备范围待确认"),
                "任务仍有身份但准备会话失效时沿用了旧范围或快捷入口。");
            var taskReadySnapshot = new OperationSnapshot { State = MachineRunState.Ready, ControlOwner = MachineControlOwner.TaskEngine };
            var taskReason = (string)reasonMethod.Invoke(taskOverview, new object[] { taskReadySnapshot });
            Require(taskReason.Contains("准备范围待确认") && !taskReason.Contains("已满足启动检查"),
                "任务准备范围失效后，查看原因仍声称启动检查通过。");
            var stateField = typeof(MachineRuntime).GetField("_state", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var originalState = taskRuntime.State;
            stateField.SetValue(taskRuntime, MachineRunState.Ready);
            taskOverview.SetAutomaticStartReadiness("旧逻辑轴 X 尚未使能", true);
            Require(((TextBlock)taskOverview.FindName("MachineStateText")).Text.Contains("正在检查")
                && ((TextBlock)taskOverview.FindName("NextActionText")).Text.Contains("正在检查")
                && ((Button)taskOverview.FindName("AutomaticStartActionButton")).Visibility == Visibility.Collapsed,
                "启动条件检查中仍显示旧阻断原因或旧轴快捷入口。");
            taskOverview.SetAutomaticStartReadiness("逻辑轴 X 尚未使能", false);
            var shortcut = (Button)taskOverview.FindName("AutomaticStartActionButton");
            OperatorNavigationEventArgs destination = null;
            taskOverview.NavigationRequested += (sender, args) => destination = args;
            Require(shortcut.Visibility == Visibility.Visible && shortcut.Content.ToString() == "打开轴手动",
                "已确认轴拦截时没有显示轴手动入口。");
            shortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(destination?.Page == "轴手动", "快捷按钮文案为轴手动时却跳到了其他页面。");
            published = true;
            taskOverview.SetAutomaticStartReadiness(null, false);
            Require(shortcut.Content.ToString() == "设备准备", "已确认准备范围时没有显示准备入口。");
            destination = null;
            published = false;
            shortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(destination == null, "点击前准备范围失效时仍沿旧快捷入口导航。");
            stateField.SetValue(taskRuntime, originalState);
            int scopeReads = 0;
            taskOverview.SetTaskPreparationScopeProvider((current, session) => ++scopeReads == 1);
            Require(((Button)taskOverview.FindName("AutomaticStartActionButton")).Visibility == Visibility.Collapsed
                && ((TextBlock)taskOverview.FindName("NextActionText")).Text.Contains("准备范围待确认"),
                "采样过程中发布范围失效后仍显示旧准备结论。");
            taskOverview.SetTaskPreparationScopeProvider((current, session) => throw new InvalidOperationException("范围读取失败"));
            Require(((Button)taskOverview.FindName("AutomaticStartActionButton")).Visibility == Visibility.Collapsed,
                "准备范围校验抛错时仍显示设备准备快捷入口。");
            taskOverview.SetTaskSessionIdentityProvider(() => throw new InvalidOperationException(new string('错', 1200) + "错误末尾"));
            Layout(taskOverview, 700, 760);
            var statusScroll = (ScrollViewer)taskOverview.FindName("TaskRunStatusScroll");
            Require(statusScroll != null && statusScroll.ScrollableHeight > 0
                && ((FrameworkElement)taskOverview.FindName("StationStatusCard")).ActualHeight < 250
                && ((Expander)taskOverview.FindName("OverviewDetailsExpander")).Visibility == Visibility.Collapsed,
                "长任务读取异常撑开空态、显示了失效详情，或者完整错误无法滚动查看。");
            statusScroll.ScrollToEnd();
            Layout(taskOverview, 700, 760);
            Require(statusScroll.VerticalOffset >= statusScroll.ScrollableHeight - 1
                && ((TextBlock)taskOverview.FindName("TaskRunStatusText")).Text.EndsWith("错误末尾"),
                "长任务读取异常的末尾不可达。");
        }

        /// <summary>宽屏应同时看到列表与详情，窄屏应按阅读顺序改为上下布局。</summary>
        private static void CheckPage(FrameworkElement view, FrameworkElement list, FrameworkElement detail, string page)
        {
            Layout(view, 1200, 760);
            Rect wideList = Bounds(list, view);
            Rect wideDetail = Bounds(detail, view);
            Require(wideList.Width > 300 && wideDetail.Width > 150 && wideDetail.Left >= wideList.Right,
                page + "宽屏没有把详情放在列表右侧。");
            Require(wideDetail.Top < wideList.Bottom && wideDetail.Bottom <= 760,
                page + "宽屏详情不可见或超出页面。");

            Layout(view, 700, 760);
            Rect narrowList = Bounds(list, view);
            Rect narrowDetail = Bounds(detail, view);
            Require(narrowList.Width > 300 && narrowDetail.Width > 150 && narrowDetail.Top >= narrowList.Bottom,
                page + "窄屏没有按列表在上、详情在下排列。");
            Require(narrowDetail.Height >= 96 && narrowDetail.Bottom <= 760,
                page + "窄屏详情空态未完整显示。");
        }

        /// <summary>执行 WPF 测量与排列，不触发设备读取或动作。</summary>
        private static void Layout(FrameworkElement view, double width, double height)
        {
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
        }

        /// <summary>取得控件相对页面的实际位置与尺寸。</summary>
        private static Rect Bounds(FrameworkElement element, FrameworkElement page)
        {
            Point position = element.TransformToAncestor(page).Transform(new Point(0, 0));
            return new Rect(position, element.RenderSize);
        }

        /// <summary>用清晰场景描述输出布局回归失败。</summary>
        private static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); }

        /// <summary>只安装未准备项，不允许测试触发设备动作。</summary>
        private sealed class UnpreparedStation : IStationPreparation
        {
            public string StationId => "inspection";
            public string StationName => "测试工位";
            public IReadOnlyCollection<string> Dependencies => Array.Empty<string>();
            public Task ValidateStartAsync(CancellationToken token) => throw new InvalidOperationException("禁止动作检查。");
            public Task ExecuteAsync(IProgress<StationPreparationProgress> progress, CancellationToken token) => throw new InvalidOperationException("禁止回零。");
            public Task ValidateReadyAsync(CancellationToken token) => throw new InvalidOperationException("禁止验收读取。");
        }
    }
}
