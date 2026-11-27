using System;
using System.Linq;
using System.Threading;
using System.Windows;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.Host.Wpf
{
    public partial class MainWindow
    {
        private bool _isPanelAlarmClearing;

        /// <summary>显示已有报警和设备状态所能确认的原因；实际清除仍重新采样。</summary>
        private string PanelClearAlarmIssue()
        {
            MachineRuntime runtime = _machineRuntime;
            if (runtime == null) return "控制器未连接。";
            if (_isPanelAlarmClearing) return "正在核对报警。";
            try
            {
                runtime.CaptureOperatorPermission(IdentityPermission.Run);
                if (!runtime.IsConnectionSessionCurrent(runtime.ConnectionSessionId)) return "控制器连接未确认。";
                var alarms = runtime.AlarmService.Alarms;
                var emergency = runtime.GetPanelClearCandidate();
                if (emergency != null) return emergency.ConditionActive ? "急停反馈待确认，请先释放急停。" : null;
                var other = alarms.FirstOrDefault();
                return other == null ? "无可清除的报警。" : other.SourceName + "/" + other.Definition.Code
                    + (other.ConditionActive ? "：报警条件仍在。" : "：清除条件未确认。");
            }
            catch (Exception error) { return error.Message; }
        }

        /// <summary>按键无二次确认；执行入口重查身份、连接、急停及停稳反馈。</summary>
        private async void PanelClearAlarms_Click(object sender, RoutedEventArgs e)
        {
            MachineRuntime runtime = _machineRuntime;
            if (runtime == null || _isPanelAlarmClearing)
            {
                ShowPanelNotice(runtime == null ? "控制器未连接。" : "正在核对报警。");
                return;
            }
            try
            {
                long identity = runtime.CaptureOperatorPermission(IdentityPermission.Run);
                if (runtime.GetPanelClearCandidate() == null)
                {
                    ShowPanelNotice(PanelClearAlarmIssue() ?? "无可清除的报警。");
                    return;
                }
                _isPanelAlarmClearing = true;
                await runtime.ClearEmergencyStopAlarmAsync(identity, CancellationToken.None,
                    () => ReferenceEquals(Volatile.Read(ref _machineRuntime), runtime));
                if (ReferenceEquals(_machineRuntime, runtime))
                    ShowPanelNotice(runtime.AlarmService.Alarms.Count == 0 ? "急停报警已清除。" : "急停报警已清除；其他报警仍需处理。");
            }
            catch (Exception error)
            {
                if (ReferenceEquals(_machineRuntime, runtime)) ShowPanelNotice("清除报警结果未确认：" + error.Message);
            }
            finally { _isPanelAlarmClearing = false; }
        }
    }
}
