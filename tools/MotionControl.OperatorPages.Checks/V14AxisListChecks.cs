using System;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Wpf.Monitoring;

/// <summary>验证轴表搜索、空状态与报警未知，不创建设备连接。</summary>
internal static class V14AxisListChecks
{
    internal static void Run()
    {
        var view = new AxisMonitorView(false, null, new[] {
            new AxisHardwareDefinition { Name = "Feed", ControllerId = "CARD_A", AxisNumber = 0 },
            new AxisHardwareDefinition { Name = "Press", ControllerId = "CARD_B", AxisNumber = 1 }
        });
        var grid = (DataGrid)view.FindName("AxisStatusGrid");
        var search = (TextBox)view.FindName("AxisSearchBox");
        Require(grid.Items.Count == 2 && ((Button)view.FindName("AlarmFilterButton")).Content.ToString() == "报警未确认", "断连轴或报警未知没有正确显示。");
        search.Text = "press";
        Require(grid.Items.Count == 1, "轴名称筛选没有忽略大小写。");
        search.Text = "no-match";
        Require(grid.Visibility == Visibility.Collapsed && ((TextBlock)view.FindName("AxisListEmptyText")).Visibility == Visibility.Visible, "无匹配时未显示空态。");
        ((Button)view.FindName("ClearAxisFilterButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(grid.Items.Count == 2 && grid.Visibility == Visibility.Visible, "清除筛选后未恢复列表。");
        var empty = new AxisMonitorView(false, null, null);
        Require(((TextBlock)empty.FindName("AxisListEmptyText")).Text == empty.FindResource("轴监控映射未提供").ToString(), "无轴映射时不得显示正常。");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
