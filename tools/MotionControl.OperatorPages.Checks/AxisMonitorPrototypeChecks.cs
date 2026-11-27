using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Data;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Wpf.Monitoring;

/// <summary>核对原型轴状态列表及未知、软硬限位的只读展示。</summary>
internal static class AxisMonitorPrototypeChecks
{
    internal static void Run()
    {
        var view = new AxisMonitorView(false, null, new[] { new AxisHardwareDefinition { Name = "工艺轴", EngineeringUnit = "mm" } });
        var grid = (DataGrid)view.FindName("AxisStatusGrid");
        string[] expected = { "LogicalAxisName", "AlarmStateText", "ServoStateText", "MotionStateText", "HomedStateText", "PositionText", "VelocityText", "HardLimitText", "SoftLimitText" };
        string[] actual = grid.Columns.Cast<DataGridColumn>().Select(column => (column as DataGridTextColumn)?.Binding as Binding).Select(binding => binding?.Path.Path).ToArray();
        Require(actual.SequenceEqual(expected), "轴表未按原型显示报警、使能、运动、回零、实际位置、速度与软硬限位。");
        Require(view.FindName("AxisDetailFields") == null && view.FindName("AlarmFilterButton") is Button, "轴监控仍有重复详情，或缺少报警筛选。");
        var rows = (IList)typeof(AxisMonitorView).GetField("_axisRows", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
        object row = rows[0];
        string Read(string name) => (string)row.GetType().GetProperty(name).GetValue(row);
        Require(Read("AlarmStateText") == "未知" && Read("HardLimitText") == "未知" && Read("SoftLimitText") == "未知", "未连接时不得把报警或限位显示为正常。");
        var apply = typeof(AxisMonitorView).GetMethod("ApplyAxisStatus", BindingFlags.Instance | BindingFlags.NonPublic);
        apply.Invoke(view, new[] { row, new AxisStatus(12, 2, true, true, true, true, null, false, false, true, "驱动代码", false, 13) });
        Require(Read("PositionText") == "12 mm" && Read("VelocityText") == "2 mm/s", "显示值应来自实际位置与速度，不应混入指令位置。");
        Require(Read("AlarmStateText") == "轴报警" && Read("HardLimitText").Contains("正触发") && Read("HardLimitText").Contains("负未知")
            && Read("SoftLimitText") == "正常", "轴报警、软硬限位或未知方向没有正确区分。");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
