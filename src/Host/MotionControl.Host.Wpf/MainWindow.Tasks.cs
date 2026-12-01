using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.Host.Wpf
{
    /// <summary>任务配置、任务运行页和 Host 导航的组合入口。</summary>
    public partial class MainWindow
    {
        /// <summary>正式任务运行页，并提供当前设备状态导航。</summary>
        private UserControl _taskMonitorPage;
        /// <summary>任务配置与草稿编辑页面，独立于运行监控。</summary>
        private UserControl _taskConfigurationPage;

        /// <summary>仅当 Host 已完成本轮启动核对且没有拦截原因时，页面才可收起启动条件提示。</summary>
        internal bool HasConfirmedAutomaticStartReadiness
        {
            get { return _automaticStartReadinessKnown && string.IsNullOrWhiteSpace(_automaticStartBlockReason); }
        }

        /// <summary>返回任务配置页应显示的当前设备状态，并把启动拦截与整机就绪区分开。</summary>
        internal string GetTaskConfigurationRuntimeStateText()
        {
            if (_machineRuntime == null)
            {
                return null;
            }

            MachineRunState state = _machineRuntime.State;
            if (state == MachineRunState.Ready)
            {
                if (!_automaticStartReadinessKnown)
                {
                    return "正在检查启动条件";
                }

                if (!string.IsNullOrWhiteSpace(_automaticStartBlockReason))
                {
                    return "启动条件未满足";
                }
            }

            return Operation.OperationUi.StateKey(state);
        }

        /// <summary>返回正式 Host 已采集的启动拦截原因，供任务配置页与总览共用。</summary>
        internal string GetTaskConfigurationReadinessReason()
        {
            if (_machineRuntime == null || _machineRuntime.State != MachineRunState.Ready
                || !_automaticStartReadinessKnown)
            {
                return null;
            }

            return _automaticStartBlockReason;
        }

        /// <summary>接入任务配置及其准备编辑器；准备数据仍由原工作区持有。</summary>
        public void SetTaskConfigurationPage(UserControl page)
        {
            if (_taskConfigurationPage is MotionControl.TaskEngine.Wpf.Editing.TaskConfigurationView oldPage)
            {
                oldPage.PreparationTaskOpened -= PreparationTaskOpened;
                oldPage.PreparationConfigurationRequested -= PreparationConfigurationRequested;
                oldPage.ConfigurationAreaChanged -= TaskConfigurationAreaChanged;
            }
            _taskConfigurationPage = page;
            if (page is MotionControl.TaskEngine.Wpf.Editing.TaskConfigurationView taskPage)
            {
                _equipmentPreparationWorkspace.SetConfiguration(taskPage.TakePreparationEditor(), taskPage.ShowPreparationConfiguration);
                taskPage.PreparationTaskOpened += PreparationTaskOpened;
                taskPage.PreparationConfigurationRequested += PreparationConfigurationRequested;
                taskPage.ConfigurationAreaChanged += TaskConfigurationAreaChanged;
            }
            else _equipmentPreparationWorkspace.SetConfiguration(null, null);
            UpdatePageContent();
        }

        /// <summary>从准备配置查看任务后允许返回原准备页。</summary>
        private void PreparationTaskOpened()
        {
            SetOperationReturnTarget(_currentSectionKey, _currentPageResourceKey);
            NavigateToRelatedPage("任务库", "MotionControl");
        }

        /// <summary>关闭时保留未保存的准备配置并回到原编辑页。</summary>
        private void PreparationConfigurationRequested()
        {
            NavigateToRelatedPage("设备准备", "Home");
            _equipmentPreparationWorkspace.ShowConfiguration();
        }

        /// <summary>由 Host 显式接入任务模块。</summary>
        public void SetTaskMonitorPage(UserControl page)
        {
            _taskMonitorPage = page;
            var launcher = page as Tasks.TaskMonitorLauncher;
            _equipmentOverviewPage.SetTaskSessionIdentityProvider(launcher == null ? null : (Func<object>) (() => launcher.CurrentPublishedTaskSession));
            _equipmentOverviewPage.SetTaskSessionStateProvider(launcher == null ? (Func<bool>)null : () => launcher.CurrentPublishedTaskSession != null);
            _equipmentOverviewPage.SetTaskStationProvider(launcher == null ? null
                : (Func<System.Collections.Generic.IReadOnlyList<Operation.StationOverviewData>>)launcher.ReadStationOverview);
            _equipmentOverviewPage.SetTaskSafetySummaryProvider(launcher == null ? null : (Func<string>)launcher.ReadOverviewSafetySummary,
                launcher == null ? null : (Func<MachineRuntime, Guid?, object>)launcher.ReadOverviewSafetySessionIdentity);
            _currentAlarmsPage.SetTaskStationProvider(launcher == null ? null
                : (Func<System.Collections.Generic.IReadOnlyList<Operation.StationOverviewData>>)launcher.ReadStationOverview);
            UpdatePageContent();
        }

        /// <summary>任务会话接管或归还设备控制权后刷新顶部整机命令。</summary>
        internal void RefreshMachineStateDisplay()
        {
            UpdateMachineStateDisplay();
        }

        /// <summary>从任务接入状态页返回设备总览。</summary>
        internal void ShowEquipmentOverview()
        {
            SetOperationReturnTarget(_currentSectionKey, _currentPageResourceKey);
            NavigateToRelatedPage("设备总览", "Home");
            Activate();
        }

        /// <summary>进入统一设备准备页，页面读取配置但不自动回零。</summary>
        internal void ShowEquipmentPreparation()
        {
            SetOperationReturnTarget(_currentSectionKey, _currentPageResourceKey);
            NavigateToRelatedPage("设备准备", "Home");
            _equipmentPreparationWorkspace.ShowRun();
            Activate();
        }

        /// <summary>统一导航只查看工位，不读取或启动设备。</summary>
        public void ShowTaskRun()
        {
            SetOperationReturnTarget(_currentSectionKey, _currentPageResourceKey);
            NavigateToRelatedPage("工位运行", "MotionControl");
            Activate();
        }

        /// <summary>从运行工作台打开同一已应用会话的工位按钮，不改变控制权或执行状态。</summary>
        internal void ShowStationOperatorActions()
        {
            SetOperationReturnTarget(_currentSectionKey, _currentPageResourceKey);
            NavigateToRelatedPage("工位操作", "MotionControl");
            Activate();
        }

        /// <summary>工程师从操作页直达对应工位草稿；无匹配工位时仍可查看完整配置。</summary>
        internal void ShowStationOperatorActionConfiguration(string stationId)
        {
            ShowConfigurationPage("工位配置");
            if (!string.IsNullOrWhiteSpace(stationId)
                && _taskConfigurationPage is MotionControl.TaskEngine.Wpf.Editing.TaskConfigurationView taskPage)
                taskPage.FocusStationConfiguration(stationId);
        }

        /// <summary>从任务目录诊断直接打开需要维护的配置页；仅导航，不连接控制卡或保存配置。</summary>
        internal void ShowConfigurationPage(string page)
        {
            if (page != "轴映射配置" && page != "IO映射" && page != "任务配置"
                && page != "工位配置" && page != "任务库" && page != "设备变量")
            {
                return;
            }

            SetOperationReturnTarget(_currentSectionKey, _currentPageResourceKey);
            NavigateToRelatedPage(page, page == "设备变量" ? "Monitor" : "Settings");
            Activate();
        }

        /// <summary>选择已有关联页并显示待查看的逻辑对象名，不能自动触发该页动作。</summary>
        public void OpenTaskReference(string page, string name, string direction = null)
        {
            if (page == "轴手动" && _manualMotionDebugPage == null && _disconnectedManualMotionPageFactory == null)
            {
                MessageBox.Show(GetLocalizedText("任务关联手动页不可用"), GetLocalizedText("任务接入状态")); return;
            }
            string section = page == "轴映射配置" || page == "IO映射" ? "Settings" : page == "轴手动" ? "Manual" : "Monitor";
            SetOperationReturnTarget(_currentSectionKey, _currentPageResourceKey);
            NavigateToRelatedPage(page, section);
            bool found = FocusTaskReference(page, name, direction);
            string suffix = string.IsNullOrEmpty(direction) ? string.Empty : " (" + direction + ")";
            PageDescription.Text += " · " + GetLocalizedText("任务关联对象") + "：" + name + suffix + " · "
                + GetLocalizedText(found ? "任务关联定位成功" : "任务关联定位未找到");
            Activate();
        }

        /// <summary>调用已有页面的只读定位入口，不执行伺服、IO 或运动动作。</summary>
        private bool FocusTaskReference(string page, string name, string direction)
        {
            if (page == "轴映射配置")
            {
                var axisPage = _axisMappingConfigurationPage as MotionControl.Framework.Wpf.Configuration.AxisMappingConfigurationView;
                return axisPage != null && axisPage.FocusAxisByLogicalName(name);
            }
            if (page == "轴手动")
            {
                var manualPage = _manualMotionDebugPage as MotionControl.Framework.Wpf.ManualDebug.ManualMotionDebugView;
                if (manualPage != null) return manualPage.FocusAxisByLogicalName(name);
                var disconnectedPage = _disconnectedManualMotionPage as DisconnectedManualMotionPage;
                return disconnectedPage != null && disconnectedPage.FocusAxisByLogicalName(name);
            }
            if (page == "IO映射")
            {
                var ioPage = _ioMappingConfigurationPage as MotionControl.Framework.Wpf.Configuration.IoMappingConfigurationView;
                return ioPage != null && ioPage.FocusPointByLogicalName(name, direction == "DO");
            }
            if (page == "设备变量")
            {
                var variablePage = _deviceVariablePage as MotionControl.Framework.Wpf.Variables.DeviceVariableView;
                return variablePage != null && variablePage.FocusVariableByName(name);
            }
            return false;
        }
    }
}
