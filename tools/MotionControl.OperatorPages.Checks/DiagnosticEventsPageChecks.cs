using System;
using System.Windows.Controls;
using MotionControl.Host.Wpf.Operation;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>当前报警页不展示未接入的诊断事件入口。</summary>
    internal static class DiagnosticEventsPageChecks
    {
        /// <summary>无可用服务时不显示无法使用的页签或导出入口。</summary>
        internal static void Run()
        {
            var page = new CurrentAlarmsView();
            int navigations = 0;
            page.NavigationRequested += (sender, e) => navigations++;
            Assert(page.FindName("AlarmGrid") is DataGrid && page.FindName("DiagnosticEventsTab") == null
                && page.FindName("ExportDiagnosticPackageButton") == null, "当前报警页仍暴露未接入的诊断入口。");
            page.SetLanguage("en-US");
            Assert(navigations == 0, "查看当前报警错误触发了设备页面导航。");
        }

        /// <summary>检查失败时保留简短原因。</summary>
        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
