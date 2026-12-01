using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using MotionControl.EquipmentProjects;

namespace MotionControl.Host.Wpf
{
    public partial class App
    {
        /// <summary>新建或导入后重开时的单次导航参数；只选择设备工程页，不改变设备状态。</summary>
        private const string EquipmentProjectPageOption = "--show-equipment-project";
        /// <summary>本次明确选择的新工程根目录；正常关闭成功前不能启动另一 Host。</summary>
        private string _pendingEquipmentProjectRoot;
        /// <summary>本次正常重开后是否显示设备工程页；普通打开保留设备总览。</summary>
        private bool _pendingShowEquipmentProject;
        /// <summary>主窗口所有正常退出检查已完成，允许在释放进程锁后打开新工程。</summary>
        private bool _equipmentProjectOpenApproved;

        /// <summary>检查新工程入口及当前设备状态，再申请正常关闭；新建或导入可指定重开后进入设备工程，不修改全局默认工程。</summary>
        private void RequestOpenEquipmentProject(string projectFile, bool showEquipmentProject)
        {
            string root = MachineProjectCreationService.ReadProjectRoot(projectFile);
            string currentRoot = Directory.GetParent(_configurationStore.GetMachineDirectory(MachineId)).FullName;
            if (string.Equals(root.TrimEnd(Path.DirectorySeparatorChar), currentRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(ProjectText("此工程已经打开。", "This project is already open."));
            ValidateEquipmentProjectDestination(root);
            string reason = GetEquipmentProjectApplyBlockedReason(false);
            if (!string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException(reason);
            var answer = MessageBox.Show(_mainWindow,
                ProjectText("当前工程及记录将保留。软件将正常关闭，再打开以下工程；不会启动设备。\n", "The current project and records will be retained. The application will close normally and open the following project, without starting the equipment.\n") + root,
                ProjectText("打开设备工程", "Open equipment project"), MessageBoxButton.OKCancel, MessageBoxImage.Information);
            if (answer != MessageBoxResult.OK) return;
            // 确认期间目录也可能变化，关闭原工程之前按下一进程的启动规则再次核对。
            ValidateEquipmentProjectDestination(root);
            reason = GetEquipmentProjectApplyBlockedReason(false);
            if (!string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException(reason);
            InvalidateCommunicationRuntime("设备工程正在切换，请在新工程重新连接通讯设备。");
            _pendingEquipmentProjectRoot = root;
            _pendingShowEquipmentProject = showEquipmentProject;
            _equipmentProjectOpenApproved = false;
            try { _mainWindow.Close(); }
            catch { CancelEquipmentProjectOpen(); throw; }
            // 同步取消关闭时立即撤销请求；异步关闭失败由关闭事件的失败分支撤销。
            if (!_equipmentProjectOpenApproved && _mainWindow.IsLoaded && !_shutdownDisconnectInProgress) CancelEquipmentProjectOpen();
        }

        /// <summary>创建和打开共用实际启动参数的目录规则，并禁止新旧工程目录相同或互相包含。</summary>
        private void ValidateEquipmentProjectDestination(string destinationRoot)
        {
            string productionRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MotionControlFramework", "Configurations");
            string root = SimulationConfigurationRoot.Parse(new[] { "--simulation-config-root", destinationRoot }, productionRoot);
            string currentRoot = Path.GetFullPath(Directory.GetParent(_configurationStore.GetMachineDirectory(MachineId)).FullName)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(root, currentRoot, StringComparison.OrdinalIgnoreCase)
                || root.StartsWith(currentRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || currentRoot.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(ProjectText("请选择与当前工程互不包含的独立目录，不能在当前工程内部创建设备工程。",
                    "Choose a separate directory that neither contains nor is contained by the current project."));
        }

        /// <summary>人员取消或退出失败时撤销换工程请求，避免稍后普通关窗时意外切换。</summary>
        private void CancelEquipmentProjectOpen()
        {
            _pendingEquipmentProjectRoot = null;
            _pendingShowEquipmentProject = false;
            _equipmentProjectOpenApproved = false;
        }

        /// <summary>仅正常关闭成功且进程锁已释放时，用当前程序打开明确选择的独立配置目录。</summary>
        private void OpenEquipmentProjectAfterExit()
        {
            if (!_equipmentProjectOpenApproved || string.IsNullOrWhiteSpace(_pendingEquipmentProjectRoot)) return;
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Process.GetCurrentProcess().MainModule.FileName,
                    Arguments = "--simulation-config-root \"" + _pendingEquipmentProjectRoot + "\""
                        + (_pendingShowEquipmentProject ? " " + EquipmentProjectPageOption : string.Empty),
                    UseShellExecute = false
                });
            }
            catch (Exception error)
            {
                MessageBox.Show(ProjectText("工程已保存，但重新打开失败：\n", "The project is saved, but reopening failed:\n") + _pendingEquipmentProjectRoot + "\n" + error.Message,
                    ProjectText("设备工程", "Equipment project"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
