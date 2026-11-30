using System;
using System.Windows.Controls;
using MotionControl.TaskEngine.Wpf.Editing;

namespace MotionControl.Host.Wpf
{
    /// <summary>同一侧栏入口组合两种保存来源；任务草稿和设备变量仍各自保存。</summary>
    public partial class MainWindow
    {
        private bool _variableResourcesShowShared;
        private bool _selectingConfigurationArea;

        private bool ShowVariableResourcesArea(bool shared)
        {
            if (_variableResourcesWorkspace == null) return false;
            if (shared && _taskConfigurationPage is TaskConfigurationView taskPage)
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
                _variableResourcesWorkspace.Show(true, _taskConfigurationPage);
                _variableResourcesShowShared = true;
            }
            else
            {
                _variableResourcesWorkspace.Show(false, _deviceVariablePage);
                _variableResourcesShowShared = false;
            }
            return true;
        }

        /// <summary>编辑器内改变区域后，侧栏、标题与当前真实内容保持一致。</summary>
        private void TaskConfigurationAreaChanged(TaskConfigurationArea area)
        {
            if (_selectingConfigurationArea) return;
            string target = area == TaskConfigurationArea.Resources ? "变量与共享资源"
                : area == TaskConfigurationArea.Library ? "任务库" : "工位配置";
            if (target == "变量与共享资源") _variableResourcesShowShared = true;
            if (_currentPageResourceKey == target) return;
            if (_currentPageResourceKey == "工位配置" || _currentPageResourceKey == "任务库"
                || _currentPageResourceKey == "变量与共享资源")
                NavigateToRelatedPage(target, "MotionControl");
        }
    }
}
