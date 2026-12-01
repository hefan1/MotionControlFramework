using System;
using System.Windows.Controls;
using MotionControl.Framework.Wpf.Materials;
using MotionControl.Framework.Wpf.Variables;
using MotionControl.Host.Wpf.Operation;
using MotionControl.TaskEngine.Wpf.Editing;

namespace MotionControl.Host.Wpf
{
    /// <summary>同一侧栏入口组合两种保存来源；任务草稿和设备变量仍各自保存。</summary>
    public partial class MainWindow
    {
        private VariableResourcesArea _variableResourcesArea;
        private bool _selectingConfigurationArea;

        /// <summary>由组合根接入独立的物料位置配置与反馈页面。</summary>
        internal void SetMaterialPositionPage(UserControl page)
        {
            _materialPositionPage = page;
            if (_currentPageResourceKey == "变量与共享资源"
                && _variableResourcesArea == VariableResourcesArea.MaterialPositions) UpdatePageContent();
        }

        private bool ShowVariableResourcesArea(VariableResourcesArea area)
        {
            if (_variableResourcesWorkspace == null) return false;
            if (_currentPageResourceKey == "变量与共享资源" && area != _variableResourcesArea)
            {
                if (_variableResourcesArea == VariableResourcesArea.Variables
                    && _deviceVariablePage is DeviceVariableView variables && !variables.ConfirmCanLeave()) return false;
                if (_variableResourcesArea == VariableResourcesArea.MaterialPositions
                    && _materialPositionPage is MaterialPositionConfigurationView materials && !materials.ConfirmCanLeave()) return false;
            }
            if (area == VariableResourcesArea.Resources && _taskConfigurationPage is TaskConfigurationView taskPage)
            {
                _selectingConfigurationArea = true;
                bool selected;
                try { selected = taskPage.SelectConfigurationArea(TaskConfigurationArea.Resources); }
                finally { _selectingConfigurationArea = false; }
                if (!selected)
                {
                    NavigateToRelatedPage("任务库", "MotionControl");
                    return false;
                }
                if (ReferenceEquals(ManualDebugContent.Content, _taskConfigurationPage))
                    ManualDebugContent.Content = null;
                _variableResourcesWorkspace.Show(area, _taskConfigurationPage);
                _variableResourcesArea = area;
            }
            else
            {
                _variableResourcesWorkspace.Show(area,
                    area == VariableResourcesArea.MaterialPositions ? _materialPositionPage
                        : area == VariableResourcesArea.Resources ? null : _deviceVariablePage);
                _variableResourcesArea = area;
            }
            return true;
        }

        /// <summary>编辑器内改变区域后，侧栏、标题与当前真实内容保持一致。</summary>
        private void TaskConfigurationAreaChanged(TaskConfigurationArea area)
        {
            if (_selectingConfigurationArea) return;
            string target = area == TaskConfigurationArea.Resources ? "变量与共享资源"
                : area == TaskConfigurationArea.Library ? "任务库" : "工位配置";
            if (target == "变量与共享资源") _variableResourcesArea = VariableResourcesArea.Resources;
            if (_currentPageResourceKey == target) return;
            if (_currentPageResourceKey == "工位配置" || _currentPageResourceKey == "任务库"
                || _currentPageResourceKey == "变量与共享资源")
                NavigateToRelatedPage(target, "MotionControl");
        }
    }
}
