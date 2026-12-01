using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.Workbench.Checks
{
    /// <summary>检查工位按钮在反馈变化与读取故障恢复后的显示。</summary>
    internal static class StationActionsChecks
    {
        internal static void Run()
        {
            var source = new Source();
            var view = new StationOperatorActionsView(source);
            Refresh(view);
            Require(!ActionButton(view).IsEnabled, "不可操作时工位按钮仍可用。");
            var reason = (System.Windows.Controls.TextBlock)typeof(StationOperatorActionsView)
                .GetField("_blockReason", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            Require(reason.Text.Contains("请检查设备状态"), "不可操作原因没有显示在页面上。");
            source.Message = "请检查设备状态";
            Refresh(view);
            Require(reason.Text.Length == 0, "相同状态与阻止原因重复显示。");
            source.CanStart = true;
            Refresh(view);
            Require(ActionButton(view).IsEnabled, "设备条件变化后工位按钮没有刷新。");
            source.Fail = true;
            Refresh(view);
            source.Fail = false;
            Refresh(view);
            Require(ActionButton(view).IsEnabled, "读取恢复后工位按钮没有重新显示。");
            var notice = (TextBlock)typeof(StationOperatorActionsView)
                .GetField("_notice", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            ActionButton(view).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(notice.Text.Contains("操作完成") && Equals(notice.Foreground, Brushes.SeaGreen),
                "工位操作成功没有正确显示完成提示。");
            source.FailRun = true;
            ActionButton(view).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(notice.Text.Contains("工位操作未完成") && Equals(notice.Foreground, Brushes.DarkRed),
                "工位操作失败没有正确显示错误提示。");
        }

        private static void Refresh(StationOperatorActionsView view) =>
            typeof(StationOperatorActionsView).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(view, new object[] { false });

        private static Button ActionButton(StationOperatorActionsView view)
        {
            var panel = (StackPanel)typeof(StationOperatorActionsView)
                .GetField("_stations", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            return panel.Children.OfType<Border>().Select(border => border.Child).OfType<StackPanel>()
                .SelectMany(station => station.Children.OfType<WrapPanel>())
                .SelectMany(row => row.Children.OfType<Button>()).Single(button => (string)button.Content == "夹紧");
        }

        private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

        private sealed class Source : IStationOperatorActions
        {
            internal bool CanStart;
            internal bool Fail;
            internal bool FailRun;
            internal string Message = "设备已读取";
            public bool CanConfigure => false;
            public StationOperatorActionPageState ReadState()
            {
                if (Fail) throw new InvalidOperationException("反馈读取失败");
                return new StationOperatorActionPageState(new[] {
                    new StationOperatorStationDisplay("load", "上料工位", true,
                        new[] { new StationOperatorButtonDisplay("clamp", "夹紧") }) },
                    null, CanStart, Message, "无操作", "请检查设备状态");
            }
            public Task LoadCurrentFlowAsync() => Task.CompletedTask;
            public Task RunAsync(string stationId, string actionId, Action progress) => FailRun
                ? Task.FromException(new InvalidOperationException("动作失败")) : Task.CompletedTask;
            public Task StopAsync() => Task.CompletedTask;
            public void OpenConfiguration(string stationId = null) { }
        }
    }
}
