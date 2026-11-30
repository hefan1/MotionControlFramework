using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using MotionControl.EquipmentProjects;
using Newtonsoft.Json.Linq;

namespace MotionControl.Host.Wpf.Configuration
{
    public partial class EquipmentProjectView
    {
        /// <summary>只在 Host 能处理配置且工程仍是初始空白工程时显示载入入口。</summary>
        private void RefreshInitialLoadButton()
        {
            bool eligible = !_restartRequired && _openProject != null && _service.GetInitialLoadBlockedReason() == null;
            LoadInitialConfigButton.Visibility = eligible ? Visibility.Visible : Visibility.Collapsed;
            LoadInitialConfigButton.IsEnabled = eligible && !_busy;
        }

        /// <summary>先检查当前空工程和控制器状态，明确确认后才按原事务载入。</summary>
        private async void LoadInitialConfig_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _restartRequired || _openProject == null || ProjectDialogSlot.Content != null) return;
            string reason = _service.GetInitialLoadBlockedReason() ?? _getApplyBlockedReason(false);
            if (reason != null)
            {
                ShowStatus(reason, true);
                RefreshInitialLoadButton();
                return;
            }
            var dialog = new LoadEquipmentConfigurationDialog(_english,
                path => CheckInitialLoadAsync(() => _service.PreviewInitialLoad(path)),
                text => CheckInitialLoadAsync(() => _service.PreviewInitialLoadText(text)),
                InitialLoadSummary);
            if (!await ShowProjectDialogAsync(dialog, dialog.Completion, dialog.Cancel, LoadInitialConfigButton)) return;
            await ApplyProjectCandidateAsync(dialog.Preview, true);
        }

        /// <summary>检查前复查 Host 许可，文件内容在后台读取。</summary>
        private Task<MachineProjectPreview> CheckInitialLoadAsync(Func<MachineProjectPreview> check)
        {
            string reason = _getApplyBlockedReason(false);
            if (reason != null) throw new InvalidOperationException(reason);
            return Task.Run(check);
        }

        /// <summary>从已验证的包内文件读取轴、IO、工位和任务规模，供按当前设备确认。</summary>
        private string InitialLoadSummary(MachineProjectPreview preview)
        {
            var equipment = JObject.Parse(preview.GetFileContent("Parameters/Equipment.json"));
            var axes = JObject.Parse(preview.GetFileContent("HardwareConfig/AxisParameters.json"));
            var io = JObject.Parse(preview.GetFileContent("HardwareConfig/IoMapping.json"));
            int stationCount = 0;
            if (preview.Files.Contains("Parameters/TaskMachine.json", StringComparer.OrdinalIgnoreCase))
            {
                var taskMachine = JObject.Parse(preview.GetFileContent("Parameters/TaskMachine.json"));
                stationCount = ((JArray)taskMachine["stations"])?.Count ?? 0;
            }
            int taskCount = preview.Files.Count(path => path.StartsWith("Tasks/", StringComparison.OrdinalIgnoreCase));
            string name = (string)equipment["name"] ?? preview.EquipmentName;
            return name + "（" + (string)equipment["equipmentId"] + "）"
                + $" · {((JArray)axes["axes"]).Count}" + T(" 轴", " axes")
                + $" · {((JArray)io["digitalInputs"]).Count} DI · {((JArray)io["digitalOutputs"]).Count} DO"
                + $" · {stationCount}" + T(" 工位", " stations")
                + $" · {taskCount}" + T(" 任务", " tasks");
        }
    }
}
