using System;
using MotionControl.Framework.Runtime.Identity;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Runtime.Configuration;

namespace MotionControl.Host.Wpf.Configuration
{
    public partial class EquipmentProjectView
    {
        /// <summary>Host 负责核对旧工程状态并经正常退出打开新工程；页面不能自行换运行对象。</summary>
        private Action<string, bool> _openProject;
        /// <summary>Host 按实际启动参数和当前工程目录检查独立目标，创建服务写盘前必须通过。</summary>
        private Action<string> _validateProjectDestination;
        /// <summary>最近创建成功的工程入口文件；失败不会覆盖这份结果。</summary>
        private string _createdProjectFile;
        /// <summary>保存当前已提交配置的工程快照，不替各配置页提交尚未保存的编辑。</summary>
        private Func<Task<string>> _saveProject;
        /// <summary>创建绑定到独立目标目录的正式工程包校验服务。</summary>
        private Func<MachineConfigurationStore, MachineProjectPackageService> _createImportedProjectService;

        /// <summary>由 Host 提供已安装设备和控制卡能力，不读取当前工程配置作为新工程候选。</summary>
        internal void SetImportedProjectServiceFactory(Func<MachineConfigurationStore, MachineProjectPackageService> factory)
        {
            _createImportedProjectService = factory;
        }

        /// <summary>接入 Host 的当前工程保存路径，页面不自行猜测设备配置目录。</summary>
        internal void SetProjectSaveHandler(Func<Task<string>> saveProject)
        {
            _saveProject = saveProject;
            SaveProjectButton.Visibility = saveProject == null ? Visibility.Collapsed : Visibility.Visible;
            UpdateButtons();
        }

        /// <summary>保存已提交设备快照并报告真实结果，不改变运行配置或启动设备。</summary>
        private async void SaveProject_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            if (_saveProject == null) { ShowStatus(T("当前未接入设备配置保存。", "Equipment configuration saving is unavailable."), true); return; }
            _busy = true;
            UpdateButtons();
            var host = Window.GetWindow(this) as MainWindow;
            host?.SetEquipmentProjectNavigationBusy(true);
            try
            {
                OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure, "project");
                string path = await _saveProject();
                ShowStatus(T("设备配置快照已保存：", "Equipment configuration snapshot saved: ") + path, false);
            }
            catch (Exception error) { ShowStatus(T("保存设备配置失败：", "Could not save equipment configuration: ") + error.Message, true); }
            finally { host?.SetEquipmentProjectNavigationBusy(false); _busy = false; UpdateButtons(); }
        }

        /// <summary>由 Host 接入独立工程创建和安全打开能力。</summary>
        internal void SetProjectOpenHandler(Action<string, bool> openProject, Action<string> validateDestination)
        {
            if (openProject != null && validateDestination == null) throw new ArgumentNullException(nameof(validateDestination));
            _openProject = openProject;
            _validateProjectDestination = validateDestination;
            OpenProjectButton.Visibility = NewProjectButton.Visibility = openProject == null ? Visibility.Collapsed : Visibility.Visible;
            UpdateButtons();
        }

        /// <summary>保存独立工程后申请打开；旧工程仍须通过 Host 的正常退出检查。</summary>
        private async void NewProject_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            if (_openProject == null || ProjectDialogSlot.Content != null) { ShowStatus(T("当前无法创建设备工程。", "Equipment project creation is unavailable."), true); return; }
            long identityVersion;
            try { identityVersion = OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure, "project"); }
            catch (Exception error) { ShowStatus(error.Message, true); return; }
            string projectsDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MotionControlFramework", "EquipmentProjects");
            var dialog = new NewEquipmentProjectDialog(_english ? "en-US" : "zh-CN", _validateProjectDestination, projectsDirectory);
            if (!await ShowProjectDialogAsync(dialog, dialog.Completion, dialog.Cancel, NewProjectButton)) return;
            _busy = true;
            UpdateButtons();
            IDisposable gate = null;
            MachineProjectCreationResult result = null;
            try
            {
                string destinationRoot = dialog.DestinationRoot;
                MachineProjectCreationSettings settings = dialog.Settings;
                _validateProjectDestination(destinationRoot);
                // 持有与正常关窗相同的工程门，确保创建与失败清理结束前进程不会退出。
                gate = await _acquireApplyGate();
                if (_restartRequired) throw new InvalidOperationException(T("当前工程已变更，请先重新打开软件。", "The current project changed. Reopen the application first."));
                _validateProjectDestination(destinationRoot);
                result = await Task.Run(() =>
                {
                    OperatorPermissionCheck.Ensure(OperatorIdentity, identityVersion, IdentityPermission.Configure, "project");
                    Directory.CreateDirectory(projectsDirectory);
                    return new MachineProjectCreationService().Create(destinationRoot, settings);
                });
                _createdProjectFile = result.ProjectFilePath;
                CreatedProjectPanel.Visibility = Visibility.Visible;
                CreatedProjectSummary.Text = T("设备工程已创建：", "Equipment project created: ") + result.MachineName;
                CreatedProjectPath.Text = result.ProjectFilePath;
                ShowStatus(T("新工程已保存。", "The new project is saved."), false);
            }
            catch (Exception error) { ShowStatus(T("创建设备工程失败：", "Could not create equipment project: ") + error.Message, true); }
            finally
            {
                gate?.Dispose();
                _busy = false;
                UpdateButtons();
            }
            // 若人员取消或原工程未满足退出条件，保留打开入口及已保存工程。
            if (result != null && IsVisible) OpenProjectFile(result.ProjectFilePath, true, identityVersion);
        }

        /// <summary>选取本程序工程入口文件，旧配置、草稿和现场记录由原目录保留。</summary>
        private void OpenProject_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            if (_openProject == null) { ShowStatus(T("当前未接入设备工程打开入口。", "Opening equipment projects is unavailable."), true); return; }
            long identityVersion;
            try { identityVersion = OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure, "project"); }
            catch (Exception error) { ShowStatus(error.Message, true); return; }
            var picker = new OpenFileDialog { Title = T("打开设备工程", "Open equipment project"), Filter = "EquipmentProject.json|EquipmentProject.json", CheckFileExists = true };
            if (picker.ShowDialog(Window.GetWindow(this)) == true) OpenProjectFile(picker.FileName, false, identityVersion);
        }

        /// <summary>打开本页刚创建的工程，同样经过 Host 的当前状态检查。</summary>
        private void OpenCreatedProject_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            if (_createdProjectFile == null) { ShowStatus(T("尚无已创建的设备工程。", "No newly created project is available."), true); return; }
            OpenProjectFile(_createdProjectFile, true);
        }

        /// <summary>把打开请求交给 Host，并就地呈现拒绝原因。</summary>
        private void OpenProjectFile(string file, bool showProjectPage, long? originalIdentityVersion = null)
        {
            try
            {
                if (originalIdentityVersion.HasValue) OperatorPermissionCheck.Ensure(OperatorIdentity, originalIdentityVersion.Value, IdentityPermission.Configure, "project");
                else OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure, "project");
                _openProject?.Invoke(file, showProjectPage);
            }
            catch (Exception error) { ShowStatus(T("工程文件已保留，暂不能打开设备工程：", "Project file retained; cannot open equipment project: ") + error.Message, true); }
        }
    }
}
