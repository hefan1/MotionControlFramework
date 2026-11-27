using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Host.Wpf.Configuration
{
    /// <summary>当前设备的工程创建、控制器连接、配置导入导出及备份查看页面。</summary>
    public partial class EquipmentProjectView : UserControl
    {
        /// <summary>Host 注入的本机身份，不跟随设备工程切换。</summary>
        public LocalIdentityService OperatorIdentity { get; set; }
        /// <summary>负责导入导出及文件一致性校验的单机工程服务。</summary>
        private readonly MachineProjectPackageService _service;
        /// <summary>可选的当前设备持久历史，不提供时保留未接入状态。</summary>
        private readonly ConfigurationChangeJournal _journal;
        /// <summary>实时返回禁止应用工程的状态原因；只能在 UI 线程调用。</summary>
        private readonly Func<bool, string> _getApplyBlockedReason;
        /// <summary>应用结束后锁定旧内存配置，等待正常关闭并重启。</summary>
        private readonly Action _requireRestart;
        /// <summary>申请工程应用期间与控制卡连接互斥的许可。</summary>
        private readonly Func<Task<IDisposable>> _acquireApplyGate;
        /// <summary>人员选择且已通过检查的不可变工程预览。</summary>
        private MachineProjectPreview _preview;
        /// <summary>后台文件操作期间禁止重复提交。</summary>
        private bool _busy;
        /// <summary>成功或中途状态不明后本进程不能再次修改配置。</summary>
        private bool _restartRequired;
        /// <summary>界面当前语言。</summary>
        private bool _english;
        /// <summary>单个文件的页面显示长度上限；校验和应用仍使用完整文件。</summary>
        private const int MaximumPreviewCharacters = 50000;
        /// <summary>Host 提供当前设备标识；不从候选导入文件冒充当前进程身份。</summary>
        private string _currentMachineId;
        /// <summary>Host 当前已选设备名称。</summary>
        private string _currentEquipmentName;
        /// <summary>当前工程执行入口声明；不代表已启动或已连接。</summary>
        private string _currentExecutionOwner;
        /// <summary>Host 已创建控制器类型；只用于识别后端，不表示连接成功。</summary>
        private string _currentControllerBackend;
        /// <summary>重新进入页面时读取工程身份的提供者，不读取连接成功或运动状态。</summary>
        private Func<(string MachineId, string EquipmentName, string ExecutionOwner, string ControllerBackend)> _currentContextProvider;
        /// <summary>摘要读取失败的原始原因，防止保留旧身份冒充读取成功。</summary>
        private string _currentContextError;

        /// <summary>接入只读工程身份来源；页面再次打开时会重新读取。</summary>
        internal void SetCurrentContextProvider(Func<(string MachineId, string EquipmentName, string ExecutionOwner, string ControllerBackend)> provider)
        {
            _currentContextProvider = provider;
            ReadCurrentContext();
        }

        /// <summary>只更新当前身份卡；工程应用后保留锁定前的上下文，不混用磁盘新配置。</summary>
        private void ReadCurrentContext()
        {
            if (_currentContextProvider == null || _restartRequired) return;
            try
            {
                var context = _currentContextProvider();
                _currentContextError = null;
                SetCurrentContext(context.MachineId, context.EquipmentName, context.ExecutionOwner, context.ControllerBackend);
            }
            catch (Exception error)
            {
                _currentContextError = error.Message;
                SetCurrentContext(null, null, null, null);
            }
        }

        /// <summary>由 Host 刷新真实工程上下文；仅更新摘要，不连接设备或切换配置。</summary>
        internal void SetCurrentContext(string machineId, string equipmentName, string executionOwner, string controllerBackend)
        {
            _currentMachineId = machineId;
            _currentEquipmentName = equipmentName;
            _currentExecutionOwner = executionOwner;
            _currentControllerBackend = controllerBackend;
            RefreshCurrentContext();
        }

        /// <summary>显示已知工程信息；没有提供的数据明确未知，不由文件预览推断。</summary>
        private void RefreshCurrentContext()
        {
            string unknown = T("未提供", "Not provided");
            CurrentContextHeading.Text = T("当前设备", "Current equipment");
            CurrentContextBadge.Text = _restartRequired ? T("当前上下文已锁定", "Current context locked") : T("工程信息", "Project context");
            CurrentNameLabel.Text = T("设备名称", "Equipment name");
            CurrentIdLabel.Text = T("设备标识", "Equipment ID");
            CurrentOwnerLabel.Text = T("工程执行入口", "Configured execution entry");
            CurrentBackendLabel.Text = string.Equals(_currentControllerBackend, "Virtual", StringComparison.OrdinalIgnoreCase)
                ? T("无需外部硬件，验证设备流程", "Validate the process without external hardware")
                : T("通过已安装适配器连接实物控制器", "Connect through an installed hardware adapter");
            CurrentNameText.Text = string.IsNullOrWhiteSpace(_currentEquipmentName) ? unknown : _currentEquipmentName;
            CurrentIdText.Text = _currentMachineId ?? _journal?.MachineId ?? unknown;
            CurrentOwnerText.Text = string.IsNullOrWhiteSpace(_currentExecutionOwner) ? unknown : ExecutionName(_currentExecutionOwner);
            CurrentBackendText.Text = string.IsNullOrWhiteSpace(_currentControllerBackend) ? unknown : ControllerName(_currentControllerBackend);
            RefreshControllerChoices();
            CurrentContextNote.Text = _currentContextError == null
                ? string.Empty
                : T("当前工程摘要读取失败：", "Could not read the project context: ") + _currentContextError;
            CurrentContextNote.Visibility = _currentContextError == null ? Visibility.Collapsed : Visibility.Visible;
            // 标题只显示已读取的当前工程身份；读取失败时不沿用旧设备信息。
            (Window.GetWindow(this) as MainWindow)?.UpdateEquipmentProjectHeader(this, _currentEquipmentName, _currentMachineId);
        }

        /// <summary>创建页面；文件操作不连接控制器、不发送运动命令。</summary>
        public EquipmentProjectView(MachineProjectPackageService service, Func<bool, string> getApplyBlockedReason,
            Func<Task<IDisposable>> acquireApplyGate, Action requireRestart)
            : this(service, getApplyBlockedReason, acquireApplyGate, requireRestart, null) { }

        /// <summary>接入当前设备的持久记录读取及工程导入结果记录。</summary>
        public EquipmentProjectView(MachineProjectPackageService service, Func<bool, string> getApplyBlockedReason,
            Func<Task<IDisposable>> acquireApplyGate, Action requireRestart, ConfigurationChangeJournal journal)
        {
            InitializeComponent();
            _journal = journal;
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _getApplyBlockedReason = getApplyBlockedReason ?? throw new ArgumentNullException(nameof(getApplyBlockedReason));
            _acquireApplyGate = acquireApplyGate ?? throw new ArgumentNullException(nameof(acquireApplyGate));
            _requireRestart = requireRestart ?? throw new ArgumentNullException(nameof(requireRestart));
            Loaded += HistoryPage_Loaded;
            Unloaded += HistoryPage_Unloaded;
            SetLanguage("zh-CN");
        }

        /// <summary>切换页面主要文字，不更改已选择的预览或工程文件。</summary>
        internal void SetLanguage(string language)
        {
            _english = string.Equals(language, "en-US", StringComparison.OrdinalIgnoreCase);
            OpenProjectButton.Content = T("打开设备", "Open equipment");
            NewProjectButton.Content = T("新建设备", "New equipment");
            OpenCreatedProjectButton.Content = T("打开新工程", "Open new project");
            CurrentSizeLabel.Text = T("轴 / DI / DO / 工位", "Axes / DI / DO / stations");
            ConnectionHeading.Text = T("控制器连接", "Controller connection");
            ConnectionSessionLabel.Text = T("当前会话", "Current session");
            HardwareVendorLabel.Text = T("控制卡厂商", "Controller brand");
            CardTypeLabel.Text = T("控制卡类型", "Controller type");
            HardwareAxisCountLabel.Text = T("预期轴通道数", "Expected axis channels");
            SoftwareControllerTitle.Text = T("软件控制器", "Software controller");
            SoftwareControllerHint.Text = T("无需外部硬件，配置并验证设备流程", "Configure and validate the process without external hardware");
            HardwareControllerTitle.Text = T("实物控制器", "Hardware controller");
            HardwareControllerHint.Text = T("选择品牌与卡型，连接实际设备", "Select the brand and card type for the physical equipment");
            ControllerTypeLabel.Text = T("当前控制器", "Current controller");
            CapacityLabel.Text = T("控制器轴通道", "Controller axis channels");
            UsedAxesLabel.Text = T("设备轴", "Equipment axes");
            ConnectControllerButton.Content = T("连接控制器", "Connect controller");
            DisconnectControllerButton.Content = T("断开当前连接", "Disconnect controller");
            AxisMappingButton.Content = T("配置轴映射", "Configure axis mapping");
            AdvancedProjectExpander.Header = T("工程文件、备份与变更记录", "Project files, backups and change history");
            ExportButton.Content = T("导出设备配置", "Export equipment configuration");
            ImportButton.Content = T("导入设备配置", "Import equipment configuration");
            LoadInitialConfigButton.Content = T("载入配置到此设备", "Load configuration into this equipment");
            SaveProjectButton.Content = T("保存设备配置", "Save equipment configuration");
            SaveProjectButton.ToolTip = T("保存已提交的设备配置快照；各配置页尚未保存的编辑不会提交。", "Save a snapshot of committed settings; unsaved edits on configuration pages are not submitted.");
            ControllerButton.Content = T("配置控制器", "Configure controller");
            BackupsButton.Content = T("查看备份", "View backups");
            CloseButton.Content = T("关闭软件", "Close application");
            PreviewTab.Header = T("工程预览", "Project review");
            BackupsTab.Header = T("工程备份", "Backups");
            ChangeHistoryTab.Header = T("配置变更记录", "Configuration history");
            ChangeHistoryTitle.Text = T("配置变更记录 / 只读", "Configuration history / read only");
            ChangeHistoryMessage.Text = _journal == null
                ? T("当前未接入配置变更记录服务。", "The configuration history service is not connected.")
                : HistoryScope();
            RefreshHistoryButton.Content = T("刷新记录", "Refresh records");
            ExportHistoryButton.Content = T("导出记录", "Export records");
            RefreshHistoryButton.IsEnabled = _journal != null;
            RefreshHistoryButton.ToolTip = _journal == null ? ChangeHistoryMessage.Text : T("读取最近 50 条记录", "Read the latest 50 records");
            ExportHistoryButton.ToolTip = T("尚未提供历史导出服务。", "History export is unavailable.");
            if (DetailsTabs.SelectedItem == ChangeHistoryTab && _journal != null) _ = RefreshHistoryAsync();
            StatusDetails.Header = T("查看完整原因", "Show full details");
            CurrentFileLabel.Text = T("当前配置（只读）", "Current configuration (read only)");
            IncomingFileLabel.Text = T("工程包配置（只读）", "Incoming configuration (read only)");
            HintText.Text = T("工程包含设备映射与任务配置。导入前请先保存轴、IO、任务及报警库页面中未保存的编辑。", "A project includes equipment mappings and task settings. Save unsaved axis, IO, task and alarm edits before importing.");
            BackupsHint.Text = T("列出导入前保存的工程备份路径；备份不会自动覆盖当前设备配置。", "Backups created before import are listed here; they are not applied automatically.");
            FooterText.Text = T("工程包包含已登记配置；设备自定义参数须先登记。运行记录、恢复信息、任务草稿及包外文件会保留。应用前须断开控制器，应用后请关闭并重新打开。", "Packages contain registered configuration; custom equipment parameters must be registered first. Runtime records, recovery evidence, drafts and unlisted files are preserved. Disconnect before applying and reopen afterwards.");
            PreviewHeading.Text = T("工程预览", "Project review");
            PreviewScopeHeading.Text = T("文件范围与差异", "File scope and changes");
            EmptyPreviewHint.Text = T("选择工程后查看范围和差异；需要核对原始内容时展开文件对照。选择与检查不会覆盖当前配置。", "Select a project to review its scope and changes. Expand the file comparison when raw content is needed. Selection and review do not replace current settings.");
            FileContentsExpander.Header = T("核对文件内容（只读）", "Compare file contents (read only)");
            RefreshCurrentContext();
            if (_preview == null) PreviewSummary.Text = _restartRequired
                ? T("本次工程操作已结束，请关闭并重新打开软件核对配置。", "This project operation has ended. Close and reopen the application to verify settings.")
                : T("尚未选择工程文件。", "No project selected.");
            else RenderPreview();
            UpdateButtons();
        }

        /// <summary>选择目标路径并在后台导出已保存的工程配置。</summary>
        private async void Export_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            var picker = new SaveFileDialog { Filter = T("设备工程包|*.mcpkg.json|JSON 文件|*.json|所有文件|*.*", "Equipment project|*.mcpkg.json|JSON files|*.json|All files|*.*"),
                DefaultExt = ".mcpkg.json", AddExtension = true, FileName = "Machine01.mcpkg.json" };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            _busy = true; UpdateButtons();
            var host = Window.GetWindow(this) as MainWindow;
            host?.SetEquipmentProjectNavigationBusy(true);
            try
            {
                await Task.Run(() => _service.Export(picker.FileName));
                ShowStatus(T("工程已导出：", "Project exported: ") + picker.FileName, false);
            }
            catch (Exception error) { ShowStatus(T("导出失败：", "Export failed: ") + error.Message, true); }
            finally { host?.SetEquipmentProjectNavigationBusy(false); _busy = false; UpdateButtons(); }
        }

        /// <summary>将已导出的正式工程包登记为独立设备，再请求正常关闭并打开新工程。</summary>
        private async void Import_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            long identityVersion;
            try { identityVersion = OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure); }
            catch (Exception error) { ShowStatus(error.Message, true); return; }
            if (_openProject == null || _createImportedProjectService == null)
            {
                ShowStatus(T("当前未接入独立设备导入入口。", "The independent equipment import service is unavailable."), true);
                return;
            }
            string blocked = _getApplyBlockedReason(false);
            if (!string.IsNullOrWhiteSpace(blocked)) { ShowStatus(blocked, true); return; }
            var picker = new OpenFileDialog { Filter = T("设备工程包|*.mcpkg.json|JSON 文件|*.json|所有文件|*.*", "Equipment project|*.mcpkg.json|JSON files|*.json|All files|*.*"), Multiselect = false };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            _busy = true; UpdateButtons();
            MachineProjectCreationResult imported = null;
            try
            {
                using (await _acquireApplyGate())
                {
                    OperatorPermissionCheck.Ensure(OperatorIdentity, identityVersion, IdentityPermission.Configure);
                    blocked = _getApplyBlockedReason(false);
                    if (!string.IsNullOrWhiteSpace(blocked)) throw new InvalidOperationException(blocked);
                    string projectsDirectory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "MotionControlFramework", "EquipmentProjects");
                    System.IO.Directory.CreateDirectory(projectsDirectory);
                    imported = await Task.Run(() => { OperatorPermissionCheck.Ensure(OperatorIdentity, identityVersion, IdentityPermission.Configure); return new MachineProjectCreationService().Import(picker.FileName,
                        projectsDirectory, _createImportedProjectService,
                        destination => Dispatcher.Invoke(() => _validateProjectDestination(destination))); });
                    _createdProjectFile = imported.ProjectFilePath;
                    CreatedProjectPanel.Visibility = Visibility.Visible;
                    CreatedProjectSummary.Text = T("设备工程已导入：", "Equipment project imported: ") + imported.MachineName;
                    CreatedProjectPath.Text = imported.ProjectFilePath;
                    ShowStatus(T("设备配置已导入。", "Equipment configuration imported."), false);
                }
            }
            catch (Exception error)
            {
                ShowStatus(T("导入设备失败：", "Equipment import failed: ") + error.Message, true);
            }
            finally { _busy = false; UpdateButtons(); }
            if (imported != null && IsVisible) OpenProjectFile(imported.ProjectFilePath, true, identityVersion);
        }

        /// <summary>显示服务返回的工程差异；选择未变化时也刷新文件说明语言，不向文件写入内容。</summary>
        private void RenderPreview()
        {
            if (_preview == null) return;
            AdvancedProjectExpander.Visibility = Visibility.Visible;
            AdvancedProjectExpander.IsExpanded = true;
            CandidateFilePanel.Visibility = Visibility.Visible;
            EmptyPreviewHint.Visibility = Visibility.Collapsed;
            IncomingFileLabel.Text = _preview.IsControllerChange ? T("候选配置（只读）", "Candidate configuration (read only)")
                : T("工程包配置（只读）", "Incoming configuration (read only)");
            PreviewSummary.Text = (_preview.IsControllerChange ? T("候选控制器配置：", "Candidate controller configuration: ")
                : T("候选工程（尚未应用）：", "Candidate project (not applied): ")) + _preview.EquipmentName
                + T("   运行方式：", "   Execution: ") + ExecutionName(_preview.ExecutionOwner)
                + T("   控制器：", "   Controller: ") + ControllerName(_preview.ControllerBackend)
                + (_preview.IsControllerChange ? string.Empty : T("   包的导出来源：", "   Package source: ") + _preview.SourceMachineId)
                + T("   应用目标：", "   Apply target: ") + _preview.TargetMachineId;
            var text = new StringBuilder();
            text.AppendLine(TaskCapabilitySummary()).AppendLine();
            AppendList(text, _preview.IsControllerChange ? T("参加预检的文件", "Files included in validation")
                : T("工程包提供的文件", "Files supplied by the package"), _preview.Files);
            AppendList(text, _preview.IsControllerChange ? T("应用后保留的其他配置", "Other configuration retained after apply")
                : T("应用后保留的现有文件（未由工程包提供）", "Existing files retained after apply (not supplied by the package)"), _preview.RetainedFiles);
            AppendList(text, T("与当前配置的差异", "Changes to current configuration"), _preview.Changes);
            AppendList(text, T("需要核对", "Items to review"), _preview.Warnings);
            PreviewText.Text = text.ToString();
            string selected = PreviewFilePicker.SelectedItem as string;
            PreviewFilePicker.ItemsSource = _preview.MergedFiles;
            if (selected != null && _preview.MergedFiles.Contains(selected, StringComparer.OrdinalIgnoreCase)) PreviewFilePicker.SelectedItem = selected;
            else if (_preview.MergedFiles.Count > 0) PreviewFilePicker.SelectedIndex = 0;
            RefreshSelectedFilePreview();
        }

        /// <summary>只展示本机代码声明的能力；离线预检通过不代表连接、回零或现场条件已满足。</summary>
        private string TaskCapabilitySummary()
        {
            var capabilities = _service.TaskCapabilities;
            if (capabilities == null)
                return T("检查范围：已检查配置定义，未提供当前后端的任务能力，不能确认可执行。",
                    "Validation scope: configuration definitions checked; task backend capabilities were not provided, so executability is unverified.");
            string supported = T("已接入", "available");
            string unsupported = T("未接入", "unavailable");
            return T("本机任务执行能力：多轴分别定位", "Installed task capabilities: independent axis group positioning ")
                + (capabilities.SupportsAxisGroupMove ? supported : unsupported)
                + T("；资源范围进入/退出条件", "; resource entry/exit conditions ")
                + (capabilities.SupportsInterlockConditions ? supported : unsupported)
                + T("。该结果仅说明代码能力，设备连接、回零和现场条件仍须重新核查。",
                    ". This describes code capabilities only. Connection, homing and site conditions still require verification.");
        }

        /// <summary>选择文件后刷新只读对照内容，不读取或写入运行状态。</summary>
        private void PreviewFile_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshSelectedFilePreview();
        }

        /// <summary>用预览时冻结的内容刷新对照和本地化说明；切换语言不要求人员重新选择文件。</summary>
        private void RefreshSelectedFilePreview()
        {
            if (_preview == null || !(PreviewFilePicker.SelectedItem is string path)) return;
            try
            {
                CurrentFileText.Text = DisplayFile(_preview.GetCurrentFileContent(path));
                IncomingFileText.Text = _preview.Files.Contains(path, StringComparer.OrdinalIgnoreCase)
                    ? DisplayFile(_preview.GetFileContent(path))
                    : _preview.IsControllerChange ? T("应用后保留左侧现有文件。", "The existing file on the left will be retained.")
                    : T("工程包未提供此文件；应用后保留左侧现有配置。它不属于本次导入的新配置。",
                        "The package does not supply this file. The existing configuration on the left will be retained; it is not newly imported configuration.");
            }
            catch (Exception error) { ShowStatus(T("无法显示配置预览：", "Cannot display configuration preview: ") + error.Message, true); }
        }

        /// <summary>限制显示长度，避免大型文件阻塞界面；不改变预检和应用的原始快照。</summary>
        private string DisplayFile(string content)
        {
            if (content == null) return T("当前设备没有该文件。", "This file is not present on the current equipment.");
            if (content.Length <= MaximumPreviewCharacters) return content;
            return content.Substring(0, MaximumPreviewCharacters) + T("\n… 仅显示前 50000 字，完整内容仍参与检查和应用。", "\n… Showing the first 50000 characters; the complete file is still validated and applied.");
        }

        /// <summary>向预览追加只读列表；没有内容时也明确显示。</summary>
        private void AppendList(StringBuilder text, string title, System.Collections.Generic.IEnumerable<string> rows)
        {
            text.AppendLine(title + "：");
            string[] values = rows == null ? new string[0] : rows.ToArray();
            if (values.Length == 0) text.AppendLine(T("  无", "  None"));
            foreach (string value in values) text.AppendLine("  • " + value);
            text.AppendLine();
        }

        /// <summary>只读列出本设备导入前的备份，不自动还原配置。</summary>
        private async void Backups_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            _busy = true; UpdateButtons();
            try
            {
                var backups = await Task.Run(() => _service.ListBackups());
                BackupsList.ItemsSource = backups;
                DetailsTabs.SelectedItem = BackupsTab;
                ShowStatus(backups.Count == 0 ? T("暂无工程备份。", "No project backups found.")
                    : T("工程备份数量：", "Project backups: ") + backups.Count, false);
            }
            catch (Exception error) { ShowStatus(T("读取备份失败：", "Could not read backups: ") + error.Message, true); }
            finally { _busy = false; UpdateButtons(); }
        }

        /// <summary>在控制器已断开且状态可信时，经确认备份并应用所预览的工程。</summary>
        private async void Apply_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            if (_preview == null) { ShowStatus(T("请先选择并检查设备工程。", "Select and review an equipment project first."), true); return; }
            long identityVersion;
            try { identityVersion = OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure); }
            catch (Exception error) { ShowStatus(error.Message, true); return; }
            string blocked = _getApplyBlockedReason(false);
            if (!string.IsNullOrWhiteSpace(blocked)) { ShowStatus(blocked, true); return; }
            var answer = MessageBox.Show(Window.GetWindow(this),
                T("请先确认预览及轴、IO、任务和报警库中未保存的编辑。应用将备份当前工程，并要求关闭软件后重新打开。继续吗？",
                  "Review the project and save any axis, IO, task and alarm edits. The current project will be backed up and the application must be reopened. Continue?"),
                T("应用设备工程", "Apply equipment project"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
            blocked = _getApplyBlockedReason(false);
            if (!string.IsNullOrWhiteSpace(blocked)) { ShowStatus(blocked, true); return; }
            await ApplyProjectCandidateAsync(_preview, false, identityVersion);
        }

        /// <summary>确认后获取同一工程排他门，再次核查许可，仅对真正执行的 Apply 记录结果。</summary>
        private Task ApplyConfirmedAsync()
        { return ApplyProjectCandidateAsync(_preview, false); }

        /// <summary>应用已确认的候选，空白配置载入也走相同的 Host 排他门。</summary>
        private async Task ApplyProjectCandidateAsync(MachineProjectPreview preview, bool initialLoad, long? originalIdentityVersion = null)
        {
            if (_busy || _restartRequired || preview == null) return;
            Window owner = Window.GetWindow(this);
            _busy = true; UpdateButtons();
            IDisposable gate = null;
            try
            {
                long identityVersion = originalIdentityVersion ?? OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure);
                if (owner != null) owner.IsEnabled = false;
                gate = await _acquireApplyGate();
                OperatorPermissionCheck.Ensure(OperatorIdentity, identityVersion, IdentityPermission.Configure);
                string blocked = _getApplyBlockedReason(false);
                if (!string.IsNullOrWhiteSpace(blocked)) throw new InvalidOperationException(blocked);
                await ApplyAndReportAsync(preview, initialLoad, identityVersion);
            }
            catch (Exception error)
            {
                ShowStatus(T("工程操作失败：", "Project operation failed: ") + error.Message, true);
            }
            finally
            {
                gate?.Dispose();
                if (owner != null) owner.IsEnabled = true;
                _busy = false; UpdateButtons();
            }
        }

        /// <summary>要求关闭重启，旧内存中的配置、流程和连接对象不能继续使用。</summary>
        private void EnterRestartRequired()
        {
            _restartRequired = true; _preview = null;
            PreviewSummary.Text = T("本次工程操作已结束，请关闭并重新打开软件核对配置。", "This project operation has ended. Close and reopen the application to verify settings.");
            _requireRestart();
        }

        /// <summary>通过正常窗口关闭路径退出；不结束进程或跳过安全收尾。</summary>
        private void Close_Click(object sender, RoutedEventArgs e) { Window.GetWindow(this)?.Close(); }

        /// <summary>页面入口仍可点击；需要重启时明确拒绝，繁忙时保留防重保护。</summary>
        private bool CanBeginProjectAction()
        {
            if (_busy) { ShowStatus(T("设备工程操作正在处理，请等待完成。", "An equipment project operation is in progress."), true); return false; }
            if (_restartRequired) { ShowStatus(T("设备工程已变更，请关闭并重新打开软件后再操作。", "The equipment project changed. Reopen the application first."), true); return false; }
            return true;
        }

        /// <summary>保留异步处理中防重；设备状态拒绝原因在点击入口显示。</summary>
        private void UpdateButtons()
        {
            if (ApplyButton == null) return;
            ExportButton.IsEnabled = !_busy;
            SaveProjectButton.IsEnabled = _saveProject != null && !_busy;
            ConnectControllerButton.IsEnabled = !_busy;
            DisconnectControllerButton.IsEnabled = !_busy;
            AxisMappingButton.IsEnabled = !_busy;
            NewProjectButton.IsEnabled = !_busy;
            OpenProjectButton.IsEnabled = !_busy;
            OpenCreatedProjectButton.IsEnabled = !_busy;
            ImportButton.IsEnabled = !_busy;
            RefreshInitialLoadButton();
            ControllerButton.IsEnabled = !_busy;
            SoftwareControllerChoice.IsEnabled = HardwareControllerChoice.IsEnabled = ControllerButton.IsEnabled;
            BackupsButton.IsEnabled = !_busy;
            ApplyButton.IsEnabled = !_busy;
            ApplyButton.Content = _preview?.IsControllerChange == true ? T("应用控制器配置", "Apply controller configuration")
                : T("应用导入", "Apply import");
            CloseButton.Visibility = _restartRequired ? Visibility.Visible : Visibility.Collapsed;
            CloseButton.IsEnabled = !_busy;
            CandidateFilePanel.Visibility = _preview == null ? Visibility.Collapsed : Visibility.Visible;
            EmptyPreviewHint.Visibility = _preview == null && !_restartRequired ? Visibility.Visible : Visibility.Collapsed;
            RefreshCurrentContext();
        }

        /// <summary>显示成功信息或带原因的失败信息。</summary>
        private void ShowStatus(string text, bool error)
        {
            StatusPanel.Visibility = Visibility.Visible;
            bool hasDetails = error && (text.Length > 220 || text.IndexOf('\n') >= 0);
            int firstLine = text.IndexOf('\n');
            int summaryLength = firstLine >= 0 ? Math.Min(firstLine, 220) : Math.Min(text.Length, 220);
            StatusText.Text = hasDetails ? text.Substring(0, summaryLength).TrimEnd('\r') + "…" : text;
            StatusText.Foreground = error ? Brushes.Firebrick : new SolidColorBrush(Color.FromRgb(23, 107, 208));
            StatusDetails.Visibility = hasDetails ? Visibility.Visible : Visibility.Collapsed;
            StatusDetails.IsExpanded = hasDetails;
            StatusDetailsText.Text = hasDetails ? text : string.Empty;
        }

        /// <summary>把工程内的执行入口转换为工程师易读名称。</summary>
        private string ExecutionName(string value)
        {
            if (string.Equals(value, "StationFlows", StringComparison.OrdinalIgnoreCase)) return T("C# 工位流程", "C# station flows");
            if (string.Equals(value, "TaskEngine", StringComparison.OrdinalIgnoreCase)) return T("任务列表", "Task list");
            if (string.Equals(value, "None", StringComparison.OrdinalIgnoreCase)) return T("手动", "Manual");
            if (string.Equals(value, "Automatic", StringComparison.OrdinalIgnoreCase)) return T("按工位配置判断", "Determined by station configuration");
            return value;
        }

        /// <summary>将已知后端名称显示为工程师可读的连接类型。</summary>
        private string ControllerName(string value)
        {
            if (string.Equals(value, "Virtual", StringComparison.OrdinalIgnoreCase)) return T("软件控制器", "Software controller");
            if (string.Equals(value, "ZMotion", StringComparison.OrdinalIgnoreCase)) return T("正运动", "ZMotion");
            if (string.Equals(value, "Leadshine", StringComparison.OrdinalIgnoreCase)) return T("雷赛 LTDMC", "Leadshine LTDMC");
            if (string.Equals(value, "GoogolGen", StringComparison.OrdinalIgnoreCase)) return T("固高 GEN", "Googol GEN");
            return value;
        }

        /// <summary>选择当前语言的界面文案。</summary>
        private string T(string chinese, string english) { return _english ? english : chinese; }
    }
}
