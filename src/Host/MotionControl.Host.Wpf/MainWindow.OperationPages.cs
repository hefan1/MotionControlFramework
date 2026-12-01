using System;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Framework.Wpf.ManualDebug;
using MotionControl.Host.Wpf.Operation;

namespace MotionControl.Host.Wpf
{
    /// <summary>组合操作员工作区与关联导航，页面只观察当前执行入口。</summary>
    public partial class MainWindow
    {
        /// <summary>默认首页，未连接时也保留明确空状态。</summary>
        private EquipmentOverviewView _equipmentOverviewPage;
        /// <summary>同一操作页显示整机摘要和工位执行信息。</summary>
        private UserControl _runWorkbenchPage;
        private ContentControl _runWorkbenchStationContent;
        /// <summary>当前报警页，和总览使用相同 Runtime。</summary>
        private CurrentAlarmsView _currentAlarmsPage;
        /// <summary>设备定义与任务列表共用的工位回零页面。</summary>
        private EquipmentPreparationView _equipmentPreparationPage;
        private EquipmentPreparationWorkspace _equipmentPreparationWorkspace;
        private EquipmentConfigurationWorkspace _equipmentConfigurationWorkspace;
        private VariableResourcesWorkspace _variableResourcesWorkspace;
        private UserControl _materialPositionPage;
        /// <summary>轴与 IO 使用同一导航页，各自复用现有监控控件。</summary>
        private AxisIoMonitorView _axisIoMonitorPage;
        private InterpolationMotionView _interpolationMotionPage;
        /// <summary>尚未建立运行环境时明确显示缺失条件。</summary>
        private UserControl _stationRunEmptyPage;
        private UserControl _stationOperatorEmptyPage;
        /// <summary>非任务列表设备的流程调试空态，说明当前执行入口的限制。</summary>
        private UserControl _stepDebugUnavailablePage;
        /// <summary>向设备准备页提供实际设备目录，只用于查看恢复证据位置。</summary>
        internal void SetRecoveryEvidenceDirectory(string directory)
        { _equipmentPreparationPage.SetRecoveryEvidenceDirectory(directory); }
        /// <summary>从总览或报警进入关联页面后的返回目标。</summary>
        private string _operationReturnPage;
        /// <summary>返回目标所在分区，避免任务配置等非操作页被错误映射到首页。</summary>
        private string _operationReturnSection;
        /// <summary>报警记录未证明对象归属时，目标页应持续提示旧选择可能保留。</summary>
        private string _untargetedAlarmPage;

        /// <summary>保存当前页为返回目标并显示返回入口。</summary>
        private void SetOperationReturnTarget(string section, string page)
        {
            _operationReturnSection = section;
            _operationReturnPage = page == "设备配置" ? _equipmentConfigurationWorkspace.SelectedPage : page;
            OperationReturnButton.Visibility = string.IsNullOrWhiteSpace(section) || string.IsNullOrWhiteSpace(page)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        /// <summary>普通主导航开始新路径时清除上一条关联导航的返回状态。</summary>
        private void ClearOperationReturnTarget()
        {
            _operationReturnSection = null;
            _operationReturnPage = null;
            _untargetedAlarmPage = null;
            OperationReturnButton.Visibility = Visibility.Collapsed;
        }
        /// <summary>重选同一页面时保留报警旧选择提示，离开页面才解除。</summary>
        private void ClearReturnForNavigation(string nextPage)
        {
            string retainedNotice = !string.IsNullOrWhiteSpace(_untargetedAlarmPage)
                && string.Equals(_untargetedAlarmPage, nextPage, StringComparison.Ordinal) ? _untargetedAlarmPage : null;
            ClearOperationReturnTarget();
            _untargetedAlarmPage = retainedNotice;
        }
        /// <summary>创建总览、报警、设备准备和空状态页面；页面构造本身不连接控制卡。</summary>
        private void CreateOperationPages()
        {
            _equipmentOverviewPage = new EquipmentOverviewView();
            _equipmentOverviewPage.ShowWorkbenchSummary();
            var workbench = new Grid();
            workbench.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            workbench.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 220 });
            workbench.Children.Add(_equipmentOverviewPage);
            _runWorkbenchStationContent = new ContentControl();
            Grid.SetRow(_runWorkbenchStationContent, 1);
            workbench.Children.Add(_runWorkbenchStationContent);
            _runWorkbenchPage = new UserControl { Content = workbench };
            _axisIoMonitorPage = new AxisIoMonitorView();
            _equipmentConfigurationWorkspace = new EquipmentConfigurationWorkspace();
            _equipmentConfigurationWorkspace.SelectedPageChanged += EquipmentConfigurationPageChanged;
            _equipmentOverviewPage.SetTaskPreparationScopeProvider(
                (runtime, session) => (_taskMonitorPage as Tasks.TaskMonitorLauncher)?.HasPublishedPreparationSession(runtime, session) == true);
            _currentAlarmsPage = new CurrentAlarmsView();
            _equipmentPreparationPage = new EquipmentPreparationView(EnsurePreparationConfigurationAsync, NavigatePreparationPage,
                (runtime, session) => (_taskMonitorPage as Tasks.TaskMonitorLauncher)?.HasPublishedPreparationSession(runtime, session) == true,
                ConfirmPanelActionAsync);
            _equipmentPreparationWorkspace = new EquipmentPreparationWorkspace(_equipmentPreparationPage);
            _variableResourcesWorkspace = new VariableResourcesWorkspace();
            _variableResourcesWorkspace.AreaRequested += area => { ShowVariableResourcesArea(area); };
            _interpolationMotionPage = new InterpolationMotionView(() => _machineRuntime,
                () => (_taskMonitorPage as Tasks.TaskMonitorLauncher)?.CurrentPublishedTaskSession,
                (stationId, taskId, stepId) =>
                {
                    var launcher = _taskMonitorPage as Tasks.TaskMonitorLauncher;
                    if (launcher?.CurrentPublishedTaskSession == null) return false;
                    if (!launcher.FocusConfiguredStep(stationId, taskId, stepId)) return false;
                    NavigateToRelatedPage("流程调试", "MotionControl");
                    return launcher.FocusConfiguredStep(stationId, taskId, stepId);
                }, () => (_taskMonitorPage as Tasks.TaskMonitorLauncher)?.InterpolationCatalog,
                () => NavigateToRelatedPage("任务配置", "MotionControl"),
                () => (_taskMonitorPage as Tasks.TaskMonitorLauncher)?.ReadInterpolationOutputs(),
                () => (_taskMonitorPage as Tasks.TaskMonitorLauncher)?.InterpolationTaskDraftStore);
            var runMessage = new TextBlock { Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap };
            runMessage.SetResourceReference(TextBlock.TextProperty, "工位运行未连接提示");
            _stationRunEmptyPage = new UserControl { Content = runMessage };
            _stationOperatorEmptyPage = new UserControl { Content = new TextBlock
            {
                Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap,
                Text = "工位操作尚未建立任务运行入口；请先连接设备并读取设备流程。"
            } };
            var debugMessage = new TextBlock { Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap };
            debugMessage.SetResourceReference(TextBlock.TextProperty, "流程调试入口不可用");
            _stepDebugUnavailablePage = new UserControl { Content = debugMessage };
            _equipmentOverviewPage.NavigationRequested += OperationNavigationRequested;
            _currentAlarmsPage.NavigationRequested += OperationNavigationRequested;
        }
        /// <summary>将具体工作区放入原有内容区，不重排外壳。</summary>
        private bool TryShowOperationPage()
        {
            UserControl page = null;
            string description = null;
            if (_currentPageResourceKey == "运行工作台")
            {
                if (ReferenceEquals(ManualDebugContent.Content, _taskMonitorPage))
                    ManualDebugContent.Content = null;
                _runWorkbenchStationContent.Content = CurrentStationRunPage() ?? _stationRunEmptyPage;
                var workbenchLauncher = _taskMonitorPage as Tasks.TaskMonitorLauncher;
                workbenchLauncher?.SetWorkbenchPresentation(true);
                workbenchLauncher?.SetStepDebugPage(false);
                page = _runWorkbenchPage;
                description = "运行工作台页面说明";
            }
            if (_currentPageResourceKey == "流程调试")
            {
                _runWorkbenchStationContent.Content = null;
                var debugPage = CurrentStepDebugPage();
                debugPage?.SetWorkbenchPresentation(false);
                debugPage?.SetStepDebugPage(true);
                page = debugPage ?? _stepDebugUnavailablePage;
                description = "流程调试页面说明";
            }
            if (_currentPageResourceKey == "工位操作")
            {
                page = (_taskMonitorPage as Tasks.TaskMonitorLauncher)?.OperatorActionsView ?? _stationOperatorEmptyPage;
                description = "工位操作页面说明";
            }
            if (_currentPageResourceKey == "运行工作台" && _axisMappingConfigurationPage is AxisMappingConfigurationView axisMappingPage)
                _equipmentOverviewPage.SetAxisMappingStatus(axisMappingPage.ConfiguredAxisCount, axisMappingPage.ConfiguredAxisTotal);
            if (IsCurrentPageInSection("Alarms") && _currentPageResourceKey == "当前报警")
            { page = _currentAlarmsPage; description = "当前报警页面说明"; }
            if (IsCurrentPageInSection("Home") && _currentPageResourceKey == "设备准备")
            { page = _equipmentPreparationWorkspace; description = "设备准备页面说明"; }
            if (_currentPageResourceKey == "插补运动")
            { page = _interpolationMotionPage; description = "插补运动页面说明"; }
            if (page == null) return false;
            ManualDebugContent.Content = page; ManualDebugContent.Visibility = Visibility.Visible;
            PagePlaceholder.Visibility = Visibility.Collapsed;
            SetOperationPageDescription(description);
            return true;
        }
        /// <summary>语言切换或页面重建后仍保留报警无定向提示。</summary>
        private void SetOperationPageDescription(string defaultResource)
        {
            PageDescription.SetResourceReference(TextBlock.TextProperty,
                _untargetedAlarmPage == _currentPageResourceKey ? "报警查看未自动定位提示" : defaultResource);
        }
        /// <summary>关联页面只能查看；缺少 Runtime 对应页面时显示具体未就绪提示。</summary>
        private void OperationNavigationRequested(object sender, OperatorNavigationEventArgs e)
        {
            bool unavailable = e.Page == "轴监控" && _axisMonitorPage == null
                || e.Page == "轴手动" && _manualMotionDebugPage == null && _disconnectedManualMotionPageFactory == null
                || e.Page == "IO监控" && _ioMonitorPage == null;
            if (unavailable)
            {
                MessageBox.Show(GetLocalizedText("关联页面尚未就绪"), GetLocalizedText(e.Page), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (e.TaskStep != null)
            {
                var launcher = CurrentStepDebugPage();
                string missing = string.Equals(CurrentLanguage, "en-US", StringComparison.OrdinalIgnoreCase)
                    ? "The alarm call or published task session changed. Refresh alarms before locating the step."
                    : "报警调用或任务发布会话已变化，请刷新报警后重新定位步骤。";
                if (launcher?.CanFocusAlarmStep(e.TaskStep) != true)
                {
                    PageDescription.Text = missing;
                    return;
                }
                SetOperationReturnTarget(_currentSectionKey, _currentPageResourceKey);
                _untargetedAlarmPage = null;
                NavigateToRelatedPage("流程调试", "MotionControl");
                if (_currentPageResourceKey == "流程调试" && !launcher.FocusAlarmStep(e.TaskStep))
                    PageDescription.Text += " · " + missing;
                return;
            }
            SetOperationReturnTarget(_currentSectionKey, _currentPageResourceKey);
            if (e.Page == "启动条件")
            {
                NavigateToRelatedPage("设备准备", "Home");
                _equipmentPreparationWorkspace.ShowRun();
                _equipmentPreparationPage.ShowStartConditions();
                return;
            }
            string section = e.Page == "当前报警" ? "Alarms"
                : e.Page == "设备准备" ? "Home"
                : e.Page == "轴映射配置" ? "Settings"
                : e.Page == "轴手动" ? "Manual"
                : e.Page == "IO监控" || e.Page == "流程状态" ? "Monitor"
                : "Monitor";
            bool alarmTargetKnown = e.Page == "IO监控" && !string.IsNullOrWhiteSpace(e.IoPointName)
                || e.Page == "工位运行" && !string.IsNullOrWhiteSpace(e.StationName);
            _untargetedAlarmPage = sender is CurrentAlarmsView && !alarmTargetKnown
                && (e.Page == "工位运行" || e.Page == "IO监控" || e.Page == "轴手动")
                ? (e.Page == "IO监控" ? "轴与IO监控" : e.Page == "工位运行" ? "运行工作台" : e.Page) : null;
            NavigateToRelatedPage(e.Page, section);
            if (e.Page == "IO监控" && _ioMonitorPage is IoMonitorView ioMonitorPage)
            {
                if (string.IsNullOrWhiteSpace(e.IoPointName)) ioMonitorPage.SelectDigitalInputs();
                else ioMonitorPage.FocusDigitalInputByName(e.IoPointName);
            }
            if (_currentPageResourceKey == "运行工作台" && !string.IsNullOrWhiteSpace(e.StationName))
            {
                bool located = (_taskMonitorPage as Tasks.TaskMonitorLauncher)?.FocusStationByName(e.StationName) == true;
                if (!located) PageDescription.Text += " · " + GetLocalizedText("工位运行未定位提示") + e.StationName;
            }
        }

        /// <summary>工位运行只有任务列表入口；导航不读取任务、不更改控制权。</summary>
        private UserControl CurrentStationRunPage()
        {
            return _taskMonitorPage;
        }

        /// <summary>任务会话或连接变化时刷新当前工位视图，不重复挂载同一页面。</summary>
        private void RefreshStationRunSource()
        {
            if (_currentPageResourceKey == "流程调试")
            {
                var debugPage = (UserControl)CurrentStepDebugPage() ?? _stepDebugUnavailablePage;
                if (!ReferenceEquals(ManualDebugContent.Content, debugPage)) UpdatePageContent();
                return;
            }
            if (_currentPageResourceKey == "工位操作")
            {
                var actionPage = (_taskMonitorPage as Tasks.TaskMonitorLauncher)?.OperatorActionsView ?? _stationOperatorEmptyPage;
                if (!ReferenceEquals(ManualDebugContent.Content, actionPage)) UpdatePageContent();
                return;
            }
            if (_currentPageResourceKey != "运行工作台") return;
            var page = CurrentStationRunPage() ?? _stationRunEmptyPage;
            if (!ReferenceEquals(_runWorkbenchStationContent.Content, page)) UpdatePageContent();
        }

        /// <summary>仅任务列表执行方式提供单步入口，离线时可看到连接和装载说明。</summary>
        private Tasks.TaskMonitorLauncher CurrentStepDebugPage()
        {
            if (_machineRuntime != null && _machineRuntime.ControlOwner != MotionControl.Framework.Contracts.Flow.MachineControlOwner.TaskEngine)
                return null;
            return _taskMonitorPage as Tasks.TaskMonitorLauncher;
        }

        /// <summary>任务入口首次进入准备页时读取当前会话；不发送回零或生产命令。</summary>
        private async System.Threading.Tasks.Task EnsurePreparationConfigurationAsync()
        {
            var launcher = _taskMonitorPage as Tasks.TaskMonitorLauncher;
            if (_machineRuntime != null && _machineRuntime.ControlOwner == MotionControl.Framework.Contracts.Flow.MachineControlOwner.TaskEngine && launcher != null)
                await launcher.EnsureTaskSessionAsync();
        }

        /// <summary>准备页的查看入口使用已有生产和诊断页面。</summary>
        private void NavigatePreparationPage(string page)
        {
            if (page == "生产流程")
            {
                ShowTaskRun();
                return;
            }
            OperationNavigationRequested(this, new OperatorNavigationEventArgs(page));
        }
        /// <summary>返回原操作页，原报警选择和卡片滚动对象仍保留。</summary>
        private void OperationReturn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_operationReturnPage) || string.IsNullOrWhiteSpace(_operationReturnSection))
            {
                ClearOperationReturnTarget();
                return;
            }

            string page = _operationReturnPage;
            string section = _operationReturnSection;
            ClearOperationReturnTarget();
            if (page == "设备工程" || page == "轴映射配置" || page == "IO映射" || page == "安全联锁")
            {
                _equipmentConfigurationWorkspace.SelectPage(page);
                page = "设备配置";
            }
            _currentPageResourceKey = page;
            NavigateToSection(section);
        }
    }
}
