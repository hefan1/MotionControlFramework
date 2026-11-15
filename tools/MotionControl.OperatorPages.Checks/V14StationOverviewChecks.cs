using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.Host.Wpf.Operation;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>独立核对总览选择、缺字段及只读导航；由检查入口显式调用。</summary>
    internal static class V14StationOverviewChecks
    {
        /// <summary>验证双工位、空步骤、输入定位和断连不显示旧步骤。</summary>
        internal static void Run()
        {
            var snapshot = new OperationSnapshot { IsPreview = true, HasRuntime = true, State = MachineRunState.Running };
            snapshot.Stations.Add(new StationOverviewData { Id = "a", Name = "工位", WaitingInputName = "Input_01" });
            snapshot.Stations.Add(new StationOverviewData { Id = "b", Name = "工位", CurrentStep = "真实动作" });
            var view = new EquipmentOverviewView();
            view.SetPreview(snapshot);
            var table = (ListView)view.FindName("StationTable");
            if (table.View != null || ScrollViewer.GetVerticalScrollBarVisibility(table) != ScrollBarVisibility.Auto)
                throw new InvalidOperationException("总览未使用可向下滚动的工位卡片");
            if (table.Items.Count != 2) throw new InvalidOperationException("总览未采用实际工位集合");
            var first = (ListBoxItem)table.Items[0];
            if (((string[])first.Content)[4] != "未提供" || !((string)first.ToolTip).Contains("采样来源"))
                throw new InvalidOperationException("缺少读取质量时，表格未直接显示未提供或丢失采样说明。");
            if (!((TextBlock)view.FindName("SelectedStationText")).Text.Contains("未提供")) throw new InvalidOperationException("缺步骤未标未提供");
            OperatorNavigationEventArgs route = null;
            view.NavigationRequested += (sender, args) => route = args;
            view.Measure(new Size(1100, 720));
            view.Arrange(new Rect(0, 0, 1100, 720));
            view.UpdateLayout();
            var card = FindCard((ListViewItem)table.Items[1]);
            if (card == null) throw new InvalidOperationException("缺少可单击定位的工位卡片");
            card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (route?.StationName != "b") throw new InvalidOperationException("重名工位卡片未按稳定标识直达工位");
            table.SelectedIndex = 0;
            ((Button)view.FindName("SelectedInputButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (route == null || route.IoPointName != "Input_01") throw new InvalidOperationException("丢失逻辑输入导航参数");
            table.SelectedIndex = 1;
            var previousRow = table.Items[1];
            var previousSelection = table.SelectedItem;
            snapshot.Stations[1].CurrentStep = "新动作";
            view.SetPreview(snapshot);
            if (!ReferenceEquals(previousRow, table.Items[1]) || !ReferenceEquals(previousSelection, table.SelectedItem))
                throw new InvalidOperationException("稳定工位刷新重建了行或丢失选择");
            if (!((TextBlock)view.FindName("SelectedStationText")).Text.Contains("新动作"))
                throw new InvalidOperationException("稳定行详情未更新");
            if (((Button)view.FindName("SelectedInputButton")).Visibility != Visibility.Collapsed) throw new InvalidOperationException("无输入仍显示定向入口");
            view.SetLanguage("en-US");
            if (((string[])((ListBoxItem)table.Items[0]).Content)[4] != "Not provided")
                throw new InvalidOperationException("英文读取质量缺失结论未显示。");
            if (!ReferenceEquals(previousSelection, table.SelectedItem)) throw new InvalidOperationException("语言切换丢失真实选择");
            view.SetLanguage("zh-CN");
            view.SetConnectionStatus(false, "断连");
            if (((Button)view.FindName("SelectedFlowButton")).IsEnabled) throw new InvalidOperationException("断连仍允许工位定位");
        }

        /// <summary>在 WPF 已排列的卡片中查找可激活的按钮。</summary>
        private static Button FindCard(DependencyObject element)
        {
            if (element is Button button) return button;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            {
                var child = FindCard(VisualTreeHelper.GetChild(element, i));
                if (child != null) return child;
            }
            return null;
        }
    }
}
