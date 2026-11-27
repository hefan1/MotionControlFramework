using System.Windows;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Host.Wpf
{
    public partial class MainWindow
    {
        /// <summary>初始化入口只进入当前设备准备页面，不提交设备动作。</summary>
        private async void PanelInitialize_Click(object sender, RoutedEventArgs e)
        {
            string issue = PanelInitializationIssue();
            if (!string.IsNullOrWhiteSpace(issue)) { ShowPanelNotice(issue); return; }
            NavigateToRelatedPage("设备准备", "Home");
            await _equipmentPreparationPage.PreviewInitializationAsync();
        }

        /// <summary>顶栏入口的当前只读提示；执行动作仍由准备页和运行时重新核查。</summary>
        private string PanelInitializationIssue()
        {
            var runtime = _machineRuntime;
            if (runtime == null || !runtime.IsConnectionSessionCurrent(runtime.ConnectionSessionId)) return "设备未连接，无法查看当前准备。";
            if (runtime.OperatorIdentity?.Can(IdentityPermission.Run) != true) return "当前身份没有设备准备操作权限。";
            string modeIssue = runtime.GetPanelPreparationModeIssue();
            if (!string.IsNullOrWhiteSpace(modeIssue)) return modeIssue;
            if (runtime.IsPreparing) return "设备准备正在执行。";
            if (!string.IsNullOrWhiteSpace(runtime.RecoveryBlockReason)) return runtime.RecoveryBlockReason;
            if (runtime.ControlOwner == MachineControlOwner.StationFlows && runtime.PreparationStations.Count == 0)
                return "当前设备未配置准备项目。";
            return string.Empty;
        }
    }
}
